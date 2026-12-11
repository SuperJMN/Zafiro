using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes
{
    public static partial class Sink
    {
        /// <summary>A sink whose value is the number of bytes of a read.</summary>
        public static Sink<long> Count { get; } = Fold(() => 0L, (count, bytes) => count + bytes.Length);
    }
}

namespace Zafiro.DivineBytes.Pull
{
    internal static partial class ByteSourceExtensions
    {
        /// <summary>
        /// The number of bytes of the source: its <see cref="IByteSource.Length"/> when it has one, without reading,
        /// and otherwise that of one read, <c>Run(Sink.Count)</c>.
        /// </summary>
        /// <param name="source">The source to count.</param>
        /// <param name="cancellationToken">Cancels the read, which gives a failure.</param>
        public static Task<Result<long>> Count(this IByteSource source, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(source);

            return source.Length.TryGetValue(out var length)
                ? Task.FromResult(Result.Success(length))
                : source.Run(Sink.Count, cancellationToken);
        }

        /// <summary>
        /// The same bytes, counted as they pass: <c>Tee(Sink.Count, out bytes)</c>, so <paramref name="bytes"/> has
        /// the number of bytes of the first read that ends, or its failure when it failed, was cancelled or stopped
        /// early. It counts also when the source has a length.
        /// </summary>
        /// <param name="source">The source to read.</param>
        /// <param name="bytes">The number of bytes of the first read that ends.</param>
        public static IByteSource Count(this IByteSource source, out Task<Result<long>> bytes) => source.Tee(Sink.Count, out bytes);
    }
}
