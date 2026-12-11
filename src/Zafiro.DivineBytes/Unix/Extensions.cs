namespace Zafiro.DivineBytes.Unix;

public static class Extensions
{
    public static UnixDirectory ToUnixDirectory(
        this INamedContainer dir,
        IMetadataResolver? resolver = null)
    {
        var builder = new UnixTreeBuilder(resolver ?? new DefaultMetadataResolver());
        return builder.Build(dir);
    }

    /// <summary>
    /// Builds the Unix tree of a root, which has no name: the resulting root directory is named <c>""</c>, and the
    /// resolver is asked for its metadata as for a directory of that name.
    /// </summary>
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
