using System.Collections.Immutable;
using System.Linq;
using Xunit;

namespace NkkinParser.Tests;

public class SelectorPseudoTests
{
    [Fact]
    public void Pseudo_FirstChild_Works()
    {
        var html = "<ul><li>1</li><li>2</li></ul>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("li:first-child");
        Assert.Single(results);
        Assert.Equal("1", results[0].TextContent.Trim());
    }

    [Fact]
    public void Pseudo_LastChild_Works()
    {
        var html = "<ul><li>1</li><li>2</li></ul>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("li:last-child");
        Assert.Single(results);
        Assert.Equal("2", results[0].TextContent.Trim());
    }

    [Fact]
    public void Pseudo_NthChild_Works()
    {
        var html = "<ul><li>1</li><li>2</li><li>3</li></ul>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("li:nth-child(2)");
        Assert.Single(results);
        Assert.Equal("2", results[0].TextContent.Trim());
    }

    [Fact]
    public void Pseudo_Not_Works()
    {
        var html = "<div><p class='skip'>Skip</p><p>Match</p></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("p:not(.skip)");
        Assert.Single(results);
        Assert.Equal("Match", results[0].TextContent.Trim());
    }

    [Fact]
    public void Pseudo_Combined_Works()
    {
        var html = "<ul><li class='x'>1</li><li>2</li><li class='x'>3</li></ul>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("li.x:not(:first-child)");
        Assert.Single(results);
        Assert.Equal("3", results[0].TextContent.Trim());
    }

    [Fact]
    public void Pseudo_NthChild_Odd_Works()
    {
        var html = "<ul><li>1</li><li>2</li><li>3</li><li>4</li></ul>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("li:nth-child(odd)");
        Assert.Equal(new[] { "1", "3" }, results.Select(e => e.TextContent.Trim()).ToArray());
    }

    [Fact]
    public void Pseudo_NthChild_Even_Works()
    {
        var html = "<ul><li>1</li><li>2</li><li>3</li><li>4</li></ul>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("li:nth-child(even)");
        Assert.Equal(new[] { "2", "4" }, results.Select(e => e.TextContent.Trim()).ToArray());
    }

    [Fact]
    public void Pseudo_NthChild_Formula_Works()
    {
        var html = "<ul><li>1</li><li>2</li><li>3</li><li>4</li><li>5</li></ul>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        // 2n+1 -> indices 1, 3, 5
        var results = doc.QuerySelectorAll("li:nth-child(2n+1)");
        Assert.Equal(new[] { "1", "3", "5" }, results.Select(e => e.TextContent.Trim()).ToArray());
    }

    [Fact]
    public void Pseudo_NthChild_InvalidFormula_MatchesNothing()
    {
        var html = "<ul><li>1</li><li>2</li></ul>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("li:nth-child(garbage)");
        Assert.Empty(results);
    }

    [Fact]
    public void Pseudo_FirstOfType_Works()
    {
        // first-of-type is per-tag-name, unlike first-child: the <p> here isn't the first
        // child overall (the <h1> is), but it is the first <p> among its siblings.
        var html = "<div><h1>Title</h1><p>First p</p><p>Second p</p></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("p:first-of-type");
        Assert.Single(results);
        Assert.Equal("First p", results[0].TextContent.Trim());
    }

    [Fact]
    public void Pseudo_LastOfType_Works()
    {
        var html = "<div><p>First p</p><p>Second p</p><span>Last</span></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("p:last-of-type");
        Assert.Single(results);
        Assert.Equal("Second p", results[0].TextContent.Trim());
    }

    [Fact]
    public void Pseudo_NthOfType_Works()
    {
        var html = "<div><h1>H</h1><p>1</p><span>S</span><p>2</p><p>3</p></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("p:nth-of-type(2)");
        Assert.Single(results);
        Assert.Equal("2", results[0].TextContent.Trim());
    }

    [Fact]
    public void Pseudo_NthLastChild_Works()
    {
        var html = "<ul><li>1</li><li>2</li><li>3</li></ul>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        // nth-last-child(1) is the last element regardless of tag name.
        var results = doc.QuerySelectorAll("li:nth-last-child(1)");
        Assert.Single(results);
        Assert.Equal("3", results[0].TextContent.Trim());
    }

    [Fact]
    public void Pseudo_NthLastOfType_Works()
    {
        var html = "<div><p>1</p><span>S</span><p>2</p><p>3</p></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        // nth-last-of-type(1) among <p> siblings counted from the end is "3".
        var results = doc.QuerySelectorAll("p:nth-last-of-type(1)");
        Assert.Single(results);
        Assert.Equal("3", results[0].TextContent.Trim());
    }

    [Fact]
    public void AttributeSelector_CaseInsensitiveFlag_Works()
    {
        var html = "<a href='/A' data-tag='FOO'></a><a href='/B' data-tag='bar'></a>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("[data-tag='foo' i]");
        Assert.Single(results);
        Assert.Equal("/A", results[0].Attributes.Get("href"));
    }

    [Fact]
    public void AttributeSelector_WithoutFlag_StaysCaseSensitive()
    {
        var html = "<div data-tag='FOO'></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("[data-tag='foo']");
        Assert.Empty(results);
    }
}
