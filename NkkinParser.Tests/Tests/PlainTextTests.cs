using Xunit;

namespace NkkinParser.Tests;

public class PlainTextTests
{
    private static string Text(string html) => HtmlParser.Parse(html).ToPlainText();

    [Theory]
    [InlineData("<p>One</p><p>Two</p>", "One\n\nTwo")]
    [InlineData("<h1>Title</h1>Intro <b>bold</b> text", "Title\n\nIntro bold text")]
    [InlineData("<div>a</div><div>b</div>", "a\nb")]
    [InlineData("line one<br>line two", "line one\nline two")]
    [InlineData("<ul><li>x</li><li>y</li></ul><p>after</p>", "x\ny\n\nafter")]
    [InlineData("<table><tr><td>a</td><td>b</td></tr><tr><th>c</th><td>d</td></tr></table>", "a\tb\nc\td")]
    [InlineData("<pre>  keep\n    this</pre>", "  keep\n    this")]
    [InlineData("<p>x<script>var a = 1;</script><style>p{}</style>y</p><noscript>no</noscript>", "xy")]
    [InlineData("<title>T</title><p>body only</p>", "body only")]
    [InlineData("<div><div><p>deep</p></div></div><span>tail</span>", "deep\n\ntail")]
    [InlineData("", "")]
    public void ToPlainText_PutsBlocksOnTheirOwnLines(string html, string expected) =>
        Assert.Equal(expected, Text(html));

    [Fact]
    public void ToPlainText_OnAnElement_ReadsOnlyThatElement()
    {
        var doc = HtmlParser.Parse("<p>out</p><article><h2>Head</h2><p>Body text</p></article>");
        Assert.Equal("Head\n\nBody text", doc.QuerySelector("article")!.ToPlainText());
    }

    [Fact]
    public void ToPlainText_OnPreformattedOrSkippedElements_UsesElementSemantics()
    {
        var doc = HtmlParser.Parse("<pre>  keep\n    this</pre><script>ignore()</script>");

        Assert.Equal("  keep\n    this", doc.QuerySelector("pre")!.ToPlainText());
        Assert.Equal(string.Empty, doc.QuerySelector("script")!.ToPlainText());
    }

    [Fact]
    public void ToPlainText_DeepTree_DoesNotOverflow()
    {
        var html = string.Concat(Enumerable.Repeat("<div>", 100_000)) + "x";
        Assert.Equal("x", Text(html));
    }
}
