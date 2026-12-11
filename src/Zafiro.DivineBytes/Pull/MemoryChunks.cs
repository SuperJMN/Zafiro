namespace Zafiro.DivineBytes.Pull;

/// <summary>
/// The chunks of a source whose content is in memory: each read enumerates <paramref name="chunks"/> again,
/// without an asynchronous step. The <see cref="ChunkSource"/> that reads it ends the read when its token is
/// cancelled.
/// </summary>
/// <param name="chunks">The chunks of one read, produced as they are enumerated and none of them empty.</param>
internal sealed class MemoryChunks(IEnumerable<ReadOnlyMemory<byte>> chunks) : IAsyncEnumerable<ReadOnlyMemory<byte>>
{
    public IAsyncEnumerator<ReadOnlyMemory<byte>> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        return new Read(chunks);
    }

    private sealed class Read(IEnumerable<ReadOnlyMemory<byte>> chunks) : IAsyncEnumerator<ReadOnlyMemory<byte>>
    {
        private IEnumerator<ReadOnlyMemory<byte>>? enumerator;

        public ReadOnlyMemory<byte> Current => enumerator is null ? default : enumerator.Current;

        public ValueTask<bool> MoveNextAsync()
        {
            try
            {
                enumerator ??= chunks.GetEnumerator();
                return ValueTask.FromResult(enumerator.MoveNext());
            }
            catch (Exception exception)
            {
                return ValueTask.FromException<bool>(exception);
            }
        }

        public ValueTask DisposeAsync()
        {
            enumerator?.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
