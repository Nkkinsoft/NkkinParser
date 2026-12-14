using System.Text;
using Xunit;

namespace NkkinParser.Tests;

/// <summary>Guards the benchmark workload: a selector benchmark that matches nothing looks fast and proves nothing.</summary>
public class SelectorCountTests
{
    private static string Sample(int elements)
    {
        var sb = new StringBuilder("<html><body><div id='main'>");
        for (int i = 0; i < elements; i++)
        {
            string className = i % 10 == 0 ? "class-name" : "other-class";
            sb.Append($"<div class='{className}' id='div-{i}'><p>Paragraph {i}</p>");
            if (i % 5 == 0) sb.Append($"<a href='/link/{i}'>Link {i}</a>");
            sb.Append("</div>");
        }
        sb.Append("<div id='search'>Search box</div></div></body></html>");
        return sb.ToString();
    }

    [Fact]
    public void CommaSelector_MatchesEveryBranch_WithAndWithoutIndex()
    {
        const int n = 500;
        using var parser = new HtmlParser(Sample(n));
        var doc = parser.Parse();
        using var arena = new ArenaAllocator();
        var index = new Indexing.DocumentIndex(doc, arena);

        // n item divs + #main + #search, n/5 links, no spans
        int expected = n + 2 + n / 5;
        Assert.Equal(expected, doc.QuerySelectorAll("a[href], div, span.class-name, #search").Count());
        Assert.Equal(expected, doc.QuerySelectorAll("a[href], div, span.class-name, #search", index).Count());
    }
}
