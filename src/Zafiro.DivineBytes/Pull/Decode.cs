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

namespace Zafiro.DivineBytes.Pull
{
    /// <summary>
    /// A read-only stream over one read of a source, which it reads only as it is read: it asks for the next chunk
    /// once it has handed on the one before, so it holds one chunk at most. Disposing it ends the read and releases
    /// the source. A failed read throws from the read of the stream that reaches it.
    /// </summary>
    /// <remarks>
    /// <see cref="ReadAsync(Memory{byte}, CancellationToken)"/> does not block; the synchronous <c>Read</c> blocks
    /// the caller until the source gives the next chunk.
    /// </remarks>
    /// <param name="source">The source to read.</param>
    /// <param name="readCancellation">The token of the read of the source.</param>
    internal sealed class ChunkStream(IByteSource source, CancellationToken readCancellation) : Stream
    {
        private IAsyncEnumerator<ReadOnlyMemory<byte>>? chunks;
        private ReadOnlyMemory<byte> rest;
        private bool ended;
        private bool disposed;

        public override bool CanRead => !disposed;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException("The stream of a read has no length.");

        public override long Position
        {
            get => throw new NotSupportedException("The stream of a read cannot seek.");
            set => throw new NotSupportedException("The stream of a read cannot seek.");
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return buffer.IsEmpty || !await Fill().ConfigureAwait(false) ? 0 : Copy(buffer.Span);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty)
            {
                return 0;
            }

            var filling = Fill();
            var filled = filling.IsCompletedSuccessfully ? filling.Result : filling.AsTask().GetAwaiter().GetResult();
            return filled ? Copy(buffer) : 0;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException("The stream of a read cannot seek.");

        public override void SetLength(long value) => throw new NotSupportedException("The stream of a read cannot be written.");

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("The stream of a read cannot be written.");

        public override ValueTask DisposeAsync() => Release();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Release().AsTask().GetAwaiter().GetResult();
            }

            base.Dispose(disposing);
        }

        /// <summary>Makes sure some bytes of the current chunk are left. False at the end of the source.</summary>
        private async ValueTask<bool> Fill()
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            while (rest.IsEmpty)
            {
                if (ended)
                {
                    return false;
                }

                chunks ??= source.Chunks.GetAsyncEnumerator(readCancellation);
                if (!await chunks.MoveNextAsync().ConfigureAwait(false))
                {
                    ended = true;
                    return false;
                }

                rest = chunks.Current;
            }

            return true;
        }

        private int Copy(Span<byte> buffer)
        {
            var count = Math.Min(rest.Length, buffer.Length);
            rest.Span[..count].CopyTo(buffer);
            rest = rest[count..];
            return count;
        }

        private ValueTask Release()
        {
            if (disposed)
            {
                return ValueTask.CompletedTask;
            }

            disposed = true;
            return chunks?.DisposeAsync() ?? ValueTask.CompletedTask;
        }
    }
}
