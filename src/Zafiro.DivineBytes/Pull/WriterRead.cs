using System.Threading.Channels;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull;

/// <summary>
/// One read of <see cref="ByteSource.FromWriter"/>: the hand-over between the writer, which writes to
/// <see cref="Destination"/>, and the reader, which asks for one chunk at a time with <see cref="Next"/>.
/// </summary>
/// <remarks>
/// A write waits for a permit and the reader gives one each time it asks, so the queue never holds more than the
/// chunk the reader is waiting for. A synchronous write blocks its thread while it waits, which is why the writer
/// starts on a thread of its own.
/// </remarks>
/// <param name="stopped">Cancelled when the read ends: a write that waits, or one that comes later, fails with it.</param>
internal sealed class WriterRead(CancellationToken stopped)
{
    private readonly SemaphoreSlim asked = new(0);
    private readonly Channel<ReadOnlyMemory<byte>> written = Channel.CreateUnbounded<ReadOnlyMemory<byte>>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>The stream the writer writes to.</summary>
    public Stream Destination => new WriterStream(this);

    /// <summary>
    /// Runs the writer to its end and tells the reader how it ended. The task never fails: a failure of the writer
    /// is the reader's next chunk, or nobody's when the reader has left.
    /// </summary>
    public async Task Run(Func<Stream, CancellationToken, Task<Result>> write)
    {
        Exception? failure;
        try
        {
            var result = await write(Destination, stopped).ConfigureAwait(false);
            failure = result.IsFailure ? ReadFailure.Because(result.Error) : null;
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        written.Writer.TryComplete(failure);
    }

    /// <summary>Asks the writer for the next chunk: null when the writer ended, and its failure when it failed.</summary>
    public async ValueTask<ReadOnlyMemory<byte>?> Next(CancellationToken cancellationToken)
    {
        asked.Release();
        if (await written.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false) && written.Reader.TryRead(out var chunk))
        {
            return chunk;
        }

        return null;
    }

    private void Write(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return;
        }

        asked.Wait(stopped);
        HandOver(bytes);
    }

    private async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        if (bytes.IsEmpty)
        {
            return;
        }

        // The writer usually passes the token it was given. Another one is honoured too, without leaving a wait
        // behind that would take the permit of a later write.
        if (cancellationToken == stopped || !cancellationToken.CanBeCanceled)
        {
            await asked.WaitAsync(stopped).ConfigureAwait(false);
        }
        else
        {
            using var either = CancellationTokenSource.CreateLinkedTokenSource(stopped, cancellationToken);
            await asked.WaitAsync(either.Token).ConfigureAwait(false);
        }

        HandOver(bytes.Span);
    }

    // The writer may reuse its buffer once the write returns, and the reader may keep the chunk: it gets a copy.
    private void HandOver(ReadOnlySpan<byte> bytes) => written.Writer.TryWrite(bytes.ToArray());

    private sealed class WriterStream(WriterRead read) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => read.Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer) => read.Write(buffer);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return read.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return read.WriteAsync(buffer, cancellationToken);
        }
    }
}
