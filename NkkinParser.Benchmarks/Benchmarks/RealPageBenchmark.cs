using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Fizzler.Systems.HtmlAgilityPack;

namespace NkkinParser.Benchmarks.Benchmarks;

// Real pages instead of generated markup. Each operation processes the whole corpus (see
// RealPageCorpus), so the times are "one pass over every page". Every library does the same work in
// each category, through its ordinary public API:
//   Parse          string -> DOM
//   ParseBytes     UTF-8 bytes -> DOM, including each library's own encoding detection (what an HTTP client hands you)
//   ParseQuery     string -> DOM, then the 17 RealPageCorpus.ScrapingSelectors, counting the matches
//   ParseSerialize string -> DOM -> HTML string
// HtmlAgilityPack gets CSS selectors through Fizzler, its usual companion package.
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class RealPageBenchmark
{
    private RealPageCorpus.Page[] _pages = null!;
    private static readonly string[] Selectors = RealPageCorpus.ScrapingSelectors;

    [GlobalSetup]
    public void Setup() => _pages = RealPageCorpus.Pages;

    // ---------------- Parse ----------------

    [Benchmark(Baseline = true), BenchmarkCategory("Parse")]
    public int AngleSharp_Parse()
    {
        var parser = new AngleSharp.Html.Parser.HtmlParser();
        int n = 0;
        foreach (var page in _pages) n += parser.ParseDocument(page.Html).DocumentElement != null ? 1 : 0;
        return n;
    }

    [Benchmark, BenchmarkCategory("Parse")]
    public int HtmlAgilityPack_Parse()
    {
        int n = 0;
        foreach (var page in _pages)
        {
            var doc = new HtmlAgilityPack.HtmlDocument();
            doc.LoadHtml(page.Html);
            n += doc.DocumentNode.FirstChild != null ? 1 : 0;
        }
        return n;
    }

    [Benchmark, BenchmarkCategory("Parse")]
    public int NkkinParser_Parse()
    {
        int n = 0;
        foreach (var page in _pages)
        {
            using var parser = new NkkinParser.HtmlParser(page.Html);
            n += parser.Parse().DocumentElement != null ? 1 : 0;
        }
        return n;
    }

    // ---------------- ParseBytes ----------------

    [Benchmark(Baseline = true), BenchmarkCategory("ParseBytes")]
    public int AngleSharp_ParseBytes()
    {
        var parser = new AngleSharp.Html.Parser.HtmlParser();
        int n = 0;
        foreach (var page in _pages)
        {
            using var stream = new MemoryStream(page.Bytes, writable: false);
            n += parser.ParseDocument(stream).DocumentElement != null ? 1 : 0;
        }
        return n;
    }

    [Benchmark, BenchmarkCategory("ParseBytes")]
    public int HtmlAgilityPack_ParseBytes()
    {
        int n = 0;
        foreach (var page in _pages)
        {
            using var stream = new MemoryStream(page.Bytes, writable: false);
            var doc = new HtmlAgilityPack.HtmlDocument();
            doc.Load(stream, detectEncodingFromByteOrderMarks: true);
            n += doc.DocumentNode.FirstChild != null ? 1 : 0;
        }
        return n;
    }

    [Benchmark, BenchmarkCategory("ParseBytes")]
    public int NkkinParser_ParseBytes()
    {
        int n = 0;
        foreach (var page in _pages)
        {
            using var parser = new NkkinParser.HtmlParser(page.Bytes);
            n += parser.Parse().DocumentElement != null ? 1 : 0;
        }
        return n;
    }

    // ---------------- ParseQuery ----------------

    [Benchmark(Baseline = true), BenchmarkCategory("ParseQuery")]
    public int AngleSharp_ParseQuery()
    {
        var parser = new AngleSharp.Html.Parser.HtmlParser();
        int n = 0;
        foreach (var page in _pages)
        {
            var doc = parser.ParseDocument(page.Html);
            foreach (var selector in Selectors) n += doc.QuerySelectorAll(selector).Length;
        }
        return n;
    }

    [Benchmark, BenchmarkCategory("ParseQuery")]
    public int HtmlAgilityPack_ParseQuery()
    {
        int n = 0;
        foreach (var page in _pages)
        {
            var doc = new HtmlAgilityPack.HtmlDocument();
            doc.LoadHtml(page.Html);
            foreach (var selector in Selectors) n += doc.DocumentNode.QuerySelectorAll(selector).Count();
        }
        return n;
    }

    [Benchmark, BenchmarkCategory("ParseQuery")]
    public int NkkinParser_ParseQuery()
    {
        int n = 0;
        foreach (var page in _pages)
        {
            using var parser = new NkkinParser.HtmlParser(page.Html);
            var doc = parser.Parse();
            foreach (var selector in Selectors) n += doc.QuerySelectorAll(selector).Length;
        }
        return n;
    }

    // ---------------- ParseSerialize ----------------

    [Benchmark(Baseline = true), BenchmarkCategory("ParseSerialize")]
    public int AngleSharp_ParseSerialize()
    {
        var parser = new AngleSharp.Html.Parser.HtmlParser();
        int n = 0;
        foreach (var page in _pages) n += parser.ParseDocument(page.Html).DocumentElement.OuterHtml.Length;
        return n;
    }

    [Benchmark, BenchmarkCategory("ParseSerialize")]
    public int HtmlAgilityPack_ParseSerialize()
    {
        int n = 0;
        foreach (var page in _pages)
        {
            var doc = new HtmlAgilityPack.HtmlDocument();
            doc.LoadHtml(page.Html);
            n += doc.DocumentNode.OuterHtml.Length;
        }
        return n;
    }

    [Benchmark, BenchmarkCategory("ParseSerialize")]
    public int NkkinParser_ParseSerialize()
    {
        int n = 0;
        foreach (var page in _pages)
        {
            using var parser = new NkkinParser.HtmlParser(page.Html);
            n += parser.Parse().DocumentElement!.OuterHtml.Length;
        }
        return n;
    }
}
