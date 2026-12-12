using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;

namespace Zafiro;

/// <summary>
/// The replacement of a file by a temporary one that is moved over it once it is whole: the one atomic write of
/// a file, which <c>WriteTo</c> a path and <c>Sink.ToFile</c> of <c>Zafiro.DivineBytes</c> and
/// <see cref="Settings.JsonSettingsStore"/> write through.
/// </summary>
/// <remarks>
/// <see cref="Create"/> it, write to its <see cref="Stream"/>, and end it once: <see cref="Commit"/> (or
/// <see cref="CommitAsync"/>) when every byte is written, which replaces the destination, or
/// <see cref="Abandon()"/> (or <see cref="AbandonAsync"/>) otherwise, which leaves the destination as it was,
/// absent or with its previous content. The volume needs room for the new file while the previous one still
/// exists. The destination becomes a new file: the permissions, owner and attributes of a previous one are not
/// kept, and a destination that is a symbolic or hard link is replaced, not written through. On Windows, the
/// move fails while another process holds the destination open, and the destination is kept.
/// </remarks>
public sealed class FileReplacement
{
    private readonly IFileSystem fileSystem;
    private readonly string path;
    private readonly string temporary;

    private FileReplacement(IFileSystem fileSystem, string path, string temporary, FileSystemStream stream)
    {
        this.fileSystem = fileSystem;
        this.path = path;
        this.temporary = temporary;
        Stream = stream;
    }

    /// <summary>The disk of the machine, for <see cref="Create"/>.</summary>
    public static IFileSystem LocalDisk { get; } = new FileSystem();

    /// <summary>The temporary file, open for writing.</summary>
    public FileSystemStream Stream { get; }

    /// <summary>
    /// Creates the missing parents of <paramref name="path"/> and of the temporary file, and the temporary file:
    /// <c>.&lt;random&gt;.tmp</c> in <paramref name="temporaryDirectory"/>, or in the destination's directory.
    /// </summary>
    /// <remarks>
    /// Give a temporary directory on the destination's volume: there the final move is a rename, and the
    /// destination is replaced at once; on another volume the move copies the file, and a crash during the copy
    /// leaves the destination half-written.
    /// </remarks>
    /// <param name="fileSystem">The file system of the destination.</param>
    /// <param name="path">The file to replace.</param>
    /// <param name="temporaryDirectory">The directory of the temporary file, when it is not the destination's.</param>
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
    public Result Commit() => Moved(Result.Try(Stream.Dispose));

    /// <summary><see cref="Commit"/>, closing the temporary file without blocking.</summary>
    public async Task<Result> CommitAsync()
    {
        return Moved(await Result.Try(async () => await Stream.DisposeAsync().ConfigureAwait(false)).ConfigureAwait(false));
    }

    /// <summary>Closes and deletes the temporary file, leaving the destination as it was; fails when it cannot be deleted.</summary>
    public Result Abandon()
    {
        Result.Try(Stream.Dispose);
        return Deleted();
    }

    /// <summary><see cref="Abandon()"/>, closing the temporary file without blocking.</summary>
    public async Task<Result> AbandonAsync()
    {
        await Result.Try(async () => await Stream.DisposeAsync().ConfigureAwait(false)).ConfigureAwait(false);
        return Deleted();
    }

    /// <summary><see cref="Abandon()"/> after <paramref name="error"/>: that failure, with a failure to delete added to it.</summary>
    /// <param name="error">The failure that ends the write.</param>
    public Result Abandon(string error)
    {
        var abandoned = Abandon();
        return Result.Failure(abandoned.IsSuccess ? error : $"{error} ({abandoned.Error})");
    }

    /// <summary>The move of the closed temporary file over the destination, or its deletion when it could not be closed or moved.</summary>
    private Result Moved(Result closed)
    {
        var moved = closed.Bind(() => Result.Try(() => fileSystem.File.Move(temporary, path, overwrite: true)));
        return moved.IsSuccess ? moved : Abandon(moved.Error);
    }

    private Result Deleted()
    {
        return Result.Try(() => fileSystem.File.Delete(temporary), error => $"the temporary file {temporary} could not be deleted: {error}");
    }
}
