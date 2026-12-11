namespace Zafiro.DivineBytes.Unix;

/// <summary>
/// The metadata <see cref="Extensions.ToUnixDirectory(INamedContainer, IMetadataResolver?)"/> uses without a resolver:
/// every directory is <c>0755</c>, every file <c>0644</c>, and everything is owned by root (owner id <c>0</c>).
/// No file gets the execute bit: a caller that needs executables, or any other mode or owner, passes its own
/// <see cref="IMetadataResolver"/>.
/// </summary>
public class DefaultMetadataResolver : IMetadataResolver
{
    private const int Root = 0;
    private const Permission DirectoryMode = Permission.OwnerAll | Permission.GroupRead | Permission.GroupExec | Permission.OtherRead | Permission.OtherExec;
    private const Permission FileMode = Permission.OwnerRead | Permission.OwnerWrite | Permission.GroupRead | Permission.OtherRead;

    /// <summary>Gives a directory mode <c>0755</c> and owner id <c>0</c>.</summary>
    public Metadata ResolveDirectory(INamedContainer dir)
    {
        return new Metadata(DirectoryMode, Root);
    }

    /// <summary>Gives a file mode <c>0644</c> and owner id <c>0</c>.</summary>
    public Metadata ResolveFile(INamedByteSource file)
    {
        return new Metadata(FileMode, Root);
    }
}
