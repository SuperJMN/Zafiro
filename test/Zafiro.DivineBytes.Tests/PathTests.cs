namespace Zafiro.DivineBytes.Tests;

public class PathTests
{
    [Theory]
    [InlineData("a/b/c", "a/x", "../b/c")]
    [InlineData("a/b/c/d", "a/x", "../b/c/d")]
    [InlineData("a/b/c/d", "a/x/y", "../../b/c/d")]
    [InlineData("a/b", "a/x", "../b")]
    [InlineData("a/b/c", "a", "b/c")]
    [InlineData("a", "a/b/c", "../..")]
    [InlineData("a/b", "a/b", "")]
    [InlineData("a/b/c", "x/y/z", "../../../a/b/c")]
    public void MakeRelativeTo_climbs_from_relativeTo_and_keeps_the_order_of_path(string path, string relativeTo, string expected)
    {
        var relative = new Path(path).MakeRelativeTo(new Path(relativeTo));

        Assert.Equal(expected, relative.ToString());
    }

    [Fact]
    public void MakeRelativeTo_the_empty_path_returns_the_path_unchanged()
    {
        var path = new Path("a/b/c");

        var relative = path.MakeRelativeTo(Path.Empty);

        Assert.Equal(path, relative);
    }

    [Fact]
    public void Empty_path_made_relative_to_a_path_climbs_out_of_every_fragment()
    {
        var relative = Path.Empty.MakeRelativeTo(new Path("a/b"));

        Assert.Equal(new Path("../.."), relative);
    }

    public static TheoryData<Path> EmptyPaths => new()
    {
        new Path(""),
        (Path)"",
        Path.Empty,
        new Path("/"),
    };

    [Theory]
    [MemberData(nameof(EmptyPaths))]
    public void Every_empty_path_is_the_empty_path_with_no_fragments(Path empty)
    {
        Assert.Equal(Path.Empty, empty);
        Assert.Empty(empty.RouteFragments);
    }

    [Theory]
    [MemberData(nameof(EmptyPaths))]
    public void Every_empty_path_behaves_as_the_empty_path(Path empty)
    {
        Assert.Equal("a", empty.Combine("a").ToString());
        Assert.Equal("", empty.Name());
        Assert.True(empty.Parent().HasNoValue);
        Assert.Empty(empty.Parents());
        Assert.Equal("a/b/c", new Path("a/b/c").MakeRelativeTo(empty).ToString());
        Assert.Equal("../..", empty.MakeRelativeTo(new Path("a/b")).ToString());
    }

    [Theory]
    [InlineData("a//b")]
    [InlineData("/a/b")]
    [InlineData("a/b/")]
    public void A_string_with_empty_segments_drops_them(string path)
    {
        var parsed = new Path(path);

        Assert.Equal(new Path("a/b"), parsed);
        Assert.Equal(["a", "b"], parsed.RouteFragments);
    }

    [Fact]
    public void The_implicit_conversion_from_a_string_drops_empty_segments()
    {
        Path path = "/a//b/";

        Assert.Equal(["a", "b"], path.RouteFragments);
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("")]
    public void The_fragments_constructor_rejects_a_fragment_that_is_empty_or_holds_the_separator(string fragment)
    {
        Assert.Throws<ArgumentException>(() => new Path(["a", fragment]));
    }

    [Fact]
    public void NameWithoutExtension_of_the_empty_path_is_empty_like_its_name()
    {
        Assert.Equal("", Path.Empty.NameWithoutExtension());
    }

    [Theory]
    [InlineData("dir/file.tar.gz", "file.tar")]
    [InlineData("dir/file", "file")]
    public void NameWithoutExtension_drops_the_last_extension_of_the_name(string path, string expected)
    {
        Assert.Equal(expected, new Path(path).NameWithoutExtension());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a//b")]
    [InlineData("/a")]
    [InlineData("a/")]
    public void Create_rejects_a_blank_path_and_one_with_empty_segments(string path)
    {
        Assert.True(Path.Create(path).IsFailure);
    }

    [Fact]
    public void Create_accepts_a_valid_path()
    {
        var created = Path.Create("a/b");

        Assert.True(created.IsSuccess);
        Assert.Equal(["a", "b"], created.Value.RouteFragments);
    }
}
