namespace Zafiro.DivineBytes.Unix;

public class UnixTreeBuilder
{
    private readonly IMetadataResolver resolver;

    public UnixTreeBuilder(IMetadataResolver resolver)
        => this.resolver = resolver;

    public UnixDirectory Build(INamedContainer root)
        => BuildDirectory(root);

    /// <summary>
    /// Builds the tree of a root, which has no name: the resulting root directory is named <c>""</c>, and the
    /// resolver is asked for its metadata as for a directory of that name.
    /// </summary>
    public UnixDirectory Build(IContainer root)
        => BuildDirectory(new Root(root));

    private UnixDirectory BuildDirectory(INamedContainer dir)
    {
        var md = resolver.ResolveDirectory(dir);

        var subdirs = dir.Subcontainers
            .Select(BuildDirectory);

        var files = dir.Resources
            .Select(f =>
            {
                var fm = resolver.ResolveFile(f);
                return new UnixFile(f, fm.Permissions, fm.OwnerId);
            });

        return new UnixDirectory(dir.Name, md.OwnerId, md.Permissions, subdirs, files);
    }

    // UnixDirectory and IMetadataResolver take a name, and the name of a Unix tree's root is empty.
    private sealed class Root(IContainer root) : INamedContainer
    {
        public string Name => "";
        public IEnumerable<INamedContainer> Subcontainers => root.Subcontainers;
        public IEnumerable<INamedByteSource> Resources => root.Resources;
    }
}