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
}
