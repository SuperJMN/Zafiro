using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using RxByteSource = Zafiro.DivineBytes.ByteSource;

namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>
/// The edges between a source and Rx, used as an Rx consumer and an Rx producer use them:
/// <see cref="ByteSourceExtensions.ToObservable"/> and the public <see cref="RxByteSource.FromObservable"/>.
/// </summary>
public class RxAdapterTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ToObservable_gives_the_bytes_of_the_source_to_every_subscription()
    {
        var probe = new Probe(Text);
        var observable = StreamSource(probe).ToObservable();

        var first = await observable.ToList().ToTask().WaitAsync(Guard);
        var second = await observable.ToList().ToTask().WaitAsync(Guard);

        Assert.Equal(probe.Content, Reads.Bytes(first));
        Assert.Equal(probe.Content, Reads.Bytes(second));
        Assert.Equal(2, probe.Opened);
        Assert.Equal(2, probe.Released);
    }

    [Fact]
    public async Task FirstAsync_over_ToObservable_of_a_concat_reads_and_opens_only_the_first_part()
    {
        var probe = new Probe(Text);
        var joined = ByteSource.Concat(Part(probe, ..12), Part(probe, 12..));

        var first = await joined.ToObservable().FirstAsync().ToTask().WaitAsync(Guard);

        Assert.Equal(probe.Content[..Probe.ChunkSize], first.ToArray());
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Reads);
    }

    [Fact]
    public async Task FirstAsync_over_ToObservable_merged_with_an_observable_slow_to_subscribe_opens_only_the_first_part()
    {
        var probe = new Probe(Text);
        var joined = ByteSource.Concat(Part(probe, ..12), Part(probe, 12..));
        var slowToSubscribe = Observable.Defer(() =>
        {
            SpinWait.SpinUntil(() => probe.Opened > 0, TimeSpan.FromMilliseconds(100));
            return Observable.Never<ReadOnlyMemory<byte>>();
        });

        var first = await joined.ToObservable().Merge(slowToSubscribe).FirstAsync().ToTask().WaitAsync(Guard);

        Assert.Equal(probe.Content[..Probe.ChunkSize], first.ToArray());
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Reads);
    }

    [Fact]
    public async Task Disposing_a_subscription_to_ToObservable_releases_the_source()
    {
        var gate = new Gate();
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = ByteSource.FromStreamFactory(() => gate).Finally(() => released.TrySetResult());
        var subscription = source.ToObservable().Subscribe(_ => { });
        await gate.Waiting.WaitAsync(Guard);

        subscription.Dispose();
        await released.Task.WaitAsync(Guard);

        Assert.True(gate.Disposed);
    }

    [Fact]
    public async Task A_source_that_fails_ends_ToObservable_in_OnError_once_it_is_released()
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);
        var releasedAtTheError = -1;
        var observable = StreamSource(probe).ToObservable().Do(_ => { }, _ => releasedAtTheError = probe.Released);

        var failure = await Record.ExceptionAsync(() => observable.ToList().ToTask().WaitAsync(Guard));

        Assert.IsType<IOException>(failure);
        Assert.Equal(Probe.Failure, failure.Message);
        Assert.Equal(1, releasedAtTheError);
    }

    [Fact]
    public async Task FromObservable_gives_the_bytes_of_a_cold_observable_to_every_read_with_one_subscription_each()
    {
        var content = new Probe(Text).Content;
        var subscriptions = new Subscriptions(Chunks(content));
        var source = RxByteSource.FromObservable(subscriptions.Observable);

        var first = await Reads.All(source);
        var second = await Reads.All(source);

        Assert.Equal(content, first);
        Assert.Equal(content, second);
        Assert.Equal(2, subscriptions.Subscribed);
        Assert.Equal(2, subscriptions.Disposed);
    }

    [Fact]
    public async Task FromObservable_fails_the_read_with_the_error_of_the_observable_and_disposes_its_subscription()
    {
        var content = new Probe(Text).Content;
        var subscriptions = new Subscriptions(Chunks(content).Take(1).Concat(Observable.Throw<ReadOnlyMemory<byte>>(new IOException("the disk failed"))));
        var source = RxByteSource.FromObservable(subscriptions.Observable);

        var failure = await Reads.Failure(source);

        Assert.IsType<IOException>(failure);
        Assert.Equal("the disk failed", failure.Message);
        Assert.Equal(1, subscriptions.Subscribed);
        Assert.Equal(1, subscriptions.Disposed);
    }

    [Fact]
    public async Task A_read_of_FromObservable_that_stops_early_has_disposed_its_subscription_when_its_await_returns()
    {
        var content = new Probe(Text).Content;
        var subscriptions = new Subscriptions(Chunks(content).Take(1).Concat(Observable.Never<ReadOnlyMemory<byte>>()));
        var source = RxByteSource.FromObservable(subscriptions.Observable);

        var firstChunk = await Reads.FirstChunk(source);

        Assert.Equal(content[..Probe.ChunkSize], firstChunk);
        Assert.Equal(1, subscriptions.Subscribed);
        Assert.Equal(1, subscriptions.Disposed);
    }

    [Fact]
    public async Task A_read_of_FromObservable_cancelled_between_chunks_fails_as_cancelled_and_disposes_its_subscription()
    {
        var subscriptions = new Subscriptions(Chunks(new Probe(Text).Content));
        var source = RxByteSource.FromObservable(subscriptions.Observable);
        using var cancellation = new CancellationTokenSource();

        await using (var read = source.Chunks.GetAsyncEnumerator(cancellation.Token))
        {
            Assert.True(await read.MoveNextAsync().AsTask().WaitAsync(Guard));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.MoveNextAsync().AsTask().WaitAsync(Guard));
        }

        Assert.Equal(1, subscriptions.Subscribed);
        Assert.Equal(1, subscriptions.Disposed);
    }

    [Fact]
    public async Task A_read_through_Rx_and_back_that_stops_early_releases_the_source_after_its_await_returns()
    {
        var probe = new Probe(Text);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = StreamSource(probe).Finally(() => released.TrySetResult());

        var firstChunk = await Reads.FirstChunk(RxByteSource.FromObservable(source.ToObservable()));
        await released.Task.WaitAsync(Guard);

        Assert.Equal(probe.Content[..Probe.ChunkSize], firstChunk);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task FromObservable_holds_what_an_observable_that_never_waits_pushed_only_until_the_read_stops()
    {
        const int pushes = 64;
        var pushed = new List<WeakReference>();
        var disposed = false;
        var observable = Observable.Create<ReadOnlyMemory<byte>>(observer =>
        {
            for (var i = 0; i < pushes; i++)
            {
                var chunk = new byte[1024];
                pushed.Add(new WeakReference(chunk));
                observer.OnNext(chunk);
            }

            return () => disposed = true;
        });

        await Reads.FirstChunk(RxByteSource.FromObservable(observable));
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.True(disposed);
        Assert.Equal(pushes, pushed.Count);
        Assert.DoesNotContain(pushed, chunk => chunk.IsAlive);
    }

    private static IByteSource StreamSource(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize);

    private static IByteSource Part(Probe probe, Range range) => ByteSource.FromStreamFactory(() => probe.OpenStream(range), chunkSize: Probe.ChunkSize);

    /// <summary>The content as a cold observable of chunks of <see cref="Probe.ChunkSize"/> bytes.</summary>
    private static IObservable<ReadOnlyMemory<byte>> Chunks(byte[] content) =>
        content.Chunk(Probe.ChunkSize).Select(chunk => (ReadOnlyMemory<byte>)chunk).ToObservable();

    /// <summary>An observable that counts its subscriptions and their disposals.</summary>
    private sealed class Subscriptions(IObservable<ReadOnlyMemory<byte>> inner)
    {
        private int subscribed;
        private int disposed;

        public int Subscribed => Volatile.Read(ref subscribed);

        public int Disposed => Volatile.Read(ref disposed);

        public IObservable<ReadOnlyMemory<byte>> Observable => global::System.Reactive.Linq.Observable.Create<ReadOnlyMemory<byte>>(observer =>
        {
            Interlocked.Increment(ref subscribed);
            var subscription = inner.Subscribe(observer);
            return Disposable.Create(() =>
            {
                subscription.Dispose();
                Interlocked.Increment(ref disposed);
            });
        });
    }
}
