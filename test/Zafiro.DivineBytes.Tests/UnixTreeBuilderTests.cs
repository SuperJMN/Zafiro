using System.Text;
using Zafiro.DivineBytes.Unix;

namespace Zafiro.DivineBytes.Tests;

public class UnixTreeBuilderTests
{
    private const Permission Mode0755 = Permission.OwnerAll | Permission.GroupRead | Permission.GroupExec | Permission.OtherRead | Permission.OtherExec;
    private const Permission Mode0644 = Permission.OwnerRead | Permission.OwnerWrite | Permission.GroupRead | Permission.OtherRead;

    [Fact]
    public void Without_a_resolver_directories_are_0755_files_0644_and_owned_by_root_at_every_level()
    {
        var root = new Container("root",
            new Container("logs",
                new Container("archive", File("old.log")),
                File("today.log")),
            File("data.bin"));

        var tree = root.ToUnixDirectory();

        var logs = tree.Subdirectories.Single();
        var archive = logs.Subdirectories.Single();
        var directories = new[] { tree, logs, archive };
        var files = new[] { tree.Files.Single(), logs.Files.Single(), archive.Files.Single() };
        Assert.All(directories, d => Assert.Equal((Mode0755, 0), (d.Permissions.ToPermission(), d.OwnerId)));
        Assert.All(files, f => Assert.Equal((Mode0644, 0), (f.Permissions.ToPermission(), f.OwnerId)));
    }

    [Fact]
    public void A_custom_resolver_decides_the_permissions_and_owner_of_each_file_and_directory()
    {
        var root = new Container("root",
            new Container("bin", File("run.sh")),
            File("readme.txt"));

        var tree = root.ToUnixDirectory(new TestMetadataResolver());

        var bin = tree.Subdirectories.Single();
        Assert.Equal((TestMetadataResolver.RootDirectory, 10), (tree.Permissions.ToPermission(), tree.OwnerId));
        Assert.Equal((TestMetadataResolver.OtherDirectory, 20), (bin.Permissions.ToPermission(), bin.OwnerId));
        Assert.Equal((TestMetadataResolver.Script, 30), (bin.Files.Single().Permissions.ToPermission(), bin.Files.Single().OwnerId));
        Assert.Equal((TestMetadataResolver.OtherFile, 40), (tree.Files.Single().Permissions.ToPermission(), tree.Files.Single().OwnerId));
    }

    private static Resource File(string name) => new(name, ByteSource.FromString(name, Encoding.UTF8));
}
