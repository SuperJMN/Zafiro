using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull.Benchmarks;

/// <summary>
/// The pull half of <see cref="DivineBytes.Benchmarks.PullVsRx"/>: the scenarios of line 10 of #176 over the internal
/// pull core, each with its default chunk size. Under <c>Zafiro.DivineBytes.Pull</c>, every name here binds to the pull
/// member (section 9 of <c>docs/DivineBytes-pull-core.md</c>); the cut (#185) changes only the namespace line.
/// </summary>
internal static class PullCore
{
    public static IByteSource FromBytes(byte[] bytes) => ByteSource.FromBytes(bytes);

    public static IByteSource FromFile(string path) => ByteSource.FromStreamFactory(() => File.OpenRead(path));

    public static IByteSource Concat(IEnumerable<byte[]> parts) => ByteSource.Concat(parts.Select(part => ByteSource.FromBytes(part)));

    public static Task<Result> WriteTo(IByteSource source, Stream destination) => source.WriteTo(destination);

    public static Task<Result<byte[]>> ReadAll(IByteSource source) => source.ReadAll();

    public static Task<Result<byte[]>> CompressedSha256(IByteSource source) => source.Compressed().Sha256();

    public static Task<Result<byte[]>> Head(IByteSource source, int count) => source.Take(count).ReadAll();
}
