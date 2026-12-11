using System.Runtime.CompilerServices;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull;

internal static partial class ByteSource
{
    /// <inheritdoc cref="Concat(IEnumerable{IByteSource})" />
    public static IByteSource Concat(params IByteSource[] parts) => Concat((IEnumerable<IByteSource>)parts);

    /// <summary>
    /// A source with the bytes of <paramref name="parts"/>, one after the other. A read reads the parts in order,
    /// and opens a part only once the read of the one before it has ended and released what it acquired. Its
    /// length is the sum of theirs when every part has one.
    /// </summary>
    /// <param name="parts">The sources to read, taken once when the source is created.</param>
    public static IByteSource Concat(IEnumerable<IByteSource> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);

        var all = parts.ToArray();
        if (all.Any(part => part is null))
        {
            throw new ArgumentException("A part of the concatenation is null.", nameof(parts));
        }

        var length = all.All(part => part.Length.HasValue) ? Maybe.From(all.Sum(part => part.Length.Value)) : Maybe<long>.None;

        return new ChunkSource(Read, length);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var part in all)
            {
                await foreach (var chunk in part.Chunks.WithCancellation(cancellationToken).ConfigureAwait(false))
                {
                    yield return chunk;
                }
            }
        }
    }
}

internal static partial class ByteSourceExtensions
{
    /// <summary>The bytes of <paramref name="source"/> and then those of <paramref name="next"/>: <see cref="ByteSource.Concat(IByteSource[])"/> of the two.</summary>
    /// <param name="source">The source read first.</param>
    /// <param name="next">The source read once <paramref name="source"/> has ended and is released.</param>
    public static IByteSource Append(this IByteSource source, IByteSource next)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(next);

        return ByteSource.Concat(source, next);
    }
}
