using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Reactive.Threading.Tasks;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Zafiro.CSharpFunctionalExtensions;

namespace Zafiro.Reactive;

public static class StreamMixin
{
    /// <summary>
    /// Writes a stream of single bytes by buffering them into arrays and delegating to the array-based overload.
    /// </summary>
    public static IObservable<Result> WriteTo(this IObservable<byte> source, Stream output,
        CancellationToken cancellationToken = default, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = default,
int bufferSize = 1_048_576)
    {
        scheduler ??= Scheduler.Default;
        chunkReadTimeout ??= TimeSpan.FromDays(1);

        return source
            .Buffer(bufferSize)
            .Select(chunk => chunk.ToArray())
            .WriteTo(output, chunkReadTimeout, scheduler, cancellationToken);
    }

    /// <summary>
    /// Writes each chunk as it is, without copying it: the consumer owns every array the source emits, so the source
    /// must never read or write an array again after <c>OnNext</c>.
    /// </summary>
    /// <remarks>
    /// Emits one success per chunk written. The first failure ends the sequence as its last item and disposes the
    /// subscription to the source: a failed write, an error of the source, the read timeout or the cancellation of
    /// <paramref name="cancellationToken"/>. An empty source emits a single success.
    /// </remarks>
    public static IObservable<Result> WriteTo(this IObservable<byte[]> source, Stream output, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = default, CancellationToken cancellationToken = default)
        => source.Write(output, chunk => chunk, chunkReadTimeout, scheduler, cancellationToken);

    /// <summary>
    /// Safe variant: performs a per-chunk copy to prevent data corruption when the producer reuses buffers.
    /// Ends like <see cref="WriteTo(IObservable{byte[]}, Stream, TimeSpan?, IScheduler?, CancellationToken)"/>.
    /// </summary>
    [Obsolete("Use WriteTo: the consumer owns every chunk the source emits, so no copy is needed.")]
    public static IObservable<Result> WriteToSafe(this IObservable<byte[]> source, Stream output, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = default, CancellationToken cancellationToken = default)
        => source.Write(output, chunk => chunk.ToArray(), chunkReadTimeout, scheduler, cancellationToken);

    /// <summary>
    /// Alias for zero-copy default.
    /// </summary>
    public static IObservable<Result> WriteToZeroCopy(this IObservable<byte[]> source, Stream output, TimeSpan? chunkReadTimeout = default, IScheduler? scheduler = default, CancellationToken cancellationToken = default)
        => source.WriteTo(output, chunkReadTimeout, scheduler, cancellationToken);

    private static IObservable<Result> Write(this IObservable<byte[]> source, Stream output, Func<byte[], byte[]> prepare, TimeSpan? chunkReadTimeout, IScheduler? scheduler, CancellationToken cancellationToken)
    {
        scheduler ??= Scheduler.Default;
        chunkReadTimeout ??= TimeSpan.FromDays(1);

        var cancellation = Observable.Create<Result>(observer =>
            cancellationToken.Register(() => observer.OnError(new OperationCanceledException(cancellationToken))));

        // Every early end is an OnError, which EndWithFailure turns into the last item once the source is released.
        // The read timeout and the cancellation arrive through TakeUntil, which hands the error on before it
        // disposes the source, so that disposal is EndWithFailure's; Rx's Timeout would dispose the source first.
        // Defer keeps a token cancelled before the call from subscribing to the source and writing a chunk.
        return Observable.Defer(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                // True while the next chunk of the source is awaited.
                var awaitingAChunk = new Subject<bool>();
                var readTimeout = awaitingAChunk
                    .StartWith(true)
                    .Select(awaiting => awaiting ? Observable.Timer(chunkReadTimeout.Value, scheduler) : Observable.Never<long>())
                    .Switch()
                    .SelectMany(_ => Observable.Throw<Result>(new TimeoutException("Timeout reading from source.")));

                return source
                    .Do(_ => awaitingAChunk.OnNext(true), _ => awaitingAChunk.OnNext(false), () => awaitingAChunk.OnNext(false))
                    .Select(chunk =>
                    {
                        var data = prepare(chunk);
                        return WriteChunk(output, data, scheduler);
                    })
                    .Concat()
                    .TakeUntil(readTimeout.Merge(cancellation));
            })
            .EndWithFailure(error => Result.Failure(error.Message))
            .DefaultIfEmpty(Result.Success());
    }

    /// <summary>
    /// Writes one chunk when subscribed and emits a success once it is written. Disposed during the write, it cancels
    /// the write's token and hands the write to <see cref="PendingRelease"/>, so that a result of the pipeline waits
    /// for it: the caller can close the destination once it has the result.
    /// </summary>
    private static IObservable<Result> WriteChunk(Stream output, byte[] data, IScheduler scheduler)
    {
        return Observable.Create<Result>(observer =>
        {
            var cancellation = new CancellationTokenSource();
            Task write;
            try
            {
                write = output.WriteAsync(data, 0, data.Length, cancellation.Token);
            }
            catch (Exception error)
            {
                write = Task.FromException(error);
            }

            var signal = write.ToObservable(scheduler).Select(_ => Result.Success()).Subscribe(observer);

            return Disposable.Create(() =>
            {
                signal.Dispose();
                if (!write.IsCompleted)
                {
                    // PendingRelease takes a task that never faults, however the write ends. It is added before the
                    // cancellation, because a registration that throws makes Cancel throw.
                    PendingRelease.Add(write.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
                    cancellation.Cancel();
                }
            });
        });
    }

    public static async Task<string> ReadToEnd(this Stream stream, Encoding? encoding = null)
    {
        using var reader = new StreamReader(stream, encoding ?? Encoding.Default);
        return await reader.ReadToEndAsync().ConfigureAwait(false);
    }

    public static async Task<byte[]> ReadBytesToEnd(this Stream stream, int bufferSize = 4096, CancellationToken ct = default)
    {
        if (stream == null)
        {
            throw new ArgumentNullException(nameof(stream));
        }

        var buffer = new byte[bufferSize];
        int bytesRead;
        var allBytes = new List<byte>();
        do
        {
            bytesRead = await stream.ReadAsync(buffer, 0, bufferSize, ct).ConfigureAwait(false);
            if (bytesRead > 0)
            {
                allBytes.AddRange(buffer.Take(bytesRead));
            }
        } while (bytesRead > 0);

        return allBytes.ToArray();
    }
}
