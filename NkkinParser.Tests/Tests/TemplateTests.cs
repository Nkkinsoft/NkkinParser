using System.Collections.Immutable;
using System.Linq;
using Xunit;

namespace NkkinParser.Tests;

public class TemplateTests
{
    private const string Html = "<body><p id='a'>keep</p><template id='t'><p id='b'>hidden</p><div><span>x</span></div></template><span>after</span></body>";

    [Fact]
    public void DocumentQueries_SkipTemplateContent()
    {
        using var parser = new HtmlParser(Html);
        var doc = parser.Parse();
        Assert.Equal(2, doc.QuerySelectorAll("p, span").Length);            // <p id=a> and the trailing <span>
        Assert.Null(doc.QuerySelector("#b"));
        Assert.Single(doc.QuerySelectorAll("template"));
    }

    [Fact]
    public void IndexedQueries_SkipTemplateContent()
    {
        using var parser = new HtmlParser(Html);
        var doc = parser.Parse();
        var index = new Indexing.DocumentIndex(doc);
        Assert.False(index.TryGetById("b", out _));
        Assert.Equal(2, doc.QuerySelectorAll("p, span", index).Length);
    }

    [Fact]
    public void TemplateElement_CanBeQueriedDirectly()
    {
        using var parser = new HtmlParser(Html);
        var doc = parser.Parse();
        var template = doc.QuerySelector("#t")!;
        Assert.True(template.IsTemplate);
        Assert.Equal(2, template.QuerySelectorAll("p, span").Length);
        Assert.Equal("hiddenx", template.TextContent);
        Assert.Equal("<p id=\"b\">hidden</p><div><span>x</span></div>", template.InnerHtml);
    }

    [Fact]
    public void AncestorText_SkipsTemplateContent()
    {
        using var parser = new HtmlParser(Html);
        var body = parser.Parse().QuerySelector("body")!;
        Assert.Equal("keepafter", body.TextContent);
    }
}
