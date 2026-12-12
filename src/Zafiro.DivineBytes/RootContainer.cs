namespace Zafiro.DivineBytes;

/// <summary>
/// The root of a tree, which has no name. A named container is a <see cref="Container"/>.
/// </summary>
public class RootContainer : IContainer
{
    /// <inheritdoc />
    public IEnumerable<INamedContainer> Subcontainers { get; }

    /// <inheritdoc />
    public IEnumerable<INamedByteSource> Resources { get; }

    /// <summary>
    /// Creates the root of a tree with the given resources and subcontainers, which it copies when it is built.
    /// </summary>
    public RootContainer(IEnumerable<INamedByteSource> resources, IEnumerable<INamedContainer> subcontainers)
    {
        Resources = resources.ToList();
        Subcontainers = subcontainers.ToList();
    }

    /// <summary>Describes the root for debugging: how many files and subdirectories it holds.</summary>
    public override string ToString()
    {
        return $"Root container ({Resources.Count()} files, {Subcontainers.Count()} subdirs)";
    }
}
