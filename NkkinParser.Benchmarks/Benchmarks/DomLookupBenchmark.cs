using BenchmarkDotNet.Attributes;
using HtmlAgilityPack;

namespace NkkinParser.Benchmarks.Benchmarks;

// The DOM lookups (getElementById, getElementsByClassName, getElementsByTagName) on an already-parsed
// document, for each library, and NkkinParser's selector equivalents for comparison. Parsing is in
// [GlobalSetup], so every method measures the lookup alone. HtmlAgilityPack has GetElementbyId (backed by
// its own id table) and no class/tag lookup, so it uses the XPath queries its users write for those.
[MemoryDiagnoser]
public class DomLookupBenchmark
{
    private NkkinParser.HtmlParser _parser = null!;
    private NkkinParser.Document _nkkinDoc = null!;
    private AngleSharp.Dom.IDocument _angleSharpDoc = null!;
    private HtmlDocument _hapDoc = null!;

    [GlobalSetup]
    public void Setup()
    {
        var sb = new System.Text.StringBuilder("<html><body><div id='main'>");
        for (int i = 0; i < 5000; i++)
        {
            string cls = i % 10 == 0 ? "item featured" : "item";
            sb.Append($"<div class='{cls}' id='div-{i}'><p>Paragraph {i}</p><span>{i}</span></div>");
        }
        sb.Append("<div id='search'>Search box</div></div></body></html>");
        var html = sb.ToString();

        _parser = new NkkinParser.HtmlParser(html);
        _nkkinDoc = _parser.Parse();
        _angleSharpDoc = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
        _hapDoc = new HtmlDocument();
        _hapDoc.LoadHtml(html);
    }

    [GlobalCleanup]
    public void Cleanup() => _parser.Dispose();

    [Benchmark]
    public object? AngleSharp_GetElementById() => _angleSharpDoc.GetElementById("search");

    [Benchmark]
    public object? HtmlAgilityPack_GetElementbyId() => _hapDoc.GetElementbyId("search");

    [Benchmark]
    public object? NkkinParser_GetElementById() => _nkkinDoc.GetElementById("search");

    [Benchmark]
    public object? NkkinParser_QuerySelector_Id() => _nkkinDoc.QuerySelector("#search");

    [Benchmark]
    public int AngleSharp_GetElementsByClassName() => _angleSharpDoc.GetElementsByClassName("item featured").Length;

    [Benchmark]
    public int HtmlAgilityPack_XPath_Class() =>
        _hapDoc.DocumentNode.SelectNodes("//*[contains(concat(' ', normalize-space(@class), ' '), ' item ') and contains(concat(' ', normalize-space(@class), ' '), ' featured ')]")?.Count ?? 0;

    [Benchmark]
    public int NkkinParser_GetElementsByClassName() => _nkkinDoc.GetElementsByClassName("item featured").Length;

    [Benchmark]
    public int NkkinParser_QuerySelectorAll_Class() => _nkkinDoc.QuerySelectorAll(".item.featured").Length;

    [Benchmark]
    public int AngleSharp_GetElementsByTagName() => _angleSharpDoc.GetElementsByTagName("span").Length;

    [Benchmark]
    public int HtmlAgilityPack_XPath_Tag() => _hapDoc.DocumentNode.SelectNodes("//span")?.Count ?? 0;

    [Benchmark]
    public int NkkinParser_GetElementsByTagName() => _nkkinDoc.GetElementsByTagName("span").Length;

    [Benchmark]
    public int NkkinParser_QuerySelectorAll_Tag() => _nkkinDoc.QuerySelectorAll("span").Length;
}
