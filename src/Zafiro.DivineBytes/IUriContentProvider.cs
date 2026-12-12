using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>What creates the byte source of a URI, before <see cref="ByteSource.FromUri(Uri, System.Net.Http.HttpClient)"/>.</summary>
[Obsolete(ByteSourceUriFactoryMethods.Obsolete + " Where the creation has to be replaced, pass a Func<Uri, IByteSource>.")]
public interface IUriContentProvider
{
    Task<Result<IByteSource>> GetByteSourceAsync(Uri uri, CancellationToken cancellationToken = default);
}
