using System.Text;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull.Tests;

public class SinkTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private const string SinkFailure = "the sink failed";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    private static readonly Sink<long> Count = Sink.Fold(() => 0L, (count, bytes) => count + bytes.Length);

    public static TheoryData<Named<Sink<byte[]>>> Sinks => new(AllSinks);

    public static TheoryData<Named<Sink<int>>> SinksThatFail => new(AllSinksThatFail);

    private static Named<Sink<byte[]>>[] AllSinks =>
    [
        new("a sink of chunks", Pipelines.Collect),
        new("a sink that reads", Pipelines.Reader),
        new("a pipe into a sink of chunks", Pipe.Identity.Into(Pipelines.Collect)),
        new("a pipe into a sink that reads", Pipe.Identity.Into(Pipelines.Reader)),
        new("the first of a zip of sinks of chunks", FirstOf(Pipelines.Collect.Zip(Count))),
        new("the first of a zip of sinks that read", FirstOf(Pipelines.Reader.Zip(Pipe.Identity.Into(Count)))),
    ];

    private static Named<Sink<int>>[] AllSinksThatFail =>
    [
        new("a fold whose step throws", Sink.Fold<int>(() => 0, (_, _) => throw new IOException(SinkFailure))),
        new("a fold whose seed throws", Sink.Fold<int>(() => throw new IOException(SinkFailure), (state, _) => state)),
        new("a reader that returns a failure", Sink.FromReader<int>((_, _) => Task.FromResult(Result.Failure<int>(SinkFailure)))),
        new("a reader that throws", Sink.FromReader<int>((_, _) => throw new IOException(SinkFailure))),
        new("a reader that fails after its first chunk", FailsAfterItsFirstChunk),
        new("a pipe into a sink that fails", Pipelines.Upper.Into(Sink.Fold<int>(() => 0, (_, _) => throw new IOException(SinkFailure)))),
        new("a zip whose first sink fails", FirstOf(Sink.Fold<int>(() => 0, (_, _) => throw new IOException(SinkFailure)).Zip(Count))),
        new("a zip whose second sink fails", FirstOf(Sink.Fold(() => 0, (state, _) => state).Zip(FailsAfterItsFirstChunk))),
        new("a zip whose reader fails", FirstOf(FailsAfterItsFirstChunk.Zip(Pipelines.Reader))),
    ];

    private static Sink<int> FailsAfterItsFirstChunk => Sink.FromReader<int>(async (source, _) =>
    {
        await Reads.FirstChunk(source);
        return Result.Failure<int>(SinkFailure);
    });

    [Theory]
    [MemberData(nameof(Sinks))]
    public async Task Run_gives_the_value_of_the_sink_from_one_read_and_has_released_the_source(Named<Sink<byte[]>> sink)
    {
        var probe = new Probe(Text);

        var result = await StreamSource(probe).Run(sink.Value).WaitAsync(Guard);

        Assert.Equal(probe.Content, result.Value);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
    }

    [Theory]
    [MemberData(nameof(Sinks))]
    public async Task A_sink_serves_runs_that_overlap_each_from_a_fresh_state(Named<Sink<byte[]>> sink)
    {
        var one = ByteSource.FromString(Text);
        var other = ByteSource.FromString(Text.ToUpperInvariant());

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(index => Task.Run(() => (index % 2 == 0 ? one : other).Run(sink.Value)))).WaitAsync(Guard);

        Assert.All(results.Where((_, index) => index % 2 == 0), result => Assert.Equal(Text, Encoding.UTF8.GetString(result.Value)));
        Assert.All(results.Where((_, index) => index % 2 == 1), result => Assert.Equal(Text.ToUpperInvariant(), Encoding.UTF8.GetString(result.Value)));
    }

    [Theory]
    [MemberData(nameof(Sinks))]
    public async Task Run_of_a_source_that_fails_returns_its_failure_and_has_released_the_source(Named<Sink<byte[]>> sink)
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);

        var result = await StreamSource(probe).Run(sink.Value).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Contains(Probe.Failure, result.Error);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
    }

    [Theory]
    [MemberData(nameof(SinksThatFail))]
    public async Task Run_of_a_sink_that_fails_returns_its_failure_and_has_released_the_source(Named<Sink<int>> sink)
    {
        var probe = new Probe(Text);

        var result = await StreamSource(probe).Run(sink.Value).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Contains(SinkFailure, result.Error);
        Assert.Equal(probe.Opened, probe.Released);
        Assert.True(probe.Reads < ReadsOfAWholeRead(probe), $"The source was read {probe.Reads} times.");
    }

    [Theory]
    [MemberData(nameof(Sinks))]
    public async Task Run_cancelled_while_the_source_opens_returns_a_failure_and_has_released_the_source(Named<Sink<byte[]>> sink)
    {
        var probe = new Probe(Text, opensWhenLetOpen: true);
        var source = ByteSource.FromAsyncStreamFactory(probe.OpenStreamAsync, chunkSize: Probe.ChunkSize);
        using var cancellation = new CancellationTokenSource();

        var running = source.Run(sink.Value, cancellation.Token);
        cancellation.Cancel();
        probe.LetOpen();
        var result = await running.WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
        Assert.Equal(0, probe.Reads);
    }

    [Theory]
    [MemberData(nameof(Sinks))]
    public async Task Run_cancelled_between_chunks_returns_a_failure_and_has_released_the_source(Named<Sink<byte[]>> sink)
    {
        var probe = new Probe(Text);
        using var cancellation = new CancellationTokenSource();
        var cancelsAtItsFirstChunk = Sink.Fold(() => 0, (chunks, _) =>
        {
            cancellation.Cancel();
            return chunks + 1;
        });

        var result = await StreamSource(probe).Run(cancelsAtItsFirstChunk.Zip(sink.Value), cancellation.Token).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
        Assert.True(probe.Reads < ReadsOfAWholeRead(probe), $"The source was read {probe.Reads} times.");
    }

    [Fact]
    public async Task Run_returns_a_failure_for_a_read_that_throws_an_exception_without_a_message()
    {
        var sink = Sink.Fold<int>(() => 0, (_, _) => throw new InvalidOperationException(""));

        var result = await ByteSource.FromString(Text).Run(sink).WaitAsync(Guard);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public async Task Fold_of_a_source_with_no_bytes_gives_its_seed()
    {
        var result = await ByteSource.Empty.Run(Sink.Fold(() => 7, (state, _) => state + 1));

        Assert.Equal(7, result.Value);
    }

    [Fact]
    public async Task FromReader_is_given_the_source_that_is_run_and_the_token_of_the_run()
    {
        var source = ByteSource.FromString(Text);
        using var cancellation = new CancellationTokenSource();
        var sink = Sink.FromReader<(IByteSource, CancellationToken)>((given, cancellationToken) => Task.FromResult(Result.Success((given, cancellationToken))));

        var result = await source.Run(sink, cancellation.Token);

        Assert.Equal((source, cancellation.Token), result.Value);
    }

    [Fact]
    public async Task Zip_gives_the_values_of_both_sinks_from_one_read()
    {
        var probe = new Probe(Text);

        var result = await StreamSource(probe).Run(Pipelines.Upper.Into(Pipelines.Collect).Zip(Count)).WaitAsync(Guard);

        Assert.Equal(Text.ToUpperInvariant(), Encoding.UTF8.GetString(result.Value.Item1));
        Assert.Equal(probe.Content.LongLength, result.Value.Item2);
        Assert.Equal(1, probe.Opened);
    }

    [Fact]
    public async Task Zip_goes_on_for_the_other_sink_when_one_ends_early()
    {
        var probe = new Probe(Text);

        var result = await StreamSource(probe).Run(Pipelines.First(4).Into(Pipelines.Collect).Zip(Pipelines.Reader)).WaitAsync(Guard);

        Assert.Equal(probe.Content[..4], result.Value.Item1);
        Assert.Equal(probe.Content, result.Value.Item2);
        Assert.Equal(1, probe.Opened);
    }

    [Fact]
    public async Task Zip_stops_the_read_when_both_sinks_have_ended_early()
    {
        var probe = new Probe(Text);

        var result = await StreamSource(probe).Run(Pipelines.First(4).Into(Pipelines.Collect).Zip(Pipelines.First(9).Into(Pipelines.Reader))).WaitAsync(Guard);

        Assert.Equal(probe.Content[..4], result.Value.Item1);
        Assert.Equal(probe.Content[..9], result.Value.Item2);
        Assert.True(probe.Reads < ReadsOfAWholeRead(probe), $"The source was read {probe.Reads} times.");
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task Zip_hands_a_sink_that_reads_one_chunk_at_a_time()
    {
        var probe = new Probe(Text);
        var readsAtEachChunk = new List<int>();
        var watches = Sink.FromReader<int>(async (source, cancellationToken) =>
        {
            await foreach (var _ in source.Chunks.WithCancellation(cancellationToken))
            {
                await Task.Delay(20, cancellationToken);
                readsAtEachChunk.Add(probe.Reads);
            }

            return Result.Success(0);
        });

        await StreamSource(probe).Run(watches.Zip(Count)).WaitAsync(Guard);

        // While the reader holds its chunk n, the source has been asked for chunk n + 1 at most.
        Assert.Equal(probe.Content.Length / Probe.ChunkSize + 1, readsAtEachChunk.Count);
        Assert.All(readsAtEachChunk.Select((reads, index) => reads - index), ahead => Assert.InRange(ahead, 1, 2));
    }

    [Fact]
    public async Task A_sink_that_reads_has_ended_when_the_run_that_feeds_it_fails()
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);
        var ended = false;
        var reader = Sink.FromReader<byte[]>(async (source, cancellationToken) =>
        {
            try
            {
                return Result.Success(await Reads.All(source, cancellationToken));
            }
            finally
            {
                await Task.Yield();
                ended = true;
            }
        });

        var result = await StreamSource(probe).Run(Count.Zip(reader)).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.True(ended);
    }

    [Fact]
    public async Task A_sink_that_reads_and_ignores_its_token_has_ended_when_the_run_that_feeds_it_fails()
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);
        Exception? thrown = null;
        var reader = Sink.FromReader<byte[]>(async (source, _) =>
        {
            thrown = await Reads.Failure(source);
            return Result.Success<byte[]>([]);
        });

        var result = await StreamSource(probe).Run(Count.Zip(reader)).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.IsAssignableFrom<OperationCanceledException>(thrown);
    }

    [Fact]
    public async Task A_sink_that_reads_what_it_is_handed_a_second_time_fails_that_read()
    {
        var readsTwice = Sink.FromReader<byte[]>(async (source, cancellationToken) =>
        {
            await Reads.All(source, cancellationToken);
            return Result.Success(await Reads.All(source, cancellationToken));
        });

        var alone = await ByteSource.FromString(Text).Run(readsTwice).WaitAsync(Guard);
        var zipped = await ByteSource.FromString(Text).Run(readsTwice.Zip(Count)).WaitAsync(Guard);

        Assert.Equal(Text, Encoding.UTF8.GetString(alone.Value));
        Assert.True(zipped.IsFailure);
        Assert.Contains("once", zipped.Error);
    }

    [Fact]
    public async Task Run_and_the_factories_of_sinks_throw_for_a_null_argument()
    {
        var source = ByteSource.FromString(Text);

        Assert.Throws<ArgumentNullException>(() => Sink.Fold<int>(null!, (state, _) => state));
        Assert.Throws<ArgumentNullException>(() => Sink.Fold(() => 0, null!));
        Assert.Throws<ArgumentNullException>(() => Sink.FromReader<int>(null!));
        Assert.Throws<ArgumentNullException>(() => Count.Zip<long, int>(null!));
        Assert.Throws<ArgumentNullException>(() => default(Sink<int>)!.Zip(Count));
        await Assert.ThrowsAsync<ArgumentNullException>(() => source.Run<int>(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => default(IByteSource)!.Run(Count));
    }

    private static IByteSource StreamSource(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize);

    /// <summary>The reads of the stream of a probe that a complete read makes: one per chunk, and the one that finds the end.</summary>
    private static int ReadsOfAWholeRead(Probe probe) => probe.Content.Length / Probe.ChunkSize + 2;

    private static Sink<A> FirstOf<A, B>(Sink<(A, B)> zipped)
    {
        return Sink.FromReader<A>(async (source, cancellationToken) => (await source.Run(zipped, cancellationToken)).Map(both => both.Item1));
    }
}
