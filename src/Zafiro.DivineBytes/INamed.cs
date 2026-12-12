namespace Zafiro.DivineBytes;

/// <summary>
/// Something with a name, such as a file or a directory.
/// </summary>
public interface INamed
{
    /// <summary>Its name, without the path of what holds it.</summary>
    public string Name { get; }
}
