using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

public record ResourceWithPath(Path Path, INamedByteSource NamedByteSource) : INamedByteSourceWithPath
{
    public string Name => NamedByteSource.Name;
    public IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks => NamedByteSource.Chunks;
    public Maybe<long> Length => NamedByteSource.Length;
}
