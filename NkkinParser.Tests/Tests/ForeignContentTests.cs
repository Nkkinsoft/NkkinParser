using Xunit;

namespace NkkinParser.Tests;

public class ForeignContentTests
{
    private static string Body(string html)
    {
        using var parser = new HtmlParser(html);
        return parser.Parse().QuerySelector("body")!.InnerHtml;
    }

    [Fact]
    public void SelfClosingSvgElements_AreSiblings()
    {
        Assert.Equal(
            "<svg><path d=\"a\"></path><path d=\"b\"></path><circle r=\"1\"></circle></svg><p>after</p>",
            Body("<svg><path d='a'/><path d='b'/><circle r=1 /></svg><p>after</p>"));
    }

    [Fact]
    public void SvgNamesKeepTheirCase()
    {
        Assert.Equal(
            "<svg viewBox=\"0 0 1 1\"><linearGradient gradientUnits=\"userSpaceOnUse\"></linearGradient><foreignObject></foreignObject></svg>",
            Body("<svg viewbox='0 0 1 1'><lineargradient gradientunits=userSpaceOnUse></lineargradient><foreignobject></foreignobject></svg>"));
    }

    [Fact]
    public void ElementsCarryTheirNamespace()
    {
        using var parser = new HtmlParser("<div><svg><g/></svg><math><mi>x</mi></math></div>");
        var doc = parser.Parse();
        Assert.Equal(ElementNamespace.Html, doc.QuerySelector("div")!.Namespace);
        Assert.Equal(ElementNamespace.Svg, doc.QuerySelector("svg")!.Namespace);
        Assert.Equal(ElementNamespace.Svg, doc.QuerySelector("g")!.Namespace);
        Assert.Equal(ElementNamespace.MathMl, doc.QuerySelector("mi")!.Namespace);
    }

    [Fact]
    public void HtmlInsideForeignObject_StaysHtml()
    {
        using var parser = new HtmlParser("<svg><foreignObject><div>x</div><p>y</p></foreignObject><rect/></svg>");
        var doc = parser.Parse();
        Assert.Equal(ElementNamespace.Html, doc.QuerySelector("div")!.Namespace);
        Assert.Equal(ElementNamespace.Svg, doc.QuerySelector("rect")!.Namespace);
        Assert.Equal("svg", ((Element)doc.QuerySelector("rect")!.Parent!).TagName);
    }

    [Fact]
    public void BreakoutTags_LeaveForeignContent()
    {
        Assert.Equal("<svg><g></g></svg><p>text</p>", Body("<svg><g><p>text"));
    }

    [Fact]
    public void CdataInSvg_IsText_ButCommentInHtml()
    {
        using var svg = new HtmlParser("<svg><text><![CDATA[a > b]]></text></svg>");
        Assert.Equal("a > b", svg.Parse().QuerySelector("text")!.TextContent);
        Assert.Equal("", Body("<![CDATA[x]]>"));
    }

    [Fact]
    public void SvgRawTextNamedElements_StillTokenizeForeignMarkup()
    {
        var document = HtmlParser.Parse("<svg><title><tspan>caption</tspan></title><script><g></g></script></svg>");

        var title = document.QuerySelector("title")!;
        var script = document.QuerySelector("script")!;
        Assert.Equal(ElementNamespace.Svg, title.Namespace);
        Assert.Equal(ElementNamespace.Html, title.FirstElementChild!.Namespace); // SVG title is an HTML integration point.
        Assert.Equal("tspan", title.FirstElementChild.TagName);
        Assert.Equal(ElementNamespace.Svg, script.FirstElementChild!.Namespace);
        Assert.Equal("g", script.FirstElementChild.TagName);
    }

    [Fact]
    public void HtmlIntegrationPoint_StillUsesHtmlRawTextRules()
    {
        var document = HtmlParser.Parse("<svg><foreignObject><title>a <b> &amp; b</title><p>after</p></foreignObject></svg>");

        Assert.Equal("title", document.QuerySelector("title")!.TagName);
        Assert.Equal("a <b> & b", document.QuerySelector("title")!.TextContent);
        Assert.Equal("after", document.QuerySelector("p")!.TextContent);
    }
}
