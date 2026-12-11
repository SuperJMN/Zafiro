using System.Threading.Channels;

namespace Zafiro.DivineBytes.Pull;

/// <summary>
/// The hand-over of the chunks of one read from a giver, which pushes them, to a taker, which asks for one at a
/// time with <see cref="Next"/>: the writer of <see cref="ByteSource.FromWriter"/> and its reader, or the reader
/// that feeds a sink and a sink that reads.
/// </summary>
/// <remarks>
/// A giver waits for a permit and the taker gives one each time it asks, so the queue never holds more than the
/// chunk the taker is waiting for.
/// </remarks>
internal sealed class HandOver
{
    private readonly SemaphoreSlim asked = new(0);
    private readonly Channel<ReadOnlyMemory<byte>> given = Channel.CreateUnbounded<ReadOnlyMemory<byte>>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>Gives a chunk once the taker asks for it, blocking the thread until then.</summary>
    /// <param name="chunk">The chunk, which is not written again.</param>
    /// <param name="takerLeft">Cancelled when the taker asks for no more: the wait fails with it.</param>
    public void Give(ReadOnlyMemory<byte> chunk, CancellationToken takerLeft)
    {
        asked.Wait(takerLeft);
        given.Writer.TryWrite(chunk);
    }

    /// <summary>Gives a chunk once the taker asks for it.</summary>
    /// <param name="chunk">The chunk, which is not written again.</param>
    /// <param name="takerLeft">Cancelled when the taker asks for no more: the wait fails with it.</param>
    public async ValueTask GiveAsync(ReadOnlyMemory<byte> chunk, CancellationToken takerLeft)
    {
        await asked.WaitAsync(takerLeft).ConfigureAwait(false);
        given.Writer.TryWrite(chunk);
    }

    /// <summary>Tells the taker that no chunk follows, or with <paramref name="failure"/> that the giver failed. Only the first call counts.</summary>
    public void End(Exception? failure = null) => given.Writer.TryComplete(failure);

    /// <summary>Asks the giver for the next chunk: null when the giver ended, and its failure when it failed.</summary>
    public async ValueTask<ReadOnlyMemory<byte>?> Next(CancellationToken cancellationToken)
    {
        asked.Release();
        if (await given.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false) && given.Reader.TryRead(out var chunk))
        {
            return chunk;
        }

        return null;
    }
}
