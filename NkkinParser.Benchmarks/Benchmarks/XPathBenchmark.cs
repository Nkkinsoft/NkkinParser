using AngleSharp.XPath;
using BenchmarkDotNet.Attributes;
using HtmlAgilityPack;
using NkkinParser.XPath;

namespace NkkinParser.Benchmarks.Benchmarks;

// XPath selection only: every document is parsed once in [GlobalSetup], and each benchmark runs the
// same expression and walks the result. HtmlAgilityPack uses System.Xml's XPath engine through its
// navigator; AngleSharp uses the AngleSharp.XPath package.
[MemoryDiagnoser]
public class XPathBenchmark
{
    [Params(
        "//a[@href]",
        "//div[@class='class-name']/p",
        "//div[contains(@class,'other')][a]/a/@href",
        "//a[@href]|//div[@id='search']")]
    public string Query { get; set; } = "";

    private Document _nkkinDoc = null!;
    private HtmlDocument _hapDoc = null!;
    private AngleSharp.Dom.IDocument _angleSharpDoc = null!;

    [GlobalSetup]
    public void Setup()
    {
        var html = GenerateSampleHtml(5000);
        _nkkinDoc = HtmlParser.Parse(html);
        _hapDoc = new HtmlDocument();
        _hapDoc.LoadHtml(html);
        _angleSharpDoc = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
    }

    private static string GenerateSampleHtml(int elements)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("<html><body><div id='main'>");
        for (int i = 0; i < elements; i++)
        {
            string className = (i % 10 == 0) ? "class-name" : "other-class";
            sb.Append($"<div class='{className}' id='div-{i}'><p>Paragraph {i}</p>");
            if (i % 5 == 0) sb.Append($"<a href='/link/{i}'>Link {i}</a>");
            sb.Append("</div>");
        }
        sb.Append("<div id='search'>Search box</div></div></body></html>");
        return sb.ToString();
    }

    [Benchmark(Baseline = true)]
    public int HtmlAgilityPack_SelectNodes() => _hapDoc.DocumentNode.SelectNodes(Query)?.Count ?? 0;

    [Benchmark]
    public int AngleSharp_XPath_SelectNodes() => _angleSharpDoc.DocumentElement.SelectNodes(Query).Count;

    [Benchmark]
    public int NkkinParser_SelectNodes() => _nkkinDoc.SelectNodes(Query).Length;
}
