using System.Diagnostics.CodeAnalysis;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// A reusable way to consume one read of a byte source into a <typeparamref name="T"/>, such as a hash or a copy to
/// a file. <c>source.Run(sink)</c> reads the source into it; <see cref="Sink"/> has the factories.
/// </summary>
/// <remarks>
/// A sink is a value: every run starts from a fresh state, so one instance serves any number of reads, also at the
/// same time, and can be kept in a static field. Only this library derives from this class.
/// </remarks>
/// <typeparam name="T">The type of the value a run gives.</typeparam>
public abstract class Sink<T>
{
    private protected Sink()
    {
    }

    /// <summary>
    /// Consumes one read of <paramref name="source"/>, which is released when the task ends. A read that fails
    /// may throw: <c>Run</c> is the one place that turns that into a failed <see cref="Result"/>.
    /// </summary>
    internal abstract Task<Result<T>> Read(IByteSource source, CancellationToken cancellationToken);

    /// <summary>
    /// Opens a run for a reader that holds the chunks of a read and offers them, as <c>Tee</c> and
    /// <see cref="Sink.Zip"/> do. A reader opens it when the read yields its first chunk or reaches its end, so a
    /// read that fails or is cancelled before either opens none. The reader disposes the run.
    /// </summary>
    /// <param name="length">The length of the source that is read, when it has one.</param>
    /// <param name="cancellationToken">The token of the read that feeds the run.</param>
    internal abstract Pull.SinkRun<T> Open(Maybe<long> length, CancellationToken cancellationToken);
}

/// <summary>A step of <see cref="Sink.Fold"/>: the state of a run after it takes some bytes.</summary>
/// <typeparam name="T">The type of the state.</typeparam>
/// <param name="state">The state before these bytes.</param>
/// <param name="bytes">The next bytes of the read, never empty. They are valid only during the call.</param>
public delegate T Fold<T>(T state, ReadOnlySpan<byte> bytes);

/// <summary>The factories of <see cref="Sink{T}"/>.</summary>
public static partial class Sink
{
    /// <summary>
    /// A sink that folds the bytes of a read into a state, which is its value: a run starts from
    /// <paramref name="seed"/> and applies <paramref name="step"/> to each chunk in order.
    /// </summary>
    /// <typeparam name="T">The type of the state.</typeparam>
    /// <param name="seed">Gives the state a run starts from, a new one on every call when it can be changed.</param>
    /// <param name="step">Gives the state after some bytes. A throw fails the run.</param>
    public static Sink<T> Fold<T>(Func<T> seed, Fold<T> step)
    {
        ArgumentNullException.ThrowIfNull(seed);
        ArgumentNullException.ThrowIfNull(step);

        return Fold(seed, step, state => state, release: null);
    }

    /// <summary>
    /// A sink that folds the bytes of a read into a state of its own, such as a hash, and gives a value of the
    /// final state: a run starts from <paramref name="seed"/>, applies <paramref name="step"/> to each chunk in
    /// order, gives <paramref name="result"/> of the state when the read ends, and passes the state to
    /// <paramref name="release"/> when it ends by any path, also when it is abandoned.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="seed">Gives a new state on every call.</param>
    /// <param name="step">Gives the state after some bytes. A throw fails the run.</param>
    /// <param name="result">Gives the value of the final state.</param>
    /// <param name="release">Releases a state, or nothing to release.</param>
    internal static Sink<T> Fold<TState, T>(Func<TState> seed, Fold<TState> step, Func<TState, T> result, Action<TState>? release)
    {
        return new Pull.ChunkSink<T>((_, _) => new FoldRun<TState, T>(seed(), step, result, release));
    }

    /// <summary>
    /// A sink from any consumer of a source. A run calls <paramref name="read"/> with the source that is run and
    /// its token, and gives its result.
    /// </summary>
    /// <remarks>
    /// When another reader feeds the sink, as <c>Tee</c> and <see cref="Zip"/> do, <paramref name="read"/> gets
    /// the bytes of that read instead, one chunk at a time and each when it asks for it: a source with no length
    /// that can be read once. Its token is cancelled when that read is cancelled, fails or is abandoned, and that
    /// read waits for <paramref name="read"/> to end.
    /// </remarks>
    /// <typeparam name="T">The type of the value of the sink.</typeparam>
    /// <param name="read">Reads the source once, releasing what it acquires before its task ends, and observes the token.</param>
    public static Sink<T> FromReader<T>(Func<IByteSource, CancellationToken, Task<Result<T>>> read)
    {
        ArgumentNullException.ThrowIfNull(read);

        return new Pull.ReaderSink<T>(read);
    }

    /// <summary>
    /// A sink that feeds two sinks from one read and gives both values. Each chunk is offered to
    /// <paramref name="first"/> and then to <paramref name="second"/>, waiting for each, so the slower one sets the
    /// pace and nothing queues.
    /// </summary>
    /// <remarks>
    /// The first failure ends the read and abandons the other sink. A sink that ends early with a value stops
    /// being offered chunks, and the read ends when both have.
    /// </remarks>
    /// <typeparam name="A">The type of the value of the first sink.</typeparam>
    /// <typeparam name="B">The type of the value of the second sink.</typeparam>
    /// <param name="first">The sink that is offered each chunk first.</param>
    /// <param name="second">The sink that is offered each chunk once <paramref name="first"/> has taken it.</param>
    public static Sink<(A, B)> Zip<A, B>(this Sink<A> first, Sink<B> second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);

        return new Pull.ChunkSink<(A, B)>((length, cancellationToken) => new ZipRun<A, B>(first, second, length, cancellationToken));
    }

    private sealed class FoldRun<TState, T>(TState state, Fold<TState> step, Func<TState, T> result, Action<TState>? release) : Pull.SinkRun<T>
    {
        public override ValueTask<bool> Offer(ReadOnlyMemory<byte> chunk)
        {
            state = step(state, chunk.Span);
            return ValueTask.FromResult(true);
        }

        public override ValueTask<Result<T>> Complete() => ValueTask.FromResult(Result.Success(result(state)));

        public override ValueTask DisposeAsync()
        {
            release?.Invoke(state);
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>The runs of both sinks, opened at the first chunk so that this run can dispose the one that opened when the other does not.</summary>
    private sealed class ZipRun<A, B>(Sink<A> firstSink, Sink<B> secondSink, Maybe<long> length, CancellationToken cancellationToken) : Pull.SinkRun<(A, B)>
    {
        private Pull.Feed<A>? first;
        private Pull.Feed<B>? second;

        public override async ValueTask<bool> Offer(ReadOnlyMemory<byte> chunk)
        {
            Open();
            var firstTakesMore = await first.Offer(chunk).ConfigureAwait(false);
            if (first.Error.HasValue)
            {
                return false;
            }

            var secondTakesMore = await second.Offer(chunk).ConfigureAwait(false);
            return second.Error.HasNoValue && (firstTakesMore || secondTakesMore);
        }

        public override async ValueTask<Result<(A, B)>> Complete()
        {
            Open();
            if (first.Error.Or(second.Error).TryGetValue(out var error))
            {
                return Result.Failure<(A, B)>(error);
            }

            var one = await first.Complete().ConfigureAwait(false);
            if (one.IsFailure)
            {
                return Result.Failure<(A, B)>(one.Error);
            }

            var other = await second.Complete().ConfigureAwait(false);
            return other.Map(value => (one.Value, value));
        }

        [MemberNotNull(nameof(first), nameof(second))]
        private void Open()
        {
            first ??= new Pull.Feed<A>(firstSink.Open(length, cancellationToken));
            second ??= new Pull.Feed<B>(secondSink.Open(length, cancellationToken));
        }

        public override async ValueTask DisposeAsync()
        {
            try
            {
                if (first is not null)
                {
                    await first.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                if (second is not null)
                {
                    await second.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
    }
}
