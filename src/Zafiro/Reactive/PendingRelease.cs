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
/// A disposal that an operator moves to another thread (<c>SubscribeOn</c>) adds nothing: its releases are not
/// waited for, as with any subscription disposed outside <see cref="Of"/>.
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
