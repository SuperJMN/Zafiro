using System.Runtime.CompilerServices;

namespace Zafiro.DivineBytes;

public sealed partial class Pipe
{
    /// <summary>
    /// A pipe that passes the bytes on no faster than <paramref name="bytesPerSecond"/>: before it hands out the next
    /// chunk, a read waits until the chunk it handed out before is due at that rate, counted from the moment it
    /// handed it out. In any window, the bytes handed out are at most the rate times the window plus one chunk, so a
    /// consumer that holds a chunk earns no burst beyond the next one. The length is the source's.
    /// </summary>
    /// <remarks>
    /// The source is read at the same pace: it is asked for a chunk only when the read is, and the time it takes to
    /// give it overlaps the wait. Neither that time beyond the wait nor a timer that fires late is made up for later.
    /// A cancellation of the read during a wait cancels the read.
    /// </remarks>
    /// <param name="bytesPerSecond">The rate. It is positive.</param>
    /// <param name="time">The clock that measures it; the system's when null.</param>
    public static Pipe Throttle(long bytesPerSecond, TimeProvider? time = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytesPerSecond);
        var clock = time ?? TimeProvider.System;

        return new Pipe(source => new ChunkSource(cancellationToken => Throttled(source, bytesPerSecond, clock, cancellationToken), source.Length));
    }

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> Throttled(IByteSource source, long bytesPerSecond, TimeProvider time, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var chunks = source.Chunks.GetAsyncEnumerator(cancellationToken);
        var handedOut = time.GetTimestamp();
        var due = TimeSpan.Zero;
        try
        {
            while (await chunks.MoveNextAsync().ConfigureAwait(false))
            {
                // The chunk handed out before is due at the rate, counted from the moment it was handed out: the time
                // the source took to give this one overlaps the wait, and the time the consumer held that one earns
                // no credit. The clock is asked again after each wait, since a timer measures whole milliseconds and
                // may fire before the clock shows the time it was given.
                for (var wait = due - time.GetElapsedTime(handedOut); wait > TimeSpan.Zero; wait = due - time.GetElapsedTime(handedOut))
                {
                    await Task.Delay(WholeMilliseconds(wait), time, cancellationToken).ConfigureAwait(false);
                }

                var chunk = chunks.Current;
                handedOut = time.GetTimestamp();
                due = TimeSpan.FromTicks((long)Int128.Min(long.MaxValue, ((Int128)chunk.Length * TimeSpan.TicksPerSecond + bytesPerSecond - 1) / bytesPerSecond));
                yield return chunk;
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

public static partial class ByteSourceExtensions
{
    /// <inheritdoc cref="Pipe.Throttle(long, TimeProvider?)" />
    /// <param name="source">The source to read.</param>
    /// <param name="bytesPerSecond">The rate. It is positive.</param>
    /// <param name="time">The clock that measures it; the system's when null.</param>
    public static IByteSource Throttle(this IByteSource source, long bytesPerSecond, TimeProvider? time = null) => source.Through(Pipe.Throttle(bytesPerSecond, time));
}
