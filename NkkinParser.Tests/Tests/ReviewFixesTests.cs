using System.Collections.Immutable;
using System.Linq;
using System.Net;
using System.Text;
using NkkinParser.Indexing;
using Xunit;

namespace NkkinParser.Tests;

// Regression tests for the bugs fixed in 2.1.0. Each one failed before its fix.
public class ReviewFixesTests
{
    [Theory]
    [InlineData("<div class='x x'>a</div><div class='x'>b</div>")]
    [InlineData("<div class='x X'>a</div><div class='x'>b</div>")]
    public void Index_RepeatedClassToken_DoesNotDuplicateResults(string html)
    {
        var doc = HtmlParser.Parse(html);
        var index = new DocumentIndex(doc);

        Assert.Equal(2, doc.QuerySelectorAll(".x", index).Length);
        Assert.Equal(doc.QuerySelectorAll(".x").Length, doc.QuerySelectorAll(".x", index).Length);
        Assert.Single(index.GetByClass("x")!.Where(e => e.TextContent == "a"));
    }

    [Theory]
    [InlineData("<pre>\n\nhello</pre>", "pre")]
    [InlineData("<textarea>\n\nhello</textarea>", "textarea")]
    [InlineData("<listing>\n\nhello</listing>", "listing")]
    public void Serializer_LeadingNewline_SurvivesRoundTrip(string html, string tag)
    {
        var first = HtmlParser.Parse(html);
        var second = HtmlParser.Parse(first.OuterHtml);

        Assert.Equal("\nhello", first.QuerySelector(tag)!.TextContent);
        Assert.Equal(first.QuerySelector(tag)!.TextContent, second.QuerySelector(tag)!.TextContent);
    }

    [Fact]
    public void Serializer_PreWithoutLeadingNewline_IsUnchanged()
    {
        Assert.Equal("<pre>a\nb</pre>", HtmlParser.Parse("<pre>a\nb</pre>").Body!.InnerHtml);
    }

    [Fact]
    public void PullParser_ReportsDoctypeAndNamesOnlyForTags()
    {
        var reader = new NkkinPullParser("<!DOCTYPE html><p>hello world</p><!-- note -->");
        var seen = new List<string>();
        while (reader.Read()) seen.Add($"{reader.CurrentType}:{reader.CurrentName.ToString()}");

        Assert.Equal(new[] { "Doctype:html", "Element:p", "Text:", "EndElement:p", "Comment:" }, seen);
    }

    [Fact]
    public void PullParser_ExposesAttributesAndDecodedText()
    {
        var reader = new NkkinPullParser("<a HREF=\"/x?a=1&amp;b=2\" class=link />Tom &amp; Jerry<script>a &amp;&amp; b</script>");

        Assert.True(reader.Read());
        Assert.True(reader.IsSelfClosing);
        Assert.True(reader.TryGetAttribute("href", out var href));
        Assert.Equal("/x?a=1&b=2", href);
        Assert.Equal("link", reader.GetAttributes().Get("class"));
        Assert.False(reader.TryGetAttribute("id", out _));

        Assert.True(reader.Read());
        Assert.Equal("Tom & Jerry", reader.GetDecodedText());

        Assert.True(reader.Read()); // <script>
        Assert.Empty(reader.GetAttributes());
        Assert.True(reader.Read());
        Assert.True(reader.IsRawText);
        Assert.Equal("a &amp;&amp; b", reader.GetDecodedText()); // script source is never decoded
    }

    [Theory]
    [InlineData("<br/>", true)]
    [InlineData("<a b=\"x\"/>", true)]
    [InlineData("<a b='x' />", true)]
    [InlineData("<a b/>", true)]
    [InlineData("<a href=x/>", false)]   // the unquoted value is "x/"
    [InlineData("<a b=\"/>\">", false)]
    [InlineData("<a>", false)]
    public void SelfClosingFlag_FollowsTokenizerRules(string tag, bool expected)
    {
        var reader = new NkkinPullParser(tag);
        Assert.True(reader.Read());
        Assert.Equal(expected, reader.IsSelfClosing);
    }

    [Fact]
    public void Svg_SlashInUnquotedValue_DoesNotSelfClose()
    {
        var doc = HtmlParser.Parse("<svg><path d=M0/><circle/></svg>");
        var path = doc.QuerySelector("path")!;
        Assert.Equal("M0/", path.GetAttribute("d"));
        Assert.Equal("circle", path.FirstElementChild?.TagName); // as in browsers: path stayed open
    }

    [Theory]
    [InlineData("utf-16")]
    [InlineData("utf-16le")]
    [InlineData("UTF-16BE")]
    public void Encoding_MetaClaimingUtf16_MeansUtf8(string label)
    {
        var bytes = Encoding.UTF8.GetBytes($"<meta charset={label}><p>été</p>");
        Assert.Equal(Encoding.UTF8.WebName, EncodingDetector.Detect(bytes).WebName);
        Assert.Equal("été", HtmlParser.Parse(bytes).QuerySelector("p")!.TextContent);
    }

    [Fact]
    public void Encoding_TransportCharset_OutranksMetaButNotBom()
    {
        // 0xC7 0xE1 is "ال" in windows-1256 (Arabic).
        byte[] body = [.. Encoding.ASCII.GetBytes("<meta charset=utf-8><p>"), 0xC7, 0xE1, .. Encoding.ASCII.GetBytes("</p>")];
        var arabic = EncodingDetector.GetEncoding("windows-1256");

        Assert.Equal("ال", HtmlParser.Parse(body, arabic).QuerySelector("p")!.TextContent);

        byte[] withBom = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("<p>é</p>")];
        Assert.Equal("é", HtmlParser.Parse(withBom, arabic).QuerySelector("p")!.TextContent);
    }

    [Theory]
    [InlineData("\"windows-1256\"", "windows-1256")]
    [InlineData("latin1", "windows-1252")]
    [InlineData("x-user-defined", "windows-1252")]
    [InlineData("no-such-charset", null)]
    [InlineData("", null)]
    public void Encoding_GetEncoding_ResolvesLabels(string label, string? expected)
    {
        Assert.Equal(expected, EncodingDetector.GetEncoding(label)?.WebName);
    }

    [Fact]
    public async Task Loader_UsesContentTypeCharsetAndSetsBaseUri()
    {
        byte[] body = [.. Encoding.ASCII.GetBytes("<p>"), 0xC7, 0xE1, .. Encoding.ASCII.GetBytes("</p><a href='/next'>n</a>")];
        using var client = new HttpClient(new StubHandler(_ =>
        {
            var content = new ByteArrayContent(body);
            content.Headers.TryAddWithoutValidation("Content-Type", "text/html; charset=windows-1256");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }));

        var doc = await HtmlLoader.LoadAsync(new Uri("https://example.test/a/page"), null, client);

        Assert.Equal("ال", doc.QuerySelector("p")!.TextContent);
        Assert.Equal(new Uri("https://example.test/a/page"), doc.BaseUri);
        Assert.Equal("https://example.test/next", doc.QuerySelector("a")!.ResolveUrl()!.AbsoluteUri);
    }

    [Theory]
    [InlineData(".md\\:flex", 1)]
    [InlineData("#a\\.b", 1)]
    [InlineData("#\\31 23", 1)]
    [InlineData(".w-1\\/2", 1)]
    [InlineData("div.md\\:flex > span", 1)]
    [InlineData(".md\\:flex, #a\\.b", 2)]
    public void Selector_CssEscapes_AreResolved(string selector, int expected)
    {
        var doc = HtmlParser.Parse("<div class='md:flex w-1/2'><span>t</span></div><p id='a.b'>z</p><i id='123'>n</i>");
        Assert.Equal(expected, doc.QuerySelectorAll(selector).Length);
        Assert.Equal(expected, doc.QuerySelectorAll(selector, new DocumentIndex(doc)).Length);
    }

    [Fact]
    public void Arena_SmallParse_DoesNotAllocateTrackingSlabs()
    {
        // Warm up so JIT and static caches are not counted.
        for (int i = 0; i < 10; i++) HtmlParser.Parse("<p class=a>Hi <b>there</b></p>");

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) HtmlParser.Parse("<p class=a>Hi <b>there</b></p>");
        long perParse = (GC.GetAllocatedBytesForCurrentThread() - before) / 100;

        // Was ~38.7 KB, mostly a 4,096-slot node-tracking array that is only needed with pooling.
        Assert.True(perParse < 16 * 1024, $"{perParse} bytes per tiny parse");
    }

    [Fact]
    public void Arena_UnmanagedAllocation_StillWorks()
    {
        using var arena = new ArenaAllocator(slabSize: 64);
        unsafe
        {
            long* a = arena.Allocate<long>();
            *a = 42;
            for (int i = 0; i < 20; i++) *arena.Allocate<long>() = i; // spans several slabs
            Assert.Equal(42, *a);
        }
        arena.Dispose();
        Assert.Throws<ObjectDisposedException>(() => { unsafe { arena.Allocate<long>(); } });
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> factory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(factory(request));
    }
}
