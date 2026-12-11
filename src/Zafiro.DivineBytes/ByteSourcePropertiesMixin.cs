using System.Reactive.Linq;
using System.Security.Cryptography;
using Zafiro.Mixins;
using Zafiro.Reactive;
using Crc32 = System.IO.Hashing.Crc32;

namespace Zafiro.DivineBytes;

public static class ByteSourcePropertiesMixin
{
    /// <summary>
    /// Synchronously flattens the complete observable into a byte array.
    /// </summary>
    /// <remarks>
    /// This method blocks while enumerating the observable. Do not call it from inside Rx operators,
    /// subscriptions, <c>CurrentThreadScheduler</c> work, or UI-thread paths. Prefer asynchronous
    /// materialization at an imperative boundary. For large payloads, stream to a file instead of collecting
    /// the whole sequence in memory.
    /// </remarks>
    public static byte[] Array(this IObservable<byte[]> data)
    {
        return data.ToEnumerable().Flatten().ToArray();
    }

    /// <summary>
    /// Emits the total number of bytes produced by the observable.
    /// </summary>
    /// <remarks>
    /// The returned observable is lazy and should be subscribed or awaited asynchronously. Blocking it with
    /// <c>Wait()</c>, <c>Result</c>, or <c>GetAwaiter().GetResult()</c> from inside the same Rx pipeline can
    /// deadlock when the source is scheduled on the current thread.
    /// </remarks>
    public static IObservable<long> GetSize(this IObservable<byte[]> data)
    {
        return data.Sum(bytes => (long)bytes.Length);
    }

    /// <summary>
    /// Emits the CRC-32 of the bytes produced by the observable.
    /// </summary>
    /// <remarks>
    /// The returned observable is cold: each subscription hashes from a fresh state.
    /// </remarks>
    public static IObservable<uint> Crc32(this IObservable<byte[]> data)
    {
        return Observable.Defer(() => data.Aggregate(
                new Crc32(),
                (crc, chunk) =>
                {
                    crc.Append(chunk);
                    return crc;
                })
            .Select(crc => crc.GetCurrentHashAsUInt32()));
    }

    /// <summary>
    /// Emits the SHA-256 of the bytes produced by the observable.
    /// </summary>
    /// <remarks>
    /// The returned observable is cold: each subscription hashes from a fresh state, which is released when
    /// the subscription completes, fails or is disposed.
    /// </remarks>
    public static IObservable<byte[]> Sha256(this IObservable<byte[]> data)
    {
        return Observable.Using(
            () => IncrementalHash.CreateHash(HashAlgorithmName.SHA256),
            hash => data.Aggregate(
                    hash,
                    (h, chunk) =>
                    {
                        h.AppendData(chunk);
                        return h;
                    })
                .Select(h => h.GetHashAndReset()));
    }

    public static IObservable<uint> Crc32(this IByteSource byteSource)
    {
        return byteSource.Bytes.Crc32();
    }

    public static IObservable<long> GetSize(this IByteSource byteSource)
    {
        return byteSource.Length.HasValue
            ? Observable.Return(byteSource.Length.Value)
            : byteSource.Bytes.GetSize();
    }

    /// <summary>
    /// Synchronously flattens the complete byte source into a byte array.
    /// </summary>
    /// <remarks>
    /// This method blocks while enumerating the source. Do not call it from inside Rx operators,
    /// subscriptions, <c>CurrentThreadScheduler</c> work, or UI-thread paths. For large payloads, prefer
    /// streaming to a file instead of collecting the whole source in memory.
    /// </remarks>
    public static byte[] Array(this IByteSource byteSource)
    {
        return byteSource.Bytes.Array();
    }

    public static IObservable<byte[]> Sha256(this IByteSource byteSource)
    {
        return byteSource.Bytes.Sha256();
    }

    [Obsolete("Use Sha256(), which hashes each subscription from a fresh state and releases it.")]
    public class Sha256Accumulator
    {
        private readonly SHA256 sha256;
        private bool finished;

        public Sha256Accumulator()
        {
            sha256 = SHA256.Create();
            finished = false;
        }

        public Sha256Accumulator Append(byte[] chunk)
        {
            if (finished)
                throw new InvalidOperationException("Data cannot be appended once the hash is finished.");

            sha256.TransformBlock(chunk, 0, chunk.Length, chunk, 0);
            return this;
        }

        public byte[] GetHash()
        {
            if (!finished)
            {
                // Finish the computation: no more data can be appended after this.
                sha256.TransformFinalBlock([], 0, 0);
                finished = true;
            }
            return sha256.Hash ?? throw new InvalidOperationException();
        }
    }
}
