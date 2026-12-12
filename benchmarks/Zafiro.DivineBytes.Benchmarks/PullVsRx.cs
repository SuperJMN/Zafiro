using BenchmarkDotNet.Attributes;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Benchmarks;

/// <summary>
/// Line 10 of the done condition of #176: its five scenarios over the pull core. The Rx core they were measured
/// against left at the cut (#185), so each mean and allocation is compared with the Rx baseline that the state
/// comment of #176 records: a mean at most 10% above it and no more allocated bytes.
/// </summary>
/// <remarks>
/// A benchmark is one read of a source built in the setup of its scenario, which reads it once and throws unless it
/// gives the expected bytes. Every source has its default chunk size. The content is the pattern of
/// <c>ReadAllAllocationTests</c>.
/// </remarks>
[MemoryDiagnoser]
public class PullVsRx
{
    private const int HeadSize = 16;

    private byte[] content = [];
    private string file = "";
    private IByteSource source = null!;

    [GlobalSetup(Target = nameof(WriteTo))]
    public async Task SetUpWriteTo()
    {
        content = Content(256 * 1024 * 1024);
        source = ByteSource.FromBytes(content);

        Expect(await Written(source), content);
    }

    /// <summary><c>WriteTo</c> of 256 MiB to <see cref="Stream.Null"/>.</summary>
    [Benchmark]
    public Task<Result> WriteTo() => source.WriteTo(Stream.Null);

    [GlobalSetup(Target = nameof(CompressedSha256))]
    public async Task SetUpCompressedSha256()
    {
        content = Content(64 * 1024 * 1024);
        source = ByteSource.FromBytes(content);

        var hash = await CompressedSha256();
        if (hash.IsFailure || hash.Value.Length != 32)
        {
            throw new InvalidOperationException($"Compressed().Sha256() did not give a hash: {hash}");
        }
    }

    /// <summary><c>Compressed().Sha256()</c> over 64 MiB.</summary>
    [Benchmark]
    public Task<Result<byte[]>> CompressedSha256() => source.Compressed().Sha256();

    [GlobalSetup(Target = nameof(ReadAll))]
    public async Task SetUpReadAll()
    {
        content = Content(50_000_000);
        source = ByteSource.FromBytes(content);

        Expect(await ReadAll(), content);
    }

    /// <summary><c>ReadAll</c> of 50 MB.</summary>
    [Benchmark]
    public Task<Result<byte[]>> ReadAll() => source.ReadAll();

    [GlobalSetup(Target = nameof(Concat))]
    public async Task SetUpConcat()
    {
        content = Content(1000 * 4096);
        source = ByteSource.Concat(content.Chunk(4096).Select(part => ByteSource.FromBytes(part)));

        Expect(await Written(source), content);
    }

    /// <summary><c>Concat</c> of 1000 sources of 4 KiB, written to <see cref="Stream.Null"/>.</summary>
    [Benchmark]
    public Task<Result> Concat() => source.WriteTo(Stream.Null);

    [GlobalSetup(Target = nameof(Take))]
    public async Task SetUpTake()
    {
        content = Content(64 * 1024 * 1024);
        file = global::System.IO.Path.GetTempFileName();
        await File.WriteAllBytesAsync(file, content);
        var path = file;
        source = ByteSource.FromStreamFactory(() => File.OpenRead(path));

        Expect(await Take(), content[..HeadSize]);
    }

    /// <summary><c>Take</c> of the first 16 bytes of a 64 MiB file.</summary>
    [Benchmark]
    public Task<Result<byte[]>> Take() => source.Take(HeadSize).ReadAll();

    [GlobalCleanup(Target = nameof(Take))]
    public void CleanUpTake() => File.Delete(file);

    private static byte[] Content(int size)
    {
        var bytes = new byte[size];
        for (var i = 0; i < size; i++)
        {
            bytes[i] = (byte)i;
        }

        return bytes;
    }

    private static async Task<Result<byte[]>> Written(IByteSource source)
    {
        using var destination = new MemoryStream();
        var written = await source.WriteTo(destination);
        return written.Map(() => destination.ToArray());
    }

    private static void Expect(Result<byte[]> actual, byte[] expected)
    {
        if (actual.IsFailure)
        {
            throw new InvalidOperationException($"The read failed: {actual.Error}");
        }

        if (!actual.Value.AsSpan().SequenceEqual(expected))
        {
            throw new InvalidOperationException($"The read gave {actual.Value.Length} bytes that are not the {expected.Length} expected.");
        }
    }
}
