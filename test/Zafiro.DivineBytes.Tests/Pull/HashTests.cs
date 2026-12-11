using System.Text;

namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>The SHA-256 and the CRC-32 of a read, as terminals and as they pass through.</summary>
public class HashTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private const string Sha256OfText = "d7a8fbb307d7809469ca9abcb0082e4f8d5651e46d3cdb762d02d0bf37c9e592";
    private const uint Crc32OfText = 0x414FA339u;
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    public static TheoryData<Named<(string Text, string Sha256)>> Sha256Vectors => new(
    [
        new Named<(string, string)>("empty", ("", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")),
        new Named<(string, string)>("abc", ("abc", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")),
        new Named<(string, string)>("the fox", (Text, Sha256OfText)),
    ]);

    public static TheoryData<Named<(string Text, uint Crc32)>> Crc32Vectors => new(
    [
        new Named<(string, uint)>("empty", ("", 0u)),
        new Named<(string, uint)>("the check string", ("123456789", 0xCBF43926u)),
        new Named<(string, uint)>("the fox", (Text, Crc32OfText)),
    ]);

    [Theory]
    [MemberData(nameof(Sha256Vectors))]
    public async Task Sha256_gives_the_known_hash_whatever_the_chunks(Named<(string Text, string Sha256)> vector)
    {
        var whole = await ByteSource.FromString(vector.Value.Text).Sha256();
        var chunked = await ByteSource.FromString(vector.Value.Text).Rechunk(2).Sha256();

        Assert.Equal(vector.Value.Sha256, Convert.ToHexString(whole.Value).ToLowerInvariant());
        Assert.Equal(vector.Value.Sha256, Convert.ToHexString(chunked.Value).ToLowerInvariant());
    }

    [Theory]
    [MemberData(nameof(Crc32Vectors))]
    public async Task Crc32_gives_the_known_value_whatever_the_chunks(Named<(string Text, uint Crc32)> vector)
    {
        var whole = await ByteSource.FromString(vector.Value.Text).Crc32();
        var chunked = await ByteSource.FromString(vector.Value.Text).Rechunk(2).Crc32();

        Assert.Equal(vector.Value.Crc32, whole.Value);
        Assert.Equal(vector.Value.Crc32, chunked.Value);
    }

    [Fact]
    public async Task Sha256_passing_through_yields_the_bytes_and_the_hash_of_the_terminal()
    {
        var source = ByteSource.FromString(Text).Rechunk(3);

        var passed = await Reads.All(source.Sha256(out var hash));

        Assert.Equal(Encoding.UTF8.GetBytes(Text), passed);
        Assert.Equal((await source.Sha256()).Value, (await hash.WaitAsync(Guard)).Value);
    }

    [Fact]
    public async Task Crc32_passing_through_yields_the_bytes_and_the_value_of_the_terminal()
    {
        var source = ByteSource.FromString(Text).Rechunk(3);

        var passed = await Reads.All(source.Crc32(out var crc));

        Assert.Equal(Encoding.UTF8.GetBytes(Text), passed);
        Assert.Equal((await source.Crc32()).Value, (await crc.WaitAsync(Guard)).Value);
    }

    [Fact]
    public async Task Two_reads_give_the_same_hash()
    {
        var probe = new Probe(Text);
        var source = StreamSource(probe);

        var first = await source.Sha256();
        var second = await source.Sha256();
        var firstCrc = await source.Crc32();
        var secondCrc = await source.Crc32();

        Assert.Equal(first.Value, second.Value);
        Assert.Equal(firstCrc.Value, secondCrc.Value);
        Assert.Equal(4, probe.Opened);
    }

    [Fact]
    public async Task A_read_abandoned_early_completes_the_pass_through_values_as_failures()
    {
        var probe = new Probe(Text);
        var source = StreamSource(probe).Sha256(out var hash).Crc32(out var crc);

        await Reads.FirstChunk(source);

        Assert.True((await hash.WaitAsync(Guard)).IsFailure);
        Assert.True((await crc.WaitAsync(Guard)).IsFailure);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task A_read_that_fails_fails_the_terminals_and_the_pass_through_values_and_releases_the_source()
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);
        var source = StreamSource(probe);

        var sha = await source.Sha256();
        var value = await source.Crc32();
        await Reads.Failure(source.Sha256(out var hash).Crc32(out var crc));

        Assert.Contains(Probe.Failure, sha.Error);
        Assert.Contains(Probe.Failure, value.Error);
        Assert.Contains(Probe.Failure, (await hash.WaitAsync(Guard)).Error);
        Assert.Contains(Probe.Failure, (await crc.WaitAsync(Guard)).Error);
        Assert.Equal(3, probe.Opened);
        Assert.Equal(3, probe.Released);
    }

    [Fact]
    public async Task The_sinks_hash_as_the_terminals_do()
    {
        var source = ByteSource.FromString(Text).Rechunk(5);

        var both = await source.Run(Sink.Sha256.Zip(Sink.Crc32));

        Assert.Equal((await source.Sha256()).Value, both.Value.Item1);
        Assert.Equal((await source.Crc32()).Value, both.Value.Item2);
    }

    [Fact]
    public async Task Overlapping_reads_give_the_hash_of_their_source()
    {
        var halves = new HalvesWithAGate(reads: 4);

        var hashes = new[] { halves.Source.Sha256(), halves.Source.Sha256() };
        var values = new[] { halves.Source.Crc32(), halves.Source.Crc32() };
        await halves.AllWait.WaitAsync(Guard);
        halves.Open();

        Assert.All(await Task.WhenAll(hashes).WaitAsync(Guard), hash => Assert.Equal(Sha256OfText, Convert.ToHexString(hash.Value).ToLowerInvariant()));
        Assert.All(await Task.WhenAll(values).WaitAsync(Guard), crc => Assert.Equal(Crc32OfText, crc.Value));
    }

    [Fact]
    public async Task A_cancelled_read_leaves_the_hash_of_an_overlapping_read_as_it_is()
    {
        var halves = new HalvesWithAGate(reads: 4);
        using var cancellation = new CancellationTokenSource();

        var cancelledHash = halves.Source.Sha256(cancellation.Token);
        var cancelledCrc = halves.Source.Crc32(cancellation.Token);
        var hash = halves.Source.Sha256();
        var crc = halves.Source.Crc32();
        await halves.AllWait.WaitAsync(Guard);
        cancellation.Cancel();
        halves.Open();

        Assert.True((await cancelledHash.WaitAsync(Guard)).IsFailure);
        Assert.True((await cancelledCrc.WaitAsync(Guard)).IsFailure);
        Assert.Equal(Sha256OfText, Convert.ToHexString((await hash.WaitAsync(Guard)).Value).ToLowerInvariant());
        Assert.Equal(Crc32OfText, (await crc.WaitAsync(Guard)).Value);
    }

    private static IByteSource StreamSource(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize);

    /// <summary>
    /// A source of <see cref="Text"/> in two halves, whose every read waits between them, whatever its token says,
    /// until the test opens the gate; <see cref="AllWait"/> ends once <c>reads</c> reads wait there.
    /// </summary>
    private sealed class HalvesWithAGate(int reads)
    {
        private readonly TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource allWait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int waiting;

        public IByteSource Source => ByteSource.FromChunks(_ => Halves());

        public Task AllWait => allWait.Task;

        public void Open() => gate.TrySetResult();

        private async IAsyncEnumerable<ReadOnlyMemory<byte>> Halves()
        {
            var bytes = Encoding.UTF8.GetBytes(Text);
            yield return bytes[..20];
            if (Interlocked.Increment(ref waiting) == reads)
            {
                allWait.TrySetResult();
            }

            await gate.Task;
            yield return bytes[20..];
        }
    }
}
