using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// A sequence of bytes that is produced, in chunks, each time it is subscribed.
/// </summary>
/// <remarks>
/// <para>Every implementation keeps this contract, and every consumer may rely on it:</para>
/// <list type="number">
/// <item>
/// <term>Cold.</term>
/// <description>Creating a source does no I/O and acquires nothing: no file is opened and no request is sent.
/// The work starts when <see cref="Bytes"/> is subscribed.</description>
/// </item>
/// <item>
/// <term>Re-readable.</term>
/// <description>Every subscription yields the complete byte sequence from its first byte. Subscriptions are
/// independent, also when they overlap, so a source can be measured, hashed and then written.</description>
/// </item>
/// <item>
/// <term>Scoped resources.</term>
/// <description>Whatever a subscription acquires is released when that subscription completes, fails or is
/// disposed. A source that is never subscribed holds nothing.</description>
/// </item>
/// <item>
/// <term>Length.</term>
/// <description><see cref="Length"/> is known without I/O or is empty. When it has a value, it is the number of
/// bytes each subscription yields.</description>
/// </item>
/// <item>
/// <term>Chunk ownership.</term>
/// <description>An emitted array belongs to the consumer: the producer never reads or writes it again after
/// <c>OnNext</c>, so a consumer may keep it or change it without copying it first.</description>
/// </item>
/// <item>
/// <term>Errors.</term>
/// <description>A failure to produce the bytes arrives through <c>OnError</c> of the subscription. Creating
/// a source throws only for an invalid argument, such as a null stream. The operations that return a
/// <c>Result</c>, such as <c>ReadAll</c> and <c>WriteTo</c>, turn it into a
/// failure.</description>
/// </item>
/// <item>
/// <term>Release timing.</term>
/// <description>Disposing a subscription to <see cref="Bytes"/> does not wait: what the subscription acquired is
/// released eventually, and never while a read of it is still running. The operations that return a
/// <c>Result</c> deliver it, also on failure or cancellation, once what they
/// acquired is released, so their caller can delete, move or reopen a file as soon as it has the result.</description>
/// </item>
/// </list>
/// <para>
/// The factory methods of <see cref="ByteSource"/> say how each one meets the contract. A source over data that
/// can be read only once, such as an open <see cref="Stream"/> or the body of an HTTP response, is built from a
/// factory of that data (<see cref="ByteSource.FromStreamFactory(Func{Stream}, int)"/> or
/// <see cref="ByteSource.FromAsyncStreamFactory(Func{Task{Stream}}, int)"/>), which every subscription calls,
/// not from the data.
/// </para>
/// </remarks>
public interface IByteSource : IObservable<byte[]>
{
    /// <summary>
    /// Gets the chunks of the source. Each subscription reads the source again, as the contract of
    /// <see cref="IByteSource"/> says; subscribing to the source itself is the same.
    /// </summary>
    IObservable<byte[]> Bytes { get; }

    /// <summary>
    /// Gets the total number of bytes this source will emit when it is known without consuming the source.
    /// </summary>
    /// <remarks>
    /// This value is metadata, not a command to enumerate the stream. Leave it empty when the size cannot be
    /// known cheaply. Do not compute it by calling blocking or buffering methods such as <c>GetSize().Wait()</c>,
    /// <c>Array()</c>, or <c>ReadAll()</c>; doing so can deadlock reactive pipelines or load large payloads into
    /// memory.
    /// </remarks>
    Maybe<long> Length { get; }
}
