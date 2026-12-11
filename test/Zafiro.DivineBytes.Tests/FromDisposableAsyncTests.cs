using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Tests;

/// <summary>
/// <see cref="ByteSource.FromDisposableAsync{T}(Func{Task{Result{T}}}, Func{T, IByteSource}, Maybe{long})"/> and its
/// overloads dispose the resource each subscription creates exactly once, whatever happens to that subscription.
/// </summary>
public class FromDisposableAsyncTests
{
    private const int ChunkSize = 4;
    private const string FactoryFailure = "the factory failed";
    private const string TransformFailure = "the transform failed";
    private static readonly byte[] Data = Enumerable.Range(0, 4 * ChunkSize).Select(i => (byte)i).ToArray();
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    public static TheoryData<Overload> Overloads => new(
        new Overload("with a byte source factory", (create, content) => ByteSource.FromDisposableAsync(create, content)),
        new Overload("with a transform", (create, content) => ByteSource.FromDisposableAsync(create, resource => Result.Success(content(resource)))),
        new Overload("with an asynchronous transform", (create, content) => ByteSource.FromDisposableAsync(create, async resource =>
        {
            await Task.Yield();
            return Result.Success(content(resource));
        })));

    public static TheoryData<FailingOverload> OverloadsWhoseTransformFails => new(
        new FailingOverload("with a transform", create => ByteSource.FromDisposableAsync(create, _ => Result.Failure<IByteSource>(TransformFailure))),
        new FailingOverload("with an asynchronous transform", create => ByteSource.FromDisposableAsync(create, async _ =>
        {
            await Task.Yield();
            return Result.Failure<IByteSource>(TransformFailure);
        })));

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task A_complete_read_disposes_the_resource_once(Overload overload)
    {
        var ledger = new Ledger();
        var source = overload.Build(ledger.CreateNow, Content);

        var read = await source.ReadAll().WaitAsync(Guard);

        Assert.Equal(Data, read.Value);
        Assert.Equal(1, ledger.Created);
        Assert.Equal(1, ledger.Disposals);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task A_function_that_throws_while_building_the_content_fails_the_read_and_disposes_the_resource_once(Overload overload)
    {
        var ledger = new Ledger();
        var source = overload.Build(ledger.CreateNow, _ => throw new InvalidOperationException(TransformFailure));

        var read = await source.ReadAll().WaitAsync(Guard);

        Assert.True(read.IsFailure);
        Assert.Contains(TransformFailure, read.Error);
        Assert.Equal(1, ledger.Created);
        Assert.Equal(1, ledger.Disposals);
    }

    [Theory]
    [MemberData(nameof(OverloadsWhoseTransformFails))]
    public async Task A_transform_that_returns_a_failure_fails_the_read_with_its_message_and_disposes_the_resource_once(FailingOverload overload)
    {
        var ledger = new Ledger();
        var source = overload.Build(ledger.CreateNow);

        var read = await source.ReadAll().WaitAsync(Guard);

        Assert.Equal(TransformFailure, read.Error);
        Assert.Equal(1, ledger.Created);
        Assert.Equal(1, ledger.Disposals);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task A_resource_factory_that_returns_a_failure_fails_the_read_with_its_message(Overload overload)
    {
        var source = overload.Build(() => Task.FromResult(Result.Failure<Resource>(FactoryFailure)), Content);

        var read = await source.ReadAll().WaitAsync(Guard);

        Assert.Equal(FactoryFailure, read.Error);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task A_resource_factory_that_throws_fails_the_read(Overload overload)
    {
        var source = overload.Build(() => throw new InvalidOperationException(FactoryFailure), Content);

        var read = await source.ReadAll().WaitAsync(Guard);

        Assert.True(read.IsFailure);
        Assert.Contains(FactoryFailure, read.Error);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task A_content_that_fails_midway_disposes_the_resource_once(Overload overload)
    {
        var ledger = new Ledger();
        var source = overload.Build(ledger.CreateNow, _ => ByteSource.FromStreamFactory(() => new FailingStream(Data), ChunkSize));

        var read = await source.ReadAll().WaitAsync(Guard);

        Assert.True(read.IsFailure);
        Assert.Contains(FailingStream.Failure, read.Error);
        Assert.Equal(1, ledger.Created);
        Assert.Equal(1, ledger.Disposals);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Unsubscribing_after_the_first_chunk_disposes_the_resource_once(Overload overload)
    {
        var ledger = new Ledger();
        var source = overload.Build(ledger.CreateNow, Content);

        var firstChunk = await source.Bytes.FirstAsync().ToTask().WaitAsync(Guard);
        await ledger.EveryResourceDisposed.WaitAsync(Guard);

        Assert.Equal(Data[..ChunkSize], firstChunk);
        Assert.Equal(1, ledger.Created);
        Assert.Equal(1, ledger.Disposals);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Unsubscribing_while_the_resource_factory_runs_disposes_the_resource_once_it_is_created(Overload overload)
    {
        var ledger = new Ledger();
        var source = overload.Build(ledger.CreateWhenOpened, Content);

        source.Bytes.Subscribe(_ => { }, _ => { }).Dispose();
        ledger.Open();
        await ledger.ResourceCreated.WaitAsync(Guard);
        await ledger.EveryResourceDisposed.WaitAsync(Guard);

        Assert.Equal(1, ledger.Created);
        Assert.Equal(1, ledger.Disposals);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task A_read_cancelled_while_the_resource_factory_runs_fails_once_the_resource_it_creates_is_disposed(Overload overload)
    {
        var ledger = new Ledger();
        var source = overload.Build(ledger.CreateWhenOpened, Content);
        using var cancellation = new CancellationTokenSource();

        var read = source.ReadAll(cancellation.Token);
        var disposalsWhenTheResultArrives = read.ContinueWith(_ => ledger.Disposals, TaskContinuationOptions.ExecuteSynchronously);
        cancellation.Cancel();
        ledger.Open();

        Assert.True((await read.WaitAsync(Guard)).IsFailure);
        Assert.Equal(1, await disposalsWhenTheResultArrives);
        Assert.Equal(1, ledger.Created);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task A_read_cancelled_while_the_resource_is_being_disposed_fails_once_the_disposal_has_finished(Overload overload)
    {
        var disposalStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposalFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var finishTheDisposal = new ManualResetEventSlim();
        var resource = new Resource(() =>
        {
            disposalStarted.TrySetResult();
            finishTheDisposal.Wait();
            disposalFinished.TrySetResult();
        });
        var source = overload.Build(() => Task.FromResult(Result.Success(resource)), Content);
        using var cancellation = new CancellationTokenSource();

        var read = source.ReadAll(cancellation.Token);
        var finishedWhenTheResultArrives = read.ContinueWith(_ => disposalFinished.Task.IsCompleted, TaskContinuationOptions.ExecuteSynchronously);
        await disposalStarted.Task.WaitAsync(Guard);
        cancellation.Cancel();
        finishTheDisposal.Set();

        Assert.True((await read.WaitAsync(Guard)).IsFailure);
        Assert.True(await finishedWhenTheResultArrives);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Creating_the_source_creates_no_resource_and_two_reads_create_and_dispose_two(Overload overload)
    {
        var ledger = new Ledger();
        var source = overload.Build(ledger.CreateNow, Content);
        var createdBeforeReading = ledger.Created;

        var first = await source.ReadAll().WaitAsync(Guard);
        var second = await source.ReadAll().WaitAsync(Guard);

        Assert.Equal(0, createdBeforeReading);
        Assert.Equal(Data, first.Value);
        Assert.Equal(Data, second.Value);
        Assert.Equal(2, ledger.Created);
        Assert.Equal(2, ledger.Disposals);
    }

    private static IByteSource Content(Resource resource) => ByteSource.FromStreamFactory(() => new MemoryStream(Data), ChunkSize);

    /// <summary>One of the overloads of <c>FromDisposableAsync</c>, given a resource factory and the content of a resource.</summary>
    public sealed record Overload(string Name, Func<Func<Task<Result<Resource>>>, Func<Resource, IByteSource>, IByteSource> Build)
    {
        public override string ToString() => Name;
    }

    /// <summary>An overload of <c>FromDisposableAsync</c> whose transform returns a failure.</summary>
    public sealed record FailingOverload(string Name, Func<Func<Task<Result<Resource>>>, IByteSource> Build)
    {
        public override string ToString() => Name;
    }

    /// <summary>Creates the resources of a source and counts their creations and disposals.</summary>
    public sealed class Ledger
    {
        private readonly object gate = new();
        private readonly List<Task> resources = [];
        private readonly TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource created = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int disposalCount;

        public int Created
        {
            get
            {
                lock (gate)
                {
                    return resources.Count;
                }
            }
        }

        public int Disposals => Volatile.Read(ref disposalCount);

        public Task ResourceCreated => created.Task;

        public Task EveryResourceDisposed
        {
            get
            {
                lock (gate)
                {
                    return Task.WhenAll(resources);
                }
            }
        }

        public Task<Result<Resource>> CreateNow() => Task.FromResult(Result.Success(Create()));

        /// <summary>A resource factory that creates its resource once <see cref="Open"/> is called.</summary>
        public async Task<Result<Resource>> CreateWhenOpened()
        {
            await opened.Task;
            return Result.Success(Create());
        }

        public void Open() => opened.SetResult();

        private Resource Create()
        {
            var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (gate)
            {
                resources.Add(disposed.Task);
            }

            created.TrySetResult();

            // Counted before the task ends: a disposal can come from another thread than the one that waits for it.
            return new Resource(() =>
            {
                Interlocked.Increment(ref disposalCount);
                disposed.TrySetResult();
            });
        }
    }

    /// <summary>A disposable that records every disposal, also a second one.</summary>
    public sealed class Resource(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private sealed class FailingStream(byte[] content) : MemoryStream(content, writable: false)
    {
        public const string Failure = "the content failed";

        private int reads;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            reads++;
            return reads > 1
                ? ValueTask.FromException<int>(new IOException(Failure))
                : base.ReadAsync(buffer, cancellationToken);
        }
    }
}
