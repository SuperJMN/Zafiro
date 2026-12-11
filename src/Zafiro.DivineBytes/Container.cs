namespace Zafiro.DivineBytes;

/// <summary>
/// A named container, such as a directory: its name is never empty nor whitespace. The unnamed root of a tree is a
/// <see cref="RootContainer"/>.
/// </summary>
public class Container : INamedContainer
{
    public string Name { get; }
    public IEnumerable<INamedContainer> Subcontainers { get; }
    public IEnumerable<INamedByteSource> Resources { get; }

    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty or whitespace.</exception>
    public Container(string name, IEnumerable<INamedByteSource> files, IEnumerable<INamedContainer> directories)
    {
        if (!IsValidName(name))
        {
            throw new ArgumentException("A container must have a non-empty name", nameof(name));
        }

        Name = name;
        Resources = files.ToList();
        Subcontainers = directories.ToList();
    }

    /// <summary>
    /// Creates a container from mixed contents: the resources and the subcontainers among them.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty or whitespace.</exception>
    public Container(string name, params INamed[] contents)
        : this(name, contents.OfType<INamedByteSource>(), contents.OfType<INamedContainer>())
    {
    }

    // The one rule for a container's name: the constructors throw on it, and what builds containers from data
    // checks it first to fail as a Result.
    internal static bool IsValidName(string name) => !string.IsNullOrWhiteSpace(name);

    // Static factory method for fluent syntax
    public static Container Create(string name, IEnumerable<INamedByteSource> resources, IEnumerable<INamedContainer> subcontainers)
    {
        return new Container(name, resources, subcontainers);
    }

    public override string ToString()
    {
        return $"Directory: {Name} ({Resources.Count()} files, {Subcontainers.Count()} subdirs)";
    }
}
