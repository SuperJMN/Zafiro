using System.Net.Http;
using CSharpFunctionalExtensions;
using Zafiro;

namespace Zafiro.DivineBytes;

/// <summary>What the byte sources over the content of an HTTP or HTTPS URI decide about a URI, and their request.</summary>
internal static class HttpByteSource
{
    /// <summary>Checks, without any I/O, that the URI is an absolute one these sources can download.</summary>
    public static Result<Uri> Supports(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        if (!uri.IsAbsoluteUri)
        {
            return Result.Failure<Uri>($"Unsupported URI: {uri}. Only absolute HTTP and HTTPS URIs are supported.");
        }

        return uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps
            ? Result.Success(uri)
            : Result.Failure<Uri>($"Unsupported URI scheme: {uri.Scheme}. Only HTTP and HTTPS are supported.");
    }

    /// <summary>Reads, without any I/O, a string as an absolute URI.</summary>
    public static Result<Uri> Parse(string uri)
    {
        return Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
            ? Result.Success(parsed)
            : Result.Failure<Uri>($"Invalid URI: {uri}");
    }

    /// <summary>
    /// Sends a request for <paramref name="uri"/> and returns the body of its successful response, as a stream that
    /// disposes the response. A failure that is not the cancellation of <paramref name="cancellationToken"/> is an
    /// <see cref="HttpRequestException"/> that names the URI, with the cause as its inner exception.
    /// </summary>
    public static async Task<Stream> Open(HttpClient client, Uri uri, CancellationToken cancellationToken)
    {
        HttpResponseMessage? response = null;
        try
        {
            response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await HttpResponseMessageStream.Create(response).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            response?.Dispose();

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new HttpRequestException($"Could not download {uri}: {ex.Message}", ex, (ex as HttpRequestException)?.StatusCode);
        }
    }
}
