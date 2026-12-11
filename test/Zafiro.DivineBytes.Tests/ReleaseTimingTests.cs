using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Reactive.Threading.Tasks;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Tests;

/// <summary>
/// The "Release timing" clause of the contract of <see cref="IByteSource"/> for the sources that read a stream.
/// </summary>
public class ReleaseTimingTests
{
    private const int ChunkSize = 4;
    private const int ChunkCount = 10;
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    public static TheoryData<StreamSource> StreamSources => new(
        new StreamSource("FromStreamFactory", open => ByteSource.FromStreamFactory(open, ChunkSize)),
        new StreamSource("FromAsyncStreamFactory", open => ByteSource.FromAsyncStreamFactory(() => Task.FromResult(open()), ChunkSize)),
        new StreamSource("FromAsyncStreamFactory that opens later", open => ByteSource.FromAsyncStreamFactory(async () =>
        {
            await Task.Yield();
            return open();
        }, ChunkSize)));

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task The_stream_is_disposed_when_the_completion_arrives(StreamSource factory)
    {
        var stream = new RecordingStream();
        var source = factory.Create(() => stream);
        var disposedAtCompletion = new TaskCompletionSource<bool>();

        using var subscription = source.Bytes.Subscribe(_ => { }, () => disposedAtCompletion.SetResult(stream.Disposed));

        Assert.True(await disposedAtCompletion.Task.WaitAsync(Guard));
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task The_stream_is_disposed_when_the_completion_arrives_after_reads_that_wait(StreamSource factory)
    {
        var stream = new RecordingStream(waitsFromRead: 2);
        var source = factory.Create(() => stream);
        var disposedAtCompletion = new TaskCompletionSource<bool>();

        using var subscription = source.Bytes.Subscribe(_ => { }, () => disposedAtCompletion.SetResult(stream.Disposed));
        await stream.AReadWaits.WaitAsync(Guard);
        stream.LetReadsReturn();

        Assert.True(await disposedAtCompletion.Task.WaitAsync(Guard));
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task The_stream_is_disposed_when_the_error_arrives(StreamSource factory)
    {
        var stream = new RecordingStream(failsAtRead: 2);
        var source = factory.Create(() => stream);
        var disposedAtTheError = new TaskCompletionSource<bool>();

        using var subscription = source.Bytes.Subscribe(_ => { }, _ => disposedAtTheError.SetResult(stream.Disposed));

        Assert.True(await disposedAtTheError.Task.WaitAsync(Guard));
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task The_stream_is_disposed_when_the_error_of_a_read_that_waited_arrives(StreamSource factory)
    {
        var stream = new RecordingStream(waitsFromRead: 2);
        var source = factory.Create(() => stream);
        var disposedAtTheError = new TaskCompletionSource<bool>();

        using var subscription = source.Bytes.Subscribe(_ => { }, _ => disposedAtTheError.SetResult(stream.Disposed));
        await stream.AReadWaits.WaitAsync(Guard);
        stream.MakeReadsFail();

        Assert.True(await disposedAtTheError.Task.WaitAsync(Guard));
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task ReadAll_cancelled_during_a_read_returns_its_failure_once_the_read_has_returned_and_the_stream_is_disposed(StreamSource factory)
    {
        var stream = new RecordingStream(waitsFromRead: 2);
        var source = factory.Create(() => stream);
        using var cancellation = new CancellationTokenSource();

        var read = AtCompletion(source.ReadAll(cancellation.Token), stream);
        await stream.AReadWaits.WaitAsync(Guard);
        cancellation.Cancel();
        var completedDuringTheRead = read.IsCompleted;
        stream.LetReadsReturn();
        var (result, disposedAtTheResult) = await read.WaitAsync(Guard);

        Assert.False(completedDuringTheRead);
        Assert.True(result.IsFailure);
        Assert.True(disposedAtTheResult);
        Assert.False(stream.DisposedDuringARead);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task WriteTo_cancelled_during_a_read_returns_its_failure_once_the_read_has_returned_and_the_stream_is_disposed(StreamSource factory)
    {
        var stream = new RecordingStream(waitsFromRead: 2);
        var source = factory.Create(() => stream);
        using var cancellation = new CancellationTokenSource();

        var write = AtCompletion(source.WriteTo(new MemoryStream(), cancellationToken: cancellation.Token), stream);
        await stream.AReadWaits.WaitAsync(Guard);
        cancellation.Cancel();
        var completedDuringTheRead = write.IsCompleted;
        stream.LetReadsReturn();
        var (result, disposedAtTheResult) = await write.WaitAsync(Guard);

        Assert.False(completedDuringTheRead);
        Assert.True(result.IsFailure);
        Assert.True(disposedAtTheResult);
        Assert.False(stream.DisposedDuringARead);
    }

    [Fact]
    public async Task WriteToChunked_cancelled_during_a_read_emits_its_failure_once_the_stream_is_disposed()
    {
        var stream = new RecordingStream(waitsFromRead: 2);
        var source = ByteSource.FromStreamFactory(() => stream, ChunkSize);
        using var cancellation = new CancellationTokenSource();

        var lastItem = source.WriteToChunked(new MemoryStream(), cancellationToken: cancellation.Token)
            .Select(result => (Result: result, Disposed: stream.Disposed))
            .LastAsync()
            .ToTask();
        await stream.AReadWaits.WaitAsync(Guard);
        cancellation.Cancel();
        stream.LetReadsReturn();
        var (result, disposedAtTheFailure) = await lastItem.WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.True(disposedAtTheFailure);
    }

    [Fact]
    public async Task A_cancelled_read_of_a_stream_that_honours_the_token_returns_without_waiting_for_data()
    {
        var stream = new RecordingStream(waitsFromRead: 2, honoursCancellation: true);
        var source = ByteSource.FromStreamFactory(() => stream, ChunkSize);
        using var cancellation = new CancellationTokenSource();

        var read = AtCompletion(source.ReadAll(cancellation.Token), stream);
        await stream.AReadWaits.WaitAsync(Guard);
        cancellation.Cancel();
        var (result, disposedAtTheResult) = await read.WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.True(disposedAtTheResult);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task ReadAll_returns_the_failure_of_a_read_that_waited_once_the_stream_is_disposed(StreamSource factory)
    {
        var stream = new RecordingStream(waitsFromRead: 2);
        var source = factory.Create(() => stream);

        var read = AtCompletion(source.ReadAll(), stream);
        await stream.AReadWaits.WaitAsync(Guard);
        var completedDuringTheRead = read.IsCompleted;
        stream.MakeReadsFail();
        var (result, disposedAtTheResult) = await read.WaitAsync(Guard);

        Assert.False(completedDuringTheRead);
        Assert.Contains(RecordingStream.Failure, result.Error);
        Assert.True(disposedAtTheResult);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task WriteTo_returns_the_failure_of_a_read_that_waited_once_the_stream_is_disposed(StreamSource factory)
    {
        var stream = new RecordingStream(waitsFromRead: 2);
        var source = factory.Create(() => stream);

        var write = AtCompletion(source.WriteTo(new MemoryStream()), stream);
        await stream.AReadWaits.WaitAsync(Guard);
        var completedDuringTheRead = write.IsCompleted;
        stream.MakeReadsFail();
        var (result, disposedAtTheResult) = await write.WaitAsync(Guard);

        Assert.False(completedDuringTheRead);
        Assert.Contains(RecordingStream.Failure, result.Error);
        Assert.True(disposedAtTheResult);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task WriteTo_returns_the_failure_of_its_destination_once_the_read_has_returned_and_the_stream_is_disposed(StreamSource factory)
    {
        var stream = new RecordingStream(waitsFromRead: 2);
        var source = factory.Create(() => stream);
        var destination = new WaitingDestination();

        var write = AtCompletion(source.WriteTo(destination), stream);
        await stream.AReadWaits.WaitAsync(Guard);
        await destination.AWriteWaits.WaitAsync(Guard);
        destination.Fail();
        await stream.TheReadIsCancelled.WaitAsync(Guard);
        var completedDuringTheRead = write.IsCompleted;
        stream.LetReadsReturn();
        var (result, disposedAtTheResult) = await write.WaitAsync(Guard);

        Assert.False(completedDuringTheRead);
        Assert.Contains(WaitingDestination.Failure, result.Error);
        Assert.True(disposedAtTheResult);
        Assert.False(stream.DisposedDuringARead);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task Disposing_a_subscription_during_a_read_returns_at_once_and_the_stream_is_disposed_after_the_read(StreamSource factory)
    {
        var stream = new RecordingStream(waitsFromRead: 1);
        var source = factory.Create(() => stream);

        var subscription = source.Bytes.Subscribe(_ => { }, _ => { });
        await stream.AReadWaits.WaitAsync(Guard);
        await Task.Run(subscription.Dispose).WaitAsync(Guard);
        var disposedDuringTheRead = stream.Disposed;
        stream.LetReadsReturn();
        await stream.Released.WaitAsync(Guard);

        Assert.False(disposedDuringTheRead);
        Assert.False(stream.DisposedDuringARead);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task A_chunk_read_after_the_subscription_was_disposed_is_not_delivered(StreamSource factory)
    {
        var stream = new RecordingStream(waitsFromRead: 1);
        var source = factory.Create(() => stream);
        var delivered = 0;

        var subscription = source.Bytes.Subscribe(_ => Interlocked.Increment(ref delivered), _ => { });
        await stream.AReadWaits.WaitAsync(Guard);
        subscription.Dispose();
        stream.LetReadsReturn();
        await stream.Released.WaitAsync(Guard);

        Assert.Equal(0, delivered);
        Assert.Equal(1, stream.Reads);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task An_observer_that_unsubscribes_at_a_chunk_stops_the_reading_there_when_the_reads_complete_synchronously(StreamSource factory)
    {
        var stream = new RecordingStream();
        var source = factory.Create(() => stream);

        // The observer holds the subscription before it uses it: Subscribe hands it over when it returns, and the
        // reading does not wait for that.
        var subscribed = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);

        subscribed.SetResult(source.Bytes.Subscribe(_ => subscribed.Task.WaitAsync(Guard).GetAwaiter().GetResult().Dispose(), _ => { }));
        await stream.Released.WaitAsync(Guard);

        Assert.Equal(1, stream.Reads);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public void A_subscriber_that_blocks_its_thread_inside_a_subscription_receives_the_chunks(StreamSource factory)
    {
        var source = factory.Create(() => new RecordingStream());

        var read = Observable.Defer(() => Observable.Return(source.Bytes.ToEnumerable().Sum(chunk => chunk.Length)))
            .Timeout(Guard)
            .Wait();

        Assert.Equal(ChunkSize * ChunkCount, read);
    }

    [Fact]
    public async Task WriteTo_returns_its_read_timeout_once_the_read_has_returned_and_the_stream_is_disposed()
    {
        var stream = new RecordingStream(waitsFromRead: 1);
        var source = ByteSource.FromStreamFactory(() => stream, ChunkSize);

        var write = AtCompletion(source.WriteTo(new MemoryStream(), TimeSpan.FromMilliseconds(20)), stream);
        await stream.TheReadIsCancelled.WaitAsync(Guard);
        var completedDuringTheRead = write.IsCompleted;
        stream.LetReadsReturn();
        var (result, disposedAtTheResult) = await write.WaitAsync(Guard);

        Assert.False(completedDuringTheRead);
        Assert.Contains("Timeout", result.Error);
        Assert.True(disposedAtTheResult);
        Assert.False(stream.DisposedDuringARead);
    }

    [Fact]
    public async Task ReadAllText_returns_a_text_that_cannot_be_decoded_as_a_failure()
    {
        var source = ByteSource.FromBytes([0xFF, 0xFE, 0xFD]);

        var result = await source.ReadAllText(new global::System.Text.UTF8Encoding(false, throwOnInvalidBytes: true)).WaitAsync(Guard);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public async Task An_observer_that_unsubscribes_at_a_chunk_of_a_concatenation_keeps_its_second_part_from_being_opened()
    {
        var first = new RecordingStream();
        var secondOpened = 0;
        var source = ByteSource.Concat(
            ByteSource.FromStreamFactory(() => first, ChunkSize),
            ByteSource.FromStreamFactory(() =>
            {
                Interlocked.Increment(ref secondOpened);
                return new RecordingStream();
            }, ChunkSize));
        var subscribed = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);

        subscribed.SetResult(source.Bytes.Subscribe(_ => subscribed.Task.WaitAsync(Guard).GetAwaiter().GetResult().Dispose(), _ => { }));
        await first.Released.WaitAsync(Guard);

        Assert.Equal(1, first.Reads);
        Assert.Equal(0, Volatile.Read(ref secondOpened));
    }

    [Fact]
    public async Task A_read_that_the_stream_itself_cancels_is_a_failure_and_not_the_end_of_the_content()
    {
        var stream = new RecordingStream(failsAtRead: 2, failure: new TaskCanceledException("the stream timed out"));
        var source = ByteSource.FromStreamFactory(() => stream, ChunkSize);

        var result = await source.ReadAll().WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Contains("the stream timed out", result.Error);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public async Task WriteTo_cancelled_during_a_write_returns_its_failure_once_the_write_has_returned()
    {
        var destination = new WaitingDestination();
        using var cancellation = new CancellationTokenSource();

        var write = ByteSource.FromBytes(new byte[ChunkSize]).WriteTo(destination, cancellationToken: cancellation.Token);
        await destination.AWriteWaits.WaitAsync(Guard);
        cancellation.Cancel();
        var completedDuringTheWrite = write.IsCompleted;
        destination.LetWritesReturn();
        var result = await write.WaitAsync(Guard);

        Assert.False(completedDuringTheWrite);
        Assert.True(result.IsFailure);
    }

    [Fact]
    public async Task WriteTo_returns_the_error_of_its_source_during_a_write_once_the_write_has_returned()
    {
        var destination = new WaitingDestination();
        var chunks = new Subject<byte[]>();

        var write = new ByteSource(chunks).WriteTo(destination);
        chunks.OnNext(new byte[ChunkSize]);
        await destination.AWriteWaits.WaitAsync(Guard);
        chunks.OnError(new IOException("the source failed"));
        var completedDuringTheWrite = write.IsCompleted;
        destination.LetWritesReturn();
        var result = await write.WaitAsync(Guard);

        Assert.False(completedDuringTheWrite);
        Assert.Contains("the source failed", result.Error);
    }

    private static Task<(T Result, bool Disposed)> AtCompletion<T>(Task<T> operation, RecordingStream stream) =>
        operation.ContinueWith(
            completed => (completed.Result, stream.Disposed),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    /// <summary>A source over a stream, built from the function that opens the stream.</summary>
    public sealed record StreamSource(string Name, Func<Func<Stream>, IByteSource> Create)
    {
        public override string ToString() => Name;
    }

    /// <summary>
    /// A stream of <see cref="ChunkCount"/> chunks that records its reads and its disposal. Its reads complete
    /// synchronously up to <paramref name="waitsFromRead"/>, and from that one they wait until the test lets them
    /// return or makes them fail.
    /// </summary>
    private sealed class RecordingStream(
        int waitsFromRead = int.MaxValue,
        int failsAtRead = int.MaxValue,
        bool honoursCancellation = false,
        Exception? failure = null) : MemoryStream(new byte[ChunkSize * ChunkCount], writable: false)
    {
        public const string Failure = "the read failed";

        private readonly TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource aReadWaits = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource theReadIsCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int reads;
        private int readsRunning;
        private volatile bool disposed;
        private volatile bool disposedDuringARead;

        public int Reads => Volatile.Read(ref reads);

        public bool Disposed => disposed;

        public bool DisposedDuringARead => disposedDuringARead;

        public Task AReadWaits => aReadWaits.Task;

        public Task TheReadIsCancelled => theReadIsCancelled.Task;

        public Task Released => released.Task;

        public void LetReadsReturn() => gate.TrySetResult();

        public void MakeReadsFail() => gate.TrySetException(new IOException(Failure));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = Interlocked.Increment(ref reads);
            Interlocked.Increment(ref readsRunning);
            try
            {
                if (read >= failsAtRead)
                {
                    throw failure ?? new IOException(Failure);
                }

                if (read >= waitsFromRead)
                {
                    await using var registration = cancellationToken.Register(() => theReadIsCancelled.TrySetResult());
                    aReadWaits.TrySetResult();
                    await (honoursCancellation ? gate.Task.WaitAsync(cancellationToken) : gate.Task).ConfigureAwait(false);
                }

                return Read(buffer.Span);
            }
            finally
            {
                Interlocked.Decrement(ref readsRunning);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (Volatile.Read(ref readsRunning) > 0)
            {
                disposedDuringARead = true;
            }

            disposed = true;
            base.Dispose(disposing);
            released.TrySetResult();
        }
    }

    /// <summary>A destination whose writes ignore their token and wait until the test lets them return or makes them fail.</summary>
    private sealed class WaitingDestination : MemoryStream
    {
        public const string Failure = "disk full";

        private readonly TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource aWriteWaits = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task AWriteWaits => aWriteWaits.Task;

        public void Fail() => gate.TrySetException(new IOException(Failure));

        public void LetWritesReturn() => gate.TrySetResult();

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            aWriteWaits.TrySetResult();
            await gate.Task.ConfigureAwait(false);
        }
    }
}
