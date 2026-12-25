using AngleSharp.Html.Parser;
using BenchmarkDotNet.Attributes;
using HtmlAgilityPack;

namespace NkkinParser.Benchmarks.Benchmarks;

// From HTML text to the answer of one query: every benchmark starts from the same string and
// returns the same result, so parsing is part of the timed work here (unlike SelectorBenchmark).
// "Links" lists the href of every a[href]; "First" finds the first matching element only.
// HtmlAgilityPack has no CSS engine, so it runs the equivalent XPath.
[MemoryDiagnoser]
public class StreamQueryBenchmark
{
    private string _html = "";

    [GlobalSetup]
    public void Setup()
    {
        var sb = new System.Text.StringBuilder("<html><head><title>t</title></head><body><div id='main'>");
        for (int i = 0; i < 5000; i++)
        {
            sb.Append($"<div class='item' id='div-{i}'><p>Paragraph {i} <b>bold</b></p>");
            if (i % 5 == 0) sb.Append($"<a href='/link/{i}'>Link {i}</a>");
            sb.Append("</div>");
        }
        sb.Append("</div></body></html>");
        _html = sb.ToString();
    }

    [Benchmark(Baseline = true)]
    public int Links_HtmlAgilityPack()
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(_html);
        int n = 0;
        foreach (var a in doc.DocumentNode.SelectNodes("//a[@href]") ?? Enumerable.Empty<HtmlAgilityPack.HtmlNode>()) n += a.GetAttributeValue("href", "").Length;
        return n;
    }

    [Benchmark]
    public int Links_AngleSharp()
    {
        var doc = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(_html);
        int n = 0;
        foreach (var a in doc.QuerySelectorAll("a[href]")) n += a.GetAttribute("href")!.Length;
        return n;
    }

    [Benchmark]
    public int Links_NkkinParser_FullParse()
    {
        var doc = HtmlParser.Parse(_html);
        int n = 0;
        foreach (var a in doc.QuerySelectorAll("a[href]")) n += a.GetAttribute("href")!.Length;
        return n;
    }

    [Benchmark]
    public int Links_NkkinParser_Stream()
    {
        int n = 0;
        foreach (var href in HtmlStreamQuery.SelectAttributeValues(_html, "a[href]", "href")) n += href.Length;
        return n;
    }

    [Benchmark]
    public int First_HtmlAgilityPack()
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(_html);
        return doc.DocumentNode.SelectSingleNode("//div[@id='div-10']/p")!.InnerText.Length;
    }

    [Benchmark]
    public int First_AngleSharp() =>
        new AngleSharp.Html.Parser.HtmlParser().ParseDocument(_html).QuerySelector("#div-10 > p")!.TextContent.Length;

    [Benchmark]
    public int First_NkkinParser_FullParse() =>
        HtmlParser.Parse(_html).QuerySelector("#div-10 > p")!.TextContent.Length;

    [Benchmark]
    public int First_NkkinParser_Stream() =>
        HtmlStreamQuery.QuerySelector(_html, "#div-10 > p")!.TextContent.Length;
}
