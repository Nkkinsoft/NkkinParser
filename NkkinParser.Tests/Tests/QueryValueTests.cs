using Xunit;

namespace NkkinParser.Tests;

/// <summary>Scrapy/Parsel-style <c>::text</c> and <c>::attr()</c> value queries.</summary>
public class QueryValueTests
{
    private static readonly Document Doc = HtmlParser.Parse("""
        <html lang=en><body>
        <h1 id=t>Main <b>title</b> here</h1>
        <ul><li><a href="/a" title=First>A</a></li><li><a href="/b">B</a></li><li><a>no href</a></li></ul>
        <h2>Sub one</h2><p>text</p><h2>Sub two</h2>
        <img src="x.png" alt='an "image"'>
        </body></html>
        """);

    [Fact]
    public void Attr_ReturnsValues_SkipsMissing()
    {
        Assert.Equal(["/a", "/b"], Doc.QueryValues("a::attr(href)").ToArray());
        Assert.Equal(["First"], Doc.QueryValues("a::attr( 'title' )").ToArray());
        Assert.Equal(["an \"image\""], Doc.QueryValues("img::attr(alt)").ToArray());
        Assert.Equal("/a", Doc.QueryValue("a::attr(href)"));
        Assert.Null(Doc.QueryValue("a::attr(data-x)"));
    }

    [Fact]
    public void Text_IsTheDirectTextNodes_AsInParsel()
    {
        Assert.Equal(["Main ", " here"], Doc.QueryValues("h1::text").ToArray());
        Assert.Equal(["title"], Doc.QueryValues("h1 *::text").ToArray());
        Assert.Equal(["Sub one", "Sub two"], Doc.QueryValues("h2::text").ToArray());
        Assert.Equal("Main ", Doc.QueryValue("h1::text"));
    }

    [Fact]
    public void NoPseudoElement_IsTheWholeText()
    {
        Assert.Equal(["Main title here"], Doc.QueryValues("#t").ToArray());
        Assert.Equal("A", Doc.QueryValue("li"));
        Assert.Null(Doc.QueryValue("table"));
    }

    [Fact]
    public void Lists_SameReadInDocumentOrder_MixedBranchByBranch()
    {
        Assert.Equal(["Main ", " here", "Sub one", "Sub two"], Doc.QueryValues("h2::text, h1::text").ToArray());
        Assert.Equal(["Sub one", "Sub two", "/a", "/b"], Doc.QueryValues("h2::text, a::attr(href)").ToArray());
    }

    [Fact]
    public void BarePseudoElement_ReadsTheRoot()
    {
        var html = Doc.DocumentElement!;
        Assert.Equal(["en"], html.QueryValues("::attr(lang)").ToArray());
        var h1 = Doc.GetElementById("t")!;
        Assert.Equal(["Main ", " here"], h1.QueryValues("::text").ToArray());
        Assert.Equal(["title"], h1.QueryValues("b::text").ToArray()); // element queries match descendants only
    }

    [Fact]
    public void SelectorsWithColonsAndCommasInside_AreNotSplit()
    {
        var doc = HtmlParser.Parse("<a href=x data-v='a::b'>1</a><a href=y>2</a><p>3</p>");
        Assert.Equal(["x", "y"], doc.QueryValues("a:not([data-q='x, y'])::attr(href)").ToArray());
        Assert.Equal(["x"], doc.QueryValues("a[data-v='a::b']::attr(href)").ToArray());
        Assert.Equal(["1"], doc.QueryValues("a:nth-child(2n+1)::text").ToArray());
    }

    [Fact]
    public void UnknownPseudoElement_Throws()
    {
        Assert.Throws<ArgumentException>(() => Doc.QueryValues("p::before"));
        Assert.Throws<ArgumentException>(() => Doc.QueryValues("p::attr()"));
    }
}
