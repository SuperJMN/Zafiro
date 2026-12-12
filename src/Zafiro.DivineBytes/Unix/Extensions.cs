namespace Zafiro.DivineBytes.Unix;

/// <summary>
/// Builds Unix trees, with owners and permissions, from trees of containers.
/// </summary>
public static class Extensions
{
    /// <summary>
    /// Builds the Unix tree of a named container, asking <paramref name="resolver"/> for the metadata of each
    /// directory and file, as <see cref="UnixTreeBuilder.Build(INamedContainer)"/> does. The root directory keeps
    /// the container's name. The root of a tree built from an unnamed root (the
    /// <see cref="ToUnixDirectory(IContainer, IMetadataResolver?)"/> overload, such as for a
    /// <see cref="RootContainer"/>) is instead the one directory named <c>""</c>.
    /// </summary>
    /// <param name="dir">The container to convert.</param>
    /// <param name="resolver">The metadata of each directory and file; a <see cref="DefaultMetadataResolver"/> when null.</param>
    public static UnixDirectory ToUnixDirectory(
        this INamedContainer dir,
        IMetadataResolver? resolver = null)
    {
        var builder = new UnixTreeBuilder(resolver ?? new DefaultMetadataResolver());
        return builder.Build(dir);
    }

    /// <summary>
    /// Builds the Unix tree of a root, which has no name: the resulting root directory is the one directory of the
    /// tree named <c>""</c>, and <paramref name="resolver"/> is asked for its metadata as for a directory of that
    /// name, so a resolver keyed by name receives <c>""</c> for the root.
    /// </summary>
    /// <param name="container">The root to convert.</param>
    /// <param name="resolver">The metadata of each directory and file; a <see cref="DefaultMetadataResolver"/> when null.</param>
    public static UnixDirectory ToUnixDirectory(
        this IContainer container,
        IMetadataResolver? resolver = null)
    {
        return new Root(container).ToUnixDirectory(resolver);
    }

    // UnixDirectory and IMetadataResolver take a name, and the name of a Unix tree's root is empty.
    private sealed class Root(IContainer root) : INamedContainer
    {
        public string Name => "";
        public IEnumerable<INamedContainer> Subcontainers => root.Subcontainers;
        public IEnumerable<INamedByteSource> Resources => root.Resources;
    }
}
