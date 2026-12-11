using System.Runtime.CompilerServices;

namespace Zafiro.DivineBytes.Pull;

internal static partial class ByteSourceExtensions
{
    /// <inheritdoc cref="Finally(IByteSource, Func{ValueTask})" />
    public static IByteSource Finally(this IByteSource source, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        return source.Finally(() =>
        {
            action();
            return ValueTask.CompletedTask;
        });
    }

    /// <summary>
    /// The same bytes, with <paramref name="action"/> run once per read when it ends by any path (complete, failed,
    /// cancelled or stopped early), after <paramref name="source"/> is released and before the read's end reaches
    /// its reader. An action that throws fails the read, unless the read had already failed: the first failure
    /// stands. The length is the source's.
    /// </summary>
    /// <remarks>A read whose enumerator is disposed before its first <c>MoveNextAsync</c> started nothing, and runs nothing.</remarks>
    /// <param name="source">The source to read.</param>
    /// <param name="action">What to do once a read has released the source, such as deleting the file it read.</param>
    public static IByteSource Finally(this IByteSource source, Func<ValueTask> action)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(action);

        return new ChunkSource(Read, source.Length);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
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
                    catch
                    {
                        failed = true;
                        throw;
                    }

                    yield return chunks.Current;
                }
            }
            finally
            {
                try
                {
                    await chunks.DisposeAsync().ConfigureAwait(false);
                }
                catch when (failed)
                {
                    // The failure of the read stands.
                }
                catch
                {
                    failed = true;
                    throw;
                }
                finally
                {
                    try
                    {
                        await action().ConfigureAwait(false);
                    }
                    catch when (failed)
                    {
                        // The failure of the read stands.
                    }
                }
            }
        }
    }
}
