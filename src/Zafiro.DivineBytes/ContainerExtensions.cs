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
        return files.ToDirectoryTree()
            .Map(container => new RootContainer(container.Resources, container.Subcontainers));
    }

    /// <summary>
    /// Create a named container from a root container
    /// </summary>
    public static NamedContainer WithName(this RootContainer root, string name)
    {
        return new NamedContainer(name, root.Resources, root.Subcontainers);
    }

    /// <summary>
    /// Create a named container from an existing container
    /// </summary>
    public static NamedContainer WithName(this INamedContainer container, string name)
    {
        return new NamedContainer(name, container.Resources, container.Subcontainers);
    }

    /// <summary>
    /// Convert any container to a root container
    /// </summary>
    public static RootContainer AsRoot(this INamedContainer container)
    {
        return new RootContainer(container.Resources, container.Subcontainers);
    }

    public static Task<Result> WriteTo(this IContainer container, string path)
    {
        return container.ResourcesWithPathsRecursive()
            .Select(resource => resource.WriteTo(global::System.IO.Path.Combine(path, resource.FullPath())))
            .CombineInOrder();
    }
}
