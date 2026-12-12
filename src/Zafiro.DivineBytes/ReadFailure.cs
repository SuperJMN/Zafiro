using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// The one place where a failure that is not an exception enters the carrier, and the one where a failure leaves
/// it. A failed <see cref="Result"/> that a factory was given, or a rule of the library that a read broke, enters
/// as a <see cref="ByteSourceException"/> that holds its error. Inside the carrier a failed read throws from
/// <c>MoveNextAsync</c>; <see cref="ToResult{T}"/> turns what it threw into a failed <see cref="Result"/> again,
/// and tells by the type of the exception, never by its message, whether the failure is one of the library.
/// </summary>
internal static class ReadFailure
{
    /// <summary>The exception that fails a read with <paramref name="error"/>.</summary>
    public static ByteSourceException Because(string error) => new(error);

    /// <summary>The value of <paramref name="result"/>, or the throw that fails the read with its error.</summary>
    public static T ValueOrThrow<T>(Result<T> result) => result.IsSuccess ? result.Value : throw Because(result.Error);

    /// <summary>
    /// What a stream over a read throws for the <paramref name="exception"/> of the read: a failure of the library
    /// as an <see cref="IOException"/> that holds it, which is what the reader of a stream expects, and any other
    /// exception as it is.
    /// </summary>
    public static Exception InAStream(Exception exception) => exception is ByteSourceException failure ? new StreamFailure(failure) : exception;

    /// <summary>
    /// The failed result of a read that threw <paramref name="exception"/>: the one place where a failure leaves the
    /// carrier, at <c>Run</c>. A failure of the library is the error it holds, also when it comes back from a stream
    /// over a read. An exception the library did not create (I/O, what a delegate of the user threw, a
    /// cancellation, which is a failure like any other) has no error but its message.
    /// </summary>
    public static Result<T> ToResult<T>(Exception exception)
    {
        return exception switch
        {
            ByteSourceException failure => Result.Failure<T>(failure.Error),
            StreamFailure { Failure: var failure } => Result.Failure<T>(failure.Error),
            _ => Result.Failure<T>(string.IsNullOrEmpty(exception.Message) ? exception.GetType().Name : exception.Message),
        };
    }

    /// <summary>The <see cref="IOException"/> of a stream over a read that failed with <paramref name="failure"/>, its inner exception.</summary>
    private sealed class StreamFailure(ByteSourceException failure) : IOException(failure.Error, failure)
    {
        public ByteSourceException Failure => failure;
    }
}
