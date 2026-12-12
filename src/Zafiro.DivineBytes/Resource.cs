using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

public class Resource(string name, IByteSource source) : INamedByteSource
{
    public string Name => name;

    public IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks => source.Chunks;
    public Maybe<long> Length => source.Length;
}
