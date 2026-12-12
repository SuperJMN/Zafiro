namespace Zafiro.DivineBytes.Unix;

/// <summary>
/// A directory of a Unix tree, with the owner and permissions to record for it in an image or archive. It is the
/// container that <see cref="Extensions.ToUnixDirectory(INamedContainer, IMetadataResolver?)"/> and
/// <see cref="UnixTreeBuilder"/> build.
/// </summary>
public class UnixDirectory : INamedContainer, IPermissioned, IOwned
{
    /// <summary>
    /// The directory's name. The root of a tree built from an unnamed root
    /// (<see cref="Extensions.ToUnixDirectory(IContainer, IMetadataResolver?)"/>) is the one directory named <c>""</c>.
    /// </summary>
    public string Name { get; }

    /// <inheritdoc />
    public UnixPermissions Permissions { get; }

    /// <summary>The subdirectories, with their own owners and permissions.</summary>
    public IEnumerable<UnixDirectory> Subdirectories { get; }

    /// <summary>The files, with their own owners and permissions.</summary>
    public IEnumerable<UnixFile> Files { get; }

    /// <summary>The <see cref="Subdirectories"/>.</summary>
    public IEnumerable<INamedContainer> Subcontainers => Subdirectories;

    /// <summary>The <see cref="Files"/>.</summary>
    public IEnumerable<INamedByteSource> Resources => Files;

    /// <summary>
    /// Creates a directory with the given subdirectories and files, which it copies when it is built.
    /// </summary>
    public UnixDirectory(
        string name,
        int ownerId,
        UnixPermissions permissions,
        IEnumerable<UnixDirectory> subdirs,
        IEnumerable<UnixFile> files)
    {
        Name = name;
        OwnerId = ownerId;
        Permissions = permissions;
        Subdirectories = subdirs.ToList();
        Files = files.ToList();
    }

    /// <inheritdoc />
    public int OwnerId { get; }
}