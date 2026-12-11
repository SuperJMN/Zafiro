using System.IO.Compression;
using System.Text;

namespace Zafiro.DivineBytes.Pull.Tests;

public class PipeTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    private static readonly Pipe GZip = Pipe.Encode(destination => new GZipStream(destination, CompressionLevel.Fastest));
    private static readonly Pipe UpperThenGZip = Pipelines.Upper.Then(GZip);

    private static readonly Named<Pipe>[] AllPipes =
    [
        new("Identity", Pipe.Identity),
        new("Upper", Pipelines.Upper),
        new("Take(10)", Pipe.Take(10)),
        new("Rechunk(3)", Pipe.Rechunk(3)),
        new("GZip", GZip),
    ];

    private static readonly Named<Sink<byte[]>>[] AllSinks =
    [
        new("a sink of chunks", Pipelines.Collect),
        new("a sink that reads", Pipelines.Reader),
        new("a pipe into a sink", Pipelines.Upper.Into(Pipelines.Collect)),
    ];

    public static TheoryData<Named<Pipe>, Named<Pipe>> PairsOfPipes
    {
        get
        {
            var data = new TheoryData<Named<Pipe>, Named<Pipe>>();
            AllPipes.SelectMany(first => AllPipes.Select(second => (first, second))).ToList().ForEach(pair => data.Add(pair.first, pair.second));
            return data;
        }
    }

    public static TheoryData<Named<Pipe>, Named<Sink<byte[]>>> PipesAndSinks
    {
        get
        {
            var data = new TheoryData<Named<Pipe>, Named<Sink<byte[]>>>();
            AllPipes.SelectMany(pipe => AllSinks.Select(sink => (pipe, sink))).ToList().ForEach(pair => data.Add(pair.pipe, pair.sink));
            return data;
        }
    }

    [Fact]
    public async Task Through_the_identity_gives_the_same_bytes_and_length()
    {
        var probe = new Probe(Text);
        var source = ByteSource.FromStreamFactory(probe.OpenStream, probe.Content.LongLength, Probe.ChunkSize);

        var through = source.Through(Pipe.Identity);

        Assert.Equal(probe.Content, await Reads.All(through));
        Assert.Equal(source.Length, through.Length);
    }

    [Theory]
    [MemberData(nameof(PairsOfPipes))]
    public async Task Through_a_pipe_then_another_gives_the_bytes_of_going_through_one_and_then_the_other(Named<Pipe> first, Named<Pipe> second)
    {
        var source = ByteSource.FromString(Text);

        var composed = await Reads.All(source.Through(first.Value.Then(second.Value)));
        var chained = await Reads.All(source.Through(first.Value).Through(second.Value));

        Assert.NotEmpty(composed);
        Assert.Equal(chained, composed);
    }

    [Theory]
    [MemberData(nameof(PipesAndSinks))]
    public async Task A_pipe_into_a_sink_gives_the_result_of_the_sink_on_the_source_through_the_pipe(Named<Pipe> pipe, Named<Sink<byte[]>> sink)
    {
        var source = ByteSource.FromString(Text);

        var into = await source.Run(pipe.Value.Into(sink.Value)).WaitAsync(Guard);
        var through = await source.Through(pipe.Value).Run(sink.Value).WaitAsync(Guard);

        Assert.NotEmpty(through.Value);
        Assert.Equal(through.Value, into.Value);
    }

    [Fact]
    public async Task A_pipe_held_in_a_static_field_serves_two_sources_twice_each()
    {
        var one = ByteSource.FromString(Text);
        var other = ByteSource.FromString(string.Concat(Enumerable.Repeat("Sphinx of black quartz, judge my vow. ", 5_000)));

        var reads = new[]
        {
            await Reads.All(one.Through(UpperThenGZip)),
            await Reads.All(other.Through(UpperThenGZip)),
            await Reads.All(one.Through(UpperThenGZip)),
            await Reads.All(other.Through(UpperThenGZip)),
        };

        var upperOne = Encoding.UTF8.GetBytes(Text.ToUpperInvariant());
        var upperOther = await Reads.All(other.Through(Pipelines.Upper));
        Assert.Equal(upperOne, GUnzip(reads[0]));
        Assert.Equal(upperOther, GUnzip(reads[1]));
        Assert.Equal(upperOne, GUnzip(reads[2]));
        Assert.Equal(upperOther, GUnzip(reads[3]));
    }

    [Fact]
    public async Task Reads_of_a_source_through_an_encoder_that_overlap_give_the_same_bytes()
    {
        var content = new byte[5 * ByteSource.DefaultChunkSize + 3];
        new Random(196).NextBytes(content);
        var source = ByteSource.FromBytes(content).Through(GZip);

        var reads = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Reads.All(source))));

        Assert.All(reads, read => Assert.Equal(content, GUnzip(read)));
    }

    [Fact]
    public void A_source_through_an_encoder_has_no_length()
    {
        var source = ByteSource.FromString(Text).Through(GZip);

        Assert.False(source.Length.HasValue);
    }

    [Fact]
    public async Task An_encoder_is_disposed_when_the_read_stops_early_after_the_source_is_released()
    {
        var probe = new Probe(Text);
        var releasedAtDisposal = new List<int>();
        var source = ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize)
            .Through(Pipe.Encode(destination => new Encoder(destination, () => releasedAtDisposal.Add(probe.Released))));

        await Reads.FirstChunk(source);

        Assert.Equal([1], releasedAtDisposal);
    }

    [Fact]
    public async Task An_encoder_is_disposed_when_the_source_fails()
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);
        var disposals = 0;
        var source = ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize)
            .Through(Pipe.Encode(destination => new Encoder(destination, () => disposals++)));

        var failure = await Reads.Failure(source);

        Assert.Contains(Probe.Failure, failure?.Message);
        Assert.Equal(1, disposals);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task A_pipe_whose_function_gives_no_source_or_no_encoder_fails_instead_of_yielding_nothing()
    {
        var source = ByteSource.FromString(Text);

        Assert.Throws<InvalidOperationException>(() => source.Through(Pipe.Create(_ => null!)));
        Assert.NotNull(await Reads.Failure(source.Through(Pipe.Encode(_ => null!))));
    }

    [Fact]
    public void Creating_a_pipe_or_applying_one_throws_for_a_null_argument()
    {
        var source = ByteSource.FromString(Text);

        Assert.Throws<ArgumentNullException>(() => Pipe.Create(null!));
        Assert.Throws<ArgumentNullException>(() => Pipe.Encode(null!));
        Assert.Throws<ArgumentNullException>(() => Pipe.Identity.Then(null!));
        Assert.Throws<ArgumentNullException>(() => Pipe.Identity.Into<int>(null!));
        Assert.Throws<ArgumentNullException>(() => source.Through(null!));
        Assert.Throws<ArgumentNullException>(() => default(IByteSource)!.Through(Pipe.Identity));
    }

    private static byte[] GUnzip(byte[] compressed)
    {
        using var decoder = new GZipStream(new MemoryStream(compressed), CompressionMode.Decompress);
        using var plain = new MemoryStream();
        decoder.CopyTo(plain);
        return plain.ToArray();
    }

    /// <summary>An encoder that writes what it is given, and says when it is disposed, once.</summary>
    private sealed class Encoder(Stream destination, Action disposed) : MemoryStream
    {
        private bool isDisposed;

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return destination.WriteAsync(buffer, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (!isDisposed)
            {
                isDisposed = true;
                disposed();
            }

            base.Dispose(disposing);
        }
    }
}
