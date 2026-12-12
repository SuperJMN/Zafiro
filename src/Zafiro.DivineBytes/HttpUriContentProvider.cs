using System.Net.Http;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// The <see cref="IUriContentProvider"/> of HTTP and HTTPS URIs, which creates its sources with its
/// <see cref="HttpClient"/>, as <see cref="ByteSource.FromUri(Uri, HttpClient)"/> does with the one it is given.
/// </summary>
[Obsolete(ByteSourceUriFactoryMethods.Obsolete)]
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
    /// Creates a source over the content of an HTTP or HTTPS URI: creating it sends nothing, and each read sends
    /// its own request with this provider's <see cref="HttpClient"/>.
    /// </summary>
    /// <remarks>
    /// The source reads with this provider's client: a provider built without one disposes it with itself, after
    /// which its sources fail when they are read.
    /// </remarks>
    /// <param name="uri">The HTTP or HTTPS URI of the content.</param>
    /// <param name="cancellationToken">Not used: creating the source does no I/O. Cancel a read with the token of that read.</param>
    /// <returns>The source, or a failure when <paramref name="uri"/> is not an absolute HTTP or HTTPS URI.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is null.</exception>
    public Task<Result<IByteSource>> GetByteSourceAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(ByteSourceUriFactoryMethods.Checked(uri, httpClient));
    }

    public void Dispose()
    {
        if (ownsHttpClient)
        {
            httpClient?.Dispose();
        }
    }
}
