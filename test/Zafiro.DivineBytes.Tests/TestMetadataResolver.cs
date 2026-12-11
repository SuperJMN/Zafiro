using Zafiro.DivineBytes.Unix;

namespace Zafiro.DivineBytes.Tests;

public class TestMetadataResolver : IMetadataResolver
{
    public const Permission RootDirectory = Permission.OwnerAll;
    public const Permission OtherDirectory = Permission.OwnerAll | Permission.GroupRead | Permission.GroupExec;
    public const Permission Script = Permission.OwnerRead | Permission.OwnerExec | Permission.AllExec;
    public const Permission OtherFile = Permission.OwnerRead;

    public Metadata ResolveDirectory(INamedContainer dir)
        => dir.Name == "root" ? new(RootDirectory, 10) : new(OtherDirectory, 20);

    public Metadata ResolveFile(INamedByteSource file)
        => file.Name.EndsWith(".sh") ? new(Script, 30) : new(OtherFile, 40);
}
