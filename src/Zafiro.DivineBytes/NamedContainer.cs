namespace Zafiro.DivineBytes;

[Obsolete("Use Container, which validates its name the same way.")]
public class NamedContainer : Container
{
    public NamedContainer(string name, IEnumerable<INamedByteSource> resources, IEnumerable<INamedContainer> subcontainers)
        : base(name, resources, subcontainers)
    {
    }

    public NamedContainer(string name, params INamed[] contents)
        : base(name, contents)
    {
    }
}
