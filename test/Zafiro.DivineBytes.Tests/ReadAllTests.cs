using System.Runtime.CompilerServices;
using System.Text;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Tests;

/// <summary>
/// <c>ReadAll</c> gives the bytes a read yields, whatever the source says of its length, and <c>ReadAllText</c>
/// decodes them.
/// </summary>
public class ReadAllTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);
    private static readonly byte[] Content = Encoding.UTF8.GetBytes(Text);

    public static TheoryData<Named<IByteSource>> Sources => new(
    [
        new Named<IByteSource>("a right length", Stated(Content.Length)),
        new Named<IByteSource>("no length", Stated(Maybe<long>.None)),
        new Named<IByteSource>("a length one too large", Stated(Content.Length + 1)),
        new Named<IByteSource>("a length one too small", Stated(Content.Length - 1)),
        new Named<IByteSource>("a length of zero", Stated(0)),
        new Named<IByteSource>("many chunks of one byte", ByteSource.FromChunks(_ => OneByteAtATime(Content))),
    ]);

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task Gives_the_bytes_the_read_yields(Named<IByteSource> source)
    {
        var result = await source.Value.ReadAll().WaitAsync(Guard);

        Assert.Equal(Content, result.Value);
    }

    [Fact]
    public async Task Gives_no_bytes_for_an_empty_source()
    {
        var result = await ByteSource.Empty.ReadAll().WaitAsync(Guard);

        Assert.Empty(result.Value);
    }

    [Fact]
    public async Task A_failing_source_is_the_failure_once_it_is_released()
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);

        var result = await ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize).ReadAll().WaitAsync(Guard);

        Assert.Contains(Probe.Failure, result.Error);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task Each_read_gives_its_own_array()
    {
        var source = ByteSource.FromBytes(Content);

        var first = (await source.ReadAll().WaitAsync(Guard)).Value;
        var second = (await source.ReadAll().WaitAsync(Guard)).Value;
        first[0] = 0;

        Assert.Equal(Content, second);
    }

    [Fact]
    public async Task Sink_ToArray_gives_the_bytes_of_a_read_fed_through_a_pipe_under_a_zip_and_a_tee()
    {
        var source = Stated(Content.Length);

        var zipped = await source.Run(Pipe.Identity.Into(Sink.ToArray).Zip(Sink.ToArray)).WaitAsync(Guard);
        var teed = source.Tee(Pipe.Identity.Into(Sink.ToArray), out var tee);
        await teed.ReadAll().WaitAsync(Guard);

        Assert.Equal(Content, zipped.Value.Item1);
        Assert.Equal(Content, zipped.Value.Item2);
        Assert.Equal(Content, (await tee.WaitAsync(Guard)).Value);
    }

    [Fact]
    public async Task ReadAllText_decodes_with_the_given_encoding()
    {
        const string text = "Pingüino: 𝄞";

        var result = await ByteSource.FromBytes(Encoding.Unicode.GetBytes(text)).ReadAllText(Encoding.Unicode).WaitAsync(Guard);

        Assert.Equal(text, result.Value);
    }

    [Fact]
    public async Task ReadAllText_decodes_UTF8_by_default()
    {
        const string text = "Pingüino: 𝄞";

        var result = await ByteSource.FromBytes(Encoding.UTF8.GetBytes(text)).ReadAllText().WaitAsync(Guard);

        Assert.Equal(text, result.Value);
    }

    [Fact]
    public async Task ReadAllText_of_a_failing_source_is_the_failure()
    {
        var result = await ByteSource.Failed("boom").ReadAllText().WaitAsync(Guard);

        Assert.Equal("boom", result.Error);
    }

    /// <summary>The content in chunks of 4 bytes, with a stated length that nothing checks.</summary>
    private static IByteSource Stated(Maybe<long> length) => new Unchecked(length);

    private static IByteSource Stated(long length) => Stated(Maybe.From(length));

    /// <summary>A source written by hand, as a consumer may write one: no factory of the library checks its length.</summary>
    private sealed class Unchecked(Maybe<long> length) : IByteSource
    {
        public IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks => OneByteAtATime(Content, 4);

        public Maybe<long> Length => length;
    }

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> OneByteAtATime(byte[] content, int size = 1)
    {
        for (var offset = 0; offset < content.Length; offset += size)
        {
            await Task.Yield();
            yield return content.AsMemory(offset, Math.Min(size, content.Length - offset));
        }
    }
}
