using System;
using System.Collections.Generic;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using CSharpFunctionalExtensions;

namespace Zafiro.Settings;

public sealed class JsonSettings<T> : ISettings<T>, IDisposable
{
    private readonly string path;
    private readonly ISettingsStore store;
    private readonly Func<T> createDefault;
    private readonly IEqualityComparer<T> comparer;
    private readonly ReplaySubject<T> changes = new(1);
    private readonly object gate = new();

    private Maybe<T> current = Maybe<T>.None;
    private bool disposed;

    public JsonSettings(string path, ISettingsStore store, Func<T> createDefault, IEqualityComparer<T>? equalityComparer = null)
    {
        this.path = path;
        this.store = store;
        this.createDefault = createDefault;
        comparer = equalityComparer ?? EqualityComparer<T>.Default;
    }

    public Result Update(Func<T, T> mutate)
    {
        if (mutate == null)
        {
            return Result.Failure("Mutate delegate cannot be null.");
        }

        while (true)
        {
            var snapshotResult = Snapshot().Map(snapshot => snapshot.Value);
            if (snapshotResult.IsFailure)
            {
                return Result.Failure(snapshotResult.Error);
            }

            var snapshot = snapshotResult.Value;
            T toPublish;

            lock (gate)
            {
                if (disposed)
                {
                    return Result.Failure("Settings disposed.");
                }

                if (!current.HasValue || !comparer.Equals(current.Value, snapshot))
                {
                    continue;
                }

                T next;

                try
                {
                    next = mutate(snapshot);
                }
                catch (Exception ex)
                {
                    return Result.Failure($"Update mutate error: {ex.Message}");
                }

                var save = store.Save(path, next);
                if (save.IsFailure)
                {
                    return save;
                }

                current = next;
                toPublish = next;
            }

            Publish(toPublish);
            return Result.Success();
        }
    }

    public Result<T> Get()
    {
        return Snapshot().Map(snapshot =>
        {
            if (snapshot.Loaded)
            {
                Publish(snapshot.Value);
            }

            return snapshot.Value;
        });
    }

    public Result Reload()
    {
        T toPublish;

        lock (gate)
        {
            if (disposed)
            {
                return Result.Failure("Settings disposed.");
            }

            var load = store.Load(path, createDefault);
            if (load.IsFailure)
            {
                return load;
            }

            current = load.Value;
            toPublish = load.Value;
        }

        Publish(toPublish);
        return Result.Success();
    }

    public IObservable<T> Changes => changes.AsObservable().DistinctUntilChanged(comparer);

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        changes.OnCompleted();
        changes.Dispose();
    }

    // Every load runs under the lock, as every save does, so that concurrent first loads do not race to create
    // the file with its default value.
    private Result<(T Value, bool Loaded)> Snapshot()
    {
        lock (gate)
        {
            if (disposed)
            {
                return Result.Failure<(T, bool)>("Settings disposed.");
            }

            if (current.HasValue)
            {
                return Result.Success((current.Value, false));
            }

            var load = store.Load(path, createDefault);
            if (load.IsFailure)
            {
                return Result.Failure<(T, bool)>(load.Error);
            }

            current = load.Value;
            return Result.Success((load.Value, true));
        }
    }

    private void Publish(T value)
    {
        try
        {
            changes.OnNext(value);
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
