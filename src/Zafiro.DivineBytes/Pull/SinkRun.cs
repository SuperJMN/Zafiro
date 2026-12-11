using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull;

/// <summary>
/// One run of a <see cref="Sink{T}"/>, for a reader that holds the chunks of a read and offers them one at a time,
/// each awaited before the next. The reader always disposes the run, as it does an enumerator.
/// </summary>
/// <typeparam name="T">The type of the value of the sink.</typeparam>
internal abstract class SinkRun<T> : IAsyncDisposable
{
    /// <summary>
    /// Takes the next chunk of the read. False when the sink needs no more bytes: the reader offers none after
    /// that. A throw is the failure of the sink, and of the read that feeds it.
    /// </summary>
    public abstract ValueTask<bool> Offer(ReadOnlyMemory<byte> chunk);

    /// <summary>
    /// The result of the run, asked once: when the read reached its end, or when <see cref="Offer"/> said that the
    /// sink needs no more bytes.
    /// </summary>
    public abstract ValueTask<Result<T>> Complete();

    /// <summary>
    /// Releases what the run holds. Without a <see cref="Complete"/> before it, the read failed, was cancelled or
    /// stopped early: the run is abandoned and nothing gets a value.
    /// </summary>
    public abstract ValueTask DisposeAsync();
}

/// <summary>
/// What a reader keeps of a run it feeds: it offers chunks until the run needs no more, then asks for its result
/// once and keeps it, so a sink that ends early stops being offered chunks while the read goes on.
/// </summary>
/// <typeparam name="T">The type of the value of the sink.</typeparam>
internal sealed class Feed<T>(SinkRun<T> run) : IAsyncDisposable
{
    private Result<T>? ended;

    /// <summary>The error of a run that has ended as a failure before the read did.</summary>
    public Maybe<string> Error => ended is { IsFailure: true } failed ? failed.Error : Maybe<string>.None;

    /// <summary>Offers the chunk to a run that still takes bytes. False once the run has ended.</summary>
    public async ValueTask<bool> Offer(ReadOnlyMemory<byte> chunk)
    {
        if (ended is null && !await run.Offer(chunk).ConfigureAwait(false))
        {
            ended = await run.Complete().ConfigureAwait(false);
        }

        return ended is null;
    }

    /// <summary>The result of the run, now that the read has reached its end.</summary>
    public async ValueTask<Result<T>> Complete()
    {
        return ended ??= await run.Complete().ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => run.DisposeAsync();
}
