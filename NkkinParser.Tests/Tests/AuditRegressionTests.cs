using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Xunit;

namespace NkkinParser.Tests;

/// <summary>Regression tests for defects found during the 2026 audit.</summary>
public class AuditRegressionTests
{
    private static Document Parse(string html)
    {
        using var parser = new HtmlParser(html);
        return parser.Parse();
    }

    // Runs on a worker so a regression to an infinite loop fails the test instead of hanging the run.
    private static T WithTimeout<T>(Func<T> work, int seconds = 10)
    {
        var task = Task.Factory.StartNew(work, TaskCreationOptions.LongRunning);
        Assert.True(task.Wait(TimeSpan.FromSeconds(seconds)), "operation did not finish (possible infinite loop)");
        return task.Result;
    }

    [Fact]
    public void Interner_ManyDistinctNames_DoesNotHang()
    {
        var sb = new StringBuilder("<div");
        for (int i = 0; i < 6000; i++) sb.Append(" a").Append(i).Append("=1");
        sb.Append("></div>");

        var count = WithTimeout(() => Parse(sb.ToString()).QuerySelector("div")!.Attributes.Count);
        Assert.Equal(6000, count);
    }

    [Fact]
    public void Attributes_LargeValues_AreNotCorrupted()
    {
        string a = new('x', 1500), b = new('y', 1500);
        var doc = Parse($"<a href=\"{a}\" title=\"t\" data-x=\"{b}\">z</a>");
        var el = doc.QuerySelector("a")!;

        Assert.Equal(a, el.Attributes.Get("href"));
        Assert.Equal("t", el.Attributes.Get("title"));
        Assert.Equal(b, el.Attributes.Get("data-x"));
    }

    [Fact]
    public void Text_WithAmpersand_Terminates()
    {
        var text = WithTimeout(() => Parse("<p>a &amp; b AT&T</p>").QuerySelector("p")!.TextContent);
        Assert.Equal("a & b AT&T", text);
    }

    [Fact]
    public void Text_WithStrayLessThan_IsKeptAsText()
    {
        var doc = Parse("<p>1 < 2 and 3 > 2</p><p>next</p>");
        var ps = doc.QuerySelectorAll("p");

        Assert.Equal(2, ps.Length);
        Assert.Equal("1 < 2 and 3 > 2", ps[0].TextContent);
        Assert.Equal("next", ps[1].TextContent);
    }

    [Fact]
    public void Attribute_BeforeSelfClosingSlash_HasCleanName()
    {
        var input = Parse("<input disabled/>").QuerySelector("input")!;
        Assert.True(input.Attributes.Contains("disabled"));
    }

    [Fact]
    public void DuplicateAttributes_FirstWins()
    {
        var a = Parse("<a id=one id=two>x</a>").QuerySelector("a")!;
        Assert.Equal(1, a.Attributes.Count);
        Assert.Equal("one", a.Attributes.Get("id"));
    }

    [Fact]
    public void UppercaseTags_AreNormalizedAndClosed()
    {
        var doc = Parse("<DIV><P>x</P></DIV><BR><span>y</span>");
        var div = doc.QuerySelector("div")!;

        Assert.Equal("div", div.TagName);
        Assert.Equal("x", div.TextContent);
        // <BR> is void, so span must be a sibling of br rather than nested inside it.
        Assert.Null(doc.QuerySelector("br span"));
        Assert.NotNull(doc.QuerySelector("span"));
    }

    [Fact]
    public void Serialize_EscapesTextButNotScript()
    {
        var doc = Parse("<p>a &lt;b&gt; &amp; c</p><script>if (a<b && c>d) {}</script>");

        Assert.Equal("a &lt;b&gt; &amp; c", doc.QuerySelector("p")!.InnerHtml);
        Assert.Equal("if (a<b && c>d) {}", doc.QuerySelector("script")!.InnerHtml);
    }

    [Fact]
    public void Serialize_Doctype_RoundTrips()
    {
        var html = HtmlSerializer.Serialize(Parse("<!DOCTYPE html><p>x</p>"));
        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.DoesNotContain("<!DOCTYPE <", html);
    }

    [Fact]
    public void ElementQuery_ExcludesTheScopeElementItself()
    {
        var doc = Parse("<div id=a><div class=x></div></div>");
        var outer = doc.QuerySelector("#a")!;

        var found = outer.QuerySelectorAll("div");
        Assert.Single(found);
        Assert.Equal("x", found[0].Attributes.Get("class"));
        Assert.Null(outer.QuerySelector("#a"));
    }

    [Fact]
    public void Index_LookupsMatchNonIndexedResults()
    {
        using var parser = new HtmlParser("<DIV class=Foo id=k></DIV><div class=foo id=k></div>");
        var doc = parser.Parse();
        var index = new NkkinParser.Indexing.DocumentIndex(doc, parser.Arena);

        foreach (var sel in new[] { "div", "DIV", ".foo", ".Foo", "#k", "div#k" })
            Assert.Equal(doc.QuerySelectorAll(sel).Length, doc.QuerySelectorAll(sel, index).Length);
    }

    [Fact]
    public void SelectorCache_StaysBounded()
    {
        var cache = new NkkinParser.Selectors.SelectorCache(16);
        for (int i = 0; i < 500; i++) cache.GetOrAdd($"div.c{i}");
        Assert.True(cache.Count <= 16);
    }

    [Fact]
    public void DeepNesting_TextContentAndQueries_DoNotOverflowStack()
    {
        const int depth = 100_000;
        var sb = new StringBuilder();
        for (int i = 0; i < depth; i++) sb.Append("<div>");
        sb.Append("leaf");

        var doc = WithTimeout(() => Parse(sb.ToString()));
        Assert.Equal("leaf", doc.DocumentElement!.TextContent);
        Assert.NotEmpty(doc.QuerySelectorAll("div"));
        Assert.NotEmpty(doc.DocumentElement.OuterHtml);
    }

    [Fact]
    public void Encoding_Windows1252_DecodesSmartQuotes()
    {
        byte[] html = [.. "<meta charset=windows-1252><p>"u8.ToArray(), 0x93, (byte)'a', 0x94, .. "</p>"u8.ToArray()];
        Assert.Equal("“a”", HtmlParser.Parse(html).QuerySelector("p")!.TextContent);
    }

    [Fact]
    public void NestedLists_KeepTheirStructure()
    {
        var doc = Parse("<ul><li>a<ul><li>b</li><li>c</li></ul></li><li>d</li></ul>");
        Assert.Equal(2, doc.QuerySelectorAll("ul > li").Count(e => e.Parent!.Parent is Element { TagName: "body" }));
        Assert.Equal(2, doc.QuerySelectorAll("li li").Length);
        Assert.Equal(4, doc.QuerySelectorAll("li").Length);
    }

    [Fact]
    public void Paragraph_StartTag_DoesNotCloseParagraphBeyondScopeBoundary()
    {
        // <button> is a scope boundary, so the inner <p> must not close the outer one.
        var doc = Parse("<p>a<button><p>b</button></p>");
        Assert.NotNull(doc.QuerySelector("p button p"));
    }

    [Fact]
    public void Comments_RoundTripWithoutDoubledDelimiters()
    {
        var doc = Parse("<div><!--x--><!----><!-->y</div>");
        Assert.Equal("<div><!--x--><!----><!---->y</div>", doc.QuerySelector("div")!.OuterHtml);
    }

    [Fact]
    public void ContentAfterClosingHtml_IsNotLost()
    {
        var doc = Parse("<html><body><p>a</p></body></html><p id=late>b</p>");
        Assert.NotNull(doc.QuerySelector("#late"));
    }

    [Fact]
    public void RepeatedHtmlTag_MergesAttributesInsteadOfWipingThem()
    {
        var doc = Parse("<html lang=en><html class=x><body></body>");
        var html = doc.DocumentElement!;
        Assert.Equal("en", html.Attributes.Get("lang"));
        Assert.Equal("x", html.Attributes.Get("class"));
    }

    [Fact]
    public void Parse_CalledTwice_DoesNotDuplicateContent()
    {
        using var parser = new HtmlParser("<p>x</p>");
        var first = parser.Parse();
        var second = parser.Parse();
        Assert.Same(first, second);
        Assert.Single(second.QuerySelectorAll("p"));
    }

    [Theory]
    [InlineData("div:not(.a, .b)", 1)]
    [InlineData("li:only-child", 1)]
    [InlineData("p:empty", 1)]
    [InlineData(":root", 1)]
    [InlineData("a:hover", 0)]
    public void PseudoClasses_Behave(string selector, int expected)
    {
        var doc = Parse("<div class=a></div><div class=b></div><div class=c></div><ul><li>only</ul><p></p><a href=x>l</a>");
        Assert.Equal(expected, doc.QuerySelectorAll(selector).Length);
    }

    [Fact]
    public void ScriptEndTag_WithSlashOrUppercase_Terminates()
    {
        var doc = Parse("<script>var a = '</b>';</SCRIPT/><p id=after>x</p>");
        Assert.Equal("var a = '</b>';", doc.QuerySelector("script")!.TextContent);
        Assert.NotNull(doc.QuerySelector("#after"));
    }

    [Fact]
    public void QuerySelector_FirstMatch_EqualsFirstOfAll()
    {
        var doc = Parse("<div><p class=k>1</p><p class=k>2</p></div>");
        Assert.Same(doc.QuerySelectorAll("p.k")[0], doc.QuerySelector("p.k"));
        Assert.Same(doc.QuerySelectorAll("span, p.k")[0], doc.QuerySelector("span, p.k"));
    }

    [Fact]
    public async Task ParseAsync_HonoursCancellation()
    {
        using var cts = new CancellationTokenSource();
        var stream = new MemoryStream(Encoding.UTF8.GetBytes("<div><p>a</p><p>b</p></div>"));
        int seen = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in HtmlParser.ParseAsync(stream, cts.Token))
            {
                if (++seen == 2) cts.Cancel();
            }
        });
    }
}
