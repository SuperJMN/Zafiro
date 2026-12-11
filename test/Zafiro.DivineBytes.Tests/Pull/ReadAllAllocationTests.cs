namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>
/// What <c>ReadAll</c> allocates: line 8 of the done condition of #176. <see cref="GC.GetTotalAllocatedBytes"/>
/// counts every thread of the process, so this collection runs alone.
/// </summary>
[Collection(nameof(ReadAllAllocationTests))]
public class ReadAllAllocationTests
{
    private const int Size = 50_000_000;
    private const long Bound = 120_000_000;

    [Fact]
    public async Task ReadAll_of_a_50_MB_source_in_memory_allocates_at_most_120_MB()
    {
        var content = Enumerable.Range(0, Size).Select(i => (byte)i).ToArray();
        var source = ByteSource.FromBytes(content);

        var before = GC.GetTotalAllocatedBytes(precise: true);
        var result = await source.ReadAll();
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;

        Assert.Equal(content, result.Value);
        Assert.InRange(allocated, Size, Bound);
    }
}

[CollectionDefinition(nameof(ReadAllAllocationTests), DisableParallelization = true)]
public class ReadAllAllocationCollection;
