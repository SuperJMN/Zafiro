using System.IO.Abstractions;
using System.Reactive;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes
{
    public static partial class Sink
    {
        /// <summary>
        /// A sink that writes the bytes of a read to <paramref name="destination"/>, at its position: each chunk is
        /// written with <see cref="Stream.WriteAsync(ReadOnlyMemory{byte}, CancellationToken)"/>, and the next one is
        /// asked for only once that write has returned. A write that throws fails the run, and nothing is written
        /// after it.
        /// </summary>
        /// <remarks>
        /// The destination is neither flushed nor disposed, as <see cref="Stream.CopyToAsync(Stream)"/> leaves it: it
        /// belongs to the caller. Runs that overlap write to the same stream, so run this sink once at a time.
        /// </remarks>
        /// <param name="destination">The stream to write to.</param>
        public static Sink<Unit> To(Stream destination)
        {
            ArgumentNullException.ThrowIfNull(destination);

            return new Pull.ChunkSink<Unit>((_, cancellationToken) => new StreamRun(destination, cancellationToken));
        }

        /// <summary>
        /// A sink that writes the bytes of a read to the file at <paramref name="path"/>, creating its missing parent
        /// directories, and replaces that file only once every byte is written: when the read fails, is cancelled or
        /// stops early, the file is as it was, absent or with its previous content.
        /// </summary>
        /// <remarks>
        /// The bytes go to a temporary file, <c>.&lt;random&gt;.tmp</c> in the destination's directory, which is moved
        /// over the destination when the read ends and deleted otherwise; the run gives its value after either.
        /// Nothing is created before the read yields its first chunk or reaches its end. The volume needs room for
        /// the new file while the previous one still exists. The destination becomes a new file: the permissions,
        /// owner and attributes of a previous one are not kept, and a destination that is a symbolic or hard link is
        /// replaced, not written through. On Windows, the move fails while another process holds the destination
        /// open, and the destination is kept.
        /// </remarks>
        /// <param name="path">The file to write.</param>
        public static Sink<Unit> ToFile(string path) => ToFile(Pull.FileReplacement.LocalDisk, path, Maybe<string>.None);

        /// <summary>
        /// <see cref="ToFile(string)"/> on <paramref name="fileSystem"/>, with its temporary file in
        /// <paramref name="temporaryDirectory"/> when there is one, which is created when it is missing.
        /// </summary>
        internal static Sink<Unit> ToFile(IFileSystem fileSystem, string path, Maybe<string> temporaryDirectory)
        {
            ArgumentNullException.ThrowIfNull(fileSystem);
            ArgumentNullException.ThrowIfNull(path);

            return new Pull.ChunkSink<Unit>((_, cancellationToken) => new FileRun(Pull.FileReplacement.Create(fileSystem, path, temporaryDirectory), cancellationToken));
        }

        private sealed class StreamRun(Stream destination, CancellationToken cancellationToken) : Pull.SinkRun<Unit>
        {
            public override async ValueTask<bool> Offer(ReadOnlyMemory<byte> chunk)
            {
                await destination.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
                return true;
            }

            public override ValueTask<Result<Unit>> Complete() => ValueTask.FromResult(Result.Success(Unit.Default));

            public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        /// <summary>A run that writes to a replacement of a file, which it commits when it completes and abandons otherwise.</summary>
        private sealed class FileRun(Result<Pull.FileReplacement> created, CancellationToken cancellationToken) : Pull.SinkRun<Unit>
        {
            private bool completed;

            public override async ValueTask<bool> Offer(ReadOnlyMemory<byte> chunk)
            {
                var file = Pull.ReadFailure.ValueOrThrow(created);
                await file.Stream.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
                return true;
            }

            public override async ValueTask<Result<Unit>> Complete()
            {
                completed = true;
                if (created.IsFailure)
                {
                    return Result.Failure<Unit>(created.Error);
                }

                var committed = await created.Value.Commit().ConfigureAwait(false);
                return committed.Map(() => Unit.Default);
            }

            /// <summary>Abandons a replacement that was not completed: a temporary file that cannot be deleted fails the run.</summary>
            public override async ValueTask DisposeAsync()
            {
                if (completed || created.IsFailure)
                {
                    return;
                }

                var abandoned = await created.Value.Abandon().ConfigureAwait(false);
                if (abandoned.IsFailure)
                {
                    throw Pull.ReadFailure.Because(abandoned.Error);
                }
            }
        }
    }
}

namespace Zafiro.DivineBytes.Pull
{
    internal static partial class ByteSourceExtensions
    {
        /// <summary>
        /// Writes one read of the source to <paramref name="destination"/>: <c>Run(Sink.To(destination))</c>. Each
        /// write is awaited before the next chunk is asked for, so the source runs one chunk ahead at most.
        /// </summary>
        /// <remarks>
        /// The first failure, of the source or of a write, ends the write, and a cancellation is a failure too: the
        /// task gives it as a failed <see cref="Result"/> once the source is released. A limit on the time of each
        /// chunk is <see cref="Timeout"/>. The destination is neither flushed nor disposed.
        /// </remarks>
        /// <param name="source">The source to write.</param>
        /// <param name="destination">The stream to write to, at its position.</param>
        /// <param name="cancellationToken">Cancels the read and the write in flight.</param>
        public static Task<Result> WriteTo(this IByteSource source, Stream destination, CancellationToken cancellationToken = default)
            => Written(source, Sink.To(destination), cancellationToken);

        /// <summary>
        /// Writes one read of the source to the file at <paramref name="path"/>, replacing it only once every byte is
        /// written: <c>Run(Sink.ToFile(path))</c>, whose remarks apply.
        /// </summary>
        /// <param name="source">The source to write.</param>
        /// <param name="path">The file to write.</param>
        /// <param name="cancellationToken">Cancels the read, which leaves the file as it was.</param>
        public static Task<Result> WriteTo(this IByteSource source, string path, CancellationToken cancellationToken = default)
            => Written(source, Sink.ToFile(path), cancellationToken);

        /// <summary>
        /// <see cref="WriteTo(IByteSource, string, CancellationToken)"/> with its temporary file in
        /// <paramref name="temporaryDirectory"/> instead of the destination's directory, for a caller that keeps the
        /// files of writes in flight apart from its own, such as a store that lists its directory. The temporary
        /// directory is created when it is missing.
        /// </summary>
        /// <remarks>
        /// Give a directory on the destination's volume: there the final move is a rename, and the destination is
        /// replaced at once; on another volume the move copies the file, and a crash during the copy leaves the
        /// destination half-written.
        /// </remarks>
        /// <param name="source">The source to write.</param>
        /// <param name="path">The file to write.</param>
        /// <param name="temporaryDirectory">The directory of the temporary file.</param>
        /// <param name="cancellationToken">Cancels the read, which leaves the file as it was.</param>
        public static Task<Result> WriteTo(this IByteSource source, string path, string temporaryDirectory, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(temporaryDirectory);

            return Written(source, Sink.ToFile(FileReplacement.LocalDisk, path, Maybe.From(temporaryDirectory)), cancellationToken);
        }

        /// <summary>
        /// <see cref="WriteTo(IByteSource, string, CancellationToken)"/> on the file system
        /// <paramref name="destination"/> belongs to, so a <c>MockFileSystem</c> is written and the disk is not. When
        /// the result arrives, <paramref name="destination"/> has been refreshed: its <c>Exists</c>, <c>Length</c> and
        /// <c>Attributes</c> show the file as it is then.
        /// </summary>
        /// <param name="source">The source to write.</param>
        /// <param name="destination">The file to write.</param>
        /// <param name="cancellationToken">Cancels the read, which leaves the file as it was.</param>
        public static Task<Result> WriteTo(this IByteSource source, IFileInfo destination, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(destination);

            var writing = Written(source, Sink.ToFile(destination.FileSystem, destination.FullName, Maybe<string>.None), cancellationToken);
            return Refreshed(writing, destination);

            static async Task<Result> Refreshed(Task<Result> writing, IFileInfo destination)
            {
                var written = await writing.ConfigureAwait(false);
                destination.Refresh();
                return written;
            }
        }

        /// <summary>The one body of the overloads: <c>Run(sink)</c>, without its value.</summary>
        private static Task<Result> Written(IByteSource source, Sink<Unit> sink, CancellationToken cancellationToken)
        {
            return WithoutValue(source.Run(sink, cancellationToken));

            static async Task<Result> WithoutValue(Task<Result<Unit>> running) => await running.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The replacement of a file by a temporary one that is moved over it once it is whole (#143): what
    /// <c>WriteTo</c> a path and <see cref="Sink.ToFile(string)"/> write to, in both cores until the cut.
    /// </summary>
    internal sealed class FileReplacement
    {
        public static readonly IFileSystem LocalDisk = new global::System.IO.Abstractions.FileSystem();

        private readonly IFileSystem fileSystem;
        private readonly string path;
        private readonly string temporary;

        private FileReplacement(IFileSystem fileSystem, string path, string temporary, Stream stream)
        {
            this.fileSystem = fileSystem;
            this.path = path;
            this.temporary = temporary;
            Stream = stream;
        }

        /// <summary>The temporary file, open for writing.</summary>
        public Stream Stream { get; }

        /// <summary>
        /// Creates the missing parents of <paramref name="path"/> and of the temporary file, and the temporary file:
        /// <c>.&lt;random&gt;.tmp</c> in <paramref name="temporaryDirectory"/>, or in the destination's directory.
        /// </summary>
        public static Result<FileReplacement> Create(IFileSystem fileSystem, string path, Maybe<string> temporaryDirectory)
        {
            // The temporary name does not grow with the destination's, so any name the destination may have fits.
            var directory = fileSystem.Path.GetDirectoryName(path);
            var temporaryParent = temporaryDirectory.GetValueOrDefault(directory ?? string.Empty);
            var temporary = fileSystem.Path.Combine(temporaryParent, $".{fileSystem.Path.GetRandomFileName()}.tmp");

            return Result.Try(() =>
            {
                foreach (var parent in new[] { directory, temporaryParent }.Where(parent => !string.IsNullOrWhiteSpace(parent)))
                {
                    fileSystem.Directory.CreateDirectory(parent!);
                }

                var stream = fileSystem.FileStream.New(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                return new FileReplacement(fileSystem, path, temporary, stream);
            });
        }

        /// <summary>
        /// Closes the temporary file and moves it over the destination. When either fails, the temporary file is
        /// deleted, and a failure to delete it is added to the error.
        /// </summary>
        public async Task<Result> Commit()
        {
            var closed = await Result.Try(async () => await Stream.DisposeAsync().ConfigureAwait(false)).ConfigureAwait(false);
            var moved = closed.Bind(() => Result.Try(() => fileSystem.File.Move(temporary, path, overwrite: true)));
            return moved.IsSuccess ? moved : await Abandon(moved.Error).ConfigureAwait(false);
        }

        /// <summary>Closes and deletes the temporary file, leaving the destination as it was; fails when it cannot be deleted.</summary>
        public async Task<Result> Abandon()
        {
            await Result.Try(async () => await Stream.DisposeAsync().ConfigureAwait(false)).ConfigureAwait(false);
            return Result.Try(() => fileSystem.File.Delete(temporary), error => $"the temporary file {temporary} could not be deleted: {error}");
        }

        /// <summary><see cref="Abandon()"/> after <paramref name="error"/>: that failure, with a failure to delete added to it.</summary>
        public async Task<Result> Abandon(string error)
        {
            var abandoned = await Abandon().ConfigureAwait(false);
            return Result.Failure(abandoned.IsSuccess ? error : $"{error} ({abandoned.Error})");
        }
    }
}
