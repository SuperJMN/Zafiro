using System.Reactive.Concurrency;
using Zafiro.DivineBytes;
using Zafiro.FileSystem.Core;
using Zafiro.FileSystem.Mutable;

namespace Zafiro.FileSystem.Local;

public class File : IMutableFile
{
    public File(IFileInfo fileInfo)
    {
        FileInfo = fileInfo;
    }

    public IFileInfo FileInfo { get; }

    public IObservable<byte[]> Bytes { get; }
    public long Length { get; }

    public string Name => FileInfo.Name;

    /// <summary>
    /// Replaces the file's content with <paramref name="data"/> only once every byte is written: on failure or
    /// cancellation the file is as it was, absent or with its previous content. See
    /// <see cref="ByteSourceExtensions.WriteTo(IByteSource, IFileInfo, TimeSpan?, IScheduler?, CancellationToken)"/>.
    /// </summary>
    public Task<Result> SetContents(IByteSource data, IScheduler? scheduler, CancellationToken cancellationToken = default)
        => data.WriteTo(FileInfo, chunkReadTimeout: default, scheduler, cancellationToken);

    public async Task<Result<IByteSource>> GetContents()
    {
        return Result.Success(ByteSource.FromStreamFactory(() => FileInfo.OpenRead()));
    }

    public bool IsHidden => (FileInfo.Attributes & FileAttributes.Hidden) != 0;

    public async Task<Result> Delete()
    {
        return Result.Try(() => FileInfo.Delete());
    }

    public Task<Result<bool>> Exists()
    {
        throw new NotImplementedException();
    }

    public async Task<Result> Create()
    {
        return Result.Try(() =>
        {
            using (FileInfo.Create())
            {
            }
        });
    }
}