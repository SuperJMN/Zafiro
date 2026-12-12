using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

namespace Zafiro.FileSystem.Mutable;

public interface IMutableFile : IMutableNode
{
    Task<Result> SetContents(IByteSource data, CancellationToken cancellationToken = default);
    Task<Result<IByteSource>> GetContents();
}