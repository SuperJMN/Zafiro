using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// The failure of a read of a byte source that did not begin as an exception: the error of a failed
/// <see cref="Result"/> that a factory was given, such as
/// <see cref="ByteSource.Defer"/> or <see cref="ByteSource.Failed"/>, or a rule of the library that the read broke,
/// such as a stated length or a <c>Timeout</c>. It holds that error as a value, in <see cref="Error"/>.
/// </summary>
/// <remarks>
/// A failed read throws inside the carrier, from <c>MoveNextAsync</c> of <see cref="IByteSource.Chunks"/>, and each
/// edge shows this exception in its own idiom, which it chooses by the type of the exception and never by its
/// message: the terminals that return a <see cref="Result"/> (<c>Run</c>,
/// <c>WriteTo</c>, <c>ReadAll</c>) fail with <see cref="Error"/>, <c>Lines()</c> throws it, <c>ToObservable()</c>
/// gives it to <c>OnError</c>, and <c>ToStream()</c> throws an <see cref="IOException"/> that has it as its
/// <see cref="Exception.InnerException"/>. A source written over the carrier, such as one of
/// <see cref="ByteSource.FromChunks"/>, throws it to fail a read with an error that those terminals return as it is.
/// </remarks>
public sealed class ByteSourceException : Exception
{
    /// <summary>The exception of a read that failed with <paramref name="error"/>.</summary>
    /// <param name="error">The error of the read, which is also the <see cref="Exception.Message"/>. It is not empty, as the error of a failed <see cref="Result"/> is not.</param>
    public ByteSourceException(string error) : base(error)
    {
        ArgumentException.ThrowIfNullOrEmpty(error);

        Error = error;
    }

    /// <summary>The error of the read, as the failed result or the rule that failed it gave it.</summary>
    public string Error { get; }
}
