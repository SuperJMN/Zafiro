using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull.Tests;

public class TeeTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private const string SinkFailure = "the sink failed";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    public static TheoryData<Named<Sink<byte[]>>> Sinks => new(
    [
        new Named<Sink<byte[]>>("a sink of chunks", Pipelines.Collect),
        new Named<Sink<byte[]>>("a sink that reads", Pipelines.Reader),
        new Named<Sink<byte[]>>("a pipe into a sink", Pipe.Identity.Into(Pipelines.Collect)),
    ]);

    public static TheoryData<Named<Sink<int>>> SinksThatFail => new(
    [
        new Named<Sink<int>>("a fold whose step throws", Sink.Fold<int>(() => 0, (_, _) => throw new IOException(SinkFailure))),
        new Named<Sink<int>>("a fold whose seed throws", Sink.Fold<int>(() => throw new IOException(SinkFailure), (state, _) => state)),
        new Named<Sink<int>>("a reader that returns a failure", Sink.FromReader<int>((_, _) => Task.FromResult(Result.Failure<int>(SinkFailure)))),
        new Named<Sink<int>>("a reader that throws", Sink.FromReader<int>((_, _) => throw new IOException(SinkFailure))),
    ]);

    [Theory]
    [MemberData(nameof(Sinks))]
    public async Task The_sink_sees_the_bytes_that_pass_through_in_one_read_of_the_source(Named<Sink<byte[]>> sink)
    {
        var probe = new Probe(Text);
        var source = StreamSource(probe).Tee(sink.Value, out var seen);

        var passed = await Reads.All(source);

        Assert.Equal(probe.Content, passed);
        Assert.Equal(probe.Content, (await seen.WaitAsync(Guard)).Value);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(ReadsOfAWholeRead(probe), probe.Reads);
    }

    [Theory]
    [MemberData(nameof(Sinks))]
    public async Task The_result_has_no_value_before_a_read_ends(Named<Sink<byte[]>> sink)
    {
        var probe = new Probe(Text);
        var source = StreamSource(probe).Tee(sink.Value, out var seen);

        await using (var read = source.Chunks.GetAsyncEnumerator())
        {
            Assert.False(seen.IsCompleted);
            Assert.Equal(0, probe.Opened);
            Assert.True(await read.MoveNextAsync().AsTask().WaitAsync(Guard));
            Assert.False(seen.IsCompleted);
        }
    }

    [Theory]
    [MemberData(nameof(Sinks))]
    public async Task A_read_abandoned_early_completes_the_result_as_a_failure_once_the_source_is_released(Named<Sink<byte[]>> sink)
    {
        var probe = new Probe(Text);
        var source = StreamSource(probe).Tee(sink.Value, out var seen);

        await Reads.FirstChunk(source);

        Assert.True(seen.IsCompleted);
        Assert.True((await seen).IsFailure);
        Assert.Equal(1, probe.Released);
    }

    [Theory]
    [MemberData(nameof(Sinks))]
    public async Task A_read_that_fails_completes_the_result_as_that_failure(Named<Sink<byte[]>> sink)
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);
        var source = StreamSource(probe).Tee(sink.Value, out var seen);

        var failure = await Reads.Failure(source);

        Assert.Contains(Probe.Failure, failure?.Message);
        Assert.True(seen.IsCompleted);
        Assert.Contains(Probe.Failure, (await seen).Error);
    }

    [Theory]
    [MemberData(nameof(Sinks))]
    public async Task A_read_that_is_cancelled_completes_the_result_as_a_failure(Named<Sink<byte[]>> sink)
    {
        var probe = new Probe(Text);
        var source = StreamSource(probe).Tee(sink.Value, out var seen);
        using var cancellation = new CancellationTokenSource();

        await using (var read = source.Chunks.GetAsyncEnumerator(cancellation.Token))
        {
            Assert.True(await read.MoveNextAsync().AsTask().WaitAsync(Guard));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.MoveNextAsync().AsTask().WaitAsync(Guard));
        }

        Assert.True(seen.IsCompleted);
        Assert.True((await seen).IsFailure);
        Assert.Equal(1, probe.Released);
    }

    [Theory]
    [MemberData(nameof(SinksThatFail))]
    public async Task A_sink_that_fails_fails_the_read_and_the_result_with_its_error(Named<Sink<int>> sink)
    {
        var probe = new Probe(Text);
        var source = StreamSource(probe).Tee(sink.Value, out var seen);

        var failure = await Reads.Failure(source);

        Assert.Contains(SinkFailure, failure?.Message);
        Assert.Contains(SinkFailure, (await seen.WaitAsync(Guard)).Error);
        Assert.Equal(probe.Opened, probe.Released);
        Assert.True(probe.Reads < ReadsOfAWholeRead(probe), $"The source was read {probe.Reads} times.");
    }

    [Fact]
    public async Task A_sink_that_ends_early_does_not_stop_the_read_and_gives_its_value()
    {
        var probe = new Probe(Text);
        var source = StreamSource(probe).Tee(Pipelines.First(4).Into(Pipelines.Collect), out var seen);

        var passed = await Reads.All(source);

        Assert.Equal(probe.Content, passed);
        Assert.Equal(probe.Content[..4], (await seen.WaitAsync(Guard)).Value);
    }

    [Fact]
    public async Task Every_read_feeds_the_sink_and_the_result_is_that_of_the_first_read_that_ends()
    {
        var probe = new Probe(Text);
        var runs = 0;
        var numbersItsRuns = Sink.Fold(() => Interlocked.Increment(ref runs), (run, _) => run);
        var source = StreamSource(probe).Tee(numbersItsRuns, out var seen);

        await Reads.FirstChunk(source);
        await Reads.All(source);
        await Reads.All(source);

        Assert.Equal(3, runs);
        Assert.True((await seen).IsFailure);
    }

    [Fact]
    public async Task The_result_of_a_complete_read_stays_when_a_later_read_is_abandoned()
    {
        var probe = new Probe(Text);
        var source = StreamSource(probe).Tee(Pipelines.Collect, out var seen);

        await Reads.All(source);
        await Reads.FirstChunk(source);

        Assert.Equal(probe.Content, (await seen).Value);
    }

    [Fact]
    public void Tee_keeps_the_length_of_its_source()
    {
        var source = ByteSource.FromString(Text).Tee(Pipelines.Collect, out _);

        Assert.Equal(Text.Length, source.Length.Value);
    }

    [Fact]
    public void Tee_throws_for_a_null_argument()
    {
        Assert.Throws<ArgumentNullException>(() => ByteSource.FromString(Text).Tee<int>(null!, out _));
        Assert.Throws<ArgumentNullException>(() => default(IByteSource)!.Tee(Pipelines.Collect, out _));
    }

    private static IByteSource StreamSource(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize);

    /// <summary>The reads of the stream of a probe that a complete read makes: one per chunk, and the one that finds the end.</summary>
    private static int ReadsOfAWholeRead(Probe probe) => probe.Content.Length / Probe.ChunkSize + 2;
}
