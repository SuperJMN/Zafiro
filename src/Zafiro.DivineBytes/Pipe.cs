using System.Runtime.CompilerServices;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// A reusable transformation of a byte source into another, such as a compression. <c>source.Through(pipe)</c>
/// applies it, <see cref="Then"/> joins two, and <see cref="Into{T}"/> puts one in front of a sink.
/// </summary>
/// <remarks>
/// A pipe holds no state of a read: one instance serves any number of sources and reads, also at the same time, so
/// it can be kept in a static field. Applying a pipe does no work; every read of the source it gives is a read of
/// the source it was given.
/// </remarks>
public sealed partial class Pipe
{
    private readonly Func<IByteSource, IByteSource> apply;

    private Pipe(Func<IByteSource, IByteSource> apply)
    {
        this.apply = apply;
    }

    /// <summary>The pipe that changes nothing: it gives the source it is given.</summary>
    public static Pipe Identity { get; } = new(source => source);

    /// <summary>A pipe from a function of sources, for whoever writes an operator.</summary>
    /// <param name="apply">
    /// Gives the transformed source. It does no work and reads nothing: it is called when the pipe is applied, not
    /// when the source is read, and may be called from several threads at once.
    /// </param>
    public static Pipe Create(Func<IByteSource, IByteSource> apply)
    {
        ArgumentNullException.ThrowIfNull(apply);

        return new Pipe(source => apply(source) ?? throw new InvalidOperationException("The function of the pipe returned no source."));
    }

    /// <summary>
    /// A pipe over a stream that encodes what is written to it into another stream, such as a compressor:
    /// <c>Pipe.Encode(destination => new BrotliStream(destination, CompressionLevel.Optimal))</c>.
    /// </summary>
    /// <remarks>
    /// A read calls <paramref name="encoder"/> once, writes each chunk of the source to the stream it returns and
    /// yields what that stream has written so far, and disposes it when the source ends, which yields what it
    /// still held. The stream is disposed when the read ends by any path, after the source is released. The
    /// source the pipe gives has no length.
    /// </remarks>
    /// <param name="encoder">
    /// Wraps the destination it is given in a new stream on every call. The read owns that stream, which writes
    /// to the destination only while it is written to, flushed or disposed.
    /// </param>
    public static Pipe Encode(Func<Stream, Stream> encoder)
    {
        ArgumentNullException.ThrowIfNull(encoder);

        return new Pipe(source => new Pull.ChunkSource(cancellationToken => Encoded(source, encoder, cancellationToken), Maybe<long>.None));
    }

    /// <summary>The pipe that applies this one and then <paramref name="next"/>.</summary>
    /// <param name="next">The pipe that takes what this one gives.</param>
    public Pipe Then(Pipe next)
    {
        ArgumentNullException.ThrowIfNull(next);

        return new Pipe(source => next.apply(apply(source)));
    }

    /// <summary>
    /// The sink that consumes what this pipe makes of a source: running it on a source gives what
    /// <paramref name="sink"/> gives on that source through this pipe.
    /// </summary>
    /// <typeparam name="T">The type of the value of the sink.</typeparam>
    /// <param name="sink">The sink that consumes the transformed bytes.</param>
    public Sink<T> Into<T>(Sink<T> sink)
    {
        ArgumentNullException.ThrowIfNull(sink);

        return new Pull.ReaderSink<T>((source, cancellationToken) => apply(source).Run(sink, cancellationToken));
    }

    internal IByteSource Apply(IByteSource source) => apply(source);

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> Encoded(IByteSource source, Func<Stream, Stream> encoder, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // What the encoder has written and the read has not yielded yet. One buffer serves the whole read; each
        // chunk is a copy of it, since the consumer may keep a chunk and the buffer is written again.
        using var written = new MemoryStream();
        var encoding = encoder(written) ?? throw new InvalidOperationException("The encoder of the pipe returned no stream.");
        try
        {
            await foreach (var chunk in source.Chunks.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                await encoding.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
                if (written.Length > 0)
                {
                    var encoded = written.ToArray();
                    written.SetLength(0);
                    yield return encoded;
                }
            }

            // An encoder that owns its destination closes it here: ToArray is the member that still answers then.
            await encoding.DisposeAsync().ConfigureAwait(false);
            var tail = written.ToArray();
            if (tail.Length > 0)
            {
                yield return tail;
            }
        }
        finally
        {
            await encoding.DisposeAsync().ConfigureAwait(false);
        }
    }
}
