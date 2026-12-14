using System;
using System.Text;
using Xunit;

namespace NkkinParser.Tests;

public class NodePoolingTests
{
    [Fact]
    public void NodePooling_ProducesCorrectTreeAcrossRepeatedParses()
    {
        // Repeated parse/dispose cycles with pooling enabled recycle Element/Text objects
        // across iterations; each iteration must still see a correctly reset tree with no
        // leakage of a previous iteration's tag name, attributes, or text.
        for (int i = 0; i < 20; i++)
        {
            var html = $"<div id='item-{i}' class='c{i}'><p>Value {i}</p></div>";
            using var parser = new HtmlParser(html, enableNodePooling: true);
            var doc = parser.Parse();

            var div = doc.QuerySelector($"#item-{i}");
            Assert.NotNull(div);
            Assert.Equal("div", div!.TagName);
            Assert.Equal($"c{i}", div.Attributes.Get("class"));
            Assert.Equal($"Value {i}", div.TextContent.Trim());
        }
    }

    [Fact]
    public void NodePooling_ReducesSteadyStateAllocations()
    {
        var html = GenerateHtml(200);

        // Warm up both paths (JIT + initial pool population) before measuring.
        RunOnce(html, pooling: false);
        RunOnce(html, pooling: true);
        for (int i = 0; i < 5; i++) RunOnce(html, pooling: true);

        const int iterations = 50;

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++) RunOnce(html, pooling: false);
        long unpooled = GC.GetAllocatedBytesForCurrentThread() - before;

        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++) RunOnce(html, pooling: true);
        long pooled = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(pooled < unpooled,
            $"Expected pooled steady-state allocations ({pooled} bytes) to be lower than unpooled ({unpooled} bytes) over {iterations} parse/dispose cycles.");
    }

    private static void RunOnce(string html, bool pooling)
    {
        using var parser = new HtmlParser(html, enableNodePooling: pooling);
        var doc = parser.Parse();
        _ = doc.DocumentElement;
    }

    private static string GenerateHtml(int elements)
    {
        var sb = new StringBuilder();
        sb.Append("<html><body>");
        for (int i = 0; i < elements; i++)
        {
            sb.Append($"<div class='c{i}'><p>Item {i}</p></div>");
        }
        sb.Append("</body></html>");
        return sb.ToString();
    }
}
