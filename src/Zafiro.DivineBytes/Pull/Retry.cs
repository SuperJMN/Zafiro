using System.Runtime.CompilerServices;

namespace Zafiro.DivineBytes.Pull;

internal static partial class ByteSourceExtensions
{
    /// <summary>
    /// The same bytes, read again when a read of <paramref name="source"/> fails: the failed read is released, and a
    /// new read drops the bytes already given and goes on at the byte where the failure happened, so no byte is
    /// given twice. After <paramref name="times"/> retries the last failure stands. A cancellation of the read is
    /// not retried. The length is the source's.
    /// </summary>
    /// <remarks>
    /// It relies on <paramref name="source"/> giving the same bytes to every read. A new read that ends before the
    /// bytes already given fails the read.
    /// </remarks>
    /// <param name="source">The source to read.</param>
    /// <param name="times">The number of new reads after a failure. It is not negative.</param>
    /// <param name="delay">The wait before each new read, once the failed one is released; none when null.</param>
    /// <param name="time">The clock that measures the delay; the system's when null.</param>
    public static IByteSource Retry(this IByteSource source, int times, TimeSpan? delay = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(times);
        var wait = delay ?? TimeSpan.Zero;
        ArgumentOutOfRangeException.ThrowIfLessThan(wait, TimeSpan.Zero);
        var clock = time ?? TimeProvider.System;

        return new ChunkSource(Read, source.Length);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            long given = 0;
            for (var retries = 0; ; retries++)
            {
                if (retries > 0 && wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, clock, cancellationToken).ConfigureAwait(false);
                }

                // The bytes of this read that were given by an earlier one.
                var toDrop = given;
                var failed = false;
                var chunks = source.Chunks.GetAsyncEnumerator(cancellationToken);
                try
                {
                    while (true)
                    {
                        try
                        {
                            if (!await chunks.MoveNextAsync().ConfigureAwait(false))
                            {
                                break;
                            }
                        }
                        catch when (retries < times && !cancellationToken.IsCancellationRequested)
                        {
                            // Past the last retry, or once the read is cancelled, the failure leaves as it is.
                            failed = true;
                            break;
                        }

                        var chunk = chunks.Current;
                        if (toDrop >= chunk.Length)
                        {
                            toDrop -= chunk.Length;
                            continue;
                        }

                        chunk = chunk[(int)toDrop..];
                        toDrop = 0;
                        given += chunk.Length;
                        yield return chunk;
                    }
                }
                finally
                {
                    await chunks.DisposeAsync().ConfigureAwait(false);
                }

                if (!failed)
                {
                    if (toDrop > 0)
                    {
                        throw ReadFailure.Because($"A new read of the source ended {toDrop} bytes before the {given} bytes already given: it gave fewer bytes than the failed one.");
                    }

                    yield break;
                }
            }
        }
    }
}
