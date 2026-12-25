using NkkinParser.Indexing;
using NkkinParser.Sanitization;
using NkkinParser.Selectors;
using Xunit;

namespace NkkinParser.Tests;

public sealed class IndexAndOrdinalRegressionTests
{
    [Fact]
    public void IndexRemainsAccurateAfterDirectAndConvenienceAttributeChanges()
    {
        var document = HtmlParser.Parse("<main><p id=old class=old>Text</p><span></span></main>");
        var index = new DocumentIndex(document);
        var p = document.QuerySelector("p")!;
        var span = document.QuerySelector("span")!;

        Assert.Null(document.QuerySelector("#new", index));
        p.Id = "new";
        p.Attributes.Set("CLASS", "new");
        span.Attributes.Add("id", "span-id");
        span.Attributes.Add("class", "new");
        Assert.Same(p, document.QuerySelector("#new", index));
        Assert.Same(span, document.QuerySelector("#span-id", index));
        Assert.False(index.TryGetById("old", out _));
        Assert.True(index.TryGetById("new", out var current));
        Assert.Same(p, current);
        Assert.Equal(new[] { p, span }, index.GetByClass("new"));
        Assert.Empty(index.GetByClass("old"));

        p.Attributes.Remove("id");
        span.Attributes.Clear();
        Assert.Empty(document.QuerySelectorAll("#new, #span-id", index));
        Assert.Equal(new[] { p }, index.GetByClass("new"));
    }

    [Fact]
    public void IndexUpdatesOnReorderDetachMoveReplaceAndTemplateRename()
    {
        var document = HtmlParser.Parse("<main><div id=first class=item></div><p id=second class=item></p><template><i id=hidden></i></template></main>");
        var destination = HtmlParser.Parse("<main></main>");
        var index = new DocumentIndex(document);
        var otherIndex = new DocumentIndex(destination);
        var main = document.QuerySelector("main")!;
        var first = document.QuerySelector("#first")!;
        var second = document.QuerySelector("#second")!;

        main.Prepend(second);
        Assert.Equal(new[] { second, first }, document.QuerySelectorAll(".item", index));
        Assert.Equal(new[] { second, first }, index.GetByClass("item"));
        Assert.Same(second, document.QuerySelector("#first, #second", index));

        destination.QuerySelector("main")!.AppendChild(first);
        Assert.Null(document.QuerySelector("#first", index));
        Assert.Same(first, destination.QuerySelector("#first", otherIndex));

        second.Remove();
        Assert.Empty(index.GetByClass("item"));
        var template = document.QuerySelector("template")!;
        template.TagName = "section";
        Assert.Empty(index.GetByTag("template"));
        Assert.Equal(new[] { template }, index.GetByTag("section"));
        Assert.NotNull(document.QuerySelector("#hidden", index));

        // An empty root element's InnerHtml setter appends via an unchecked parser fast path.
        first.InnerHtml = "<b id=added></b>";
        Assert.NotNull(destination.QuerySelector("#added", otherIndex));
        first.SetTextContent("replacement");
        Assert.Null(destination.QuerySelector("#added", otherIndex));
    }

    [Fact]
    public void SanitizingAnExistingTreeInvalidatesIndexes()
    {
        var document = HtmlParser.Parse("<main><p id=visible>ok</p><script id=hidden>alert(1)</script></main>");
        var index = new DocumentIndex(document);
        Assert.NotNull(document.QuerySelector("#hidden", index));
        new HtmlSanitizer().SanitizeChildren(document.Body!);
        Assert.Null(document.QuerySelector("#hidden", index));
        Assert.False(index.TryGetById("hidden", out _));
    }

    [Theory]
    [InlineData("li:nth-child(2n)")]
    [InlineData("li:nth-last-child(2n+1)")]
    [InlineData("*:nth-of-type(2n)")]
    [InlineData("*:nth-last-of-type(2n)")]
    [InlineData("li:nth-child(3n+1), span:nth-last-of-type(2n+1)")]
    [InlineData("li:is(:nth-last-child(3n), :nth-of-type(2n)) > b")]
    [InlineData("ul:has(> li:nth-last-child(3)) li:nth-child(2n)")]
    [InlineData("li:nth-child(2n) + li:nth-last-of-type(3n+1)")]
    [InlineData("li:nth-child(2n of :nth-of-type(n))")]
    public void QueryPositionCursorAgreesWithIndependentSingleElementMatching(string selector)
    {
        string children = string.Concat(Enumerable.Range(0, 40).Select(i =>
            i % 3 == 0 ? "<span></span><!--c-->" : "<li><b></b>text</li>"));
        var document = HtmlParser.Parse("<main><ul>" + children + "</ul><ul>" + children + "</ul></main>");
        var index = new DocumentIndex(document);
        var compiled = new CompiledSelector(selector);
        var expected = document.GetElementsByTagName("*").Where(compiled.Matches).ToArray();
        Assert.Equal(expected, document.QuerySelectorAll(compiled).ToArray());
        Assert.Equal(expected, document.QuerySelectorAll(compiled, index).ToArray());
        Assert.Same(expected.FirstOrDefault(), document.QuerySelector(compiled));
        Assert.Same(expected.FirstOrDefault(), document.QuerySelector(compiled, index));

        // The compiled instance is reused after mutation and concurrent independent reads.
        document.QuerySelector("ul")!.Prepend(document.CreateElement("li"));
        expected = document.GetElementsByTagName("*").Where(compiled.Matches).ToArray();
        Parallel.For(0, 4, _ => Assert.Equal(expected, document.QuerySelectorAll(compiled, index).ToArray()));
    }

    [Theory]
    [InlineData("div#")]
    [InlineData("div.")]
    [InlineData("div*")]
    [InlineData("div?")]
    [InlineData("div[a=]")]
    [InlineData("div[a='x' trailing]")]
    [InlineData("div[a^x]")]
    [InlineData("div, span?")]
    public void MalformedSelectorsDoNotMatchValidPrefixes(string selector)
    {
        var document = HtmlParser.Parse("<div a='x'></div><span></span><div a=''></div>");
        Assert.Empty(document.QuerySelectorAll(selector));
        Assert.Empty(document.QuerySelectorAll(selector, new DocumentIndex(document)));
    }

    [Fact]
    public void ExplicitCaseSensitiveAndNotEqualsAttributeOperatorsStillWork()
    {
        var document = HtmlParser.Parse("<div data-x=A></div><div data-x=a></div><div data-x=b></div>");
        Assert.Single(document.QuerySelectorAll("[data-x='a' s]"));
        Assert.Equal(2, document.QuerySelectorAll("[data-x='a' i]").Length);
        Assert.Equal(2, document.QuerySelectorAll("[data-x!='a']").Length);
    }

    public sealed class CallerObject
    {
        public int Value { get; set; }
    }

    [Fact]
    public void ArbitraryManagedObjectsAreNotSharedByDomNodePool()
    {
        CallerObject previous;
        using (var first = new ArenaAllocator(enablePooling: true))
        {
            previous = first.AllocateManaged<CallerObject>();
            previous.Value = 42;
        }
        using var second = new ArenaAllocator(enablePooling: true);
        var next = second.AllocateManaged<CallerObject>();
        Assert.NotSame(previous, next);
        Assert.Equal(0, next.Value);
    }
}
