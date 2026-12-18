using BenchmarkDotNet.Attributes;

namespace NkkinParser.Benchmarks.Benchmarks;

// HTML string in, Markdown string out, with each library's default settings: both parse the HTML and
// convert it inside the timed method. "Article" is a generated article (headings, paragraphs with
// inline formatting and links, nested lists, code blocks, a table); "RealPages" converts every page
// of the NKKIN_CORPUS corpus. The competitor is ReverseMarkdown, the usual .NET converter (built on
// HtmlAgilityPack).
[MemoryDiagnoser]
public class MarkdownBenchmark
{
    [Params("Article", "RealPages")]
    public string Input { get; set; } = "";

    private string[] _html = [];
    private readonly ReverseMarkdown.Converter _reverse = new(new ReverseMarkdown.Config { GithubFlavored = true });

    [GlobalSetup]
    public void Setup()
    {
        if (Input == "RealPages")
        {
            _html = RealPageCorpus.Pages.Select(p => p.Html).ToArray();
            return;
        }
        var sb = new System.Text.StringBuilder("<html><body><article>");
        for (int i = 0; i < 40; i++)
        {
            sb.Append($"<h2>Section {i}</h2><p>Some <b>bold</b>, <em>emphasis</em>, <code>code()</code> and a <a href=\"https://example.test/{i}\">link</a> in a paragraph of text that goes on for a while.</p>");
            sb.Append("<ul><li>First item</li><li>Second item<ul><li>Nested <i>item</i></li></ul></li></ul>");
            sb.Append("<pre><code class=\"language-csharp\">var x = 1;\nConsole.WriteLine(x);</code></pre>");
            sb.Append("<blockquote><p>A quotation with <a href=\"/q\">a link</a>.</p></blockquote>");
            if (i % 5 == 0) sb.Append("<table><tr><th>Name</th><th>Value</th></tr><tr><td>a</td><td>1</td></tr><tr><td>b</td><td>2</td></tr></table>");
        }
        sb.Append("</article></body></html>");
        _html = [sb.ToString()];
    }

    [Benchmark(Baseline = true)]
    public int ReverseMarkdown_Convert()
    {
        int n = 0;
        foreach (var html in _html) n += _reverse.Convert(html).Length;
        return n;
    }

    [Benchmark]
    public int NkkinParser_ToMarkdown()
    {
        int n = 0;
        foreach (var html in _html)
        {
            using var parser = new HtmlParser(html);
            n += parser.Parse().ToMarkdown().Length;
        }
        return n;
    }
}
