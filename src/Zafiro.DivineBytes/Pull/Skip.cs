using System.Runtime.CompilerServices;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes
{
    public sealed partial class Pipe
    {
        /// <summary>
        /// A pipe that gives all the bytes of a source but the first <paramref name="bytes"/>, which a read reads
        /// and drops, since a source cannot seek; it cuts the chunk that holds the first byte it gives. The length
        /// is what is left of the source's, when it has one.
        /// </summary>
        /// <param name="bytes">The number of bytes to drop. It is not negative.</param>
        public static Pipe Skip(long bytes)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(bytes);

            return new Pipe(source => new Pull.ChunkSource(cancellationToken => Skipped(source, bytes, cancellationToken), source.Length.Map(length => Math.Max(0, length - bytes))));
        }

        private static async IAsyncEnumerable<ReadOnlyMemory<byte>> Skipped(IByteSource source, long bytes, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var left = bytes;
            await foreach (var chunk in source.Chunks.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                if (left >= chunk.Length)
                {
                    left -= chunk.Length;
                    continue;
                }

                yield return chunk[(int)left..];
                left = 0;
            }
        }
    }
}

namespace Zafiro.DivineBytes.Pull
{
    internal static partial class ByteSourceExtensions
    {
        /// <inheritdoc cref="Pipe.Skip(long)" />
        /// <param name="source">The source to read.</param>
        /// <param name="bytes">The number of bytes to drop. It is not negative.</param>
        public static IByteSource Skip(this IByteSource source, long bytes) => source.Through(Pipe.Skip(bytes));
    }
}
