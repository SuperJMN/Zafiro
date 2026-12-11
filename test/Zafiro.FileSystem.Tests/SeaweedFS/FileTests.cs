using System.Text;
using Moq;
using Zafiro.DivineBytes;
using Zafiro.FileSystem.SeaweedFS.Filer.Client;
using SeaweedFile = Zafiro.FileSystem.SeaweedFS.File;

namespace Zafiro.FileSystem.Tests.SeaweedFS;

public class FileTests
{
    private const string FilePath = "dir/file.txt";
    private static readonly byte[] Content = Encoding.UTF8.GetBytes("stored in SeaweedFS");

    [Fact]
    public async Task GetContents_downloads_nothing_until_the_source_is_read()
    {
        var downloads = 0;
        var file = new SeaweedFile(FilePath, Filer(() =>
        {
            downloads++;
            return Stored();
        }));

        var contents = await file.GetContents();

        contents.IsSuccess.Should().BeTrue();
        downloads.Should().Be(0);
    }

    [Fact]
    public async Task GetContents_returns_a_source_that_can_be_read_twice()
    {
        var file = new SeaweedFile(FilePath, Filer(Stored));
        var source = (await file.GetContents()).Value;

        var first = await source.ReadAll();
        var second = await source.ReadAll();

        first.Value.Should().Equal(Content);
        second.Value.Should().Equal(Content);
    }

    [Fact]
    public async Task A_download_that_fails_is_a_failed_read_with_its_error()
    {
        var file = new SeaweedFile(FilePath, Filer(() => Result.Failure<Stream>("the filer is down")));
        var source = (await file.GetContents()).Value;

        var read = await source.ReadAll();

        read.Error.Should().Contain("the filer is down");
    }

    private static Result<Stream> Stored() => new MemoryStream(Content, writable: false);

    private static ISeaweedFS Filer(Func<Result<Stream>> download)
    {
        var filer = new Mock<ISeaweedFS>();
        filer.Setup(f => f.GetFileMetadata(FilePath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success(new FileMetadata()));
        filer.Setup(f => f.GetFileContents(FilePath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(download);
        return filer.Object;
    }
}
