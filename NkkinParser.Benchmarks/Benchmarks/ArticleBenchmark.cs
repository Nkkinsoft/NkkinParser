using BenchmarkDotNet.Attributes;

namespace NkkinParser.Benchmarks.Benchmarks;

// Reader-view extraction, parse included for both: NkkinParser's ExtractArticle against SmartReader, a C#
// port of Mozilla's Readability.js that parses with AngleSharp. "Blog" is a generated news page with a
// header, menu, sidebar, comments and footer around 40 paragraphs; "RealPages" runs every corpus page.
[MemoryDiagnoser]
public class ArticleBenchmark
{
    private string[] _pages = [];

    [Params("Blog", "RealPages")]
    public string Input { get; set; } = "Blog";

    [GlobalSetup]
    public void Setup()
    {
        if (Input == "RealPages")
        {
            _pages = RealPageCorpus.Pages.Select(p => p.Html).ToArray();
            return;
        }

        var sb = new System.Text.StringBuilder("<!DOCTYPE html><html><head><title>A long report on the valley floods | The Valley Times</title></head><body>");
        sb.Append("<header class='site-header'><nav class='menu'>");
        for (int i = 0; i < 30; i++) sb.Append($"<a href='/section/{i}'>Section {i}</a> ");
        sb.Append("</nav></header><div class='layout'><aside class='sidebar'><ul>");
        for (int i = 0; i < 20; i++) sb.Append($"<li><a href='/story/{i}'>Popular story number {i}</a></li>");
        sb.Append("</ul></aside><article class='post'><h1>A long report on the valley floods</h1><p class='byline'>By Sam Rivera</p><div class='entry-content'>");
        for (int i = 0; i < 40; i++)
            sb.Append($"<p>Paragraph {i}: the river rose overnight, the fields flooded, and the town gathered at the bridge to compare notes, plans and stories about earlier years.</p>");
        sb.Append("</div></article><section class='comments'>");
        for (int i = 0; i < 15; i++) sb.Append($"<div class='comment'><p>Comment {i}, thanks for the update.</p></div>");
        sb.Append("</section></div><footer class='site-footer'><p>Copyright</p></footer></body></html>");
        _pages = [sb.ToString()];
    }

    [Benchmark(Baseline = true)]
    public int SmartReader_GetArticle()
    {
        int length = 0;
        foreach (var html in _pages)
            length += new SmartReader.Reader("https://example.com/", html).GetArticle().Length;
        return length;
    }

    [Benchmark]
    public int NkkinParser_ExtractArticle()
    {
        int length = 0;
        foreach (var html in _pages)
        {
            using var parser = new NkkinParser.HtmlParser(html);
            length += parser.Parse().ExtractArticle()?.Length ?? 0;
        }
        return length;
    }
}
