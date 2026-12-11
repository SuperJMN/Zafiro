using System.Security.Cryptography;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes
{
    public static partial class Sink
    {
        /// <summary>
        /// A sink whose value is the SHA-256 of the bytes of a read, 32 bytes. Each run hashes from a fresh state and
        /// releases it when it ends by any path.
        /// </summary>
        public static Sink<byte[]> Sha256 { get; } = Fold(
            () => IncrementalHash.CreateHash(HashAlgorithmName.SHA256),
            (hash, bytes) =>
            {
                hash.AppendData(bytes);
                return hash;
            },
            hash => hash.GetHashAndReset(),
            hash => hash.Dispose());
    }
}

namespace Zafiro.DivineBytes.Pull
{
    internal static partial class ByteSourceExtensions
    {
        /// <summary>The SHA-256 of one read of the source: <c>Run(Sink.Sha256)</c>.</summary>
        /// <param name="source">The source to hash.</param>
        /// <param name="cancellationToken">Cancels the read, which gives a failure.</param>
        public static Task<Result<byte[]>> Sha256(this IByteSource source, CancellationToken cancellationToken = default) => source.Run(Sink.Sha256, cancellationToken);

        /// <summary>
        /// The same bytes, hashed with SHA-256 as they pass: <c>Tee(Sink.Sha256, out hash)</c>, so
        /// <paramref name="hash"/> has the hash of the first read that ends, or its failure when it failed, was
        /// cancelled or stopped early.
        /// </summary>
        /// <param name="source">The source to read.</param>
        /// <param name="hash">The SHA-256 of the first read that ends.</param>
        public static IByteSource Sha256(this IByteSource source, out Task<Result<byte[]>> hash) => source.Tee(Sink.Sha256, out hash);
    }
}
