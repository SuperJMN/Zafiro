using System.IO.Abstractions;
using System.Runtime.CompilerServices;
using System.Text;

namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>
/// The sources of this solution that decorate another (a name, a path, Unix metadata) read it through its own
/// <see cref="IByteSource.Chunks"/>, so a pull source behind them keeps its backpressure and its release.
/// </summary>
public class DecoratorTests
{
    public static TheoryData<string, Func<IByteSource, IByteSource>> Decorators => new()
    {
        { "Resource", inner => new Resource("content", inner) },
        { "NamedByteSource", inner => Obsolete(inner) },
        { "ResourceWithPath", inner => new ResourceWithPath(new Path("folder"), new Resource("content", inner)) },
        { "UnixFile", inner => new Unix.UnixFile(new Resource("content", inner), Unix.Permission.OwnerRead, 0) },
    };

    [Theory]
    [MemberData(nameof(Decorators))]
    public async Task A_read_that_stops_after_one_chunk_takes_one_chunk_of_the_inner_source_and_has_released_it(string name, Func<IByteSource, IByteSource> decorate)
    {
        var inner = new Endless();

        await using (var read = decorate(inner.Source).Chunks.GetAsyncEnumerator())
        {
            Assert.True(await read.MoveNextAsync());
        }

        Assert.Equal(1, inner.HandedOut);
        Assert.True(inner.Released);
        Assert.NotEmpty(name);
    }

    [Fact]
    public async Task A_file_of_a_directory_container_reads_the_bytes_of_the_file()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var content = Encoding.UTF8.GetBytes("The quick brown fox jumps over the lazy dog");
            await File.WriteAllBytesAsync(global::System.IO.Path.Combine(directory.FullName, "fox.txt"), content);
            var container = new DivineBytes.System.IO.DirectoryContainer(new FileSystem().DirectoryInfo.New(directory.FullName));

            var bytes = await Reads.All(container.Resources.Single());

            Assert.Equal(content, bytes);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

#pragma warning disable CS0618 // The obsolete subclass of Resource is a decorator until the cut.
    private static IByteSource Obsolete(IByteSource inner) => new NamedByteSource("content", inner);
#pragma warning restore CS0618

    /// <summary>A pull source that hands out chunks for as long as it is read, and records when its read ends.</summary>
    private sealed class Endless
    {
        private int handedOut;
        private volatile bool released;

        public IByteSource Source => ByteSource.FromChunks(Read);

        public int HandedOut => Volatile.Read(ref handedOut);

        public bool Released => released;

#pragma warning disable CS1998 // Each chunk is ready at once: the source never waits.
        private async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            try
            {
                while (true)
                {
                    Interlocked.Increment(ref handedOut);
                    yield return new byte[] { 1, 2, 3 };
                }
            }
            finally
            {
                released = true;
            }
        }
#pragma warning restore CS1998
    }
}
