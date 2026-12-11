using System.Reactive.Linq;
using System.Text;
using RxByteSource = Zafiro.DivineBytes.ByteSource;

namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>
/// <see cref="IByteSource.Chunks"/> of a source that only has <see cref="IByteSource.Bytes"/>: the sources of
/// the Rx core, until the cut.
/// </summary>
public class BridgedChunksTests
{
    private static readonly byte[] Content = Encoding.UTF8.GetBytes("The quick brown fox jumps over the lazy dog");

    public static TheoryData<string, IByteSource> SourcesOfTheRxCore => new()
    {
        { "FromBytes", RxByteSource.FromBytes(Content, 8) },
        { "FromStreamFactory", RxByteSource.FromStreamFactory(() => new MemoryStream(Content), 8) },
        { "FromByteObservable", RxByteSource.FromByteObservable(Content.Chunk(8).ToObservable()) },
    };

    [Theory]
    [MemberData(nameof(SourcesOfTheRxCore))]
    public async Task Every_read_of_the_chunks_yields_the_bytes_of_the_source(string name, IByteSource source)
    {
        var first = await Reads.All(source);
        var second = await Reads.All(source);

        Assert.Equal(Content, first);
        Assert.Equal(Content, second);
        Assert.NotEmpty(name);
    }

    [Theory]
    [MemberData(nameof(SourcesOfTheRxCore))]
    public async Task A_pipe_a_sink_and_a_tee_serve_a_source_of_the_rx_core(string name, IByteSource source)
    {
        var teed = source.Through(Pipelines.Upper).Tee(Pipelines.Collect, out var seen);

        var run = await teed.Run(Pipelines.Reader.Zip(Pipelines.Collect));

        var upper = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Content).ToUpperInvariant());
        Assert.Equal(upper, run.Value.Item1);
        Assert.Equal(upper, run.Value.Item2);
        Assert.Equal(upper, (await seen).Value);
        Assert.NotEmpty(name);
    }

    [Fact]
    public async Task Run_returns_what_a_source_of_the_rx_core_fails_with()
    {
        var source = RxByteSource.FromByteObservable(Observable.Throw<byte[]>(new IOException("the disk failed")));

        var result = await source.Run(Pipelines.Collect);

        Assert.Equal("the disk failed", result.Error);
    }

    [Fact]
    public async Task A_read_yields_the_bytes_of_the_source_whatever_its_length_says_as_its_bytes_do()
    {
        var source = RxByteSource.FromByteObservable(Observable.Return<byte[]>([1, 2, 3]), 5);

        var run = await source.Run(Sink.ToArray);

        Assert.Equal([1, 2, 3], run.Value);
    }

    [Fact]
    public async Task A_read_throws_what_the_source_fails_with()
    {
        var source = RxByteSource.FromByteObservable(Observable.Throw<byte[]>(new IOException("the disk failed")));

        var failure = await Reads.Failure(source);

        Assert.IsType<IOException>(failure);
        Assert.Equal("the disk failed", failure.Message);
    }

    [Fact]
    public async Task A_read_drops_the_empty_arrays_of_the_source()
    {
        byte[][] arrays = [[], [1, 2], [], [3]];
        var source = RxByteSource.FromByteObservable(arrays.ToObservable());

        var chunks = await Reads.Chunks(source);

        Assert.Equal([2, 1], chunks.Select(chunk => chunk.Length));
        Assert.Equal([1, 2, 3], Reads.Bytes(chunks));
    }

    [Fact]
    public async Task A_read_whose_token_is_already_cancelled_does_not_subscribe()
    {
        var subscribed = false;
        var source = RxByteSource.FromByteObservable(Observable.Defer(() =>
        {
            subscribed = true;
            return Observable.Return<byte[]>([1]);
        }));

        var failure = await Reads.Failure(source, new CancellationToken(canceled: true));

        Assert.IsAssignableFrom<OperationCanceledException>(failure);
        Assert.False(subscribed);
    }

    [Fact]
    public async Task A_read_that_stops_early_has_disposed_its_subscription_when_its_await_returns()
    {
        var disposed = false;
        var source = RxByteSource.FromByteObservable(Observable.Create<byte[]>(observer =>
        {
            observer.OnNext([1]);
            return () => disposed = true;
        }));

        var firstChunk = await Reads.FirstChunk(source);

        Assert.Equal([1], firstChunk);
        Assert.True(disposed);
    }
}
