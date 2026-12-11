using System.Runtime.CompilerServices;

namespace Zafiro.DivineBytes
{
    public sealed partial class Pipe
    {
        /// <summary>
        /// A pipe that passes the bytes on no faster than <paramref name="bytesPerSecond"/>: before it asks the source
        /// for the next chunk, a read waits until the bytes it has handed out are due at that rate, counted from the
        /// moment the read starts. By each instant, the bytes handed out are at most the rate times the time elapsed
        /// plus one chunk. The length is the source's.
        /// </summary>
        /// <remarks>
        /// The source is read at the same pace: nothing is asked of it ahead of time. A cancellation of the read
        /// during a wait cancels the read.
        /// </remarks>
        /// <param name="bytesPerSecond">The rate. It is positive.</param>
        /// <param name="time">The clock that measures it; the system's when null.</param>
        public static Pipe Throttle(long bytesPerSecond, TimeProvider? time = null)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytesPerSecond);
            var clock = time ?? TimeProvider.System;

            return new Pipe(source => new Pull.ChunkSource(cancellationToken => Throttled(source, bytesPerSecond, clock, cancellationToken), source.Length));
        }

        private static async IAsyncEnumerable<ReadOnlyMemory<byte>> Throttled(IByteSource source, long bytesPerSecond, TimeProvider time, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var start = time.GetTimestamp();
            long given = 0;
            var chunks = source.Chunks.GetAsyncEnumerator(cancellationToken);
            try
            {
                while (true)
                {
                    // The bytes handed out are due at the rate. The clock is asked again after each wait, since a timer
                    // measures whole milliseconds and may fire before the clock shows the time it was given.
                    var due = TimeSpan.FromTicks((long)Int128.Min(long.MaxValue, ((Int128)given * TimeSpan.TicksPerSecond + bytesPerSecond - 1) / bytesPerSecond));
                    for (var wait = due - time.GetElapsedTime(start); wait > TimeSpan.Zero; wait = due - time.GetElapsedTime(start))
                    {
                        await Task.Delay(WholeMilliseconds(wait), time, cancellationToken).ConfigureAwait(false);
                    }

                    if (!await chunks.MoveNextAsync().ConfigureAwait(false))
                    {
                        break;
                    }

                    given += chunks.Current.Length;
                    yield return chunks.Current;
                }
            }
            finally
            {
                await chunks.DisposeAsync().ConfigureAwait(false);
            }
        }

        /// <summary>A positive wait rounded up to whole milliseconds, which a timer does not cut short, and at most <see cref="LongestWait"/>.</summary>
        private static TimeSpan WholeMilliseconds(TimeSpan wait)
        {
            return wait >= LongestWait
                ? LongestWait
                : TimeSpan.FromTicks((wait.Ticks + TimeSpan.TicksPerMillisecond - 1) / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond);
        }
    }
}

namespace Zafiro.DivineBytes.Pull
{
    internal static partial class ByteSourceExtensions
    {
        /// <inheritdoc cref="Pipe.Throttle(long, TimeProvider?)" />
        /// <param name="source">The source to read.</param>
        /// <param name="bytesPerSecond">The rate. It is positive.</param>
        /// <param name="time">The clock that measures it; the system's when null.</param>
        public static IByteSource Throttle(this IByteSource source, long bytesPerSecond, TimeProvider? time = null) => source.Through(Pipe.Throttle(bytesPerSecond, time));
    }
}
