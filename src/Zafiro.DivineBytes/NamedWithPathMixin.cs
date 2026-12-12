namespace Zafiro.DivineBytes;

/// <summary>
/// Extensions for <see cref="INamedWithPath"/>.
/// </summary>
public static class NamedWithPathMixin
{
    /// <summary>
    /// The path of the item itself: the path of the directory that holds it followed by its name, such as
    /// <c>css/site.css</c>.
    /// </summary>
    public static Path FullPath(this INamedWithPath rooted) => rooted.Path.Combine(rooted.Name);
}
