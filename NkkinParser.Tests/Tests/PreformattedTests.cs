using Xunit;

namespace NkkinParser.Tests;

public class PreformattedTests
{
    private static string Body(string html)
    {
        using var parser = new HtmlParser(html);
        return parser.Parse().QuerySelector("body")!.InnerHtml;
    }

    [Theory]
    [InlineData("<pre>a  b\n  c</pre>", "<pre>a  b\n  c</pre>")]
    [InlineData("<pre>\nfirst</pre>", "<pre>first</pre>")]
    // The tree holds "\nsecond"; the serializer writes an extra newline so a reparse gets it back.
    [InlineData("<pre>\n\nsecond</pre>", "<pre>\n\nsecond</pre>")]
    [InlineData("<pre> lead <b>x </b> tail </pre>", "<pre> lead <b>x </b> tail </pre>")]
    [InlineData("<textarea>\n  keep</textarea>", "<textarea>  keep</textarea>")]
    public void Whitespace_IsPreserved(string html, string expected) => Assert.Equal(expected, Body(html));

    [Fact]
    public void WhitespaceAfterPre_ReturnsToNormal()
    {
        Assert.Equal("<pre>a  b</pre><p>c d</p>", Body("<pre>a  b</pre>\n  <p>c   d</p>"));
    }
}
