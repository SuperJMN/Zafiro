using System.Collections.Concurrent;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Tests;

/// <summary>
/// What <see cref="ByteSource.FromAsyncStreamFactory(Func{Task{Stream}}, int)"/> does with a factory that is still
/// running when its subscription is disposed. <see cref="ByteSourceContractTests"/> holds the release of the stream
/// such a factory produces.
/// </summary>
public class FromAsyncStreamFactoryTests
{
    private const int ChunkSize = 4;
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    public static TheoryData<Overload> Overloads => new(
        new Overload("without a length", factory => ByteSource.FromAsyncStreamFactory(factory, ChunkSize)),
        new Overload("with a length", factory => ByteSource.FromAsyncStreamFactory(factory, Maybe.From(8L), ChunkSize)));

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task A_factory_that_fails_after_the_unsubscription_raises_no_unobserved_exception(Overload overload)
    {
        var failure = $"the factory failed ({Guid.NewGuid()})";
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var unobserved = new UnobservedExceptions();
        var source = overload.Build(() => Signal(FailWhenOpened(gate.Task, failure), failed));

        source.Bytes.Subscribe(_ => { }, _ => { }).Dispose();
        gate.SetResult();
        await failed.Task.WaitAsync(Guard);
        UnobservedExceptions.CollectEveryUnreachableTask();

        Assert.DoesNotContain(failure, unobserved.Messages);
    }

    private static async Task<Stream> FailWhenOpened(Task gate, string failure)
    {
        await gate;
        throw new IOException(failure);
    }

    /// <summary>Returns <paramref name="task"/> and ends <paramref name="ended"/> after it, without observing its exception.</summary>
    private static Task<Stream> Signal(Task<Stream> task, TaskCompletionSource ended)
    {
        task.ContinueWith(_ => ended.SetResult(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        return task;
    }

    /// <summary>One of the public overloads of <c>FromAsyncStreamFactory</c>, given a factory.</summary>
    public sealed record Overload(string Name, Func<Func<Task<Stream>>, IByteSource> Build)
    {
        public override string ToString() => Name;
    }

    /// <summary>Records the messages of the exceptions of the tasks that are finalized unobserved while it lives.</summary>
    private sealed class UnobservedExceptions : IDisposable
    {
        private readonly ConcurrentQueue<string> messages = new();

        public UnobservedExceptions() => TaskScheduler.UnobservedTaskException += Record;

        public IEnumerable<string> Messages => messages;

        /// <summary>Finalizes every task nothing references any more, which raises the event for the faulted ones not observed.</summary>
        public static void CollectEveryUnreachableTask()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        public void Dispose() => TaskScheduler.UnobservedTaskException -= Record;

        private void Record(object? sender, UnobservedTaskExceptionEventArgs args)
        {
            foreach (var exception in args.Exception.Flatten().InnerExceptions)
            {
                messages.Enqueue(exception.Message);
            }
        }
    }
}
