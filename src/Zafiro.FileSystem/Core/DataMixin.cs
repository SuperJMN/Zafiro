using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

namespace Zafiro.FileSystem.Core;

public static class DataMixin
{
    /// <summary>
    /// Helper to read file contents as bytes in a single operation.
    /// Composes GetContents + ReadAll for ergonomic total error handling.
    /// </summary>
    public static Task<Result<byte[]>> GetContentsBytes(
        this Task<Result<IByteSource>> contentsResult,
        CancellationToken cancellationToken = default)
    {
        return contentsResult.Bind(source => source.ReadAll(cancellationToken));
    }
}
