using System.Runtime.CompilerServices;

namespace Zafiro.DivineBytes.Pull.Tests;

public class RechunkTests
{
    private static readonly byte[] Content = Enumerable.Range(0, 1000).Select(value => (byte)value).ToArray();

    public static TheoryData<Named<Func<IByteSource, int, IByteSource>>> Rechunks => new(
    [
        new Named<Func<IByteSource, int, IByteSource>>("Rechunk", (source, size) => source.Rechunk(size)),
        new Named<Func<IByteSource, int, IByteSource>>("Through Pipe.Rechunk", (source, size) => source.Through(Pipe.Rechunk(size))),
    ]);

    [Theory]
    [MemberData(nameof(Rechunks))]
    public async Task Joins_many_small_chunks_into_chunks_of_the_size_and_a_shorter_last_one(Named<Func<IByteSource, int, IByteSource>> rechunk)
    {
        var source = InChunksOf(3);

        var chunks = await Reads.Chunks(rechunk.Value(source, 64));

        Assert.Equal([.. Enumerable.Repeat(64, 15), 40], chunks.Select(chunk => chunk.Length));
        Assert.Equal(Content, Reads.Bytes(chunks));
    }

    [Theory]
    [MemberData(nameof(Rechunks))]
    public async Task Splits_one_large_chunk_into_chunks_of_the_size_and_a_shorter_last_one(Named<Func<IByteSource, int, IByteSource>> rechunk)
    {
        var source = ByteSource.FromBytes(Content);

        var chunks = await Reads.Chunks(rechunk.Value(source, 300));

        Assert.Equal([300, 300, 300, 100], chunks.Select(chunk => chunk.Length));
        Assert.Equal(Content, Reads.Bytes(chunks));
    }

    [Fact]
    public async Task Gives_chunks_of_the_size_from_chunks_of_sizes_that_do_not_divide_it()
    {
        var source = InChunksOf(7, 100, 1, 250);

        var chunks = await Reads.Chunks(source.Rechunk(64));

        Assert.Equal([.. Enumerable.Repeat(64, 15), 40], chunks.Select(chunk => chunk.Length));
        Assert.Equal(Content, Reads.Bytes(chunks));
    }

    [Fact]
    public async Task Of_an_empty_source_is_empty()
    {
        var chunks = await Reads.Chunks(ByteSource.Empty.Rechunk(64));

        Assert.Empty(chunks);
    }

    [Fact]
    public void Keeps_the_length()
    {
        Assert.Equal(Content.LongLength, ByteSource.FromBytes(Content).Rechunk(64).Length.Value);
    }

    [Fact]
    public void Rejects_a_size_that_is_not_positive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Pipe.Rechunk(0));
    }

    /// <summary>The content in chunks whose sizes repeat <paramref name="sizes"/>.</summary>
    private static IByteSource InChunksOf(params int[] sizes)
    {
        return ByteSource.FromChunks(Read, Content.LongLength);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            for (int offset = 0, index = 0; offset < Content.Length; index++)
            {
                var size = Math.Min(sizes[index % sizes.Length], Content.Length - offset);
                yield return Content.AsMemory(offset, size);
                offset += size;
            }
        }
    }
}
