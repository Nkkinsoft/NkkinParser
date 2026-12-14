using BenchmarkDotNet.Attributes;

namespace NkkinParser.Benchmarks.Benchmarks;

// Measures async streaming overhead vs. sync parsing. Both benchmarks touch each element's
// TagName once (the sync path visits every node while walking to build the tree; the async
// path's loop body previously did nothing, which understated its cost and made this an
// unequal-work comparison rather than a measure of async overhead).
[MemoryDiagnoser]
public class StreamingBenchmark
{
    private string _htmlContent = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("<html><body>");
        for (int i = 0; i < 10000; i++)
        {
            sb.Append($"<div class='node-{i}' id='div-{i}'><p>Paragraph {i}</p><a href='/link/{i}'>Link {i}</a></div>");
        }
        sb.Append("</body></html>");
        _htmlContent = sb.ToString();
    }

    [Benchmark]
    public async Task NkkinParser_ParseAsync()
    {
        using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(_htmlContent));
        await foreach (var node in NkkinParser.HtmlParser.ParseAsync(ms))
        {
            Touch(node);
        }
    }

    [Benchmark(Baseline = true)]
    public void NkkinParser_Parse()
    {
        using var parser = new NkkinParser.HtmlParser(_htmlContent);
        var doc = parser.Parse();
        Traverse(doc.DocumentElement);
    }

    private static void Traverse(NkkinParser.Node? node)
    {
        if (node == null) return;
        Touch(node);
        for (var child = node.FirstChild; child != null; child = child.NextSibling)
            Traverse(child);
    }

    private static void Touch(NkkinParser.Node node)
    {
        if (node is NkkinParser.Element e) _ = e.TagName;
    }
}
