using AngleSharp.Dom;
using BenchmarkDotNet.Attributes;
using HtmlAgilityPack;

namespace NkkinParser.Benchmarks.Benchmarks;

// Extraction on an already-parsed page (parsing is in [GlobalSetup]). "Links" lists every link
// with its absolute URL and text; "OpenGraph" collects the og:* meta properties into a dictionary.
// HtmlAgilityPack and AngleSharp have no such helpers, so they run the usual hand-written loop
// doing the same work (AngleSharp's Href resolves the URL itself).
[MemoryDiagnoser]
public class ExtractionBenchmark
{
    private static readonly Uri BaseUri = new("https://site.test/section/page.html");
    private Document _nkkinDoc = null!;
    private HtmlDocument _hapDoc = null!;
    private IDocument _angleSharpDoc = null!;

    [GlobalSetup]
    public void Setup()
    {
        // The base URL comes from <base href>, which AngleSharp and NkkinParser read from the document.
        var sb = new System.Text.StringBuilder($"<html><head><base href='{BaseUri.AbsoluteUri}'><title>t</title>");
        for (int i = 0; i < 20; i++) sb.Append($"<meta property='og:p{i}' content='v{i}'><meta name='n{i}' content='x'>");
        sb.Append("</head><body>");
        for (int i = 0; i < 3000; i++)
            sb.Append($"<div class='item'><p>Item {i}</p><a href='/link/{i}?q=1'>Link <b>{i}</b></a> <a href='https://other.test/{i}'>out</a></div>");
        sb.Append("</body></html>");
        var html = sb.ToString();

        _nkkinDoc = HtmlParser.Parse(html);
        _hapDoc = new HtmlDocument();
        _hapDoc.LoadHtml(html);
        _angleSharpDoc = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
    }

    [Benchmark(Baseline = true)]
    public int Links_HtmlAgilityPack()
    {
        int n = 0;
        foreach (var a in _hapDoc.DocumentNode.SelectNodes("//a[@href]") ?? Enumerable.Empty<HtmlAgilityPack.HtmlNode>())
        {
            var url = new Uri(BaseUri, a.GetAttributeValue("href", ""));
            n += url.AbsoluteUri.Length + HtmlEntity.DeEntitize(a.InnerText).Trim().Length;
        }
        return n;
    }

    [Benchmark]
    public int Links_AngleSharp()
    {
        int n = 0;
        foreach (var a in _angleSharpDoc.QuerySelectorAll("a[href]"))
            n += ((AngleSharp.Html.Dom.IHtmlAnchorElement)a).Href.Length + a.TextContent.Trim().Length;
        return n;
    }

    [Benchmark]
    public int Links_NkkinParser()
    {
        int n = 0;
        foreach (var link in _nkkinDoc.ExtractLinks()) n += link.Url!.AbsoluteUri.Length + link.Text.Length;
        return n;
    }

    [Benchmark]
    public int OpenGraph_HtmlAgilityPack()
    {
        var og = new Dictionary<string, string>();
        foreach (var meta in _hapDoc.DocumentNode.SelectNodes("//meta[@property]") ?? Enumerable.Empty<HtmlAgilityPack.HtmlNode>())
        {
            var property = meta.GetAttributeValue("property", "").ToLowerInvariant();
            if (property.StartsWith("og:")) og.TryAdd(property, meta.GetAttributeValue("content", ""));
        }
        return og.Count;
    }

    [Benchmark]
    public int OpenGraph_AngleSharp()
    {
        var og = new Dictionary<string, string>();
        foreach (var meta in _angleSharpDoc.QuerySelectorAll("meta[property^='og:']"))
            og.TryAdd(meta.GetAttribute("property")!.ToLowerInvariant(), meta.GetAttribute("content") ?? "");
        return og.Count;
    }

    // Reads the whole metadata set (title, meta, links, JSON-LD), more than the loops above.
    [Benchmark]
    public int OpenGraph_NkkinParser_FullMetadata() => _nkkinDoc.ExtractMetadata().OpenGraph.Count;
}
