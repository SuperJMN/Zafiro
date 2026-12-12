using System.IO.Abstractions;

namespace Zafiro.DivineBytes.System.IO;

/// <summary>
/// A directory of a file system (System.IO.Abstractions) as a container, read lazily: each enumeration of
/// <see cref="Subcontainers"/> or <see cref="Resources"/> lists the directory again, and each read of a resource
/// opens its file again.
/// </summary>
/// <param name="directoryInfo">The directory to expose.</param>
public class DirectoryContainer(IDirectoryInfo directoryInfo) : INamedContainer
{
    /// <summary>The directory's name.</summary>
    public string Name => directoryInfo.Name;

    /// <summary>The subdirectories, listed from the file system on each enumeration.</summary>
    public IEnumerable<INamedContainer> Subcontainers => directoryInfo
        .GetDirectories()
        .Select(info => new DirectoryContainer(info));

    /// <summary>
    /// The files, listed from the file system on each enumeration. A file's length is the one the listing saw, and
    /// each read of it opens the file.
    /// </summary>
    public IEnumerable<INamedByteSource> Resources => directoryInfo
        .GetFiles()
        .Select(info => new FileResource(info));
}