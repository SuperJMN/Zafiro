using System.Reactive.Disposables;
using System.Reactive.Linq;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Tests;

/// <summary>
/// <c>WriteTo(path)</c> and <c>WriteToSafe(path)</c> against a real directory: the destination gets the whole
/// source or stays as it was.
/// </summary>
public class WriteToPathTests : IDisposable
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);
    private static readonly byte[] Previous = Enumerable.Range(0, 100).Select(i => (byte)i).ToArray();

    private readonly string directory = Directory.CreateTempSubdirectory().FullName;

    public static TheoryData<PathWrite> Writes => new()
    {
        new PathWrite("WriteTo", (source, path, token) => source.WriteTo(path, cancellationToken: token)),
        new PathWrite("WriteToSafe", (source, path, token) => source.WriteToSafe(path, cancellationToken: token)),
    };

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task A_successful_write_leaves_the_whole_content_and_no_other_file(PathWrite write)
    {
        var content = Enumerable.Range(0, 10_000).Select(i => (byte)(i * 7)).ToArray();
        var path = InDirectory("out.bin");

        var result = await write.Run(ByteSource.FromBytes(content, 1000), path, default).WaitAsync(Guard);

        Assert.True(result.IsSuccess);
        Assert.Equal(content, await File.ReadAllBytesAsync(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(directory));
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task A_source_that_fails_midway_leaves_no_file_at_a_new_path(PathWrite write)
    {
        var path = InDirectory("out.bin");

        var result = await write.Run(FailsAfterThreeBytes(), path, default).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Contains("boom", result.Error);
        Assert.Empty(Directory.GetFileSystemEntries(directory));
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task A_source_that_fails_midway_keeps_the_content_of_an_existing_file(PathWrite write)
    {
        var path = InDirectory("out.bin");
        await File.WriteAllBytesAsync(path, Previous);

        var result = await write.Run(FailsAfterThreeBytes(), path, default).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Equal(Previous, await File.ReadAllBytesAsync(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(directory));
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task A_write_cancelled_midway_leaves_no_file_at_a_new_path(PathWrite write)
    {
        var path = InDirectory("out.bin");
        var (source, waits) = WaitsAfterThreeBytes();
        using var cancellation = new CancellationTokenSource();

        var writing = write.Run(source, path, cancellation.Token);
        await waits.WaitAsync(Guard);
        cancellation.Cancel();
        var result = await writing.WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Empty(Directory.GetFileSystemEntries(directory));
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task A_write_cancelled_midway_keeps_the_content_of_an_existing_file(PathWrite write)
    {
        var path = InDirectory("out.bin");
        await File.WriteAllBytesAsync(path, Previous);
        var (source, waits) = WaitsAfterThreeBytes();
        using var cancellation = new CancellationTokenSource();

        var writing = write.Run(source, path, cancellation.Token);
        await waits.WaitAsync(Guard);
        cancellation.Cancel();
        var result = await writing.WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Equal(Previous, await File.ReadAllBytesAsync(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(directory));
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task Missing_parent_directories_are_created(PathWrite write)
    {
        var path = InDirectory(global::System.IO.Path.Combine("a", "b", "out.bin"));

        var result = await write.Run(ByteSource.FromBytes([1, 2, 3]), path, default).WaitAsync(Guard);

        Assert.True(result.IsSuccess);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(path));
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task A_destination_with_a_name_near_the_longest_allowed_is_written(PathWrite write)
    {
        var path = InDirectory(new string('a', 250));

        var result = await write.Run(ByteSource.FromBytes([1, 2, 3]), path, default).WaitAsync(Guard);

        Assert.True(result.IsSuccess);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(path));
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task A_parent_that_cannot_be_created_fails_without_a_temporary_file_to_report(PathWrite write)
    {
        var parent = InDirectory("not-a-directory");
        await File.WriteAllBytesAsync(parent, Previous);

        var result = await write.Run(ByteSource.FromBytes([1, 2, 3]), global::System.IO.Path.Combine(parent, "out.bin"), default).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.DoesNotContain("temporary file", result.Error);
        Assert.Equal([parent], Directory.GetFileSystemEntries(directory));
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private string InDirectory(string relative) => global::System.IO.Path.Combine(directory, relative);

    private static IByteSource FailsAfterThreeBytes() =>
        new ByteSource(Observable.Return(new byte[] { 1, 2, 3 }).Concat(Observable.Throw<byte[]>(new IOException("boom"))));

    public sealed record PathWrite(string Name, Func<IByteSource, string, CancellationToken, Task<Result>> Run)
    {
        public override string ToString() => Name;
    }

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
