using System.Buffers;
using System.Net;
using System.Net.Http.Headers;

namespace NkkinParser;

/// <summary>Controls HTTP fetching performed by <see cref="HtmlLoader"/>.</summary>
public sealed class HtmlLoadOptions
{
    /// <summary>Maximum decompressed response size. Defaults to 32 MiB.</summary>
    public int MaxResponseBytes { get; init; } = 32 * 1024 * 1024;
    /// <summary>Whether known Cloudflare verification responses produce a specialized exception.</summary>
    public bool DetectCloudflareChallenge { get; init; } = true;
    /// <summary>Additional request headers, such as authorization or an application-specific user agent.</summary>
    public IDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Indicates that the response contains a Cloudflare browser verification page rather than target HTML.</summary>
public sealed class CloudflareChallengeException : HttpRequestException
{
    /// <summary>Gets the final request URI that returned the challenge.</summary>
    public Uri? RequestUri { get; }

    internal CloudflareChallengeException(Uri? requestUri, HttpStatusCode statusCode)
        : base($"Cloudflare returned a browser verification challenge for '{requestUri}'. Use authorized session cookies, the site's API, or a browser session you control.", null, statusCode)
    {
        RequestUri = requestUri;
    }
}

/// <summary>Downloads and parses HTML documents directly from HTTP or HTTPS URLs.</summary>
public static class HtmlLoader
{
    private const int DefaultBufferSize = 16 * 1024;
    private static readonly HttpClient SharedClient = CreateClient();

    /// <summary>Downloads and parses a URL using the shared configured HTTP client.</summary>
    public static Task<Document> LoadAsync(string url, CancellationToken cancellationToken = default) =>
        LoadAsync(new Uri(url, UriKind.Absolute), null, null, cancellationToken);

    /// <summary>Downloads and parses a URL using the shared configured HTTP client.</summary>
    public static Task<Document> LoadAsync(Uri url, HtmlLoadOptions? options = null, CancellationToken cancellationToken = default) =>
        LoadAsync(url, options, null, cancellationToken);

    /// <summary>Downloads and parses a URL using an optional caller-owned HTTP client.</summary>
    /// <remarks>The supplied client is not disposed. It may carry cookies, proxy settings, or authorization configured by the caller.</remarks>
    public static async Task<Document> LoadAsync(
        Uri url,
        HtmlLoadOptions? options,
        HttpClient? httpClient,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("Only absolute HTTP and HTTPS URLs are supported.", nameof(url));

        options ??= new HtmlLoadOptions();
        if (options.MaxResponseBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxResponseBytes must be positive.");

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        foreach (var header in options.Headers)
        {
            if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value))
                throw new ArgumentException($"'{header.Key}' is not a valid request header.", nameof(options));
        }

        var client = httpClient ?? SharedClient;
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        byte[] data = await ReadBoundedAsync(response.Content, options.MaxResponseBytes, cancellationToken).ConfigureAwait(false);

        if (options.DetectCloudflareChallenge && IsCloudflareChallenge(response, data))
            throw new CloudflareChallengeException(response.RequestMessage?.RequestUri ?? url, response.StatusCode);

        response.EnsureSuccessStatusCode();

        // As in a browser, the Content-Type charset outranks <meta charset> (a BOM still wins).
        var transportEncoding = EncodingDetector.GetEncoding(response.Content.Headers.ContentType?.CharSet);
        var document = HtmlParser.Parse(data, transportEncoding);
        // The final URL after redirects, so relative links resolve against where the page really lives.
        document.BaseUri = response.RequestMessage?.RequestUri ?? url;
        return document;
    }

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            UseCookies = true,
            CookieContainer = new CookieContainer(),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        };

        var client = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/136.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
        return client;
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is long length && length > maxBytes)
            throw new HttpRequestException($"The response is {length} bytes, exceeding the configured {maxBytes}-byte limit.");

        await using var input = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream(content.Headers.ContentLength is > 0 and <= int.MaxValue ? (int)content.Headers.ContentLength.Value : DefaultBufferSize);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(DefaultBufferSize);
        try
        {
            while (true)
            {
                int read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                if (output.Length + read > maxBytes)
                    throw new HttpRequestException($"The response exceeded the configured {maxBytes}-byte limit.");
                output.Write(buffer, 0, read);
            }
            return output.ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool IsCloudflareChallenge(HttpResponseMessage response, ReadOnlySpan<byte> body)
    {
        bool cloudflare = response.Headers.Contains("cf-ray") ||
            (response.Headers.Server?.Any(p => p.Product?.Name?.Contains("cloudflare", StringComparison.OrdinalIgnoreCase) == true) ?? false);
        if (!cloudflare) return false;

        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.ServiceUnavailable) return true;
        if (body.Length == 0) return false;

        string sample = System.Text.Encoding.UTF8.GetString(body[..Math.Min(body.Length, 32 * 1024)]);
        return sample.Contains("cf-chl-", StringComparison.OrdinalIgnoreCase) ||
               sample.Contains("challenge-platform", StringComparison.OrdinalIgnoreCase) ||
               sample.Contains("Just a moment...", StringComparison.OrdinalIgnoreCase);
    }
}
