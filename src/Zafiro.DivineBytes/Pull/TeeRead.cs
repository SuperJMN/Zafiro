using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull;

/// <summary>
/// One read of a source that also feeds a sink, behind <c>Tee</c>: each chunk is offered to the sink before it is
/// handed on, and the way the read ended is offered to <paramref name="first"/>, which keeps that of the first
/// read that ends.
/// </summary>
/// <typeparam name="T">The type of the value of the sink.</typeparam>
/// <param name="source">The source to read.</param>
/// <param name="sink">The sink the read feeds.</param>
/// <param name="first">Takes the value of the sink, or the failure of a read that failed, was cancelled or stopped early.</param>
/// <param name="cancellationToken">The token of the read.</param>
internal sealed class TeeRead<T>(IByteSource source, Sink<T> sink, TaskCompletionSource<Result<T>> first, CancellationToken cancellationToken) : IAsyncDisposable
{
    private Result<T> outcome = Result.Failure<T>("The read stopped before the end of the source.");
    private Feed<T>? feed;
    private Maybe<long> length;
    private IAsyncEnumerator<ReadOnlyMemory<byte>>? chunks;
    private bool released;

    /// <summary>The chunk of the last <see cref="Next"/> that returned true.</summary>
    public ReadOnlyMemory<byte> Current { get; private set; }

    /// <summary>Reads the next chunk and offers it to the sink. False at the end of the source, once it is released and the sink has given its value.</summary>
    public async ValueTask<bool> Next()
    {
        try
        {
            if (chunks is null)
            {
                // Read before the read starts: a source may say less of itself once it is being read.
                length = source.Length;
                chunks = source.Chunks.GetAsyncEnumerator(cancellationToken);
            }

            var more = await chunks.MoveNextAsync().ConfigureAwait(false);

            // The run opens when the read has something for it: a chunk, or its end.
            feed ??= new Feed<T>(sink.Open(length, cancellationToken));
            if (more)
            {
                Current = chunks.Current;
                await feed.Offer(Current).ConfigureAwait(false);
                return feed.Error.HasValue ? throw ReadFailure.Because(feed.Error.Value) : true;
            }

            await Release().ConfigureAwait(false);
            outcome = await feed.Complete().ConfigureAwait(false);
            return outcome.IsFailure ? throw ReadFailure.Because(outcome.Error) : false;
        }
        catch (Exception exception)
        {
            outcome = ReadFailure.ToResult<T>(exception);
            throw;
        }
    }

    private async ValueTask Release()
    {
        if (chunks is not null && !released)
        {
            released = true;
            await chunks.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Releases the source, then the run of the sink, and only then says how the read ended.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await Release().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (feed is not null)
                {
                    await feed.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                first.TrySetResult(outcome);
            }
        }
    }
}
