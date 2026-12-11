using System.Runtime.CompilerServices;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes
{
    public sealed partial class Pipe
    {
        /// <summary>
        /// A pipe that gives the first <paramref name="bytes"/> of a source, or all of it when it is shorter. A read
        /// cuts the chunk that reaches <paramref name="bytes"/> and releases the source without reading further; a
        /// read of 0 bytes does not open it. The length is the smaller of the source's and <paramref name="bytes"/>,
        /// when the source has one.
        /// </summary>
        /// <param name="bytes">The number of bytes to give. It is not negative.</param>
        public static Pipe Take(long bytes)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(bytes);

            return new Pipe(source => new Pull.ChunkSource(cancellationToken => Taken(source, bytes, cancellationToken), source.Length.Map(length => Math.Min(length, bytes))));
        }

        private static async IAsyncEnumerable<ReadOnlyMemory<byte>> Taken(IByteSource source, long bytes, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (bytes == 0)
            {
                yield break;
            }

            var left = bytes;
            await foreach (var chunk in source.Chunks.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                if (chunk.Length >= left)
                {
                    yield return chunk[..(int)left];
                    yield break;
                }

                left -= chunk.Length;
                yield return chunk;
            }
        }
    }
}

namespace Zafiro.DivineBytes.Pull
{
    internal static partial class ByteSourceExtensions
    {
        /// <inheritdoc cref="Pipe.Take(long)" />
        /// <param name="source">The source to read.</param>
        /// <param name="bytes">The number of bytes to give. It is not negative.</param>
        public static IByteSource Take(this IByteSource source, long bytes) => source.Through(Pipe.Take(bytes));
    }
}
