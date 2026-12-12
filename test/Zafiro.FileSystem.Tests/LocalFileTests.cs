using System.IO.Abstractions.TestingHelpers;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using Zafiro.DivineBytes;
using LocalFile = Zafiro.FileSystem.Local.File;

namespace Zafiro.FileSystem.Tests;

/// <summary>
/// <c>SetContents</c> of the local backend, on the file system its <c>IFileInfo</c> belongs to: the file gets the
/// whole source or stays as it was.
/// </summary>
public class LocalFileTests
{
    private const string Directory = "/data";
    private const string Destination = "/data/out.bin";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);
    private static readonly byte[] Previous = Enumerable.Range(0, 100).Select(i => (byte)i).ToArray();

    private readonly MockFileSystem fileSystem = new();

    public LocalFileTests()
    {
        fileSystem.AddFile(Destination, new MockFileData(Previous));
    }

    [Fact]
    public async Task A_successful_write_replaces_the_content_and_leaves_no_other_file()
    {
        var content = Enumerable.Range(0, 10_000).Select(i => (byte)(i * 7)).ToArray();

        var result = await File().SetContents(ByteSource.FromBytes(content).Rechunk(1000)).WaitAsync(Guard);

        result.IsSuccess.Should().BeTrue();
        fileSystem.File.ReadAllBytes(Destination).Should().Equal(content);
        Entries().Should().Equal(fileSystem.Path.GetFullPath(Destination));
    }

    [Fact]
    public async Task The_file_info_shows_the_new_file_after_a_successful_write()
    {
        var file = File();
        var before = file.FileInfo.Length;

        var result = await file.SetContents(ByteSource.FromBytes([1, 2, 3])).WaitAsync(Guard);

        result.IsSuccess.Should().BeTrue();
        before.Should().Be(Previous.Length);
        file.FileInfo.Length.Should().Be(3);
    }

    [Fact]
    public async Task A_source_that_fails_midway_keeps_the_previous_content_and_leaves_no_other_file()
    {
        var failing = ByteSource.FromObservable(Observable.Return<ReadOnlyMemory<byte>>(new byte[] { 1, 2, 3 }).Concat(Observable.Throw<ReadOnlyMemory<byte>>(new IOException("boom"))));

        var result = await File().SetContents(failing).WaitAsync(Guard);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Contain("boom");
        fileSystem.File.ReadAllBytes(Destination).Should().Equal(Previous);
        Entries().Should().Equal(fileSystem.Path.GetFullPath(Destination));
    }

    [Fact]
    public async Task A_write_cancelled_midway_keeps_the_previous_content_and_leaves_no_other_file()
    {
        var waits = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = ByteSource.FromObservable(Observable.Return<ReadOnlyMemory<byte>>(new byte[] { 1, 2, 3 })
            .Concat(Observable.Create<ReadOnlyMemory<byte>>(_ =>
            {
                waits.TrySetResult();
                return Disposable.Empty;
            })));
        using var cancellation = new CancellationTokenSource();

        var writing = File().SetContents(source, cancellation.Token);
        await waits.Task.WaitAsync(Guard);
        cancellation.Cancel();
        var result = await writing.WaitAsync(Guard);

        result.IsFailure.Should().BeTrue();
        fileSystem.File.ReadAllBytes(Destination).Should().Equal(Previous);
        Entries().Should().Equal(fileSystem.Path.GetFullPath(Destination));
    }

    private LocalFile File() => new(fileSystem.FileInfo.New(Destination));

    private string[] Entries() => fileSystem.Directory.GetFileSystemEntries(Directory);
}
