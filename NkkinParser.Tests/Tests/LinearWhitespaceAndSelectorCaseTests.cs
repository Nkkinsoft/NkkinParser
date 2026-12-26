using System.Diagnostics;
using NkkinParser.Indexing;
using Xunit;

namespace NkkinParser.Tests;

// 4.2.2 audit: the edge-space pass after parsing searched backwards and forwards from every text
// node, which went quadratic when many spaces in a row sat at a block edge (a 625 KB page of
// "<b> </b>" took 24 s); attribute selectors compared the values of HTML's case-insensitive
// attributes (type, lang, dir, rel, ...) case-sensitively; indexed selector lists sorted their union
// through a dictionary lookup per comparison.
public sealed class LinearWhitespaceAndSelectorCaseTests
{
    private static string Body(string html) => HtmlParser.Parse(html).QuerySelector("body")!.InnerHtml;

    [Theory]
    [InlineData("<b> </b>")]
    [InlineData("<span> </span> ")]
    [InlineData("<i> ")]
    [InlineData("<a href=x> </a>")]
    [InlineData("<li> <b> </b> ")]
    [InlineData(" <!--c--> <em></em>")]
    public void LongRunsOfEdgeSpacesParseInLinearTime(string unit)
    {
        var html = "<p>" + string.Concat(Enumerable.Repeat(unit, 60_000)) + "x</p>";
        var watch = Stopwatch.StartNew();
        var document = HtmlParser.Parse(html);
        _ = NkkinParser.Sanitization.HtmlSanitizer.SanitizeHtml(html);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
        Assert.Contains("x", document.Body!.TextContent);
    }

    [Theory]
    // The spaces between inline content stay (one each), the ones at the block edges go.
    [InlineData("<p><b> </b><b> </b>x <b> </b></p>", "<p><b></b><b> </b>x<b></b></p>")]
    [InlineData("<p>a<b> </b><b> </b>b</p>", "<p>a<b> </b><b></b>b</p>")]
    [InlineData("<p><i> <i> <i> x</i></i></i></p>", "<p><i><i><i>x</i></i></i></p>")]
    [InlineData("<p>a <i> <i> b</i></i></p>", "<p>a <i><i>b</i></i></p>")]
    [InlineData("<p><span></span> y</p>", "<p><span></span> y</p>")]
    [InlineData("<p><b> </b> y</p>", "<p><b></b> y</p>")]
    [InlineData("<p>x<!--c--> <!--d--> y</p>", "<p>x<!--c--><!--d--> y</p>")]
    [InlineData("<div>a <div> b </div> c </div>", "<div>a<div>b</div>c</div>")]
    [InlineData("<p>a <img src=i> b</p>", "<p>a <img src=\"i\"> b</p>")]
    [InlineData("<p>a <br> b</p>", "<p>a<br>b</p>")]
    public void EdgeSpacesAreTrimmedAsBefore(string html, string expected)
    {
        Assert.Equal(expected, Body(html));
    }

    [Theory]
    [InlineData("input[type=checkbox]", "<input type=Checkbox>", true)]
    [InlineData("input[type='CHECKBOX']", "<input type=checkbox>", true)]
    [InlineData("[lang|=en]", "<p lang=EN-gb>", true)]
    [InlineData("[dir=rtl]", "<p dir=RTL>", true)]
    [InlineData("a[rel~=nofollow]", "<a rel='NoFollow external'>", true)]
    [InlineData("form[method^=po]", "<form method=POST>", true)]
    [InlineData("input[type=checkbox s]", "<input type=Checkbox>", false)]
    [InlineData("input[type=checkbox i]", "<input type=Checkbox>", true)]
    // Attributes outside HTML's list keep a case-sensitive comparison.
    [InlineData("[title=hello]", "<p title=Hello>", false)]
    [InlineData("[href$='.PDF']", "<a href=a.pdf>", false)]
    [InlineData("[data-kind=x]", "<p data-kind=X>", false)]
    public void HtmlCaseInsensitiveAttributeValues(string selector, string html, bool matches)
    {
        var document = HtmlParser.Parse("<!DOCTYPE html><body>" + html);
        var element = document.Body!.FirstChild as Element ?? throw new InvalidOperationException();
        Assert.Equal(matches, document.QuerySelectorAll(selector).Contains(element));
        Assert.Equal(matches, element.Matches(selector));
        Assert.Equal(matches, document.QuerySelectorAll(selector, new DocumentIndex(document)).Contains(element));
    }

    [Fact]
    public void CaseInsensitiveAttributeValuesApplyToHtmlElementsOnly()
    {
        var document = HtmlParser.Parse("<!DOCTYPE html><body><svg><style type=TEXT/css></style></svg><style type=TEXT/css></style>");
        var matches = document.QuerySelectorAll("[type='text/css']");
        Assert.Single(matches);
        Assert.Equal(ElementNamespace.Html, matches[0].Namespace);
    }

    [Fact]
    public void IndexedSelectorListsAreInDocumentOrderWithoutDuplicates()
    {
        var html = "<!DOCTYPE html><body>" + string.Concat(Enumerable.Range(0, 400).Select(i =>
            $"<div id=d{i} class='{(i % 3 == 0 ? "a" : "")} {(i % 5 == 0 ? "b" : "")}'><span class=c>{i}</span><p>{i}</p></div>"));
        var document = HtmlParser.Parse(html);
        var index = new DocumentIndex(document);
        foreach (var selector in new[] { ".a, .b", ".b, .a", "#d7, .b, #d3", ".a span, .b > p", "*, .a", "[id], .a", ".missing, .b", "#d10, #d10" })
        {
            var expected = document.QuerySelectorAll(selector);
            var indexed = document.QuerySelectorAll(selector, index);
            Assert.True(expected.SequenceEqual(indexed), selector);
            Assert.Equal(expected.Length, indexed.Distinct().Count());
            Assert.Same(expected.FirstOrDefault(), document.QuerySelector(selector, index));
        }
    }

    [Fact]
    public void XPathDocumentOrderStaysLinearOnDeepTrees()
    {
        // Sorting a large result set walked from every node up to its root: quadratic on a deep page
        // (1.1 s for 8,000 nested tables).
        const int depth = 20_000;
        var document = HtmlParser.Parse(string.Concat(Enumerable.Repeat("<table><tr><td>", depth)) + "x");
        var watch = Stopwatch.StartNew();
        var last = document.SelectNodes("//*[last()]");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
        // html is the last child of the document, body of html; then every table, tbody, tr and td.
        Assert.Equal(2 + depth * 4, last.Length);
        Assert.Equal("html", ((Element)last[0]).TagName);
    }

    [Fact]
    public void XPathUnionKeepsNodesFromSeveralTrees()
    {
        var document = HtmlParser.Parse("<p>1</p><p>2</p>");
        var detached = new Element { TagName = "div" };
        var others = new List<Element>();
        for (int i = 0; i < 40; i++) { var p = new Element { TagName = "p" }; detached.AppendChild(p); others.Add(p); }
        var union = NkkinParser.XPath.XPathExpression.Compile("$others | //p | $others")
            .SelectNodes(document, new Dictionary<string, object?> { ["others"] = others.AsEnumerable().Reverse().Cast<Node>() });
        Assert.Equal(42, union.Length);
        var fromDetached = union.Where(n => n.Parent == detached).ToList();
        Assert.Equal(others.Cast<Node>(), fromDetached);
        Assert.Equal(document.QuerySelectorAll("p").Cast<Node>(), union.Where(n => n.Parent != detached));
    }
}
