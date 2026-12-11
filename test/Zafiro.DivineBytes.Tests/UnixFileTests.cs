using System.Text;
using Zafiro.DivineBytes.Unix;

namespace Zafiro.DivineBytes.Tests;

public class UnixFileTests
{
    [Theory]
    [InlineData(Permission.None)]
    [InlineData(Permission.OwnerWrite)]
    public async Task Exposes_the_bytes_of_the_wrapped_source_whatever_its_permissions(Permission permissions)
    {
        var inner = new Resource("secret.txt", ByteSource.FromString("payload", Encoding.UTF8));
        var file = new UnixFile(inner, permissions, 0);

        var bytes = await file.ReadAll();

        Assert.True(bytes.IsSuccess);
        Assert.Equal(Encoding.UTF8.GetBytes("payload"), bytes.Value);
    }

    [Theory]
    [InlineData(Permission.None)]
    [InlineData(Permission.OwnerWrite)]
    public void Exposes_the_length_of_the_wrapped_source_whatever_its_permissions(Permission permissions)
    {
        var inner = new Resource("secret.txt", ByteSource.FromString("payload", Encoding.UTF8));
        var file = new UnixFile(inner, permissions, 0);

        Assert.Equal(inner.Length, file.Length);
    }
}
