using System.Runtime.CompilerServices;
using System.Text;

namespace Zafiro.DivineBytes.Pull.Tests;

public class RetryTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private static readonly byte[] Content = Encoding.UTF8.GetBytes(Text);

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(0)]
    public async Task A_source_that_fails_once_gives_every_byte_once(int bytesBeforeTheFailure)
    {
        var source = new Flaky(failures: 1, bytesBeforeTheFailure);

        var read = await Reads.All(source.Source.Retry(1));

        Assert.Equal(Content, read);
        Assert.Equal(2, source.Reads);
        Assert.Equal(2, source.Released);
    }

    [Fact]
    public async Task A_source_that_fails_more_times_than_it_is_retried_fails_with_its_last_failure()
    {
        var source = new Flaky(failures: 3, bytesBeforeTheFailure: 10);

        var failure = await Reads.Failure(source.Source.Retry(2));

        Assert.Equal("failure 3", failure?.Message);
        Assert.Equal(3, source.Reads);
        Assert.Equal(3, source.Released);
    }

    [Fact]
    public async Task A_source_that_fails_as_many_times_as_it_is_retried_gives_every_byte_once()
    {
        var source = new Flaky(failures: 2, bytesBeforeTheFailure: 10);

        var read = await Reads.All(source.Source.Retry(2));

        Assert.Equal(Content, read);
        Assert.Equal(3, source.Reads);
    }

    [Fact]
    public async Task Retry_of_0_does_not_read_again()
    {
        var source = new Flaky(failures: 1, bytesBeforeTheFailure: 10);

        var failure = await Reads.Failure(source.Source.Retry(0));

        Assert.Equal("failure 1", failure?.Message);
        Assert.Equal(1, source.Reads);
    }

    [Fact]
    public async Task A_cancelled_read_is_not_retried()
    {
        var probe = new Probe(Text);
        var source = ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize).Retry(3);
        using var cancellation = new CancellationTokenSource();

        await using (var read = source.Chunks.GetAsyncEnumerator(cancellation.Token))
        {
            Assert.True(await read.MoveNextAsync());
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.MoveNextAsync().AsTask());
        }

        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task Waits_the_delay_on_the_given_clock_before_it_reads_again()
    {
        var source = new Flaky(failures: 1, bytesBeforeTheFailure: 10);

        var read = await Reads.All(source.Source.Retry(1, TimeSpan.FromHours(1), InstantTime.Instance));

        Assert.Equal(Content, read);
    }

    [Fact]
    public async Task A_read_again_that_ends_before_the_bytes_already_given_fails()
    {
        var reads = 0;
        var source = ByteSource.FromChunks(Read).Retry(1);

        var failure = await Reads.Failure(source);

        Assert.Contains("fewer", failure?.Message);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            reads++;
            yield return Content.AsMemory(0, reads == 1 ? 10 : 4);
            if (reads == 1)
            {
                throw new IOException("failure");
            }
        }
    }

    [Fact]
    public void Keeps_the_length()
    {
        Assert.Equal(Text.Length, ByteSource.FromString(Text).Retry(2).Length.Value);
    }

    [Fact]
    public void Rejects_a_negative_number_of_retries_or_delay()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ByteSource.Empty.Retry(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ByteSource.Empty.Retry(1, TimeSpan.FromSeconds(-1)));
    }

    /// <summary>
    /// The content in chunks of 4 bytes, whose first <c>failures</c> reads fail after
    /// <c>bytesBeforeTheFailure</c> bytes, each with its own error: "failure 1", "failure 2"...
    /// </summary>
    private sealed class Flaky(int failures, int bytesBeforeTheFailure)
    {
        private int reads;
        private int released;

        public int Reads => reads;

        public int Released => released;

        public IByteSource Source => ByteSource.FromChunks(Read);

        private async IAsyncEnumerable<ReadOnlyMemory<byte>> Read([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            var read = Interlocked.Increment(ref reads);
            try
            {
                var end = read <= failures ? bytesBeforeTheFailure : Content.Length;
                for (var offset = 0; offset < end; offset += 4)
                {
                    yield return Content.AsMemory(offset, Math.Min(4, end - offset));
                }

                if (read <= failures)
                {
                    throw new IOException($"failure {read}");
                }
            }
            finally
            {
                Interlocked.Increment(ref released);
            }
        }
    }
}
