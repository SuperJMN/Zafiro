using System.Reactive.Linq;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull;

/// <summary>
/// The base class of the sources of the pull core: a source that has its <see cref="Chunks"/>, and gets from them
/// the Rx members that <see cref="IByteSource"/> still has. The cut (#185) deletes this class with those members.
/// </summary>
/// <remarks>
/// Each subscription to <see cref="Bytes"/> is one read of <see cref="Chunks"/>, and disposing it cancels that
/// read. A completion or an error arrives once what the read acquired is released. A subscription that is
/// disposed does not wait for that release, and neither do the operations over <see cref="Bytes"/> that return
/// a <c>Result</c>, such as <c>ReadAll</c> and <c>WriteTo</c>, when they are cancelled: only a reader of
/// <see cref="Chunks"/> can wait for it.
/// </remarks>
internal abstract class PullByteSource : IByteSource
{
    /// <inheritdoc />
    public abstract IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks { get; }

    /// <inheritdoc />
    public abstract Maybe<long> Length { get; }

    /// <summary>
    /// The chunks as arrays. Each is a copy: a subscriber owns the array it receives and may write it, and a chunk
    /// may be a slice of data that is not the subscriber's.
    /// </summary>
    public IObservable<byte[]> Bytes => this.ToObservable().Select(chunk => chunk.ToArray());

    /// <inheritdoc />
    public IDisposable Subscribe(IObserver<byte[]> observer) => Bytes.Subscribe(observer);
}

/// <summary>
/// The source whose read is a function from the token of the read to its chunks. Once that token is cancelled, a
/// <c>MoveNextAsync</c> ends with an <see cref="OperationCanceledException"/>, also when what it waited for, such as
/// the read of a stream that ignores its token, returns a chunk or the end: a read that is cancelled never goes on.
/// </summary>
/// <param name="read">
/// Starts a read. It does no work until the first <c>MoveNextAsync</c> of what it returns, and never yields an
/// empty chunk: the factories give it an iterator.
/// </param>
/// <param name="length">The number of bytes of every read, when it is known without reading.</param>
internal sealed class ChunkSource(Func<CancellationToken, IAsyncEnumerable<ReadOnlyMemory<byte>>> read, Maybe<long> length) : PullByteSource
{
    /// <inheritdoc />
    public override IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks { get; } = new Reads(read);

    /// <inheritdoc />
    public override Maybe<long> Length => length;

    private sealed class Reads(Func<CancellationToken, IAsyncEnumerable<ReadOnlyMemory<byte>>> read) : IAsyncEnumerable<ReadOnlyMemory<byte>>
    {
        public IAsyncEnumerator<ReadOnlyMemory<byte>> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            return new Read(read(cancellationToken).GetAsyncEnumerator(cancellationToken), cancellationToken);
        }
    }

    /// <summary>A read that ends as cancelled at the first step that returns once its token is cancelled.</summary>
    private sealed class Read(IAsyncEnumerator<ReadOnlyMemory<byte>> chunks, CancellationToken cancellationToken) : IAsyncEnumerator<ReadOnlyMemory<byte>>
    {
        public ReadOnlyMemory<byte> Current => chunks.Current;

        public ValueTask<bool> MoveNextAsync()
        {
            var next = chunks.MoveNextAsync();
            return next.IsCompletedSuccessfully ? Checked(next.Result) : Awaited(next);
        }

        public ValueTask DisposeAsync() => chunks.DisposeAsync();

        private ValueTask<bool> Checked(bool more)
        {
            return cancellationToken.IsCancellationRequested ? ValueTask.FromCanceled<bool>(cancellationToken) : ValueTask.FromResult(more);
        }

        private async ValueTask<bool> Awaited(ValueTask<bool> next)
        {
            var more = await next.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return more;
        }
    }
}
