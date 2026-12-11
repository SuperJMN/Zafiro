using System.Text;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes
{
    public static partial class Sink
    {
        /// <summary>
        /// A sink whose value is the bytes of a read, in a new array. A run sized from the length of the source when
        /// it has one allocates the array once; the value is the bytes the read yielded also when that length is
        /// wrong. More bytes than an array can hold fail the run.
        /// </summary>
        public static Sink<byte[]> ToArray { get; } = new Pull.ChunkSink<byte[]>((length, _) => new ArrayRun(length));

        /// <summary>
        /// The bytes of a read: those that fit go into an array of the stated length, and the rest are kept as the
        /// chunks they came in (a chunk is never written again, so it can be kept), to be joined at the end.
        /// </summary>
        private sealed class ArrayRun(Maybe<long> length) : Pull.SinkRun<byte[]>
        {
            private readonly byte[] sized = length.TryGetValue(out var bytes) && bytes > 0 && bytes <= Array.MaxLength
                ? GC.AllocateUninitializedArray<byte>((int)bytes)
                : [];

            private List<ReadOnlyMemory<byte>>? rest;
            private int filled;
            private long total;

            public override ValueTask<bool> Offer(ReadOnlyMemory<byte> chunk)
            {
                total += chunk.Length;
                if (rest is null && chunk.Length <= sized.Length - filled)
                {
                    chunk.Span.CopyTo(sized.AsSpan(filled));
                    filled += chunk.Length;
                }
                else
                {
                    (rest ??= []).Add(chunk);
                }

                return ValueTask.FromResult(true);
            }

            public override ValueTask<Result<byte[]>> Complete()
            {
                if (rest is null && filled == sized.Length)
                {
                    return ValueTask.FromResult(Result.Success(sized));
                }

                if (total > Array.MaxLength)
                {
                    return ValueTask.FromResult(Result.Failure<byte[]>($"The {total} bytes of the read do not fit in an array."));
                }

                var joined = GC.AllocateUninitializedArray<byte>((int)total);
                sized.AsSpan(0, filled).CopyTo(joined);
                var offset = filled;
                foreach (var chunk in rest ?? [])
                {
                    chunk.Span.CopyTo(joined.AsSpan(offset));
                    offset += chunk.Length;
                }

                return ValueTask.FromResult(Result.Success(joined));
            }

            public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}

namespace Zafiro.DivineBytes.Pull
{
    internal static partial class ByteSourceExtensions
    {
        /// <summary>
        /// The bytes of one read of the source, in a new array: <c>Run(Sink.ToArray)</c>, sized from
        /// <see cref="IByteSource.Length"/> when the source has one. A failed read and a cancellation are a failed
        /// <see cref="Result"/>, once the source is released.
        /// </summary>
        /// <remarks>The whole content is held in memory: for a large one, write it to its destination instead.</remarks>
        /// <param name="source">The source to read.</param>
        /// <param name="cancellationToken">Cancels the read, which gives a failure.</param>
        public static Task<Result<byte[]>> ReadAll(this IByteSource source, CancellationToken cancellationToken = default) => source.Run(Sink.ToArray, cancellationToken);

        /// <summary>
        /// The text of one read of the source: the bytes of <see cref="ReadAll"/> decoded with
        /// <paramref name="encoding"/>, UTF-8 when it is null. A preamble is decoded as any other bytes.
        /// </summary>
        /// <param name="source">The source to read.</param>
        /// <param name="encoding">The encoding of the bytes.</param>
        /// <param name="cancellationToken">Cancels the read, which gives a failure.</param>
        public static Task<Result<string>> ReadAllText(this IByteSource source, Encoding? encoding = null, CancellationToken cancellationToken = default)
        {
            var reading = source.ReadAll(cancellationToken);
            return Decoded(reading, encoding ?? Encoding.UTF8);

            static async Task<Result<string>> Decoded(Task<Result<byte[]>> reading, Encoding encoding)
            {
                var bytes = await reading.ConfigureAwait(false);
                return bytes.Bind(content => Result.Try(() => encoding.GetString(content)));
            }
        }
    }
}
