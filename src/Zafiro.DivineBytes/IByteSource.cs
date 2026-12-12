using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// Bytes that can be read, in chunks, any number of times.
/// </summary>
/// <remarks>
/// <para>Every implementation keeps this contract, and every consumer may rely on it:</para>
/// <list type="number">
/// <item>
/// <term>Cold.</term>
/// <description>Creating a source does no I/O and acquires nothing: no file is opened and no request is sent.
/// The work starts at the first <c>MoveNextAsync</c> of an enumeration of <see cref="Chunks"/>.</description>
/// </item>
/// <item>
/// <term>Re-readable.</term>
/// <description>Every enumeration yields the complete byte sequence from its first byte. Enumerations are
/// independent, also when they overlap, so a source can be measured, hashed and then written.</description>
/// </item>
/// <item>
/// <term>Scoped resources.</term>
/// <description>Whatever a read acquires is released when that read completes, fails or its enumerator is
/// disposed. A source that is never read holds nothing.</description>
/// </item>
/// <item>
/// <term>Length.</term>
/// <description><see cref="Length"/> is known without I/O or is empty. When it has a value, it is the number of
/// bytes each read yields.</description>
/// </item>
/// <item>
/// <term>Chunks are immutable.</term>
/// <description>A chunk is never written again once it is yielded, by anyone, so a consumer may keep it without
/// copying it first.</description>
/// </item>
/// <item>
/// <term>Errors.</term>
/// <description>A failed read throws from <c>MoveNextAsync</c>. Creating a source throws only for an invalid
/// argument, such as a null delegate. The operations that return a <c>Result</c>, such as <c>ReadAll</c> and
/// <c>WriteTo</c>, turn a failed read into a failure.</description>
/// </item>
/// <item>
/// <term>Release timing.</term>
/// <description><c>DisposeAsync</c> of the enumerator completes when what the read acquired is released, so
/// leaving an <c>await foreach</c> means released. The operations that return a <c>Result</c> deliver it, also
/// on failure or cancellation, after that release, so their caller can delete, move or reopen a file as soon as
/// it has the result.</description>
/// </item>
/// </list>
/// <para>
/// The factory methods of <see cref="ByteSource"/> say how each one meets the contract. A source over data that
/// can be read only once, such as an open <see cref="Stream"/> or the body of an HTTP response, is built from a
/// factory of that data (<see cref="ByteSource.FromStreamFactory(Func{Stream}, int)"/> or
/// <see cref="ByteSource.FromAsyncStreamFactory(Func{CancellationToken, Task{Stream}}, int)"/>), which every read
/// calls, not from the data.
/// </para>
/// </remarks>
public interface IByteSource
{
    /// <summary>
    /// Gets the chunks of the source as a sequence that is pulled: every enumeration reads the source again, and
    /// the next chunk is produced when the consumer asks for it.
    /// </summary>
    /// <remarks>
    /// One enumeration is one read. Nothing happens until its first <c>MoveNextAsync</c>, and
    /// <c>GetAsyncEnumerator</c> does no work; a read is sequential, so <c>MoveNextAsync</c> is not called again
    /// before the previous call completes; the read is cancelled through the token of <c>GetAsyncEnumerator</c>
    /// (<c>WithCancellation</c>); and the enumerator is always disposed, as <c>await foreach</c> does. This member
    /// is for whoever writes an operator or a source: users compose sources with the operators of
    /// <see cref="ByteSourceExtensions"/> and read them with its terminals.
    /// </remarks>
    IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks { get; }

    /// <summary>
    /// Gets the total number of bytes of every read of this source when it is known without reading it.
    /// </summary>
    /// <remarks>
    /// This value is metadata, not a command to read the source. Leave it empty when the size cannot be known
    /// cheaply. Do not compute it by reading, as <c>ReadAll()</c> or a blocking <c>Count()</c> would: that can
    /// load a large payload into memory or block the caller.
    /// </remarks>
    Maybe<long> Length { get; }
}
