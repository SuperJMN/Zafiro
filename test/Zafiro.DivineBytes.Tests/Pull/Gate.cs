namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>A stream whose reads and writes wait until they are cancelled.</summary>
internal sealed class Gate : MemoryStream
{
    private readonly TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool Disposed { get; private set; }

    /// <summary>Completes once a read or a write waits.</summary>
    public Task Waiting => waiting.Task;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await Wait(cancellationToken);
        return 0;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        return new ValueTask(Wait(cancellationToken));
    }

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }

    private Task Wait(CancellationToken cancellationToken)
    {
        waiting.TrySetResult();
        return Task.Delay(Timeout.Infinite, cancellationToken);
    }
}
