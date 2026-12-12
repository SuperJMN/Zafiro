namespace Zafiro.DivineBytes;

/// <summary>
/// Extensions that flatten a tree of containers into its resources.
/// </summary>
public static class DirectoryContentsExtensions
{
    /// <summary>
    /// Every resource of the tree: those of the container, then those of each subcontainer in turn, depth first.
    /// The result is lazy; it reads no resource's bytes.
    /// </summary>
    public static IEnumerable<INamedByteSource> ResourcesRecursive(this IContainer container)
        => container.Resources.Concat(container.Subcontainers.SelectMany(d => d.ResourcesRecursive()));

    /// <summary>
    /// Every resource of the tree, in the order of <see cref="ResourcesRecursive"/>, each with the path of the
    /// directory that holds it, relative to <paramref name="container"/>: a resource of the container itself has
    /// <paramref name="path"/>, one in its subcontainer <c>css</c> has <paramref name="path"/> followed by
    /// <c>css</c>. The result is lazy; it reads no resource's bytes.
    /// </summary>
    /// <param name="container">The root of the tree to flatten.</param>
    /// <param name="path">The path to give the container itself; <see cref="Path.Empty"/> when null.</param>
    public static IEnumerable<INamedByteSourceWithPath> ResourcesWithPathsRecursive(this IContainer container, Path? path = null)
    {
        path ??= Path.Empty;
        // Include files as INamedByteSourceWithPath (which implements INamedWithPath)
        var myResources = container.Resources.Select(file => new ResourceWithPath(path, file));

        // Include subdirectories as INamedWithPath and recursively their children
        var subcontainerResults = container.Subcontainers.SelectMany(subcontainer =>
        {
            var subcontainerPath = path.Combine(subcontainer.Name);
            // Return the subdirectory itself plus its children
            return subcontainer.ResourcesWithPathsRecursive(subcontainerPath);
        });

        return myResources.Concat(subcontainerResults);
    }
}
