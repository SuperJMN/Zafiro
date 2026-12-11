using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Reactive.Threading.Tasks;
using System.Security.Cryptography;
using System.Text;

namespace Zafiro.DivineBytes.Tests;

public class HashTests
{
    private const uint HelloWorldCrc32 = 0x0D4A1185;
    private static readonly byte[] HelloWorld = Encoding.UTF8.GetBytes("hello world");

    public static TheoryData<Overload> Overloads => new()
    {
        new Overload("IObservable<byte[]>", bytes => bytes.Crc32(), bytes => bytes.Sha256()),
        new Overload("IByteSource", bytes => ByteSource.FromByteObservable(bytes).Crc32(), bytes => ByteSource.FromByteObservable(bytes).Sha256()),
    };

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Crc32_gives_the_same_value_to_sequential_subscriptions(Overload overload)
    {
        var crc = overload.Crc32(Observable.Return(HelloWorld));

        var first = await crc;
        var second = await crc;

        Assert.Equal(HelloWorldCrc32, first);
        Assert.Equal(HelloWorldCrc32, second);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Sha256_gives_the_same_value_to_sequential_subscriptions(Overload overload)
    {
        var sha = overload.Sha256(Observable.Return(HelloWorld));

        var first = await sha;
        var second = await sha;

        Assert.Equal(SHA256.HashData(HelloWorld), first);
        Assert.Equal(SHA256.HashData(HelloWorld), second);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Crc32_gives_the_correct_value_to_overlapping_subscriptions(Overload overload)
    {
        var crc = overload.Crc32(AsyncChunks());

        var results = await Task.WhenAll(crc.ToTask(), crc.ToTask());

        const uint expected = 0x900B2D93;
        Assert.Equal([expected, expected], results);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Sha256_gives_the_correct_value_to_overlapping_subscriptions(Overload overload)
    {
        var sha = overload.Sha256(AsyncChunks());

        var results = await Task.WhenAll(sha.ToTask(), sha.ToTask());

        var expected = SHA256.HashData(AsyncChunksContent());
        Assert.Equal([expected, expected], results);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Crc32_of_several_chunks_equals_crc32_of_one_chunk(Overload overload)
    {
        var chunked = await overload.Crc32(Chunks(HelloWorld, 3));
        var whole = await overload.Crc32(Observable.Return(HelloWorld));

        Assert.Equal(HelloWorldCrc32, chunked);
        Assert.Equal(whole, chunked);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Sha256_of_several_chunks_equals_sha256_of_one_chunk(Overload overload)
    {
        var chunked = await overload.Sha256(Chunks(HelloWorld, 3));
        var whole = await overload.Sha256(Observable.Return(HelloWorld));

        Assert.Equal(SHA256.HashData(HelloWorld), chunked);
        Assert.Equal(whole, chunked);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Crc32_of_an_empty_source_is_zero(Overload overload)
    {
        var crc = await overload.Crc32(Observable.Empty<byte[]>());

        Assert.Equal(0u, crc);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Sha256_of_an_empty_source_is_the_hash_of_the_empty_input(Overload overload)
    {
        var sha = await overload.Sha256(Observable.Empty<byte[]>());

        Assert.Equal(SHA256.HashData([]), sha);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Crc32_is_not_affected_by_a_cancelled_subscription(Overload overload)
    {
        var chunks = new Subject<byte[]>();
        var crc = overload.Crc32(chunks);
        var cancelled = crc.Subscribe(_ => { });
        chunks.OnNext([1, 2, 3]);
        cancelled.Dispose();

        var result = crc.ToTask();
        chunks.OnNext(HelloWorld);
        chunks.OnCompleted();

        Assert.Equal(HelloWorldCrc32, await result);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Sha256_is_not_affected_by_a_cancelled_subscription(Overload overload)
    {
        var chunks = new Subject<byte[]>();
        var sha = overload.Sha256(chunks);
        var cancelled = sha.Subscribe(_ => { });
        chunks.OnNext([1, 2, 3]);
        cancelled.Dispose();

        var result = sha.ToTask();
        chunks.OnNext(HelloWorld);
        chunks.OnCompleted();

        Assert.Equal(SHA256.HashData(HelloWorld), await result);
    }

    private static IObservable<byte[]> AsyncChunks()
    {
        return Observable.Interval(TimeSpan.FromMilliseconds(1)).Take(20).Select(_ => new byte[] { 1, 2, 3 });
    }

    private static byte[] AsyncChunksContent()
    {
        return Enumerable.Repeat(new byte[] { 1, 2, 3 }, 20).SelectMany(chunk => chunk).ToArray();
    }

    private static IObservable<byte[]> Chunks(byte[] bytes, int size)
    {
        return bytes.Chunk(size).ToObservable();
    }

    public record Overload(
        string Name,
        Func<IObservable<byte[]>, IObservable<uint>> Crc32,
        Func<IObservable<byte[]>, IObservable<byte[]>> Sha256)
    {
        public override string ToString() => Name;
    }
}
