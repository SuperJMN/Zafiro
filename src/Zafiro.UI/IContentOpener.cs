using Zafiro.DivineBytes;

namespace Zafiro.UI;

public interface IContentOpener
{
    Task<Result> Open(IByteSource contents, string name);
}