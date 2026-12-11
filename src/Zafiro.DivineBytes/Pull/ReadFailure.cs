using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull;

/// <summary>
/// The one place where a failure that is not an exception enters the carrier: a failed <see cref="Result"/> that a
/// factory was given, or a rule of the library that a read broke. Inside the carrier a failed read throws from
/// <c>MoveNextAsync</c>; the terminals turn what it threw into a failed <see cref="Result"/> again.
/// </summary>
internal static class ReadFailure
{
    /// <summary>The exception that fails a read with <paramref name="error"/>.</summary>
    public static Exception Because(string error) => new InvalidOperationException(error);

    /// <summary>The value of <paramref name="result"/>, or the throw that fails the read with its error.</summary>
    public static T ValueOrThrow<T>(Result<T> result) => result.IsSuccess ? result.Value : throw Because(result.Error);
}
