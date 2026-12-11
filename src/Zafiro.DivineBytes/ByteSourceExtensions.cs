using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Text;
using CSharpFunctionalExtensions;
using Zafiro.CSharpFunctionalExtensions;
using Zafiro.Reactive;

namespace Zafiro.DivineBytes;

public static class ByteSourceExtensions
{
    public static Stream ToStream(this IByteSource byteSource) => byteSource.Bytes.ToStream();

    /// <summary>
    /// Creates a seekable <see cref="Stream"/> by blocking until the complete observable has been materialized.
    /// </summary>
    /// <remarks>
    /// This is a synchronous bridge for APIs that require a seekable stream and inspect <see cref="Stream.Length"/>.
    /// It must not be called from inside an Rx subscription/operator, <c>CurrentThreadScheduler</c> work item,
    /// UI thread, or any code path already executing as part of the same observable pipeline. Doing so can deadlock
    /// when the source is scheduled on the current thread. Prefer <c>WriteTo</c> at an imperative boundary
    /// and pass a real seekable stream, such as a temporary <see cref="FileStream"/>, to synchronous APIs.
    /// Use <see cref="ReadAll"/> only when the payload is known to be small or the target API requires
    /// <c>byte[]</c>.
    /// </remarks>
    public static Stream ToStreamSeekable(this IByteSource byteSource) => byteSource.Bytes.ToStreamSeekable();

    /// <summary>
    /// Reads the entire IByteSource into memory as a single byte array.
    /// Any error in the underlying observable (I/O, decoding, pipeline) and the cancellation of
    /// <paramref name="cancellationToken"/> are returned as a failed Result instead of throwing.
    /// </summary>
    /// <remarks>
    /// The result arrives, also on failure and cancellation, once the source has released what it opened, as the
    /// contract of <see cref="IByteSource"/> says: with a read of a stream still pending, when that read returns.
    /// Known gap: a failure or a cancellation that arrives while a <see cref="ByteSource.Concat(IByteSource[])"/>
    /// is opening its next part does not wait for that part, which is released shortly after the result.
    /// This buffers the complete source in memory. Use it only for payloads that are known to be small or when a
    /// target API really requires <c>byte[]</c>. For large payloads, stream to the destination or materialize to a
    /// temporary file at the boundary that requires seeking.
    /// </remarks>
    public static async Task<Result<byte[]>> ReadAll(
        this IByteSource source,
        CancellationToken cancellationToken = default)
    {
        if (source == null)
        {
            throw new ArgumentNullException(nameof(source));
        }

        // WriteTo decides how a read ends: the first failure or the cancellation, as a Result, once the source is released.
        using var content = new MemoryStream();
        var written = await source.WriteTo(content, cancellationToken: cancellationToken).ConfigureAwait(false);

        return written.Map(() => content.ToArray());
    }

    /// <summary>
    /// Reads the entire IByteSource and decodes it as text using the given encoding.
    /// Any error in the underlying observable (I/O, decoding, pipeline)
    /// is captured and returned as a failed Result instead of throwing.
    /// </summary>
    /// <remarks>
    /// This buffers the complete source in memory before decoding. Use it only for text payloads that are known to
    /// be small.
    /// </remarks>
    public static async Task<Result<string>> ReadAllText(
        this IByteSource source,
        Encoding? encoding = null,
        CancellationToken cancellationToken = default)
    {
        if (source == null)
        {
            throw new ArgumentNullException(nameof(source));
        }

        var bytes = await source.ReadAll(cancellationToken).ConfigureAwait(false);

        return bytes.Bind(content => Result.Try(() => (encoding ?? Encoding.UTF8).GetString(content)));
    }

    /// <summary>
    /// Wraps the byte chunks of the source in Result&lt;byte[]&gt; so that errors
    /// are surfaced as a single failed Result item instead of OnError.
    /// Useful when you want streaming with functional error handling.
    /// </summary>
    public static IObservable<Result<byte[]>> ToResultSequence(this IByteSource source)
    {
        if (source == null)
        {
            throw new ArgumentNullException(nameof(source));
        }

        return source.Bytes.ToResult();
    }

    /// <summary>
    /// Chunked write emitting per-chunk results. Default is zero-copy (fast). For a defensive copy per chunk, use WriteToChunkedSafe.
    /// </summary>
    public static IObservable<Result> WriteToChunked(this IByteSource byteSource, Stream destination, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = null, CancellationToken cancellationToken = default)
        => byteSource.Bytes.WriteTo(destination, chunkReadTimeout, scheduler, cancellationToken);

    /// <summary>
    /// Chunked write with defensive copy per chunk (safe for buffer-reusing producers).
    /// </summary>
    public static IObservable<Result> WriteToChunkedSafe(this IByteSource byteSource, Stream destination, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = null, CancellationToken cancellationToken = default)
        => byteSource.Bytes.WriteToSafe(destination, chunkReadTimeout, scheduler, cancellationToken);

    /// <summary>
    /// Final-result write (default is zero-copy): the result of the first failure, or a success once every chunk is written.
    /// A failed write, an error of the source, the read timeout and cancellation are returned as a failure, never thrown.
    /// </summary>
    /// <remarks>
    /// The result arrives once the source has released what it opened, as the contract of <see cref="IByteSource"/>
    /// says. A failure that ends the write during a read of a stream (a failed write, the read timeout, the
    /// cancellation) cancels that read through its token and arrives when the read returns: at once from a stream
    /// that honours the token, and when the read ends from one that ignores it.
    /// Known gap: a failure that arrives while a <see cref="ByteSource.Concat(IByteSource[])"/> is opening its
    /// next part does not wait for that part, which is released shortly after the result.
    /// </remarks>
    public static Task<Result> WriteTo(this IByteSource byteSource, Stream destination, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = null, CancellationToken cancellationToken = default)
        => byteSource.WriteToChunked(destination, chunkReadTimeout, scheduler, cancellationToken).LastAsync().ToTask();

    /// <summary>
    /// Final-result write with defensive copy per chunk.
    /// </summary>
    public static Task<Result> WriteToSafe(this IByteSource byteSource, Stream destination, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = null, CancellationToken cancellationToken = default)
        => byteSource.WriteToChunkedSafe(destination, chunkReadTimeout, scheduler, cancellationToken).LastAsync().ToTask();

    public static Task<Result> WriteTo(this IByteSource byteSource, string path, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = null, CancellationToken cancellationToken = default)
        => WriteToFile(path, stream => byteSource.WriteTo(stream, chunkReadTimeout, scheduler, cancellationToken));

    public static Task<Result> WriteToSafe(this IByteSource byteSource, string path, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = null, CancellationToken cancellationToken = default)
        => WriteToFile(path, stream => byteSource.WriteToSafe(stream, chunkReadTimeout, scheduler, cancellationToken));

    private static async Task<Result> WriteToFile(string path, Func<Stream, Task<Result>> write)
    {
        if (path == null)
        {
            throw new ArgumentNullException(nameof(path));
        }

        var result = await Result.Try(async () =>
            {
                var directoryName = global::System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(directoryName))
                {
                    Directory.CreateDirectory(directoryName);
                }

                await using var stream = File.Open(path, FileMode.Create, FileAccess.Write, FileShare.None);
                return await write(stream).ConfigureAwait(false);
            })
            .ConfigureAwait(false);

        return result.Bind(written => written);
    }
}
