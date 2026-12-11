using System.Runtime.CompilerServices;

namespace Zafiro.DivineBytes
{
    public sealed partial class Pipe
    {
        /// <summary>The longest wait a timer can measure: <see cref="uint.MaxValue"/> - 1 milliseconds, about 49.7 days.</summary>
        internal static readonly TimeSpan LongestWait = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

        /// <summary>
        /// A pipe that fails a read whose next chunk takes longer than <paramref name="perChunk"/> to arrive. The time
        /// of a chunk runs from the moment the read asks the source for it until the source gives it, so the time a
        /// reader keeps a chunk does not count. The length is the source's.
        /// </summary>
        /// <remarks>
        /// When the time runs out, the read cancels the source's pending read through the token it gave it, waits
        /// for the source to release what it acquired, and only then fails. A source that ignores its token keeps
        /// that failure waiting. A cancellation of the read's own token stays a cancellation.
        /// </remarks>
        /// <param name="perChunk">The longest wait for a chunk. It is positive and at most about 49.7 days (<see cref="uint.MaxValue"/> - 1 milliseconds).</param>
        /// <param name="time">The clock that measures it; the system's when null.</param>
        public static Pipe Timeout(TimeSpan perChunk, TimeProvider? time = null)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(perChunk, TimeSpan.Zero);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(perChunk, LongestWait);
            var clock = time ?? TimeProvider.System;

            return new Pipe(source => new Pull.ChunkSource(cancellationToken => TimedOut(source, perChunk, clock, cancellationToken), source.Length));
        }

        private static async IAsyncEnumerable<ReadOnlyMemory<byte>> TimedOut(IByteSource source, TimeSpan perChunk, TimeProvider time, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            using var timer = new CancellationTokenSource(global::System.Threading.Timeout.InfiniteTimeSpan, time);
            using var read = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
            var timedOut = false;
            var chunks = source.Chunks.GetAsyncEnumerator(read.Token);
            try
            {
                while (true)
                {
                    bool more;
                    timer.CancelAfter(perChunk);
                    try
                    {
                        more = await chunks.MoveNextAsync().ConfigureAwait(false);
                    }
                    catch when (timer.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                    {
                        timedOut = true;
                        break;
                    }

                    timer.CancelAfter(global::System.Threading.Timeout.InfiniteTimeSpan);
                    if (!more)
                    {
                        break;
                    }

                    // A timer that fired anyway has cancelled the token the source reads with, so the source can go no
                    // further: the chunk took the whole time.
                    if (timer.IsCancellationRequested)
                    {
                        timedOut = true;
                        break;
                    }

                    yield return chunks.Current;
                }
            }
            finally
            {
                await chunks.DisposeAsync().ConfigureAwait(false);
            }

            if (timedOut)
            {
                throw Pull.ReadFailure.Because($"The source gave no chunk within {perChunk}.");
            }
        }
    }
}

namespace Zafiro.DivineBytes.Pull
{
    internal static partial class ByteSourceExtensions
    {
        /// <inheritdoc cref="Pipe.Timeout(TimeSpan, TimeProvider?)" />
        /// <param name="source">The source to read.</param>
        /// <param name="perChunk">The longest wait for a chunk. It is positive and at most about 49.7 days.</param>
        /// <param name="time">The clock that measures it; the system's when null.</param>
        public static IByteSource Timeout(this IByteSource source, TimeSpan perChunk, TimeProvider? time = null) => source.Through(Pipe.Timeout(perChunk, time));
    }
}
