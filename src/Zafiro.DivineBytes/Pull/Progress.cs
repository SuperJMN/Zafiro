using System.Reactive;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Runtime.CompilerServices;

namespace Zafiro.DivineBytes.Pull;

internal static partial class ByteSourceExtensions
{
    /// <summary>
    /// The same bytes, reporting how many a read has read so far: after each chunk it gets from the source, and
    /// before it hands the chunk on, a read calls <c>OnNext</c> of <paramref name="bytesRead"/> with its total,
    /// which starts at 0 on every read. The length is the source's.
    /// </summary>
    /// <remarks>
    /// It never calls <c>OnCompleted</c> nor <c>OnError</c>, so one observer serves any number of reads. Reads that
    /// overlap report to it one call at a time, each its own total. An <c>OnNext</c> that throws fails the read.
    /// </remarks>
    /// <param name="source">The source to read.</param>
    /// <param name="bytesRead">Takes the number of bytes read so far by each read.</param>
    public static IByteSource Progress(this IByteSource source, IObserver<long> bytesRead)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(bytesRead);

        var observer = Observer.Synchronize(bytesRead);

        return new ChunkSource(Read, source.Length);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            long total = 0;
            await foreach (var chunk in source.Chunks.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                total += chunk.Length;
                observer.OnNext(total);
                yield return chunk;
            }
        }
    }

    /// <summary>
    /// The same bytes, reporting how many a read has read so far to <paramref name="bytesRead"/>, as
    /// <see cref="Progress(IByteSource, IObserver{long})"/> does.
    /// </summary>
    /// <param name="source">The source to read.</param>
    /// <param name="bytesRead">
    /// A hot observable, shared by the reads of the source this returns: a subscriber sees what reads report while
    /// it is subscribed, and subscribing reads nothing. It never completes nor fails.
    /// </param>
    public static IByteSource Progress(this IByteSource source, out IObservable<long> bytesRead)
    {
        ArgumentNullException.ThrowIfNull(source);

        var reported = new Subject<long>();
        bytesRead = reported.AsObservable();

        return source.Progress(reported);
    }
}
