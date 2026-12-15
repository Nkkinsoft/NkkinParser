using Xunit;

namespace NkkinParser.Tests;

/// <summary>
/// Locks in behaviour that the 2026 performance work touched: edge-space trimming that now visits
/// only the parents of edge-space text, attribute reading through a reused scratch collection,
/// the single-pass text normalization and the fixed <see cref="TextNormalizer.NormalizeIntoSpan"/>.
/// </summary>
public class PerformanceRegressionTests
{
    private static string Body(string html)
    {
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();
        return doc.QuerySelector("body")!.InnerHtml;
    }

    [Theory]
    // A text split by an ignored end tag: the second part is a lone space before a block and goes away,
    // while the first part keeps its content.
    [InlineData("<div>a</x> <p>b</p></div>", "<div>a<p>b</p></div>")]
    [InlineData("<div><b>x</b> </x> <p>y</p></div>", "<div><b>x</b><p>y</p></div>")]
    [InlineData("<div> </x> <b>z</b></div>", "<div><b>z</b></div>")]
    [InlineData("<div>one <i>two</i> three <p> four </p> five </div>", "<div>one <i>two</i> three<p>four</p>five</div>")]
    [InlineData("<listing> a </listing><div> b </div>", "<listing> a </listing><div>b</div>")]
    [InlineData("<iframe> raw </iframe><div> c </div>", "<iframe>raw</iframe><div>c</div>")]
    [InlineData("<pre> keep </pre><div> d </div>", "<pre> keep </pre><div>d</div>")]
    [InlineData("<p>x <b>y</b> <i>z</i> </p>", "<p>x <b>y</b> <i>z</i></p>")]
    public void EdgeSpaceTrimming_IsUnchanged(string html, string expected)
    {
        Assert.Equal(expected, Body(html));
    }

    [Fact]
    public void EdgeSpaceTrimming_InFragments()
    {
        var nodes = HtmlParser.ParseFragment(" <b>a</b> <p> b </p> ", "div");
        Assert.Equal("<b>a</b>|<p>b</p>|", string.Concat(nodes.Select(n => n.OuterHtml + "|")));
    }

    [Fact]
    public void Attributes_DoNotLeakBetweenElements()
    {
        var doc = HtmlParser.Parse("<p id=1 class=c><b>x</b><i title=t>y</i><u></u></p>");
        Assert.Equal(0, doc.QuerySelector("b")!.Attributes.Count);
        Assert.Equal(1, doc.QuerySelector("i")!.Attributes.Count);
        Assert.Equal(0, doc.QuerySelector("u")!.Attributes.Count);
        Assert.Equal("1", doc.QuerySelector("p")!.GetAttribute("id"));
    }

    [Fact]
    public void Attributes_FirstDuplicateWinsAndNamesAreLowerCased()
    {
        var div = HtmlParser.Parse("<div CLASS=a class=b Data-X=1>x</div>").QuerySelector("div")!;
        Assert.Equal("a", div.GetAttribute("class"));
        Assert.Equal("1", div.GetAttribute("data-x"));
        Assert.Equal(2, div.Attributes.Count);
        div.SetAttribute("class", "a much longer value than before");
        Assert.Equal("a much longer value than before", div.GetAttribute("class"));
    }

    [Theory]
    [InlineData("<div\tid=a>t</div>")]
    [InlineData("<div\nid=a>t</div>")]
    [InlineData("<div\fid=a>t</div>")]
    [InlineData("<div\rid=a>t</div>")]
    public void TagName_EndsAtAsciiWhitespace(string html)
    {
        var div = HtmlParser.Parse(html).QuerySelector("div#a");
        Assert.NotNull(div);
    }

    [Theory]
    [InlineData("Hello &amp; welcome", "Hello & welcome")]
    [InlineData("  lead and trail  ", "lead and trail")]
    [InlineData("a&lt;b &gt; c", "a<b > c")]
    public void Text_WithAndWithoutEntities(string text, string expected)
    {
        Assert.Equal(expected, HtmlParser.Parse("<p>" + text + "</p>").QuerySelector("p")!.TextContent);
    }

    [Fact]
    public void LongText_WithEntities_UsesPooledBuffer()
    {
        string run = string.Concat(Enumerable.Repeat("word &amp;   next\n", 200));
        string expected = string.Join(" ", Enumerable.Repeat("word & next", 200));
        Assert.Equal(expected, HtmlParser.Parse("<p>" + run + "</p>").QuerySelector("p")!.TextContent);
    }

    [Theory]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456789   more    text")]
    [InlineData("  a run of exactly sixteen!  and then a much longer run of characters with no spaces  ")]
    [InlineData("x")]
    [InlineData("a\t\tb\n\nc  d")]
    public void NormalizeIntoSpan_MatchesNormalize(string input)
    {
        Span<char> buffer = stackalloc char[input.Length];
        int written = TextNormalizer.NormalizeIntoSpan(input, buffer);
        Assert.Equal(TextNormalizer.Normalize(input), buffer.Slice(0, written).ToString());
    }
}
