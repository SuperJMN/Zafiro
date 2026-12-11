using System.Runtime.CompilerServices;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>The pipes and sinks the tests of <see cref="Pipe"/>, <see cref="Sink{T}"/> and <c>Tee</c> share.</summary>
internal static class Pipelines
{
    /// <summary>A pipe that keeps the number of bytes and changes them: ASCII letters in upper case.</summary>
    public static Pipe Upper { get; } = Pipe.Create(source => ByteSource.FromChunks(cancellationToken => UpperChunks(source, cancellationToken)));

    /// <summary>A sink that takes chunks: the bytes it was offered.</summary>
    public static Sink<byte[]> Collect { get; } = Sink.Fold<byte[]>(() => [], (state, bytes) => [.. state, .. bytes]);

    /// <summary>A sink that reads a source: the bytes of one read of it.</summary>
    public static Sink<byte[]> Reader { get; } = Sink.FromReader<byte[]>(async (source, cancellationToken) => Result.Success(await Reads.All(source, cancellationToken)));

    /// <summary>A pipe that ends its read of the source once it has yielded the first <paramref name="bytes"/>.</summary>
    public static Pipe First(int bytes) => Pipe.Create(source => ByteSource.FromChunks(cancellationToken => FirstChunks(source, bytes, cancellationToken)));

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> UpperChunks(IByteSource source, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var chunk in source.Chunks.WithCancellation(cancellationToken))
        {
            yield return chunk.ToArray().Select(value => (byte)char.ToUpperInvariant((char)value)).ToArray();
        }
    }

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> FirstChunks(IByteSource source, int bytes, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var left = bytes;
        await foreach (var chunk in source.Chunks.WithCancellation(cancellationToken))
        {
            var taken = chunk[..Math.Min(left, chunk.Length)];
            left -= taken.Length;
            yield return taken;
            if (left == 0)
            {
                yield break;
            }
        }
    }
}

/// <summary>A value of a theory and the name the test runner shows for it.</summary>
public sealed record Named<T>(string Name, T Value)
{
    public override string ToString() => Name;
}
