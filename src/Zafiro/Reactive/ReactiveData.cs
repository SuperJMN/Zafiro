using System;
using System.Buffers;
using System.IO;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Zafiro.Reactive;

public static class ReactiveData
{
    private const int DefaultBufferSize = 1_048_576;

    /// <summary>
    /// Creates an observable sequence from a stream factory: every subscription calls the factory and reads
    /// and disposes that stream as <see cref="ToObservable(Stream, int)"/> says.
    /// </summary>
    /// <param name="streamFactory">A factory function that creates a Stream instance.</param>
    /// <param name="bufferSize">The size of the buffer used to read from the stream.</param>
    /// <returns>An observable sequence of byte arrays read from the stream.</returns>
    public static IObservable<byte[]> ToObservable(Func<Stream> streamFactory, int bufferSize = DefaultBufferSize)
    {
        return Observable.Defer(() => streamFactory().ToObservable(bufferSize));
    }

    /// <summary>
    /// Converts a Stream into an observable sequence of byte arrays, each one a new array that the observer owns.
    /// The observable is single-use: the first subscription reads <paramref name="stream"/> from its current
    /// position and disposes it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The stream is disposed before <c>OnCompleted</c> or <c>OnError</c> is signalled, so whatever continues from
    /// the end of the sequence finds it released.
    /// </para>
    /// <para>
    /// Disposing the subscription does not wait. It cancels the read that is pending, through its token, and the
    /// stream is disposed when that read has returned, never under it; the chunk it brought is not delivered. A
    /// subscription disposed before the reading has started disposes the stream at once.
    /// </para>
    /// <para>
    /// Reading runs on the thread pool, never inside <c>Subscribe</c>, also when the reads complete synchronously:
    /// a subscriber may block its own thread until the chunks arrive, and an observer that unsubscribes at a chunk
    /// stops the reading at that chunk once it holds the subscription. <c>Subscribe</c> hands the subscription
    /// over when it returns, and the reading does not wait for that: an observer that unsubscribes at the first
    /// chunks (<c>FirstAsync</c>, <c>Take</c>) of a stream whose reads complete synchronously, such as a
    /// <see cref="MemoryStream"/>, may find that the reading went further, up to the end of the stream, before the
    /// subscription reached it. Those chunks are read and, once the subscription is disposed, not delivered.
    /// </para>
    /// <para>
    /// A read that fails, or that the stream cancels by itself, is an <c>OnError</c>, and so is what the observer
    /// throws from <c>OnNext</c>, unless that exception disposed the subscription on its way, as the observers
    /// that Rx's operators and <c>Observable.Create</c> wrap do: then the stream is disposed and nothing is
    /// signalled. What the observer throws from <c>OnCompleted</c> or <c>OnError</c> is not caught: it is an
    /// unhandled exception of the thread pool, as with a source of Rx that runs on a scheduler. A subscription
    /// with no <c>onError</c> rethrows the error it is given, so it is one of those.
    /// </para>
    /// </remarks>
    /// <param name="stream">The stream to convert. The observable owns it once it is subscribed.</param>
    /// <param name="bufferSize">The size of the buffer used to read from the stream, and so the largest chunk (1 MiB by default).</param>
    /// <returns>An observable sequence of byte arrays read from the stream.</returns>
    public static IObservable<byte[]> ToObservable(this Stream stream, int bufferSize = DefaultBufferSize)
    {
        return new StreamChunks(stream, bufferSize);
    }

    /// <summary>
    /// Alternative version that converts a Stream into an observable sequence of Memory<byte>.
    /// Avoids unnecessary memory copies by directly emitting references to the buffers.
    /// IMPORTANT: Requires that the consumer processes the data before the next emission,
    /// as the buffers are alternated and reused.
    /// </summary>
    /// <param name="stream">The stream to convert.</param>
    /// <param name="bufferSize">The size of the buffer used to read from the stream (80KB by default).</param>
    /// <returns>An observable sequence of Memory<byte> directly referencing the read data.</returns>
    public static IObservable<Memory<byte>> ToObservableMemory(this Stream stream, int bufferSize = DefaultBufferSize)
    {
        return Observable.Create<Memory<byte>>(async (observer, cancellationToken) =>
        {
            // Use 2 buffers to allow rotation without data loss
            byte[]? buffer1 = null;
            byte[]? buffer2 = null;

            try
            {
                buffer1 = ArrayPool<byte>.Shared.Rent(bufferSize);
                buffer2 = ArrayPool<byte>.Shared.Rent(bufferSize);
                byte[] currentBuffer = buffer1;

                int bytesRead;
                bool useBuffer1 = true;

                while ((bytesRead = await stream.ReadAsync(currentBuffer, 0, bufferSize, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    // Emit the memory directly without copying
                    observer.OnNext(new Memory<byte>(currentBuffer, 0, bytesRead));

                    // Alternate between the two buffers for the next read
                    useBuffer1 = !useBuffer1;
                    currentBuffer = useBuffer1 ? buffer1 : buffer2;
                }

                observer.OnCompleted();
            }
            catch (OperationCanceledException)
            {
                // Simply complete the sequence if cancelled
                observer.OnCompleted();
            }
            catch (Exception ex)
            {
                observer.OnError(ex);
            }
            finally
            {
                // Always return the buffers to the pool
                if (buffer1 is not null)
                {
                    ArrayPool<byte>.Shared.Return(buffer1);
                }

                if (buffer2 is not null)
                {
                    ArrayPool<byte>.Shared.Return(buffer2);
                }

                stream.Dispose();
            }

            return Disposable.Empty;
        });
    }

    private sealed class StreamChunks(Stream stream, int bufferSize) : IObservable<byte[]>
    {
        public IDisposable Subscribe(IObserver<byte[]> observer)
        {
            var reading = new Reading(stream, bufferSize, observer);

            // The reading leaves this call, which has to return for the observer to hold the subscription, and
            // does not wait on this thread, which the subscriber may block until the chunks arrive.
            Task.Run(reading.Start);

            return reading;
        }
    }

    /// <summary>One subscription to the chunks of a stream: it reads, releases and then signals the end.</summary>
    private sealed class Reading : IDisposable
    {
        private readonly Stream stream;
        private readonly int bufferSize;
        private readonly IObserver<byte[]> observer;
        private readonly object sync = new();
        private readonly CancellationTokenSource unsubscription = new();
        private readonly CancellationToken unsubscribed;
        private readonly TaskCompletionSource released = new();
        private bool started;
        private bool ended;
        private bool disposed;
        private bool cancelled;

        public Reading(Stream stream, int bufferSize, IObserver<byte[]> observer)
        {
            this.stream = stream;
            this.bufferSize = bufferSize;
            this.observer = observer;
            unsubscribed = unsubscription.Token;
        }

        public void Start()
        {
            lock (sync)
            {
                if (disposed)
                {
                    return;
                }

                started = true;
            }

            Read();
        }

        public void Dispose()
        {
            bool reads;

            lock (sync)
            {
                if (disposed)
                {
                    return;
                }

                disposed = true;

                if (ended)
                {
                    // Nothing is left to cancel.
                    unsubscription.Dispose();
                    return;
                }

                reads = started;
            }

            // Outside the lock: a read that honours the token may go on, to the end of the reading, inside this call.
            unsubscription.Cancel();

            if (reads)
            {
                // The loop releases the stream when the read that is pending returns.
                PendingRelease.Add(released.Task);
            }
            else
            {
                // Nothing reads the stream and nothing will.
                Release();
                End();
            }

            lock (sync)
            {
                cancelled = true;

                if (ended)
                {
                    unsubscription.Dispose();
                }
            }
        }

        // async void: the reading is the root of its thread-pool work, so what the observer throws from
        // OnCompleted or OnError is unhandled there, as it is in a source of Rx that runs on a scheduler.
        private async void Read()
        {
            byte[]? buffer = null;
            Exception? error = null;

            try
            {
                buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
                var memory = new Memory<byte>(buffer, 0, bufferSize);

                while (!unsubscribed.IsCancellationRequested)
                {
                    var bytesRead = await stream.ReadAsync(memory, unsubscribed).ConfigureAwait(false);

                    if (bytesRead <= 0 || unsubscribed.IsCancellationRequested)
                    {
                        break;
                    }

                    // The observer owns the chunk; the rented buffer is read into again.
                    observer.OnNext(memory[..bytesRead].ToArray());
                }
            }
            catch (OperationCanceledException) when (unsubscribed.IsCancellationRequested)
            {
                // The subscription was disposed during the read.
            }
            catch (Exception exception)
            {
                error = exception;
            }

            if (buffer is not null)
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            var releaseError = Release();
            error ??= releaseError;
            End();

            if (unsubscribed.IsCancellationRequested)
            {
                return;
            }

            if (error is null)
            {
                observer.OnCompleted();
            }
            else
            {
                observer.OnError(error);
            }
        }

        private Exception? Release()
        {
            try
            {
                stream.Dispose();
                return null;
            }
            catch (Exception exception)
            {
                return exception;
            }
            finally
            {
                released.TrySetResult();
            }
        }

        /// <summary>Nothing uses the token any more: its source goes now, or when the cancellation under way returns.</summary>
        private void End()
        {
            lock (sync)
            {
                ended = true;

                if (!disposed || cancelled)
                {
                    unsubscription.Dispose();
                }
            }
        }
    }
}
