namespace Zafiro.DivineBytes;

/// <summary>
/// A named byte source located in a tree: its <see cref="IHavePath.Path"/> is the directory that holds it, and
/// <see cref="NamedWithPathMixin.FullPath(INamedWithPath)"/> its own path.
/// </summary>
public interface INamedByteSourceWithPath : INamedWithPath, INamedByteSource;
