using Xunit;

namespace NkkinParser.Tests;

/// <summary>Cases found through the html5lib conformance run.</summary>
public class SpecFixesTests
{
    private static string Body(string html)
    {
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();
        return HtmlSerializer.Serialize(doc);
    }

    [Theory]
    [InlineData("a<!-- x --!>b", "<html><head></head><body>a<!-- x -->b</body></html>")]
    [InlineData("a<!-- x -- y -->b", "<html><head></head><body>a<!-- x -- y -->b</body></html>")]
    [InlineData("<![CDATA[x]]>", "<!--[CDATA[x]]--><html><head></head><body></body></html>")]
    public void CommentsAndCdata(string input, string expected) => Assert.Equal(expected, Body(input));

    [Fact]
    public void QuoteInsideAttributeName_DoesNotStartAValue()
    {
        using var parser = new HtmlParser("<div a\"b=''>x</div>");
        var div = parser.Parse().QuerySelector("div");
        Assert.NotNull(div);
        Assert.Equal("x", div!.TextContent);
    }

    [Theory]
    [InlineData("<head><noscript></noscript>", "<html><head><noscript></noscript></head><body></body></html>")]
    [InlineData("<noscript><p>x</p></noscript>", "<html><head><noscript></noscript></head><body><p>x</p></body></html>")]
    public void NoscriptInHead(string input, string expected) => Assert.Equal(expected, Body(input));

    [Fact]
    public void EndTagEvictedFromFormattingList_StillClosesTheElement()
    {
        // Four identical <b> exceed the Noah's Ark limit of three; every </b> must still close one.
        Assert.Equal("<html><head></head><body><b><b><b><b>x</b></b></b></b>y</body></html>",
            Body("<b><b><b><b>x</b></b></b></b>y"));
    }

    [Fact]
    public void SecondNobr_ClosesTheFirst()
    {
        Assert.Equal("<html><head></head><body><nobr>a</nobr><nobr>b</nobr></body></html>", Body("<nobr>a<nobr>b"));
    }

    [Theory]
    [InlineData("<script>a</script>b", "<html><head><script>a</script></head><body>b</body></html>")]
    [InlineData("<script><!--<script>-></script>--></script>QUX", "<html><head><script><!--<script>-></script>--></script></head><body>QUX</body></html>")]
    public void ScriptEscapeStates(string input, string expected) => Assert.Equal(expected, Body(input));

    [Fact]
    public void ScriptText_StaysVerbatimThroughDoubleEscape()
    {
        using var parser = new HtmlParser("<script><!--<script>-></script>--></script>");
        Assert.Equal("<!--<script>-></script>-->", parser.Parse().QuerySelector("script")!.TextContent);
    }

    [Theory]
    [InlineData("</", "<html><head></head><body>&lt;/</body></html>")]
    [InlineData("<table><col foo=bar>", "<html><head></head><body><table><colgroup><col foo=\"bar\"></colgroup></table></body></html>")]
    public void EdgeCases(string input, string expected) => Assert.Equal(expected, Body(input));

    [Theory]
    [InlineData("<p>a<h1>b</h1>", "<html><head></head><body><p>a</p><h1>b</h1></body></html>")]
    [InlineData("<ruby>a<rb>b<rt>c<rp>d</ruby>", "<html><head></head><body><ruby>a<rb>b</rb><rt>c</rt><rp>d</rp></ruby></body></html>")]
    [InlineData("<iframe><b>x</b></iframe>", "<html><head></head><body><iframe><b>x</b></iframe></body></html>")]
    [InlineData("<xmp><i>&amp;</i></xmp>", "<html><head></head><body><xmp><i>&amp;</i></xmp></body></html>")]
    public void BlockRubyAndRawTextElements(string input, string expected) => Assert.Equal(expected, Body(input));

    [Theory]
    [InlineData("<template>Hello</template>", "<html><head><template>Hello</template></head><body></body></html>")]
    [InlineData("<template><div>a</div></template><p>b", "<html><head><template><div>a</div></template></head><body><p>b</p></body></html>")]
    [InlineData("<table><template><tr><td>x</td></tr></template></table>", "<html><head></head><body><table><template><tr><td>x</td></tr></template></table></body></html>")]
    [InlineData("<div><template></div>Hello</template>", "<html><head></head><body><div><template>Hello</template></div></body></html>")]
    [InlineData("<html a=b><template><html b=c></template>", "<html a=\"b\"><head><template></template></head><body></body></html>")]
    public void TemplateContent(string input, string expected) => Assert.Equal(expected, Body(input));

    [Theory]
    [InlineData("<ul><li><ul></li><li>a</li></ul></li></ul>", "<html><head></head><body><ul><li><ul><li>a</li></ul></li></ul></body></html>")]
    [InlineData("<head><meta></head><link>", "<html><head><meta><link></head><body></body></html>")]
    [InlineData("<head></p><meta><p>", "<html><head><meta></head><body><p></p></body></html>")]
    [InlineData("<div><span>a</div>b", "<html><head></head><body><div><span>a</span></div>b</body></html>")]
    [InlineData("<h2>a</h3>b", "<html><head></head><body><h2>a</h2>b</body></html>")]
    [InlineData("<table><tr><td><div>a</td>b</table>", "<html><head></head><body>b<table><tbody><tr><td><div>a</div></td></tr></tbody></table></body></html>")]
    public void EndTagsRespectScope(string input, string expected) => Assert.Equal(expected, Body(input));
}
