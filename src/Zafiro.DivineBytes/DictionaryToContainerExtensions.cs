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
    /// and a directory, when a key has no segment, or when a segment is <c>.</c> or <c>..</c>. Each directory lists
    /// its files and its subdirectories in the order of the first key that names them.
    /// </remarks>
    /// <param name="pathContents">Pairs whose keys are file paths and whose values are the files' content</param>
    /// <param name="rootName">Name for the root directory</param>
    /// <returns>The root directory, or the first invalid path</returns>
    public static Result<Container> ToDirectoryTree(this IEnumerable<KeyValuePair<string, IByteSource>> pathContents, string rootName = "")
    {
        var root = new DirectoryNode();

        foreach (var (key, content) in pathContents)
        {
            var added = root.Add(key, content);
            if (added.IsFailure)
            {
                return Result.Failure<Container>(added.Error);
            }
        }

        return Result.Success(root.ToContainer(rootName));
    }

    private sealed class DirectoryNode
    {
        private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
        private readonly List<string> names = new();

        public Result Add(string key, IByteSource content)
        {
            var segments = key.Split('/', StringSplitOptions.RemoveEmptyEntries);

            if (segments.Length == 0)
            {
                return Result.Failure($"The key '{key}' has no path segment");
            }

            if (segments.Any(segment => segment is "." or ".."))
            {
                return Result.Failure($"The key '{key}' has a '.' or '..' segment");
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

        public Container ToContainer(string name)
        {
            var entriesInOrder = names.Select(n => (Name: n, Entry: entries[n])).ToList();

            var resources = entriesInOrder
                .Where(e => e.Entry.Content is not null)
                .Select(e => (INamedByteSource)new Resource(e.Name, e.Entry.Content!));

            var subcontainers = entriesInOrder
                .Where(e => e.Entry.Directory is not null)
                .Select(e => (INamedContainer)e.Entry.Directory!.ToContainer(e.Name));

            return new Container(name, resources, subcontainers);
        }
    }

    /// <summary>
    /// A file (with its content) or a directory, with the key that created it.
    /// </summary>
    private sealed record Entry(string Key, IByteSource? Content, DirectoryNode? Directory);
}
