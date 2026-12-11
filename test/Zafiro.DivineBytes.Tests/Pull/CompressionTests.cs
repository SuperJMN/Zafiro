using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Zafiro.DivineBytes.Pull.Tests;

public class CompressionTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    public static TheoryData<Named<byte[]>> Contents => new(
    [
        new Named<byte[]>("an empty source", []),
        new Named<byte[]>("a small source", Encoding.UTF8.GetBytes(Text)),
        new Named<byte[]>("a source of several chunks", Enumerable.Range(0, 3 * ByteSource.DefaultChunkSize + 17).Select(index => (byte)(index % 251)).ToArray()),
    ]);

    [Theory]
    [MemberData(nameof(Contents))]
    public async Task Compressed_gives_the_raw_deflate_of_the_source(Named<byte[]> content)
    {
        var compressed = await Reads.All(ByteSource.FromBytes(content.Value).Compressed());

        Assert.Equal(content.Value, Decompress(compressed, input => new DeflateStream(input, CompressionMode.Decompress)));
    }

    [Theory]
    [MemberData(nameof(Contents))]
    public async Task Two_reads_of_a_compressed_source_give_the_same_bytes(Named<byte[]> content)
    {
        var source = ByteSource.FromBytes(content.Value).Rechunk(1000).Compressed();

        var first = await Reads.All(source);
        var second = await Reads.All(source);

        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Compressed_compresses_at_the_level_it_is_given()
    {
        var content = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(Text, 100)));

        var stored = await Reads.All(ByteSource.FromBytes(content).Compressed(CompressionLevel.NoCompression));
        var optimal = await Reads.All(ByteSource.FromBytes(content).Compressed(CompressionLevel.Optimal));

        Assert.True(stored.Length > content.Length);
        Assert.True(optimal.Length < content.Length / 10);
    }

    [Fact]
    public async Task A_compressed_source_whose_source_fails_fails_the_read_and_releases_the_source()
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);
        var source = StreamSource(probe).Compressed();

        var failure = await Reads.Failure(source);

        Assert.Equal(Probe.Failure, failure?.Message);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
    }

    [Theory]
    [MemberData(nameof(Contents))]
    public async Task GZip_gives_the_gzip_of_the_source(Named<byte[]> content)
    {
        var compressed = await Reads.All(ByteSource.FromBytes(content.Value).Through(Pipe.GZip()));

        Assert.Equal(content.Value, Decompress(compressed, input => new GZipStream(input, CompressionMode.Decompress)));
    }

    [Theory]
    [MemberData(nameof(Contents))]
    public async Task Inflate_gives_back_what_deflate_compressed(Named<byte[]> content)
    {
        var source = ByteSource.FromBytes(content.Value).Through(Pipe.Deflate().Then(Pipe.Inflate()));

        Assert.Equal(content.Value, await Reads.All(source));
    }

    [Theory]
    [MemberData(nameof(Contents))]
    public async Task GUnzip_gives_back_what_gzip_compressed(Named<byte[]> content)
    {
        var source = ByteSource.FromBytes(content.Value).Through(Pipe.GZip().Then(Pipe.GUnzip()));

        Assert.Equal(content.Value, await Reads.All(source));
    }

    [Fact]
    public async Task Inflate_decodes_what_another_deflater_wrote()
    {
        var content = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(Text, 100)));
        var compressed = Compress(content, output => new DeflateStream(output, CompressionLevel.SmallestSize));

        var decoded = await Reads.All(ByteSource.FromBytes(compressed).Rechunk(7).Through(Pipe.Inflate()));

        Assert.Equal(content, decoded);
    }

    [Fact]
    public async Task Decode_gives_chunks_of_at_most_its_chunk_size()
    {
        var content = Encoding.UTF8.GetBytes(Text);
        var source = ByteSource.FromBytes(content).Compressed().Through(Pipe.Decode(input => new DeflateStream(input, CompressionMode.Decompress), 5));

        var chunks = await Reads.Chunks(source);

        Assert.Equal(content, Reads.Bytes(chunks));
        Assert.All(chunks, chunk => Assert.InRange(chunk.Length, 1, 5));
    }

    [Fact]
    public async Task Inflating_bytes_that_are_not_deflate_fails_the_read_and_releases_the_source()
    {
        var probe = new Probe("this is not deflate at all");
        var source = StreamSource(probe).Through(Pipe.Inflate());

        var failure = await Reads.Failure(source);

        Assert.IsType<InvalidDataException>(failure);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task A_decoder_that_leaves_its_input_open_still_releases_the_source()
    {
        var probe = new Probe(Text);
        var source = StreamSource(probe).Compressed().Through(Pipe.Decode(input => new DeflateStream(input, CompressionMode.Decompress, leaveOpen: true)));

        var decoded = await Reads.All(source);

        Assert.Equal(probe.Content, decoded);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task Concat_compressed_and_hashed_opens_each_part_once()
    {
        var first = new Probe("The quick brown fox ");
        var second = new Probe("jumps over the lazy dog");
        var source = ByteSource.Concat(StreamSource(first), StreamSource(second)).Compressed().Sha256(out var hash);

        var compressed = await Reads.All(source);

        Assert.Equal(Encoding.UTF8.GetBytes(Text), Decompress(compressed, input => new DeflateStream(input, CompressionMode.Decompress)));
        Assert.Equal(SHA256.HashData(compressed), (await hash.WaitAsync(Guard)).Value);
        Assert.Equal(1, first.Opened);
        Assert.Equal(1, second.Opened);
        Assert.Equal(1, first.Released);
        Assert.Equal(1, second.Released);
    }

    [Fact]
    public void A_compression_level_that_does_not_exist_is_refused_when_the_pipe_is_created()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Pipe.Deflate((CompressionLevel)42));
        Assert.Throws<ArgumentOutOfRangeException>(() => Pipe.GZip((CompressionLevel)42));
        Assert.Throws<ArgumentOutOfRangeException>(() => ByteSource.Empty.Compressed((CompressionLevel)42));
    }

    [Fact]
    public void Decode_refuses_no_decoder_and_a_chunk_size_that_is_not_positive()
    {
        Assert.Throws<ArgumentNullException>(() => Pipe.Decode(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => Pipe.Decode(input => input, 0));
    }

    private static IByteSource StreamSource(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize);

    private static byte[] Decompress(byte[] compressed, Func<Stream, Stream> decoder)
    {
        using var decoding = decoder(new MemoryStream(compressed));
        using var output = new MemoryStream();
        decoding.CopyTo(output);
        return output.ToArray();
    }

    private static byte[] Compress(byte[] content, Func<Stream, Stream> encoder)
    {
        using var output = new MemoryStream();
        using (var encoding = encoder(output))
        {
            encoding.Write(content);
        }

        return output.ToArray();
    }
}
