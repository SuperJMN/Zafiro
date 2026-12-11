using System.Runtime.CompilerServices;

namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>
/// The sources of this solution that decorate another (a name, a path, Unix metadata) read it through its own
/// <see cref="IByteSource.Chunks"/>, so a pull source behind them keeps its backpressure and its release.
/// </summary>
public class DecoratorTests
{
    public static TheoryData<Named<Func<IByteSource, IByteSource>>> Decorators => new(
    [
        new("Resource", inner => new Resource("content", inner)),
        new("NamedByteSource", inner => Obsolete(inner)),
        new("ResourceWithPath", inner => new ResourceWithPath(new Path("folder"), new Resource("content", inner))),
        new("UnixFile", inner => new Unix.UnixFile(new Resource("content", inner), Unix.Permission.OwnerRead, 0)),
    ]);

    [Theory]
    [MemberData(nameof(Decorators))]
    public async Task A_read_that_stops_after_one_chunk_takes_one_chunk_of_the_inner_source_and_has_released_it(Named<Func<IByteSource, IByteSource>> decorate)
    {
        var inner = new Endless();

        await using (var read = decorate.Value(inner.Source).Chunks.GetAsyncEnumerator())
        {
            Assert.True(await read.MoveNextAsync());
        }

        Assert.Equal(1, inner.HandedOut);
        Assert.True(inner.Released);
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
