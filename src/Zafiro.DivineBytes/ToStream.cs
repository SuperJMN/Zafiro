using System.Runtime.ExceptionServices;

namespace Zafiro.DivineBytes;

public static partial class ByteSourceExtensions
{
    /// <summary>
    /// The synchronous bridge: a read-only stream over one read of the source, which it reads only as the stream is
    /// read, one chunk ahead at most. Disposing it ends the read and releases the source. A failed read throws from
    /// the read of the stream that reaches it, and from every read after it: what the read threw, or, for a failure
    /// of the library (a <see cref="ByteSourceException"/>), an <see cref="IOException"/> that has it as its
    /// <see cref="Exception.InnerException"/>.
    /// </summary>
    /// <remarks>
    /// The stream cannot seek and has no length. <c>ReadAsync</c> does not block; the synchronous <c>Read</c>
    /// blocks the caller until the source gives the next chunk, and starts the read with no synchronization
    /// context, so the source's own awaits do not wait for the blocked thread: it can be called from a thread with
    /// a synchronization context, such as a UI thread, or from inside the stream factory of another source; so can
    /// <c>Dispose</c>. The token of a <c>ReadAsync</c> cancels the read of the source while it waits for a chunk,
    /// and may do so just after the chunk arrives: the stream cannot be read after that.
    /// </remarks>
    /// <param name="source">The source to read.</param>
    public static Stream ToStream(this IByteSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        return new ChunkStream(source, CancellationToken.None, ReadFailure.InAStream);
    }
}

/// <summary>
/// A read-only stream over one read of a source, which it reads only as it is read: it asks for the next chunk
/// once it has handed on the one before, so it holds one chunk at most. Disposing it ends the read and releases the
/// source. A failed read throws from the read of the stream that reaches it, and again from every later read, what
/// the edge that built the stream makes of the exception of the read.
/// </summary>
/// <remarks>
/// <see cref="ReadAsync(Memory{byte}, CancellationToken)"/> does not block, and its token cancels the read of the
/// source while it waits for a chunk; the synchronous <c>Read</c> and <c>Dispose</c> block the caller, with the
/// work they wait for started outside its synchronization context.
/// </remarks>
internal sealed class ChunkStream : Stream
{
    private readonly IByteSource source;
    private readonly CancellationTokenSource reading;
    private readonly Func<Exception, Exception> thrown;
    private IAsyncEnumerator<ReadOnlyMemory<byte>>? chunks;
    private ReadOnlyMemory<byte> rest;
    private ExceptionDispatchInfo? failure;
    private bool ended;
    private bool disposed;

    /// <param name="source">The source to read.</param>
    /// <param name="readCancellation">Cancels the read of the source, as the token of a read does.</param>
    /// <param name="thrown">
    /// The exception the stream throws for the one a failed read threw, in the idiom of whoever reads the stream:
    /// <see cref="ReadFailure.InAStream"/> for a reader of streams, the exception itself for a reader inside the
    /// carrier.
    /// </param>
    public ChunkStream(IByteSource source, CancellationToken readCancellation, Func<Exception, Exception> thrown)
    {
        this.source = source;
        this.thrown = thrown;
        reading = CancellationTokenSource.CreateLinkedTokenSource(readCancellation);
    }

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
        return buffer.IsEmpty || !await Fill(cancellationToken).ConfigureAwait(false) ? 0 : Copy(buffer.Span);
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

        return Block(() => Fill(CancellationToken.None)) ? Copy(buffer) : 0;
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
            Block(async () =>
            {
                await Release().ConfigureAwait(false);
                return true;
            });
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// Makes sure some bytes of the current chunk are left. False at the end of the source. While it waits for a
    /// chunk, <paramref name="cancellationToken"/> cancels the read of the source.
    /// </summary>
    private async ValueTask<bool> Fill(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        failure?.Throw();
        while (rest.IsEmpty)
        {
            if (ended)
            {
                return false;
            }

            chunks ??= source.Chunks.GetAsyncEnumerator(reading.Token);
            bool more;
            try
            {
                using (cancellationToken.UnsafeRegister(static state => ((CancellationTokenSource)state!).Cancel(), reading))
                {
                    more = await chunks.MoveNextAsync().ConfigureAwait(false);
                }
            }
            catch (Exception exception)
            {
                // A read that threw cannot go on, and its enumerator would say it ended: every later read throws.
                failure = ExceptionDispatchInfo.Capture(cancellationToken.IsCancellationRequested ? new OperationCanceledException(cancellationToken) : thrown(exception));
                failure.Throw();
                throw;
            }

            if (!more)
            {
                ended = true;
                return false;
            }

            rest = chunks.Current;
        }

        return true;
    }

    /// <summary>
    /// Waits for <paramref name="start"/> on the caller's thread. It starts with no synchronization context, so
    /// that an await inside the source, which runs on this thread until it first waits, resumes on the thread pool
    /// instead of on the context of the thread that is blocked.
    /// </summary>
    private static TResult Block<TResult>(Func<ValueTask<TResult>> start)
    {
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        ValueTask<TResult> pending;
        try
        {
            pending = start();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }

        return pending.IsCompletedSuccessfully ? pending.Result : pending.AsTask().GetAwaiter().GetResult();
    }

    private int Copy(Span<byte> buffer)
    {
        var count = Math.Min(rest.Length, buffer.Length);
        rest.Span[..count].CopyTo(buffer);
        rest = rest[count..];
        return count;
    }

    private async ValueTask Release()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        try
        {
            if (chunks is not null)
            {
                await chunks.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (thrown(exception) is var shown && !ReferenceEquals(shown, exception))
        {
            // A release that fails is shown as a read that fails is: in the idiom of whoever reads the stream.
            throw shown;
        }
        finally
        {
            reading.Dispose();
        }
    }
}
