using System.Runtime.CompilerServices;

namespace Zafiro.DivineBytes
{
    public sealed partial class Pipe
    {
        /// <summary>
        /// A pipe that gives the bytes of a source in chunks of exactly <paramref name="size"/> bytes, the last one
        /// shorter. A chunk of the source that holds a whole new chunk is handed on as a slice; the others are joined
        /// into a new array per chunk. The length is the source's.
        /// </summary>
        /// <param name="size">
        /// The number of bytes of each chunk. It is positive. A chunk being joined is an array of this size, also the
        /// last one, so a size far larger than the source wastes memory.
        /// </param>
        public static Pipe Rechunk(int size)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);

            return new Pipe(source => new Pull.ChunkSource(cancellationToken => Rechunked(source, size, cancellationToken), source.Length));
        }

        private static async IAsyncEnumerable<ReadOnlyMemory<byte>> Rechunked(IByteSource source, int size, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            // The chunk being joined, and how much of it is filled. It is yielded, so it is never written again.
            byte[]? joined = null;
            var filled = 0;
            await foreach (var chunk in source.Chunks.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                var rest = chunk;
                if (joined is not null)
                {
                    var taken = Math.Min(size - filled, rest.Length);
                    rest[..taken].CopyTo(joined.AsMemory(filled));
                    filled += taken;
                    rest = rest[taken..];
                    if (filled < size)
                    {
                        continue;
                    }

                    yield return joined;
                    joined = null;
                }

                while (rest.Length >= size)
                {
                    yield return rest[..size];
                    rest = rest[size..];
                }

                if (!rest.IsEmpty)
                {
                    joined = new byte[size];
                    rest.CopyTo(joined);
                    filled = rest.Length;
                }
            }

            if (joined is not null)
            {
                yield return joined.AsMemory(0, filled);
            }
        }
    }
}

namespace Zafiro.DivineBytes.Pull
{
    internal static partial class ByteSourceExtensions
    {
        /// <inheritdoc cref="Pipe.Rechunk(int)" />
        /// <param name="source">The source to read.</param>
        /// <param name="size">The number of bytes of each chunk. It is positive.</param>
        public static IByteSource Rechunk(this IByteSource source, int size) => source.Through(Pipe.Rechunk(size));
    }
}
