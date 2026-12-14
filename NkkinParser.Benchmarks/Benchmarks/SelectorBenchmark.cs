using BenchmarkDotNet.Attributes;
using HtmlAgilityPack;

namespace NkkinParser.Benchmarks.Benchmarks;

// Selection-only comparison across all three parsers. Each parser's document is built once in
// [GlobalSetup] and excluded from the timed benchmarks, so every [Benchmark] method measures
// query/selection cost alone against an equivalent already-parsed document - previously
// HtmlAgilityPack lived in a separate benchmark class that included its LoadHtml() (a full
// parse) inside the timed method, which unfairly penalized it relative to AngleSharp/NkkinParser.
[MemoryDiagnoser]
public class SelectorBenchmark
{
    // "a[href], div, span.class-name, #search" expressed for each engine's query language.
    private const string CssQuery = "a[href], div, span.class-name, #search";
    private const string XPathQuery = "//a[@href]|//div|//span[@class='class-name']|//*[@id='search']";

    private NkkinParser.Document _nkkinDoc = null!;
    private NkkinParser.HtmlParser _nkkinParser = null!;
    private NkkinParser.Indexing.DocumentIndex? _index;
    private NkkinParser.ArenaAllocator? _arena;

    private AngleSharp.Dom.IDocument _angleSharpDoc = null!;

    private HtmlDocument _hapDoc = null!;

    [GlobalSetup]
    public void Setup()
    {
        var htmlContent = GenerateSampleHtml(5000); // 5000 elements for selector testing

        // NkkinParser
        _nkkinParser = new NkkinParser.HtmlParser(htmlContent);
        _nkkinDoc = _nkkinParser.Parse();
        // Build a document index to accelerate selector candidate selection
        _arena = new NkkinParser.ArenaAllocator();
        _index = new NkkinParser.Indexing.DocumentIndex(_nkkinDoc, _arena);

        // AngleSharp
        var angleSharpParser = new AngleSharp.Html.Parser.HtmlParser();
        _angleSharpDoc = angleSharpParser.ParseDocument(htmlContent);

        // HtmlAgilityPack
        _hapDoc = new HtmlDocument();
        _hapDoc.LoadHtml(htmlContent);
    }

    private static string GenerateSampleHtml(int elements)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("<html><body><div id='main'>");
        for (int i = 0; i < elements; i++)
        {
            string className = (i % 10 == 0) ? "class-name" : "other-class";
            string href = (i % 5 == 0) ? $"href='/link/{i}'" : "";
            sb.Append($"<div class='{className}' id='div-{i}'>");
            sb.Append($"<p>Paragraph {i}</p>");
            if (!string.IsNullOrEmpty(href)) sb.Append($"<a {href}>Link {i}</a>");
            sb.Append("</div>");
        }
        sb.Append("<div id='search'>Search box</div>");
        sb.Append("</div></body></html>");
        return sb.ToString();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _nkkinParser.Dispose();
        _arena?.Dispose();
    }

    [Benchmark(Baseline = true)]
    public void AngleSharp_QuerySelectorAll()
    {
        var results = _angleSharpDoc.QuerySelectorAll(CssQuery);
        foreach (var _ in results) { }
    }

    [Benchmark]
    public void NkkinParser_QuerySelectorAll()
    {
        var results = _nkkinDoc.QuerySelectorAll(CssQuery, _index);
        foreach (var _ in results) { }
    }

    [Benchmark]
    public void HtmlAgilityPack_Select()
    {
        var nodes = _hapDoc.DocumentNode.SelectNodes(XPathQuery);
        if (nodes != null)
        {
            foreach (var _ in nodes) { }
        }
    }
}
