using CSharpFunctionalExtensions;

namespace Zafiro.UserStorage;

internal static class UserStoragePath
{
    /// <summary>
    /// The first key segment no store accepts: <see cref="LocalUserStorage"/> stages its writes in the directory of
    /// that name in its root, and keys stay valid in every store.
    /// </summary>
    public const string ReservedSegment = ".userstorage-staging";

    private static readonly char[] InvalidChars = ['\\', ':', '*', '?', '"', '<', '>', '|'];

    public static Result ValidateFileKey(Path key)
    {
        return Validate(key, allowEmpty: false);
    }

    public static Result ValidatePrefix(Path prefix)
    {
        return Validate(prefix, allowEmpty: true);
    }

    public static bool IsUnderPrefix(Path key, Path prefix)
    {
        if (prefix == Path.Empty)
        {
            return true;
        }

        var keyValue = key.Value;
        var prefixValue = prefix.Value;
        return string.Equals(keyValue, prefixValue, StringComparison.Ordinal) ||
               keyValue.StartsWith(prefixValue + Path.ChunkSeparator, StringComparison.Ordinal);
    }

    private static Result Validate(Path path, bool allowEmpty)
    {
        var fragments = path.RouteFragments.ToArray();
        if (fragments.Length == 0)
        {
            return allowEmpty
                ? Result.Success()
                : Result.Failure("Storage key cannot be empty.");
        }

        if (IsReserved(fragments[0]))
        {
            return Result.Failure($"Storage key '{path}' is under '{ReservedSegment}', which is reserved for the storage's writes in flight.");
        }

        return fragments.Select(ValidateFragment).Combine();
    }

    // Windows and macOS name the staging directory with any letter case too, and Windows drops trailing dots and
    // spaces, so every such spelling is reserved: only the storage creates that directory, with its own spelling.
    private static bool IsReserved(string fragment)
    {
        return string.Equals(fragment.TrimEnd('.', ' '), ReservedSegment, StringComparison.OrdinalIgnoreCase);
    }

    private static Result ValidateFragment(string fragment)
    {
        if (string.IsNullOrWhiteSpace(fragment))
        {
            return Result.Failure("Storage key segments cannot be empty.");
        }

        if (fragment is "." or "..")
        {
            return Result.Failure("Storage key segments cannot be relative path markers.");
        }

        return fragment.IndexOfAny(InvalidChars) >= 0
            ? Result.Failure($"Storage key segment '{fragment}' contains invalid characters.")
            : Result.Success();
    }
}
