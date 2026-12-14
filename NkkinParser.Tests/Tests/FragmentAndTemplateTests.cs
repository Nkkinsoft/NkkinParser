using Xunit;

namespace NkkinParser.Tests;

/// <summary>3.1.0: fragment parsing (ParseFragment / InnerHtml setter) and the tree-construction fixes that came with it.</summary>
public class FragmentAndTemplateTests
{
    private static string Frag(string html, string context = "body") =>
        string.Concat(HtmlParser.ParseFragment(html, context).Select(n => n.OuterHtml));

    private static string Body(string html) => HtmlParser.Parse(html).Body!.InnerHtml;

    [Theory]
    [InlineData("body", "<p>a</p><p>b</p>", "<p>a</p><p>b</p>")]
    [InlineData("tr", "<td>1<td>2", "<td>1</td><td>2</td>")]
    [InlineData("tbody", "<tr><td>a", "<tr><td>a</td></tr>")]
    [InlineData("table", "<tr><td>1</td></tr>", "<tbody><tr><td>1</td></tr></tbody>")]
    [InlineData("select", "<option>a<option>b", "<option>a</option><option>b</option>")]
    [InlineData("ul", "<li>a<li>b", "<li>a</li><li>b</li>")]
    [InlineData("colgroup", "foo<col><div>", "<col>")]
    [InlineData("template", "<td>1</td>", "<td>1</td>")]
    public void ParseFragment_UsesTheContextElement(string context, string html, string expected) =>
        Assert.Equal(expected, Frag(html, context));

    [Fact]
    public void ParseFragment_RawTextContexts_KeepMarkupAsText()
    {
        var textarea = Assert.Single(HtmlParser.ParseFragment("<b>&amp;</b>", "textarea"));
        Assert.Equal("<b>&</b>", ((Text)textarea).Data);
        var script = Assert.Single(HtmlParser.ParseFragment("if (a < b) x(); &amp;", "script"));
        Assert.Equal("if (a < b) x(); &amp;", ((Text)script).Data);
    }

    [Fact]
    public void ParseFragment_StrayEndTagsCannotCloseTheContext()
    {
        Assert.Equal("<td>1</td><td>2</td>", Frag("<td>1</td></tr><td>2", "tr"));
        Assert.Equal("<td>a</td>", Frag("<td>a</table>", "tr"));
    }

    [Fact]
    public void ParseFragment_SvgContext_ParsesSvgElements()
    {
        var nodes = HtmlParser.ParseFragment("<circle r=\"1\"/><foreignObject><p>x</p></foreignObject>", "svg");
        Assert.Equal(2, nodes.Count);
        var circle = Assert.IsType<Element>(nodes[0]);
        Assert.Equal(ElementNamespace.Svg, circle.Namespace);
        Assert.Equal("foreignObject", ((Element)nodes[1]).TagName);
    }

    [Fact]
    public void ParseFragment_ReturnsDetachedNodes()
    {
        foreach (var node in HtmlParser.ParseFragment("a<b>b</b><!--c-->"))
            Assert.Null(node.Parent);
    }

    [Fact]
    public void InnerHtmlSetter_ReplacesChildrenAndKeepsTheTreeQueryable()
    {
        var doc = HtmlParser.Parse("<div id=d><span>old</span></div><table><tr id=r></tr></table>");
        var div = doc.QuerySelector("#d")!;
        div.InnerHtml = "<b>new</b> <i>x</i>";
        Assert.Equal("<b>new</b> <i>x</i>", div.InnerHtml);
        Assert.Null(doc.QuerySelector("span"));
        Assert.Same(div, doc.QuerySelector("b")!.ParentElement);

        var row = doc.QuerySelector("#r")!;
        row.InnerHtml = "<td>c1</td><td>c2";
        Assert.Equal(2, doc.QuerySelectorAll("#r > td").Length);
        Assert.Same(doc, row.FirstChild!.OwnerDocument);

        div.InnerHtml = "";
        Assert.False(div.HasChildNodes);
    }

    [Theory]
    // </template> closes everything opened inside the template.
    [InlineData("<div><template><div><span></template><b>x</b></div>", "<div><template><div><span></span></div></template><b>x</b></div>")]
    // A template's first tag decides how bare table parts parse.
    [InlineData("<body><template><tr><div></div></tr></template>", "<template><tr></tr><div></div></template>")]
    [InlineData("<body><template><tr></tr><td>1</td></template>", "<template><tr></tr><tr><td>1</td></tr></template>")]
    [InlineData("<body><template><td></td><tbody><td></td></template>", "<template><td></td><td></td></template>")]
    [InlineData("<body><template><div><tr></tr></div></template>", "<template><div></div></template>")]
    [InlineData("<body><template><col>Hello<div></template>", "<template><col></template>")]
    [InlineData("<table><template><thead></template></table>", "<table><template><thead></thead></template></table>")]
    public void Templates_FollowTheTemplateInsertionModes(string html, string expectedBody)
    {
        Assert.Equal(expectedBody, Body(html));
    }

    [Fact]
    public void ColumnGroups_KeepTheirColumns()
    {
        Assert.Equal("<table><colgroup><col></colgroup><colgroup><col><col></colgroup><thead><tr><td></td></tr></thead></table>",
            Body("<table><colgroup><col><colgroup><col><col><thead><tr><td></table>"));
        Assert.Equal("<table><colgroup><col></colgroup><tbody></tbody><colgroup><col></colgroup></table>",
            Body("<table><col><tbody><col></table>"));
        // Text ends a column group and is foster-parented in front of the table.
        Assert.Equal("foo<table><colgroup></colgroup></table>", Body("<table><colgroup></html>foo"));
    }

    [Fact]
    public void Forms_DoNotNest()
    {
        Assert.Equal("<form><input name=\"a\"><input name=\"b\"></form>", Body("<form><input name=a><form><input name=b></form>"));
        var doc = HtmlParser.Parse("<form id=f><div><input name=a></form><input name=b></div>");
        // </form> closes the form but leaves the <div> open, so the second input stays in the div.
        Assert.Equal(2, doc.QuerySelectorAll("div > input").Length);
    }

    [Fact]
    public void Selects_DoNotNest_AndInputClosesThem()
    {
        Assert.Equal("<select><option>a</option></select>b", Body("<select><option>a<select>b"));
        Assert.Equal("<select></select><input>", Body("<select><input>"));
    }

    [Fact]
    public void LegacyVoidElements_TakeNoChildren()
    {
        Assert.Equal("<head><noscript><basefont><!--x--></noscript></head><body></body>",
            HtmlParser.Parse("<head><noscript><basefont><!--x--></noscript>").DocumentElement!.InnerHtml);
        Assert.Equal("<bgsound>x", Body("<body><bgsound>x"));
        Assert.Equal("<img src=\"a\">", Body("<image src=a>"));
    }

    [Fact]
    public void SecondHeadStartTag_IsIgnored()
    {
        var doc = HtmlParser.Parse("<head><title>t</title><head class=x></head>");
        Assert.Equal("", doc.Head!.ClassName);
    }

    [Fact]
    public void FormattingEndTagOutsideScope_IsIgnored()
    {
        // </font> cannot reach the <font> on the far side of the <table>.
        Assert.Equal("<font><table></table></font>", Body("<font><table></font></table></font>"));
    }
}
