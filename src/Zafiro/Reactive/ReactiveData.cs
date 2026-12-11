using System;
using System.Buffers;
using System.IO;
using System.Reactive.Concurrency;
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
    /// Reading starts once <c>Subscribe</c> has returned, so that an observer that unsubscribes at a chunk stops
    /// the reading at that chunk, also when the reads complete synchronously. A subscription made on a thread
    /// where Rx is subscribing (inside an operator, <c>await</c> or a subscription that starts in one) reads when
    /// that subscription is in place, still inside the outermost <c>Subscribe</c>. Any other subscription reads
    /// on the thread pool; there, chunks that are read before the caller holds the subscription are still read
    /// after an unsubscription at the first one.
    /// </para>
    /// <para>
    /// A read that fails, or that the stream cancels by itself, is an <c>OnError</c>.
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

            // The reading starts once this call has returned, when the observer can hold the subscription: on
            // Rx's trampoline when it runs on this thread, which is when every subscription under way on it is in
            // place, and on the thread pool otherwise.
            if (CurrentThreadScheduler.IsScheduleRequired)
            {
                Task.Run(reading.Start);
            }
            else
            {
                CurrentThreadScheduler.Instance.Schedule(reading.Start);
            }

            return reading;
        }
    }

    /// <summary>One subscription to the chunks of a stream: it reads, releases and then signals the end.</summary>
    private sealed class Reading(Stream stream, int bufferSize, IObserver<byte[]> observer) : IDisposable
    {
        private const int NotStarted = 0;
        private const int Started = 1;
        private const int Released = 2;

        private readonly CancellationTokenSource unsubscription = new();
        private readonly TaskCompletionSource released = new();
        private int state = NotStarted;

        public void Start()
        {
            if (Interlocked.CompareExchange(ref state, Started, NotStarted) == NotStarted)
            {
                _ = Read();
            }
        }

        public void Dispose()
        {
            unsubscription.Cancel();

            if (Interlocked.CompareExchange(ref state, Released, NotStarted) == NotStarted)
            {
                // Nothing reads the stream and nothing will.
                Release();
            }
            else
            {
                // The loop releases the stream when the read that is pending returns.
                PendingRelease.Add(released.Task);
            }
        }

        private async Task Read()
        {
            var token = unsubscription.Token;
            byte[]? buffer = null;
            Exception? error = null;

            try
            {
                buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
                var memory = new Memory<byte>(buffer, 0, bufferSize);

                while (!token.IsCancellationRequested)
                {
                    var bytesRead = await stream.ReadAsync(memory, token).ConfigureAwait(false);

                    if (bytesRead <= 0 || token.IsCancellationRequested)
                    {
                        break;
                    }

                    // The observer owns the chunk; the rented buffer is read into again.
                    observer.OnNext(memory[..bytesRead].ToArray());
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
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

            if (token.IsCancellationRequested)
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
            Volatile.Write(ref state, Released);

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
    }
}
