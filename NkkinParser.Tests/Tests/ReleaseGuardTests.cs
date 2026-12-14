using System.Runtime.Versioning;
using NkkinParser.Indexing;
using Xunit;

namespace NkkinParser.Tests;

// Guards for problems found while reviewing the 3.0.0 (.NET 11) update.
public class ReleaseGuardTests
{
    [Fact]
    public void Assembly_DoesNotRequirePreviewFeatures()
    {
        // EnablePreviewFeatures stamps this attribute on the assembly, and every consumer then fails
        // to compile with CA2252 ("requires opting into preview features").
        var assembly = typeof(HtmlParser).Assembly;
        Assert.Empty(assembly.GetCustomAttributes(typeof(RequiresPreviewFeaturesAttribute), inherit: false));
    }

    [Theory]
    [InlineData(".missing")]
    [InlineData("#missing")]
    [InlineData("table")]
    [InlineData("div.missing")]
    [InlineData(".missing, #missing")]
    [InlineData(".a, .missing")]
    public void IndexedQuery_ForAbsentKey_ReturnsResultsInsteadOfThrowing(string selector)
    {
        var doc = HtmlParser.Parse("<div class=a id=x>t</div><p>p</p>");
        var index = new DocumentIndex(doc);

        Assert.Equal(doc.QuerySelectorAll(selector).Length, doc.QuerySelectorAll(selector, index).Length);
        Assert.Equal(doc.QuerySelector(selector)?.TagName, doc.QuerySelector(selector, index)?.TagName);
    }

    [Fact]
    public void IndexLookups_ForAbsentKeys_AreEmptyNotDefault()
    {
        var index = new DocumentIndex(HtmlParser.Parse("<p class=a>x</p>"));

        Assert.False(index.GetByClass("missing").IsDefault);
        Assert.Empty(index.GetByClass("missing"));
        Assert.Empty(index.GetByTag("table"));
        Assert.False(index.TryGetById("missing", out _));
        Assert.Single(index.GetByClass("A"));
    }

    [Fact]
    public void QueryResults_AreNeverDefault()
    {
        var doc = HtmlParser.Parse("<p>x</p>");
        Assert.False(doc.QuerySelectorAll("span").IsDefault);
        Assert.False(doc.QuerySelector("p")!.QuerySelectorAll("b").IsDefault);
        Assert.False(new Document().QuerySelectorAll("p").IsDefault);
    }
}
