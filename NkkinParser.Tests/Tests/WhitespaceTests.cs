using Xunit;

namespace NkkinParser.Tests;

public class WhitespaceTests
{
    private static string Text(string html)
    {
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();
        var root = doc.FirstChild;
        while (root != null && root is not Element) root = root.NextSibling;
        return root!.TextContent;
    }

    [Theory]
    [InlineData("<p>Hello <b>world</b></p>", "Hello world")]
    [InlineData("<p><b>Hello</b> world</p>", "Hello world")]
    [InlineData("<p><b>a</b> <i>b</i></p>", "a b")]
    [InlineData("<p>a   \n  <em>b</em>   c</p>", "a b c")]
    public void InlineBoundaries_KeepSingleSpace(string html, string expected) =>
        Assert.Equal(expected, Text(html));

    [Theory]
    [InlineData("<p>  Hello  </p>", "Hello")]
    [InlineData("<div>\n  <p>a</p>\n  <p>b</p>\n</div>", "ab")]
    [InlineData("<ul>\n <li>a</li>\n <li>b</li>\n</ul>", "ab")]
    [InlineData("<p><b>a</b> </p>", "a")]
    public void BlockBoundaries_TrimWhitespace(string html, string expected) =>
        Assert.Equal(expected, Text(html));
}
