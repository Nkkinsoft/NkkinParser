using System.Reflection;
using System.Text;
using Xunit;

namespace NkkinParser.Tests;

/// <summary>
/// HtmlSerializerOptions (pretty-printing, minifying) and serializing to a TextWriter. Both presets must
/// reparse to the same tree (Minified without its comments).
/// </summary>
public class SerializerOptionsTests
{
    private static readonly HtmlSerializerOptions NoComments = new() { OmitComments = true };

    [Fact]
    public void Pretty_IndentsBlocks_AndKeepsInlineContentOnOneLine()
    {
        var doc = HtmlParser.Parse("<!DOCTYPE html><title>T</title><div class=a><p>Hello <b>world</b></p><ul><li>1<li>2</ul><pre>\n x</pre></div><span>tail</span>"); // the parser drops the newline after <pre>
        const string expected = """
            <!DOCTYPE html>
            <html>
              <head>
                <title>T</title>
              </head>
              <body>
                <div class="a">
                  <p>Hello <b>world</b></p>
                  <ul>
                    <li>1</li>
                    <li>2</li>
                  </ul>
                  <pre> x</pre>
                </div><span>tail</span></body>
            </html>

            """;
        Assert.Equal(expected.ReplaceLineEndings("\n"), HtmlSerializer.Serialize(doc, HtmlSerializerOptions.Pretty));
    }

    [Fact]
    public void Pretty_CustomIndentAndNewLine()
    {
        var doc = HtmlParser.Parse("<ul><li>1</li></ul>");
        var options = new HtmlSerializerOptions { Indent = true, IndentChars = "\t", NewLine = "\r\n" };
        var ul = doc.QuerySelector("ul")!;
        Assert.Equal("<ul>\r\n\t<li>1</li>\r\n</ul>", HtmlSerializer.Serialize(ul, options, outer: true));
        Assert.Equal("<li>1</li>", HtmlSerializer.Serialize(ul, options)); // inner content starts at the margin
    }

    [Theory]
    [InlineData("<p>a<b>x</b>\n<i>y</i></p>")]
    [InlineData("<div><span>a</span><div>b</div></div>")]
    [InlineData("<pre><div>x</div><p>y</p></pre>")]
    [InlineData("<textarea>\n\n a </textarea>")]
    [InlineData("<svg><g><path/></g><text>a</text></svg>")]
    [InlineData("<table><tr><td>1</td><td><table><tr><td>2</td></tr></table></td></tr></table>")]
    [InlineData("<a href=x><div><p>block in link</p></div></a>")]
    [InlineData("<script>if (a < b) {\n  x();\n}</script><style>p { }</style>")]
    public void Pretty_ReparsesToTheSameTree(string html)
    {
        var doc = HtmlParser.Parse(html);
        var pretty = HtmlSerializer.Serialize(doc, HtmlSerializerOptions.Pretty);
        Assert.Equal(HtmlSerializer.Serialize(doc), HtmlSerializer.Serialize(HtmlParser.Parse(pretty)));
    }

    [Fact]
    public void Minified_DropsCommentsQuotesAndEmptyValues()
    {
        var doc = HtmlParser.Parse("<!--x--><input disabled value='' name=q data-x='a b' title='a/'><a href='/p?a=1&b=2'>x</a>");
        Assert.Equal(
            "<html><head></head><body><input disabled value name=q data-x=\"a b\" title=\"a/\"><a href=\"/p?a=1&amp;b=2\">x</a></body></html>",
            HtmlSerializer.Serialize(doc, HtmlSerializerOptions.Minified));
    }

    [Fact]
    public void OmitEmptyAttributeValues_KeepsQuotesBeforeANameStartingWithEquals()
    {
        var doc = HtmlParser.Parse("<a href=\"\"=x>t</a>");
        var a = doc.QuerySelector("a")!;
        string min = HtmlSerializer.Serialize(a, HtmlSerializerOptions.Minified, outer: true);
        var back = HtmlParser.Parse(min).QuerySelector("a")!;
        Assert.Equal(a.Attributes.Select(x => x.Name), back.Attributes.Select(x => x.Name));
    }

    [Fact]
    public void OmitComments_KeepsTheNewlineAfterPre()
    {
        var pre = HtmlParser.Parse("<pre><!--c-->\nline</pre>").QuerySelector("pre")!;
        string min = HtmlSerializer.Serialize(pre, NoComments, outer: true);
        Assert.Equal("\nline", HtmlParser.Parse(min).QuerySelector("pre")!.TextContent);
    }

    [Fact]
    public void ScriptInSvg_IsEscapedText()
    {
        var doc = HtmlParser.Parse("<svg><script>a &lt;b&gt; &amp;</script></svg>");
        var script = doc.QuerySelector("svg script")!;
        Assert.Equal("a <b> &", script.TextContent);
        Assert.Equal("a &lt;b&gt; &amp;", script.InnerHtml);
        Assert.Equal("a <b> &", HtmlParser.Parse(doc.Body!.InnerHtml).QuerySelector("svg script")!.TextContent);
    }

    [Fact]
    public void DefaultOptions_MatchOuterHtml()
    {
        var doc = HtmlParser.Parse("<div id=a><!--c--><p>x &amp; y</p><br></div>");
        var div = doc.QuerySelector("div")!;
        Assert.Equal(div.OuterHtml, HtmlSerializer.Serialize(div, HtmlSerializerOptions.Default, outer: true));
        Assert.Equal(div.InnerHtml, HtmlSerializer.Serialize(div, HtmlSerializerOptions.Default));
        Assert.Equal("t", HtmlSerializer.Serialize(new Text { Data = "t" }, HtmlSerializerOptions.Pretty));
    }

    private static Document LargeDocument()
    {
        var sb = new StringBuilder("<!DOCTYPE html><body>");
        for (int i = 0; i < 3000; i++) sb.Append($"<div class=c{i % 7}><p>Para {i} &amp; more</p><!--n{i}--></div>");
        sb.Append("<script>").Append('x', 40_000).Append("</script>"); // one node larger than a chunk
        return HtmlParser.Parse(sb.ToString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void TextWriter_MatchesString(int preset)
    {
        var options = preset switch { 0 => HtmlSerializerOptions.Default, 1 => HtmlSerializerOptions.Pretty, _ => HtmlSerializerOptions.Minified };
        var doc = LargeDocument();
        var writer = new StringWriter();
        HtmlSerializer.Serialize(doc, writer, options);
        Assert.Equal(HtmlSerializer.Serialize(doc, options), writer.ToString());
    }

    [Fact]
    public async Task SerializeAsync_MatchesString_AndHonoursCancellation()
    {
        var doc = LargeDocument();
        var writer = new StringWriter();
        await HtmlSerializer.SerializeAsync(doc, writer, HtmlSerializerOptions.Pretty);
        Assert.Equal(HtmlSerializer.Serialize(doc, HtmlSerializerOptions.Pretty), writer.ToString());

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HtmlSerializer.SerializeAsync(doc, new StringWriter(), cancellationToken: cts.Token));
    }

    [Fact]
    public void Pretty_HandlesDeepTrees()
    {
        const int depth = 100_000;
        var doc = HtmlParser.Parse(string.Concat(Enumerable.Repeat("<div>", depth)) + "x");
        string pretty = HtmlSerializer.Serialize(doc, HtmlSerializerOptions.Pretty);
        Assert.Contains("x</div>", pretty);
        var writer = new StringWriter();
        HtmlSerializer.Serialize(doc, writer, HtmlSerializerOptions.Pretty);
        Assert.Equal(pretty.Length, writer.ToString().Length);
    }

    [Fact]
    public void PhrasingList_MatchesTheParser()
    {
        // The serializer's line-break rule must agree with the parser's whitespace model.
        var parserList = typeof(HtmlParser).GetMethod("IsInlineElement", BindingFlags.NonPublic | BindingFlags.Static)!;
        string[] names =
        [
            "a", "abbr", "b", "bdi", "bdo", "big", "button", "cite", "code", "data", "del", "dfn", "em", "font", "i", "img",
            "input", "ins", "kbd", "label", "mark", "q", "s", "samp", "select", "small", "span", "strike", "strong", "sub",
            "sup", "time", "tt", "u", "var", "nobr", "div", "p", "br", "wbr", "li", "table", "td", "x-custom", "svg", "math",
            "ruby", "rt", "output", "meter", "progress", "textarea", "video", "audio", "canvas", "picture", "iframe",
        ];
        foreach (var name in names)
            Assert.Equal((bool)parserList.Invoke(null, [name])!, HtmlUtils.IsPhrasingElement(name));
    }

    [Fact]
    public void RandomMarkup_PrettyAndMinifiedReparseToTheSameTree()
    {
        string[] vocabulary =
        [
            "<div>", "</div>", "<p>", "</p>", "<b>", "</b>", "<i>", "<a href=x>", "</a>", "<ul>", "<li>", "</ul>", "<table>",
            "<tr>", "<td>", "</table>", "<pre>", "</pre>", "<textarea>", "</textarea>", "<span>", "</span>", "<br>", "<img src=a>",
            "<input disabled>", "<!--c-->", "text", " ", "\n", "  x  ", "<svg>", "<math>", "<select>", "<option>", "<nobr>",
            "<font>", "<u>", "<h1>", "<dl>", "<dt>", "<dd>", "&amp;", "<", ">", "<script>", "</script>", "<style>", "<x-y>",
        ];
        var rng = new Random(20261218);
        var failures = new List<string>();
        for (int i = 0; i < 3000; i++)
        {
            var sb = new StringBuilder();
            for (int n = rng.Next(1, 60); n > 0; n--) sb.Append(vocabulary[rng.Next(vocabulary.Length)]);
            var doc = HtmlParser.Parse(HtmlSerializer.Serialize(HtmlParser.Parse(sb.ToString())));
            string stable = HtmlSerializer.Serialize(doc);
            if (stable != HtmlSerializer.Serialize(HtmlParser.Parse(stable))) continue; // trees no serializer can round-trip

            string pretty = HtmlSerializer.Serialize(doc, HtmlSerializerOptions.Pretty);
            if (HtmlSerializer.Serialize(HtmlParser.Parse(pretty)) != stable) failures.Add("pretty: " + sb);
            string min = HtmlSerializer.Serialize(doc, HtmlSerializerOptions.Minified);
            if (HtmlSerializer.Serialize(HtmlParser.Parse(min), NoComments) != HtmlSerializer.Serialize(doc, NoComments)) failures.Add("minified: " + sb);
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(5)));
    }
}
