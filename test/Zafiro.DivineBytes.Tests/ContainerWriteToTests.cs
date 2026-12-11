namespace Zafiro.DivineBytes.Tests;

/// <summary>
/// <c>WriteTo(IContainer, path)</c> against a real directory: every resource lands inside the target, or nothing is
/// written at all.
/// </summary>
public class ContainerWriteToTests : IDisposable
{
    private readonly string workspace = Directory.CreateTempSubdirectory().FullName;

    private string Target => global::System.IO.Path.Combine(workspace, "out");

    [Fact]
    public async Task A_subcontainer_named_dot_dot_fails_and_writes_nothing()
    {
        var tree = new RootContainer(
            [File("inside.txt")],
            [new Container("..", File("evil.txt"))]);

        var result = await tree.WriteTo(Target);

        Assert.True(result.IsFailure);
        Assert.Contains("'../evil.txt'", result.Error);
        Assert.Empty(FilesInWorkspace());
    }

    [Fact]
    public async Task A_resource_named_by_an_absolute_path_fails_and_writes_nothing()
    {
        var absolute = global::System.IO.Path.Combine(workspace, "abs.txt");
        var tree = new RootContainer(
            [File("inside.txt"), File(absolute)],
            []);

        var result = await tree.WriteTo(Target);

        Assert.True(result.IsFailure);
        Assert.Contains($"'{absolute}'", result.Error);
        Assert.Empty(FilesInWorkspace());
    }

    [Fact]
    public async Task A_subcontainer_named_by_an_absolute_path_fails_and_writes_nothing()
    {
        var absolute = global::System.IO.Path.Combine(workspace, "abs");
        var tree = new RootContainer(
            [File("inside.txt")],
            [new Container(absolute, File("file.txt"))]);

        var result = await tree.WriteTo(Target);

        Assert.True(result.IsFailure);
        Assert.Contains($"'{absolute}/file.txt'", result.Error);
        Assert.Empty(FilesInWorkspace());
    }

    [Fact]
    public async Task A_nested_subcontainer_named_by_an_absolute_path_fails_and_writes_nothing()
    {
        var absolute = global::System.IO.Path.Combine(workspace, "abs");
        var tree = new RootContainer(
            [File("inside.txt")],
            [new Container("a", new Container(absolute, File("file.txt")))]);

        var result = await tree.WriteTo(Target);

        Assert.True(result.IsFailure);
        Assert.Contains($"'a/{absolute}/file.txt'", result.Error);
        Assert.Empty(FilesInWorkspace());
    }

    [Fact]
    public async Task A_nested_tree_whose_names_resolve_inside_is_written_in_full()
    {
        var tree = new RootContainer(
            [File("top.txt")],
            [
                new Container("a", File("x.txt"), new Container("b", File("y.txt"))),
                new Container(".", File("dot.txt")),
                new Container("c/../d", File("z.txt")),
            ]);

        var result = await tree.WriteTo(Target);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            new[] { "a/b/y.txt", "a/x.txt", "d/z.txt", "dot.txt", "top.txt" },
            FilesUnder(Target).Select(file => global::System.IO.Path.GetRelativePath(Target, file).Replace('\\', '/')).Order(StringComparer.Ordinal));
        Assert.Equal("y.txt", await global::System.IO.File.ReadAllTextAsync(global::System.IO.Path.Combine(Target, "a", "b", "y.txt")));
        Assert.Equal("z.txt", await global::System.IO.File.ReadAllTextAsync(global::System.IO.Path.Combine(Target, "d", "z.txt")));
    }

    public void Dispose()
    {
        Directory.Delete(workspace, true);
    }

    private static NamedByteSource File(string name) => new(name, ByteSource.FromString(global::System.IO.Path.GetFileName(name)));

    private string[] FilesInWorkspace() => FilesUnder(workspace);

    private static string[] FilesUnder(string directory) => Directory.GetFiles(directory, "*", SearchOption.AllDirectories);
}
