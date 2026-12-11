using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// Extension methods for working with the new container types
/// </summary>
public static class ContainerExtensions
{
    /// <summary>
    /// Builds a root container from pairs of file paths and their byte sources, validated as
    /// <see cref="DictionaryToContainerExtensions.ToDirectoryTree"/> says.
    /// </summary>
    public static Result<RootContainer> ToRootContainer(this IEnumerable<KeyValuePair<string, IByteSource>> files)
    {
        return files.ToDirectoryTree();
    }

    /// <summary>
    /// Create a named container from a root container
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty or whitespace.</exception>
    public static Container WithName(this RootContainer root, string name)
    {
        return new Container(name, root.Resources, root.Subcontainers);
    }

    /// <summary>
    /// Create a named container from an existing container
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty or whitespace.</exception>
    public static Container WithName(this INamedContainer container, string name)
    {
        return new Container(name, container.Resources, container.Subcontainers);
    }

    /// <summary>
    /// Convert any container to a root container
    /// </summary>
    public static RootContainer AsRoot(this INamedContainer container)
    {
        return new RootContainer(container.Resources, container.Subcontainers);
    }

    /// <summary>
    /// Writes every resource of the tree under the directory <paramref name="path"/>, at the path its container names
    /// give it.
    /// </summary>
    /// <remarks>
    /// Before writing anything, it resolves the destination of every resource (normalising <c>.</c>, <c>..</c>,
    /// rooted names and, where the platform has one, its own separator inside a name). If any destination is not
    /// inside <paramref name="path"/>, it fails naming every such resource path and writes nothing.
    /// </remarks>
    public static async Task<Result> WriteTo(this IContainer container, string path)
    {
        var destinations = Result.Try(() => Destinations(container, path));
        if (destinations.IsFailure)
        {
            return Result.Failure(destinations.Error);
        }

        var outside = destinations.Value.Where(d => !d.IsInside).Select(d => $"'{d.Name}'").ToList();
        if (outside.Any())
        {
            return Result.Failure($"These resources would be written outside '{path}': {string.Join(", ", outside)}");
        }

        return await destinations.Value
            .Select(d => d.Resource.WriteTo(d.Path))
            .CombineInOrder()
            .ConfigureAwait(false);
    }

    // As .NET's ZipFileExtensions.ExtractToDirectory guards against entries that escape the destination directory.
    private static List<Destination> Destinations(IContainer container, string path)
    {
        var target = global::System.IO.Path.GetFullPath(path);
        var root = global::System.IO.Path.EndsInDirectorySeparator(target) ? target : target + global::System.IO.Path.DirectorySeparatorChar;

        return NamedResources(container, [])
            .Select(entry =>
            {
                var destination = global::System.IO.Path.GetFullPath(global::System.IO.Path.Combine([root, ..entry.Names]));
                return new Destination(entry.Resource, string.Join('/', entry.Names), destination, destination.Length > root.Length && destination.StartsWith(root, StringComparison.Ordinal));
            })
            .ToList();
    }

    // Each resource with the names of its containers and its own as they are, not parsed into a Path, which drops the
    // empty segments and so the root of a rooted name.
    private static IEnumerable<(INamedByteSource Resource, string[] Names)> NamedResources(IContainer container, string[] names)
    {
        return container.Resources.Select(resource => (resource, (string[])[..names, resource.Name]))
            .Concat(container.Subcontainers.SelectMany(subcontainer => NamedResources(subcontainer, [..names, subcontainer.Name])));
    }

    private sealed record Destination(INamedByteSource Resource, string Name, string Path, bool IsInside);
}
