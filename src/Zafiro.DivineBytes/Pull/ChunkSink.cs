using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull;

/// <summary>
/// A sink that takes the chunks of a read one at a time, such as a fold. Reading a source into it is the loop of
/// <see cref="Read"/>, the one place of the library that enumerates a source for a sink.
/// </summary>
/// <typeparam name="T">The type of the value of the sink.</typeparam>
/// <param name="open">Opens a run from a fresh state, for the length of the source and the token of the read that feeds it.</param>
internal sealed class ChunkSink<T>(Func<Maybe<long>, CancellationToken, SinkRun<T>> open) : Sink<T>
{
    internal override SinkRun<T> Open(Maybe<long> length, CancellationToken cancellationToken) => open(length, cancellationToken);

    internal override async Task<Result<T>> Read(IByteSource source, CancellationToken cancellationToken)
    {
        // Read before the read starts: a source may say less of itself once it is being read.
        var length = source.Length;
        SinkRun<T>? run = null;
        try
        {
            await foreach (var chunk in source.Chunks.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                run ??= open(length, cancellationToken);
                if (!await run.Offer(chunk).ConfigureAwait(false))
                {
                    break;
                }
            }

            // The enumerator is disposed by now: the run gives its result once the source is released.
            run ??= open(length, cancellationToken);
            return await run.Complete().ConfigureAwait(false);
        }
        finally
        {
            if (run is not null)
            {
                await run.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
