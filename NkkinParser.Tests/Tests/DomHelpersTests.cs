using Xunit;

namespace NkkinParser.Tests;

/// <summary>
/// The DOM standard's lookups (getElementById, getElementsByTagName/ClassName) and ParentNode/ChildNode
/// conveniences (append, prepend, before, after, replaceWith, replaceChildren, insertAdjacent*, normalize).
/// </summary>
public class DomHelpersTests
{
    private static string Body(Document doc) => doc.Body!.InnerHtml;

    [Fact]
    public void GetElementById_FindsFirstInDocumentOrder_CaseSensitive()
    {
        var doc = HtmlParser.Parse("<div id=a>1</div><p id=a>2</p><span id=A>3</span>");
        Assert.Equal("1", doc.GetElementById("a")!.TextContent);
        Assert.Equal("3", doc.GetElementById("A")!.TextContent);
        Assert.Null(doc.GetElementById("b"));
        Assert.Null(doc.GetElementById(""));
    }

    [Fact]
    public void GetElementById_SkipsTemplateContent()
    {
        var doc = HtmlParser.Parse("<template><p id=t>in</p></template><p id=x>out</p>");
        Assert.Null(doc.GetElementById("t"));
        Assert.NotNull(doc.GetElementById("x"));
    }

    [Fact]
    public void GetElementsByTagName_MatchesQuerySelectorAll()
    {
        var doc = HtmlParser.Parse("<div><P>a</P><section><p>b</p></section></div><p>c</p><svg><foreignObject/></svg>");
        Assert.Equal(doc.QuerySelectorAll("p").ToArray(), doc.GetElementsByTagName("P").ToArray());
        Assert.Single(doc.GetElementsByTagName("foreignobject"));
        Assert.Equal(doc.QuerySelectorAll("*").Length, doc.GetElementsByTagName("*").Length);

        var div = doc.QuerySelector("div")!;
        Assert.Equal(["a", "b"], div.GetElementsByTagName("p").Select(e => e.TextContent));
        Assert.Empty(div.GetElementsByTagName("div")); // descendants only, never the element itself
    }

    [Fact]
    public void GetElementsByClassName_NeedsEveryClass()
    {
        var doc = HtmlParser.Parse("<i class='a b'>1</i><i class='b'>2</i><i class='B\ta c'>3</i><i>4</i>");
        Assert.Equal(["1", "3"], doc.GetElementsByClassName(" b  a ").Select(e => e.TextContent));
        Assert.Equal(["1", "2", "3"], doc.GetElementsByClassName("b").Select(e => e.TextContent));
        Assert.Empty(doc.GetElementsByClassName("   "));
        Assert.Empty(doc.GetElementsByClassName("z"));
        Assert.False(doc.GetElementsByClassName("z").IsDefault);
    }

    [Fact]
    public void Lookups_HandleDeepTrees()
    {
        const int depth = 100_000;
        var doc = HtmlParser.Parse(string.Concat(Enumerable.Repeat("<span class=k>", depth)) + "<b id=deep>x</b>");
        Assert.Equal("deep", doc.GetElementById("deep")!.Id);
        Assert.Equal(depth, doc.GetElementsByClassName("k").Length);
        Assert.Single(doc.GetElementsByTagName("b"));
    }

    [Fact]
    public void Append_Prepend_InOrder()
    {
        var doc = HtmlParser.Parse("<div id=d><i>x</i></div>");
        var d = doc.GetElementById("d")!;
        d.Append(doc.CreateElement("a"), doc.CreateTextNode("t"));
        d.Prepend(doc.CreateElement("b"), doc.CreateElement("c"));
        Assert.Equal("<b></b><c></c><i>x</i><a></a>t", d.InnerHtml);
    }

    [Fact]
    public void Prepend_WithExistingFirstChild_KeepsListOrder()
    {
        var doc = HtmlParser.Parse("<div id=d><b></b><c></c></div>");
        var d = doc.GetElementById("d")!;
        var b = d.FirstChild!;
        var a = doc.CreateElement("a");
        d.Prepend(a, b);
        Assert.Equal("<a></a><b></b><c></c>", d.InnerHtml);
        d.Prepend(b, a);
        Assert.Equal("<b></b><a></a><c></c>", d.InnerHtml);
    }

    [Fact]
    public void Before_After_MoveNodes()
    {
        var doc = HtmlParser.Parse("<p id=p1>1</p><p id=p2>2</p><p id=p3>3</p>");
        var p1 = doc.GetElementById("p1")!;
        var p2 = doc.GetElementById("p2")!;
        var p3 = doc.GetElementById("p3")!;

        p1.Before(p3);
        Assert.Equal("<p id=\"p3\">3</p><p id=\"p1\">1</p><p id=\"p2\">2</p>", Body(doc));
        p1.After(p3, doc.CreateTextNode("t"));
        Assert.Equal("<p id=\"p1\">1</p><p id=\"p3\">3</p>t<p id=\"p2\">2</p>", Body(doc));
        p2.Before(p2, p1); // the node itself may be in the list
        Assert.Equal("<p id=\"p3\">3</p>t<p id=\"p2\">2</p><p id=\"p1\">1</p>", Body(doc));
    }

    [Fact]
    public void Before_After_WithoutParent_DoNothing()
    {
        var doc = new Document();
        var lone = doc.CreateElement("a");
        var other = doc.CreateElement("b");
        lone.Before(other);
        lone.After(other);
        lone.ReplaceWith(other, other);
        Assert.Null(other.Parent);
    }

    [Fact]
    public void ReplaceWith_SeveralNodes()
    {
        var doc = HtmlParser.Parse("<p>a<b>x</b>c</p>");
        var b = doc.QuerySelector("b")!;
        b.ReplaceWith(doc.CreateTextNode("1"), doc.CreateElement("br"), doc.CreateTextNode("2"));
        Assert.Equal("<p>a1<br>2c</p>", Body(doc));
        Assert.Null(b.Parent);
    }

    [Fact]
    public void ReplaceChildren_EmptiesAndFills()
    {
        var doc = HtmlParser.Parse("<ul><li>1</li><li>2</li></ul>");
        var ul = doc.QuerySelector("ul")!;
        var second = ul.LastElementChild!;
        ul.ReplaceChildren(second);
        Assert.Equal("<li>2</li>", ul.InnerHtml);
        ul.ReplaceChildren();
        Assert.False(ul.HasChildNodes);
    }

    [Fact]
    public void Edits_ValidateBeforeMoving()
    {
        var doc = HtmlParser.Parse("<div><span></span></div>");
        var div = doc.QuerySelector("div")!;
        var span = doc.QuerySelector("span")!;
        var fresh = doc.CreateElement("i");

        Assert.Throws<ArgumentException>(() => span.Append(fresh, div)); // div contains span
        Assert.Null(fresh.Parent); // nothing moved
        Assert.Throws<ArgumentException>(() => div.Append(new Document()));
        Assert.Throws<InvalidOperationException>(() => doc.CreateTextNode("t").Append(fresh));
    }

    [Fact]
    public void Append_ToDocument_UpdatesDocumentElement()
    {
        var doc = new Document();
        var html = doc.CreateElement("html");
        doc.Append(doc.CreateComment("c"), html);
        Assert.Same(html, doc.DocumentElement);
    }

    [Theory]
    [InlineData(AdjacentPosition.BeforeBegin, "<b>new</b><div id=\"d\"><i>x</i></div>")]
    [InlineData(AdjacentPosition.AfterBegin, "<div id=\"d\"><b>new</b><i>x</i></div>")]
    [InlineData(AdjacentPosition.BeforeEnd, "<div id=\"d\"><i>x</i><b>new</b></div>")]
    [InlineData(AdjacentPosition.AfterEnd, "<div id=\"d\"><i>x</i></div><b>new</b>")]
    public void InsertAdjacentHtml_Positions(AdjacentPosition position, string expected)
    {
        var doc = HtmlParser.Parse("<div id=d><i>x</i></div>");
        doc.GetElementById("d")!.InsertAdjacentHtml(position, "<b>new</b>");
        Assert.Equal(expected, Body(doc));
    }

    [Fact]
    public void InsertAdjacentHtml_UsesTheRightContext()
    {
        var doc = HtmlParser.Parse("<table><tr id=r><td>1</td></tr></table>");
        var row = doc.GetElementById("r")!;
        row.InsertAdjacentHtml(AdjacentPosition.BeforeEnd, "<td>2</td>");
        row.InsertAdjacentHtml(AdjacentPosition.AfterEnd, "<tr><td>3</td></tr>");
        Assert.Equal(["1", "2", "3"], doc.GetElementsByTagName("td").Select(td => td.TextContent));
        Assert.Equal(2, doc.GetElementsByTagName("tr").Length);
    }

    [Fact]
    public void InsertAdjacentHtml_OutsideDetachedElement_Throws()
    {
        var element = new Document().CreateElement("div");
        Assert.Throws<InvalidOperationException>(() => element.InsertAdjacentHtml(AdjacentPosition.AfterEnd, "x"));
        element.InsertAdjacentHtml(AdjacentPosition.BeforeEnd, "<p>x</p>");
        Assert.Equal("<p>x</p>", element.InnerHtml);
    }

    [Fact]
    public void InsertAdjacentElementAndText()
    {
        var doc = HtmlParser.Parse("<p id=p>x</p>");
        var p = doc.GetElementById("p")!;
        var em = doc.CreateElement("em");
        Assert.Same(em, p.InsertAdjacentElement(AdjacentPosition.AfterBegin, em));
        p.InsertAdjacentText(AdjacentPosition.BeforeEnd, "<y>");
        Assert.Equal("<em></em>x&lt;y&gt;", p.InnerHtml);

        var lone = doc.CreateElement("a");
        Assert.Null(lone.InsertAdjacentElement(AdjacentPosition.BeforeBegin, doc.CreateElement("b")));
        lone.InsertAdjacentText(AdjacentPosition.AfterEnd, "ignored");
        Assert.Null(lone.Parent);
    }

    [Fact]
    public void SetOuterHtml_ReplacesElement()
    {
        var doc = HtmlParser.Parse("<ul><li id=a>1</li><li>2</li></ul>");
        doc.GetElementById("a")!.SetOuterHtml("<li>one</li><li>uno</li>");
        Assert.Equal(["one", "uno", "2"], doc.GetElementsByTagName("li").Select(li => li.TextContent));
    }

    [Fact]
    public void ToggleClass_AddsRemovesAndForces()
    {
        var p = HtmlParser.Parse("<p class='a'>x</p>").QuerySelector("p")!;
        Assert.True(p.ToggleClass("b"));
        Assert.Equal("a b", p.ClassName);
        Assert.True(p.ToggleClass("A")); // a different class: names compare exactly, as classList does
        Assert.Equal("a b A", p.ClassName);
        Assert.False(p.ToggleClass("A"));
        Assert.False(p.ToggleClass("a"));
        Assert.Equal("b", p.ClassName);
        Assert.True(p.ToggleClass("b", force: true));
        Assert.Equal("b", p.ClassName);
        Assert.False(p.ToggleClass("c", force: false));
    }

    [Fact]
    public void Wrap_And_Unwrap()
    {
        var doc = HtmlParser.Parse("<p>a<b>bold</b>c</p>");
        var b = doc.QuerySelector("b")!;
        var wrapper = b.Wrap(doc.CreateElement("span"));
        Assert.Equal("<p>a<span><b>bold</b></span>c</p>", Body(doc));

        Assert.Same(doc.QuerySelector("p"), wrapper.Unwrap());
        Assert.Equal("<p>a<b>bold</b>c</p>", Body(doc));
        Assert.Null(wrapper.Parent);

        Assert.Throws<ArgumentException>(() => b.Wrap(doc.QuerySelector("p")!));
        Assert.Null(doc.CreateElement("x").Unwrap());
    }

    [Fact]
    public void Normalize_MergesAndDropsEmptyText()
    {
        var doc = new Document();
        var div = doc.CreateElement("div");
        var span = doc.CreateElement("span");
        div.Append(doc.CreateTextNode("a"), doc.CreateTextNode(""), doc.CreateTextNode("b"), span, doc.CreateTextNode(""));
        span.Append(doc.CreateTextNode("x"), doc.CreateTextNode("y"), doc.CreateTextNode(""));
        var after = doc.CreateElement("i");
        div.Append(after);
        after.Append(doc.CreateTextNode(""));

        div.Normalize();

        Assert.Equal("ab<span>xy</span><i></i>", div.InnerHtml);
        Assert.Equal(3, div.ChildNodes.Count());
        Assert.Single(span.ChildNodes);
        Assert.False(after.HasChildNodes);
    }
}
