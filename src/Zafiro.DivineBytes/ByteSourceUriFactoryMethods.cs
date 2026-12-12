using System.Net.Http;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// The entry points that built a byte source from a URI before <see cref="ByteSource.FromUri(Uri, HttpClient)"/>.
/// Each returns a task that is already complete, and a failure for a string that is not an absolute URI or a URI
/// that is not an HTTP or HTTPS one. Their source reads as the one of
/// <see cref="ByteSource.FromUri(Uri, HttpClient)"/> does, one request per read, and the token they take is not
/// used, since creating it does no I/O: a read is cancelled with its own token.
/// </summary>
public static class ByteSourceUriFactoryMethods
{
    internal const string Obsolete = "Use ByteSource.FromUri(uri, httpClient): it returns the source without a task, takes the HttpClient of the application and no token (a read is cancelled with its own). This member is removed in the next major version.";

    /// <summary>The client of the entry points that take none: one for the process, instead of one per read.</summary>
    private static readonly HttpClient SharedClient = new();

    /// <summary>Creates a source over the content of an HTTP or HTTPS URI, as <see cref="ByteSource.FromUri(Uri, HttpClient)"/> does.</summary>
    /// <param name="uri">The URI from which to obtain the content</param>
    /// <param name="httpClient">The HttpClient that sends the request of each read</param>
    /// <param name="cancellationToken">Not used.</param>
    /// <returns>The source, or a failure when <paramref name="uri"/> is not an absolute HTTP or HTTPS URI.</returns>
    [Obsolete(Obsolete)]
    public static Task<Result<IByteSource>> FromUri(
        Uri uri,
        HttpClient httpClient,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Checked(uri, httpClient));
    }

    /// <summary>Creates a source over the content of an HTTP or HTTPS URI, as <see cref="ByteSource.FromUri(string, HttpClient)"/> does.</summary>
    /// <param name="uriString">The URI string from which to obtain the content</param>
    /// <param name="httpClient">The HttpClient that sends the request of each read</param>
    /// <param name="cancellationToken">Not used.</param>
    /// <returns>The source, or a failure when <paramref name="uriString"/> is not an absolute HTTP or HTTPS URI.</returns>
    [Obsolete(Obsolete)]
    public static Task<Result<IByteSource>> FromUri(
        this string uriString,
        HttpClient httpClient,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(HttpByteSource.Parse(uriString).Bind(uri => Checked(uri, httpClient)));
    }

    /// <summary>
    /// Creates a source over the content of an HTTP or HTTPS URI, as <see cref="ByteSource.FromUri(Uri, HttpClient)"/>
    /// does, with an <see cref="HttpClient"/> that every source of this method shares, which has none of the
    /// handlers or the proxy of the application.
    /// </summary>
    /// <param name="uri">The URI from which to obtain the content</param>
    /// <param name="cancellationToken">Not used.</param>
    /// <returns>The source, or a failure when <paramref name="uri"/> is not an absolute HTTP or HTTPS URI.</returns>
    [Obsolete(Obsolete)]
    public static Task<Result<IByteSource>> FromUri(
        this Uri uri,
        CancellationToken cancellationToken = default)
    {
        return FromUri(uri, SharedClient, cancellationToken);
    }

    /// <inheritdoc cref="FromUri(Uri, CancellationToken)" path="/summary" />
    /// <param name="uriString">The URI string from which to obtain the content</param>
    /// <param name="cancellationToken">Not used.</param>
    /// <returns>The source, or a failure when <paramref name="uriString"/> is not an absolute HTTP or HTTPS URI.</returns>
    [Obsolete(Obsolete)]
    public static Task<Result<IByteSource>> FromUri(
        string uriString,
        CancellationToken cancellationToken = default)
    {
        return FromUri(uriString, SharedClient, cancellationToken);
    }

    /// <summary>
    /// The source of every obsolete entry point. A URI that <see cref="ByteSource.FromUri(Uri, HttpClient)"/> would
    /// give a failing source for is a failure here, at creation, and the source is the one over
    /// <see cref="IByteSource.Bytes"/>, which the terminals over it wait for when a read is cancelled, as they did.
    /// </summary>
    internal static Result<IByteSource> Checked(Uri uri, HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);

        return HttpByteSource.Supports(uri).Map(supported => HttpByteSource.Create(supported, client));
    }
}
