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

    [Fact]
    public async Task FromString_encodes_a_text_longer_than_a_chunk_also_where_a_chunk_ends_inside_a_character()
    {
        var text = "a" + string.Concat(Enumerable.Repeat("😀€", 40_000));
        var source = ByteSource.FromString(text);

        var chunks = await Reads.Chunks(source);

        Assert.Equal(Encoding.UTF8.GetBytes(text), Reads.Bytes(chunks));
        Assert.Equal(Encoding.UTF8.GetByteCount(text), source.Length.Value);
        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk => Assert.InRange(chunk.Length, 1, ByteSource.DefaultChunkSize));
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
        Assert.Throws<ArgumentNullException>(() => ByteSource.FromUri(null!, client));
        Assert.Throws<ArgumentNullException>(() => ByteSource.FromUri(new Uri("http://example.com"), null!));
        Assert.Throws<ArgumentNullException>(() => ByteSource.FromWriter(null!));
        Assert.Throws<ArgumentNullException>(() => ByteSource.Defer(null!));
        Assert.Throws<ArgumentNullException>(() => ByteSource.Using<Stream>(null!, _ => source));
        Assert.Throws<ArgumentNullException>(() => ByteSource.Using<Stream>(_ => Task.FromResult(Result.Success(Stream.Null)), null!));
        Assert.Throws<ArgumentNullException>(() => ByteSource.Failed(null!));
        Assert.Throws<ArgumentNullException>(() => ByteSource.FromChunks(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.WithLength(-1));
    }

    private static byte[]? ArrayOf(ReadOnlyMemory<byte> chunk)
    {
        MemoryMarshal.TryGetArray(chunk, out var segment);
        return segment.Array;
    }
}
