using System.Collections.Immutable;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Tests;

public class DirectoryTreeTests
{
    public static TheoryData<string[], string> ConflictingKeys => new()
    {
        { ["a", "a/b"], "'a'" },
        { ["a/b", "a"], "'a'" },
        { ["a", "/a"], "'a'" },
        { ["x/y", "x//y"], "'x/y'" },
        { ["a/b", "a/b/c"], "'a/b'" },
        { ["../evil"], "'../evil'" },
        { ["a/./b"], "'a/./b'" },
        { ["a/.."], "'a/..'" },
        { ["a/ /b"], "'a/ /b'" },
    };

    [Theory]
    [MemberData(nameof(ConflictingKeys))]
    public void Conflicting_keys_fail_naming_the_path(string[] keys, string expectedInMessage)
    {
        var pairs = keys.Select(key => Pair(key, key));

        var tree = pairs.ToDirectoryTree();

        Assert.True(tree.IsFailure);
        Assert.Contains(expectedInMessage, tree.Error);
    }

    [Theory]
    [MemberData(nameof(ConflictingKeys))]
    public void Conflicting_keys_fail_as_root_container(string[] keys, string expectedInMessage)
    {
        var pairs = keys.Select(key => Pair(key, key));

        var root = pairs.ToRootContainer();

        Assert.True(root.IsFailure);
        Assert.Contains(expectedInMessage, root.Error);
    }

    [Fact]
    public void The_same_key_twice_fails_naming_the_path()
    {
        var pairs = new[] { Pair("docs/readme.txt", "one"), Pair("docs/readme.txt", "two") };

        var tree = pairs.ToDirectoryTree();

        Assert.True(tree.IsFailure);
        Assert.Contains("'docs/readme.txt'", tree.Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("//")]
    public void A_key_without_segments_fails(string key)
    {
        var tree = new[] { Pair(key, "lost") }.ToDirectoryTree();

        Assert.True(tree.IsFailure);
        Assert.Contains($"'{key}'", tree.Error);
    }

    [Fact]
    public async Task Nested_paths_build_the_tree()
    {
        var files = new Dictionary<string, IByteSource>
        {
            ["readme.txt"] = ByteSource.FromString("read me"),
            ["/docs/guide.txt"] = ByteSource.FromString("guide"),
            ["docs/api/index.html"] = ByteSource.FromString("api"),
            ["src//main.cs"] = ByteSource.FromString("main"),
        };

        var tree = files.ToDirectoryTree();

        Assert.True(tree.IsSuccess, tree.IsFailure ? tree.Error : "");
        RootContainer root = tree.Value;
        Assert.Equal(["readme.txt"], root.Resources.Select(r => r.Name));
        Assert.Equal(["docs", "src"], root.Subcontainers.Select(c => c.Name));
        var docs = root.Subcontainers.Single(c => c.Name == "docs");
        Assert.Equal(["guide.txt"], docs.Resources.Select(r => r.Name));
        Assert.Equal(["api"], docs.Subcontainers.Select(c => c.Name));
        var api = docs.Subcontainers.Single();
        Assert.Equal(["index.html"], api.Resources.Select(r => r.Name));
        Assert.Empty(api.Subcontainers);
        Assert.Equal(
            new[] { ("docs/api/index.html", "api"), ("docs/guide.txt", "guide"), ("readme.txt", "read me"), ("src/main.cs", "main") },
            await Contents(root));
    }

#pragma warning disable CS0618 // The obsolete overload keeps working until it is removed
    [Fact]
    public async Task The_obsolete_root_name_builds_the_tree_as_a_container_of_that_name()
    {
        var files = new[] { Pair("readme.txt", "read me"), Pair("docs/guide.txt", "guide") };

        var tree = files.ToDirectoryTree("site");

        Assert.True(tree.IsSuccess, tree.IsFailure ? tree.Error : "");
        Container site = tree.Value;
        Assert.Equal("site", site.Name);
        Assert.Equal(new[] { ("docs/guide.txt", "guide"), ("readme.txt", "read me") }, await Contents(site));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void The_obsolete_root_name_fails_when_blank(string rootName)
    {
        var tree = new[] { Pair("readme.txt", "read me") }.ToDirectoryTree(rootName);

        Assert.True(tree.IsFailure);
        Assert.Contains("root name", tree.Error);
    }

    [Fact]
    public void The_obsolete_root_name_keeps_the_failure_of_an_invalid_key()
    {
        var tree = new[] { Pair("a/../b", "lost") }.ToDirectoryTree("site");

        Assert.True(tree.IsFailure);
        Assert.Contains("'a/../b'", tree.Error);
    }
#pragma warning restore CS0618

    [Fact]
    public void A_file_may_have_a_blank_name()
    {
        var tree = new[] { Pair("a/ ", "blank") }.ToDirectoryTree();

        Assert.True(tree.IsSuccess, tree.IsFailure ? tree.Error : "");
        Assert.Equal([" "], tree.Value.Subcontainers.Single().Resources.Select(r => r.Name));
    }

    [Fact]
    public void An_empty_input_builds_an_empty_root()
    {
        var empty = new Dictionary<string, IByteSource>();

        var tree = empty.ToDirectoryTree();
        var root = empty.ToRootContainer();

        Assert.True(tree.IsSuccess);
        Assert.Empty(tree.Value.Resources);
        Assert.Empty(tree.Value.Subcontainers);
        Assert.True(root.IsSuccess);
        Assert.Empty(root.Value.Resources);
        Assert.Empty(root.Value.Subcontainers);
    }

    [Fact]
    public async Task Dictionaries_and_sequences_of_pairs_build_the_same_tree()
    {
        var dictionary = new Dictionary<string, IByteSource>
        {
            ["a.txt"] = ByteSource.FromString("a"),
            ["b/c.txt"] = ByteSource.FromString("c"),
        };
        IReadOnlyDictionary<string, IByteSource> readOnly = dictionary;
        var immutable = dictionary.ToImmutableDictionary();
        var pairs = dictionary.Select(pair => pair);
        var expected = new[] { ("a.txt", "a"), ("b/c.txt", "c") };

        Assert.Equal(expected, await Contents(dictionary.ToDirectoryTree().Value));
        Assert.Equal(expected, await Contents(readOnly.ToDirectoryTree().Value));
        Assert.Equal(expected, await Contents(immutable.ToDirectoryTree().Value));
        Assert.Equal(expected, await Contents(pairs.ToDirectoryTree().Value));
        Assert.Equal(expected, await Contents(dictionary.ToRootContainer().Value));
        Assert.Equal(expected, await Contents(readOnly.ToRootContainer().Value));
        Assert.Equal(expected, await Contents(immutable.ToRootContainer().Value));
        Assert.Equal(expected, await Contents(pairs.ToRootContainer().Value));
    }

    private static KeyValuePair<string, IByteSource> Pair(string key, string content)
    {
        return new KeyValuePair<string, IByteSource>(key, ByteSource.FromString(content));
    }

    private static async Task<(string Path, string Content)[]> Contents(IContainer container)
    {
        var contents = new List<(string, string)>();
        foreach (var resource in container.ResourcesWithPathsRecursive().OrderBy(r => r.FullPath().ToString(), StringComparer.Ordinal))
        {
            var text = await resource.ReadAllText();
            contents.Add((resource.FullPath().ToString(), text.Value));
        }

        return contents.ToArray();
    }
}
