using System.Reactive.Linq;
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

    public static TheoryData<StreamSource> StreamSourcesOpenedInTheSubscription => new(
        new StreamSource("FromStreamFactory", open => ByteSource.FromStreamFactory(open, ChunkSize)),
        new StreamSource("FromAsyncStreamFactory", open => ByteSource.FromAsyncStreamFactory(() => Task.FromResult(open()), ChunkSize)));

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

    [Fact]
    public async Task ReadAll_with_a_token_cancelled_before_the_call_opens_nothing()
    {
        var opened = 0;
        var source = ByteSource.FromStreamFactory(() =>
        {
            opened++;
            return new RecordingStream();
        }, ChunkSize);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = await source.ReadAll(cancellation.Token).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Equal(0, opened);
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
        var destination = new DestinationThatFailsWhenTold();

        var write = AtCompletion(source.WriteTo(destination), stream);
        await stream.AReadWaits.WaitAsync(Guard);
        await destination.AWriteWaits.WaitAsync(Guard);
        destination.Fail();
        await stream.TheReadIsCancelled.WaitAsync(Guard);
        var completedDuringTheRead = write.IsCompleted;
        stream.LetReadsReturn();
        var (result, disposedAtTheResult) = await write.WaitAsync(Guard);

        Assert.False(completedDuringTheRead);
        Assert.Contains(DestinationThatFailsWhenTold.Failure, result.Error);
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
    [MemberData(nameof(StreamSourcesOpenedInTheSubscription))]
    public async Task Taking_the_first_chunk_reads_one_chunk_when_the_reads_complete_synchronously(StreamSource factory)
    {
        var stream = new RecordingStream();
        var source = factory.Create(() => stream);

        var firstChunk = await source.Bytes.FirstAsync().ToTask().WaitAsync(Guard);
        await stream.Released.WaitAsync(Guard);

        Assert.Equal(ChunkSize, firstChunk.Length);
        Assert.Equal(1, stream.Reads);
    }

    [Fact]
    public async Task Taking_the_first_chunk_of_a_concatenation_does_not_open_its_second_part()
    {
        var first = new RecordingStream();
        var secondOpened = 0;
        var source = ByteSource.Concat(
            ByteSource.FromStreamFactory(() => first, ChunkSize),
            ByteSource.FromStreamFactory(() =>
            {
                secondOpened++;
                return new RecordingStream();
            }, ChunkSize));

        await source.Bytes.FirstAsync().ToTask().WaitAsync(Guard);
        await first.Released.WaitAsync(Guard);

        Assert.Equal(1, first.Reads);
        Assert.Equal(0, secondOpened);
    }

    [Fact]
    public async Task Unsubscribing_at_a_chunk_of_the_second_part_of_a_concatenation_stops_the_reading_there()
    {
        var second = new RecordingStream();
        var source = ByteSource.Concat(
            ByteSource.FromStreamFactory(() => new RecordingStream(), ChunkSize),
            ByteSource.FromStreamFactory(() => second, ChunkSize));

        await source.Bytes.Skip(ChunkCount).FirstAsync().ToTask().WaitAsync(Guard);
        await second.Released.WaitAsync(Guard);

        Assert.Equal(1, second.Reads);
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

    /// <summary>A destination whose writes wait until the test makes them fail.</summary>
    private sealed class DestinationThatFailsWhenTold : MemoryStream
    {
        public const string Failure = "disk full";

        private readonly TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource aWriteWaits = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task AWriteWaits => aWriteWaits.Task;

        public void Fail() => gate.TrySetException(new IOException(Failure));

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            aWriteWaits.TrySetResult();
            await gate.Task.ConfigureAwait(false);
        }
    }
}
