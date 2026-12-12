using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// Operations on a <see cref="Path"/>.
/// </summary>
public static class PathMixin
{
    /// <summary>
    /// The path that leads from <paramref name="relativeTo"/> to <paramref name="path"/>: a <c>..</c> for each
    /// fragment of <paramref name="relativeTo"/> past their common start, then the rest of <paramref name="path"/>.
    /// <c>a/b/c</c> relative to <c>a/x</c> is <c>../b/c</c>.
    /// </summary>
    public static Path MakeRelativeTo(this Path path, Path relativeTo)
    {
        var common = relativeTo.RouteFragments
            .Zip(path.RouteFragments, (x, y) => x == y)
            .TakeWhile(equal => equal)
            .Count();

        var climbs = Enumerable.Repeat("..", relativeTo.RouteFragments.Count() - common);

        return new Path(climbs.Concat(path.RouteFragments.Skip(common)));
    }

    /// <summary>The fragments of <paramref name="self"/> followed by those of <paramref name="path"/>.</summary>
    public static Path Combine(this Path self, Path path)
    {
        return new Path(self.RouteFragments.Concat(path.RouteFragments));
    }

    /// <summary>The path without its last fragment; none for <see cref="Path.Empty"/>, which has no parent.</summary>
    public static Maybe<Path> Parent(this Path path)
    {
        if (path == Path.Empty)
        {
            return Maybe<Path>.None;
        }

        return new Path(path.RouteFragments.SkipLast(1));
    }

    /// <summary>The last fragment of the path, such as <c>site.css</c>; <c>""</c> for <see cref="Path.Empty"/>.</summary>
    public static string Name(this Path path)
    {
        return path.RouteFragments.LastOrDefault() ?? "";
    }

    /// <summary>
    /// The <see cref="Name"/> up to its last dot, such as <c>site</c> for <c>site.css</c>; the whole name when it
    /// has no dot.
    /// </summary>
    public static string NameWithoutExtension(this Path path)
    {
        var name = path.Name();
        var lastIndex = name.LastIndexOf('.');

        return lastIndex < 0 ? name : name[..lastIndex];
    }

    /// <summary>
    /// The text of the <see cref="Name"/> after its last dot, without the dot, such as <c>css</c> for
    /// <c>site.css</c>; none when the name has no dot.
    /// </summary>
    public static Maybe<string> Extension(this Path path)
    {
        var name = path.Name();
        var dotPos = name.LastIndexOf('.');
        return dotPos < 0 ? Maybe<string>.None : name[(dotPos + 1)..];
    }

    /// <summary>
    /// Every ancestor of the path, from the root down: <c>a/b/c</c> gives <see cref="Path.Empty"/>, <c>a</c> and
    /// <c>a/b</c>. <see cref="Path.Empty"/> has none.
    /// </summary>
    public static IEnumerable<Path> Parents(this Path path)
    {
        if (path == Path.Empty)
        {
            return Enumerable.Empty<Path>();
        }

        return path.Parent().Match(parent => parent.Parents().Append(parent), Enumerable.Empty<Path>);
    }

    /// <summary>The <see cref="Parents"/> of the path followed by the path itself.</summary>
    public static IEnumerable<Path> ParentsAndSelf(this Path path)
    {
        return path.Parents().Append(path);
    }
}
