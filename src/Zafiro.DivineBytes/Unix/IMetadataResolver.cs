namespace Zafiro.DivineBytes.Unix;

/// <summary>
/// Gives the owner and permissions of each directory and file of a Unix tree as
/// <see cref="Extensions.ToUnixDirectory(INamedContainer, IMetadataResolver?)"/> and <see cref="UnixTreeBuilder"/>
/// build it, once per directory and file. <see cref="DefaultMetadataResolver"/> is the one used without a resolver.
/// </summary>
public interface IMetadataResolver
{
    /// <summary>
    /// The metadata of a directory. The root of a tree built from an unnamed root
    /// (<see cref="Extensions.ToUnixDirectory(IContainer, IMetadataResolver?)"/>) is the one directory named <c>""</c>:
    /// a resolver keyed by name receives <c>""</c> for it.
    /// </summary>
    /// <param name="dir">The directory, with its contents.</param>
    Metadata ResolveDirectory(INamedContainer dir);

    /// <summary>The metadata of a file. Building the tree wraps the file in a <see cref="UnixFile"/> without reading it.</summary>
    /// <param name="file">The file.</param>
    Metadata ResolveFile(INamedByteSource file);
}
