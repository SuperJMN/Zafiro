using System.IO.Compression;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes
{
    public sealed partial class Pipe
    {
        /// <summary>
        /// A pipe over a stream that decodes what it reads from another stream, such as a decompressor:
        /// <c>Pipe.Decode(input => new BrotliStream(input, CompressionMode.Decompress))</c>. It is the counterpart of
        /// <see cref="Encode"/>.
        /// </summary>
        /// <remarks>
        /// A read calls <paramref name="decoder"/> once with a read-only stream over a read of the source, which reads
        /// the source only as it is read, and reads the stream it returns to its end into a new array per chunk. When
        /// the read ends by any path, that stream is disposed and then the read of the source, so the source is
        /// released also when the decoder leaves its input open. Bytes the decoder cannot decode fail the read. The
        /// read ends when the decoder's stream does: what the source holds after the end of the encoded data, or a
        /// failure it would give there, is not read, and the source is released, as <see cref="Take"/> releases it.
        /// The source the pipe gives has no length.
        /// </remarks>
        /// <param name="decoder">
        /// Wraps the input it is given in a new stream on every call, which reads from that input only while it is
        /// read. The read owns that stream.
        /// </param>
        /// <param name="chunkSize">The size of the array of each chunk; a chunk holds what one read of the decoder returned.</param>
        public static Pipe Decode(Func<Stream, Stream> decoder, int chunkSize = ByteSource.DefaultChunkSize)
        {
            ArgumentNullException.ThrowIfNull(decoder);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chunkSize);

            return new Pipe(source => Pull.ByteSource.Using(
                cancellationToken => Task.FromResult(Result.Success(new Pull.ChunkStream(source, cancellationToken))),
                input => Pull.ByteSource.FromStreamFactory(
                    () => decoder(input) ?? throw new InvalidOperationException("The decoder of the pipe returned no stream."),
                    chunkSize: chunkSize)));
        }

        /// <summary>
        /// A pipe that decompresses raw deflate (RFC 1951, with no header), as a <see cref="DeflateStream"/> reads it:
        /// <see cref="Decode"/> over one. It undoes <see cref="Deflate"/>.
        /// </summary>
        public static Pipe Inflate() => Decode(input => new DeflateStream(input, CompressionMode.Decompress));

        /// <summary>
        /// A pipe that decompresses the gzip format (RFC 1952), as a <see cref="GZipStream"/> reads it:
        /// <see cref="Decode"/> over one. It undoes <see cref="GZip"/>.
        /// </summary>
        public static Pipe GUnzip() => Decode(input => new GZipStream(input, CompressionMode.Decompress));
    }
}
