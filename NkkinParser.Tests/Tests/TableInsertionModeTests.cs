using Xunit;

namespace NkkinParser.Tests;

// Table tree-construction cases found by fuzzing (FUZZ_SEED 7 / 12345 / 2026). Each one used to give
// a tree that changed on every serialize -> reparse round; expected trees are what browsers build.
public class TableInsertionModeTests
{
    private static string Body(string html) => HtmlParser.Parse(html).Body!.InnerHtml;

    [Theory]
    // After foster-parenting <p>, the parser is still "in table": the next <table> closes the first.
    [InlineData("<table><p><table><div><td>", "<p></p><table></table><div></div><table><tbody><tr><td></td></tr></tbody></table>")]
    [InlineData("<table><div><table>", "<div></div><table></table><table></table>")]
    // Foster-parented content is cleared before a cell or row goes into the table.
    [InlineData("<table><div><td>x", "<div></div><table><tbody><tr><td>x</td></tr></tbody></table>")]
    [InlineData("<table><tr><span><td>x", "<span></span><table><tbody><tr><td>x</td></tr></tbody></table>")]
    // A nested table inside a cell is still nested.
    [InlineData("<table><tr><td><table><tr><td>in</td></tr></table></td></tr></table>",
                "<table><tbody><tr><td><table><tbody><tr><td>in</td></tr></tbody></table></td></tr></tbody></table>")]
    public void InTableMode_SurvivesFosterParentedContent(string html, string expected) =>
        Assert.Equal(expected, Body(html));

    [Theory]
    // A table-structure start tag inside <caption> closes the caption first.
    [InlineData("<table><caption><b>c<td>x", "<table><caption><b>c</b></caption><tbody><tr><td>x</td></tr></tbody></table>")]
    [InlineData("<table><caption>c<tr><td>x", "<table><caption>c</caption><tbody><tr><td>x</td></tr></tbody></table>")]
    [InlineData("<table><caption>c<tbody><tr><td>x", "<table><caption>c</caption><tbody><tr><td>x</td></tr></tbody></table>")]
    public void Caption_IsClosedByTableStructureTags(string html, string expected) =>
        Assert.Equal(expected, Body(html));

    [Theory]
    // A MathML/SVG element named th/td/caption is not a cell: closing it must not clear the
    // formatting marker of the real cell or caption around it.
    [InlineData("<b><table><caption><b><math><th></th></math></b></caption></table>",
                "<b><table><caption><b><math><th></th></math></b></caption></table></b>")]
    [InlineData("<a href=x><table><tr><th><a href=y><svg><th></th></svg></a></th></tr></table>",
                "<a href=\"x\"><table><tbody><tr><th><a href=\"y\"><svg><th></th></svg></a></th></tr></tbody></table></a>")]
    public void ForeignCellNames_DoNotClearFormattingMarkers(string html, string expected) =>
        Assert.Equal(expected, Body(html));

    [Theory]
    [InlineData("<table></pre><p><table><i><s></i><div><style><!--<input value='v'></style><td><h2>é<!x> <br/></li><span><p>  x  </ul><![CDATA[x]]>&amp;<textarea><nobr><u></DIV>  ")]
    [InlineData(" <math><u></tr></title><svg><html><u><img src=a><x-custom>'<table><p><table>&#x41;</script></><option><br><ol>&#x41;<pre><body><span>text</span></li>&lt;</html><hr><dt><s><td><style><pre><dt><title></head><em><h1>")]
    [InlineData("<table><caption><nobr><td><nobr><math><td>")]
    [InlineData("<font><table><caption><font><math><th>")]
    [InlineData("<<a href=x><table><th><a href=x><svg><th>")]
    public void FormerFuzzFailures_ReachAFixedPointAfterOneRound(string html)
    {
        string once = HtmlParser.Parse(html).OuterHtml;
        string twice = HtmlParser.Parse(once).OuterHtml;
        Assert.Equal(once, twice);
    }
}
