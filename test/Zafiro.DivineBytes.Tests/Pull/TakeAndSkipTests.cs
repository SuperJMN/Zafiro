using System.Text;

namespace Zafiro.DivineBytes.Pull.Tests;

public class TakeAndSkipTests
{
    private const string Text = "abcdefghijkl";
    private const int ChunkSize = 4;

    public static TheoryData<Named<Func<IByteSource, long, IByteSource>>> Takes => new(
    [
        new Named<Func<IByteSource, long, IByteSource>>("Take", (source, bytes) => source.Take(bytes)),
        new Named<Func<IByteSource, long, IByteSource>>("Through Pipe.Take", (source, bytes) => source.Through(Pipe.Take(bytes))),
    ]);

    public static TheoryData<Named<Func<IByteSource, long, IByteSource>>> Skips => new(
    [
        new Named<Func<IByteSource, long, IByteSource>>("Skip", (source, bytes) => source.Skip(bytes)),
        new Named<Func<IByteSource, long, IByteSource>>("Through Pipe.Skip", (source, bytes) => source.Through(Pipe.Skip(bytes))),
    ]);

    [Theory]
    [InlineData(0, "", 0)]
    [InlineData(2, "ab", 1)]
    [InlineData(4, "abcd", 1)]
    [InlineData(6, "abcdef", 2)]
    [InlineData(12, "abcdefghijkl", 3)]
    [InlineData(20, "abcdefghijkl", 4)]
    public async Task Take_gives_the_first_bytes_and_reads_the_source_up_to_the_chunk_that_holds_the_last(long bytes, string expected, int streamReads)
    {
        var probe = new Probe(Text);

        var taken = await Reads.All(Chunked(probe).Take(bytes));

        Assert.Equal(expected, Encoding.UTF8.GetString(taken));
        Assert.Equal(streamReads, probe.Reads);
        Assert.Equal(probe.Opened, probe.Released);
    }

    [Theory]
    [MemberData(nameof(Takes))]
    public async Task Take_of_0_opens_nothing(Named<Func<IByteSource, long, IByteSource>> take)
    {
        var probe = new Probe(Text);

        var taken = await Reads.All(take.Value(Chunked(probe), 0));

        Assert.Empty(taken);
        Assert.Equal(0, probe.Opened);
    }

    [Theory]
    [MemberData(nameof(Takes))]
    public async Task Take_releases_the_source_once_it_has_its_bytes(Named<Func<IByteSource, long, IByteSource>> take)
    {
        var probe = new Probe(Text);
        var taken = take.Value(Chunked(probe), 6);

        await using (var read = taken.Chunks.GetAsyncEnumerator())
        {
            Assert.True(await read.MoveNextAsync());
            Assert.True(await read.MoveNextAsync());
            Assert.False(await read.MoveNextAsync());
            Assert.Equal(1, probe.Released);
        }

        Assert.Equal(2, probe.Reads);
    }

    [Theory]
    [InlineData(0, "abcdefghijkl")]
    [InlineData(2, "cdefghijkl")]
    [InlineData(4, "efghijkl")]
    [InlineData(6, "ghijkl")]
    [InlineData(12, "")]
    [InlineData(20, "")]
    public async Task Skip_gives_the_bytes_after_the_first(long bytes, string expected)
    {
        var probe = new Probe(Text);

        var rest = await Reads.All(Chunked(probe).Skip(bytes));

        Assert.Equal(expected, Encoding.UTF8.GetString(rest));
        Assert.Equal(1, probe.Released);
    }

    [Theory]
    [MemberData(nameof(Skips))]
    public async Task Skip_through_its_pipe_gives_the_same_bytes(Named<Func<IByteSource, long, IByteSource>> skip)
    {
        var probe = new Probe(Text);

        var rest = await Reads.All(skip.Value(Chunked(probe), 6));

        Assert.Equal("ghijkl", Encoding.UTF8.GetString(rest));
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(12, 12)]
    [InlineData(20, 12)]
    public void Take_has_the_smaller_of_the_length_and_the_bytes(long bytes, long length)
    {
        var source = ByteSource.FromString(Text);

        Assert.Equal(length, source.Take(bytes).Length.Value);
    }

    [Theory]
    [InlineData(5, 7)]
    [InlineData(12, 0)]
    [InlineData(20, 0)]
    public void Skip_has_the_length_that_is_left(long bytes, long length)
    {
        var source = ByteSource.FromString(Text);

        Assert.Equal(length, source.Skip(bytes).Length.Value);
    }

    [Fact]
    public void Take_and_Skip_of_a_source_without_a_length_have_none()
    {
        var source = Chunked(new Probe(Text));

        Assert.False(source.Take(4).Length.HasValue);
        Assert.False(source.Skip(4).Length.HasValue);
    }

    [Fact]
    public void Take_and_Skip_reject_a_negative_count()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Pipe.Take(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Pipe.Skip(-1));
    }

    private static IByteSource Chunked(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: ChunkSize);
}
