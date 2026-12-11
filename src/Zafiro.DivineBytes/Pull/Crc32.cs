using CSharpFunctionalExtensions;
using Crc32Hash = System.IO.Hashing.Crc32;

namespace Zafiro.DivineBytes
{
    public static partial class Sink
    {
        /// <summary>A sink whose value is the CRC-32 (ISO-HDLC, as zip and gzip use it) of the bytes of a read. Each run starts from a fresh state.</summary>
        public static Sink<uint> Crc32 { get; } = Fold(
            () => new Crc32Hash(),
            (crc, bytes) =>
            {
                crc.Append(bytes);
                return crc;
            },
            crc => crc.GetCurrentHashAsUInt32(),
            release: null);
    }
}

namespace Zafiro.DivineBytes.Pull
{
    internal static partial class ByteSourceExtensions
    {
        /// <summary>The CRC-32 of one read of the source: <c>Run(Sink.Crc32)</c>.</summary>
        /// <param name="source">The source to hash.</param>
        /// <param name="cancellationToken">Cancels the read, which gives a failure.</param>
        public static Task<Result<uint>> Crc32(this IByteSource source, CancellationToken cancellationToken = default) => source.Run(Sink.Crc32, cancellationToken);

        /// <summary>
        /// The same bytes, with their CRC-32 computed as they pass: <c>Tee(Sink.Crc32, out crc)</c>, so
        /// <paramref name="crc"/> has the value of the first read that ends, or its failure when it failed, was
        /// cancelled or stopped early.
        /// </summary>
        /// <param name="source">The source to read.</param>
        /// <param name="crc">The CRC-32 of the first read that ends.</param>
        public static IByteSource Crc32(this IByteSource source, out Task<Result<uint>> crc) => source.Tee(Sink.Crc32, out crc);
    }
}
