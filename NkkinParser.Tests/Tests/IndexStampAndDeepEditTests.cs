using System.Diagnostics;
using NkkinParser.Indexing;
using Xunit;

namespace NkkinParser.Tests;

// Follow-up to the index-invalidation change: edits find the document (an O(depth) walk) only when
// a live index snapshot can list the edited element, and the article cleaner no longer walks every
// ancestor per removed block. These tests pin the cases the shortcut must still catch, the cases
// that must stay linear on deep trees, and CSS escapes in attribute selectors.
public sealed class IndexStampAndDeepEditTests
{
    [Fact]
    public void IndexSeesEditsToAnElementInsertedAfterTheSnapshot()
    {
        var document = HtmlParser.Parse("<main><p class=a>x</p></main>");
        var index = new DocumentIndex(document);
        Assert.Single(index.GetByClass("a"));

        var fresh = new Element { TagName = "section" };
        document.QuerySelector("main")!.AppendChild(fresh);
        // The new element was never listed by a snapshot; its edit must still be seen.
        fresh.Id = "fresh";
        fresh.ClassName = "a";
        Assert.Same(fresh, document.QuerySelector("#fresh", index));
        Assert.Equal(2, index.GetByClass("a").Length);

        // Now it is listed: a further edit has to invalidate again.
        fresh.Id = "renamed";
        Assert.Null(document.QuerySelector("#fresh", index));
        Assert.Same(fresh, document.QuerySelector("#renamed", index));
    }

    [Fact]
    public void IndexSeesEditsAfterWrapAndInnerHtml()
    {
        var document = HtmlParser.Parse("<main><p id=p>x</p><div id=host></div></main>");
        var index = new DocumentIndex(document);
        var p = document.QuerySelector("#p", index)!;

        var wrapper = p.Wrap(new Element { TagName = "section" });
        wrapper.ClassName = "wrap";
        Assert.Equal(new[] { wrapper }, index.GetByClass("wrap"));
        Assert.Same(p, document.QuerySelector("section.wrap > #p", index));

        var host = document.QuerySelector("#host", index)!;
        host.InnerHtml = "<b class=inner>1</b><i>2</i>";
        var italic = host.QuerySelector("i")!;
        italic.ClassName = "inner";
        Assert.Equal(2, index.GetByClass("inner").Length);
        Assert.Equal(2, document.QuerySelectorAll(".inner", index).Length);
    }

    [Fact]
    public void IndexDropsAnElementRemovedBeforeAnyQuery()
    {
        var document = HtmlParser.Parse("<main><p>x</p></main>");
        var index = new DocumentIndex(document);
        var main = document.QuerySelector("main", index)!;

        var transient = new Element { TagName = "aside" };
        main.AppendChild(transient);
        transient.Id = "gone";
        transient.Remove();
        Assert.Null(document.QuerySelector("#gone", index));
        Assert.Empty(index.GetByTag("aside"));

        // Removing text leaves element lookups alone.
        main.QuerySelector("p")!.FirstChild!.Remove();
        Assert.Single(index.GetByTag("p"));
    }

    [Fact]
    public void TwoIndexesOnOneDocumentBothSeeEveryEdit()
    {
        var document = HtmlParser.Parse("<main><p id=a class=x>1</p><p id=b>2</p></main>");
        var first = new DocumentIndex(document);
        var second = new DocumentIndex(document);
        var a = document.QuerySelector("#a")!;
        var b = document.QuerySelector("#b")!;

        a.ClassName = "y";
        Assert.Empty(first.GetByClass("x"));
        Assert.Empty(second.GetByClass("x"));

        b.ClassName = "y";
        Assert.Equal(new[] { a, b }, second.GetByClass("y"));
        Assert.Equal(new[] { a, b }, first.GetByClass("y"));

        b.Remove();
        Assert.Equal(new[] { a }, first.GetByClass("y"));
        Assert.Equal(new[] { a }, second.GetByClass("y"));
    }

    [Fact]
    public void ElementMovedBetweenIndexedDocumentsUpdatesBoth()
    {
        var source = HtmlParser.Parse("<main><p id=moving class=m>x</p></main>");
        var target = HtmlParser.Parse("<main><div id=dest></div></main>");
        var sourceIndex = new DocumentIndex(source);
        var targetIndex = new DocumentIndex(target);
        var moving = source.QuerySelector("#moving", sourceIndex)!;
        var dest = target.QuerySelector("#dest", targetIndex)!;

        dest.AppendChild(moving);
        moving.ClassName = "moved";
        Assert.Null(source.QuerySelector("#moving", sourceIndex));
        Assert.Empty(sourceIndex.GetByClass("moved"));
        Assert.Same(moving, target.QuerySelector("#dest > .moved", targetIndex));
    }

    [Fact]
    public void PooledElementsComeBackWithoutAnIndexStamp()
    {
        using (var parser = new HtmlParser("<div class=a><p>1</p><p>2</p></div>", enableNodePooling: true))
        {
            var document = parser.Parse();
            _ = new DocumentIndex(document);
            Assert.All(document.QuerySelectorAll("*"), e => Assert.True(e.IsIndexed));
        }

        using var next = new HtmlParser("<section><span>3</span></section>", enableNodePooling: true);
        var reused = next.Parse();
        Assert.All(reused.QuerySelectorAll("*"), e => Assert.Null(e.IndexStamp));
    }

    [Fact]
    public void AttributeEditsOnDeepTreesStayLinear()
    {
        // Each edit used to walk to the document root: quadratic, about a minute at this depth.
        const int depth = 60_000;
        var document = HtmlParser.Parse(string.Concat(Enumerable.Repeat("<div class=c id=i>", depth)) + "x");
        var divs = document.QuerySelectorAll("div");
        var watch = Stopwatch.StartNew();
        foreach (var div in divs) div.Attributes.Remove("class");

        var index = new DocumentIndex(document);
        foreach (var div in document.QuerySelectorAll("div", index))
        {
            div.Attributes.Remove("id");
            div.ClassName = "z";
        }
        Assert.Equal(depth, document.QuerySelectorAll(".z", index).Length);
        Assert.Empty(document.QuerySelectorAll("#i", index));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"took {watch.Elapsed}");
    }

    [Fact]
    public void ArticleOnDeepPageWithoutParagraphsStaysLinear()
    {
        // No paragraph to anchor on: every nested div is judged and removed in turn. Subtracting each
        // removed block from all its ancestors made this quadratic (minutes at this depth).
        const int depth = 50_000;
        var html = "<title>Deep</title>" + string.Concat(Enumerable.Repeat("<div class=c>", depth)) + "x";
        var watch = Stopwatch.StartNew();
        _ = HtmlParser.Parse(html).ExtractArticle();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"took {watch.Elapsed}");
    }

    [Fact]
    public void ArticleKeepsAnImageGroupInsideAFigure()
    {
        const string text = "The river had risen overnight, and by morning the lower fields were under water. Farmers gathered at the bridge, " +
            "comparing notes on the levels, the forecast and the long history of floods in the valley, one after another, all morning.";
        var html = "<body><div id=story><p>" + text + "</p><p>" + text + "</p><figure><div class=gallery><img src=a.png><img src=b.png></div></figure>" +
            "<div class=pics><img src=m.png><img src=n.png></div>" +
            "<p>" + text + "</p></div></body>";
        var article = HtmlParser.Parse(html).ExtractArticle();
        Assert.NotNull(article);
        Assert.Contains("a.png", article!.Html);
        // The same two-image block outside a figure, with no paragraph of its own, is clutter.
        Assert.DoesNotContain("m.png", article.Html);
    }

    [Theory]
    [InlineData("[xlink\\:href]", 1)]
    [InlineData("a[xlink\\:href=q]", 1)]
    [InlineData("[data-x\\:y]", 1)]
    [InlineData("[\\64 ata-x\\:y]", 1)]
    [InlineData("[data-v=a\\:b]", 1)]
    [InlineData("[data-v=a\\3a b]", 1)]
    [InlineData("[data-v=a\\:c]", 0)]
    public void AttributeSelectorsResolveCssEscapes(string selector, int expected)
    {
        var document = HtmlParser.Parse("<div data-x:y=1 data-v=a:b></div><svg><a xlink:href=q></a></svg>");
        Assert.Equal(expected, document.QuerySelectorAll(selector).Length);
        Assert.Equal(expected, document.QuerySelectorAll(selector, new DocumentIndex(document)).Length);
    }

    [Fact]
    public void PositionalSelectorsAgreeWithMatchesOnShortAndWideSiblingLists()
    {
        // Short lists are counted directly; past 32 siblings a query-local cursor takes over. Both
        // must agree with the per-element Matches path, which never uses a cursor.
        var random = new Random(25);
        string[] selectors =
        {
            "li:nth-child(2n+1)", "li:nth-last-child(3n) a", "span:nth-of-type(odd)", "b:nth-last-of-type(2)",
            "li:nth-child(5) span:nth-child(2)", "ul:nth-child(2) > li:nth-last-child(odd)",
            "li:has(> span:nth-of-type(2))", ":is(li, span):nth-child(even) + b",
        };
        for (int round = 0; round < 40; round++)
        {
            var sb = new System.Text.StringBuilder("<body>");
            int lists = random.Next(1, 4);
            for (int l = 0; l < lists; l++)
            {
                sb.Append("<ul>");
                int items = random.Next(1, 90);
                for (int i = 0; i < items; i++)
                {
                    sb.Append("<li>");
                    int inner = random.Next(0, 40);
                    for (int k = 0; k < inner; k++) sb.Append(random.Next(3) switch { 0 => "<span>s</span>", 1 => "<b>b</b>", _ => "<a>a</a>" });
                    sb.Append("</li>");
                    if (random.Next(5) == 0) sb.Append("<b>x</b>");
                }
                sb.Append("</ul>");
            }
            var document = HtmlParser.Parse(sb.ToString());
            var all = document.QuerySelectorAll("*");
            foreach (var selector in selectors)
            {
                var expected = all.Where(e => e.Matches(selector)).ToArray();
                Assert.Equal(expected, document.QuerySelectorAll(selector));
                Assert.Equal(expected, document.QuerySelectorAll(selector, new DocumentIndex(document)));
            }
        }
    }
}
