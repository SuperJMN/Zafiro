using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;

namespace Zafiro.DivineBytes.Tests;

public class WriteToFailureTests
{
    private const int ChunkCount = 5;
    private const int ChunkSize = 10;
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public async Task WriteTo_stops_at_the_first_failed_write(int failingWrite)
    {
        var destination = new FailingStream(failingWrite);

        var result = await FiveChunks().WriteTo(destination).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Contains("disk full", result.Error);
        Assert.Equal(failingWrite, destination.WriteCalls);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public async Task WriteToSafe_stops_at_the_first_failed_write(int failingWrite)
    {
        var destination = new FailingStream(failingWrite);

        var result = await FiveChunks().WriteToSafe(destination).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Contains("disk full", result.Error);
        Assert.Equal(failingWrite, destination.WriteCalls);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public async Task WriteToChunked_emits_the_results_up_to_the_first_failure_and_completes(int failingWrite)
    {
        var destination = new FailingStream(failingWrite);

        var results = await FiveChunks().WriteToChunked(destination).ToList().ToTask().WaitAsync(Guard);

        Assert.Equal(failingWrite, results.Count);
        Assert.All(results.SkipLast(1), result => Assert.True(result.IsSuccess));
        Assert.Contains("disk full", results[^1].Error);
    }

    [Fact]
    public async Task WriteToChunkedSafe_emits_the_results_up_to_the_first_failure_and_completes()
    {
        var destination = new FailingStream(failingWrite: 3);

        var results = await FiveChunks().WriteToChunkedSafe(destination).ToList().ToTask().WaitAsync(Guard);

        Assert.Equal(3, results.Count);
        Assert.All(results.SkipLast(1), result => Assert.True(result.IsSuccess));
        Assert.Contains("disk full", results[^1].Error);
    }

    [Fact]
    public async Task A_failed_write_disposes_the_subscription_to_the_source_before_the_task_completes()
    {
        var subscriptionDisposed = false;
        var pendingSource = Observable.Create<byte[]>(observer =>
        {
            observer.OnNext(new byte[ChunkSize]);
            return Disposable.Create(() => subscriptionDisposed = true);
        });
        var destination = new FailingStream(failingWrite: 1);

        var result = await new ByteSource(pendingSource).WriteTo(destination).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.True(subscriptionDisposed);
    }

    [Fact]
    public async Task WriteToChunked_disposes_the_subscription_to_the_source_before_it_emits_the_failure()
    {
        var subscriptionDisposed = false;
        var pendingSource = Observable.Create<byte[]>(observer =>
        {
            observer.OnNext(new byte[ChunkSize]);
            return Disposable.Create(() => subscriptionDisposed = true);
        });
        var destination = new FailingStream(failingWrite: 1);

        var disposedWhenTheFailureArrived = await new ByteSource(pendingSource).WriteToChunked(destination)
            .Select(_ => subscriptionDisposed)
            .ToTask()
            .WaitAsync(Guard);

        Assert.True(disposedWhenTheFailureArrived);
    }

    [Fact]
    public async Task A_source_that_fails_while_subscribing_is_released_before_the_failure_arrives()
    {
        var sourceReleased = false;
        var failingSource = Observable.Create<byte[]>(observer =>
        {
            observer.OnError(new IOException("cannot open"));
            return Disposable.Create(() => sourceReleased = true);
        });
        await using var destination = new MemoryStream();

        var releasedWhenTheFailureArrived = await new ByteSource(failingSource).WriteToChunked(destination)
            .Select(_ => sourceReleased)
            .ToTask()
            .WaitAsync(Guard);

        Assert.True(releasedWhenTheFailureArrived);
    }

    [Fact]
    public async Task A_failing_source_makes_WriteTo_a_stream_return_its_error()
    {
        await using var destination = new MemoryStream();

        var result = await FailingSource().WriteTo(destination).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Contains("boom", result.Error);
    }

    [Fact]
    public async Task A_failing_source_makes_WriteTo_a_path_return_its_error()
    {
        var path = global::System.IO.Path.Combine(global::System.IO.Path.GetTempPath(), Guid.NewGuid() + ".bin");

        try
        {
            var result = await FailingSource().WriteTo(path).WaitAsync(Guard);

            Assert.True(result.IsFailure);
            Assert.Contains("boom", result.Error);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_path_that_cannot_be_opened_makes_WriteTo_a_path_return_a_failure()
    {
        var directory = Directory.CreateTempSubdirectory().FullName;

        try
        {
            var result = await FiveChunks().WriteTo(directory).WaitAsync(Guard);

            Assert.True(result.IsFailure);
        }
        finally
        {
            Directory.Delete(directory);
        }
    }

    [Fact]
    public async Task A_cancelled_token_makes_WriteTo_return_a_failure()
    {
        var source = new ByteSource(Observable.Never<byte[]>());
        await using var destination = new MemoryStream();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var result = await source.WriteTo(destination, cancellationToken: cancellation.Token).WaitAsync(Guard);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public async Task A_token_cancelled_before_the_call_makes_WriteTo_write_nothing()
    {
        var destination = new FailingStream(failingWrite: int.MaxValue);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = await FiveChunks().WriteTo(destination, cancellationToken: cancellation.Token).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Equal(0, destination.WriteCalls);
    }

    private static IByteSource FiveChunks() => ByteSource.FromBytes(new byte[ChunkCount * ChunkSize], ChunkSize);

    private static IByteSource FailingSource() =>
        new ByteSource(Observable.Return(new byte[3]).Concat(Observable.Throw<byte[]>(new IOException("boom"))));

    private sealed class FailingStream(int failingWrite) : Stream
    {
        public int WriteCalls { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            WriteCalls++;
            if (WriteCalls == failingWrite)
            {
                throw new IOException("disk full");
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }
    }
}
