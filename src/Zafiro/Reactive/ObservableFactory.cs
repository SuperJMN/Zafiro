using System;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;

namespace Zafiro.Reactive;

public static class ObservableFactory
{
    /// <summary>
    /// Creates an observable that, for each subscription, creates a resource with <paramref name="resourceFactoryAsync"/>,
    /// emits what <paramref name="observableFactory"/> builds from it and disposes it exactly once.
    /// </summary>
    /// <remarks>
    /// Creating the observable calls nothing; each subscription calls <paramref name="resourceFactoryAsync"/> once.
    /// The resource is disposed whatever happens to the subscription: when the observable built from it completes or
    /// fails, it is disposed after that observable's subscription is released and before the completion or the error
    /// is delivered; when <paramref name="observableFactory"/> throws, before its error is delivered; when the
    /// subscription is disposed, once what the observable built from it left pending is released, or, if the
    /// factory is still running, once the factory produces it. A factory that fails after the subscription was
    /// disposed has no one to tell: its error is dropped. A disposal that leaves the resource to be disposed later lets
    /// the code that disposes the subscription wait for it, as the release timing of <c>IByteSource</c> needs.
    /// </remarks>
    public static IObservable<TSource> UsingAsync<TSource, TResource>(
        Func<Task<TResource>> resourceFactoryAsync,
        Func<TResource, IObservable<TSource>> observableFactory)
        where TResource : IDisposable
    {
        return UsingAsync(_ => resourceFactoryAsync(), observableFactory);
    }

    /// <summary>
    /// Creates an observable that, for each subscription, creates a resource with <paramref name="resourceFactoryAsync"/>,
    /// emits what <paramref name="observableFactory"/> builds from it and disposes it exactly once. The token the
    /// factory is given is cancelled when the subscription is disposed.
    /// </summary>
    /// <remarks>
    /// The resource is owned as <see cref="UsingAsync{TSource,TResource}(Func{Task{TResource}}, Func{TResource, IObservable{TSource}})"/>
    /// says. A factory that stops when its token is cancelled fails after the subscription was disposed, so its
    /// error is dropped; one that produces its resource anyway has it disposed once it arrives.
    /// </remarks>
    public static IObservable<TSource> UsingAsync<TSource, TResource>(
        Func<CancellationToken, Task<TResource>> resourceFactoryAsync,
        Func<TResource, IObservable<TSource>> observableFactory)
        where TResource : IDisposable
    {
        return Observable.Create<TSource>(observer =>
        {
            var subscription = new ResourceSubscription<TSource, TResource>(observer);
            subscription.Run(resourceFactoryAsync, observableFactory);
            return subscription;
        });
    }

    /// <summary>
    /// Creates an observable that, for each subscription, creates a resource with <paramref name="resourceFactoryAsync"/>
    /// and emits what <paramref name="observableFactory"/> builds from it, or a failure with the error of the factory.
    /// </summary>
    /// <remarks>
    /// The resource is owned as <see cref="UsingAsync{TSource,TResource}(Func{Task{TResource}}, Func{TResource, IObservable{TSource}})"/> says.
    /// </remarks>
    public static IObservable<Result<TSource>> UsingAsync<TSource, TResource>(
        Func<Task<Result<TResource>>> resourceFactoryAsync,
        Func<TResource, IObservable<Result<TSource>>> observableFactory)
        where TResource : IDisposable
    {
        return UsingAsync(
            async () => new Acquisition<TResource>(await resourceFactoryAsync().ConfigureAwait(false)),
            acquisition => acquisition.Resource.IsSuccess
                ? observableFactory(acquisition.Resource.Value)
                : Observable.Return(Result.Failure<TSource>(acquisition.Resource.Error)));
    }

    /// <summary>The outcome of a resource factory that can fail: disposing it disposes the resource, if there is one.</summary>
    private sealed class Acquisition<TResource>(Result<TResource> resource) : IDisposable where TResource : IDisposable
    {
        public Result<TResource> Resource => resource;

        public void Dispose()
        {
            if (resource.IsSuccess)
            {
                resource.Value.Dispose();
            }
        }
    }

    /// <summary>
    /// One subscription of <see cref="UsingAsync{TSource,TResource}(Func{Task{TResource}}, Func{TResource, IObservable{TSource}})"/>:
    /// it owns the resource from the call of the factory until the resource is disposed.
    /// </summary>
    /// <remarks>
    /// Exactly one of three ends releases the resource: <see cref="Run"/>, while it holds the work (until the
    /// content is subscribed), the end of the content, or <see cref="Dispose"/>, once the content is subscribed.
    /// </remarks>
    private sealed class ResourceSubscription<TSource, TResource> : IDisposable where TResource : IDisposable
    {
        private readonly IObserver<TSource> observer;
        private readonly object gate = new();
        private readonly SingleAssignmentDisposable content = new();
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Not disposed: without a timer or a linked token, a source of tokens holds nothing to release.
        private readonly CancellationTokenSource unsubscription = new();
        private Maybe<TResource> resource;
        private bool starting = true;
        private bool disposed;
        private bool ended;

        public ResourceSubscription(IObserver<TSource> observer)
        {
            this.observer = observer;
        }

        // async void: the subscription is the root of the factory's work, as a source of Rx that runs on a scheduler.
        public async void Run(Func<CancellationToken, Task<TResource>> resourceFactoryAsync, Func<TResource, IObservable<TSource>> observableFactory)
        {
            IObservable<TSource> source;

            try
            {
                var created = await resourceFactoryAsync(unsubscription.Token).ConfigureAwait(false);
                bool unsubscribed;

                lock (gate)
                {
                    resource = created;
                    unsubscribed = disposed;
                }

                if (unsubscribed)
                {
                    End(null);
                    return;
                }

                source = observableFactory(created);
            }
            catch (Exception error)
            {
                End(error);
                return;
            }

            content.Disposable = source.Subscribe(observer.OnNext, End, () => End(null));

            bool release;

            lock (gate)
            {
                starting = false;

                // Disposed while the content was being subscribed: that disposal left the release to this method.
                release = disposed && !ended;
                ended |= release;
            }

            if (release)
            {
                Release(PendingRelease.Of(content), null, signal: false);
            }
        }

        public void Dispose()
        {
            bool release;

            lock (gate)
            {
                if (disposed)
                {
                    return;
                }

                disposed = true;

                // Run releases the resource while it holds the work, and the end of the content once it has ended.
                release = !ended && !starting;
                ended |= release;
            }

            if (release)
            {
                Release(PendingRelease.Of(content), null, signal: false);
            }

            // Whoever releases the resource may not have finished yet: the code that disposes waits for it.
            PendingRelease.Add(released.Task);

            // Stops a factory that is still running; a resource it produces anyway is released when it arrives.
            // Last, because a registration that throws makes Cancel throw, after the release is under way.
            unsubscription.Cancel();
        }

        /// <summary>The content ended, or the work of <see cref="Run"/> did: releases the resource and signals the end if there is still a subscriber.</summary>
        private void End(Exception? error)
        {
            bool signal;

            lock (gate)
            {
                // A disposal after the content was subscribed releases the resource itself.
                if (ended || (disposed && !starting))
                {
                    return;
                }

                ended = true;
                signal = !disposed;
            }

            Release(PendingRelease.Of(content), error, signal);
        }

        private void Release(Task contentReleased, Exception? error, bool signal)
        {
            if (contentReleased.IsCompleted)
            {
                DisposeResource();
            }
            else
            {
                contentReleased.ContinueWith(_ => DisposeResource(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }

            void DisposeResource()
            {
                try
                {
                    resource.Execute(owned => owned.Dispose());
                }
                catch (Exception disposal)
                {
                    // Without a subscriber, there is no one to tell.
                    error ??= disposal;
                }
                finally
                {
                    released.TrySetResult();
                }

                if (!signal)
                {
                    return;
                }

                if (error is null)
                {
                    observer.OnCompleted();
                }
                else
                {
                    observer.OnError(error);
                }
            }
        }
    }
}
