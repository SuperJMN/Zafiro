using System.Runtime.CompilerServices;
using System.Text;

namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>
/// <c>Lines()</c> and <c>ByteSource.FromLines</c>, the edges between bytes and text lines: a source read as the
/// lines a <see cref="StreamReader"/> gives, as it is enumerated, and lines written back as a source.
/// </summary>
public class LinesTests
{
    private const string Text = "line 01\nline 02\nline 03\nline 04\n";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    public static TheoryData<string, int> TextsInChunks => new()
    {
        { "one\ntwo\nthree\n", 64 },
        { "one\r\ntwo\r\nthree\r\n", 64 },
        { "one\rtwo\r\n\nthree", 64 },
        { "one\ntwo\nlast without terminator", 64 },
        { "", 64 },
        { "\n\n", 64 },
        { "a line longer than a chunk\r\nand another one", 3 },
        { "a\r\nb", 2 },
        { "año\n€uro\r\n𝄞 clef", 1 },
        { "año\n€uro\r\n𝄞 clef", 2 },
    };

    [Theory]
    [MemberData(nameof(TextsInChunks))]
    public async Task Gives_the_lines_a_StreamReader_gives(string text, int chunkSize)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var source = ByteSource.FromStreamFactory(() => new MemoryStream(bytes), chunkSize: chunkSize);

        var lines = await All(source.Lines());

        Assert.Equal(ReaderLines(bytes, Encoding.UTF8), lines);
    }

    public static TheoryData<Encoding, int> EncodingsInChunks => new()
    {
        { Encoding.UTF8, 1 },
        { Encoding.Unicode, 1 },
        { Encoding.BigEndianUnicode, 1 },
        { Encoding.UTF32, 1 },
        { Encoding.UTF32, 3 },
    };

    [Theory]
    [MemberData(nameof(EncodingsInChunks))]
    public async Task Decodes_with_its_encoding_and_skips_its_preamble_however_the_chunks_split_it(Encoding encoding, int chunkSize)
    {
        var bytes = encoding.GetPreamble().Concat(encoding.GetBytes("ñu\r\n€\n")).ToArray();
        var source = ByteSource.FromStreamFactory(() => new MemoryStream(bytes), chunkSize: chunkSize);

        var lines = await All(source.Lines(encoding));

        Assert.Equal(["ñu", "€"], lines);
    }

    public static TheoryData<Encoding, int> ForeignPreamblesInChunks => new()
    {
        { Encoding.Unicode, 1 },
        { Encoding.BigEndianUnicode, 1 },
        { Encoding.UTF32, 1 },
        { Encoding.UTF32, 2 },
        { Encoding.UTF32, 3 },
    };

    [Theory]
    [MemberData(nameof(ForeignPreamblesInChunks))]
    public async Task Gives_the_same_lines_however_the_chunks_split_the_preamble_of_another_encoding(Encoding written, int chunkSize)
    {
        var bytes = written.GetPreamble().Concat(written.GetBytes("ab\r\ncd")).ToArray();
        var whole = ByteSource.FromBytes(bytes);
        var split = ByteSource.FromStreamFactory(() => new MemoryStream(bytes), chunkSize: chunkSize);

        var lines = await All(split.Lines());

        Assert.Equal(await All(whole.Lines()), lines);
    }

    [Fact]
    public async Task Reads_the_source_again_on_every_enumeration()
    {
        var probe = new Probe(Text);
        var lines = StreamSource(probe).Lines();

        var first = await All(lines);
        var second = await All(lines);

        Assert.Equal(["line 01", "line 02", "line 03", "line 04"], first);
        Assert.Equal(first, second);
        Assert.Equal((2, 2), (probe.Opened, probe.Released));
    }

    [Fact]
    public void Reads_nothing_until_it_is_enumerated()
    {
        var probe = new Probe(Text);

        _ = StreamSource(probe).Lines().GetAsyncEnumerator();

        Assert.Equal(0, probe.Opened);
    }

    [Fact]
    public async Task Reads_the_source_only_as_far_as_the_lines_it_gave()
    {
        var probe = new Probe(Text);

        await using var lines = StreamSource(probe).Lines().GetAsyncEnumerator();
        Assert.True(await lines.MoveNextAsync().AsTask().WaitAsync(Guard));

        Assert.Equal("line 01", lines.Current);
        Assert.Equal(1, probe.Reads);
    }

    [Fact]
    public async Task Stopping_early_releases_the_source_before_the_loop_ends()
    {
        var probe = new Probe(Text);

        await StopAtTheFirstLine(StreamSource(probe).Lines()).WaitAsync(Guard);

        Assert.Equal((1, 1), (probe.Opened, probe.Released));
    }

    [Fact]
    public async Task A_failed_read_throws_from_the_loop_with_the_source_released()
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);
        var given = new List<string>();

        var failure = await Record.ExceptionAsync(() => Collect(StreamSource(probe).Lines(), given).WaitAsync(Guard));

        var thrown = Assert.IsType<IOException>(failure);
        Assert.Equal(Probe.Failure, thrown.Message);
        Assert.Equal(["line 01"], given);
        Assert.Equal((1, 1), (probe.Opened, probe.Released));
    }

    [Fact]
    public async Task Cancelling_the_enumeration_throws_from_the_loop_with_the_source_released()
    {
        var probe = new Probe(Text);
        using var cancellation = new CancellationTokenSource();

        var failure = await Record.ExceptionAsync(() => CancelAfterTheFirstLine(StreamSource(probe).Lines(), cancellation).WaitAsync(Guard));

        Assert.IsAssignableFrom<OperationCanceledException>(failure);
        Assert.Equal((1, 1), (probe.Opened, probe.Released));
    }

    [Fact]
    public async Task FromLines_read_as_lines_gives_back_the_lines()
    {
        string[] lines = ["first", "", "ñandú €", "last"];

        var read = await All(DivineBytes.ByteSource.FromLines(Async(lines)).Lines());

        Assert.Equal(lines, read);
    }

    [Fact]
    public async Task FromLines_encodes_each_line_followed_by_the_new_line_in_the_encoding()
    {
        var source = DivineBytes.ByteSource.FromLines(Async(["über", "ñu"]), Encoding.Unicode, "\r\n");

        var bytes = await Reads.All(source);

        Assert.Equal(Encoding.Unicode.GetBytes("über\r\nñu\r\n"), bytes);
        Assert.Equal(["über", "ñu"], await All(source.Lines(Encoding.Unicode)));
    }

    [Fact]
    public async Task FromLines_of_no_lines_is_empty()
    {
        var bytes = await Reads.All(DivineBytes.ByteSource.FromLines(Async([])));

        Assert.Empty(bytes);
    }

    private static IByteSource StreamSource(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize);

    private static string[] ReaderLines(byte[] bytes, Encoding encoding)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), encoding);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        return lines.ToArray();
    }

    private static async Task<string[]> All(IAsyncEnumerable<string> lines)
    {
        var given = new List<string>();
        await Collect(lines, given).WaitAsync(Guard);
        return given.ToArray();
    }

    private static async Task Collect(IAsyncEnumerable<string> lines, List<string> given)
    {
        await foreach (var line in lines)
        {
            given.Add(line);
        }
    }

    private static async Task StopAtTheFirstLine(IAsyncEnumerable<string> lines)
    {
        await foreach (var _ in lines)
        {
            break;
        }
    }

    private static async Task CancelAfterTheFirstLine(IAsyncEnumerable<string> lines, CancellationTokenSource cancellation)
    {
        await foreach (var _ in lines.WithCancellation(cancellation.Token))
        {
            cancellation.Cancel();
        }
    }

    private static async IAsyncEnumerable<string> Async(IEnumerable<string> lines, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var line in lines)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return line;
        }
    }
}
