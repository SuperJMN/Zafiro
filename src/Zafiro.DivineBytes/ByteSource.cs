using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// The factories of byte sources.
/// </summary>
/// <remarks>
/// Every source meets the contract of <see cref="IByteSource"/> on <see cref="IByteSource.Chunks"/>: creating it
/// does no work, asking for an enumerator does none either, every enumeration is a new read, and
/// <c>DisposeAsync</c> of the enumerator completes once what the read acquired is released. A failed read throws
/// from <c>MoveNextAsync</c>: a <see cref="ByteSourceException"/> for a failed <see cref="Result"/> a factory was
/// given, and what a stream or a delegate threw otherwise. No source yields an empty chunk, and none writes a chunk again once it has yielded it.
/// </remarks>
public static partial class ByteSource
{
    /// <summary>The size of the chunks of a source that is not told another one: 64 KiB.</summary>
    public const int DefaultChunkSize = 64 * 1024;

    /// <summary>A source with no bytes, whose length is 0.</summary>
    public static IByteSource Empty { get; } = FromBytes(ReadOnlyMemory<byte>.Empty);

    /// <inheritdoc cref="FromBytes(ReadOnlyMemory{byte})" />
    public static IByteSource FromBytes(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        return FromBytes(bytes.AsMemory());
    }

    /// <summary>
    /// A source over bytes in memory. A read yields slices of <paramref name="bytes"/> of at most
    /// <see cref="DefaultChunkSize"/>.
    /// </summary>
    /// <remarks>
    /// The bytes are not copied, as with <see cref="MemoryStream(byte[])"/>: a change made to them later shows up in
    /// later reads, and in the chunks of an earlier read that a consumer kept.
    /// </remarks>
    /// <param name="bytes">The content of the source.</param>
    public static IByteSource FromBytes(ReadOnlyMemory<byte> bytes)
    {
        var chunks = new MemoryChunks(Slices());

        return new ChunkSource(_ => chunks, bytes.Length);

        IEnumerable<ReadOnlyMemory<byte>> Slices()
        {
            for (var offset = 0; offset < bytes.Length; offset += DefaultChunkSize)
            {
                yield return bytes.Slice(offset, Math.Min(DefaultChunkSize, bytes.Length - offset));
            }
        }
    }

    /// <summary>
    /// A source over a text. A read encodes it chunk by chunk, without a preamble, so the encoded text is never held
    /// whole; a chunk holds as many characters as fit in <see cref="DefaultChunkSize"/> bytes.
    /// </summary>
    /// <param name="text">The content of the source.</param>
    /// <param name="encoding">The encoding of the bytes; UTF-8 when null.</param>
    public static IByteSource FromString(string text, Encoding? encoding = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        encoding ??= Encoding.UTF8;

        var chunks = new MemoryChunks(Encoded());

        return new ChunkSource(_ => chunks, encoding.GetByteCount(text));

        IEnumerable<ReadOnlyMemory<byte>> Encoded()
        {
            var encoder = encoding.GetEncoder();
            var offset = 0;
            var completed = false;
            while (!completed)
            {
                var chunk = Encode(encoder, text.AsSpan(offset), out var encoded, out completed);
                offset += encoded;
                if (!chunk.IsEmpty)
                {
                    yield return chunk;
                }
            }
        }

        // The encoder is given all the text that is left and takes what fits the chunk, so it is the encoder that
        // decides where a chunk ends, and it keeps what it holds of a character between two chunks. It may take
        // the last characters and still hold bytes of them, such as a replacement that did not fit: the read ends
        // when the encoder says it has written everything, not when the text is consumed.
        ReadOnlyMemory<byte> Encode(Encoder encoder, ReadOnlySpan<char> rest, out int encoded, out bool completed)
        {
            var chunk = new byte[rest.Length < DefaultChunkSize ? Math.Min(DefaultChunkSize, encoding.GetMaxByteCount(rest.Length)) : DefaultChunkSize];
            encoder.Convert(rest, chunk, flush: true, out encoded, out var written, out completed);
            return chunk.AsMemory(0, written);
        }
    }

    /// <summary>
    /// A source over the streams a function opens. A read calls <paramref name="open"/>, reads that stream to its
    /// end into a new array per chunk, and disposes it when the read ends by any path. The source has no length.
    /// </summary>
    /// <param name="open">Opens a new stream at the start of the content on every call. The source owns the stream.</param>
    /// <param name="chunkSize">The size of the array of each chunk; a chunk holds what one read of the stream returned.</param>
    public static IByteSource FromStreamFactory(Func<Stream> open, int chunkSize = DefaultChunkSize)
    {
        return FromStreamFactory(open, Maybe<long>.None, chunkSize);
    }

    /// <summary>
    /// A source over the streams a function opens. A read calls <paramref name="open"/>, reads that stream to its
    /// end into a new array per chunk, and disposes it when the read ends by any path.
    /// </summary>
    /// <param name="open">Opens a new stream at the start of the content on every call. The source owns the stream.</param>
    /// <param name="length">The number of bytes of every stream, when it is known without opening one. A read that yields another number of bytes fails.</param>
    /// <param name="chunkSize">The size of the array of each chunk; a chunk holds what one read of the stream returned.</param>
    public static IByteSource FromStreamFactory(Func<Stream> open, Maybe<long> length, int chunkSize = DefaultChunkSize)
    {
        ArgumentNullException.ThrowIfNull(open);

        return FromAsyncStreamFactory(_ => Task.FromResult(open()), length, chunkSize);
    }

    /// <summary>
    /// A source over the streams an asynchronous function opens, such as the body of a request. A read calls
    /// <paramref name="open"/> with its token, reads that stream to its end into a new array per chunk, and
    /// disposes it when the read ends by any path. A stream that arrives once the token is cancelled is disposed
    /// without being read. The source has no length.
    /// </summary>
    /// <param name="open">Opens a new stream at the start of the content on every call. The source owns the stream.</param>
    /// <param name="chunkSize">The size of the array of each chunk; a chunk holds what one read of the stream returned.</param>
    public static IByteSource FromAsyncStreamFactory(Func<CancellationToken, Task<Stream>> open, int chunkSize = DefaultChunkSize)
    {
        return FromAsyncStreamFactory(open, Maybe<long>.None, chunkSize);
    }

    /// <summary>
    /// A source over the streams an asynchronous function opens, such as the body of a request. A read calls
    /// <paramref name="open"/> with its token, reads that stream to its end into a new array per chunk, and
    /// disposes it when the read ends by any path. A stream that arrives once the token is cancelled is disposed
    /// without being read.
    /// </summary>
    /// <param name="open">Opens a new stream at the start of the content on every call. The source owns the stream.</param>
    /// <param name="length">The number of bytes of every stream, when it is known without opening one. A read that yields another number of bytes fails.</param>
    /// <param name="chunkSize">The size of the array of each chunk; a chunk holds what one read of the stream returned.</param>
    public static IByteSource FromAsyncStreamFactory(Func<CancellationToken, Task<Stream>> open, Maybe<long> length, int chunkSize = DefaultChunkSize)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chunkSize);

        return Stated(new ChunkSource(Read, Maybe<long>.None), length);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await using var stream = await open(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            while (true)
            {
                var chunk = new byte[chunkSize];
                var read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    yield break;
                }

                yield return chunk.AsMemory(0, read);
            }
        }
    }

    /// <summary>
    /// A source over the content of an HTTP or HTTPS URI: the one way to build a source from a URI. Creating it does
    /// no I/O, so there is no task to await and no token to give. A read sends one GET with
    /// <paramref name="client"/> and reads the body of the response, which it disposes when the read ends by any
    /// path. The source has no length, since it is known only once a request is answered.
    /// </summary>
    /// <remarks>
    /// A request that fails and a status that is not a success fail the read with a message that names the URI, and
    /// a URI that is not an absolute HTTP or HTTPS one fails it without a request. A read is cancelled with its own
    /// token (the one given to <c>ReadAll</c> or <c>WriteTo</c>, or to the enumeration of
    /// <see cref="IByteSource.Chunks"/>), which cancels the request in flight.
    /// </remarks>
    /// <param name="uri">The address of the content.</param>
    /// <param name="client">The client that sends the request of each read, with the handlers, the proxy and the pooling of the application. The source does not dispose it.</param>
    public static IByteSource FromUri(Uri uri, HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(client);

        return HttpByteSource.Supports(uri).Match(
            supported => FromAsyncStreamFactory(cancellationToken => HttpByteSource.Open(client, supported, cancellationToken)),
            Failed);
    }

    /// <summary>
    /// The source of <see cref="FromUri(Uri, HttpClient)"/> over the URI that <paramref name="uri"/> writes. Nothing
    /// is sent to tell whether it is one.
    /// </summary>
    /// <param name="uri">
    /// The address of the content, as an absolute URI. <see cref="Uri.TryCreate(string, UriKind, out Uri)"/> tells
    /// whether it is one, so a rooted path such as <c>/content</c> is a file URI on Unix, whose reads fail, and
    /// not a URI on Windows.
    /// </param>
    /// <param name="client">The client that sends the request of each read. The source does not dispose it.</param>
    /// <returns>
    /// The source, or a failure when <paramref name="uri"/> is not an absolute URI. This is the only failure of the
    /// result: a URI of a scheme that is not HTTP or HTTPS gives a source whose reads fail.
    /// </returns>
    public static Result<IByteSource> FromUri(string uri, HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(client);

        return HttpByteSource.Parse(uri).Map(parsed => FromUri(parsed, client));
    }

    /// <summary>
    /// A source over what a function writes to a stream, such as an archive writer. A read runs
    /// <paramref name="write"/> against a stream whose every write waits until the reader asks for the next chunk,
    /// so one chunk is in flight. Each write is one chunk, however small, and its bytes are copied into it.
    /// </summary>
    /// <remarks>
    /// <paramref name="write"/> starts on a thread of its own, so a writer that writes synchronously to its end,
    /// as an archive writer does, takes no thread of the pool while it waits for the reader. What a writer does
    /// after its first <c>await</c> runs on the thread pool: a synchronous write there holds a pool thread until the
    /// reader asks, so such a writer writes with <c>WriteAsync</c>.
    /// <para>
    /// When the read ends before the writer does, the token of the writer is cancelled, a write that waits or
    /// comes later fails with an <see cref="OperationCanceledException"/>, and the disposal of the read completes
    /// once the task of <paramref name="write"/> has ended. A writer that ignores its token and stops writing
    /// keeps that disposal waiting. A failed <see cref="Result"/> or an exception of the writer fails the read.
    /// </para>
    /// </remarks>
    /// <param name="write">Writes the whole content to the stream on every call, and observes the token.</param>
    /// <param name="length">The number of bytes of every read, when it is known without writing them. A read that yields another number of bytes fails.</param>
    public static IByteSource FromWriter(Func<Stream, CancellationToken, Task<Result>> write, Maybe<long> length = default)
    {
        ArgumentNullException.ThrowIfNull(write);

        return Stated(new ChunkSource(Read, Maybe<long>.None), length);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var read = new WriterRead(stop.Token);
            var writing = Task.Factory.StartNew(() => read.Run(write), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
            try
            {
                while (await read.Next(cancellationToken).ConfigureAwait(false) is { } chunk)
                {
                    yield return chunk;
                }
            }
            finally
            {
                try
                {
                    stop.Cancel();
                }
                finally
                {
                    await writing.ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>
    /// A source that is decided when it is read. A read calls <paramref name="factory"/> with its token and reads
    /// the source it returns; a failed <see cref="Result"/> fails the read.
    /// </summary>
    /// <param name="factory">Gives the source to read on every call.</param>
    /// <param name="length">The number of bytes of every read, when it is known without calling the factory. A read that yields another number of bytes fails.</param>
    public static IByteSource Defer(Func<CancellationToken, Task<Result<IByteSource>>> factory, Maybe<long> length = default)
    {
        ArgumentNullException.ThrowIfNull(factory);

        return Stated(new ChunkSource(Read, Maybe<long>.None), length);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var source = ReadFailure.ValueOrThrow(await factory(cancellationToken).ConfigureAwait(false));
            await foreach (var chunk in source.Chunks.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                yield return chunk;
            }
        }
    }

    /// <summary>
    /// A source over a resource that each read acquires and releases. A read calls <paramref name="acquire"/> with
    /// its token, reads the source that <paramref name="use"/> builds from the resource, and disposes the resource
    /// once that read has ended by any path, also when <paramref name="use"/> throws; with <c>DisposeAsync</c> when
    /// the resource is an <see cref="IAsyncDisposable"/>.
    /// </summary>
    /// <remarks>
    /// A failed <see cref="Result"/> of <paramref name="acquire"/> fails the read, and there is nothing to dispose.
    /// A resource that arrives once the token is cancelled is disposed without being used. When building the source
    /// from the resource can fail, <paramref name="use"/> returns a <see cref="Defer"/>.
    /// </remarks>
    /// <typeparam name="T">The type of the resource.</typeparam>
    /// <param name="acquire">Acquires a new resource on every call. The source owns it.</param>
    /// <param name="use">Builds the source to read from the resource.</param>
    /// <param name="length">The number of bytes of every read, when it is known without acquiring the resource. A read that yields another number of bytes fails.</param>
    public static IByteSource Using<T>(Func<CancellationToken, Task<Result<T>>> acquire, Func<T, IByteSource> use, Maybe<long> length = default) where T : IDisposable
    {
        ArgumentNullException.ThrowIfNull(acquire);
        ArgumentNullException.ThrowIfNull(use);

        return Stated(new ChunkSource(Read, Maybe<long>.None), length);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var resource = ReadFailure.ValueOrThrow(await acquire(cancellationToken).ConfigureAwait(false));
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await foreach (var chunk in use(resource).Chunks.WithCancellation(cancellationToken).ConfigureAwait(false))
                {
                    yield return chunk;
                }
            }
            finally
            {
                if (resource is IAsyncDisposable asynchronous)
                {
                    await asynchronous.DisposeAsync().ConfigureAwait(false);
                }
                else
                {
                    resource?.Dispose();
                }
            }
        }
    }

    /// <summary>A source whose every read fails with <paramref name="error"/>. It has no length.</summary>
    /// <param name="error">The error of every read. It is not empty.</param>
    public static IByteSource Failed(string error)
    {
        ArgumentException.ThrowIfNullOrEmpty(error);

        return Defer(_ => Task.FromResult(Result.Failure<IByteSource>(error)));
    }

    /// <summary>
    /// A source over the carrier itself, for whoever writes an operator. A read enumerates what
    /// <paramref name="read"/> returns for its token, and drops the empty chunks.
    /// </summary>
    /// <remarks>
    /// <paramref name="read"/> keeps the contract of <see cref="IByteSource"/>: every call starts a new read of the
    /// whole content, what the read acquired is released when its enumerator is disposed, and a chunk is never
    /// written again once it is yielded. It is called at the first <c>MoveNextAsync</c> of a read.
    /// </remarks>
    /// <param name="read">Starts a read of the content.</param>
    /// <param name="length">The number of bytes of every read, when it is known without reading. A read that yields another number of bytes fails.</param>
    public static IByteSource FromChunks(Func<CancellationToken, IAsyncEnumerable<ReadOnlyMemory<byte>>> read, Maybe<long> length = default)
    {
        ArgumentNullException.ThrowIfNull(read);

        return Stated(new ChunkSource(Read, Maybe<long>.None), length);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var chunk in read(cancellationToken).WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                if (!chunk.IsEmpty)
                {
                    yield return chunk;
                }
            }
        }
    }

    /// <summary>
    /// A source over an observable of chunks, for whoever has the content only as Rx. A read subscribes once, unless
    /// its token is already cancelled, and disposes the subscription when it ends by any path; an <c>OnError</c>
    /// fails the read.
    /// </summary>
    /// <remarks>
    /// An observable cannot be slowed, so a read queues, without a limit, what the observable has pushed and the
    /// reader has not asked for yet: the bound of what it holds is the content, and an observable that never waits
    /// is held whole. The queue is dropped when the read ends.
    /// <para>
    /// Disposing a subscription does not wait for what the observable acquired to be released, so a read that stops
    /// before the observable has completed returns once the subscription is disposed, not once the observable has
    /// released what it acquired.
    /// </para>
    /// </remarks>
    /// <param name="chunks">
    /// A cold observable: every subscription yields the whole content, releases what it acquired when it is
    /// disposed, and never writes a memory it has pushed.
    /// </param>
    /// <param name="length">The number of bytes of every read, when it is known without subscribing. A read that yields another number of bytes fails.</param>
    public static IByteSource FromObservable(IObservable<ReadOnlyMemory<byte>> chunks, Maybe<long> length = default)
    {
        ArgumentNullException.ThrowIfNull(chunks);

        return FromChunks(Read, length);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pushed = Channel.CreateUnbounded<ReadOnlyMemory<byte>>(new UnboundedChannelOptions { SingleReader = true });
            using var subscription = chunks.Subscribe(
                chunk => pushed.Writer.TryWrite(chunk),
                error => pushed.Writer.TryComplete(error),
                () => pushed.Writer.TryComplete());
            await foreach (var chunk in pushed.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return chunk;
            }
        }
    }

    /// <summary>
    /// <paramref name="source"/>, which states no length, with the <paramref name="length"/> a caller stated, if
    /// any, which <see cref="ByteSourceExtensions.WithLength"/> checks on every read.
    /// </summary>
    private static IByteSource Stated(IByteSource source, Maybe<long> length)
    {
        return length.HasValue ? source.WithLength(length.Value) : source;
    }
}
