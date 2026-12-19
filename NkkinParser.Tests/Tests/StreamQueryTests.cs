using NkkinParser;
using Xunit;

namespace NkkinParser.Tests;

public class StreamQueryTests
{
    private const string Page = """
        <!DOCTYPE html>
        <html lang="en"><head><title>Shop &amp; more</title><meta name="description" content="Best shop">
        <meta property="og:title" content="Shop"><link rel="canonical" href="https://shop.test/"></head>
        <body class="home">
          <div id="main" class="container wide">
            <h1>Products</h1>
            <ul class="list">
              <li class="item" data-price="10"><a href="/a">Alpha</a>
              <li class="item sale" data-price="25"><a href="/b">Beta</a>
              <li class="item" data-price="7"><a href="https://x.test/c">Gamma</a>
            </ul>
            <p>Intro <b>bold</b> tail
            <p>Second <a href="/d">link</a>
            <!-- <a href="/commented"> -->
            <div class="inner"><span lang="en-US">Hi</span><span>Yo</span></div>
            <script>var s = "<a href='/script'>";</script>
            <textarea name="t"><a href="/ta"></textarea>
          </div>
          <table class="grid"><tr><th>A<th>B<tr><td>1<td>2</table>
          <dl><dt>Term<dd>Def<dt>Term 2<dd>Def 2</dl>
          <select name="s"><option value="1">One<option value="2" selected>Two<optgroup label="g"><option>Three</select>
          <template><a href="/template">inert</a></template>
          <svg viewBox="0 0 1 1"><rect width="1"/><a href="/svg-link"><circle r="1"/></a><foreignObject><p class="fo">in svg</p></foreignObject></svg>
          <form><input type="text" name="q" required><input type="checkbox" checked><button>Go</button></form>
          <img src="/i.png" alt=""><br><hr>
          <h2>One</h2><h3>Two</h3>
          <section><h2>Nested</h2><p>a<p>b</section>
        </body></html>
        """;

    public static TheoryData<string> Selectors() => new()
    {
        "a", "a[href]", "a[href^='/']", "li.item", "li.sale > a", "ul > li", "#main", "div.inner span",
        "p", "p > b", "div p", "h1, h2, h3", "td", "th", "tr", "tbody", "table.grid td", "dt", "dd", "dl > dd",
        "option", "option[selected]", "optgroup option", "svg", "rect", "circle", "svg a", "foreignObject p",
        "svg|*", "input", "input:checked", "input:required", "form > *", "img", "br", "meta", "head > meta",
        "title", "html", "head", "body", "body.home", ":root", "[lang]", "[lang|=en]", "li:first-child",
        "li:nth-child(2)", "li:nth-child(odd)", "span + span", "h2 ~ h3", "h1 ~ ul", "section > p:first-of-type",
        "li:not(.sale)", ":is(dt, dd)", ":where(td, th)", "div:not(.inner) > h1", "*", "section *", "textarea",
        "script", "template", "body > *", "p:not(:first-child)", "svg > a > circle", "li:nth-of-type(3)", "a:not([href^='http'])",
    };

    [Theory]
    [MemberData(nameof(Selectors))]
    public void MatchesFullParse(string selector)
    {
        if (selector == "svg|*") return; // namespace prefixes are not supported by the selector engine
        var expected = HtmlParser.Parse(Page).QuerySelectorAll(selector).Select(e => e.OuterHtml).ToArray();
        var actual = HtmlStreamQuery.QuerySelectorAll(Page, selector).Select(e => e.OuterHtml).ToArray();
        Assert.Equal(expected, actual);
        Assert.Equal(expected.Length, HtmlStreamQuery.Count(Page, selector));
        Assert.Equal(expected.FirstOrDefault(), HtmlStreamQuery.QuerySelector(Page, selector)?.OuterHtml);
    }

    [Fact]
    public void SkipsCommentsScriptsTextareaAndTemplates()
    {
        var hrefs = HtmlStreamQuery.SelectAttributeValues(Page, "a[href]", "href").ToArray();
        Assert.Equal(["/a", "/b", "https://x.test/c", "/d", "/svg-link"], hrefs);
    }

    [Fact]
    public void ForEach_ReportsDocumentOrderIndexAndSource()
    {
        const string html = "<div id=a><div id=b>x</div></div><div id=c/>";
        var seen = new List<(int, string)>();
        int count = HtmlStreamQuery.ForEach(html, "div", m =>
        {
            seen.Add((m.Index, m.OuterHtml.ToString()));
            return true;
        });
        Assert.Equal(3, count);
        // Inner elements end first.
        Assert.Equal((1, "<div id=b>x</div>"), seen[0]);
        Assert.Equal((0, "<div id=a><div id=b>x</div></div>"), seen[1]);
        Assert.Equal(2, seen[2].Item1);
        Assert.StartsWith("<div id=c/>", seen[2].Item2);
    }

    [Fact]
    public void ForEach_StopsWhenHandlerReturnsFalse()
    {
        string html = string.Concat(Enumerable.Repeat("<p>x</p>", 1000));
        int calls = 0;
        int reported = HtmlStreamQuery.ForEach(html, "p", _ => ++calls < 3);
        Assert.Equal(3, calls);
        Assert.Equal(3, reported);
    }

    [Fact]
    public void Match_ExposesAttributesWithoutParsing()
    {
        string? href = null, tag = null;
        HtmlStreamQuery.ForEach("<A HREF='/x' Class=k>t</A>", "a.k", m =>
        {
            href = m.GetAttribute("href");
            tag = m.TagName;
            return false;
        });
        Assert.Equal("/x", href);
        Assert.Equal("a", tag);
    }

    [Fact]
    public void ToElement_KeepsSubtree()
    {
        var li = HtmlStreamQuery.QuerySelector("<ul><li class=x>A <b>B</b><li>C</ul>", "li.x");
        Assert.NotNull(li);
        Assert.Equal("A B", li.TextContent);
        Assert.Null(li.Parent);
        Assert.Equal("b", li.QuerySelector("b")?.TagName);
    }

    [Fact]
    public void ImpliedCloses_EndAtTheNextToken()
    {
        var items = HtmlStreamQuery.QuerySelectorAll("<ul><li>a<li>b</ul><p>x<div>y</div>", "li, p");
        Assert.Equal(["<li>a</li>", "<li>b</li>", "<p>x</p>"], items.Select(e => e.OuterHtml));
    }

    [Fact]
    public void TableCells_GetImpliedStructure()
    {
        const string html = "<table><td>1<td>2<tr><td>3</table>";
        Assert.Equal(3, HtmlStreamQuery.Count(html, "table > tbody > tr > td"));
        Assert.Equal(2, HtmlStreamQuery.Count(html, "tr"));
        Assert.Equal("2", HtmlStreamQuery.QuerySelector(html, "td:nth-child(2)")?.TextContent);
    }

    [Fact]
    public void Body_IsImplied()
    {
        Assert.Equal(1, HtmlStreamQuery.Count("hello <b>x</b>", "body > b"));
        Assert.Equal(1, HtmlStreamQuery.Count("<title>t</title><p>x", "head > title"));
        Assert.Equal(1, HtmlStreamQuery.Count("<title>t</title><p>x", "body > p"));
        Assert.Equal(1, HtmlStreamQuery.Count("", "html"));
        Assert.Equal(2, HtmlStreamQuery.Count("<div></p><p>x</div>", "div > p"));
    }

    [Theory]
    [InlineData("li:last-child")]
    [InlineData("p:empty")]
    [InlineData("div:has(a)")]
    [InlineData("li:only-child")]
    [InlineData("li:nth-last-child(2)")]
    [InlineData(":not(:last-of-type)")]
    public void LookaheadSelectors_Throw(string selector)
    {
        Assert.Throws<NotSupportedException>(() => HtmlStreamQuery.Count("<p>x</p>", selector));
    }

    [Fact]
    public void DeepInput_DoesNotOverflow()
    {
        string html = string.Concat(Enumerable.Repeat("<div>", 100_000)) + "<span>x</span>";
        Assert.Equal(1, HtmlStreamQuery.Count(html, "div span"));
    }

    [Fact]
    public void LargeInput_KeepsOnlyOpenElements()
    {
        // 200k siblings: without sibling selectors nothing accumulates.
        string html = "<ul>" + string.Concat(Enumerable.Repeat("<li><a href=/x>x</a></li>", 200_000)) + "</ul>";
        Assert.Equal(200_000, HtmlStreamQuery.Count(html, "ul > li > a[href]"));
    }

    [Fact]
    public void MatchesFullParse_OnGeneratedPages()
    {
        var random = new Random(7);
        string[] tags = ["div", "span", "section", "article", "nav", "span"];
        string[] selectors = ["div", "p", "a", "li", "div > p", "ul li", "section a", "td", "tr", "h2 + p", "p ~ div", "span:first-child", "li:nth-child(even)", ".c1", "[data-x]", "div:not(.c2) span"];
        for (int doc = 0; doc < 40; doc++)
        {
            var sb = new System.Text.StringBuilder("<body>");
            var stack = new Stack<string>();
            for (int i = 0; i < 300; i++)
            {
                int r = random.Next(10);
                if (r < 4 && stack.Count < 12)
                {
                    string t = tags[random.Next(tags.Length)];
                    stack.Push(t);
                    sb.Append('<').Append(t);
                    if (random.Next(3) == 0) sb.Append(" class=c").Append(random.Next(3));
                    if (random.Next(4) == 0) sb.Append(" data-x=1");
                    sb.Append('>');
                }
                else if (r < 7 && stack.Count > 0) sb.Append("</").Append(stack.Pop()).Append('>');
                else if (r == 7) sb.Append("<ul><li>a</li><li class=c1>b</li></ul>");
                else if (r == 8) sb.Append("<table><tr><td>1</td><td><a href=#>2</a></td></tr></table>");
                else sb.Append("<p>t<a href=#>x</a></p><h2>h</h2><p>q</p>");
            }
            string html = sb.ToString();
            var document = HtmlParser.Parse(html);
            foreach (var selector in selectors)
            {
                var expected = document.QuerySelectorAll(selector).Select(e => e.OuterHtml).ToArray();
                var actual = HtmlStreamQuery.QuerySelectorAll(html, selector).Select(e => e.OuterHtml).ToArray();
                Assert.True(expected.SequenceEqual(actual), $"doc {doc}, selector {selector}: {expected.Length} vs {actual.Length}");
            }
        }
    }

    [Theory]
    [InlineData("<p>a<table><tr><td>x</td></tr></table>")]                                   // no doctype: quirks
    [InlineData("<!DOCTYPE html><p>a<table><tr><td>x</td></tr></table>")]                    // standards
    [InlineData("<!DOCTYPE html PUBLIC \"-//W3C//DTD HTML 3.2 Final//EN\"><p>a<table><tr><td>x</td></tr></table>")]
    [InlineData("<!-- c --><!doctype html><p>a<table><tr><td>x</td></tr></table>")]
    [InlineData("  <!doctype html5><p>a<table><tr><td>x</td></tr></table>")]
    public void TableInParagraph_FollowsQuirksMode(string html)
    {
        var document = HtmlParser.Parse(html);
        foreach (var selector in new[] { "p td", "p > table", "body > table", "p", "body" })
        {
            var expected = document.QuerySelectorAll(selector).Select(e => e.OuterHtml).ToArray();
            var actual = HtmlStreamQuery.QuerySelectorAll(html, selector).Select(e => e.OuterHtml).ToArray();
            Assert.Equal(expected, actual);
        }
    }

    private const string ValuesPage = """
        <html><body><h1 id=t>Main <b>title</b> here</h1>
        <ul><li><a href="/a">A</a></li><li><a href="/b">B</a></li><li><a>none</a></li></ul>
        <h2>Sub one</h2><p>text &amp; more</p><h2>Sub two</h2></body></html>
        """;

    [Theory]
    [InlineData("a::attr(href)")]
    [InlineData("h1::text")]
    [InlineData("h1 *::text")]
    [InlineData("h2::text, h1::text")]
    [InlineData("h2::text, a::attr(href)")]
    [InlineData("p")]
    [InlineData("li")]
    public void QueryValues_MatchTheDomVersion(string selector)
    {
        var dom = HtmlParser.Parse(ValuesPage).QueryValues(selector).ToArray();
        Assert.Equal(dom, HtmlStreamQuery.QueryValues(ValuesPage, selector).ToArray());
        Assert.NotEmpty(dom);
    }

    [Fact]
    public void QueryValue_FirstOrNull()
    {
        Assert.Equal("/a", HtmlStreamQuery.QueryValue(ValuesPage, "a::attr(href)"));
        Assert.Equal("text & more", HtmlStreamQuery.QueryValue(ValuesPage, "p"));
        Assert.Null(HtmlStreamQuery.QueryValue(ValuesPage, "table"));
        Assert.Null(HtmlStreamQuery.QueryValue(ValuesPage, "a::attr(title)"));
    }

    [Fact]
    public void QueryValues_NeedAnElementSelector()
    {
        Assert.Throws<ArgumentException>(() => HtmlStreamQuery.QueryValues(ValuesPage, "::text"));
        Assert.Throws<ArgumentException>(() => HtmlStreamQuery.QueryValues(ValuesPage, "p::before"));
    }
}
