using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Zafiro.Reactive;

/// <summary>
/// Carries, from a subscription that is being disposed to the code that disposes it, the releases that the
/// disposal leaves pending. <see cref="IDisposable.Dispose"/> cannot say that a release is still to come, and the
/// operators between a resource and its consumer wrap the subscription, so the datum travels through the thread
/// that disposes: Rx operators dispose their sources on the thread that disposes them.
/// </summary>
/// <remarks>
/// A disposal made outside <see cref="Of"/> adds nothing, so its releases are not waited for: one that an operator
/// moves to another thread (<c>SubscribeOn</c>), and one that an operator makes itself before it signals its own
/// error, as Rx's <c>Timeout</c> does. A pipeline that has to wait signals such an error with <c>TakeUntil</c>,
/// which hands it downstream first.
/// Nor is a subscription that another thread is making at that moment and that its operator does not hold yet,
/// such as the next part of a <c>Concat</c>, which is subscribed on the thread that completed the part before:
/// the operator disposes it when it receives it, on that thread and outside <see cref="Of"/>.
/// </remarks>
internal static class PendingRelease
{
    [ThreadStatic] private static List<Task>? collected;

    /// <summary>
    /// Called inside <see cref="IDisposable.Dispose"/> by a subscription that releases what it holds later, with
    /// the task that ends, never faulted, when it has released it.
    /// </summary>
    public static void Add(Task release)
    {
        if (!release.IsCompleted)
        {
            collected?.Add(release);
        }
    }

    /// <summary>
    /// Disposes <paramref name="subscription"/> and returns a task that ends when everything it left pending is
    /// released: a completed task when it left nothing.
    /// </summary>
    public static Task Of(IDisposable subscription)
    {
        var outer = collected;
        var pending = new List<Task>();
        collected = pending;
        try
        {
            subscription.Dispose();
        }
        finally
        {
            collected = outer;
        }

        return pending.Count == 0 ? Task.CompletedTask : Task.WhenAll(pending);
    }
}
