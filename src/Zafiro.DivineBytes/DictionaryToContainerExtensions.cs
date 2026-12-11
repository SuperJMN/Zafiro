using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

public static class DictionaryToContainerExtensions
{
    /// <summary>
    /// Builds a directory tree from pairs of file paths and their byte sources.
    /// </summary>
    /// <remarks>
    /// A path is split on <c>/</c>, and empty segments are dropped, so <c>/a</c>, <c>a/</c> and <c>a</c> denote the
    /// same path. The build fails, naming the path, when two keys denote the same path, when a path is both a file
    /// and a directory, when a key has no segment, when a segment is <c>.</c> or <c>..</c>, or when a directory
    /// segment is not a name a <see cref="Container"/> accepts (whitespace). Each directory lists its files and
    /// its subdirectories in the order of the first key that names them.
    /// </remarks>
    /// <param name="pathContents">Pairs whose keys are file paths and whose values are the files' content</param>
    /// <returns>The root of the tree, which has no name, or the first invalid path</returns>
    public static Result<RootContainer> ToDirectoryTree(this IEnumerable<KeyValuePair<string, IByteSource>> pathContents)
    {
        var root = new DirectoryNode();

        foreach (var (key, content) in pathContents)
        {
            var added = root.Add(key, content);
            if (added.IsFailure)
            {
                return Result.Failure<RootContainer>(added.Error);
            }
        }

        return Result.Success(new RootContainer(root.Resources(), root.Subcontainers()));
    }

    /// <summary>
    /// Builds a directory tree as <see cref="ToDirectoryTree(IEnumerable{KeyValuePair{string, IByteSource}})"/> does
    /// and names its root. It fails when <paramref name="rootName"/> is not a name a <see cref="Container"/> accepts.
    /// </summary>
    [Obsolete("Use ToDirectoryTree().Map(root => root.WithName(rootName)).")]
    public static Result<Container> ToDirectoryTree(this IEnumerable<KeyValuePair<string, IByteSource>> pathContents, string rootName)
    {
        if (!Container.IsValidName(rootName))
        {
            return Result.Failure<Container>($"The root name '{rootName}' is not a container's name");
        }

        return pathContents.ToDirectoryTree().Map(root => root.WithName(rootName));
    }

    private sealed class DirectoryNode
    {
        private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
        private readonly List<string> names = new();

        public Result Add(string key, IByteSource content)
        {
            var segments = new Path(key).RouteFragments.ToArray();

            if (segments.Length == 0)
            {
                return Result.Failure($"The key '{key}' has no path segment");
            }

            if (segments.Any(segment => segment is "." or ".."))
            {
                return Result.Failure($"The key '{key}' has a '.' or '..' segment");
            }

            if (!segments[..^1].All(Container.IsValidName))
            {
                return Result.Failure($"The key '{key}' has a directory segment that is not a container's name");
            }

            var directory = this;
            for (var i = 0; i < segments.Length - 1; i++)
            {
                var subdirectory = directory.Subdirectory(segments[i], key, segments, i);
                if (subdirectory.IsFailure)
                {
                    return subdirectory;
                }

                directory = subdirectory.Value;
            }

            var name = segments[^1];
            if (directory.entries.TryGetValue(name, out var existing))
            {
                var path = string.Join('/', segments);
                return existing.Directory is null
                    ? Result.Failure($"The keys '{existing.Key}' and '{key}' denote the same path '{path}'")
                    : Result.Failure($"The path '{path}' is a directory (key '{existing.Key}') and a file (key '{key}')");
            }

            directory.AddEntry(name, new Entry(key, content, null));
            return Result.Success();
        }

        private Result<DirectoryNode> Subdirectory(string name, string key, string[] segments, int index)
        {
            if (!entries.TryGetValue(name, out var existing))
            {
                var subdirectory = new DirectoryNode();
                AddEntry(name, new Entry(key, null, subdirectory));
                return subdirectory;
            }

            if (existing.Directory is null)
            {
                var path = string.Join('/', segments.Take(index + 1));
                return Result.Failure<DirectoryNode>($"The path '{path}' is a file (key '{existing.Key}') and a directory (key '{key}')");
            }

            return existing.Directory;
        }

        private void AddEntry(string name, Entry entry)
        {
            entries.Add(name, entry);
            names.Add(name);
        }

        public IEnumerable<INamedByteSource> Resources()
        {
            return EntriesInOrder()
                .Where(e => e.Entry.Content is not null)
                .Select(e => new Resource(e.Name, e.Entry.Content!));
        }

        public IEnumerable<INamedContainer> Subcontainers()
        {
            return EntriesInOrder()
                .Where(e => e.Entry.Directory is not null)
                .Select(e => new Container(e.Name, e.Entry.Directory!.Resources(), e.Entry.Directory.Subcontainers()));
        }

        private IEnumerable<(string Name, Entry Entry)> EntriesInOrder()
        {
            return names.Select(name => (name, entries[name]));
        }
    }

    /// <summary>
    /// A file (with its content) or a directory, with the key that created it.
    /// </summary>
    private sealed record Entry(string Key, IByteSource? Content, DirectoryNode? Directory);
}
