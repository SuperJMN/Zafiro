namespace Zafiro.DivineBytes.Pull.Tests;

public class TimeoutTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AnHour = TimeSpan.FromHours(1);

    public static TheoryData<Named<Func<IByteSource, TimeSpan, TimeProvider?, IByteSource>>> Timeouts => new(
    [
        new Named<Func<IByteSource, TimeSpan, TimeProvider?, IByteSource>>("Timeout", (source, perChunk, time) => source.Timeout(perChunk, time)),
        new Named<Func<IByteSource, TimeSpan, TimeProvider?, IByteSource>>("Through Pipe.Timeout", (source, perChunk, time) => source.Through(Pipe.Timeout(perChunk, time))),
    ]);

    [Theory]
    [MemberData(nameof(Timeouts))]
    public async Task A_read_whose_chunk_waits_on_a_gate_fails_with_a_timeout_once_its_stream_is_disposed(Named<Func<IByteSource, TimeSpan, TimeProvider?, IByteSource>> timeout)
    {
        var gate = new Gate();
        var source = timeout.Value(ByteSource.FromStreamFactory(() => gate), TimeSpan.FromMilliseconds(50), null);

        var failure = await Reads.Failure(source);

        Assert.Contains("00:00:00.05", failure?.Message);
        Assert.True(gate.Disposed);
    }

    [Theory]
    [MemberData(nameof(Timeouts))]
    public async Task The_time_of_a_chunk_is_measured_with_the_given_clock(Named<Func<IByteSource, TimeSpan, TimeProvider?, IByteSource>> timeout)
    {
        var gate = new Gate();
        var time = new InstantTime();
        var source = timeout.Value(ByteSource.FromStreamFactory(() => gate), AnHour, time);

        var failure = await Reads.Failure(source);

        Assert.Contains("01:00:00", failure?.Message);
        Assert.Contains(AnHour, time.Waits);
        Assert.True(gate.Disposed);
    }

    [Theory]
    [MemberData(nameof(Timeouts))]
    public async Task A_read_whose_chunks_come_in_time_gives_every_byte(Named<Func<IByteSource, TimeSpan, TimeProvider?, IByteSource>> timeout)
    {
        var probe = new Probe(Text);
        var source = timeout.Value(ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize), Guard, null);

        var read = await Reads.All(source);

        Assert.Equal(probe.Content, read);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task A_read_cancelled_while_a_chunk_waits_is_cancelled_and_not_timed_out()
    {
        var gate = new Gate();
        var source = ByteSource.FromStreamFactory(() => gate).Timeout(AnHour);
        using var cancellation = new CancellationTokenSource();

        var read = Reads.Failure(source, cancellation.Token);
        await gate.Waiting.WaitAsync(Guard);
        cancellation.Cancel();
        var failure = await read;

        Assert.IsAssignableFrom<OperationCanceledException>(failure);
        Assert.True(gate.Disposed);
    }

    [Fact]
    public void Keeps_the_length()
    {
        Assert.Equal(Text.Length, ByteSource.FromString(Text).Timeout(Guard).Length.Value);
    }

    [Fact]
    public void Rejects_a_time_that_is_not_positive_or_that_a_timer_cannot_measure()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Pipe.Timeout(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => Pipe.Timeout(TimeSpan.FromDays(60)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Pipe.Timeout(TimeSpan.MaxValue));
    }

    /// <summary>A stream whose reads wait until they are cancelled.</summary>
    private sealed class Gate : MemoryStream
    {
        private readonly TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Disposed { get; private set; }

        /// <summary>Completes once a read waits.</summary>
        public Task Waiting => waiting.Task;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            waiting.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
