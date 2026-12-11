using System.Text;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull.Tests;

public class BroadcastTests
{
    private const string SinkFailure = "the sink failed";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    /// <summary>Content of many chunks, so that a read that runs ahead of a stalled sink shows in the reads of the source.</summary>
    private static readonly string Text = string.Concat(Enumerable.Repeat("The quick brown fox jumps over the lazy dog. ", 40));

    private static readonly Sink<long> Count = Sink.Fold(() => 0L, (count, bytes) => count + bytes.Length);

    [Fact]
    public async Task Two_sinks_get_the_bytes_of_one_open_of_the_source_released_when_the_call_returns()
    {
        var probe = new Probe(Text);

        var result = await StreamSource(probe).Broadcast(Pipelines.Collect, Pipelines.Reader).WaitAsync(Guard);

        Assert.Equal(probe.Content, result.Value.Item1);
        Assert.Equal(probe.Content, result.Value.Item2);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task Three_sinks_get_the_bytes_of_one_open_of_the_source_released_when_the_call_returns()
    {
        var probe = new Probe(Text);

        var result = await StreamSource(probe).Broadcast(Pipelines.Collect, Pipelines.Upper.Into(Pipelines.Reader), Count).WaitAsync(Guard);

        Assert.Equal(probe.Content, result.Value.Item1);
        Assert.Equal(Text.ToUpperInvariant(), Encoding.UTF8.GetString(result.Value.Item2));
        Assert.Equal(probe.Content.LongLength, result.Value.Item3);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task A_sink_stalled_on_its_first_chunk_leaves_the_source_read_at_most_one_chunk_further()
    {
        var probe = new Probe(Text);
        var gate = new Gate();
        using var cancellation = new CancellationTokenSource();

        var broadcast = StreamSource(probe).Broadcast(Pipelines.Collect, Sink.To(gate), Pipelines.Reader, cancellation.Token);
        await gate.Waiting.WaitAsync(Guard);
        var readsWhenStalled = probe.Reads;
        cancellation.Cancel();
        var result = await broadcast.WaitAsync(Guard);

        Assert.InRange(readsWhenStalled, 1, 2);
        Assert.InRange(probe.Reads, 1, 2);
        Assert.True(result.IsFailure);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task A_sink_that_fails_fails_the_call_and_the_other_sinks_stop_before_the_end_of_the_source()
    {
        var probe = new Probe(Text);
        var ended = false;
        var reader = Sink.FromReader<byte[]>(async (source, cancellationToken) =>
        {
            try
            {
                return Result.Success(await Reads.All(source, cancellationToken));
            }
            finally
            {
                ended = true;
            }
        });

        var result = await StreamSource(probe).Broadcast(Count, FailsAtItsSecondChunk, reader).WaitAsync(Guard);

        Assert.Contains(SinkFailure, result.Error);
        Assert.True(ended);
        Assert.True(probe.Reads < probe.Content.Length / Probe.ChunkSize, $"The source was read {probe.Reads} times.");
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task A_source_that_fails_fails_the_call_once_it_is_released()
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);

        var result = await StreamSource(probe).Broadcast(Count, Pipelines.Reader).WaitAsync(Guard);

        Assert.Contains(Probe.Failure, result.Error);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task Broadcast_throws_for_a_null_argument()
    {
        var source = ByteSource.FromString(Text);

        await Assert.ThrowsAsync<ArgumentNullException>(() => default(IByteSource)!.Broadcast(Count, Count));
        await Assert.ThrowsAsync<ArgumentNullException>(() => source.Broadcast<long, long>(null!, Count));
        await Assert.ThrowsAsync<ArgumentNullException>(() => source.Broadcast<long, long>(Count, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => source.Broadcast<long, long, long>(Count, Count, null!));
    }

    private static Sink<int> FailsAtItsSecondChunk => Sink.Fold(() => 0, (chunks, _) => chunks < 1 ? chunks + 1 : throw new IOException(SinkFailure));

    private static IByteSource StreamSource(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize);
}
