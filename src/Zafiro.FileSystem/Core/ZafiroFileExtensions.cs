using System.Reactive.Concurrency;
using System.Reactive.Linq;
using CSharpFunctionalExtensions;
using Zafiro.CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

namespace Zafiro.FileSystem.Core;

public static class ZafiroFileExtensions
{
    public static IZafiroFile Mirror(this IZafiroFile file, Path root, IZafiroDirectory destinationRoot)
    {
        var relativeToRoot = file.Path.MakeRelativeTo(root);
        var translatedPath = destinationRoot.Path.Combine(relativeToRoot);
        var equivalentIn = destinationRoot.FileSystem.GetFile(translatedPath);
        return equivalentIn;
    }

    public static Task<Result<bool>> AreEqual(this IZafiroFile one, IZafiroFile two, IFileCompareStrategy strategy)
    {
        return strategy.Compare(one, two);
    }
}