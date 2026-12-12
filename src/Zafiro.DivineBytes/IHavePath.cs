namespace Zafiro.DivineBytes;

/// <summary>
/// Something located in a tree by the path of the directory that holds it.
/// </summary>
public interface IHavePath
{
    /// <summary>
    /// The path of the directory that holds it, relative to the root of the tree; <see cref="DivineBytes.Path.Empty"/>
    /// at the root. It does not include its own name.
    /// </summary>
    public Path Path { get; }
}
