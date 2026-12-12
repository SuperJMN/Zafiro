namespace Zafiro.DivineBytes;

/// <summary>
/// A node of a tree of byte sources, such as a directory: the resources it holds and the containers nested in it.
/// It has no name; a named node is an <see cref="INamedContainer"/>.
/// </summary>
public interface IContainer
{
    /// <summary>The containers directly inside this one, such as subdirectories.</summary>
    IEnumerable<INamedContainer> Subcontainers { get; }

    /// <summary>The byte sources directly inside this one, such as files.</summary>
    IEnumerable<INamedByteSource> Resources { get; }
}
