using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Benchmarks;

/// <summary>
/// Line 10 of the done condition of #176: the five scenarios over the Rx core and over the pull core. Each scenario is
/// a category whose Rx benchmark is the baseline, so <c>Ratio</c> is the pull mean over the Rx one (at most 1.10) and
/// <c>Alloc Ratio</c> the pull allocation over the Rx one (at most 1.00).
/// </summary>
/// <remarks>
/// A benchmark is one read of a source built in the setup of its scenario, which reads it once and throws unless it
/// gives the expected bytes. The halves are called by type name, never imported: <see cref="RxCore"/> here and
/// <see cref="Pull.Benchmarks.PullCore"/> under <c>Zafiro.DivineBytes.Pull</c> (section 9 of
/// <c>docs/DivineBytes-pull-core.md</c>). The content is the pattern of <c>ReadAllAllocationTests</c>.
/// </remarks>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class PullVsRx
{
    private const string WriteToScenario = "WriteTo 256 MiB to Stream.Null";
    private const string CompressedSha256Scenario = "Compressed().Sha256() over 64 MiB";
    private const string ReadAllScenario = "ReadAll of 50 MB";
    private const string ConcatScenario = "Concat of 1000 sources of 4 KiB";
    private const string TakeScenario = "Take 16 bytes of a 64 MiB file";
    private const int HeadSize = 16;

    private byte[] content = [];
    private string file = "";
    private IByteSource rx = null!;
    private IByteSource pull = null!;

    [GlobalSetup(Targets = new[] { nameof(WriteTo_Rx), nameof(WriteTo_Pull) })]
    public async Task SetUpWriteTo()
    {
        content = Content(256 * 1024 * 1024);
        rx = RxCore.FromBytes(content);
        pull = Pull.Benchmarks.PullCore.FromBytes(content);

        Expect(await Written(rx, RxCore.WriteTo), content);
        Expect(await Written(pull, Pull.Benchmarks.PullCore.WriteTo), content);
    }

    [Benchmark(Baseline = true), BenchmarkCategory(WriteToScenario)]
    public Task<Result> WriteTo_Rx() => RxCore.WriteTo(rx, Stream.Null);

    [Benchmark, BenchmarkCategory(WriteToScenario)]
    public Task<Result> WriteTo_Pull() => Pull.Benchmarks.PullCore.WriteTo(pull, Stream.Null);

    [GlobalSetup(Targets = new[] { nameof(CompressedSha256_Rx), nameof(CompressedSha256_Pull) })]
    public async Task SetUpCompressedSha256()
    {
        content = Content(64 * 1024 * 1024);
        rx = RxCore.FromBytes(content);
        pull = Pull.Benchmarks.PullCore.FromBytes(content);

        var hash = await RxCore.CompressedSha256(rx);
        Expect(await Pull.Benchmarks.PullCore.CompressedSha256(pull), hash);
        if (hash.Length != 32)
        {
            throw new InvalidOperationException($"{CompressedSha256Scenario}: a hash of {hash.Length} bytes.");
        }
    }

    [Benchmark(Baseline = true), BenchmarkCategory(CompressedSha256Scenario)]
    public Task<byte[]> CompressedSha256_Rx() => RxCore.CompressedSha256(rx);

    [Benchmark, BenchmarkCategory(CompressedSha256Scenario)]
    public Task<Result<byte[]>> CompressedSha256_Pull() => Pull.Benchmarks.PullCore.CompressedSha256(pull);

    [GlobalSetup(Targets = new[] { nameof(ReadAll_Rx), nameof(ReadAll_Pull) })]
    public async Task SetUpReadAll()
    {
        content = Content(50_000_000);
        rx = RxCore.FromBytes(content);
        pull = Pull.Benchmarks.PullCore.FromBytes(content);

        Expect(await RxCore.ReadAll(rx), content);
        Expect(await Pull.Benchmarks.PullCore.ReadAll(pull), content);
    }

    [Benchmark(Baseline = true), BenchmarkCategory(ReadAllScenario)]
    public Task<Result<byte[]>> ReadAll_Rx() => RxCore.ReadAll(rx);

    [Benchmark, BenchmarkCategory(ReadAllScenario)]
    public Task<Result<byte[]>> ReadAll_Pull() => Pull.Benchmarks.PullCore.ReadAll(pull);

    [GlobalSetup(Targets = new[] { nameof(Concat_Rx), nameof(Concat_Pull) })]
    public async Task SetUpConcat()
    {
        content = Content(1000 * 4096);
        var parts = content.Chunk(4096).ToArray();
        rx = RxCore.Concat(parts);
        pull = Pull.Benchmarks.PullCore.Concat(parts);

        Expect(await Written(rx, RxCore.WriteTo), content);
        Expect(await Written(pull, Pull.Benchmarks.PullCore.WriteTo), content);
    }

    [Benchmark(Baseline = true), BenchmarkCategory(ConcatScenario)]
    public Task<Result> Concat_Rx() => RxCore.WriteTo(rx, Stream.Null);

    [Benchmark, BenchmarkCategory(ConcatScenario)]
    public Task<Result> Concat_Pull() => Pull.Benchmarks.PullCore.WriteTo(pull, Stream.Null);

    [GlobalSetup(Targets = new[] { nameof(Take_Rx), nameof(Take_Pull) })]
    public async Task SetUpTake()
    {
        content = Content(64 * 1024 * 1024);
        file = global::System.IO.Path.GetTempFileName();
        await File.WriteAllBytesAsync(file, content);
        rx = RxCore.FromFile(file);
        pull = Pull.Benchmarks.PullCore.FromFile(file);

        var head = content[..HeadSize];
        Expect(await RxCore.Head(rx, HeadSize), head);
        Expect(await Pull.Benchmarks.PullCore.Head(pull, HeadSize), head);
    }

    [Benchmark(Baseline = true), BenchmarkCategory(TakeScenario)]
    public Task<byte[]> Take_Rx() => RxCore.Head(rx, HeadSize);

    [Benchmark, BenchmarkCategory(TakeScenario)]
    public Task<Result<byte[]>> Take_Pull() => Pull.Benchmarks.PullCore.Head(pull, HeadSize);

    [GlobalCleanup(Targets = new[] { nameof(Take_Rx), nameof(Take_Pull) })]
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

    private static async Task<Result<byte[]>> Written(IByteSource source, Func<IByteSource, Stream, Task<Result>> write)
    {
        using var destination = new MemoryStream();
        var written = await write(source, destination);
        return written.Map(() => destination.ToArray());
    }

    private static void Expect(Result<byte[]> actual, byte[] expected)
    {
        if (actual.IsFailure)
        {
            throw new InvalidOperationException($"The read failed: {actual.Error}");
        }

        Expect(actual.Value, expected);
    }

    private static void Expect(byte[] actual, byte[] expected)
    {
        if (!actual.AsSpan().SequenceEqual(expected))
        {
            throw new InvalidOperationException($"The read gave {actual.Length} bytes that are not the {expected.Length} expected.");
        }
    }
}
