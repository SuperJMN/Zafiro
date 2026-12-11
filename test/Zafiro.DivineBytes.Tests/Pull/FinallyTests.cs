namespace Zafiro.DivineBytes.Pull.Tests;

public class FinallyTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private const string ActionFailure = "the action failed";

    public static TheoryData<Named<Func<IByteSource, Action, IByteSource>>> Overloads => new(
    [
        new Named<Func<IByteSource, Action, IByteSource>>("Finally of an action", (source, action) => source.Finally(action)),
        new Named<Func<IByteSource, Action, IByteSource>>("Finally of a task", (source, action) => source.Finally(async () =>
        {
            await Task.Yield();
            action();
        })),
    ]);

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Runs_once_after_a_complete_read_has_released_the_source(Named<Func<IByteSource, Action, IByteSource>> overload)
    {
        var probe = new Probe(Text);
        var released = new List<int>();
        var source = overload.Value(StreamSource(probe), () => released.Add(probe.Released));

        var read = await Reads.All(source);

        Assert.Equal(probe.Content, read);
        Assert.Equal([1], released);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Runs_once_after_a_read_that_fails_has_released_the_source(Named<Func<IByteSource, Action, IByteSource>> overload)
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);
        var released = new List<int>();
        var source = overload.Value(StreamSource(probe), () => released.Add(probe.Released));

        var failure = await Reads.Failure(source);

        Assert.Equal(Probe.Failure, failure?.Message);
        Assert.Equal([1], released);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Runs_once_after_a_read_that_stops_early_has_released_the_source(Named<Func<IByteSource, Action, IByteSource>> overload)
    {
        var probe = new Probe(Text);
        var released = new List<int>();
        var source = overload.Value(StreamSource(probe), () => released.Add(probe.Released));

        await Reads.FirstChunk(source);

        Assert.Equal([1], released);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Runs_once_after_a_cancelled_read_has_released_the_source(Named<Func<IByteSource, Action, IByteSource>> overload)
    {
        var probe = new Probe(Text);
        var released = new List<int>();
        var source = overload.Value(StreamSource(probe), () => released.Add(probe.Released));
        using var cancellation = new CancellationTokenSource();

        await using (var read = source.Chunks.GetAsyncEnumerator(cancellation.Token))
        {
            Assert.True(await read.MoveNextAsync());
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.MoveNextAsync().AsTask());
        }

        Assert.Equal([1], released);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Runs_once_per_read(Named<Func<IByteSource, Action, IByteSource>> overload)
    {
        var runs = 0;
        var source = overload.Value(ByteSource.FromString(Text), () => runs++);

        await Reads.All(source);
        await Reads.All(source);

        Assert.Equal(2, runs);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task An_action_that_throws_fails_a_complete_read(Named<Func<IByteSource, Action, IByteSource>> overload)
    {
        var source = overload.Value(ByteSource.FromString(Text), () => throw new IOException(ActionFailure));

        var failure = await Reads.Failure(source);

        Assert.Equal(ActionFailure, failure?.Message);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task An_action_that_throws_fails_a_read_that_stops_early(Named<Func<IByteSource, Action, IByteSource>> overload)
    {
        var source = overload.Value(ByteSource.FromString(Text), () => throw new IOException(ActionFailure));

        var failure = await Record.ExceptionAsync(() => Reads.FirstChunk(source));

        Assert.Equal(ActionFailure, failure?.Message);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task An_action_that_throws_after_a_failed_read_leaves_the_failure_of_the_read(Named<Func<IByteSource, Action, IByteSource>> overload)
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);
        var source = overload.Value(StreamSource(probe), () => throw new IOException(ActionFailure));

        var failure = await Reads.Failure(source);

        Assert.Equal(Probe.Failure, failure?.Message);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task Can_delete_the_file_the_source_read_from()
    {
        var path = global::System.IO.Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, Text);
            FileStream? opened = null;
            var closedWhenDeleted = false;
            var source = ByteSource.FromStreamFactory(() => opened = File.OpenRead(path)).Finally(() =>
            {
                closedWhenDeleted = opened is { CanRead: false };
                File.Delete(path);
            });

            await Reads.FirstChunk(source);

            Assert.True(closedWhenDeleted);
            Assert.False(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Keeps_the_length()
    {
        Assert.Equal(Text.Length, ByteSource.FromString(Text).Finally(() => { }).Length.Value);
    }

    private static IByteSource StreamSource(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize);
}
