using System.Net;
using System.Text;
using Xunit;

namespace NkkinParser.Tests;

public class HtmlLoaderTests
{
    [Fact]
    public async Task LoadAsync_FetchesBytesAndUsesHtmlEncodingDetection()
    {
        byte[] prefix = Encoding.ASCII.GetBytes("<meta charset='windows-1252'><p>");
        byte[] suffix = Encoding.ASCII.GetBytes("</p>");
        byte[] html = [.. prefix, 0xE9, .. suffix];
        using var client = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(html) });

        var document = await HtmlLoader.LoadAsync(new Uri("https://example.test"), null, client);

        Assert.Equal("é", document.QuerySelector("p")!.TextContent);
    }

    [Fact]
    public async Task LoadAsync_AppliesHeadersAndRejectsOversizedResponses()
    {
        using var client = CreateClient(request =>
        {
            Assert.Equal("secret", request.Headers.GetValues("X-Test").Single());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<p>too long</p>") };
        });
        var options = new HtmlLoadOptions
        {
            MaxResponseBytes = 4,
            Headers = new Dictionary<string, string> { ["X-Test"] = "secret" }
        };

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            HtmlLoader.LoadAsync(new Uri("https://example.test"), options, client));
    }

    [Fact]
    public async Task LoadAsync_IdentifiesCloudflareChallenge()
    {
        using var client = CreateClient(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("<title>Just a moment...</title>")
            };
            response.Headers.TryAddWithoutValidation("cf-ray", "test-ray");
            return response;
        });

        await Assert.ThrowsAsync<CloudflareChallengeException>(() =>
            HtmlLoader.LoadAsync(new Uri("https://example.test"), null, client));
    }

    private static HttpClient CreateClient(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) =>
        new(new StubHandler(responseFactory));

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }
}
