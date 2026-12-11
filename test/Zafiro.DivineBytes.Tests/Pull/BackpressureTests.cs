namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>
/// How far the source runs ahead of a consumer that does not keep up: line 7 of the done condition of #176. A
/// 256 MiB source in 1 MiB chunks counts the bytes it hands out; the consumer is a destination whose writes wait on
/// a gate, or a reader of <c>ToStream()</c> that stops.
/// </summary>
public class BackpressureTests
{
    private const int MiB = 1024 * 1024;
    private const long Size = 256L * MiB;
    private const long Bound = 16L * MiB;
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(60);

    /// <summary>How long a source that does not wait for its consumer is given to run ahead before the counters are read.</summary>
    private static readonly TimeSpan RunAhead = TimeSpan.FromMilliseconds(200);

    [Fact]
    public async Task WriteTo_reads_no_further_than_the_bound_ahead_of_a_destination_that_waits_and_then_writes_every_byte_in_order()
    {
        var content = new Synthetic(Size);
        var destination = new GatedDestination();

        var writing = await OnThePool(() => content.Source.WriteTo(destination));
        await destination.Waiting.WaitAsync(Guard);
        await Task.Delay(RunAhead);
        var ahead = content.HandedOut - destination.Written;
        destination.Open();
        var result = await writing.WaitAsync(Guard);

        Assert.InRange(ahead, 0, Bound);
        Assert.True(result.IsSuccess);
        Assert.Equal(Size, destination.Written);
        Assert.Equal(0, destination.OutOfOrder);
    }

    [Fact]
    public async Task ToStream_reads_no_further_than_the_bound_ahead_of_a_reader_that_stops_and_releases_the_source_when_disposed()
    {
        var content = new Synthetic(Size);
        var stream = content.Source.ToStream();
        var buffer = new byte[64 * 1024];

        await stream.ReadExactlyAsync(buffer).AsTask().WaitAsync(Guard);
        await Task.Delay(RunAhead);
        var handedOut = content.HandedOut;
        await stream.DisposeAsync();

        Assert.InRange(handedOut, buffer.Length, Bound);
        Assert.True(content.Disposed);
    }

    [Fact]
    public async Task WriteTo_returns_its_task_while_the_destination_waits()
    {
        var bytes = new byte[64 * MiB];
        var destination = new GatedDestination();

        var writing = await OnThePool(() => ByteSource.FromBytes(bytes).WriteTo(destination));
        var returnedWhileWaiting = !writing.IsCompleted;
        destination.Open();
        var result = await writing.WaitAsync(Guard);

        Assert.True(returnedWhileWaiting);
        Assert.True(result.IsSuccess);
        Assert.Equal(bytes.Length, destination.Written);
    }

    /// <summary>The task a call returns, made on the thread pool and within the guard, so a call that blocks fails instead of hanging.</summary>
    private static Task<Task<T>> OnThePool<T>(Func<Task<T>> call) =>
        Task.Factory.StartNew(call, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default).WaitAsync(Guard);

    /// <summary>The bytes of the synthetic content: position <c>p</c> holds <c>p % 251</c>.</summary>
    private static ReadOnlySpan<byte> Expected(long position, int count) => Pattern.AsSpan((int)(position % 251), count);

    private static readonly byte[] Pattern = Enumerable.Range(0, MiB + 251).Select(i => (byte)(i % 251)).ToArray();

    /// <summary>A source over a stream of <c>size</c> synthetic bytes, read in 1 MiB chunks, that counts what it hands out.</summary>
    private sealed class Synthetic(long size)
    {
        private long handedOut;
        private int disposed;

        public IByteSource Source => ByteSource.FromStreamFactory(() => new Content(this, size), chunkSize: MiB);

        public long HandedOut => Interlocked.Read(ref handedOut);

        public bool Disposed => Volatile.Read(ref disposed) == 1;

        private sealed class Content(Synthetic owner, long size) : Stream
        {
            private long position;

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => false;

            public override long Length => throw new NotSupportedException();

            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

            public override int Read(Span<byte> buffer)
            {
                var count = (int)Math.Min(Math.Min(buffer.Length, MiB), size - position);
                Expected(position, count).CopyTo(buffer);
                position += count;
                Interlocked.Add(ref owner.handedOut, count);
                return count;
            }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));

            public override void Flush()
            {
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                Volatile.Write(ref owner.disposed, 1);
                base.Dispose(disposing);
            }
        }
    }

    /// <summary>A destination whose writes wait until it is opened, and that checks the bytes it is given against the synthetic content.</summary>
    private sealed class GatedDestination : Stream
    {
        private readonly TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long written;

        /// <summary>Completes once a write waits on the gate.</summary>
        public Task Waiting => waiting.Task;

        public long Written => Interlocked.Read(ref written);

        /// <summary>The writes whose bytes were not the next ones of the synthetic content.</summary>
        public int OutOfOrder { get; private set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public void Open() => gate.TrySetResult();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            waiting.TrySetResult();
            await gate.Task.WaitAsync(cancellationToken);
            if (!buffer.Span.SequenceEqual(Expected(Written, buffer.Length)))
            {
                OutOfOrder++;
            }

            Interlocked.Add(ref written, buffer.Length);
        }

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("The destination is written asynchronously.");

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
