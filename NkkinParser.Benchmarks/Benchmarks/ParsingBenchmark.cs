using BenchmarkDotNet.Attributes;

namespace NkkinParser.Benchmarks.Benchmarks;

// Three benchmark pairs, each doing IDENTICAL post-parse work for both libraries, so the
// comparison isolates parsing cost rather than mixing it with unequal serialization/traversal
// work (the previous version forced AngleSharp to serialize OuterHtml while NkkinParser only
// pointer-walked the tree, which is not a fair parse-vs-parse comparison).
[MemoryDiagnoser]
[RankColumn]
public class ParsingBenchmark
{
    private string[] _htmlStrings = null!;

    [GlobalSetup]
    public void Setup()
    {
        _htmlStrings = new[]
        {
            GenerateSampleHtml(100),   // Small ~10KB
            GenerateSampleHtml(1000),  // Medium ~100KB
            GenerateSampleHtml(10000)  // Large ~1MB
        };
    }

    private static string GenerateSampleHtml(int elements)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("<html><body>");
        for (int i = 0; i < elements; i++)
        {
            sb.Append($"<div class='node-{i}' id='div-{i}'>");
            sb.Append($"<p>This is paragraph {i} in the benchmark sample document.</p>");
            sb.Append($"<a href='/link/{i}'>Link {i}</a>");
            sb.Append("<ul><li>Item 1</li><li>Item 2</li></ul>");
            sb.Append("</div>");
        }
        sb.Append("</body></html>");
        return sb.ToString();
    }

    // --- Parse only: build the DOM and discard it. Isolates raw parse cost. ---

    [Benchmark(Baseline = true)]
    public void AngleSharp_ParseOnly()
    {
        var parser = new AngleSharp.Html.Parser.HtmlParser();
        foreach (var html in _htmlStrings)
        {
            _ = parser.ParseDocument(html);
        }
    }

    [Benchmark]
    public void HtmlAgilityPack_ParseOnly()
    {
        foreach (var html in _htmlStrings)
        {
            var doc = new HtmlAgilityPack.HtmlDocument();
            doc.LoadHtml(html);
        }
    }

    [Benchmark]
    public void NkkinParser_ParseOnly()
    {
        foreach (var html in _htmlStrings)
        {
            using var parser = new NkkinParser.HtmlParser(html);
            _ = parser.Parse();
        }
    }

    // --- Parse + traverse every node: equal, light post-parse work for both libraries. ---

    [Benchmark]
    public void AngleSharp_ParseAndTraverse()
    {
        var parser = new AngleSharp.Html.Parser.HtmlParser();
        foreach (var html in _htmlStrings)
        {
            var document = parser.ParseDocument(html);
            Traverse(document.DocumentElement);
        }
    }

    [Benchmark]
    public void HtmlAgilityPack_ParseAndTraverse()
    {
        foreach (var html in _htmlStrings)
        {
            var doc = new HtmlAgilityPack.HtmlDocument();
            doc.LoadHtml(html);
            Traverse(doc.DocumentNode);
        }
    }

    [Benchmark]
    public void NkkinParser_ParseAndTraverse()
    {
        foreach (var html in _htmlStrings)
        {
            using var parser = new NkkinParser.HtmlParser(html);
            var document = parser.Parse();
            Traverse(document.DocumentElement);
        }
    }

    // --- Parse + full re-serialization: equal, heavy post-parse work for both libraries. ---

    [Benchmark]
    public void AngleSharp_ParseAndSerialize()
    {
        var parser = new AngleSharp.Html.Parser.HtmlParser();
        foreach (var html in _htmlStrings)
        {
            var document = parser.ParseDocument(html);
            _ = document.DocumentElement.OuterHtml;
        }
    }

    [Benchmark]
    public void HtmlAgilityPack_ParseAndSerialize()
    {
        foreach (var html in _htmlStrings)
        {
            var doc = new HtmlAgilityPack.HtmlDocument();
            doc.LoadHtml(html);
            _ = doc.DocumentNode.OuterHtml;
        }
    }

    [Benchmark]
    public void NkkinParser_ParseAndSerialize()
    {
        foreach (var html in _htmlStrings)
        {
            using var parser = new NkkinParser.HtmlParser(html);
            var document = parser.Parse();
            _ = document.DocumentElement!.OuterHtml;
        }
    }

    private static void Traverse(AngleSharp.Dom.INode? node)
    {
        if (node == null) return;
        foreach (var child in node.ChildNodes) Traverse(child);
    }

    private static void Traverse(HtmlAgilityPack.HtmlNode? node)
    {
        if (node == null) return;
        foreach (var child in node.ChildNodes) Traverse(child);
    }

    private static void Traverse(NkkinParser.Node? node)
    {
        if (node == null) return;
        for (var child = node.FirstChild; child != null; child = child.NextSibling)
        {
            Traverse(child);
        }
    }
}
