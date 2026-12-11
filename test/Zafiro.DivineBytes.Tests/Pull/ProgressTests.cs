using System.Reactive;

namespace Zafiro.DivineBytes.Pull.Tests;

public class ProgressTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";

    [Fact]
    public async Task Progress_reports_the_bytes_read_so_far_after_each_chunk()
    {
        var probe = new Probe(Text);
        var reported = new List<long>();
        var source = StreamSource(probe).Progress(Observer.Create<long>(reported.Add));

        var passed = await Reads.All(source);

        Assert.Equal(probe.Content, passed);
        Assert.Equal(RunningTotals(probe), reported);
    }

    [Fact]
    public async Task A_second_read_reports_again_from_zero()
    {
        var probe = new Probe(Text);
        var reported = new List<long>();
        var source = StreamSource(probe).Progress(Observer.Create<long>(reported.Add));

        await Reads.All(source);
        await Reads.All(source);

        Assert.Equal(RunningTotals(probe).Concat(RunningTotals(probe)), reported);
    }

    [Fact]
    public async Task Progress_never_completes_nor_fails_its_observer()
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);
        var ended = false;
        var source = StreamSource(probe).Progress(Observer.Create<long>(_ => { }, _ => ended = true, () => ended = true));

        await Reads.Failure(source);
        await Reads.All(ByteSource.FromString(Text).Progress(Observer.Create<long>(_ => { }, _ => ended = true, () => ended = true)));

        Assert.False(ended);
    }

    [Fact]
    public async Task The_observable_of_progress_is_shared_by_the_reads_and_subscribing_to_it_reads_nothing()
    {
        var probe = new Probe(Text);
        var reported = new List<long>();
        var source = StreamSource(probe).Progress(out var bytesRead);

        using (bytesRead.Subscribe(reported.Add))
        {
            Assert.Equal(0, probe.Opened);
            await Reads.All(source);
            await Reads.All(source);
        }

        Assert.Equal(RunningTotals(probe).Concat(RunningTotals(probe)), reported);
    }

    private static IByteSource StreamSource(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize);

    private static IEnumerable<long> RunningTotals(Probe probe)
    {
        for (long total = Probe.ChunkSize; total < probe.Content.Length; total += Probe.ChunkSize)
        {
            yield return total;
        }

        yield return probe.Content.Length;
    }
}
