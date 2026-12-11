namespace Zafiro.DivineBytes.Pull;

/// <summary>
/// The chunks of a source whose content is in memory: each read enumerates <paramref name="chunks"/> again,
/// without an asynchronous step, and stops with an <see cref="OperationCanceledException"/> at the chunk that
/// follows the cancellation of its token.
/// </summary>
/// <param name="chunks">The chunks of one read, produced as they are enumerated and none of them empty.</param>
internal sealed class MemoryChunks(IEnumerable<ReadOnlyMemory<byte>> chunks) : IAsyncEnumerable<ReadOnlyMemory<byte>>
{
    public IAsyncEnumerator<ReadOnlyMemory<byte>> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        return new Read(chunks, cancellationToken);
    }

    private sealed class Read(IEnumerable<ReadOnlyMemory<byte>> chunks, CancellationToken cancellationToken) : IAsyncEnumerator<ReadOnlyMemory<byte>>
    {
        private IEnumerator<ReadOnlyMemory<byte>>? enumerator;

        public ReadOnlyMemory<byte> Current => enumerator is null ? default : enumerator.Current;

        public ValueTask<bool> MoveNextAsync()
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return ValueTask.FromCanceled<bool>(cancellationToken);
            }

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
