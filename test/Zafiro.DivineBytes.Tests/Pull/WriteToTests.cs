using System.IO.Abstractions;
using System.Runtime.CompilerServices;

namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>
/// <c>WriteTo</c> a stream: each write is awaited before the next chunk is asked for, the first failure ends the
/// write, and the result arrives once the source is released.
/// </summary>
public class WriteToTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private const string WriteFailure = "the destination failed";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Writes_every_byte_and_leaves_the_destination_open()
    {
        var probe = new Probe(Text);
        using var destination = new MemoryStream();

        var result = await StreamSource(probe).WriteTo(destination).WaitAsync(Guard);

        Assert.True(result.IsSuccess);
        Assert.Equal(probe.Content, destination.ToArray());
        Assert.True(destination.CanWrite);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task Writes_nothing_for_an_empty_source()
    {
        using var destination = new MemoryStream();

        var result = await ByteSource.Empty.WriteTo(destination).WaitAsync(Guard);

        Assert.True(result.IsSuccess);
        Assert.Empty(destination.ToArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(6)]
    public async Task A_failing_write_is_the_failure_once_the_source_is_released_and_nothing_is_written_after_it(int failingWrite)
    {
        var probe = new Probe(Text);
        var destination = new FailingDestination(failingWrite);

        var result = await StreamSource(probe).WriteTo(destination).WaitAsync(Guard);

        Assert.Equal((false, WriteFailure), (result.IsSuccess, result.IsFailure ? result.Error : null));
        Assert.Equal(failingWrite, destination.Writes);
        Assert.Equal((1, 1), (probe.Opened, probe.Released));
    }

    [Fact]
    public async Task A_failing_source_is_the_failure_once_it_is_released()
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);
        using var destination = new MemoryStream();

        var result = await StreamSource(probe).WriteTo(destination).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Contains(Probe.Failure, result.Error);
        Assert.Equal(probe.Content[..Probe.ChunkSize], destination.ToArray());
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task A_source_that_fails_while_it_opens_is_the_failure_once_what_it_opened_is_released()
    {
        var probe = new Probe(Text);
        using var destination = new MemoryStream();

        var result = await ByteSource.Using(probe.OpenLeaseAsync, _ => throw new IOException(Probe.Failure)).WriteTo(destination).WaitAsync(Guard);

        Assert.Equal(Probe.Failure, result.Error);
        Assert.Empty(destination.ToArray());
        Assert.Equal((1, 1), (probe.Opened, probe.Released));
    }

    [Fact]
    public async Task A_write_cancelled_while_the_source_waits_is_the_failure_once_the_source_is_released()
    {
        var gate = new Gate();
        using var destination = new MemoryStream();
        using var cancellation = new CancellationTokenSource();

        var writing = ByteSource.FromStreamFactory(() => gate).WriteTo(destination, cancellation.Token);
        await gate.Waiting.WaitAsync(Guard);
        cancellation.Cancel();
        var result = await writing.WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.True(gate.Disposed);
    }

    [Fact]
    public async Task A_chunk_that_takes_longer_than_the_timeout_is_the_failure_once_the_source_is_released()
    {
        var gate = new Gate();
        using var destination = new MemoryStream();

        var result = await ByteSource.FromStreamFactory(() => gate).Timeout(TimeSpan.FromMilliseconds(50)).WriteTo(destination).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Contains("00:00:00.05", result.Error);
        Assert.True(gate.Disposed);
    }

    [Fact]
    public async Task A_cancelled_write_is_the_failure_once_the_source_is_released_and_nothing_is_written_after_it()
    {
        var probe = new Probe(Text);
        var destination = new WaitingDestination();
        using var cancellation = new CancellationTokenSource();

        var writing = StreamSource(probe).WriteTo(destination, cancellation.Token);
        await destination.Waiting.WaitAsync(Guard);
        cancellation.Cancel();
        var result = await writing.WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Equal(1, destination.Writes);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task A_token_cancelled_before_the_call_writes_nothing_and_releases_what_it_opened()
    {
        var probe = new Probe(Text);
        using var destination = new MemoryStream();

        var result = await StreamSource(probe).WriteTo(destination, new CancellationToken(canceled: true)).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Empty(destination.ToArray());
        Assert.Equal(probe.Opened, probe.Released);
    }

    private static IByteSource StreamSource(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize);

    /// <summary>A destination whose write number <c>failingWrite</c> throws.</summary>
    private sealed class FailingDestination(int failingWrite) : MemoryStream
    {
        public int Writes { get; private set; }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Writes++;
            return Writes == failingWrite ? ValueTask.FromException(new IOException(WriteFailure)) : base.WriteAsync(buffer, cancellationToken);
        }
    }

    /// <summary>A destination whose writes wait until they are cancelled.</summary>
    private sealed class WaitingDestination : MemoryStream
    {
        private readonly TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Writes { get; private set; }

        public Task Waiting => waiting.Task;

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Writes++;
            waiting.TrySetResult();
            await Task.Delay(global::System.Threading.Timeout.Infinite, cancellationToken);
        }
    }
}

/// <summary>
/// <c>WriteTo</c> a path against a real directory: the destination gets the whole source or stays as it was, and
/// no temporary file is left.
/// </summary>
public class WriteToPathTests : IDisposable
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);
    private static readonly byte[] Previous = Enumerable.Range(0, 100).Select(i => (byte)i).ToArray();

    private readonly string directory = Directory.CreateTempSubdirectory().FullName;

    [Fact]
    public async Task A_successful_write_leaves_the_whole_content_and_no_other_file()
    {
        var content = Enumerable.Range(0, 200_000).Select(i => (byte)(i * 7)).ToArray();
        var path = InDirectory("out.bin");

        var result = await ByteSource.FromBytes(content).WriteTo(path).WaitAsync(Guard);

        Assert.True(result.IsSuccess);
        Assert.Equal(content, await File.ReadAllBytesAsync(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(directory));
    }

    [Fact]
    public async Task An_empty_source_writes_an_empty_file()
    {
        var path = InDirectory("out.bin");
        await File.WriteAllBytesAsync(path, Previous);

        var result = await ByteSource.Empty.WriteTo(path).WaitAsync(Guard);

        Assert.True(result.IsSuccess);
        Assert.Empty(await File.ReadAllBytesAsync(path));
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
    public async Task A_source_that_fails_before_its_first_chunk_creates_nothing()
    {
        var path = InDirectory(global::System.IO.Path.Combine("a", "b", "out.bin"));

        var result = await ByteSource.Failed("boom").WriteTo(path).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Empty(Directory.GetFileSystemEntries(directory));
    }

    [Fact]
    public async Task A_write_cancelled_midway_leaves_no_file_at_a_new_path()
    {
        var path = InDirectory("out.bin");
        var (source, waits) = WaitsAfterThreeBytes();
        using var cancellation = new CancellationTokenSource();

        var writing = source.WriteTo(path, cancellation.Token);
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

        var writing = source.WriteTo(path, cancellation.Token);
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
    public async Task A_path_that_is_a_directory_fails_and_leaves_the_directory_as_it_was()
    {
        var path = InDirectory("a-directory");
        Directory.CreateDirectory(path);

        var result = await ByteSource.FromBytes([1, 2, 3]).WriteTo(path).WaitAsync(Guard);

        Assert.True(result.IsFailure);
        Assert.Empty(Directory.GetFileSystemEntries(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(directory));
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

        var writing = source.WriteTo(path, staging, cancellation.Token);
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

    [Fact]
    public async Task A_write_to_a_file_info_writes_it_and_refreshes_it()
    {
        var destination = new FileSystem().FileInfo.New(InDirectory("out.bin"));

        var result = await ByteSource.FromBytes([1, 2, 3]).WriteTo(destination).WaitAsync(Guard);

        Assert.True(result.IsSuccess);
        Assert.Equal((true, 3L), (destination.Exists, destination.Length));
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(destination.FullName));
    }

    [Fact]
    public async Task Sink_ToFile_is_what_WriteTo_a_path_runs()
    {
        var path = InDirectory("out.bin");

        var result = await ByteSource.FromBytes([1, 2, 3]).Run(Sink.ToFile(path)).WaitAsync(Guard);

        Assert.True(result.IsSuccess);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(path));
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private string InDirectory(string relative) => global::System.IO.Path.Combine(directory, relative);

    private static IByteSource FailsAfterThreeBytes() => ByteSource.FromChunks(ThreeBytesThenFailure);

    /// <summary>A source that yields three bytes and then waits until it is cancelled, with the task that ends when it waits.</summary>
    private static (IByteSource Source, Task Waits) WaitsAfterThreeBytes()
    {
        var waits = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return (ByteSource.FromChunks(cancellationToken => ThreeBytesThenWait(waits, cancellationToken)), waits.Task);
    }

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> ThreeBytesThenFailure([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return new byte[] { 1, 2, 3 };
        await Task.Yield();
        throw new IOException("boom");
    }

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> ThreeBytesThenWait(TaskCompletionSource waits, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return new byte[] { 1, 2, 3 };
        waits.TrySetResult();
        await Task.Delay(global::System.Threading.Timeout.Infinite, cancellationToken);
    }
}
