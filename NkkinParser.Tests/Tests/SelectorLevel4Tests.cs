using System.Collections.Immutable;
using System.Linq;
using NkkinParser.Indexing;
using Xunit;

namespace NkkinParser.Tests;

public class SelectorLevel4Tests
{
    private const string Page = """
        <main id=m>
          <h1>Title</h1>
          <section class=a><h2>One</h2><p>first <a href="/1">link</a></p></section>
          <section class=b><h3>Two</h3><p>no link here</p><img src=x.png></section>
          <ul><li class=x>1</li><li>2</li><li class=x>3</li><li>4</li><li class=x>5</li></ul>
          <form>
            <input type=checkbox checked id=c1><input type=CHECKBOX id=c2><input type=radio checked id=r1>
            <input type=text checked id=t1 required placeholder=name>
            <input id=t2 value=x placeholder=y readonly>
            <select><option selected id=o1>a</option><optgroup disabled><option id=o2>b</option></optgroup></select>
            <fieldset disabled><legend><input id=inlegend></legend><input id=infield><button id=btn></button></fieldset>
            <textarea id=ta></textarea>
            <a id=nolink>anchor</a><a id=yeslink href=#>top</a>
          </form>
          <div contenteditable><span id=edit>e</span></div>
        </main>
        """;

    private static List<string> Ids(string selector)
    {
        var doc = HtmlParser.Parse(Page);
        var plain = doc.QuerySelectorAll(selector).Select(Describe).ToList();
        var indexed = doc.QuerySelectorAll(selector, new DocumentIndex(doc)).Select(Describe).ToList();
        Assert.Equal(plain, indexed);
        return plain;
    }

    private static string Describe(Element e) => e.Id.Length > 0 ? e.Id : e.TagName + (e.ClassName.Length > 0 ? "." + e.ClassName : "");

    [Theory]
    [InlineData(":is(h1, h2, h3)", "h1,h2,h3")]
    [InlineData("section :is(h2, h3)", "h2,h3")]
    [InlineData(":where(section.a, section.b) > p", "p,p")]
    [InlineData(":matches(h1)", "h1")]
    [InlineData("section:not(:is(.a))", "section.b")]
    public void Is_And_Where_MatchAnyBranch(string selector, string expected) =>
        Assert.Equal(expected, string.Join(",", Ids(selector)));

    [Theory]
    [InlineData("section:has(a)", "section.a")]
    [InlineData("section:has(> img)", "section.b")]
    [InlineData("section:has(> a)", "")]               // the a is a grandchild
    [InlineData("h2:has(+ p)", "h2")]
    [InlineData("h1:has(~ ul)", "h1")]
    [InlineData("section:has(p a[href])", "section.a")]
    [InlineData("section:has(img, a)", "section.a,section.b")]
    [InlineData("main:has(> section:has(img))", "m")]
    [InlineData("li:has(*)", "")]
    public void Has_MatchesRelativeSelectors(string selector, string expected) =>
        Assert.Equal(expected, string.Join(",", Ids(selector)));

    [Fact]
    public void Has_DescendantChainIsAnchoredAtTheSubject()
    {
        // "span:has(p i)": the p must be inside the span, not an ancestor of it.
        var doc = HtmlParser.Parse("<p><span id=outer><i>x</i></span></p><div><span id=inner><p><i>y</i></p></span></div>");
        Assert.Equal(new[] { "inner" }, doc.QuerySelectorAll("span:has(p i)").Select(e => e.Id).ToArray());
    }

    [Theory]
    [InlineData("li:nth-child(2n+1 of .x)", "li.x,li.x")]  // 1st and 3rd .x items (positions 1 and 5)
    [InlineData("li:nth-child(2 of .x)", "li.x")]
    [InlineData("li:nth-last-child(1 of .x)", "li.x")]
    [InlineData("li:nth-child(2 of li:not(.x))", "li")]
    public void NthChild_OfSelector_CountsOnlyMatchingSiblings(string selector, string expected) =>
        Assert.Equal(expected, string.Join(",", Ids(selector)));

    [Fact]
    public void NthChild_OfSelector_PicksTheRightItems()
    {
        var doc = HtmlParser.Parse(Page);
        Assert.Equal(new[] { "1", "5" }, doc.QuerySelectorAll("li:nth-child(odd of .x)").Select(e => e.TextContent).ToArray());
        Assert.Equal(new[] { "3" }, doc.QuerySelectorAll("li:nth-child(2 of .x)").Select(e => e.TextContent).ToArray());
    }

    [Theory]
    [InlineData(":checked", "c1,r1,o1")]
    [InlineData("input:not(:checked)", "c2,t1,t2,inlegend,infield")]
    [InlineData(":disabled", "optgroup,o2,fieldset,infield,btn")]
    [InlineData("fieldset:disabled", "fieldset")]
    [InlineData("input:enabled", "c1,c2,r1,t1,t2,inlegend")]
    [InlineData(":required", "t1")]
    [InlineData("input:optional", "c1,c2,r1,t2,inlegend,infield")]
    [InlineData(":any-link", "a,yeslink")]
    [InlineData("a:link", "a,yeslink")]
    [InlineData(":read-write", "t1,inlegend,ta,div,edit")]
    [InlineData("input:read-only", "c1,c2,r1,t2,infield")]
    [InlineData(":placeholder-shown", "t1")]
    public void StatePseudoClasses_FollowTheMarkup(string selector, string expected) =>
        Assert.Equal(expected, string.Join(",", Ids(selector)));

    [Fact]
    public void FormStatePseudoClasses_RespectApplicabilityAndInheritedEditability()
    {
        var doc = HtmlParser.Parse("""
            <input type=hidden required id=hidden>
            <input type=range required id=range>
            <input type=color required id=color>
            <input type=button required id=button>
            <input type=unknown required placeholder=x id=unknown>
            <input type=checkbox placeholder=x id=checkbox>
            <div contenteditable=invalid id=invalid></div>
            <div contenteditable><span id=inherited></span></div>
            """);

        Assert.Equal(new[] { "unknown" }, doc.QuerySelectorAll(":required").Select(e => e.Id).ToArray());
        Assert.Equal(new[] { "unknown" }, doc.QuerySelectorAll(":placeholder-shown").Select(e => e.Id).ToArray());
        var readWriteIds = doc.QuerySelectorAll(":read-write").Select(e => e.Id).ToArray();
        Assert.Contains("unknown", readWriteIds);
        Assert.Contains("inherited", readWriteIds);
        Assert.DoesNotContain("invalid", readWriteIds);
    }

    [Theory]
    [InlineData("p:contains(link)", "p,p")]
    [InlineData("p:contains('no link')", "p")]
    [InlineData("section:contains(\"Two\")", "section.b")]
    [InlineData("p:contains(LINK)", "")]                // case-sensitive, like jQuery
    [InlineData("li:contains(\\))", "")]
    public void Contains_MatchesText(string selector, string expected) =>
        Assert.Equal(expected, string.Join(",", Ids(selector)));

    [Fact]
    public void Scope_IsTheElementForElementQueries_AndTheRootForDocumentQueries()
    {
        var doc = HtmlParser.Parse(Page);
        var section = doc.QuerySelector("section.a")!;

        Assert.Equal(new[] { "h2", "p" }, section.QuerySelectorAll(":scope > *").Select(e => e.TagName).ToArray());
        Assert.Empty(section.QuerySelectorAll(":scope > a"));
        Assert.Equal("html", doc.QuerySelector(":scope")!.TagName);
        Assert.True(section.Matches(":scope.a"));
    }

    [Fact]
    public void UnknownPseudoClasses_StillMatchNothing()
    {
        var doc = HtmlParser.Parse(Page);
        Assert.Empty(doc.QuerySelectorAll("a:hover"));
        Assert.Empty(doc.QuerySelectorAll("li:frobnicate(1)"));
    }

    private const string Cards = """
        <div id=d1><img id=i1><p id=p1>x</p></div>
        <div id=d2><span><img id=i2></span></div>
        <ul><li id=l1>a</li><li id=l2>b</li><li id=l3>c</li></ul>
        <h2 id=h1>t</h2><p id=p2>after</p>
        <h2 id=h2>u</h2>
        <template id=tp><img id=i3></template>
        <svg id=s><foreignObject id=fo><p id=p3>in</p></foreignObject><circle id="c"/></svg>
        """;

    private static List<string> CardIds(string selector)
    {
        var doc = HtmlParser.Parse(Cards);
        var plain = doc.QuerySelectorAll(selector).Select(e => e.Id).ToList();
        var indexed = doc.QuerySelectorAll(selector, new DocumentIndex(doc)).Select(e => e.Id).ToList();
        Assert.Equal(plain, indexed);
        Assert.Equal(plain, doc.QuerySelectorAll("*").Where(e => e.Matches(selector)).Select(e => e.Id).ToList());
        return plain;
    }

    [Theory]
    [InlineData("div:has(> img)", "d1")]
    [InlineData(":has(> img)", "d1,i2's parent")]
    [InlineData("li:has(+ li)", "l1,l2")]
    [InlineData("li:has(~ li)", "l1,l2")]
    [InlineData("h2:has(~ p)", "h1")]
    [InlineData("h2:has(+ p, > b)", "h1")]
    [InlineData("div:has(> img, span img)", "d1,d2")]
    [InlineData("div:has(span > img, > p)", "d1,d2")]
    [InlineData("div:has(> span > img)", "d2")]
    [InlineData("template:has(> img)", "")]
    [InlineData("foreignObject, circle", "fo,c")]
    [InlineData("FOREIGNOBJECT, p", "p1,p2,fo,p3")]
    [InlineData("h2, li, nope", "l1,l2,l3,h1,h2")]
    public void Has_OneStepAndListBranches(string selector, string expected)
    {
        var ids = CardIds(selector);
        if (expected.Contains("parent"))
        {
            // :has(> img) also matches the span that holds i2; it has no id.
            Assert.Equal(new[] { "d1", "" }, ids);
            return;
        }
        Assert.Equal(expected.Length == 0 ? new List<string>() : expected.Split(',').ToList(), ids);
    }
}
