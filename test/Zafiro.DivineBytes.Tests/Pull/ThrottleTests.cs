using System.Threading.Channels;
using Microsoft.Extensions.Time.Testing;

namespace Zafiro.DivineBytes.Pull.Tests;

public class ThrottleTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private const long Rate = 4;
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    public static TheoryData<Named<Func<IByteSource, long, TimeProvider?, IByteSource>>> Throttles => new(
    [
        new Named<Func<IByteSource, long, TimeProvider?, IByteSource>>("Throttle", (source, rate, time) => source.Throttle(rate, time)),
        new Named<Func<IByteSource, long, TimeProvider?, IByteSource>>("Through Pipe.Throttle", (source, rate, time) => source.Through(Pipe.Throttle(rate, time))),
    ]);

    [Theory]
    [MemberData(nameof(Throttles))]
    public async Task The_bytes_handed_out_by_each_instant_never_exceed_the_rate_times_the_elapsed_time_plus_one_chunk(Named<Func<IByteSource, long, TimeProvider?, IByteSource>> throttle)
    {
        var probe = new Probe(Text);
        var time = new SteppedTime();
        var source = throttle.Value(StreamSource(probe), Rate, time);

        var handedOut = await time.Read(source).WaitAsync(Guard);

        Assert.Equal(probe.Content, Reads.Bytes(handedOut.Select(step => step.Chunk)));
        Assert.All(handedOut, step => Assert.InRange(step.HandedOut, 0, Rate * step.Elapsed.TotalSeconds + step.Chunk.Length));
    }

    [Fact]
    public async Task A_read_takes_no_longer_than_the_rate_needs()
    {
        var probe = new Probe(Text);
        var time = new SteppedTime();
        var source = StreamSource(probe).Throttle(Rate, time);

        var handedOut = await time.Read(source).WaitAsync(Guard);

        // The last chunk is due once the bytes before it are: 40 bytes at 4 bytes per second.
        Assert.Equal(TimeSpan.FromSeconds(10), handedOut[^1].Elapsed);
    }

    [Fact]
    public async Task A_read_cancelled_while_it_waits_is_cancelled_and_has_released_the_source()
    {
        var probe = new Probe(Text);
        var time = new SteppedTime();
        var source = StreamSource(probe).Throttle(Rate, time);
        using var cancellation = new CancellationTokenSource();

        await using var chunks = source.Chunks.GetAsyncEnumerator(cancellation.Token);
        await chunks.MoveNextAsync().AsTask().WaitAsync(Guard);
        var waiting = chunks.MoveNextAsync().AsTask();
        await time.Waits.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        cancellation.Cancel();
        var failure = await Record.ExceptionAsync(() => waiting.WaitAsync(Guard));

        Assert.IsAssignableFrom<OperationCanceledException>(failure);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task A_read_on_the_system_clock_at_a_high_rate_gives_every_byte()
    {
        var probe = new Probe(Text);

        var read = await Reads.All(StreamSource(probe).Throttle(long.MaxValue));

        Assert.Equal(probe.Content, read);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public void Keeps_the_length()
    {
        Assert.Equal(Text.Length, ByteSource.FromString(Text).Throttle(Rate).Length.Value);
    }

    [Fact]
    public void Rejects_a_rate_that_is_not_positive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Pipe.Throttle(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Pipe.Throttle(-1));
    }

    private static IByteSource StreamSource(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize);

    /// <summary>A chunk handed out, the bytes handed out with it and the time elapsed on the clock since the read started.</summary>
    private sealed record Step(ReadOnlyMemory<byte> Chunk, long HandedOut, TimeSpan Elapsed);

    /// <summary>A fake clock that tells each wait it is asked for, so that a read advances it by exactly that wait.</summary>
    private sealed class SteppedTime : FakeTimeProvider
    {
        /// <summary>The finite times its timers were asked to wait, in order.</summary>
        public Channel<TimeSpan> Waits { get; } = Channel.CreateUnbounded<TimeSpan>();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != Timeout.InfiniteTimeSpan)
            {
                Waits.Writer.TryWrite(dueTime);
            }

            return base.CreateTimer(callback, state, dueTime, period);
        }

        /// <summary>Reads the source to its end, advancing the clock by each wait the read starts.</summary>
        public async Task<List<Step>> Read(IByteSource source)
        {
            var start = GetTimestamp();
            var steps = new List<Step>();
            long handedOut = 0;
            await using var chunks = source.Chunks.GetAsyncEnumerator();
            while (await Next(chunks))
            {
                handedOut += chunks.Current.Length;
                steps.Add(new Step(chunks.Current, handedOut, GetElapsedTime(start)));
            }

            return steps;
        }

        private async Task<bool> Next(IAsyncEnumerator<ReadOnlyMemory<byte>> chunks)
        {
            var next = chunks.MoveNextAsync().AsTask();
            while (await Task.WhenAny(next, Waits.Reader.WaitToReadAsync().AsTask()) != next)
            {
                Advance(await Waits.Reader.ReadAsync());
            }

            return await next;
        }
    }
}
