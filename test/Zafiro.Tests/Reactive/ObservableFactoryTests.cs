using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Zafiro.Reactive;

namespace Zafiro.Tests.Reactive;

public class ObservableFactoryTests
{
    private const string Failure = "the factory failed";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    [Fact]
    public void Creating_the_observable_calls_no_factory()
    {
        var calls = 0;

        ObservableFactory.UsingAsync(() =>
        {
            calls++;
            return Task.FromResult(new Resource());
        }, _ => Observable.Return(1));

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task The_resource_is_disposed_before_the_completion_arrives()
    {
        var resource = new Resource();
        var disposalsAtCompletion = new TaskCompletionSource<int>();

        using var subscription = ObservableFactory.UsingAsync(() => Task.FromResult(resource), _ => Observable.Return(1))
            .Subscribe(_ => { }, () => disposalsAtCompletion.SetResult(resource.Disposals));

        Assert.Equal(1, await disposalsAtCompletion.Task.WaitAsync(Guard));
    }

    [Fact]
    public async Task The_resource_is_disposed_before_the_error_of_a_throwing_observable_factory_arrives()
    {
        var resource = new Resource();
        var theError = new TaskCompletionSource<(string Message, int Disposals)>();

        using var subscription = ObservableFactory.UsingAsync<int, Resource>(() => Task.FromResult(resource), _ => throw new InvalidOperationException(Failure))
            .Subscribe(_ => { }, error => theError.SetResult((error.Message, resource.Disposals)));

        Assert.Equal((Failure, 1), await theError.Task.WaitAsync(Guard));
    }

    [Fact]
    public async Task A_resource_that_arrives_after_the_unsubscription_is_disposed_once_and_reaches_no_one()
    {
        var resource = new Resource();
        var factory = new TaskCompletionSource<Resource>(TaskCreationOptions.RunContinuationsAsynchronously);
        var contentBuilt = false;

        ObservableFactory.UsingAsync(() => factory.Task, _ =>
            {
                contentBuilt = true;
                return Observable.Return(1);
            })
            .Subscribe(_ => { }, _ => { })
            .Dispose();
        factory.SetResult(resource);
        await resource.Disposed.WaitAsync(Guard);

        Assert.Equal(1, resource.Disposals);
        Assert.False(contentBuilt);
    }

    [Fact]
    public async Task Unsubscribing_while_the_factory_runs_cancels_its_token()
    {
        var tokenCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var produce = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        ObservableFactory.UsingAsync(async cancellationToken =>
            {
                cancellationToken.Register(() => tokenCancelled.SetResult());
                await produce.Task;
                return new Resource();
            }, _ => Observable.Return(1))
            .Subscribe(_ => { }, _ => { })
            .Dispose();

        await tokenCancelled.Task.WaitAsync(Guard);
    }

    [Fact]
    public async Task A_registration_on_the_token_that_throws_does_not_keep_the_unsubscription_from_disposing_the_resource()
    {
        var resource = new Resource();
        var subscription = ObservableFactory.UsingAsync(cancellationToken =>
            {
                cancellationToken.Register(() => throw new InvalidOperationException(Failure));
                return Task.FromResult(resource);
            }, _ => Observable.Never<int>())
            .Subscribe(_ => { }, _ => { });

        // What Dispose does with the registration's exception is not the subject: the disposal of the resource is.
        Record.Exception(subscription.Dispose);
        await resource.Disposed.WaitAsync(Guard);
        Assert.Equal(1, resource.Disposals);
    }

    [Fact]
    public async Task The_token_of_the_factory_is_not_cancelled_while_the_subscription_lives()
    {
        var tokenWhenProducing = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var emitted = await ObservableFactory.UsingAsync(async cancellationToken =>
            {
                await Task.Yield();
                tokenWhenProducing.SetResult(cancellationToken.IsCancellationRequested);
                return new Resource();
            }, _ => Observable.Return(1))
            .ToList().ToTask().WaitAsync(Guard);

        Assert.Equal([1], emitted);
        Assert.False(await tokenWhenProducing.Task);
    }

    [Fact]
    public async Task On_unsubscription_the_resource_is_disposed_after_the_content_releases_what_it_left_pending()
    {
        var events = new List<string>();
        var stream = new WaitingStream(() => events.Add("stream"));
        var resource = new Resource(() => events.Add("resource"));

        var subscription = ObservableFactory.UsingAsync(() => Task.FromResult(resource), _ => stream.ToObservable(4)).Subscribe(_ => { }, _ => { });
        await stream.AReadWaits.WaitAsync(Guard);
        subscription.Dispose();
        var disposalsWhileTheReadWaits = resource.Disposals;
        stream.LetTheReadReturn();
        await resource.Disposed.WaitAsync(Guard);

        Assert.Equal(0, disposalsWhileTheReadWaits);
        Assert.Equal(["stream", "resource"], events);
    }

    [Fact]
    public async Task The_result_overload_emits_the_failure_of_the_factory()
    {
        var emitted = await ObservableFactory.UsingAsync(() => Task.FromResult(Result.Failure<Resource>(Failure)), _ => Observable.Return(Result.Success(1)))
            .ToList().ToTask().WaitAsync(Guard);

        Assert.Equal([Failure], emitted.Select(result => result.Error));
    }

    [Fact]
    public async Task The_result_overload_emits_the_content_and_disposes_the_resource_once()
    {
        var resource = new Resource();

        var emitted = await ObservableFactory.UsingAsync(() => Task.FromResult(Result.Success(resource)), _ => Observable.Return(Result.Success(1)))
            .ToList().ToTask().WaitAsync(Guard);

        Assert.Equal([1], emitted.Select(result => result.Value));
        Assert.Equal(1, resource.Disposals);
    }

    private sealed class Resource(Action? onDispose = null) : IDisposable
    {
        private readonly TaskCompletionSource disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int disposals;

        public int Disposals => Volatile.Read(ref disposals);

        public Task Disposed => disposed.Task;

        public void Dispose()
        {
            onDispose?.Invoke();
            Interlocked.Increment(ref disposals);
            disposed.TrySetResult();
        }
    }

    /// <summary>A stream whose read waits until it is let return, whatever its cancellation token says.</summary>
    private sealed class WaitingStream(Action onDispose) : MemoryStream([1, 2, 3, 4, 5, 6, 7, 8], writable: false)
    {
        private readonly TaskCompletionSource readWaits = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource readReturns = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task AReadWaits => readWaits.Task;

        public void LetTheReadReturn() => readReturns.SetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            readWaits.TrySetResult();
            await readReturns.Task;
            return 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                onDispose();
            }

            base.Dispose(disposing);
        }
    }
}
