using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;

namespace Zafiro.Reactive;

public static class StreamMixin
{
    /// <summary>
    /// Writes a stream of single bytes by buffering into arrays and delegating to the array-based overload (copying by default).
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
    /// Default: zero-copy, high-performance. Requires that the source does NOT mutate or reuse arrays until the write completes.
    /// If in doubt, use <see cref=\"WriteToSafe\"/>.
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

        var readTimeout = Observable.Throw<byte[]>(new TimeoutException("Timeout reading from source."));
        var cancellation = Observable.Create<Result>(observer =>
            cancellationToken.Register(() => observer.OnError(new OperationCanceledException(cancellationToken))));

        // Every early end is an OnError, which EndWithFailure turns into the last item.
        return source
            .Timeout(chunkReadTimeout.Value, readTimeout, scheduler)
            .Select(chunk =>
            {
                var data = prepare(chunk);
                return Observable.FromAsync(ct => output.WriteAsync(data, 0, data.Length, ct), scheduler)
                    .Select(_ => Result.Success());
            })
            .Concat()
            .TakeUntil(cancellation)
            .EndWithFailure()
            .DefaultIfEmpty(Result.Success());
    }

    /// <summary>
    /// Turns the error of the sequence into a failure, its last item, emitted only after the subscription to the
    /// sequence has been disposed, so the source is released before the caller sees the result. Catch would emit
    /// the failure first and dispose afterwards.
    /// </summary>
    private static IObservable<Result> EndWithFailure(this IObservable<Result> results)
    {
        return Observable.Create<Result>(observer =>
        {
            var gate = new object();
            var subscribed = false;
            Exception? earlyError = null;
            var subscription = new SingleAssignmentDisposable();

            void Fail(Exception error)
            {
                subscription.Dispose();
                observer.OnNext(Result.Failure(error.Message));
                observer.OnCompleted();
            }

            subscription.Disposable = results.Subscribe(
                observer.OnNext,
                error =>
                {
                    lock (gate)
                    {
                        // An error raised while subscribing waits until there is a subscription to dispose.
                        if (!subscribed)
                        {
                            earlyError = error;
                            return;
                        }
                    }

                    Fail(error);
                },
                observer.OnCompleted);

            lock (gate)
            {
                subscribed = true;
            }

            if (earlyError != null)
            {
                Fail(earlyError);
            }

            return subscription;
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
