using System.Runtime.CompilerServices;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// The source whose read is a function from the token of the read to its chunks. Once that token is cancelled, a
/// <c>MoveNextAsync</c> ends with an <see cref="OperationCanceledException"/>, also when what it waited for, such as
/// the read of a stream that ignores its token, returns a chunk or the end: a read that is cancelled never goes on.
/// Every source of the library is one, so this is the one place that decides it.
/// </summary>
/// <param name="read">
/// Starts a read. It does no work until the first <c>MoveNextAsync</c> of what it returns, and never yields an
/// empty chunk: the factories give it an iterator.
/// </param>
/// <param name="length">The number of bytes of every read, when it is known without reading.</param>
internal sealed class ChunkSource(Func<CancellationToken, IAsyncEnumerable<ReadOnlyMemory<byte>>> read, Maybe<long> length) : IByteSource
{
    /// <inheritdoc />
    public IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks { get; } = new Reads(read);

    /// <inheritdoc />
    public Maybe<long> Length => length;

    private sealed class Reads(Func<CancellationToken, IAsyncEnumerable<ReadOnlyMemory<byte>>> read) : IAsyncEnumerable<ReadOnlyMemory<byte>>
    {
        public IAsyncEnumerator<ReadOnlyMemory<byte>> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            return Checked(cancellationToken).GetAsyncEnumerator(cancellationToken);
        }

        /// <summary>The read, ended as cancelled at the first step that returns once its token is cancelled.</summary>
        private async IAsyncEnumerable<ReadOnlyMemory<byte>> Checked([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var chunk in read(cancellationToken).WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return chunk;
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
    }
}
