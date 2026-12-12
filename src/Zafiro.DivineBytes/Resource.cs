using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// Gives a byte source a name, such as a file's. It reads nothing of its own: <see cref="Chunks"/> and
/// <see cref="Length"/> are those of the source it wraps.
/// </summary>
/// <param name="name">The resource's name.</param>
/// <param name="source">The source whose bytes the resource has.</param>
public class Resource(string name, IByteSource source) : INamedByteSource
{
    /// <inheritdoc />
    public string Name => name;

    /// <summary>The chunks of the wrapped source: enumerating them reads it.</summary>
    public IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks => source.Chunks;

    /// <summary>The length of the wrapped source.</summary>
    public Maybe<long> Length => source.Length;
}
