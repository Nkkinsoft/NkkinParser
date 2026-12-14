using Xunit;

namespace NkkinParser.Tests;

public class ImplicitStructureTests
{
    private static string Html(string input)
    {
        using var parser = new HtmlParser(input);
        return parser.Parse().DocumentElement!.OuterHtml;
    }

    [Theory]
    [InlineData("<p>x</p>", "<html><head></head><body><p>x</p></body></html>")]
    [InlineData("just text", "<html><head></head><body>just text</body></html>")]
    [InlineData("<title>t</title><p>x", "<html><head><title>t</title></head><body><p>x</p></body></html>")]
    [InlineData("<html><head><title>t</title></head><body><p>x</p></body></html>", "<html><head><title>t</title></head><body><p>x</p></body></html>")]
    [InlineData("<head><title>t</title><p>x", "<html><head><title>t</title></head><body><p>x</p></body></html>")]
    [InlineData("<meta charset=utf-8><div>a</div>", "<html><head><meta charset=\"utf-8\"></head><body><div>a</div></body></html>")]
    public void HeadAndBody_AreImplied(string input, string expected) => Assert.Equal(expected, Html(input));

    [Fact]
    public void QuerySelectorBody_FindsImpliedBody()
    {
        using var parser = new HtmlParser("<p>x</p>");
        Assert.NotNull(parser.Parse().QuerySelector("body"));
    }

    [Fact]
    public void TrailingContentAfterBodyEnd_StaysInBody()
    {
        Assert.Equal("<html><head></head><body><p>a</p><p>b</p></body></html>", Html("<body><p>a</p></body><p>b</p>"));
    }

    [Theory]
    [InlineData("<p>a</p><img alt=\"unterminated><div>x</div>", "<html><head></head><body><p>a</p></body></html>")]
    [InlineData("<p>a</p><div", "<html><head></head><body><p>a</p></body></html>")]
    [InlineData("<p>a</p></div", "<html><head></head><body><p>a</p></body></html>")]
    public void TagOpenAtEndOfInput_IsDropped(string input, string expected) => Assert.Equal(expected, Html(input));
}
