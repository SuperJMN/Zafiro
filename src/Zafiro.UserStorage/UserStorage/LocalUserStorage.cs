using CSharpFunctionalExtensions;

namespace Zafiro.UserStorage;

public sealed class LocalUserStorage : IUserStorage
{
    private readonly string rootDirectory;
    private readonly string stagingDirectory;

    private LocalUserStorage(string rootDirectory)
    {
        this.rootDirectory = rootDirectory;
        stagingDirectory = global::System.IO.Path.Combine(rootDirectory, UserStoragePath.ReservedSegment);
    }

    public static LocalUserStorage ForApplication(string appName)
    {
        if (string.IsNullOrWhiteSpace(appName))
        {
            throw new ArgumentException("Application name cannot be empty.", nameof(appName));
        }

        return new LocalUserStorage(GetApplicationRoot(appName.Trim()));
    }

    internal static LocalUserStorage ForDirectory(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            throw new ArgumentException("Root directory cannot be empty.", nameof(rootDirectory));
        }

        return new LocalUserStorage(rootDirectory);
    }

    public async Task<Result> Save(Path key, IByteSource content, CancellationToken cancellationToken = default)
    {
        // The content is written in the staging directory, which List skips, and moved to the key only once whole.
        // The staging directory is inside the root, so the move stays on one volume and replaces the key at once.
        return await UserStoragePath.ValidateFileKey(key)
            .Bind(async () =>
            {
                var staged = global::System.IO.Path.Combine(stagingDirectory, global::System.IO.Path.GetRandomFileName());
                var saved = await content.WriteTo(staged, cancellationToken: cancellationToken)
                    .Bind(() => Result.Try(() => MoveIntoPlace(staged, GetFilePath(key))));

                return saved.IsSuccess ? saved : Discard(staged, saved);
            });
    }

    public async Task<Result<Maybe<IByteSource>>> Load(Path key, CancellationToken cancellationToken = default)
    {
        return await UserStoragePath.ValidateFileKey(key)
            .Bind(() => Result.Try(async () =>
            {
                var path = GetFilePath(key);
                if (!File.Exists(path))
                {
                    return Maybe<IByteSource>.None;
                }

                var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
                return Maybe<IByteSource>.From(ByteSource.FromBytes(bytes));
            }));
    }

    public Task<Result> Delete(Path key, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(UserStoragePath.ValidateFileKey(key)
            .Bind(() => Result.Try(() =>
            {
                var path = GetFilePath(key);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            })));
    }

    public Task<Result<bool>> Exists(Path key, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(UserStoragePath.ValidateFileKey(key)
            .Bind(() => Result.Try(() => File.Exists(GetFilePath(key)))));
    }

    public Task<Result<IReadOnlyList<IStoredByteSource>>> List(Path prefix, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(UserStoragePath.ValidatePrefix(prefix)
            .Bind(() => Result.Try<IReadOnlyList<IStoredByteSource>>(() =>
            {
                var root = GetPrefixPath(prefix);
                if (!Directory.Exists(root) && !File.Exists(root))
                {
                    return [];
                }

                var files = File.Exists(root)
                    ? [root]
                    : Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                        .Where(file => !IsStaged(file))
                        .ToArray();

                return files
                    .Select(ToStoredByteSource)
                    .OrderBy(source => source.Key.Value, StringComparer.Ordinal)
                    .ToArray();
            })));
    }

    private static void MoveIntoPlace(string staged, string path)
    {
        var directory = global::System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.Move(staged, path, overwrite: true);
    }

    private static Result Discard(string staged, Result failure)
    {
        var removed = Result.Try(() => File.Delete(staged));
        return removed.IsSuccess
            ? failure
            : Result.Failure($"{failure.Error} (the staged file {staged} could not be deleted: {removed.Error})");
    }

    private bool IsStaged(string file)
    {
        return file.StartsWith(stagingDirectory + global::System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private IStoredByteSource ToStoredByteSource(string file)
    {
        var relative = global::System.IO.Path.GetRelativePath(rootDirectory, file)
            .Replace(global::System.IO.Path.DirectorySeparatorChar, Path.ChunkSeparator)
            .Replace(global::System.IO.Path.AltDirectorySeparatorChar, Path.ChunkSeparator);

        return new StoredByteSource(new Path(relative), ByteSource.FromBytes(File.ReadAllBytes(file)));
    }

    private string GetFilePath(Path key)
    {
        return key.RouteFragments.Aggregate(rootDirectory, global::System.IO.Path.Combine);
    }

    private string GetPrefixPath(Path prefix)
    {
        return prefix == Path.Empty ? rootDirectory : GetFilePath(prefix);
    }

    private static string GetApplicationRoot(string appName)
    {
        var specialFolder = OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() || OperatingSystem.IsTvOS() || OperatingSystem.IsMacCatalyst()
            ? Environment.SpecialFolder.Personal
            : Environment.SpecialFolder.ApplicationData;

        var root = Environment.GetFolderPath(specialFolder);
        if (string.IsNullOrWhiteSpace(root))
        {
            root = AppContext.BaseDirectory;
        }

        return global::System.IO.Path.Combine(root, appName);
    }
}
