using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Runtime.CompilerServices;

namespace Zafiro.DivineBytes;

/// <summary>The operators, terminals and edges of <see cref="IByteSource"/>.</summary>
public static partial class ByteSourceExtensions
{
    /// <summary>
    /// The same bytes with a stated <see cref="IByteSource.Length"/>, which every read checks: a read fails at the
    /// chunk that takes it over <paramref name="length"/>, without yielding that chunk, and at its end when it
    /// yielded fewer bytes.
    /// </summary>
    /// <param name="source">The source to read.</param>
    /// <param name="length">The number of bytes of every read of <paramref name="source"/>.</param>
    public static IByteSource WithLength(this IByteSource source, long length)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        return new ChunkSource(Read, length);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            long read = 0;
            await foreach (var chunk in source.Chunks.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                read += chunk.Length;
                if (read > length)
                {
                    throw ReadFailure.Because($"The source yielded more than the {length} bytes of its stated length.");
                }

                yield return chunk;
            }

            if (read < length)
            {
                throw ReadFailure.Because($"The source yielded {read} bytes, fewer than the {length} of its stated length.");
            }
        }
    }

    /// <summary>
    /// The chunks of a source as a cold observable: each subscription is one read, and disposing it cancels the
    /// read. It asks for the next chunk when <c>OnNext</c> returns, so a synchronous observer sets the pace. A
    /// failed read is an <c>OnError</c> with what the read threw, a <see cref="ByteSourceException"/> for a failure
    /// of the library, and a completion or an error arrives once what the read acquired is
    /// released; disposing the subscription does not wait for that release.
    /// </summary>
    /// <remarks>
    /// The read starts on the thread pool, scheduled on <see cref="Scheduler.CurrentThread"/> as Rx's own
    /// <c>Range</c> and <c>ToObservable</c> over a sequence start: once the subscription chain that subscribed has
    /// stored its disposables, so that an operator that stops at a chunk, such as <c>FirstAsync</c>, can stop the
    /// read there. As with those sources, an observer that blocks inside an <c>OnNext</c> delivered on that
    /// scheduler, waiting for a subscription it made there, waits for ever.
    /// </remarks>
    /// <param name="source">The source to read.</param>
    public static IObservable<ReadOnlyMemory<byte>> ToObservable(this IByteSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        return Observable.Create<ReadOnlyMemory<byte>>(observer =>
        {
            var cancellation = new CancellationDisposable();
            var start = Scheduler.CurrentThread.Schedule(() => Task.Run(() => Read(observer, cancellation.Token), cancellation.Token));

            return StableCompositeDisposable.Create(start, cancellation);
        });

        async Task Read(IObserver<ReadOnlyMemory<byte>> observer, CancellationToken cancellationToken)
        {
            try
            {
                await foreach (var chunk in source.Chunks.WithCancellation(cancellationToken).ConfigureAwait(false))
                {
                    observer.OnNext(chunk);

                    // A source in memory does not wait, so it would not see that the observer has left.
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }
                }
            }
            catch (Exception exception)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    observer.OnError(exception);
                }

                return;
            }

            observer.OnCompleted();
        }
    }
}
