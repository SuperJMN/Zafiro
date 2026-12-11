namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>
/// Reads a source through <see cref="IByteSource.Chunks"/>, as an operator does: the view of the carrier, where a
/// failed read throws and the chunks keep their sizes. The terminals give a <c>Result</c> instead.
/// </summary>
internal static class Reads
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    /// <summary>The chunks of one complete read, as the source yielded them.</summary>
    public static Task<List<ReadOnlyMemory<byte>>> Chunks(IByteSource source, CancellationToken cancellationToken = default)
    {
        return Read().WaitAsync(Guard);

        async Task<List<ReadOnlyMemory<byte>>> Read()
        {
            var chunks = new List<ReadOnlyMemory<byte>>();
            await foreach (var chunk in source.Chunks.WithCancellation(cancellationToken))
            {
                chunks.Add(chunk);
            }

            return chunks;
        }
    }

    /// <summary>The bytes of one complete read.</summary>
    public static async Task<byte[]> All(IByteSource source, CancellationToken cancellationToken = default)
    {
        return Bytes(await Chunks(source, cancellationToken));
    }

    /// <summary>The first chunk of a read that stops there.</summary>
    public static Task<byte[]> FirstChunk(IByteSource source)
    {
        return Read().WaitAsync(Guard);

        async Task<byte[]> Read()
        {
            await foreach (var chunk in source.Chunks)
            {
                return chunk.ToArray();
            }

            throw new InvalidOperationException("The source yielded no chunk.");
        }
    }

    /// <summary>What a read throws, or null when it completes.</summary>
    public static Task<Exception?> Failure(IByteSource source, CancellationToken cancellationToken = default)
    {
        return Record.ExceptionAsync(() => Chunks(source, cancellationToken));
    }

    public static byte[] Bytes(IEnumerable<ReadOnlyMemory<byte>> chunks) => chunks.SelectMany(chunk => chunk.ToArray()).ToArray();
}
