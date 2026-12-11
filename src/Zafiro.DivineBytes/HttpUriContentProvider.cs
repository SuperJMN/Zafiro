using System.Net.Http;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// HTTP URI content provider implementation that uses HttpClient to download content from HTTP/HTTPS URIs
/// </summary>
public class HttpUriContentProvider : IUriContentProvider, IDisposable
{
    private readonly HttpClient httpClient;
    private readonly bool ownsHttpClient;

    /// <summary>
    /// Creates a new instance using an externally provided HttpClient
    /// </summary>
    /// <param name="httpClient">The HttpClient to use for downloads</param>
    public HttpUriContentProvider(HttpClient httpClient)
    {
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        ownsHttpClient = false;
    }

    /// <summary>
    /// Creates a new instance with an internal HttpClient (for simple cases)
    /// </summary>
    public HttpUriContentProvider()
    {
        httpClient = new HttpClient();
        ownsHttpClient = true;
    }

    /// <summary>
    /// Creates a source over the content of an HTTP or HTTPS URI. Creating it sends nothing: each subscription
    /// sends its own request with this provider's <see cref="HttpClient"/> and streams the response body, as the
    /// contract of <see cref="IByteSource"/> says.
    /// </summary>
    /// <remarks>
    /// A network error or a status that is not a success fails the read (<c>OnError</c> of the subscription, a
    /// failed <c>Result</c> of <c>ReadAll</c> or <c>WriteTo</c>) with a message that names the URI. Cancelling the
    /// token of the read, or disposing its subscription, cancels the request in flight, and the response is disposed
    /// when the subscription completes, fails or is disposed. <see cref="IByteSource.Length"/> is empty, since the
    /// length is known only once a request is answered. The source reads with this provider's client: a provider
    /// built without one disposes it with itself, after which its sources fail when they are read.
    /// Known gap: a response that arrives after its subscription was disposed is not disposed yet, as
    /// <see cref="ByteSource.FromAsyncStreamFactory(Func{Task{Stream}}, int)"/> says.
    /// </remarks>
    /// <param name="uri">The HTTP or HTTPS URI of the content.</param>
    /// <param name="cancellationToken">Not used: creating the source does no I/O. Cancel a read with the token of that read.</param>
    /// <returns>The source, or a failure when <paramref name="uri"/> is not an absolute HTTP or HTTPS URI.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is null.</exception>
    public Task<Result<IByteSource>> GetByteSourceAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(HttpByteSource.Supports(uri).Map(supported => HttpByteSource.Create(supported, httpClient)));
    }

    public void Dispose()
    {
        if (ownsHttpClient)
        {
            httpClient?.Dispose();
        }
    }
}
