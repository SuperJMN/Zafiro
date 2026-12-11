namespace Zafiro.DivineBytes;

[Obsolete("Use Resource.")]
public class NamedByteSource : Resource
{
    public NamedByteSource(string name, IByteSource source) : base(name, source)
    {
        Source = source;
    }

    public IByteSource Source { get; }
}
