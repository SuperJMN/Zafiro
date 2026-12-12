using System.Runtime.CompilerServices;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>What joins a byte source to a <see cref="Pipe"/> and to a <see cref="Sink{T}"/>.</summary>
public static class ByteSourcePipelineExtensions
{
    /// <summary>
    /// The source that <paramref name="pipe"/> makes of <paramref name="source"/>. It does no work: every read of
    /// the result is a read of <paramref name="source"/>. Its length is the one the pipe gives it.
    /// </summary>
    /// <param name="source">The source to transform.</param>
    /// <param name="pipe">The transformation.</param>
    public static IByteSource Through(this IByteSource source, Pipe pipe)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(pipe);

        return pipe.Apply(source);
    }

    /// <summary>
    /// Reads <paramref name="source"/> once into <paramref name="sink"/> and gives the value of the sink. A read
    /// or a sink that fails and a cancellation are failed results, never exceptions: a read that threw a
    /// <see cref="ByteSourceException"/> fails with the error it holds, and one that threw another exception with
    /// its message.
    /// </summary>
    /// <remarks>
    /// The task ends once the read has ended and what it acquired is released, also when it fails or is cancelled,
    /// for a source whose <see cref="IByteSource.Chunks"/> releases when its enumerator is disposed.
    /// </remarks>
    /// <typeparam name="T">The type of the value of the sink.</typeparam>
    /// <param name="source">The source to read.</param>
    /// <param name="sink">What consumes the read.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static Task<Result<T>> Run<T>(this IByteSource source, Sink<T> sink, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sink);

        return Read();

        async Task<Result<T>> Read()
        {
            try
            {
                return await sink.Read(source, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                return ReadFailure.ToResult<T>(exception);
            }
        }
    }

    /// <summary>
    /// Reads <paramref name="source"/> once into two sinks and gives the values of both: it runs
    /// <c>first.Zip(second)</c> (see <see cref="Sink.Zip{A, B}"/>). Each chunk is offered to every sink in turn,
    /// and each is waited for, so the slowest sink sets the pace: the source is read at most one chunk past the
    /// last chunk the slowest sink has taken. A read or a sink that fails and a cancellation are failed results,
    /// never exceptions.
    /// </summary>
    /// <remarks>
    /// The first failure ends the read and abandons the other sinks. A sink that ends early with a value stops
    /// being offered chunks, and the read ends when every sink has. The task ends once the read has ended and
    /// what it acquired is released, as <see cref="Run{T}"/> does.
    /// </remarks>
    /// <typeparam name="A">The type of the value of the first sink.</typeparam>
    /// <typeparam name="B">The type of the value of the second sink.</typeparam>
    /// <param name="source">The source to read.</param>
    /// <param name="first">The sink that is offered each chunk first.</param>
    /// <param name="second">The sink that is offered each chunk once <paramref name="first"/> has taken it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static Task<Result<(A, B)>> Broadcast<A, B>(this IByteSource source, Sink<A> first, Sink<B> second, CancellationToken cancellationToken = default)
    {
        return source.Run(first.Zip(second), cancellationToken);
    }

    /// <summary>
    /// Reads <paramref name="source"/> once into three sinks and gives the values of all three, as
    /// <see cref="Broadcast{A, B}"/> does for two: each chunk is offered to <paramref name="first"/>, then
    /// <paramref name="second"/>, then <paramref name="third"/>.
    /// </summary>
    /// <typeparam name="A">The type of the value of the first sink.</typeparam>
    /// <typeparam name="B">The type of the value of the second sink.</typeparam>
    /// <typeparam name="C">The type of the value of the third sink.</typeparam>
    /// <param name="source">The source to read.</param>
    /// <param name="first">The sink that is offered each chunk first.</param>
    /// <param name="second">The sink that is offered each chunk second.</param>
    /// <param name="third">The sink that is offered each chunk last.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static Task<Result<(A, B, C)>> Broadcast<A, B, C>(this IByteSource source, Sink<A> first, Sink<B> second, Sink<C> third, CancellationToken cancellationToken = default)
    {
        return source.Broadcast(first.Zip(second), third, cancellationToken).Map(values => (values.Item1.Item1, values.Item1.Item2, values.Item2));
    }

    /// <summary>
    /// The same bytes, with <paramref name="sink"/> fed by the read that passes them: each chunk is offered to the
    /// sink, which is waited for, before it is yielded. The length is that of <paramref name="source"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <paramref name="result"/> belongs to the first read that ends, and completes once that read has released
    /// what it acquired: with the value of the sink when the read reached the end of the source, and as a failure
    /// when it failed, was cancelled or stopped before the end. Later reads do not change it. Every read feeds
    /// the sink from a fresh state; for a value per read, run a sink.
    /// </para>
    /// <para>
    /// A sink that fails fails the read with its error. A sink that ends early with a value stops being offered
    /// chunks, and the read goes on.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The type of the value of the sink.</typeparam>
    /// <param name="source">The source to read.</param>
    /// <param name="sink">What consumes the bytes as they pass.</param>
    /// <param name="result">
    /// The value of the sink for the first read that ends. It is never a faulted task, and it does not complete
    /// while no read has started: a source that is never read, or an enumerator disposed before its first
    /// <c>MoveNextAsync</c>, leaves it pending.
    /// </param>
    public static IByteSource Tee<T>(this IByteSource source, Sink<T> sink, out Task<Result<T>> result)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sink);

        var first = new TaskCompletionSource<Result<T>>(TaskCreationOptions.RunContinuationsAsynchronously);
        result = first.Task;

        return new ChunkSource(Read, source.Length);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var read = new TeeRead<T>(source, sink, first, cancellationToken);
            await using (read.ConfigureAwait(false))
            {
                while (await read.Next().ConfigureAwait(false))
                {
                    yield return read.Current;
                }
            }
        }
    }
}
