using Xunit;

namespace NkkinParser.Tests;

public class RawTextElementTests
{
    [Fact]
    public void Title_ContentIsPreserved()
    {
        var html = "<html><head><title>My Page</title></head><body></body></html>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        Assert.Equal("My Page", doc.QuerySelector("title")?.TextContent);
    }

    [Fact]
    public void Title_DecodesEntitiesAndCollapsesWhitespace()
    {
        var html = "<title>A &amp;  B</title>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        Assert.Equal("A & B", doc.QuerySelector("title")?.TextContent);
    }

    [Fact]
    public void Script_ContentIsPreservedVerbatim()
    {
        // Contains HTML-like syntax, '<', '&', and no entity should be decoded, no whitespace
        // collapsed - script source must survive completely unmodified.
        var html = "<script>if (x < 5 && y > 1) { var s = \"a  &amp;  b\"; }</script>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var script = doc.QuerySelector("script");
        Assert.NotNull(script);
        Assert.Equal("if (x < 5 && y > 1) { var s = \"a  &amp;  b\"; }", script!.TextContent);
    }

    [Fact]
    public void Style_ContentIsPreservedVerbatim()
    {
        var html = "<style>.a > .b { content: \"<x>\"; }</style>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var style = doc.QuerySelector("style");
        Assert.NotNull(style);
        Assert.Equal(".a > .b { content: \"<x>\"; }", style!.TextContent);
    }

    [Fact]
    public void Textarea_PreservesWhitespaceAndDecodesEntities()
    {
        var html = "<textarea>line one\n  line two &amp; more</textarea>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var textarea = doc.QuerySelector("textarea");
        Assert.NotNull(textarea);
        Assert.Equal("line one\n  line two & more", textarea!.TextContent);
    }

    [Fact]
    public void EmptyRawTextElement_ProducesNoTextButParsesCleanly()
    {
        var html = "<script></script><p>after</p>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        Assert.Equal(string.Empty, doc.QuerySelector("script")?.TextContent);
        Assert.Equal("after", doc.QuerySelector("p")?.TextContent);
    }

    [Fact]
    public void UnclosedRawTextElementAtEof_StillPreservesContent()
    {
        var html = "<script>var x = 1;";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        Assert.Equal("var x = 1;", doc.QuerySelector("script")?.TextContent);
    }
}
