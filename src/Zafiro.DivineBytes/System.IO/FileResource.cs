using System.IO.Abstractions;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.System.IO;

internal class FileResource(IFileInfo info) : INamedByteSource
{
    public IByteSource Source { get; } = ByteSource.FromStreamFactory(info.OpenRead, Maybe.From(info.Length));

    public string Name => info.Name;
    public IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks => Source.Chunks;
    public Maybe<long> Length => Source.Length;
}
