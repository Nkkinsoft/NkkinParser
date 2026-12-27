using BenchmarkDotNet.Attributes;

namespace NkkinParser.Benchmarks.Benchmarks;

// NkkinParser-only regression checks for inputs that used to scale badly: long runs of spaces at block
// edges (the whitespace pass after parsing), an indexed selector list with selective branches, and an
// XPath result that has to be put in document order on a deep tree. Not a comparison with other
// libraries, so there are no competitor methods here.
[MemoryDiagnoser]
public class ScalingBenchmark
{
    private string _spaceRuns = null!;
    private string _nestedInlineSpaces = null!;
    private NkkinParser.Document _page = null!;
    private NkkinParser.Indexing.DocumentIndex _pageIndex = null!;
    private NkkinParser.Document _deepTables = null!;

    [GlobalSetup]
    public void Setup()
    {
        _spaceRuns = "<p>" + string.Concat(Enumerable.Repeat("<span> </span> ", 20_000)) + "x</p>";
        _nestedInlineSpaces = "<p>" + string.Concat(Enumerable.Repeat("<i> ", 20_000)) + "x</p>";

        var sb = new System.Text.StringBuilder("<!DOCTYPE html><body>");
        for (int i = 0; i < 2_000; i++)
            sb.Append($"<div class='card c{i % 7}'><a class='{(i % 4 == 0 ? "ext" : "int")}' href='/p/{i}'>Link {i}</a><span class='{(i % 3 == 0 ? "note" : "meta")}'>{i}</span><p>Text {i}</p></div>");
        _page = NkkinParser.HtmlParser.Parse(sb.ToString());
        _pageIndex = new NkkinParser.Indexing.DocumentIndex(_page);

        _deepTables = NkkinParser.HtmlParser.Parse(string.Concat(Enumerable.Repeat("<table><tr><td>", 5_000)) + "x");
    }

    [Benchmark]
    public NkkinParser.Document Parse_SpaceRuns() => NkkinParser.HtmlParser.Parse(_spaceRuns);

    [Benchmark]
    public NkkinParser.Document Parse_NestedInlineSpaces() => NkkinParser.HtmlParser.Parse(_nestedInlineSpaces);

    [Benchmark]
    public int Indexed_SelectorList() => _page.QuerySelectorAll(".ext, .note", _pageIndex).Length;

    [Benchmark]
    public int Indexed_TagList() => _page.QuerySelectorAll("a, span", _pageIndex).Length;

    [Benchmark]
    public int Indexed_Universal() => _page.QuerySelectorAll("[href]", _pageIndex).Length;

    [Benchmark]
    public int XPath_DeepLast() => _deepTables.SelectNodes("//*[last()]").Length;
}
