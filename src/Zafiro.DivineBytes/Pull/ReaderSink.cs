using System.Runtime.CompilerServices;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull;

/// <summary>
/// A sink that consumes a source, such as a pipe in front of another sink. Reading a source into it hands it that
/// source. A reader that offers it chunks feeds it through a <see cref="HandOver"/>, which holds one chunk.
/// </summary>
/// <typeparam name="T">The type of the value of the sink.</typeparam>
/// <param name="read">Consumes one read of the source it is given, observing the token.</param>
internal sealed class ReaderSink<T>(Func<IByteSource, CancellationToken, Task<Result<T>>> read) : Sink<T>
{
    internal override Task<Result<T>> Read(IByteSource source, CancellationToken cancellationToken) => read(source, cancellationToken);

    internal override SinkRun<T> Open(Maybe<long> length, CancellationToken cancellationToken) => new Fed(this, length, cancellationToken);

    /// <summary>
    /// The run of a sink that reads, fed by another reader: the sink reads, in a task of its own, a source whose
    /// one read yields the chunks that reader offers, each when the sink asks for it, and whose length is that of
    /// the source the reader reads.
    /// </summary>
    private sealed class Fed : SinkRun<T>
    {
        private readonly HandOver offered = new();
        private readonly Maybe<long> length;
        private readonly CancellationTokenSource stopped;
        private readonly CancellationTokenSource left;
        private readonly Task<Result<T>> reading;
        private int reads;

        public Fed(ReaderSink<T> sink, Maybe<long> length, CancellationToken cancellationToken)
        {
            this.length = length;

            // Cancelled with the read that feeds the run, and when the run is disposed: the token of the sink.
            stopped = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            // Cancelled also when the sink has ended its read of the chunks: what an offer waits against. It is
            // never disposed, because a sink may dispose its enumerator after the run has ended; once stopped is
            // disposed it holds nothing.
            left = CancellationTokenSource.CreateLinkedTokenSource(stopped.Token);
            reading = Read(sink);
        }

        public override async ValueTask<bool> Offer(ReadOnlyMemory<byte> chunk)
        {
            try
            {
                await offered.GiveAsync(chunk, left.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (!stopped.IsCancellationRequested)
            {
                return false;
            }
        }

        public override async ValueTask<Result<T>> Complete()
        {
            offered.End();
            return await reading.ConfigureAwait(false);
        }

        public override async ValueTask DisposeAsync()
        {
            try
            {
                try
                {
                    stopped.Cancel();
                }
                finally
                {
                    // A sink that waits for a chunk without its token is told here that none comes. It does
                    // nothing after a Complete, which has already ended the hand-over.
                    offered.End(new OperationCanceledException(stopped.Token));
                    await reading.ConfigureAwait(false);
                }
            }
            finally
            {
                stopped.Dispose();
            }
        }

        private async Task<Result<T>> Read(ReaderSink<T> sink)
        {
            try
            {
                return await new ChunkSource(Chunks, length).Run(sink, stopped.Token).ConfigureAwait(false);
            }
            finally
            {
                left.Cancel();
            }
        }

        private async IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref reads, 1) != 0)
            {
                throw ReadFailure.Because("The source a sink is fed can be read once: its bytes are those of the read that feeds the sink.");
            }

            try
            {
                while (await offered.Next(cancellationToken).ConfigureAwait(false) is { } chunk)
                {
                    yield return chunk;
                }
            }
            finally
            {
                left.Cancel();
            }
        }
    }
}
