using System.Collections.Concurrent;

namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>
/// A clock on which every wait that has an end is over at once: a timer it creates, or changes, to fire after any
/// finite time fires now, and the clock moves on by that time, so it shows the wait as over. A timer that never
/// fires stays so. It keeps the finite waits it was asked for.
/// </summary>
internal sealed class InstantTime : TimeProvider
{
    private readonly ConcurrentQueue<TimeSpan> waits = new();
    private long skipped;

    /// <summary>The finite times its timers were asked to wait, in order.</summary>
    public IReadOnlyCollection<TimeSpan> Waits => waits.ToArray();

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => System.GetUtcNow().Ticks + Interlocked.Read(ref skipped);

    public override DateTimeOffset GetUtcNow() => System.GetUtcNow().AddTicks(Interlocked.Read(ref skipped));

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        return new Timer(this, System.CreateTimer(callback, state, Now(dueTime), period));
    }

    private TimeSpan Now(TimeSpan dueTime)
    {
        if (dueTime == Timeout.InfiniteTimeSpan)
        {
            return dueTime;
        }

        waits.Enqueue(dueTime);
        Interlocked.Add(ref skipped, dueTime.Ticks);
        return TimeSpan.Zero;
    }

    private sealed class Timer(InstantTime time, ITimer timer) : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => timer.Change(time.Now(dueTime), period);

        public void Dispose() => timer.Dispose();

        public ValueTask DisposeAsync() => timer.DisposeAsync();
    }
}
