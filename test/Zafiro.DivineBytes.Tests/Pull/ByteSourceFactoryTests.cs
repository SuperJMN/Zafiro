using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>What is particular to one pull factory; what they share is in <see cref="ByteSourceContractTests"/>.</summary>
public class ByteSourceFactoryTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task FromBytes_yields_slices_of_the_array_of_at_most_the_default_chunk_size()
    {
        var bytes = new byte[2 * ByteSource.DefaultChunkSize + 1];
        Random.Shared.NextBytes(bytes);

        var chunks = await Reads.Chunks(ByteSource.FromBytes(bytes));

        Assert.Equal([ByteSource.DefaultChunkSize, ByteSource.DefaultChunkSize, 1], chunks.Select(chunk => chunk.Length));
        Assert.Equal(bytes, Reads.Bytes(chunks));
        Assert.All(chunks, chunk => Assert.Same(bytes, ArrayOf(chunk)));
    }

    public static TheoryData<string, string> LongTexts
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var encoding in new[] { "utf-8", "utf-16", "utf-16BE", "utf-32", "us-ascii", "iso-8859-1" })
            {
                data.Add(encoding, "a" + string.Concat(Enumerable.Repeat("\U0001F600\u20AC", 40_000)));
                data.Add(encoding, new string('a', ByteSource.DefaultChunkSize - 1) + "\U0001F600" + "b");
                data.Add(encoding, new string('a', ByteSource.DefaultChunkSize / 2 - 1) + "\U0001F600" + "b");
                data.Add(encoding, new string('a', ByteSource.DefaultChunkSize - 1) + "\uD83D" + "b");
                data.Add(encoding, new string('a', ByteSource.DefaultChunkSize) + "\uDE00" + "b");
                data.Add(encoding, new string('\uD83D', 3 * ByteSource.DefaultChunkSize));
                data.Add(encoding, new string('a', ByteSource.DefaultChunkSize) + "\U0001F600");
                data.Add(encoding, new string('a', ByteSource.DefaultChunkSize - 1) + "\U0001F600");
                data.Add(encoding, new string('a', ByteSource.DefaultChunkSize) + "\uD83D");
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(LongTexts))]
    public async Task FromString_encodes_a_long_text_as_its_encoding_encodes_it_whole(string encodingName, string text)
    {
        var encoding = Encoding.GetEncoding(encodingName);
        var source = ByteSource.FromString(text, encoding);

        var chunks = await Reads.Chunks(source);

        Assert.Equal(encoding.GetBytes(text), Reads.Bytes(chunks));
        Assert.Equal(encoding.GetByteCount(text), source.Length.Value);
        Assert.All(chunks, chunk => Assert.InRange(chunk.Length, 1, ByteSource.DefaultChunkSize));
    }

    [Fact]
    public async Task FromString_of_an_empty_text_yields_nothing()
    {
        var chunks = await Reads.Chunks(ByteSource.FromString(""));

        Assert.Empty(chunks);
    }

    [Fact]
    public async Task FromString_writes_a_replacement_longer_than_what_is_left_of_a_chunk()
    {
        var encoding = Encoding.GetEncoding("us-ascii", new EncoderReplacementFallback("<?>"), DecoderFallback.ReplacementFallback);
        var text = new string('a', ByteSource.DefaultChunkSize - 1) + "\U0001F600";
        var source = ByteSource.FromString(text, encoding);

        var read = await Reads.All(source);

        Assert.Equal(encoding.GetBytes(text), read);
        Assert.Equal(read.LongLength, source.Length.Value);
    }

    [Fact]
    public async Task FromString_fills_its_chunks()
    {
        var source = ByteSource.FromString(new string('a', 2 * ByteSource.DefaultChunkSize + 1));

        var chunks = await Reads.Chunks(source);

        Assert.Equal([ByteSource.DefaultChunkSize, ByteSource.DefaultChunkSize, 1], chunks.Select(chunk => chunk.Length));
    }

    [Fact]
    public async Task FromString_uses_the_encoding_it_is_given_without_a_preamble()
    {
        const string text = "Añil";
        var source = ByteSource.FromString(text, Encoding.Unicode);

        var read = await Reads.All(source);

        Assert.Equal(Encoding.Unicode.GetBytes(text), read);
        Assert.Equal(read.LongLength, source.Length.Value);
    }

    [Fact]
    public async Task FromWriter_serves_more_reads_of_a_writer_that_writes_synchronously_than_the_pool_has_threads()
    {
        ThreadPool.GetMinThreads(out var poolThreads, out _);
        byte[] piece = [1, 2, 3];
        var source = ByteSource.FromWriter((destination, _) =>
        {
            Enumerable.Range(0, 20).ToList().ForEach(_ => destination.Write(piece));
            return Task.FromResult(Result.Success());
        });

        var reads = await Task.WhenAll(Enumerable.Range(0, 4 * poolThreads).Select(_ => Reads.All(source)));

        Assert.All(reads, read => Assert.Equal(60, read.Length));
    }

    [Fact]
    public async Task Using_does_not_use_a_resource_that_arrives_once_the_read_is_cancelled()
    {
        var probe = new Probe("content", opensWhenLetOpen: true);
        var used = false;
        var source = ByteSource.Using(probe.OpenLeaseAsync, lease =>
        {
            used = true;
            return lease.Content;
        });
        using var cancellation = new CancellationTokenSource();

        var read = Reads.Failure(source, cancellation.Token);
        cancellation.Cancel();
        probe.LetOpen();
        var failure = await read;

        Assert.IsAssignableFrom<OperationCanceledException>(failure);
        Assert.False(used);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task FromWriter_hands_over_one_chunk_at_a_time_and_a_read_that_stops_cancels_the_writer_and_waits_for_it()
    {
        var entersTheSecondWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writesCompleted = 0;
        var cancelled = false;
        var ended = false;
        var source = ByteSource.FromWriter(async (destination, cancellationToken) =>
        {
            try
            {
                await destination.WriteAsync(new byte[] { 1 }, cancellationToken);
                writesCompleted++;
                entersTheSecondWrite.SetResult();
                await destination.WriteAsync(new byte[] { 2 }, cancellationToken);
                writesCompleted++;
                return Result.Success();
            }
            catch (OperationCanceledException)
            {
                cancelled = cancellationToken.IsCancellationRequested;
                throw;
            }
            finally
            {
                ended = true;
            }
        });

        await using (var read = source.Chunks.GetAsyncEnumerator())
        {
            Assert.True(await read.MoveNextAsync().AsTask().WaitAsync(Guard));
            await entersTheSecondWrite.Task.WaitAsync(Guard);
        }

        Assert.Equal(1, writesCompleted);
        Assert.True(cancelled);
        Assert.True(ended);
    }

    public static TheoryData<Named<Func<byte[], IByteSource>>> StreamFactoriesGivenAnInt => new(
    [
        new Named<Func<byte[], IByteSource>>("FromStreamFactory", content => ByteSource.FromStreamFactory(() => new MemoryStream(content), 4096)),
        new Named<Func<byte[], IByteSource>>("FromAsyncStreamFactory", content => ByteSource.FromAsyncStreamFactory(_ => Task.FromResult<Stream>(new MemoryStream(content)), 4096)),
    ]);

    [Theory]
    [MemberData(nameof(StreamFactoriesGivenAnInt))]
    public async Task A_stream_factory_takes_an_int_after_the_factory_as_the_chunk_size_and_states_no_length(Named<Func<byte[], IByteSource>> factory)
    {
        var content = new byte[10_000];
        Random.Shared.NextBytes(content);
        var source = factory.Value(content);

        var chunks = await Reads.Chunks(source);

        Assert.Equal([4096, 4096, 1808], chunks.Select(chunk => chunk.Length));
        Assert.Equal(content, Reads.Bytes(chunks));
        Assert.False(source.Length.HasValue);
    }

    [Fact]
    public void WithLength_states_the_length()
    {
        var source = ByteSource.FromStreamFactory(() => new MemoryStream([1, 2, 3])).WithLength(3);

        Assert.Equal(3, source.Length.Value);
    }

    [Fact]
    public async Task WithLength_fails_the_read_at_the_chunk_that_exceeds_the_length_and_releases_the_source()
    {
        var probe = new Probe("The quick brown fox jumps over the lazy dog");
        var source = ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize).WithLength(20);
        var received = new List<ReadOnlyMemory<byte>>();

        var failure = await Record.ExceptionAsync(async () =>
        {
            await foreach (var chunk in source.Chunks)
            {
                received.Add(chunk);
            }
        });

        Assert.Contains("20", failure?.Message);
        Assert.Equal(probe.Content[..16], Reads.Bytes(received));
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task WithLength_fails_the_read_at_its_end_when_the_source_is_shorter_and_releases_the_source()
    {
        var probe = new Probe("The quick brown fox jumps over the lazy dog");
        var source = ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize).WithLength(100);
        var received = new List<ReadOnlyMemory<byte>>();

        var failure = await Record.ExceptionAsync(async () =>
        {
            await foreach (var chunk in source.Chunks)
            {
                received.Add(chunk);
            }
        });

        Assert.Contains("100", failure?.Message);
        Assert.Contains("43", failure?.Message);
        Assert.Equal(probe.Content, Reads.Bytes(received));
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public void Creating_a_source_throws_for_an_invalid_argument()
    {
        var source = ByteSource.Empty;
        var client = new HttpClient();

        Assert.Throws<ArgumentNullException>(() => ByteSource.FromBytes(null!));
        Assert.Throws<ArgumentNullException>(() => ByteSource.FromString(null!));
        Assert.Throws<ArgumentNullException>(() => ByteSource.FromStreamFactory(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => ByteSource.FromStreamFactory(() => Stream.Null, chunkSize: 0));
        Assert.Throws<ArgumentNullException>(() => ByteSource.FromAsyncStreamFactory(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => ByteSource.FromAsyncStreamFactory(_ => Task.FromResult(Stream.Null), chunkSize: 0));
        Assert.Throws<ArgumentNullException>(() => ByteSource.FromUri((Uri)null!, client));
        Assert.Throws<ArgumentNullException>(() => ByteSource.FromUri(new Uri("http://example.com"), null!));
        Assert.Throws<ArgumentNullException>(() => ByteSource.FromUri((string)null!, client));
        Assert.Throws<ArgumentNullException>(() => ByteSource.FromUri("http://example.com", null!));
        Assert.Throws<ArgumentNullException>(() => ByteSource.FromWriter(null!));
        Assert.Throws<ArgumentNullException>(() => ByteSource.Defer(null!));
        Assert.Throws<ArgumentNullException>(() => ByteSource.Using<Stream>(null!, _ => source));
        Assert.Throws<ArgumentNullException>(() => ByteSource.Using<Stream>(_ => Task.FromResult(Result.Success(Stream.Null)), null!));
        Assert.Throws<ArgumentNullException>(() => ByteSource.Failed(null!));
        Assert.Throws<ArgumentException>(() => ByteSource.Failed(""));
        Assert.Throws<ArgumentNullException>(() => ByteSource.FromChunks(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.WithLength(-1));
    }

    public static TheoryData<Named<Func<Func<CancellationToken, Task<Stream>>, IByteSource>>> AsyncStreamFactories => new(
    [
        new Named<Func<Func<CancellationToken, Task<Stream>>, IByteSource>>("without a length", open => ByteSource.FromAsyncStreamFactory(open)),
        new Named<Func<Func<CancellationToken, Task<Stream>>, IByteSource>>("with a length", open => ByteSource.FromAsyncStreamFactory(open, 8L)),
    ]);

    [Theory]
    [MemberData(nameof(AsyncStreamFactories))]
    public async Task FromAsyncStreamFactory_whose_factory_fails_after_its_read_is_cancelled_fails_the_read_and_raises_no_unobserved_exception(Named<Func<Func<CancellationToken, Task<Stream>>, IByteSource>> factory)
    {
        var failure = $"the factory failed ({Guid.NewGuid()})";
        var mayFail = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var unobserved = new UnobservedExceptions();
        using var cancellation = new CancellationTokenSource();
        var source = factory.Value(async _ =>
        {
            await mayFail.Task;
            throw new IOException(failure);
        });

        var read = Reads.Failure(source, cancellation.Token);
        cancellation.Cancel();
        mayFail.SetResult();
        var thrown = await read;
        UnobservedExceptions.CollectEveryUnreachableTask();

        Assert.Equal(failure, thrown?.Message);
        Assert.DoesNotContain(failure, unobserved.Messages);
    }

    private static byte[]? ArrayOf(ReadOnlyMemory<byte> chunk)
    {
        MemoryMarshal.TryGetArray(chunk, out var segment);
        return segment.Array;
    }

    /// <summary>Records the messages of the exceptions of the tasks that are finalized unobserved while it lives.</summary>
    private sealed class UnobservedExceptions : IDisposable
    {
        private readonly global::System.Collections.Concurrent.ConcurrentQueue<string> messages = new();

        public UnobservedExceptions() => TaskScheduler.UnobservedTaskException += Record;

        public IEnumerable<string> Messages => messages;

        /// <summary>Finalizes every task nothing references any more, which raises the event for the faulted ones not observed.</summary>
        public static void CollectEveryUnreachableTask()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        public void Dispose() => TaskScheduler.UnobservedTaskException -= Record;

        private void Record(object? sender, UnobservedTaskExceptionEventArgs args)
        {
            foreach (var exception in args.Exception.Flatten().InnerExceptions)
            {
                messages.Enqueue(exception.Message);
            }
        }
    }
}
