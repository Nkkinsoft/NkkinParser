using System.Collections.Immutable;
using System.Linq;
using Xunit;

namespace NkkinParser.Tests;

public class SelectorAdvancedTests
{
    [Fact]
    public void MultiPartSelector_Descendant_Works()
    {
        var html = "<div><p><span>Match</span></p></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("div span");
        Assert.Single(results);
        Assert.Equal("span", results[0].TagName);
    }

    [Fact]
    public void MultiPartSelector_Child_Works()
    {
        var html = "<div><p><span>Match</span></p><span>No Match</span></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("div > span");
        Assert.Single(results);
        Assert.Equal("No Match", results[0].TextContent.Trim());
    }

    [Fact]
    public void SiblingSelector_Adjacent_Works()
    {
        var html = "<div><h1>Title</h1><p>First</p><p>Second</p></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("h1 + p");
        Assert.Single(results);
        Assert.Equal("First", results[0].TextContent.Trim());
    }

    [Fact]
    public void SiblingSelector_Adjacent_DoesNotSkipElements()
    {
        var html = "<div><h1>Title</h1><span>Intervening</span><p>Not adjacent</p></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        Assert.Empty(doc.QuerySelectorAll("h1 + p"));
    }

    [Fact]
    public void SiblingSelector_Subsequent_Works()
    {
        var html = "<div><h1>Title</h1><p>First</p><span>Other</span><p>Second</p></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("h1 ~ p");
        Assert.Equal(2, results.Length);
        Assert.Equal("First", results[0].TextContent.Trim());
        Assert.Equal("Second", results[1].TextContent.Trim());
    }

    [Fact]
    public void AttributeSelector_Exists_Works()
    {
        var html = "<div data-test></div><div data-other='val'></div><div></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("[data-test]");
        Assert.Single(results);
    }

    [Fact]
    public void AttributeSelector_Equals_Works()
    {
        var html = "<div class='btn primary'></div><div class='btn secondary'></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("[class='btn primary']");
        Assert.Single(results);
    }

    [Fact]
    public void AttributeSelector_StartsWith_Works()
    {
        var html = "<a href='https://google.com'></a><a href='http://bing.com'></a>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("a[href^='https']");
        Assert.Single(results);
    }

    [Fact]
    public void AttributeSelector_Contains_Works()
    {
        var html = "<div data-status='active-user'></div><div data-status='inactive-user'></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("[data-status*='active']");
        Assert.Equal(2, results.Length);
    }

    [Fact]
    public void AttributeSelector_Includes_MatchesWholeWhitespaceSeparatedWords()
    {
        var html = "<div data-tags='alpha beta'></div><div data-tags='alphabet'></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("[data-tags~='alpha']");

        Assert.Single(results);
        Assert.Equal("alpha beta", results[0].Attributes.Get("data-tags"));
    }

    [Fact]
    public void AttributeValueSelector_DoesNotMatchMissingAttribute()
    {
        var html = "<div></div><div data-empty=''></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        Assert.Single(doc.QuerySelectorAll("[data-empty='']"));
    }

    [Fact]
    public void ComplexSelector_Works()
    {
        var html = "<div id='main'><ul><li class='item' data-id='1'>One</li><li class='item' data-id='2'>Two</li></ul></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("#main ul li.item[data-id='2']");
        Assert.Single(results);
        Assert.Equal("Two", results[0].TextContent.Trim());
    }

    [Theory]
    [InlineData("div >", 0)]
    [InlineData("div +", 0)]
    [InlineData("div > > p", 0)]
    [InlineData("div, p >", 0)]
    [InlineData("div,,p", 0)]
    [InlineData("[data-x='open]", 0)]
    [InlineData("div)", 0)]
    public void InvalidSelectors_DoNotMatchValidPrefixes(string selector, int expectedCount)
    {
        var document = HtmlParser.Parse("<div><p></p></div><section></section>");
        Assert.Equal(expectedCount, document.QuerySelectorAll(selector).Length);
    }

    [Fact]
    public void SelectorCommaInsideQuotedAttributeValue_IsNotAListSeparator()
    {
        var document = HtmlParser.Parse("<div data-value='a\",b'></div><div data-value='a'></div>");
        Assert.Single(document.QuerySelectorAll("[data-value='a\",b']"));
    }

    [Fact]
    public void AttributeSelector_DashMatch_Works()
    {
        var html = "<div lang='en'></div><div lang='en-US'></div><div lang='fr'></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("[lang|='en']");
        Assert.Equal(2, results.Length);
    }

    [Fact]
    public void ClassSelector_MatchesAcrossNonSpaceWhitespace()
    {
        var html = "<div class='a\tb\nc'></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll(".b");
        Assert.Single(results);
    }

    [Fact]
    public void ElementQuerySelectorAll_IsScopedToSubtree()
    {
        var html = "<div id='a'><p class='x'>1</p><p class='x'>2</p></div><div id='b'><p class='x'>3</p></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var a = doc.QuerySelector("#a")!;
        var results = a.QuerySelectorAll(".x");

        Assert.Equal(2, results.Length);
        Assert.Equal(new[] { "1", "2" }, results.Select(e => e.TextContent.Trim()).ToArray());
    }
}
