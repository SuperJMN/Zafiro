using System.Runtime.CompilerServices;
using System.Text;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>The content behind a pull source, counting what the source opens, reads and releases to read it.</summary>
public sealed class Probe(string text, bool failsAfterTheFirstChunk = false, bool opensWhenLetOpen = false)
{
    public const string Failure = "the source failed";

    /// <summary>The size of the chunks a source over the probe yields.</summary>
    public const int ChunkSize = 8;

    private readonly TaskCompletionSource mayOpen = NewSignal(isSet: !opensWhenLetOpen);
    private int opened;
    private int released;
    private int reads;

    public string Text => text;

    public byte[] Content { get; } = Encoding.UTF8.GetBytes(text);

    public int Opened => Volatile.Read(ref opened);

    public int Released => Volatile.Read(ref released);

    /// <summary>The reads of the content's streams, also those that fail.</summary>
    public int Reads => Volatile.Read(ref reads);

    public Stream OpenStream() => OpenStream(Range.All);

    public Stream OpenStream(Range range) => new ContentStream(Content[range], failsAfterTheFirstChunk, Open(), CountRead);

    /// <summary>Opens the content once the probe lets it open, whatever the token says.</summary>
    public async Task<Stream> OpenStreamAsync(CancellationToken cancellationToken)
    {
        await mayOpen.Task;
        return OpenStream();
    }

    /// <summary>
    /// Opens the content as a network delivers it, once the probe lets it open: a read returns at most
    /// <see cref="ChunkSize"/> bytes.
    /// </summary>
    public async Task<Stream> OpenPacketsAsync()
    {
        await mayOpen.Task;
        return new ContentStream(Content, failsAfterTheFirstChunk, Open(), CountRead, ChunkSize);
    }

    /// <summary>Opens a lease on the content once the probe lets it open, whatever the token says.</summary>
    public async Task<Result<Lease>> OpenLeaseAsync(CancellationToken cancellationToken)
    {
        await mayOpen.Task;
        Interlocked.Increment(ref opened);
        return new Lease(() => new ContentStream(Content, failsAfterTheFirstChunk, () => { }, CountRead), () => Interlocked.Increment(ref released));
    }

    /// <summary>
    /// The content as the chunks of one read, with an empty chunk before each: it opens a stream once the probe
    /// lets it open and releases it when the enumeration ends.
    /// </summary>
    public async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadChunks([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var stream = await OpenStreamAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        while (true)
        {
            var buffer = new byte[ChunkSize];
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                yield break;
            }

            yield return ReadOnlyMemory<byte>.Empty;
            yield return buffer.AsMemory(0, read);
        }
    }

    /// <summary>
    /// Writes the content as a writer that honours its token does: it opens a stream once the probe lets it open,
    /// copies it in pieces of <see cref="ChunkSize"/> through one buffer that it reuses, with an empty write before
    /// each piece, and releases the stream when it ends.
    /// </summary>
    public async Task<Result> Write(Stream destination, CancellationToken cancellationToken)
    {
        await using var stream = await OpenStreamAsync(cancellationToken);
        var buffer = new byte[ChunkSize];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                return Result.Success();
            }

            await destination.WriteAsync(ReadOnlyMemory<byte>.Empty, cancellationToken);
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    /// <summary><see cref="Write"/> for a writer that calls the synchronous members of the stream.</summary>
    public async Task<Result> WriteSynchronously(Stream destination, CancellationToken cancellationToken)
    {
        await using var stream = await OpenStreamAsync(cancellationToken);
        var buffer = new byte[ChunkSize];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                destination.Flush();
                return Result.Success();
            }

            destination.Write(buffer, 0, 0);
            destination.Write(buffer, 0, read);
        }
    }

    /// <summary>Lets the factories of a probe built with <c>opensWhenLetOpen</c> open what they wait to open.</summary>
    public void LetOpen() => mayOpen.SetResult();

    private static TaskCompletionSource NewSignal(bool isSet)
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (isSet)
        {
            signal.SetResult();
        }

        return signal;
    }

    private void CountRead() => Interlocked.Increment(ref reads);

    private Action Open()
    {
        var done = 0;
        Interlocked.Increment(ref opened);

        return () =>
        {
            if (Interlocked.Exchange(ref done, 1) == 0)
            {
                Interlocked.Increment(ref released);
            }
        };
    }

    /// <summary>
    /// A disposable that is not the stream its content is read from. Every disposal counts as a release, so a
    /// lease disposed twice shows as more releases than opens.
    /// </summary>
    public sealed class Lease(Func<Stream> open, Action release) : IDisposable
    {
        public IByteSource Content => ByteSource.FromStreamFactory(open, chunkSize: ChunkSize);

        public void Dispose() => release();
    }

    private sealed class ContentStream(byte[] content, bool failsAfterTheFirstChunk, Action release, Action read, int packetSize = int.MaxValue) : MemoryStream(content, writable: false)
    {
        private int reads;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            read();
            reads++;
            return failsAfterTheFirstChunk && reads > 1
                ? ValueTask.FromException<int>(new IOException(Failure))
                : base.ReadAsync(buffer[..Math.Min(buffer.Length, packetSize)], cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            release();
            base.Dispose(disposing);
        }
    }
}
