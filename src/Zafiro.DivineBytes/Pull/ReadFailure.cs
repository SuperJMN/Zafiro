using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull;

/// <summary>
/// The one place where a failure that is not an exception enters the carrier: a failed <see cref="Result"/> that a
/// factory was given, or a rule of the library that a read broke. Inside the carrier a failed read throws from
/// <c>MoveNextAsync</c>; <see cref="ToResult{T}"/> turns what it threw into a failed <see cref="Result"/> again.
/// </summary>
internal static class ReadFailure
{
    /// <summary>The exception that fails a read with <paramref name="error"/>.</summary>
    public static Exception Because(string error) => new InvalidOperationException(error);

    /// <summary>
    /// The failed result of a read that threw <paramref name="exception"/>: the one place where a failure leaves the
    /// carrier, at <c>Run</c>. A cancellation is a failure like any other.
    /// </summary>
    public static Result<T> ToResult<T>(Exception exception)
    {
        return Result.Failure<T>(string.IsNullOrEmpty(exception.Message) ? exception.GetType().Name : exception.Message);
    }

    /// <summary>The value of <paramref name="result"/>, or the throw that fails the read with its error.</summary>
    public static T ValueOrThrow<T>(Result<T> result) => result.IsSuccess ? result.Value : throw Because(result.Error);
}
