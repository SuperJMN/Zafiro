using System.Net.Http;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes;

/// <summary>
/// Extension methods of <see cref="Uri"/> that built a byte source before
/// <see cref="ByteSource.FromUri(Uri, HttpClient)"/>.
/// </summary>
public static class ByteSourceUriExtensions
{
    /// <summary>Asks <paramref name="contentProvider"/> for the source of a URI.</summary>
    /// <param name="uri">The URI from which to obtain the content</param>
    /// <param name="contentProvider">The content provider that creates the source</param>
    /// <param name="cancellationToken">The token given to the provider</param>
    /// <returns>What the provider returns</returns>
    [Obsolete(ByteSourceUriFactoryMethods.Obsolete)]
    public static Task<Result<IByteSource>> ToByteSourceAsync(
        this Uri uri,
        IUriContentProvider contentProvider,
        CancellationToken cancellationToken = default)
    {
        return contentProvider.GetByteSourceAsync(uri, cancellationToken);
    }

    /// <inheritdoc cref="ByteSourceUriFactoryMethods.FromUri(Uri, HttpClient, CancellationToken)" />
    [Obsolete(ByteSourceUriFactoryMethods.Obsolete)]
    public static Task<Result<IByteSource>> ToByteSource(
        this Uri uri,
        HttpClient httpClient,
        CancellationToken cancellationToken = default)
    {
        return ByteSourceUriFactoryMethods.FromUri(uri, httpClient, cancellationToken);
    }
}

/// <summary>
/// Extension methods of a URI string that built a byte source before
/// <see cref="ByteSource.FromUri(string, HttpClient)"/>.
/// </summary>
public static class StringUriExtensions
{
    /// <summary>Asks <paramref name="contentProvider"/> for the source of the URI that a string writes.</summary>
    /// <param name="uriString">The URI string from which to obtain the content</param>
    /// <param name="contentProvider">The content provider that creates the source</param>
    /// <param name="cancellationToken">The token given to the provider</param>
    /// <returns>What the provider returns, or a failure when <paramref name="uriString"/> is not an absolute URI.</returns>
    [Obsolete(ByteSourceUriFactoryMethods.Obsolete)]
    public static Task<Result<IByteSource>> ToByteSource(
        this string uriString,
        IUriContentProvider contentProvider,
        CancellationToken cancellationToken = default)
    {
        return HttpByteSource.Parse(uriString).Bind(uri => contentProvider.GetByteSourceAsync(uri, cancellationToken));
    }

    /// <inheritdoc cref="ByteSourceUriFactoryMethods.FromUri(string, HttpClient, CancellationToken)" />
    [Obsolete(ByteSourceUriFactoryMethods.Obsolete)]
    public static Task<Result<IByteSource>> ToByteSource(
        this string uriString,
        HttpClient httpClient,
        CancellationToken cancellationToken = default)
    {
        return ByteSourceUriFactoryMethods.FromUri(uriString, httpClient, cancellationToken);
    }
}
