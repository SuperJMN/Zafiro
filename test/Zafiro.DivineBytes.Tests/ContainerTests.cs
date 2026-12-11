using Zafiro.DivineBytes.Unix;

namespace Zafiro.DivineBytes.Tests;

/// <summary>
/// The container and resource types: an unnamed <see cref="RootContainer"/>, a <see cref="Container"/> whose name
/// is never empty and a <see cref="Resource"/>.
/// </summary>
public class ContainerTests
{
    public static TheoryData<string> BlankNames => new() { "", " ", "\t" };

    [Fact]
    public void ResourcesRecursive_lists_the_resources_of_every_level_of_a_nested_tree()
    {
        var resources = Site().ResourcesRecursive();

        Assert.Equal(["index.html", "site.css", "logo.png"], resources.Select(r => r.Name));
    }

    [Fact]
    public async Task ResourcesWithPathsRecursive_gives_each_resource_its_path_from_the_root_and_its_content()
    {
        var resources = Site().ResourcesWithPathsRecursive().ToList();

        Assert.Equal(["index.html", "assets/site.css", "assets/images/logo.png"], resources.Select(r => r.FullPath().ToString()));
        Assert.Equal(["index.html", "site.css", "logo.png"], await Texts(resources));
    }

    [Fact]
    public void ResourcesWithPathsRecursive_does_not_put_the_name_of_the_container_it_starts_from_in_the_paths()
    {
        var assets = Site().Subcontainers.Single();

        var resources = assets.ResourcesWithPathsRecursive();

        Assert.Equal(["site.css", "images/logo.png"], resources.Select(r => r.FullPath().ToString()));
    }

    [Theory]
    [MemberData(nameof(BlankNames))]
    public void A_container_rejects_a_blank_name(string name)
    {
        Assert.Throws<ArgumentException>(() => new Container(name, [File("a.txt")], []));
        Assert.Throws<ArgumentException>(() => new Container(name, File("a.txt")));
        Assert.Throws<ArgumentException>(() => Container.Create(name, [File("a.txt")], []));
    }

    [Theory]
    [MemberData(nameof(BlankNames))]
    public void WithName_rejects_a_blank_name(string name)
    {
        Assert.Throws<ArgumentException>(() => Site().WithName(name));
        Assert.Throws<ArgumentException>(() => Site().Subcontainers.Single().WithName(name));
    }

    [Fact]
    public void A_root_has_no_name()
    {
        Assert.IsNotAssignableFrom<INamed>(Site());
        Assert.IsNotAssignableFrom<INamed>(Site().Subcontainers.Single().AsRoot());
    }

    [Fact]
    public void WithName_names_a_root_keeping_its_contents()
    {
        var root = Site();

        Container named = root.WithName("site");

        Assert.Equal("site", named.Name);
        Assert.Equal(root.Resources, named.Resources);
        Assert.Equal(root.Subcontainers, named.Subcontainers);
    }

    [Fact]
    public void WithName_renames_a_container_keeping_its_contents()
    {
        var assets = Site().Subcontainers.Single();

        Container renamed = assets.WithName("static");

        Assert.Equal("static", renamed.Name);
        Assert.Equal(assets.Resources, renamed.Resources);
        Assert.Equal(assets.Subcontainers, renamed.Subcontainers);
    }

    [Fact]
    public void AsRoot_drops_the_name_of_a_container_keeping_its_contents()
    {
        var assets = Site().Subcontainers.Single();

        RootContainer root = assets.AsRoot();

        Assert.Equal(assets.Resources, root.Resources);
        Assert.Equal(assets.Subcontainers, root.Subcontainers);
    }

    [Fact]
    public void A_root_becomes_a_unix_directory_whose_metadata_the_resolver_decides_at_every_level()
    {
        var root = new RootContainer([File("run.sh")], [new Container("docs", File("readme.txt"))]);

        var tree = root.ToUnixDirectory(new TestMetadataResolver());

        var docs = tree.Subdirectories.Single();
        Assert.Equal("docs", docs.Name);
        Assert.Equal(["run.sh"], tree.Files.Select(f => f.Name));
        Assert.Equal(["readme.txt"], docs.Files.Select(f => f.Name));
        Assert.Equal((TestMetadataResolver.OtherDirectory, 20), (tree.Permissions.ToPermission(), tree.OwnerId));
        Assert.Equal((TestMetadataResolver.OtherDirectory, 20), (docs.Permissions.ToPermission(), docs.OwnerId));
        Assert.Equal((TestMetadataResolver.Script, 30), (tree.Files.Single().Permissions.ToPermission(), tree.Files.Single().OwnerId));
        Assert.Equal((TestMetadataResolver.OtherFile, 40), (docs.Files.Single().Permissions.ToPermission(), docs.Files.Single().OwnerId));
    }

#pragma warning disable CS0618 // The obsolete shims keep working until they are removed
    [Fact]
    public void The_obsolete_NamedContainer_is_a_Container()
    {
        var file = File("a.txt");
        var subcontainer = new Container("sub");

        Container fromLists = new NamedContainer("dir", [file], [subcontainer]);
        Container fromContents = new NamedContainer("dir", file, subcontainer);

        Assert.Equal(("dir", "dir"), (fromLists.Name, fromContents.Name));
        Assert.Equal([file], fromLists.Resources);
        Assert.Equal([subcontainer], fromLists.Subcontainers);
        Assert.Equal([file], fromContents.Resources);
        Assert.Equal([subcontainer], fromContents.Subcontainers);
    }

    [Theory]
    [MemberData(nameof(BlankNames))]
    public void The_obsolete_NamedContainer_rejects_a_blank_name(string name)
    {
        Assert.Throws<ArgumentException>(() => new NamedContainer(name, [File("a.txt")], []));
        Assert.Throws<ArgumentException>(() => new NamedContainer(name, File("a.txt")));
    }

    [Fact]
    public async Task The_obsolete_NamedByteSource_is_a_Resource_that_exposes_its_source()
    {
        var source = ByteSource.FromString("content");

        var named = new NamedByteSource("a.txt", source);
        Resource resource = named;

        Assert.Equal("a.txt", resource.Name);
        Assert.Same(source, named.Source);
        Assert.Equal(source.Length, resource.Length);
        Assert.Equal("content", (await resource.ReadAllText()).Value);
    }

    [Fact]
    public void The_obsolete_Children_of_a_unix_directory_are_its_subdirectories_and_then_its_files()
    {
        var tree = Site().ToUnixDirectory();

        Assert.Equal(["assets", "index.html"], tree.Children.Select(c => c.Name));
    }
#pragma warning restore CS0618

    private static RootContainer Site()
    {
        return new RootContainer(
            [File("index.html")],
            [new Container("assets", File("site.css"), new Container("images", File("logo.png")))]);
    }

    private static Resource File(string name) => new(name, ByteSource.FromString(name));

    private static async Task<string[]> Texts(IEnumerable<INamedByteSource> resources)
    {
        var texts = new List<string>();
        foreach (var resource in resources)
        {
            texts.Add((await resource.ReadAllText()).Value);
        }

        return texts.ToArray();
    }
}
