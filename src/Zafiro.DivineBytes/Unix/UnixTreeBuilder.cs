namespace Zafiro.DivineBytes.Unix;

/// <summary>
/// Builds the Unix tree of a container with the owners and permissions an <see cref="IMetadataResolver"/> gives.
/// <see cref="Extensions.ToUnixDirectory(INamedContainer, IMetadataResolver?)"/> is the shorter way to use it.
/// </summary>
public class UnixTreeBuilder
{
    private readonly IMetadataResolver resolver;

    /// <summary>Creates a builder that takes the metadata of each directory and file from <paramref name="resolver"/>.</summary>
    public UnixTreeBuilder(IMetadataResolver resolver)
        => this.resolver = resolver;

    /// <summary>
    /// Builds the Unix tree of <paramref name="root"/> at once, asking the resolver once for each directory and file.
    /// The root directory keeps the container's name. It reads no file's bytes: each <see cref="UnixFile"/> wraps
    /// its source.
    /// </summary>
    public UnixDirectory Build(INamedContainer root)
        => BuildDirectory(root);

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
}