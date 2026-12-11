using CSharpFunctionalExtensions;
using Microsoft.Extensions.Time.Testing;

namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>
/// Clause 7 of the contract on the pull carrier, release timing: what a read opened is released by the time its
/// enumeration ends, fails or is cancelled, a terminal delivers its result only after that release, and a stream is
/// never disposed while one of its reads runs. Each case holds a read, a write or an opening on a gate until the test
/// lets it go.
/// </summary>
public class ReleaseTimingTests
{
    private const int ChunkSize = 4;
    private const int ChunkCount = 10;
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    public static TheoryData<StreamSource> StreamSources => new(
        new StreamSource("FromStreamFactory", open => ByteSource.FromStreamFactory(open, ChunkSize)),
        new StreamSource("FromAsyncStreamFactory", open => ByteSource.FromAsyncStreamFactory(_ => Task.FromResult(open()), ChunkSize)),
        new StreamSource("FromAsyncStreamFactory that opens later", open => ByteSource.FromAsyncStreamFactory(async _ =>
        {
            await Task.Yield();
            return open();
        }, ChunkSize)));

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task The_stream_is_disposed_when_the_read_of_the_chunks_ends(StreamSource factory)
    {
        var stream = new RecordingStream();
        var source = factory.Create(() => stream);

        var (failure, disposedAtTheEnd) = await AtTheEndOfTheChunks(source, stream).WaitAsync(Guard);

        Assert.Null(failure);
        Assert.True(disposedAtTheEnd);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task The_stream_is_disposed_when_the_read_of_the_chunks_ends_after_reads_that_wait(StreamSource factory)
    {
        var stream = new RecordingStream(waitsFromRead: 2);
        var source = factory.Create(() => stream);

        var end = AtTheEndOfTheChunks(source, stream);
        await stream.AReadWaits.WaitAsync(Guard);
        stream.LetReadsReturn();
        var (failure, disposedAtTheEnd) = await end.WaitAsync(Guard);

        Assert.Null(failure);
        Assert.True(disposedAtTheEnd);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task The_stream_is_disposed_when_the_read_of_the_chunks_throws(StreamSource factory)
    {
        var stream = new RecordingStream(failsAtRead: 2);
        var source = factory.Create(() => stream);

        var (failure, disposedAtTheThrow) = await AtTheEndOfTheChunks(source, stream).WaitAsync(Guard);

        Assert.Equal(RecordingStream.Failure, failure?.Message);
        Assert.True(disposedAtTheThrow);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task The_stream_is_disposed_when_the_read_of_the_chunks_throws_the_failure_of_a_read_that_waited(StreamSource factory)
    {
        var stream = new RecordingStream(waitsFromRead: 2);
        var source = factory.Create(() => stream);

        var end = AtTheEndOfTheChunks(source, stream);
        await stream.AReadWaits.WaitAsync(Guard);
        stream.MakeReadsFail();
        var (failure, disposedAtTheThrow) = await end.WaitAsync(Guard);

        Assert.Equal(RecordingStream.Failure, failure?.Message);
        Assert.True(disposedAtTheThrow);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task ReadAll_cancelled_during_a_read_returns_its_failure_once_the_read_has_returned_and_the_stream_is_disposed(StreamSource factory)
    {
        var stream = new RecordingStream(waitsFromRead: 2);
        var source = factory.Create(() => stream);
        using var cancellation = new CancellationTokenSource();

        var read = AtCompletion(source.ReadAll(cancellation.Token), () => stream.Disposed);
        await stream.AReadWaits.WaitAsync(Guard);
        cancellation.Cancel();
        await stream.TheReadIsCancelled.WaitAsync(Guard);
        var completedDuringTheRead = read.IsCompleted;
        stream.LetReadsReturn();
        var (result, disposedAtTheResult) = await read.WaitAsync(Guard);

        Assert.False(completedDuringTheRead);
        Assert.True(result.IsFailure);
        Assert.True(disposedAtTheResult);
        Assert.False(stream.DisposedDuringARead);
        Assert.Equal(2, stream.Reads);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task WriteTo_cancelled_during_a_read_returns_its_failure_once_the_read_has_returned_and_the_stream_is_disposed(StreamSource factory)
    {
        var stream = new RecordingStream(waitsFromRead: 2);
        var source = factory.Create(() => stream);
        using var destination = new MemoryStream();
        using var cancellation = new CancellationTokenSource();

        var write = AtCompletion(source.WriteTo(destination, cancellation.Token), () => stream.Disposed);
        await stream.AReadWaits.WaitAsync(Guard);
        cancellation.Cancel();
        await stream.TheReadIsCancelled.WaitAsync(Guard);
        var completedDuringTheRead = write.IsCompleted;
        stream.LetReadsReturn();
        var (result, disposedAtTheResult) = await write.WaitAsync(Guard);

        Assert.False(completedDuringTheRead);
        Assert.True(result.IsFailure);
        Assert.True(disposedAtTheResult);
        Assert.False(stream.DisposedDuringARead);
        Assert.Equal(ChunkSize, destination.Length);
    }

    [Fact]
    public async Task A_cancelled_read_of_a_stream_that_honours_the_token_returns_without_waiting_for_data()
    {
        var stream = new RecordingStream(waitsFromRead: 2, honoursCancellation: true);
        var source = ByteSource.FromStreamFactory(() => stream, ChunkSize);
        using var cancellation = new CancellationTokenSource();

        var read = AtCompletion(source.ReadAll(cancellation.Token), () => stream.Disposed);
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

        var read = AtCompletion(source.ReadAll(), () => stream.Disposed);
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

        var write = AtCompletion(source.WriteTo(new MemoryStream()), () => stream.Disposed);
        await stream.AReadWaits.WaitAsync(Guard);
        var completedDuringTheRead = write.IsCompleted;
        stream.MakeReadsFail();
        var (result, disposedAtTheResult) = await write.WaitAsync(Guard);

        Assert.False(completedDuringTheRead);
        Assert.Contains(RecordingStream.Failure, result.Error);
        Assert.True(disposedAtTheResult);
    }

    /// <summary>
    /// <c>WriteTo</c> asks for a chunk only once the write of the previous one has returned, so no stream read runs
    /// during a write: what still runs then is the writer of a <c>FromWriter</c> source, which here ignores its token.
    /// </summary>
    [Fact]
    public async Task WriteTo_returns_the_failure_of_its_destination_once_the_writer_of_its_source_has_returned()
    {
        var writer = new GatedWriter();
        var destination = new WaitingDestination();

        var write = AtCompletion(ByteSource.FromWriter(writer.WriteAChunkThenWait).WriteTo(destination), () => writer.Returned);
        await destination.AWriteWaits.WaitAsync(Guard);
        await writer.Waits.WaitAsync(Guard);
        destination.Fail();
        await writer.IsCancelled.WaitAsync(Guard);
        var completedWhileTheWriterRuns = write.IsCompleted;
        writer.LetReturn();
        var (result, returnedAtTheResult) = await write.WaitAsync(Guard);

        Assert.False(completedWhileTheWriterRuns);
        Assert.Contains(WaitingDestination.Failure, result.Error);
        Assert.True(returnedAtTheResult);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task A_read_cancelled_during_a_stream_read_ends_once_that_read_has_returned_and_the_stream_is_disposed(StreamSource factory)
    {
        var stream = new RecordingStream(waitsFromRead: 1);
        var source = factory.Create(() => stream);
        using var cancellation = new CancellationTokenSource();

        var read = AtCompletion(Reads.Failure(source, cancellation.Token), () => stream.Disposed);
        await stream.AReadWaits.WaitAsync(Guard);
        cancellation.Cancel();
        await stream.TheReadIsCancelled.WaitAsync(Guard);
        var endedDuringTheRead = read.IsCompleted;
        stream.LetReadsReturn();
        var (failure, disposedAtTheEnd) = await read.WaitAsync(Guard);

        Assert.False(endedDuringTheRead);
        Assert.IsAssignableFrom<OperationCanceledException>(failure);
        Assert.True(disposedAtTheEnd);
        Assert.False(stream.DisposedDuringARead);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task A_chunk_read_after_the_read_was_cancelled_is_not_yielded(StreamSource factory)
    {
        var stream = new RecordingStream(waitsFromRead: 1);
        var source = factory.Create(() => stream);
        using var cancellation = new CancellationTokenSource();

        await using (var read = source.Chunks.GetAsyncEnumerator(cancellation.Token))
        {
            var next = read.MoveNextAsync().AsTask();
            await stream.AReadWaits.WaitAsync(Guard);
            cancellation.Cancel();
            stream.LetReadsReturn();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.WaitAsync(Guard));
        }

        Assert.Equal(1, stream.Reads);
        Assert.True(stream.Disposed);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task A_read_that_stops_at_its_first_chunk_reads_the_stream_no_further(StreamSource factory)
    {
        var stream = new RecordingStream();
        var source = factory.Create(() => stream);

        await Reads.FirstChunk(source);

        Assert.Equal(1, stream.Reads);
        Assert.True(stream.Disposed);
    }

    [Theory]
    [MemberData(nameof(StreamSources))]
    public async Task A_read_blocked_on_inside_a_stream_factory_of_another_source_gets_every_byte(StreamSource factory)
    {
        var inner = factory.Create(() => new RecordingStream());
        var outer = ByteSource.FromStreamFactory(() => new MemoryStream(inner.ReadAll().GetAwaiter().GetResult().Value));

        var read = await outer.ReadAll().WaitAsync(Guard);

        Assert.Equal(ChunkSize * ChunkCount, read.Value.Length);
    }

    [Fact]
    public async Task WriteTo_returns_the_timeout_of_its_read_once_the_read_has_returned_and_the_stream_is_disposed()
    {
        var stream = new RecordingStream(waitsFromRead: 1);
        var time = new FakeTimeProvider();
        var source = ByteSource.FromStreamFactory(() => stream, ChunkSize).Timeout(TimeSpan.FromSeconds(1), time);

        var write = AtCompletion(source.WriteTo(new MemoryStream()), () => stream.Disposed);
        await stream.AReadWaits.WaitAsync(Guard);
        time.Advance(TimeSpan.FromSeconds(1));
        await stream.TheReadIsCancelled.WaitAsync(Guard);
        var completedDuringTheRead = write.IsCompleted;
        stream.LetReadsReturn();
        var (result, disposedAtTheResult) = await write.WaitAsync(Guard);

        Assert.False(completedDuringTheRead);
        Assert.Contains("00:00:01", result.Error);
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

        var write = ByteSource.FromBytes(new byte[ChunkSize]).WriteTo(destination, cancellation.Token);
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
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var destination = new WaitingDestination();
        var source = ByteSource.FromWriter(async (chunks, cancellationToken) =>
        {
            await chunks.WriteAsync(new byte[ChunkSize], cancellationToken);
            failed.SetResult();
            throw new IOException(RecordingStream.Failure);
        });

        var write = source.WriteTo(destination);
        await destination.AWriteWaits.WaitAsync(Guard);
        await failed.Task.WaitAsync(Guard);
        var completedDuringTheWrite = write.IsCompleted;
        destination.LetWritesReturn();
        var result = await write.WaitAsync(Guard);

        Assert.False(completedDuringTheWrite);
        Assert.Contains(RecordingStream.Failure, result.Error);
    }

    /// <summary>The case of #166: a part that <c>Concat</c> is opening when the read is cancelled.</summary>
    [Fact]
    public async Task ReadAll_of_a_concat_cancelled_while_its_second_part_opens_returns_once_the_stream_that_part_opened_is_disposed()
    {
        var concat = new ConcatOfAGatedPart();
        using var cancellation = new CancellationTokenSource();

        var read = AtCompletion(concat.Source.ReadAll(cancellation.Token), () => concat.Second.Disposed);
        await concat.SecondOpens.WaitAsync(Guard);
        cancellation.Cancel();
        var completedWhileItOpens = read.IsCompleted;
        concat.LetTheSecondOpen();
        var (result, disposedAtTheResult) = await read.WaitAsync(Guard);

        Assert.False(completedWhileItOpens);
        Assert.True(result.IsFailure);
        Assert.True(disposedAtTheResult);
        Assert.Equal(0, concat.Second.Reads);
    }

    /// <summary>The case of #166: a part that <c>Concat</c> is opening when the write is cancelled.</summary>
    [Fact]
    public async Task WriteTo_of_a_concat_cancelled_while_its_second_part_opens_returns_once_the_stream_that_part_opened_is_disposed()
    {
        var concat = new ConcatOfAGatedPart();
        using var cancellation = new CancellationTokenSource();

        var write = AtCompletion(concat.Source.WriteTo(new MemoryStream(), cancellation.Token), () => concat.Second.Disposed);
        await concat.SecondOpens.WaitAsync(Guard);
        cancellation.Cancel();
        var completedWhileItOpens = write.IsCompleted;
        concat.LetTheSecondOpen();
        var (result, disposedAtTheResult) = await write.WaitAsync(Guard);

        Assert.False(completedWhileItOpens);
        Assert.True(result.IsFailure);
        Assert.True(disposedAtTheResult);
        Assert.Equal(0, concat.Second.Reads);
    }

    [Fact]
    public async Task A_read_cancelled_while_Using_disposes_its_resource_returns_once_the_disposal_has_finished()
    {
        var disposalStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var finishTheDisposal = new ManualResetEventSlim();
        var resource = new Resource(() =>
        {
            disposalStarted.TrySetResult();
            finishTheDisposal.Wait();
        });
        var source = ByteSource.Using(_ => Task.FromResult(Result.Success(resource)), _ => ByteSource.FromBytes(new byte[ChunkSize]));
        using var cancellation = new CancellationTokenSource();

        // The read runs to its disposal without an asynchronous step: on the test's thread it would block it.
        var read = AtCompletion(Task.Run(() => source.ReadAll(cancellation.Token)), () => resource.Disposed);
        await disposalStarted.Task.WaitAsync(Guard);
        cancellation.Cancel();
        var completedDuringTheDisposal = read.IsCompleted;
        finishTheDisposal.Set();
        var (result, disposedAtTheResult) = await read.WaitAsync(Guard);

        Assert.False(completedDuringTheDisposal);
        Assert.True(result.IsFailure);
        Assert.True(disposedAtTheResult);
    }

    /// <summary>
    /// Reads the chunks of <paramref name="source"/> until <c>MoveNextAsync</c> returns false or throws, and gives
    /// what it threw and whether <paramref name="stream"/> was disposed at that moment, before the enumerator is.
    /// </summary>
    private static async Task<(Exception? Failure, bool Disposed)> AtTheEndOfTheChunks(IByteSource source, RecordingStream stream)
    {
        await using var read = source.Chunks.GetAsyncEnumerator();
        var failure = await Record.ExceptionAsync(async () =>
        {
            while (await read.MoveNextAsync())
            {
            }
        });

        return (failure, stream.Disposed);
    }

    /// <summary>The result of <paramref name="operation"/>, with what <paramref name="state"/> said when that result arrived.</summary>
    private static Task<(T Result, bool State)> AtCompletion<T>(Task<T> operation, Func<bool> state) =>
        operation.ContinueWith(
            completed => (completed.Result, state()),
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
    /// return or makes them fail, whatever their token says unless <paramref name="honoursCancellation"/>.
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
        private int reads;
        private int readsRunning;
        private volatile bool disposed;
        private volatile bool disposedDuringARead;

        public int Reads => Volatile.Read(ref reads);

        public bool Disposed => disposed;

        public bool DisposedDuringARead => disposedDuringARead;

        public Task AReadWaits => aReadWaits.Task;

        public Task TheReadIsCancelled => theReadIsCancelled.Task;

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

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            aWriteWaits.TrySetResult();
            await gate.Task.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The writer of a <c>FromWriter</c> source that writes one chunk and then waits, whatever its token says, until
    /// the test lets it return.
    /// </summary>
    private sealed class GatedWriter
    {
        private readonly TaskCompletionSource mayReturn = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource waits = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource isCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool returned;

        public Task Waits => waits.Task;

        public Task IsCancelled => isCancelled.Task;

        public bool Returned => returned;

        public void LetReturn() => mayReturn.TrySetResult();

        public async Task<Result> WriteAChunkThenWait(Stream destination, CancellationToken cancellationToken)
        {
            await destination.WriteAsync(new byte[ChunkSize], cancellationToken);
            await using var registration = cancellationToken.Register(() => isCancelled.TrySetResult());
            waits.TrySetResult();
            await mayReturn.Task;
            returned = true;
            return Result.Success();
        }
    }

    /// <summary>
    /// <c>Concat</c> of a part in memory and a part whose stream factory, once it is called, waits until the test
    /// lets it open, whatever its token says, and then returns <see cref="Second"/>.
    /// </summary>
    private sealed class ConcatOfAGatedPart
    {
        private readonly TaskCompletionSource secondOpens = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource mayOpen = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcatOfAGatedPart()
        {
            Source = ByteSource.Concat(
                ByteSource.FromBytes(new byte[ChunkSize]),
                ByteSource.FromAsyncStreamFactory(async _ =>
                {
                    secondOpens.SetResult();
                    await mayOpen.Task;
                    return Second;
                }, ChunkSize));
        }

        public IByteSource Source { get; }

        public RecordingStream Second { get; } = new();

        /// <summary>Ends once the stream factory of the second part is called.</summary>
        public Task SecondOpens => secondOpens.Task;

        public void LetTheSecondOpen() => mayOpen.TrySetResult();
    }

    /// <summary>A resource whose disposal runs an action and is then recorded.</summary>
    private sealed class Resource(Action dispose) : IDisposable
    {
        private volatile bool disposed;

        public bool Disposed => disposed;

        public void Dispose()
        {
            dispose();
            disposed = true;
        }
    }
}
