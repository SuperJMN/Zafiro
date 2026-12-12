using System.Net.Http;
using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Text;
using CSharpFunctionalExtensions;
using Zafiro.Reactive;

namespace Zafiro.DivineBytes;

/// <summary>
/// An <see cref="IByteSource"/> over an observable of chunks, and the factory methods that build the sources
/// of this package.
/// </summary>
/// <remarks>
/// A source built from an observable (the constructors, <see cref="FromByteObservable(IObservable{byte[]}, Maybe{long})"/>
/// and <see cref="FromByteChunks"/>) meets the contract of <see cref="IByteSource"/> when that observable does:
/// it is cold, every subscription to it yields the whole sequence and releases what it acquired, it never touches
/// an array again after emitting it, and the length given, if any, is the number of bytes it yields.
/// </remarks>
public class ByteSource(IObservable<byte[]> bytes, Maybe<long> length = default) : IByteSource
{
    private const int DefaultBufferSize = 1_048_576;

    /// <inheritdoc />
    public IObservable<byte[]> Bytes => bytes;

    /// <inheritdoc />
    public Maybe<long> Length => length;

    /// <summary>
    /// Constructor overload that accepts an observable of byte chunks (IEnumerable&lt;byte&gt;)
    /// and copies each chunk into a new byte array, which the consumer owns.
    /// </summary>
    public ByteSource(IObservable<IEnumerable<byte>> byteChunks, Maybe<long> length = default) : this(byteChunks.Select(x => x.ToArray()), length)
    {
    }

    /// <summary>
    /// Creates a ByteSource from a byte array. The data is split into chunks of the specified bufferSize.
    /// The length is automatically taken as bytes.Length.
    /// </summary>
    /// <remarks>
    /// Meets the contract of <see cref="IByteSource"/> with nothing to open or release: every subscription
    /// copies the array, as it is at that moment, into new chunks.
    /// </remarks>
    /// <param name="bytes">Source array of bytes.</param>
    /// <param name="bufferSize">Size of each emitted chunk.</param>
    /// <returns>An IByteSource.</returns>
    public static IByteSource FromBytes(byte[] bytes, int bufferSize = DefaultBufferSize)
    {
        // Avoid per-byte observables and avoid extra ToArray() copies; emit chunks directly
        return FromByteObservable(bytes.Chunk(bufferSize).ToObservable(Scheduler.Immediate), bytes.LongLength);
    }

    /// <summary>
    /// Creates a ByteSource from an observable of byte chunks (IEnumerable&lt;byte&gt;).
    /// </summary>
    /// <remarks>
    /// The source subscribes to <paramref name="byteChunks"/> once per subscription and copies each chunk into a
    /// new array, so it meets the contract of <see cref="IByteSource"/> when the observable is cold, yields the
    /// whole sequence every time and releases what each subscription acquires.
    /// </remarks>
    /// <param name="byteChunks">Observable sequence where each item is a chunk of bytes (IEnumerable&lt;byte&gt;).</param>
    /// <param name="length">The number of bytes each subscription yields, when it is known without reading them.</param>
    /// <returns>An IByteSource.</returns>
    public static IByteSource FromByteChunks(IObservable<IEnumerable<byte>> byteChunks, Maybe<long> length = default)
    {
        return new ByteSource(byteChunks, length);
    }

    /// <summary>
    /// Creates a ByteSource from an observable of byte arrays.
    /// </summary>
    /// <remarks>
    /// The source is <paramref name="byteObservable"/> as it is, so the observable has to meet the contract of
    /// <see cref="IByteSource"/> itself: cold, the whole sequence for every subscription, what a subscription
    /// acquires released when it ends, and no array touched again after it is emitted. A hot or single-use
    /// observable makes a source that breaks the contract for its consumers.
    /// </remarks>
    /// <param name="byteObservable">Observable sequence where each item is an array of bytes.</param>
    /// <param name="length">The number of bytes each subscription yields, when it is known without reading them.</param>
    /// <returns>An IByteSource.</returns>
    public static IByteSource FromByteObservable(IObservable<byte[]> byteObservable, Maybe<long> length = default)
    {
        return new ByteSource(byteObservable, length);
    }

    /// <inheritdoc cref="FromByteObservable(IObservable{byte[]}, Maybe{long})" />
    public static IByteSource FromByteObservable(IObservable<byte[]> byteObservable, long length)
    {
        return new ByteSource(byteObservable, Maybe.From(length));
    }

    /// <summary>
    /// Concatenates byte sources while preserving the total length when every source provides it.
    /// </summary>
    /// <remarks>
    /// Meets the contract of <see cref="IByteSource"/> as its parts do. A subscription subscribes to one part
    /// at a time, in order, so a part opens its resources only when the previous one has completed.
    /// </remarks>
    public static IByteSource Concat(params IByteSource[] sources)
    {
        return Concat((IEnumerable<IByteSource>)sources);
    }

    /// <summary>
    /// Concatenates byte sources while preserving the total length when every source provides it.
    /// </summary>
    /// <remarks>
    /// Meets the contract of <see cref="IByteSource"/> as its parts do. A subscription subscribes to one part
    /// at a time, in order, so a part opens its resources only when the previous one has completed.
    /// </remarks>
    public static IByteSource Concat(IEnumerable<IByteSource> sources)
    {
        var sourceList = sources.ToList();
        if (sourceList.Count == 0)
        {
            return FromBytes([]);
        }

        var concatenated = sourceList.Select(source => source.Bytes).Concat();
        var concatenatedLength = sourceList.All(source => source.Length.HasValue)
            ? Maybe.From(sourceList.Sum(source => source.Length.Value))
            : Maybe<long>.None;

        return FromByteObservable(concatenated, concatenatedLength);
    }

    /// <summary>
    /// Creates a ByteSource from a synchronous Stream factory.
    /// Use the overload that accepts <see cref="Maybe{T}"/> when the length is known without opening the stream.
    /// </summary>
    /// <remarks>
    /// Meets the contract of <see cref="IByteSource"/> when <paramref name="streamFactory"/> returns a new stream,
    /// at the start of the content, on every call: each subscription calls it once, reads that stream to its end
    /// and disposes it before it signals the completion or the error, or once the read that is pending returns
    /// when the subscription is disposed. Creating the source does not call the factory.
    /// <para>
    /// The stream is read on the thread pool, without waiting for the subscriber to hold its subscription. A
    /// subscriber that unsubscribes at a chunk it holds the subscription for stops the reading at that chunk. One
    /// that unsubscribes at the first chunks (<c>FirstAsync</c>, <c>Take</c>) of a stream whose reads complete
    /// synchronously, such as a <see cref="MemoryStream"/>, may find that the reading went further before the
    /// subscription reached it, up to the end of the stream and, in a <see cref="Concat(IByteSource[])"/>, into
    /// the next part: what was read is not delivered, and every stream that was opened is disposed.
    /// </para>
    /// </remarks>
    /// <param name="streamFactory">A factory method that returns a new Stream to read from. The source owns the stream it returns.</param>
    /// <param name="bufferSize">Size of each emitted chunk.</param>
    /// <returns>An IByteSource.</returns>
    public static IByteSource FromStreamFactory(
        Func<Stream> streamFactory,
        int bufferSize = DefaultBufferSize)
    {
        return FromStreamFactory(streamFactory, Maybe<long>.None, bufferSize);
    }

    /// <inheritdoc cref="FromStreamFactory(Func{Stream}, int)" />
    /// <param name="streamFactory">A factory method that returns a new Stream to read from. The source owns the stream it returns.</param>
    /// <param name="length">The number of bytes of every stream the factory returns, when it is known without opening one.</param>
    /// <param name="bufferSize">Size of each emitted chunk.</param>
    public static IByteSource FromStreamFactory(
        Func<Stream> streamFactory,
        Maybe<long> length,
        int bufferSize = DefaultBufferSize)
    {
        return new ByteSource(Observable.Defer(() => streamFactory().ToObservable(bufferSize)), length);
    }

    /// <summary>
    /// Creates a single-use ByteSource from a Stream instance. Prefer
    /// <see cref="FromStreamFactory(Func{Stream}, int)"/> or <see cref="FromAsyncStreamFactory(Func{Task{Stream}}, int)"/>.
    /// </summary>
    /// <remarks>
    /// This source does not meet the contract of <see cref="IByteSource"/>, because a stream that is already
    /// open can be read only once: the first subscription reads <paramref name="stream"/> from its current
    /// position and disposes it, and every later subscription fails with an <see cref="InvalidOperationException"/>
    /// that says the source is single-use. <see cref="IByteSource.Length"/> is empty from the first subscription
    /// on. The stream is not disposed if the source is never subscribed. Do not hand such a source to code that
    /// may read it more than once, such as code that measures or hashes a source before writing it.
    /// </remarks>
    /// <param name="stream">An existing Stream instance. The source disposes it after its first subscription.</param>
    /// <param name="bufferSize">Size of each emitted chunk.</param>
    /// <returns>An IByteSource that can be subscribed once.</returns>
    [Obsolete(SingleUseStreamSource.Obsolete)]
    public static IByteSource FromStream(
        Stream stream,
        int bufferSize = DefaultBufferSize)
    {
        if (stream == null)
        {
            throw new ArgumentNullException(nameof(stream));
        }

        return new SingleUseStreamSource(stream, GetRemainingLength(stream), bufferSize);
    }

    /// <inheritdoc cref="FromStream(Stream, int)" />
    /// <param name="stream">An existing Stream instance. The source disposes it after its first subscription.</param>
    /// <param name="length">The number of bytes left in the stream, when it is known.</param>
    /// <param name="bufferSize">Size of each emitted chunk.</param>
    [Obsolete(SingleUseStreamSource.Obsolete)]
    public static IByteSource FromStream(
        Stream stream,
        Maybe<long> length,
        int bufferSize = DefaultBufferSize)
    {
        if (stream == null)
        {
            throw new ArgumentNullException(nameof(stream));
        }

        return new SingleUseStreamSource(stream, length, bufferSize);
    }

    /// <summary>
    /// Creates a ByteSource from a string using a specified encoding and buffer size.
    /// Length metadata is computed from the encoded byte count.
    /// </summary>
    /// <remarks>
    /// Meets the contract of <see cref="IByteSource"/> with nothing to open or release: every subscription
    /// emits the encoded string in new chunks.
    /// </remarks>
    /// <param name="str">The source string.</param>
    /// <param name="encoding">The text encoding to use. Defaults to UTF-8 if null.</param>
    /// <param name="bufferSize">Size of each emitted chunk.</param>
    /// <returns>An IByteSource.</returns>
    public static IByteSource FromString(
        string str,
        Encoding? encoding,
        int bufferSize = DefaultBufferSize)
    {
        encoding ??= Encoding.UTF8;

        return new ByteSource(str.ToByteStream(encoding, bufferSize), Maybe.From((long)encoding.GetByteCount(str)));
    }

    /// <summary>
    /// Creates a ByteSource from a string encoded as UTF-8.
    /// </summary>
    /// <inheritdoc cref="FromString(string, Encoding?, int)" path="/remarks" />
    public static IByteSource FromString(
        string str)
    {
        return FromString(str, Encoding.UTF8);
    }

    /// <summary>
    /// Creates a ByteSource from an asynchronous Stream factory.
    /// Use the overload that accepts <see cref="Maybe{T}"/> when the length is known before the stream is created.
    /// </summary>
    /// <remarks>
    /// Meets the contract of <see cref="IByteSource"/> when <paramref name="streamFactory"/> produces a new
    /// stream, at the start of the content, on every call: each subscription calls it once, reads that stream to
    /// its end and disposes it before it signals the completion or the error, or once the read that is pending
    /// returns when the subscription is disposed. A stream the factory produces after the subscription was disposed
    /// is disposed once it arrives, without being read, and a factory that fails after it has no one to tell: its
    /// error is dropped. Creating the source does not call the factory, and a factory that fails makes that
    /// subscription fail. This is the factory for content that has to be requested, such as a download: the
    /// request is made when the source is read.
    /// </remarks>
    /// <param name="streamFactory">A factory method that returns a Task of a new Stream to read from. The source owns the stream it produces.</param>
    /// <param name="bufferSize">Size of each emitted chunk.</param>
    /// <returns>An IByteSource.</returns>
    public static IByteSource FromAsyncStreamFactory(
        Func<Task<Stream>> streamFactory,
        int bufferSize = DefaultBufferSize)
    {
        return FromAsyncStreamFactory(streamFactory, Maybe<long>.None, bufferSize);
    }

    /// <inheritdoc cref="FromAsyncStreamFactory(Func{Task{Stream}}, int)" />
    /// <param name="streamFactory">A factory method that returns a Task of a new Stream to read from. The source owns the stream it produces.</param>
    /// <param name="length">The number of bytes of every stream the factory produces, when it is known without creating one.</param>
    /// <param name="bufferSize">Size of each emitted chunk.</param>
    public static IByteSource FromAsyncStreamFactory(
        Func<Task<Stream>> streamFactory,
        Maybe<long> length,
        int bufferSize = DefaultBufferSize)
    {
        return FromAsyncStreamFactory(_ => streamFactory(), length, bufferSize);
    }

    /// <summary>
    /// The source of <see cref="FromAsyncStreamFactory(Func{Task{Stream}}, int)"/> for a factory that can be stopped:
    /// the token it is given is cancelled when the subscription that called it is disposed.
    /// </summary>
    internal static IByteSource FromAsyncStreamFactory(
        Func<CancellationToken, Task<Stream>> streamFactory,
        Maybe<long> length,
        int bufferSize = DefaultBufferSize)
    {
        return new ByteSource(
            ObservableFactory.UsingAsync(
                async cancellationToken => new UnreadStream(await streamFactory(cancellationToken).ConfigureAwait(false)),
                unread => unread.HandOver().ToObservable(bufferSize)),
            length);
    }

    /// <summary>
    /// Creates a ByteSource from an async factory that produces a disposable resource,
    /// which is then transformed into a ByteSource. The resource is created lazily on subscription
    /// and disposed automatically when the stream completes or errors.
    /// </summary>
    /// <remarks>
    /// Meets the contract of <see cref="IByteSource"/> when the source built from the resource does: each
    /// subscription calls <paramref name="resourceFactory"/> once and disposes that resource exactly once, so two
    /// subscriptions never share a resource. Creating the source does not call the factory. A failed
    /// <see cref="Result{T}"/> of the factory makes the subscription fail with its error, and so does a failure of
    /// the function that builds the source from the resource, after the resource is disposed. When the source
    /// built from the resource completes or fails, the resource is disposed once that source is released and
    /// before the completion or the error is delivered. When the subscription is disposed, the resource is
    /// disposed once the source built from it is released or, if the factory is still running, once the factory
    /// produces it; the operations that return a <c>Result</c>, such as <c>ReadAll</c>, deliver it after that.
    /// </remarks>
    /// <typeparam name="T">The type of the disposable resource.</typeparam>
    /// <param name="resourceFactory">Async factory that creates the disposable resource wrapped in a Result.</param>
    /// <param name="byteSourceFactory">Function that creates an IByteSource from the resource.</param>
    /// <param name="length">The number of bytes each subscription yields, when it is known without reading them.</param>
    /// <returns>An IByteSource that manages the resource lifecycle.</returns>
    public static IByteSource FromDisposableAsync<T>(
        Func<Task<Result<T>>> resourceFactory,
        Func<T, IByteSource> byteSourceFactory,
        Maybe<long> length = default) where T : IDisposable
    {
        return FromDisposableAsync(resourceFactory, resource => Result.Success(byteSourceFactory(resource)), length);
    }

    /// <summary>
    /// Creates a ByteSource from an async factory that produces a disposable resource,
    /// which is then transformed into a ByteSource. The transform can fail, returning a Result.
    /// The resource is created lazily on subscription and disposed automatically.
    /// </summary>
    /// <typeparam name="T">The type of the disposable resource.</typeparam>
    /// <param name="resourceFactory">Async factory that creates the disposable resource wrapped in a Result.</param>
    /// <param name="transform">Function that transforms the resource into a Result&lt;IByteSource&gt;.</param>
    /// <param name="length">The number of bytes each subscription yields, when it is known without reading them.</param>
    /// <returns>An IByteSource that manages the resource lifecycle.</returns>
    /// <inheritdoc cref="FromDisposableAsync{T}(Func{Task{Result{T}}}, Func{T, IByteSource}, Maybe{long})" path="/remarks" />
    public static IByteSource FromDisposableAsync<T>(
        Func<Task<Result<T>>> resourceFactory,
        Func<T, Result<IByteSource>> transform,
        Maybe<long> length = default) where T : IDisposable
    {
        return FromDisposableAsync(resourceFactory, resource => Task.FromResult(transform(resource)), length);
    }

    /// <summary>
    /// Creates a ByteSource from an async factory that produces a disposable resource,
    /// which is then transformed asynchronously into a ByteSource. The transform can fail.
    /// The resource is created lazily on subscription and disposed automatically.
    /// </summary>
    /// <typeparam name="T">The type of the disposable resource.</typeparam>
    /// <param name="resourceFactory">Async factory that creates the disposable resource wrapped in a Result.</param>
    /// <param name="transformAsync">Async function that transforms the resource into a Result&lt;IByteSource&gt;.</param>
    /// <param name="length">The number of bytes each subscription yields, when it is known without reading them.</param>
    /// <returns>An IByteSource that manages the resource lifecycle.</returns>
    /// <inheritdoc cref="FromDisposableAsync{T}(Func{Task{Result{T}}}, Func{T, IByteSource}, Maybe{long})" path="/remarks" />
    public static IByteSource FromDisposableAsync<T>(
        Func<Task<Result<T>>> resourceFactory,
        Func<T, Task<Result<IByteSource>>> transformAsync,
        Maybe<long> length = default) where T : IDisposable
    {
        return new ByteSource(
            ObservableFactory.UsingAsync(() => Own(resourceFactory, transformAsync), owned => owned.Source.Bytes),
            length);
    }

    /// <summary>The size of the chunks of a source of the pull factories that is not told another one: 64 KiB.</summary>
    public const int DefaultChunkSize = Pull.ByteSource.DefaultChunkSize;

    /// <summary>A source with no bytes, whose length is 0.</summary>
    /// <inheritdoc cref="FromChunks" path="/remarks" />
    public static IByteSource Empty => Pull.ByteSource.Empty;

    /// <summary>
    /// Creates a source over a sequence of chunks that is pulled, for whoever writes an operator. A read enumerates
    /// what <paramref name="read"/> returns for its token, and drops the empty chunks.
    /// </summary>
    /// <remarks>
    /// This source implements <see cref="IByteSource.Chunks"/>, and a reader of them gets the next chunk only when
    /// it asks, and has what the read acquired released when the disposal of its enumerator completes.
    /// <see cref="IByteSource.Bytes"/> reads those chunks, each copied into a new array: a completion or an error
    /// arrives once what the read acquired is released, but a subscription that is disposed does not wait for that
    /// release, and neither do the operations over <see cref="IByteSource.Bytes"/> that return a <c>Result</c>, such
    /// as <c>ReadAll</c> and <c>WriteTo</c>, when they are cancelled.
    /// </remarks>
    /// <param name="read">
    /// Starts a read of the whole content; it is called at the first <c>MoveNextAsync</c> of each read. What the
    /// read acquired is released when its enumerator is disposed, and a chunk is never written again once it is
    /// yielded.
    /// </param>
    /// <param name="length">The number of bytes of every read, when it is known without reading. A read that yields another number of bytes fails.</param>
    public static IByteSource FromChunks(Func<CancellationToken, IAsyncEnumerable<ReadOnlyMemory<byte>>> read, Maybe<long> length = default)
    {
        return Pull.ByteSource.FromChunks(read, length);
    }

    /// <summary>
    /// Creates a source over what a function writes to a stream, such as an archive writer. A read runs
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
    /// <para><inheritdoc cref="FromChunks" path="/remarks/node()" /></para>
    /// </remarks>
    /// <param name="write">Writes the whole content to the stream on every call, and observes the token.</param>
    /// <param name="length">The number of bytes of every read, when it is known without writing them. A read that yields another number of bytes fails.</param>
    public static IByteSource FromWriter(Func<Stream, CancellationToken, Task<Result>> write, Maybe<long> length = default)
    {
        return Pull.ByteSource.FromWriter(write, length);
    }

    /// <summary>
    /// Creates a source that is decided when it is read. A read calls <paramref name="factory"/> with its token and
    /// reads the source it returns; a failed <see cref="Result"/> fails the read.
    /// </summary>
    /// <inheritdoc cref="FromChunks" path="/remarks" />
    /// <param name="factory">Gives the source to read on every call.</param>
    /// <param name="length">The number of bytes of every read, when it is known without calling the factory. A read that yields another number of bytes fails.</param>
    public static IByteSource Defer(Func<CancellationToken, Task<Result<IByteSource>>> factory, Maybe<long> length = default)
    {
        return Pull.ByteSource.Defer(factory, length);
    }

    /// <summary>
    /// Creates a source over a resource that each read acquires and releases. A read calls
    /// <paramref name="acquire"/> with its token, reads the source that <paramref name="use"/> builds from the
    /// resource, and disposes the resource once that read has ended by any path, also when <paramref name="use"/>
    /// throws; with <c>DisposeAsync</c> when the resource is an <see cref="IAsyncDisposable"/>.
    /// </summary>
    /// <remarks>
    /// A failed <see cref="Result"/> of <paramref name="acquire"/> fails the read, and there is nothing to dispose.
    /// A resource that arrives once the token is cancelled is disposed without being used. When building the source
    /// from the resource can fail, <paramref name="use"/> returns a <see cref="Defer"/>.
    /// <para><inheritdoc cref="FromChunks" path="/remarks/node()" /></para>
    /// </remarks>
    /// <typeparam name="T">The type of the resource.</typeparam>
    /// <param name="acquire">Acquires a new resource on every call. The source owns it.</param>
    /// <param name="use">Builds the source to read from the resource.</param>
    /// <param name="length">The number of bytes of every read, when it is known without acquiring the resource. A read that yields another number of bytes fails.</param>
    public static IByteSource Using<T>(Func<CancellationToken, Task<Result<T>>> acquire, Func<T, IByteSource> use, Maybe<long> length = default) where T : IDisposable
    {
        return Pull.ByteSource.Using(acquire, use, length);
    }

    /// <summary>
    /// Creates a source over an observable of chunks, for whoever has the content only as Rx. A read subscribes once,
    /// unless its token is already cancelled, and disposes the subscription when it ends by any path; an
    /// <c>OnError</c> fails the read.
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
    /// <para><inheritdoc cref="FromChunks" path="/remarks/node()" /></para>
    /// </remarks>
    /// <param name="chunks">
    /// A cold observable: every subscription yields the whole content, releases what it acquired when it is
    /// disposed, and never writes a memory it has pushed.
    /// </param>
    /// <param name="length">The number of bytes of every read, when it is known without subscribing. A read that yields another number of bytes fails.</param>
    public static IByteSource FromObservable(IObservable<ReadOnlyMemory<byte>> chunks, Maybe<long> length = default)
    {
        return Pull.ByteSource.FromObservable(chunks, length);
    }

    /// <summary>
    /// Creates a source over text lines. A read enumerates <paramref name="lines"/> with its token and yields each
    /// line followed by <paramref name="newLine"/>, encoded with <paramref name="encoding"/> (UTF-8 when it is null,
    /// without a preamble), one chunk per line. A null line is written as an empty one. The source has no length.
    /// </summary>
    /// <remarks>
    /// Every read enumerates <paramref name="lines"/> again, so the source can be read again when it can, and
    /// disposes its enumerator when the read ends by any path. What the enumeration throws fails the read.
    /// <para><inheritdoc cref="FromChunks" path="/remarks/node()" /></para>
    /// </remarks>
    /// <param name="lines">The lines of the content, without their terminator.</param>
    /// <param name="encoding">The encoding of the bytes.</param>
    /// <param name="newLine">The terminator written after each line.</param>
    public static IByteSource FromLines(IAsyncEnumerable<string> lines, Encoding? encoding = null, string newLine = "\n")
    {
        return Pull.ByteSource.FromLines(lines, encoding, newLine);
    }

    /// <summary>
    /// Creates a source over the content of an HTTP or HTTPS URI: the one way to build a source from a URI. Creating
    /// it does no I/O, so there is no task to await and no token to give. A read sends one GET with
    /// <paramref name="client"/> and reads the body of the response, which it disposes when the read ends by any
    /// path. The source has no length, since it is known only once a request is answered.
    /// </summary>
    /// <remarks>
    /// A request that fails and a status that is not a success fail the read with a message that names the URI, and
    /// a URI that is not an absolute HTTP or HTTPS one fails it without a request. A read is cancelled with its own
    /// token (the one given to <c>ReadAll</c> or <c>WriteTo</c>, or to the enumeration of
    /// <see cref="IByteSource.Chunks"/>), which cancels the request in flight.
    /// <para><inheritdoc cref="FromChunks" path="/remarks/node()" /></para>
    /// </remarks>
    /// <param name="uri">The address of the content.</param>
    /// <param name="client">The client that sends the request of each read, with the handlers, the proxy and the pooling of the application. The source does not dispose it.</param>
    public static IByteSource FromUri(Uri uri, HttpClient client)
    {
        return Pull.ByteSource.FromUri(uri, client);
    }

    /// <summary>
    /// Creates the source of <see cref="FromUri(Uri, HttpClient)"/> over the URI that <paramref name="uri"/> writes.
    /// Nothing is sent to tell whether it is one.
    /// </summary>
    /// <remarks><inheritdoc cref="FromUri(Uri, HttpClient)" path="/remarks/node()" /></remarks>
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
        return Pull.ByteSource.FromUri(uri, client);
    }

    /// <summary>Creates a source whose every read fails with <paramref name="error"/>. It has no length.</summary>
    /// <param name="error">The error of every read. It is not empty.</param>
    public static IByteSource Failed(string error)
    {
        return Pull.ByteSource.Failed(error);
    }

    /// <summary>
    /// Subscribes to the underlying IObservable of byte arrays.
    /// </summary>
    /// <param name="observer">Observer that will receive the byte arrays.</param>
    /// <returns>A disposable subscription.</returns>
    public IDisposable Subscribe(IObserver<byte[]> observer)
    {
        return Bytes.Subscribe(observer);
    }

    /// <summary>
    /// Creates the resource of one subscription of <c>FromDisposableAsync</c> and the source built from it. When
    /// the source cannot be built, the resource never reaches its owner, so this disposes it before it fails.
    /// </summary>
    private static async Task<Owned<T>> Own<T>(
        Func<Task<Result<T>>> resourceFactory,
        Func<T, Task<Result<IByteSource>>> transformAsync) where T : IDisposable
    {
        var resource = await resourceFactory().ConfigureAwait(false);
        if (resource.IsFailure)
        {
            throw new InvalidOperationException(resource.Error);
        }

        Result<IByteSource> source;
        try
        {
            source = await transformAsync(resource.Value).ConfigureAwait(false);
        }
        catch
        {
            resource.Value.Dispose();
            throw;
        }

        if (source.IsFailure)
        {
            resource.Value.Dispose();
            throw new InvalidOperationException(source.Error);
        }

        return new Owned<T>(resource.Value, source.Value);
    }

    private static Maybe<long> GetRemainingLength(Stream stream)
    {
        if (!stream.CanSeek)
        {
            return Maybe<long>.None;
        }

        return Math.Max(0, stream.Length - stream.Position);
    }

    /// <summary>
    /// The stream of one subscription of <c>FromAsyncStreamFactory</c> until it is handed over to its reading, which
    /// disposes it from then on: disposing it disposes only a stream that was never handed over.
    /// </summary>
    private sealed class UnreadStream(Stream stream) : IDisposable
    {
        private Stream? unread = stream;

        public Stream HandOver() => Interlocked.Exchange(ref unread, null) ?? throw new InvalidOperationException("The stream was already handed over or disposed.");

        public void Dispose() => Interlocked.Exchange(ref unread, null)?.Dispose();
    }

    /// <summary>The resource of one subscription of <c>FromDisposableAsync</c> with the source built from it: disposing it disposes the resource.</summary>
    private sealed class Owned<T>(T resource, IByteSource source) : IDisposable where T : IDisposable
    {
        public IByteSource Source => source;

        public void Dispose() => resource.Dispose();
    }

    /// <summary>The source of <see cref="FromStream(Stream, int)"/>: it reads its stream at its first subscription only.</summary>
    private sealed class SingleUseStreamSource : IByteSource
    {
        public const string Obsolete = "A source over one Stream can be read only once. Use FromStreamFactory or FromAsyncStreamFactory, which open a new stream for every read.";

        private const string AlreadyRead = "This source is single-use: it was built by ByteSource.FromStream over one Stream, which it has already read. Build it with ByteSource.FromStreamFactory or ByteSource.FromAsyncStreamFactory to read it more than once.";

        private readonly Maybe<long> length;
        private int subscribed;

        public SingleUseStreamSource(Stream stream, Maybe<long> length, int bufferSize)
        {
            this.length = length;
            Bytes = Observable.Defer(() => Interlocked.Exchange(ref subscribed, 1) == 0
                ? stream.ToObservable(bufferSize)
                : Observable.Throw<byte[]>(new InvalidOperationException(AlreadyRead)));
        }

        public IObservable<byte[]> Bytes { get; }

        public Maybe<long> Length => Volatile.Read(ref subscribed) == 0 ? length : Maybe<long>.None;

        public IDisposable Subscribe(IObserver<byte[]> observer) => Bytes.Subscribe(observer);
    }
}
