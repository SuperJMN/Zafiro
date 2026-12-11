using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>
/// <c>ToStream()</c>, the synchronous bridge: a stream that reads the source as it is read, also from code that
/// blocks, and releases it when it is disposed.
/// </summary>
public class ToStreamTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Gives_every_byte_read_asynchronously_and_releases_the_source_when_disposed()
    {
        var probe = new Probe(Text);
        var stream = StreamSource(probe).ToStream();
        using var copy = new MemoryStream();

        await stream.CopyToAsync(copy).WaitAsync(Guard);
        var releasedBeforeDisposal = probe.Released;
        await stream.DisposeAsync();

        Assert.Equal(probe.Content, copy.ToArray());
        Assert.Equal((1, 1), (probe.Opened, probe.Released));
        Assert.Equal(1, releasedBeforeDisposal);
    }

    [Fact]
    public void Disposing_it_midway_releases_the_source()
    {
        var probe = new Probe(Text);
        var stream = StreamSource(probe).ToStream();

        stream.ReadExactly(new byte[3]);
        stream.Dispose();

        Assert.Equal((1, 1), (probe.Opened, probe.Released));
    }

    [Fact]
    public async Task Read_with_CopyTo_from_inside_a_stream_factory_of_another_source_completes()
    {
        var probe = new Probe(Text);
        var outer = ByteSource.FromStreamFactory(() =>
        {
            var copy = new MemoryStream();
            using var inner = StreamSource(probe).ToStream();
            inner.CopyTo(copy);
            copy.Position = 0;
            return copy;
        });

        var result = await outer.ReadAll().WaitAsync(Guard);

        Assert.Equal(probe.Content, result.Value);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task Read_with_CopyTo_on_a_thread_with_a_single_threaded_synchronization_context_completes()
    {
        var probe = new Probe(Text);
        using var thread = new SingleThreadedContext();

        var copied = await thread.Run(() =>
        {
            using var copy = new MemoryStream();
            using var stream = AsyncStreamSource(probe).ToStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }).WaitAsync(Guard);

        Assert.Equal(probe.Content, copied);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task Read_and_Dispose_on_a_thread_with_a_single_threaded_synchronization_context_complete_when_the_source_awaits_on_that_context()
    {
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var thread = new SingleThreadedContext();

        var read = await thread.Run(() =>
        {
            var stream = ByteSource.FromChunks(cancellationToken => CapturingChunks(released, cancellationToken)).ToStream();
            var buffer = new byte[2];
            stream.ReadExactly(buffer);
            stream.Dispose();
            return buffer;
        }).WaitAsync(Guard);
        await released.Task.WaitAsync(Guard);

        Assert.Equal([1, 2], read);
    }

    [Fact]
    public async Task WriteTo_awaited_by_blocking_on_a_thread_with_a_single_threaded_synchronization_context_completes()
    {
        var probe = new Probe(Text);
        using var thread = new SingleThreadedContext();

        var copied = await thread.Run(() =>
        {
            using var copy = new MemoryStream();
            var result = AsyncStreamSource(probe).WriteTo(copy).GetAwaiter().GetResult();
            return result.IsSuccess ? copy.ToArray() : [];
        }).WaitAsync(Guard);

        Assert.Equal(probe.Content, copied);
    }

    [Fact]
    public async Task The_token_of_ReadAsync_cancels_the_wait_for_a_chunk()
    {
        var gate = new Gate();
        await using var stream = ByteSource.FromStreamFactory(() => gate).ToStream();
        using var cancellation = new CancellationTokenSource();

        var reading = stream.ReadAsync(new byte[8], cancellation.Token).AsTask();
        await gate.Waiting.WaitAsync(Guard);
        cancellation.Cancel();
        var failure = await Record.ExceptionAsync(() => reading.WaitAsync(Guard));

        Assert.Equal(cancellation.Token, Assert.IsAssignableFrom<OperationCanceledException>(failure).CancellationToken);
        Assert.True(gate.Disposed);
    }

    [Fact]
    public void A_failed_read_throws_again_on_the_next_read_instead_of_ending_the_stream()
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);
        using var stream = StreamSource(probe).ToStream();
        var buffer = new byte[Probe.ChunkSize];

        stream.ReadExactly(buffer);
        var first = Record.Exception(() => stream.Read(buffer));
        var second = Record.Exception(() => stream.Read(buffer));

        Assert.Equal((Probe.Failure, Probe.Failure), (first?.Message, second?.Message));
    }

    /// <summary>
    /// Chunks of one byte from code that awaits without <c>ConfigureAwait(false)</c>, as an application's does, also
    /// while it is released, which it signals.
    /// </summary>
    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> CapturingChunks(TaskCompletionSource released, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        try
        {
            for (byte value = 1; value <= 4; value++)
            {
                await Task.Delay(1, cancellationToken);
                yield return new[] { value };
            }
        }
        finally
        {
            await Task.Delay(1, CancellationToken.None);
            released.TrySetResult();
        }
    }

    private static IByteSource StreamSource(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize);

    /// <summary>
    /// A source whose stream is opened after a wait on a timer and read in packets, so a read resumes on the thread
    /// pool. The factory does not come back to the caller's context, as a library's code must not.
    /// </summary>
    private static IByteSource AsyncStreamSource(Probe probe) => ByteSource.FromAsyncStreamFactory(async _ =>
    {
        await Task.Delay(1).ConfigureAwait(false);
        return await probe.OpenPacketsAsync().ConfigureAwait(false);
    }, chunkSize: Probe.ChunkSize);

    /// <summary>
    /// A thread that runs the work posted to its synchronization context one item at a time, as a UI thread does:
    /// work that blocks it while waiting for something posted to it never completes.
    /// </summary>
    private sealed class SingleThreadedContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> queue = new();
        private readonly Thread thread;

        public SingleThreadedContext()
        {
            thread = new Thread(Loop) { IsBackground = true };
            thread.Start();
        }

        public Task<T> Run<T>(Func<T> work)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(_ =>
            {
                try
                {
                    done.SetResult(work());
                }
                catch (Exception exception)
                {
                    done.SetException(exception);
                }
            }, null);
            return done.Task;
        }

        public override void Post(SendOrPostCallback d, object? state) => queue.Add((d, state));

        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

        public void Dispose() => queue.CompleteAdding();

        private void Loop()
        {
            SetSynchronizationContext(this);
            foreach (var (callback, state) in queue.GetConsumingEnumerable())
            {
                callback(state);
            }
        }
    }
}
