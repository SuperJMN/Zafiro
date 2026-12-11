namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>
/// A clock on which every wait that has an end is over at once: a timer it creates, or changes, to fire after any
/// finite time fires now. A timer that never fires stays so.
/// </summary>
internal sealed class InstantTime : TimeProvider
{
    public static InstantTime Instance { get; } = new();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        return new Timer(System.CreateTimer(callback, state, Now(dueTime), period));
    }

    private static TimeSpan Now(TimeSpan dueTime) => dueTime == Timeout.InfiniteTimeSpan ? dueTime : TimeSpan.Zero;

    private sealed class Timer(ITimer timer) : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => timer.Change(Now(dueTime), period);

        public void Dispose() => timer.Dispose();

        public ValueTask DisposeAsync() => timer.DisposeAsync();
    }
}
