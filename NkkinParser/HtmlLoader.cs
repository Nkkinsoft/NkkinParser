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
    /// <summary>Optional per-request timeout. When null, the HTTP client's default timeout applies.</summary>
    public TimeSpan? Timeout { get; init; }
    /// <summary>Whether the shared HTTP client follows redirect responses. Defaults to true. Ignored when a custom <see cref="HttpClient"/> is passed.</summary>
    public bool AllowAutoRedirect { get; init; } = true;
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
    private const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/136.0.0.0 Safari/537.36";
    private const string DefaultAccept = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8";
    private const string DefaultAcceptLanguage = "en-US,en;q=0.9";

    private static readonly HttpClient SharedClient = CreateClient(allowAutoRedirect: true);
    private static readonly Lazy<HttpClient> SharedNoRedirectClient = new(() => CreateClient(allowAutoRedirect: false));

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
        if (options.Timeout is { } timeout && timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "Timeout must be positive.");

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        foreach (var header in options.Headers)
        {
            if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value))
                throw new ArgumentException($"'{header.Key}' is not a valid request header.", nameof(options));
        }

        // Apply browser-like defaults per request only when using the shared client and the caller
        // did not supply those headers, so custom values replace rather than append to defaults.
        if (httpClient is null)
        {
            if (!request.Headers.Contains("User-Agent"))
                request.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
            if (!request.Headers.Contains("Accept"))
                request.Headers.TryAddWithoutValidation("Accept", DefaultAccept);
            if (!request.Headers.Contains("Accept-Language"))
                request.Headers.TryAddWithoutValidation("Accept-Language", DefaultAcceptLanguage);
        }

        var client = httpClient ?? (options.AllowAutoRedirect ? SharedClient : SharedNoRedirectClient.Value);
        CancellationTokenSource? timeoutCts = null;
        CancellationToken effectiveToken = cancellationToken;
        if (options.Timeout is { } reqTimeout)
        {
            timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(reqTimeout);
            effectiveToken = timeoutCts.Token;
        }

        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, effectiveToken).ConfigureAwait(false);

            // Fail fast on non-Cloudflare error responses before downloading up to MaxResponseBytes.
            if (!response.IsSuccessStatusCode &&
                !(options.DetectCloudflareChallenge && IsCloudflareResponse(response)))
            {
                response.EnsureSuccessStatusCode();
            }

            using var buffer = await ReadBoundedAsync(response.Content, options.MaxResponseBytes, effectiveToken).ConfigureAwait(false);
            ReadOnlySpan<byte> data = buffer.TryGetBuffer(out var segment) ? segment.AsSpan() : buffer.ToArray();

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
        finally
        {
            timeoutCts?.Dispose();
        }
    }

    private static HttpClient CreateClient(bool allowAutoRedirect)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = allowAutoRedirect,
            // Stateless shared client: never leak cookies between unrelated callers/sites.
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        };

        return new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(30) };
    }

    private static async Task<MemoryStream> ReadBoundedAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is long length && length > maxBytes)
            throw new HttpRequestException($"The response is {length} bytes, exceeding the configured {maxBytes}-byte limit.");

        await using var input = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var output = new MemoryStream(content.Headers.ContentLength is > 0 and <= int.MaxValue ? (int)Math.Min(content.Headers.ContentLength.Value, maxBytes) : DefaultBufferSize);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(DefaultBufferSize);
        try
        {
            while (true)
            {
                int read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                if (output.Length + read > maxBytes)
                {
                    output.Dispose();
                    throw new HttpRequestException($"The response exceeded the configured {maxBytes}-byte limit.");
                }
                output.Write(buffer, 0, read);
            }
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool IsCloudflareResponse(HttpResponseMessage response) =>
        response.Headers.Contains("cf-ray") ||
        (response.Headers.Server?.Any(p => p.Product?.Name?.Contains("cloudflare", StringComparison.OrdinalIgnoreCase) == true) ?? false);

    private static bool IsCloudflareChallenge(HttpResponseMessage response, ReadOnlySpan<byte> body)
    {
        if (!IsCloudflareResponse(response)) return false;

        if (response.Headers.TryGetValues("cf-mitigated", out var mitigated))
        {
            foreach (var v in mitigated)
            {
                if (v.Contains("challenge", StringComparison.OrdinalIgnoreCase)) return true;
            }
        }

        // Without cf-mitigated: challenge, body markers only indicate an interstitial on error statuses
        // (e.g. 403/503), avoiding false positives on 200 OK pages behind Cloudflare that mention the phrases.
        if (response.IsSuccessStatusCode || body.Length == 0) return false;

        string sample = System.Text.Encoding.UTF8.GetString(body[..Math.Min(body.Length, 32 * 1024)]);
        return sample.Contains("cf-chl-", StringComparison.OrdinalIgnoreCase) ||
               sample.Contains("challenge-platform", StringComparison.OrdinalIgnoreCase) ||
               sample.Contains("Just a moment...", StringComparison.OrdinalIgnoreCase);
    }
}
