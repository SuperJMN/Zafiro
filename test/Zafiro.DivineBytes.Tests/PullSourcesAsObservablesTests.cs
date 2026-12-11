using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Text;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Tests;

/// <summary>
/// The sources of the public pull factories of <see cref="ByteSource"/>, read as every source is read until the
/// cut: through <see cref="IByteSource.Bytes"/> and the operations over it.
/// </summary>
public class PullSourcesAsObservablesTests
{
    private static readonly byte[] Content = Encoding.UTF8.GetBytes("The quick brown fox jumps over the lazy dog");
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    public static TheoryData<string, IByteSource> Sources => new()
    {
        { "FromChunks", ByteSource.FromChunks(_ => Slices()) },
        { "FromWriter", ByteSource.FromWriter(Write) },
        { "Defer", ByteSource.Defer(_ => Task.FromResult(Result.Success(ByteSource.FromBytes(Content, 8)))) },
        { "Using", ByteSource.Using(_ => Task.FromResult(Result.Success(new Lease())), _ => ByteSource.FromChunks(_ => Slices())) },
    };

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task Every_read_returns_the_bytes_of_the_source(string name, IByteSource source)
    {
        var first = await source.ReadAll().WaitAsync(Guard);
        var second = await source.ReadAll().WaitAsync(Guard);

        Assert.Equal(Content, first.Value);
        Assert.Equal(Content, second.Value);
        Assert.NotEmpty(name);
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task A_subscriber_owns_the_arrays_it_receives(string name, IByteSource source)
    {
        var arrays = await source.Bytes.ToList().ToTask().WaitAsync(Guard);
        arrays.ToList().ForEach(Array.Clear);
        var read = await source.ReadAll().WaitAsync(Guard);

        Assert.Equal(Content, read.Value);
        Assert.NotEmpty(name);
    }

    [Fact]
    public async Task Empty_reads_as_no_bytes()
    {
        var read = await ByteSource.Empty.ReadAll().WaitAsync(Guard);

        Assert.Empty(read.Value);
        Assert.Equal(0, ByteSource.Empty.Length.Value);
    }

    [Fact]
    public async Task Failed_fails_the_read_with_its_error()
    {
        var read = await ByteSource.Failed("no such release").ReadAll().WaitAsync(Guard);

        Assert.True(read.IsFailure);
        Assert.Equal("no such release", read.Error);
    }

    [Fact]
    public async Task A_subscription_disposed_early_stops_the_read_and_releases_what_it_acquired()
    {
        var lease = new Lease();
        var source = ByteSource.Using(_ => Task.FromResult(Result.Success(lease)), _ => ByteSource.FromChunks(_ => Slices()));

        var firstChunk = await source.Bytes.FirstAsync().ToTask().WaitAsync(Guard);
        await lease.Released.WaitAsync(Guard);

        Assert.Equal(Content[..8], firstChunk);
    }

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> Slices()
    {
        for (var offset = 0; offset < Content.Length; offset += 8)
        {
            await Task.Yield();
            yield return Content.AsMemory(offset, Math.Min(8, Content.Length - offset));
        }
    }

    private static async Task<Result> Write(Stream destination, CancellationToken cancellationToken)
    {
        await destination.WriteAsync(Content, cancellationToken);
        return Result.Success();
    }

    private sealed class Lease : IDisposable
    {
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Released => released.Task;

        public void Dispose() => released.TrySetResult();
    }
}
