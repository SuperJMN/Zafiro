using System.Diagnostics;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

[DebuggerDisplay("{DebuggerDisplay,nq}")]
public sealed class Path : ValueObject
{
    public const char ChunkSeparator = '/';

    public static readonly Path Empty = new();

    /// <summary>
    /// Creates a path from its <see cref="ChunkSeparator" />-separated form, dropping empty segments:
    /// <c>""</c> and <c>"/"</c> are <see cref="Empty" />, and <c>"/a//b/"</c> is <c>"a/b"</c>.
    /// </summary>
    public Path(string path) : this(GetChunks(path))
    {
    }

    /// <summary>
    /// Creates a path from its fragments.
    /// </summary>
    /// <exception cref="ArgumentException">A fragment is null, empty or contains <see cref="ChunkSeparator" />.</exception>
    public Path(IEnumerable<string> relativePathChunks)
    {
        var fragments = relativePathChunks.ToArray();
        if (fragments.Any(fragment => string.IsNullOrEmpty(fragment) || fragment.Contains(ChunkSeparator)))
        {
            throw new ArgumentException($"A path fragment cannot be empty or contain '{ChunkSeparator}'", nameof(relativePathChunks));
        }

        RouteFragments = fragments;
    }

    private Path() : this(Enumerable.Empty<string>())
    {
    }

    public IEnumerable<string> RouteFragments { get; }

    public string Value => string.Join(ChunkSeparator, RouteFragments);

    private string DebuggerDisplay => RouteFragments.Any() ? Value : "<root>";

    public static implicit operator Path(string[] chunks)
    {
        return new Path(chunks);
    }

    public static implicit operator Path(string path)
    {
        return new Path(path);
    }

    public static implicit operator string(Path path)
    {
        return path.ToString();
    }

    public static Result<Path> Create(string path)
    {
        if (path.Trim() == "")
        {
            return Result.Failure<Path>("Use Path.Empty to create an empty path (usually root)");
        }

        if (path.Split(ChunkSeparator).Any(chunk => chunk == ""))
        {
            return Result.Failure<Path>($"Invalid path {path}");
        }

        return new Path(path);
    }

    public override string ToString()
    {
        return Value;
    }

    protected override IEnumerable<IComparable> GetEqualityComponents()
    {
        yield return Value;
    }

    private static IEnumerable<string> GetChunks(string path)
    {
        return path.Split(ChunkSeparator, StringSplitOptions.RemoveEmptyEntries);
    }
}
