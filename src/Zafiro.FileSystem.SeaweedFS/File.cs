using Zafiro.CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

namespace Zafiro.FileSystem.SeaweedFS;

public class File(Path path, ISeaweedFS seaweedFS) : IMutableFile
{
    public Path Path { get; } = path;
    public ISeaweedFS SeaweedFS { get; } = seaweedFS;

    public string Name => Path.Name();
    public bool IsHidden => false;

    public Task<Result> SetContents(IByteSource data, CancellationToken cancellationToken = default)
    {
        return SeaweedFS.Upload(Path, data.ToStream(), cancellationToken);
    }

    public Task<Result<IByteSource>> GetContents()
    {
        return SeaweedFS.GetFileMetadata(Path)
            .Map(_ => ByteSource.Using(
                cancellationToken => SeaweedFS.GetFileContents(Path, cancellationToken),
                stream => ByteSource.FromStreamFactory(() => stream)));
    }

    public override string ToString()
    {
        return Path;
    }

    public Task<Result<bool>> Exists()
    {
        var exists = SeaweedFS.GetFileMetadata(Path)
            .Match(
                _ => Result.Success(true),
                err =>
                {
                    if (err.Contains("404"))
                    {
                        return Result.Success(false);
                    }

                    return Result.Failure<bool>(err);
                });
        return exists;
    }
}