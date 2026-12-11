namespace Zafiro.DivineBytes.Pull.Tests;

public class CountTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Count_of_a_source_with_a_length_gives_it_without_reading()
    {
        var probe = new Probe(Text);
        var source = ByteSource.FromStreamFactory(probe.OpenStream, 1000, Probe.ChunkSize);

        var count = await source.Count();

        Assert.Equal(1000, count.Value);
        Assert.Equal(0, probe.Opened);
    }

    [Fact]
    public async Task Count_of_a_source_without_a_length_reads_it()
    {
        var probe = new Probe(Text);

        var count = await StreamSource(probe).Count();

        Assert.Equal(probe.Content.LongLength, count.Value);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task Count_of_a_read_that_fails_is_that_failure()
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);

        var count = await StreamSource(probe).Count();

        Assert.Contains(Probe.Failure, count.Error);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task Count_passing_through_gives_the_bytes_of_the_read()
    {
        var probe = new Probe(Text);
        var source = StreamSource(probe).Count(out var bytes);

        var passed = await Reads.All(source);

        Assert.Equal(probe.Content, passed);
        Assert.Equal(probe.Content.LongLength, (await bytes.WaitAsync(Guard)).Value);
    }

    [Fact]
    public async Task A_read_abandoned_early_completes_the_pass_through_count_as_a_failure_also_when_the_source_has_a_length()
    {
        var probe = new Probe(Text);
        var source = ByteSource.FromStreamFactory(probe.OpenStream, probe.Content.LongLength, Probe.ChunkSize).Count(out var bytes);

        await Reads.FirstChunk(source);

        Assert.True((await bytes.WaitAsync(Guard)).IsFailure);
    }

    [Fact]
    public async Task The_count_sink_counts_bytes_not_chunks()
    {
        var count = await ByteSource.FromString(Text).Rechunk(3).Run(Sink.Count);

        Assert.Equal(Text.Length, count.Value);
    }

    private static IByteSource StreamSource(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize);
}
