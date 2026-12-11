using System.Text;

namespace Zafiro.DivineBytes.Pull.Tests;

public class ConcatTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    public static TheoryData<Named<Func<IByteSource, IByteSource, IByteSource>>> Joins => new(
    [
        new Named<Func<IByteSource, IByteSource, IByteSource>>("Concat", (first, second) => ByteSource.Concat(first, second)),
        new Named<Func<IByteSource, IByteSource, IByteSource>>("Append", (first, second) => first.Append(second)),
    ]);

    [Theory]
    [MemberData(nameof(Joins))]
    public async Task Gives_the_bytes_of_the_first_source_then_those_of_the_second(Named<Func<IByteSource, IByteSource, IByteSource>> join)
    {
        var probe = new Probe(Text);

        var joined = join.Value(Part(probe, ..12), Part(probe, 12..));

        Assert.Equal(probe.Content, await Reads.All(joined));
    }

    [Theory]
    [MemberData(nameof(Joins))]
    public void Has_the_sum_of_the_lengths_when_both_sources_have_one(Named<Func<IByteSource, IByteSource, IByteSource>> join)
    {
        var joined = join.Value(ByteSource.FromString("12345"), ByteSource.FromBytes(new byte[7]));

        Assert.Equal(12, joined.Length.Value);
    }

    [Theory]
    [MemberData(nameof(Joins))]
    public void Has_no_length_when_a_source_has_none(Named<Func<IByteSource, IByteSource, IByteSource>> join)
    {
        var probe = new Probe(Text);

        var joined = join.Value(ByteSource.FromString("12345"), Part(probe, ..));

        Assert.False(joined.Length.HasValue);
    }

    [Theory]
    [MemberData(nameof(Joins))]
    public async Task Reading_only_the_first_chunk_opens_one_source_and_reads_it_once(Named<Func<IByteSource, IByteSource, IByteSource>> join)
    {
        var probe = new Probe(Text);
        var joined = join.Value(Part(probe, ..12), Part(probe, 12..));

        var first = await Reads.FirstChunk(joined);

        Assert.Equal(probe.Content[..Probe.ChunkSize], first);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Reads);
        Assert.Equal(1, probe.Released);
    }

    [Theory]
    [MemberData(nameof(Joins))]
    public async Task Opens_the_second_source_once_the_first_is_released(Named<Func<IByteSource, IByteSource, IByteSource>> join)
    {
        var first = new Probe(Text);
        var releasedWhenTheSecondOpened = -1;
        var second = ByteSource.FromStreamFactory(() =>
        {
            releasedWhenTheSecondOpened = first.Released;
            return new MemoryStream(Encoding.UTF8.GetBytes(Text));
        });

        await Reads.All(join.Value(Part(first, ..), second));

        Assert.Equal(1, releasedWhenTheSecondOpened);
    }

    [Theory]
    [MemberData(nameof(Joins))]
    public async Task A_source_that_opens_once_the_read_is_cancelled_is_released_before_the_read_returns(Named<Func<IByteSource, IByteSource, IByteSource>> join)
    {
        var first = new Probe(Text);
        var second = new Probe(Text, opensWhenLetOpen: true);
        var opening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gated = ByteSource.FromAsyncStreamFactory(cancellationToken =>
        {
            opening.SetResult();
            return second.OpenStreamAsync(cancellationToken);
        });
        using var cancellation = new CancellationTokenSource();

        var read = Reads.Failure(join.Value(Part(first, ..), gated), cancellation.Token);
        await opening.Task.WaitAsync(Guard);
        cancellation.Cancel();
        second.LetOpen();
        var failure = await read;

        Assert.IsAssignableFrom<OperationCanceledException>(failure);
        Assert.Equal(1, first.Released);
        Assert.Equal(1, second.Opened);
        Assert.Equal(1, second.Released);
        Assert.Equal(0, second.Reads);
    }

    [Fact]
    public async Task Concat_reads_its_sources_in_order()
    {
        var probe = new Probe(Text);

        var joined = ByteSource.Concat(Part(probe, ..5), Part(probe, 5..20), ByteSource.Empty, Part(probe, 20..));

        Assert.Equal(probe.Content, await Reads.All(joined));
        Assert.Equal(3, probe.Released);
    }

    [Fact]
    public async Task Concat_of_no_source_is_empty_and_its_length_is_0()
    {
        var joined = ByteSource.Concat();

        Assert.Empty(await Reads.All(joined));
        Assert.Equal(0, joined.Length.Value);
    }

    [Fact]
    public async Task Concat_of_a_sequence_takes_its_sources_once()
    {
        var enumerations = 0;

        var joined = ByteSource.Concat(Sources());
        await Reads.All(joined);
        var second = await Reads.All(joined);

        Assert.Equal("abcd"u8.ToArray(), second);
        Assert.Equal(4, joined.Length.Value);
        Assert.Equal(1, enumerations);

        IEnumerable<IByteSource> Sources()
        {
            enumerations++;
            yield return ByteSource.FromString("ab");
            yield return ByteSource.FromString("cd");
        }
    }

    [Fact]
    public void Concat_rejects_a_missing_source()
    {
        Assert.Throws<ArgumentException>(() => ByteSource.Concat(ByteSource.Empty, null!));
    }

    private static IByteSource Part(Probe probe, Range range) => ByteSource.FromStreamFactory(() => probe.OpenStream(range), chunkSize: Probe.ChunkSize);
}
