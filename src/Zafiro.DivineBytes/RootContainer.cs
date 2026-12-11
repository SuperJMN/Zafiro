namespace Zafiro.DivineBytes;

/// <summary>
/// The root of a tree, which has no name. A named container is a <see cref="Container"/>.
/// </summary>
public class RootContainer : IContainer
{
    public IEnumerable<INamedContainer> Subcontainers { get; }
    public IEnumerable<INamedByteSource> Resources { get; }

    public RootContainer(IEnumerable<INamedByteSource> resources, IEnumerable<INamedContainer> subcontainers)
    {
        Resources = resources.ToList();
        Subcontainers = subcontainers.ToList();
    }

    public override string ToString()
    {
        return $"Root container ({Resources.Count()} files, {Subcontainers.Count()} subdirs)";
    }
}
