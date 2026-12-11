using System.IO.Compression;

namespace Zafiro.DivineBytes
{
    public sealed partial class Pipe
    {
        /// <summary>
        /// A pipe that compresses a source into raw deflate (RFC 1951, with no header), as a
        /// <see cref="DeflateStream"/> writes it: <see cref="Encode"/> over one. <see cref="Inflate"/> undoes it.
        /// </summary>
        /// <param name="level">How hard to compress.</param>
        public static Pipe Deflate(CompressionLevel level = CompressionLevel.Optimal)
        {
            ThrowIfUndefined(level);

            return Encode(destination => new DeflateStream(destination, level));
        }

        /// <summary>
        /// A pipe that compresses a source into the gzip format (RFC 1952), as a <see cref="GZipStream"/> writes it:
        /// <see cref="Encode"/> over one. <see cref="GUnzip"/> undoes it.
        /// </summary>
        /// <param name="level">How hard to compress.</param>
        public static Pipe GZip(CompressionLevel level = CompressionLevel.Optimal)
        {
            ThrowIfUndefined(level);

            return Encode(destination => new GZipStream(destination, level));
        }

        private static void ThrowIfUndefined(CompressionLevel level)
        {
            if (!Enum.IsDefined(level))
            {
                throw new ArgumentOutOfRangeException(nameof(level), level, "The compression level is not one of CompressionLevel.");
            }
        }
    }
}

namespace Zafiro.DivineBytes.Pull
{
    internal static partial class ByteSourceExtensions
    {
        /// <summary>
        /// The bytes of a source compressed into raw deflate, chunk by chunk as it is read: it is
        /// <c>Through(Pipe.Deflate(level))</c>. It has no length.
        /// </summary>
        /// <param name="source">The source to compress.</param>
        /// <param name="level">How hard to compress.</param>
        public static IByteSource Compressed(this IByteSource source, CompressionLevel level = CompressionLevel.Optimal) => source.Through(Pipe.Deflate(level));
    }
}
