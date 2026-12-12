using System.Diagnostics;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// A relative path in a tree of containers, made of fragments separated by <c>/</c>, such as <c>css/site.css</c>.
/// It has no leading or trailing separator and no empty fragment; <see cref="Empty"/> is the root. Two paths are
/// equal when their <see cref="Value"/> is.
/// </summary>
[DebuggerDisplay("{DebuggerDisplay,nq}")]
public sealed class Path : ValueObject
{
    /// <summary>The separator of the fragments of a path: <c>/</c>, on every platform.</summary>
    public const char ChunkSeparator = '/';

    /// <summary>The path with no fragment, the root of a tree. Its <see cref="Value"/> is <c>""</c>.</summary>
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

    /// <summary>The fragments of the path, from the root down; none for <see cref="Empty"/>.</summary>
    public IEnumerable<string> RouteFragments { get; }

    /// <summary>The fragments joined by <see cref="ChunkSeparator"/>, such as <c>css/site.css</c>.</summary>
    public string Value => string.Join(ChunkSeparator, RouteFragments);

    private string DebuggerDisplay => RouteFragments.Any() ? Value : "<root>";

    /// <summary>Creates a path from its fragments, as <see cref="Path(IEnumerable{string})"/> does.</summary>
    /// <exception cref="ArgumentException">A fragment is null, empty or contains <see cref="ChunkSeparator" />.</exception>
    public static implicit operator Path(string[] chunks)
    {
        return new Path(chunks);
    }

    /// <summary>Creates a path from its separated form, as <see cref="Path(string)"/> does, dropping empty segments.</summary>
    public static implicit operator Path(string path)
    {
        return new Path(path);
    }

    /// <summary>The <see cref="Value"/> of the path.</summary>
    public static implicit operator string(Path path)
    {
        return path.ToString();
    }

    /// <summary>
    /// Creates a path from its <see cref="ChunkSeparator" />-separated form, strictly: unlike the constructor, it
    /// keeps no empty segment.
    /// </summary>
    /// <returns>
    /// The path, or a failure when <paramref name="path"/> is empty or whitespace (use <see cref="Empty"/> for the
    /// root) or has an empty segment, such as <c>"/a"</c>, <c>"a/"</c> or <c>"a//b"</c>.
    /// </returns>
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

    /// <summary>The <see cref="Value"/> of the path.</summary>
    public override string ToString()
    {
        return Value;
    }

    /// <summary>The <see cref="Value"/> of the path: two paths with the same fragments are equal.</summary>
    protected override IEnumerable<IComparable> GetEqualityComponents()
    {
        yield return Value;
    }

    private static IEnumerable<string> GetChunks(string path)
    {
        return path.Split(ChunkSeparator, StringSplitOptions.RemoveEmptyEntries);
    }
}
