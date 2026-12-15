using System.Xml;
using XPathNavigator = System.Xml.XPath.XPathNavigator;
using NkkinParser;
using NkkinParser.XPath;
using XPathExpression = NkkinParser.XPath.XPathExpression;
using XPathException = NkkinParser.XPath.XPathException;
using Xunit;

namespace NkkinParser.Tests;

public class XPathTests
{
    private const string Page = """
        <html><head><title>Shop</title><meta name="description" content="Best shop"></head>
        <body>
          <div id="main" class="container wide">
            <h1>Products</h1>
            <ul class="list">
              <li class="item" data-price="10"><a href="/a">Alpha</a></li>
              <li class="item sale" data-price="25"><a href="/b">Beta</a></li>
              <li class="item" data-price="7"><a href="https://x.test/c">Gamma</a></li>
            </ul>
            <p>Intro <b>bold</b> tail</p>
            <!-- note -->
            <div class="inner"><span lang="en-US">Hi</span><span>Yo</span></div>
          </div>
          <table><tr><td>1</td><td>2</td></tr><tr><td>3</td><td>4</td></tr></table>
          <template><div class="tpl">inert</div></template>
          <svg viewBox="0 0 1 1"><rect width="1"/><use xlink:href="#r"/><foreignObject><p>in svg</p></foreignObject></svg>
        </body></html>
        """;

    private static Document Doc() => HtmlParser.Parse(Page);

    private static string[] Names(IEnumerable<Node> nodes) =>
        nodes.Select(n => n switch { Element e => e.TagName, Text t => "#text:" + t.Data, Comment c => "#comment", _ => "?" }).ToArray();

    [Theory]
    [InlineData("//li", 3)]
    [InlineData("//LI", 3)]
    [InlineData("/html/body/div/ul/li", 3)]
    [InlineData("//li[@class='item']", 2)]
    [InlineData("//li[contains(@class,'sale')]", 1)]
    [InlineData("//li[has-class('item')]", 3)]
    [InlineData("//li[@data-price > 8]", 2)]
    [InlineData("//a[starts-with(@href,'http')]", 1)]
    [InlineData("//a[ends-with(@href,'/b')]", 1)]
    [InlineData("//ul/li[1]", 1)]
    [InlineData("//li[last()]", 1)]
    [InlineData("//li[position() > 1]", 2)]
    [InlineData("//div[@id='main']//span", 2)]
    [InlineData("//div[@id='main']/span", 0)]
    [InlineData("//td | //li", 7)]
    [InlineData("//*[@lang]", 1)]
    [InlineData("//span[lang('en')]", 1)]
    [InlineData("//li[a='Beta']", 1)]
    [InlineData("//li[not(@data-price < 10)]", 2)]
    [InlineData("//tr[2]/td", 2)]
    [InlineData("(//td)[3]", 1)]
    [InlineData("//td[. = '4']/preceding-sibling::td", 1)]
    [InlineData("//li[2]/following-sibling::li", 1)]
    [InlineData("//b/ancestor::*", 4)]
    [InlineData("//b/ancestor-or-self::*", 5)]
    [InlineData("//h1/following::li", 3)]
    [InlineData("//p/preceding::a", 3)]
    [InlineData("//div[@class='tpl']", 0)]
    [InlineData("//svg:rect", 1)]
    [InlineData("//svg:*", 4)]
    [InlineData("//foreignObject/p", 1)]
    [InlineData("id('main')", 1)]
    [InlineData("//li[@data-price = //li[2]/@data-price]", 1)]
    [InlineData("//*[local-name()='rect']", 1)]
    [InlineData("//*[@xlink:href]", 1)]
    [InlineData("//use/@xlink:*", 1)]
    [InlineData("//xlink:use", 0)]
    public void SelectNodes_Counts(string xpath, int expected)
    {
        Assert.Equal(expected, Doc().SelectNodes(xpath).Length);
    }

    [Fact]
    public void Attributes_AreReportedAsTheirElement_AndAsValues()
    {
        var doc = Doc();
        Assert.Equal(["a", "a", "a"], Names(doc.SelectNodes("//a/@href")));
        Assert.Equal(["/a", "/b", "https://x.test/c"], doc.SelectValues("//a/@href").ToArray());
        Assert.Equal(["10", "25", "7"], doc.SelectValues("//li/@data-price").ToArray());
    }

    [Fact]
    public void ScalarResults()
    {
        var doc = Doc();
        Assert.Equal(3, doc.EvaluateXPath("count(//li)").AsNumber());
        Assert.Equal(42, doc.EvaluateXPath("sum(//li/@data-price)").AsNumber());
        Assert.Equal("Shop", doc.EvaluateXPath("string(//title)").AsString());
        Assert.True(doc.EvaluateXPath("boolean(//b)").AsBoolean());
        Assert.Equal("Intro bold tail", doc.EvaluateXPath("normalize-space(//p)").AsString());
        Assert.Equal("BETA", doc.EvaluateXPath("upper-case(//li[2])").AsString());
        Assert.Equal(XPathValueKind.Number, doc.EvaluateXPath("1 + 2 * 3").Kind);
        Assert.Equal(7, doc.EvaluateXPath("1 + 2 * 3").AsNumber());
        Assert.Equal("Best shop", doc.SelectValues("//meta[@name='description']/@content")[0]);
    }

    [Fact]
    public void TextAndCommentNodes()
    {
        var doc = Doc();
        Assert.Equal(["#text:Alpha", "#text:Beta", "#text:Gamma"], Names(doc.SelectNodes("//a/text()")));
        Assert.Single(doc.SelectNodes("//div[@id='main']/comment()"));
        Assert.Equal(["Alpha", "Beta", "Gamma"], doc.SelectValues("//li/a/text()").ToArray());
    }

    [Fact]
    public void RelativeToElement_AndSingleNode()
    {
        var doc = Doc();
        var list = doc.SelectSingleNode("//ul")!;
        Assert.Equal(3, list.SelectNodes("li").Length);
        Assert.Equal(3, list.SelectNodes(".//a").Length);
        Assert.Equal("div", ((Element)list.SelectSingleNode("..")!).TagName);
        Assert.Equal(11, list.SelectNodes("//td | //li | //a | //title").Length);
        Assert.Null(doc.SelectSingleNode("//nothing"));
        Assert.Equal("Beta", ((Element)list.SelectSingleNode("li[2]/a")!).TextContent);
    }

    [Fact]
    public void TemplateContent_ReachableFromTheTemplate()
    {
        var doc = Doc();
        var template = doc.SelectSingleNode("//template")!;
        Assert.Single(template.SelectNodes(".//div"));
        Assert.Single(template.SelectNodes("div[@class='tpl']"));
    }

    [Fact]
    public void Variables()
    {
        var doc = Doc();
        var expression = XPathExpression.Compile("//li[@data-price > $min]/a");
        var cheap = expression.SelectElements(doc, new Dictionary<string, object?> { ["min"] = 9 });
        Assert.Equal(["Alpha", "Beta"], cheap.Select(e => e.TextContent));
        Assert.Throws<XPathException>(() => expression.SelectNodes(doc));
    }

    [Theory]
    [InlineData("//")]
    [InlineData("//li[")]
    [InlineData("foo(")]
    [InlineData("unknown-fn()")]
    [InlineData("count()")]
    [InlineData("//li[@x='a]")]
    [InlineData("bad::li")]
    [InlineData("//li !")]
    [InlineData("")]
    public void InvalidExpressions_Throw(string xpath)
    {
        Assert.Throws<XPathException>(() => Doc().SelectNodes(xpath));
    }

    [Fact]
    public void SelectNodes_OnScalar_Throws()
    {
        Assert.Throws<XPathException>(() => Doc().SelectNodes("count(//li)"));
    }

    [Theory]
    [InlineData("1 div 0", "Infinity")]
    [InlineData("-1 div 0", "-Infinity")]
    [InlineData("0 div 0", "NaN")]
    [InlineData("5 mod 2", "1")]
    [InlineData("-5 mod 2", "-1")]
    [InlineData("round(2.5)", "3")]
    [InlineData("round(-2.5)", "-2")]
    [InlineData("0.1 + 0.2", "0.30000000000000004")]
    [InlineData("number(' 12.5 ')", "12.5")]
    [InlineData("number('1e3')", "NaN")]
    [InlineData("substring('12345', 1.5, 2.6)", "234")]
    [InlineData("substring('12345', 0, 3)", "12")]
    [InlineData("substring('12345', -42, 1 div 0)", "12345")]
    [InlineData("substring('12345', -1 div 0, 1 div 0)", "")]
    [InlineData("substring-before('1999/04/01','/')", "1999")]
    [InlineData("substring-after('1999/04/01','/')", "04/01")]
    [InlineData("translate('--aaa--','abc-','ABC')", "AAA")]
    [InlineData("concat('a', 1, true())", "a1true")]
    [InlineData("string(1 = 1.0)", "true")]
    [InlineData("string('a' = 'b')", "false")]
    [InlineData("string-length('abc')", "3")]
    [InlineData("floor(-1.5)", "-2")]
    [InlineData("ceiling(1.2)", "2")]
    [InlineData("1000000 * 1000000", "1000000000000")]
    [InlineData("string(.5)", "0.5")]
    public void CoreFunctions(string xpath, string expected)
    {
        Assert.Equal(expected, Doc().EvaluateXPath(xpath).AsString());
    }

    // Differential test: the same expressions on the same tree through System.Xml's XPath engine.
    [Theory]
    [InlineData("//li")]
    [InlineData("//li/a/@href")]
    [InlineData("//li[2]/preceding-sibling::*")]
    [InlineData("//li[1]/following::*")]
    [InlineData("//b/preceding::*")]
    [InlineData("//td[2]/ancestor::*")]
    [InlineData("//td[last()]")]
    [InlineData("//tr/td[position() mod 2 = 1]")]
    [InlineData("(//td)[last()]")]
    [InlineData("//*[count(*) = 2]")]
    [InlineData("//*[@class and not(@id)]")]
    [InlineData("//li[@data-price >= 10][1]")]
    [InlineData("//ul/li[a][2]")]
    [InlineData("//body//text()")]
    [InlineData("//p/node()")]
    [InlineData("//li/@*")]
    [InlineData("//li | //a | //li/@class")]
    [InlineData("//li[1]/following-sibling::li[1]")]
    [InlineData("//li[3]/preceding-sibling::li[1]")]
    [InlineData("//td/ancestor::*[2]")]
    [InlineData("//*[. = '3']")]
    [InlineData("//li[@data-price != 25]")]
    [InlineData("//li[@data-price = //li/@data-price]")]
    [InlineData("//li[//b]")]
    [InlineData("/descendant::li[2]")]
    [InlineData("//li[position() = last() - 1]")]
    [InlineData("//*[starts-with(name(), 't')]")]
    [InlineData("//ul/descendant-or-self::*")]
    [InlineData("//a/parent::li/parent::*")]
    [InlineData("//li/a/..")]
    [InlineData("//li/self::li[@class='item']")]
    [InlineData("//li[25 = @data-price]")]
    [InlineData("//li[@class != 'item']")]
    [InlineData("//li[10 > @data-price]")]
    [InlineData("//*[not(@class)]")]
    [InlineData("//li[contains(@class, 'sa') or starts-with(a, 'G')]")]
    [InlineData("//li[a and @class]")]
    [InlineData("//td[..]")]
    public void MatchesSystemXml(string xpath)
    {
        const string xml = """
            <html><body>
            <ul><li class="item" data-price="10"><a href="/a">Alpha</a></li><li class="item sale" data-price="25"><a href="/b">Beta</a></li><li data-price="7"><a href="/c">Gamma</a></li></ul>
            <p>Intro <b>bold</b> tail</p>
            <table><tbody><tr><td>1</td><td>2</td></tr><tr><td>3</td><td>4</td></tr></tbody></table>
            </body></html>
            """;
        var doc = HtmlParser.Parse(xml.ReplaceLineEndings(""));
        var reference = new XmlDocument { PreserveWhitespace = false };
        reference.LoadXml(HtmlSerializer.Serialize(doc.DocumentElement!, true).Replace("<head></head>", "<head/>"));

        var expected = new List<string>();
        foreach (XPathNavigator nav in reference.CreateNavigator()!.Select(xpath))
            expected.Add(nav.NodeType + ":" + nav.Name + "=" + nav.Value);

        var actual = new List<string>();
        foreach (var item in doc.EvaluateXPath(xpath).Items)
        {
            string kind = item.IsAttribute ? "Attribute" : item.Node switch { Element => "Element", Text => "Text", _ => "Other" };
            actual.Add(kind + ":" + item.Name + "=" + item.Value);
        }
        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void DeepDocument_DoesNotOverflow()
    {
        var html = string.Concat(Enumerable.Repeat("<div>", 50_000)) + "<span>x</span>";
        var doc = HtmlParser.Parse(html);
        Assert.Single(doc.SelectNodes("//span"));
        Assert.Equal(50_000, doc.SelectNodes("//span/ancestor::div").Length);
        Assert.Equal("x", doc.SelectValues("string(//span/ancestor::div[last()])")[0]);
    }

    [Fact]
    public void LargeUnion_IsInDocumentOrder()
    {
        var html = string.Concat(Enumerable.Range(0, 500).Select(i => $"<p><a>{i}</a><b>{i}</b></p>"));
        var doc = HtmlParser.Parse(html);
        var values = doc.SelectValues("//b | //a");
        Assert.Equal(1000, values.Length);
        for (int i = 0; i < 500; i++)
        {
            Assert.Equal(i.ToString(), values[2 * i]);
            Assert.Equal(i.ToString(), values[2 * i + 1]);
        }
        var nested = HtmlParser.Parse(string.Concat(Enumerable.Repeat("<div><span>s</span>", 100)));
        Assert.Equal(100, nested.SelectNodes("//div//span").Length);
        Assert.Equal(100, nested.SelectNodes("//div/span").Length);
    }
}
