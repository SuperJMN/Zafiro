using System.Runtime.CompilerServices;
using System.Text;

namespace Zafiro.DivineBytes;

public static partial class ByteSourceExtensions
{
    /// <summary>
    /// The text lines of the source, as a <see cref="StreamReader"/> reads them: every enumeration is a new read,
    /// which reads the source only as the lines are asked for. A line ends at <c>\n</c>, <c>\r\n</c> or a lone
    /// <c>\r</c>, which it does not include; the last line needs no terminator, and an empty source has no lines.
    /// </summary>
    /// <remarks>
    /// The bytes are decoded with <paramref name="encoding"/>, UTF-8 when it is null. The preamble of that encoding
    /// at the start is skipped; no other encoding is guessed from the bytes, so the lines do not depend on how the
    /// source splits them into chunks. A line or a character whose bytes span several chunks is joined. A failed read throws from the
    /// <c>await foreach</c> what the read threw, a <see cref="ByteSourceException"/> for a failure of the library, and cancelling the token of the enumeration cancels the read; either way, and when the
    /// loop stops early, the source is released before the loop ends.
    /// </remarks>
    /// <param name="source">The source to read.</param>
    /// <param name="encoding">The encoding of the bytes.</param>
    public static IAsyncEnumerable<string> Lines(this IByteSource source, Encoding? encoding = null)
    {
        ArgumentNullException.ThrowIfNull(source);

        return Read(source, encoding ?? Encoding.UTF8);

        static async IAsyncEnumerable<string> Read(IByteSource source, Encoding encoding, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var stream = new ChunkStream(source, cancellationToken, static exception => exception);
            await using (stream.ConfigureAwait(false))
            {
                using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: false, bufferSize: -1, leaveOpen: true);
                while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
                {
                    yield return line;
                }
            }
        }
    }
}

public static partial class ByteSource
{
    /// <summary>
    /// A source over text lines. A read enumerates <paramref name="lines"/> with its token and yields each line
    /// followed by <paramref name="newLine"/>, encoded with <paramref name="encoding"/> (UTF-8 when it is null,
    /// without a preamble), one chunk per line. A null line is written as an empty one. The source has no length.
    /// </summary>
    /// <remarks>
    /// Every read enumerates <paramref name="lines"/> again, so the source can be read again when it can, and
    /// disposes its enumerator when the read ends by any path. What the enumeration throws fails the read.
    /// </remarks>
    /// <param name="lines">The lines of the content, without their terminator.</param>
    /// <param name="encoding">The encoding of the bytes.</param>
    /// <param name="newLine">The terminator written after each line.</param>
    public static IByteSource FromLines(IAsyncEnumerable<string> lines, Encoding? encoding = null, string newLine = "\n")
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(newLine);
        encoding ??= Encoding.UTF8;
        var terminator = encoding.GetBytes(newLine);

        return FromChunks(Read);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var line in lines.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                yield return Encode(line ?? string.Empty);
            }
        }

        // A new array per line, since a chunk may be kept by its reader.
        byte[] Encode(string line)
        {
            var chunk = new byte[encoding.GetByteCount(line) + terminator.Length];
            var written = encoding.GetBytes(line, chunk);
            terminator.CopyTo(chunk, written);
            return chunk;
        }
    }
}
