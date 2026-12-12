using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// A named byte source with the path of the directory that holds it. It reads nothing of its own: its name,
/// <see cref="Chunks"/> and <see cref="Length"/> are those of the source it wraps.
/// </summary>
/// <param name="Path">The path of the directory that holds the resource, relative to the root of its tree.</param>
/// <param name="NamedByteSource">The resource it locates.</param>
public record ResourceWithPath(Path Path, INamedByteSource NamedByteSource) : INamedByteSourceWithPath
{
    /// <summary>The name of the wrapped resource.</summary>
    public string Name => NamedByteSource.Name;

    /// <summary>The chunks of the wrapped resource: enumerating them reads it.</summary>
    public IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks => NamedByteSource.Chunks;

    /// <summary>The length of the wrapped resource.</summary>
    public Maybe<long> Length => NamedByteSource.Length;
}
