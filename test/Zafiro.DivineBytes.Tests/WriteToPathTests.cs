using System.Reactive.Disposables;
using System.Reactive.Linq;

namespace Zafiro.DivineBytes.Tests;

/// <summary>
/// <c>WriteTo(path)</c> against a real directory: the destination gets the whole
/// source or stays as it was.
/// </summary>
public class WriteToPathTests : IDisposable
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);
    private static readonly byte[] Previous = Enumerable.Range(0, 100).Select(i => (byte)i).ToArray();

    private readonly string directory = Directory.CreateTempSubdirectory().FullName;

    [Fact]
    public async Task A_successful_write_leaves_the_whole_content_and_no_other_file()
    {
        var content = Enumerable.Range(0, 10_000).Select(i => (byte)(i * 7)).ToArray();
        var path = InDirectory("out.bin");

        var result = await ByteSource.FromBytes(content, 1000).WriteTo(path).WaitAsync(Guard);

        Assert.True(result.IsSuccess);
        Assert.Equal(content, await File.ReadAllBytesAsync(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(directory));
    }

    [Fact]
    public async Task A_source_that_fails_midway_leaves_no_file_at_a_new_path()
    {
        var path = InDirectory("out.bin");

        var result = await FailsAfterThreeBytes().WriteTo(path).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Contains("boom", result.Error);
        Assert.Empty(Directory.GetFileSystemEntries(directory));
    }

    [Fact]
    public async Task A_source_that_fails_midway_keeps_the_content_of_an_existing_file()
    {
        var path = InDirectory("out.bin");
        await File.WriteAllBytesAsync(path, Previous);

        var result = await FailsAfterThreeBytes().WriteTo(path).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Equal(Previous, await File.ReadAllBytesAsync(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(directory));
    }

    [Fact]
    public async Task A_write_cancelled_midway_leaves_no_file_at_a_new_path()
    {
        var path = InDirectory("out.bin");
        var (source, waits) = WaitsAfterThreeBytes();
        using var cancellation = new CancellationTokenSource();

        var writing = source.WriteTo(path, cancellationToken: cancellation.Token);
        await waits.WaitAsync(Guard);
        cancellation.Cancel();
        var result = await writing.WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Empty(Directory.GetFileSystemEntries(directory));
    }

    [Fact]
    public async Task A_write_cancelled_midway_keeps_the_content_of_an_existing_file()
    {
        var path = InDirectory("out.bin");
        await File.WriteAllBytesAsync(path, Previous);
        var (source, waits) = WaitsAfterThreeBytes();
        using var cancellation = new CancellationTokenSource();

        var writing = source.WriteTo(path, cancellationToken: cancellation.Token);
        await waits.WaitAsync(Guard);
        cancellation.Cancel();
        var result = await writing.WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Equal(Previous, await File.ReadAllBytesAsync(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(directory));
    }

    [Fact]
    public async Task Missing_parent_directories_are_created()
    {
        var path = InDirectory(global::System.IO.Path.Combine("a", "b", "out.bin"));

        var result = await ByteSource.FromBytes([1, 2, 3]).WriteTo(path).WaitAsync(Guard);

        Assert.True(result.IsSuccess);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task A_destination_with_a_name_near_the_longest_allowed_is_written()
    {
        var path = InDirectory(new string('a', 250));

        var result = await ByteSource.FromBytes([1, 2, 3]).WriteTo(path).WaitAsync(Guard);

        Assert.True(result.IsSuccess);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task A_parent_that_cannot_be_created_fails_without_a_temporary_file_to_report()
    {
        var parent = InDirectory("not-a-directory");
        await File.WriteAllBytesAsync(parent, Previous);

        var result = await ByteSource.FromBytes([1, 2, 3]).WriteTo(global::System.IO.Path.Combine(parent, "out.bin")).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.DoesNotContain("temporary file", result.Error);
        Assert.Equal([parent], Directory.GetFileSystemEntries(directory));
    }

    [Fact]
    public async Task A_write_in_flight_keeps_its_temporary_file_in_the_given_directory()
    {
        var path = InDirectory(global::System.IO.Path.Combine("keys", "out.bin"));
        var staging = InDirectory("staging");
        var (source, waits) = WaitsAfterThreeBytes();
        using var cancellation = new CancellationTokenSource();

        var writing = source.WriteTo(path, staging, cancellationToken: cancellation.Token);
        await waits.WaitAsync(Guard);
        var inFlight = Directory.GetFiles(directory, "*", SearchOption.AllDirectories);
        cancellation.Cancel();
        await writing.WaitAsync(Guard);

        Assert.Equal(staging, global::System.IO.Path.GetDirectoryName(Assert.Single(inFlight)));
    }

    [Fact]
    public async Task A_write_with_a_temporary_directory_replaces_the_destination_and_leaves_that_directory_empty()
    {
        var path = InDirectory("out.bin");
        var staging = InDirectory("staging");
        await File.WriteAllBytesAsync(path, Previous);

        var result = await ByteSource.FromBytes([1, 2, 3]).WriteTo(path, staging).WaitAsync(Guard);

        Assert.True(result.IsSuccess);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(path));
        Assert.Empty(Directory.GetFileSystemEntries(staging));
    }

    [Fact]
    public async Task A_failed_write_with_a_temporary_directory_keeps_the_destination_and_leaves_that_directory_empty()
    {
        var path = InDirectory("out.bin");
        var staging = InDirectory("staging");
        await File.WriteAllBytesAsync(path, Previous);

        var result = await FailsAfterThreeBytes().WriteTo(path, staging).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Equal(Previous, await File.ReadAllBytesAsync(path));
        Assert.Empty(Directory.GetFileSystemEntries(staging));
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private string InDirectory(string relative) => global::System.IO.Path.Combine(directory, relative);

    private static IByteSource FailsAfterThreeBytes() =>
        new ByteSource(Observable.Return(new byte[] { 1, 2, 3 }).Concat(Observable.Throw<byte[]>(new IOException("boom"))));

    /// <summary>A source that emits three bytes and then waits forever, with the task that ends when it waits.</summary>
    private static (IByteSource Source, Task Waits) WaitsAfterThreeBytes()
    {
        var waits = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var chunks = Observable.Return(new byte[] { 1, 2, 3 })
            .Concat(Observable.Create<byte[]>(_ =>
            {
                waits.TrySetResult();
                return Disposable.Empty;
            }));

        return (new ByteSource(chunks), waits.Task);
    }
}
