using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace NkkinParser.Tests;

/// <summary>
/// Text is collapsed on HTML whitespace only (space, tab, LF, FF, CR), as browsers do:
/// U+00A0 (&amp;nbsp;) and other Unicode spaces are content and must survive parsing.
/// </summary>
public class HtmlWhitespaceTests
{
    private static Document Parse(string html)
    {
        using var parser = new HtmlParser(html);
        return parser.Parse();
    }

    private static string BodyText(string html) => Parse(html).Body!.TextContent;

    [Theory]
    [InlineData("<p>&nbsp;lead</p>", "\u00A0lead")]
    [InlineData("<p>trail&nbsp;</p>", "trail\u00A0")]
    [InlineData("<p>a&nbsp;&nbsp;b</p>", "a\u00A0\u00A0b")]
    [InlineData("<p>a &nbsp; b</p>", "a \u00A0 b")]
    [InlineData("<p>a\u2003\u2003b</p>", "a\u2003\u2003b")]
    [InlineData("<p>&nbsp;</p>", "\u00A0")]
    [InlineData("<td>&nbsp;</td>", "\u00A0")]
    public void NonBreakingAndUnicodeSpaces_AreKept(string html, string expected)
    {
        Assert.Equal(expected, BodyText(html));
    }

    [Fact]
    public void HtmlWhitespace_IsStillCollapsed()
    {
        Assert.Equal("a b c", BodyText("<p>  a \t\r\n b\f\f c  </p>"));
        Assert.Equal("Hello world", BodyText("<p>Hello <b>world</b></p>"));
    }

    [Fact]
    public void NbspOnlyText_IsNotDroppedBetweenBlocks()
    {
        var doc = Parse("<div>x</div>&nbsp;<div>y</div>");
        Assert.Equal("x\u00A0y", doc.Body!.TextContent);
    }

    [Fact]
    public void Title_KeepsNbsp()
    {
        Assert.Equal("A\u00A0B", Parse("<title>  A&nbsp;B  </title>").Title);
    }

    [Fact]
    public void PlainText_KeepsNbsp()
    {
        Assert.Equal("a\u00A0b", Parse("<p>a&nbsp;b</p>").Body!.ToPlainText());
    }

    [Fact]
    public void TagName_DoesNotEndAtNbsp()
    {
        var doc = Parse("<p>x</p><foo\u00A0bar>y</foo\u00A0bar>");
        Assert.Contains(doc.Body!.Children, e => e.TagName == "foo\u00A0bar");
    }

    [Fact]
    public void EntityDecodedText_IsCollapsed()
    {
        Assert.Equal("a & b < c", BodyText("<p>a   &amp;\n\nb &lt;  c</p>"));
        Assert.Equal("x\u00A0y z", BodyText("<p>x&nbsp;y \n z</p>"));
    }

    [Fact]
    public void LongText_UsesPooledBuffer_AndCollapses()
    {
        var sb = new StringBuilder("<p>");
        for (int i = 0; i < 2000; i++) sb.Append("word&amp;  \n");
        sb.Append("</p>");
        var expected = string.Join(" ", Enumerable.Repeat("word&", 2000));
        Assert.Equal(expected, BodyText(sb.ToString()));
    }

    [Fact]
    public void CollapseHtmlWhitespace_MatchesRegex_OnRandomInput()
    {
        const string alphabet = "ab \t\n\f\r\u00A0\u2003&";
        var rng = new Random(1234);
        var ws = new Regex("[ \t\n\f\r]+");
        for (int iter = 0; iter < 5000; iter++)
        {
            var chars = new char[rng.Next(0, 40)];
            for (int i = 0; i < chars.Length; i++) chars[i] = alphabet[rng.Next(alphabet.Length)];
            var input = new string(chars);
            var expected = ws.Replace(input, " ");

            var dest = new char[input.Length];
            int n = TextNormalizer.CollapseHtmlWhitespace(input, dest);
            Assert.Equal(expected, new string(dest, 0, n));

            // In place: the output never runs ahead of the input.
            var inPlace = input.ToCharArray();
            n = TextNormalizer.CollapseHtmlWhitespace(inPlace, inPlace);
            Assert.Equal(expected, new string(inPlace, 0, n));

            Assert.Equal(expected == input, TextNormalizer.IsCollapsedHtml(input));
            Assert.Equal(expected.Trim(' '), TextNormalizer.NormalizeHtml(input));
        }
    }

    [Theory]
    [InlineData("<p><b>Note: </b>text</p>", "Note: text")]
    [InlineData("<p><b> spaced </b>word</p>", "spaced word")]
    [InlineData("<p>x<i> </i>y</p>", "x y")]
    [InlineData("<p>a <b> b</b></p>", "a b")]
    [InlineData("<p><b> x</b></p>", "x")]
    [InlineData("<div>x </div>", "x")]
    [InlineData("<p>a<span><b>b </b></span>c</p>", "ab c")]
    [InlineData("<p>see <img alt=x> here</p>", "see  here")]
    public void SpaceAtInlineBoundary_IsKeptOnce(string html, string expected)
    {
        Assert.Equal(expected, BodyText(html));
    }

    [Fact]
    public void SpaceBeforeClosingInlineAtBlockEnd_IsDropped()
    {
        var doc = Parse("<footer><a href=x>\nEdit this page\n</a>\n</footer>");
        Assert.Equal("Edit this page", doc.QuerySelector("a")!.TextContent);
    }
}
