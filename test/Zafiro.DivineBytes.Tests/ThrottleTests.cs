using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Time.Testing;

namespace Zafiro.DivineBytes.Tests;

public class ThrottleTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private const long Rate = 4;
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    public static TheoryData<Named<Func<IByteSource, long, TimeProvider?, IByteSource>>, long> Throttles
    {
        get
        {
            var data = new TheoryData<Named<Func<IByteSource, long, TimeProvider?, IByteSource>>, long>();
            foreach (var rate in new long[] { 3, 4, 7 })
            {
                data.Add(new Named<Func<IByteSource, long, TimeProvider?, IByteSource>>("Throttle", (source, perSecond, time) => source.Throttle(perSecond, time)), rate);
                data.Add(new Named<Func<IByteSource, long, TimeProvider?, IByteSource>>("Through Pipe.Throttle", (source, perSecond, time) => source.Through(Pipe.Throttle(perSecond, time))), rate);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Throttles))]
    public async Task The_bytes_handed_out_in_any_window_never_exceed_the_rate_times_the_window_plus_one_chunk(Named<Func<IByteSource, long, TimeProvider?, IByteSource>> throttle, long rate)
    {
        var probe = new Probe(Text);
        var time = new SteppedTime();
        var source = throttle.Value(StreamSource(probe), rate, time);

        var handedOut = await time.Read(source).WaitAsync(Guard);

        Assert.Equal(probe.Content, Reads.Bytes(handedOut.Select(step => step.Chunk)));
        AssertEveryWindowWithinTheRate(handedOut, rate);
    }

    [Fact]
    public async Task A_consumer_that_holds_a_chunk_earns_no_burst_beyond_one_chunk()
    {
        const long rate = 8;
        var probe = new Probe(new string('x', 101 * Probe.ChunkSize));
        var time = new SteppedTime();
        var source = StreamSource(probe).Throttle(rate, time);

        var handedOut = await time.Read(source, holdFirstChunk: TimeSpan.FromSeconds(100)).WaitAsync(Guard);

        Assert.Equal(probe.Content, Reads.Bytes(handedOut.Select(step => step.Chunk)));
        AssertEveryWindowWithinTheRate(handedOut.Skip(1).ToList(), rate);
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
    public async Task The_time_the_source_takes_to_give_a_chunk_overlaps_the_wait()
    {
        const long rate = 8;
        var time = new SteppedTime();
        var source = ByteSource.FromChunks(cancellationToken => SlowChunks(10, TimeSpan.FromSeconds(0.5), time, cancellationToken)).Throttle(rate, time);

        var handedOut = await time.Read(source).WaitAsync(Guard);

        // Each 8-byte chunk takes half a second to come and a second at the rate: one second apart, the first at 0.5 s.
        Assert.Equal(Enumerable.Range(0, 10).Select(second => TimeSpan.FromSeconds(second + 0.5)), handedOut.Select(step => step.Elapsed));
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
    public void Rejects_a_rate_that_is_not_positive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Pipe.Throttle(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Pipe.Throttle(-1));
    }

    private static IByteSource StreamSource(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize);

    /// <summary>Chunks of <see cref="Probe.ChunkSize"/> bytes, each given <paramref name="latency"/> after it is asked for.</summary>
    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> SlowChunks(int count, TimeSpan latency, TimeProvider time, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var i = 0; i < count; i++)
        {
            await Task.Delay(latency, time, cancellationToken);
            yield return new byte[Probe.ChunkSize];
        }
    }

    /// <summary>Asserts that the chunks of every window of consecutive steps hold at most the rate times the window plus its largest chunk.</summary>
    private static void AssertEveryWindowWithinTheRate(IReadOnlyList<Step> steps, long rate)
    {
        var windows =
            from first in Enumerable.Range(0, steps.Count)
            from last in Enumerable.Range(first, steps.Count - first)
            let window = steps.Skip(first).Take(last - first + 1).ToList()
            select (Bytes: window.Sum(step => step.Chunk.Length), Seconds: (window[^1].Elapsed - window[0].Elapsed).TotalSeconds, LargestChunk: window.Max(step => step.Chunk.Length));

        Assert.All(windows, window => Assert.InRange(window.Bytes, 0, rate * window.Seconds + window.LargestChunk));
    }

    /// <summary>A chunk handed out and the time elapsed on the clock since the read started.</summary>
    private sealed record Step(ReadOnlyMemory<byte> Chunk, TimeSpan Elapsed);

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

        /// <summary>Reads the source to its end, advancing the clock by each wait the read starts and, after the first chunk, by <paramref name="holdFirstChunk"/>, the time a consumer holds it.</summary>
        public async Task<List<Step>> Read(IByteSource source, TimeSpan holdFirstChunk = default)
        {
            var start = GetTimestamp();
            var steps = new List<Step>();
            await using var chunks = source.Chunks.GetAsyncEnumerator();
            while (await Next(chunks))
            {
                steps.Add(new Step(chunks.Current, GetElapsedTime(start)));
                Advance(holdFirstChunk);
                holdFirstChunk = TimeSpan.Zero;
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
