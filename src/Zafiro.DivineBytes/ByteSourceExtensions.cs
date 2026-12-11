using System.IO.Abstractions;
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
    /// Chunked write emitting per-chunk results. Each chunk is written as it is, without copying it: the consumer owns
    /// every chunk an <see cref="IByteSource"/> emits, as its contract says.
    /// </summary>
    public static IObservable<Result> WriteToChunked(this IByteSource byteSource, Stream destination, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = null, CancellationToken cancellationToken = default)
        => byteSource.Bytes.WriteTo(destination, chunkReadTimeout, scheduler, cancellationToken);

    /// <summary>
    /// Chunked write with defensive copy per chunk (safe for buffer-reusing producers).
    /// </summary>
    [Obsolete("Use WriteToChunked: the consumer owns every chunk an IByteSource emits, so no copy is needed.")]
    public static IObservable<Result> WriteToChunkedSafe(this IByteSource byteSource, Stream destination, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = null, CancellationToken cancellationToken = default)
        => byteSource.Bytes.WriteToSafe(destination, chunkReadTimeout, scheduler, cancellationToken);

    /// <summary>
    /// Final-result write: the result of the first failure, or a success once every chunk is written. Each chunk is
    /// written as it is, without copying it: the consumer owns every chunk an <see cref="IByteSource"/> emits.
    /// A failed write, an error of the source, the read timeout and cancellation are returned as a failure, never thrown.
    /// </summary>
    /// <remarks>
    /// The result arrives once the source has released what it opened, as the contract of <see cref="IByteSource"/>
    /// says. A failure that ends the write during a read of a stream (a failed write, the read timeout, the
    /// cancellation) cancels that read through its token and arrives when the read returns: at once from a stream
    /// that honours the token, and when the read ends from one that ignores it. A failure that ends the write during
    /// a write to <paramref name="destination"/> cancels that write the same way and arrives when it returns, so the
    /// caller can close the destination as soon as it has the result.
    /// Known gaps: a failure that arrives while a <see cref="ByteSource.Concat(IByteSource[])"/> is opening its
    /// next part does not wait for that part, which is released shortly after the result; nor does one that arrives
    /// on another thread while the write of the next chunk is being started.
    /// </remarks>
    public static Task<Result> WriteTo(this IByteSource byteSource, Stream destination, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = null, CancellationToken cancellationToken = default)
        => byteSource.WriteToChunked(destination, chunkReadTimeout, scheduler, cancellationToken).LastAsync().ToTask();

    /// <summary>
    /// Final-result write with defensive copy per chunk.
    /// </summary>
    [Obsolete("Use WriteTo: the consumer owns every chunk an IByteSource emits, so no copy is needed.")]
    public static Task<Result> WriteToSafe(this IByteSource byteSource, Stream destination, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = null, CancellationToken cancellationToken = default)
        => byteSource.WriteToChunkedSafe(destination, chunkReadTimeout, scheduler, cancellationToken).LastAsync().ToTask();

    /// <summary>
    /// Writes the whole source to the file at <paramref name="path"/>, creating its missing parent directories, and
    /// replaces that file only once every byte is written: on failure or cancellation the file is as it was before
    /// the call, absent or with its previous content.
    /// </summary>
    /// <remarks>
    /// The bytes go to a temporary file, <c>.&lt;random&gt;.tmp</c> in the destination's directory,
    /// which is moved over the destination on success and deleted on failure; the result arrives after either.
    /// The volume needs room for the new file while the previous one still exists. The destination becomes a new
    /// file: the permissions, owner and attributes of a previous one are not kept, and a destination that is a
    /// symbolic or hard link is replaced, not written through. On Windows, the move fails while another process
    /// holds the destination open, and the destination is kept.
    /// </remarks>
    public static Task<Result> WriteTo(this IByteSource byteSource, string path, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = null, CancellationToken cancellationToken = default)
        => WriteToFile(LocalDisk, path, Maybe<string>.None, stream => byteSource.WriteTo(stream, chunkReadTimeout, scheduler, cancellationToken));

    /// <summary>
    /// <see cref="WriteTo(IByteSource, string, TimeSpan?, IScheduler?, CancellationToken)"/> with its temporary file in
    /// <paramref name="temporaryDirectory"/> instead of the destination's directory, for a caller that keeps the files
    /// of writes in flight apart from its own, such as a store that lists its directory. The temporary directory is
    /// created when it is missing.
    /// </summary>
    /// <remarks>
    /// Give a directory on the destination's volume: there the final move is a rename, and the destination is
    /// replaced at once; on another volume the move copies the file, and a crash during the copy leaves the
    /// destination half-written. The remarks of the path overload apply.
    /// </remarks>
    public static Task<Result> WriteTo(this IByteSource byteSource, string path, string temporaryDirectory, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = null, CancellationToken cancellationToken = default)
    {
        if (temporaryDirectory == null)
        {
            throw new ArgumentNullException(nameof(temporaryDirectory));
        }

        return WriteToFile(LocalDisk, path, Maybe.From(temporaryDirectory), stream => byteSource.WriteTo(stream, chunkReadTimeout, scheduler, cancellationToken));
    }

    /// <summary>
    /// <see cref="WriteTo(IByteSource, string, TimeSpan?, IScheduler?, CancellationToken)"/> on the file system
    /// <paramref name="destination"/> belongs to: writes the whole source to that file, creating its missing parent
    /// directories, and replaces it only once every byte is written: on failure or cancellation the file is as it was
    /// before the call, absent or with its previous content.
    /// </summary>
    /// <remarks>
    /// The temporary file, the move and the delete go through <see cref="IFileSystemInfo.FileSystem"/> of
    /// <paramref name="destination"/>, so a <c>MockFileSystem</c> is written and the disk is not. When the result
    /// arrives, <paramref name="destination"/> has been refreshed, as <see cref="FileInfo.Create"/> does: its
    /// <c>Exists</c>, <c>Length</c> and <c>Attributes</c> show the file as it is then. The remarks of the path
    /// overload apply.
    /// </remarks>
    public static async Task<Result> WriteTo(this IByteSource byteSource, IFileInfo destination, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = null, CancellationToken cancellationToken = default)
    {
        if (destination == null)
        {
            throw new ArgumentNullException(nameof(destination));
        }

        var written = await WriteToFile(destination.FileSystem, destination.FullName, Maybe<string>.None, stream => byteSource.WriteTo(stream, chunkReadTimeout, scheduler, cancellationToken))
            .ConfigureAwait(false);
        destination.Refresh();
        return written;
    }

    /// <summary>
    /// <see cref="WriteTo(IByteSource, string, TimeSpan?, IScheduler?, CancellationToken)"/> with a defensive copy
    /// per chunk: the destination is replaced only once the whole source is written.
    /// </summary>
    [Obsolete("Use WriteTo: the consumer owns every chunk an IByteSource emits, so no copy is needed.")]
    public static Task<Result> WriteToSafe(this IByteSource byteSource, string path, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = null, CancellationToken cancellationToken = default)
        => WriteToFile(LocalDisk, path, Maybe<string>.None, stream => byteSource.WriteToSafe(stream, chunkReadTimeout, scheduler, cancellationToken));

    private static readonly IFileSystem LocalDisk = new global::System.IO.Abstractions.FileSystem();

    private static async Task<Result> WriteToFile(IFileSystem fileSystem, string path, Maybe<string> temporaryDirectory, Func<Stream, Task<Result>> write)
    {
        if (path == null)
        {
            throw new ArgumentNullException(nameof(path));
        }

        // The temporary name does not grow with the destination's, so any name the destination may have fits.
        var directory = fileSystem.Path.GetDirectoryName(path);
        var temporaryParent = temporaryDirectory.GetValueOrDefault(directory ?? string.Empty);
        var random = fileSystem.Path.GetRandomFileName();
        var temporary = fileSystem.Path.Combine(temporaryParent, $".{random}.tmp");

        var created = Result.Try(() =>
        {
            foreach (var parent in new[] { directory, temporaryParent }.Where(parent => !string.IsNullOrWhiteSpace(parent)))
            {
                fileSystem.Directory.CreateDirectory(parent!);
            }

            return fileSystem.FileStream.New(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        });

        if (created.IsFailure)
        {
            return Result.Failure(created.Error);
        }

        var written = await Result.Try(async () =>
            {
                await using var stream = created.Value;
                return await write(stream).ConfigureAwait(false);
            })
            .ConfigureAwait(false);

        var outcome = written
            .Bind(result => result)
            .Bind(() => Result.Try(() => fileSystem.File.Move(temporary, path, overwrite: true)));

        if (outcome.IsSuccess)
        {
            return outcome;
        }

        var removed = Result.Try(() => fileSystem.File.Delete(temporary));
        return removed.IsSuccess
            ? outcome
            : Result.Failure($"{outcome.Error} (the temporary file {temporary} could not be deleted: {removed.Error})");
    }
}
