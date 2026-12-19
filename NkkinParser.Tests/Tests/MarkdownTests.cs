using System.Text;
using NkkinParser.Markdown;
using Xunit;

namespace NkkinParser.Tests;

public class MarkdownTests
{
    private static string Md(string html, MarkdownOptions? options = null)
    {
        using var parser = new HtmlParser(html);
        return parser.Parse().ToMarkdown(options);
    }

    [Theory]
    [InlineData("<h1>Title</h1><p>Text</p>", "# Title\n\nText")]
    [InlineData("<h3>Three</h3>", "### Three")]
    [InlineData("<p>a</p><p>b</p>", "a\n\nb")]
    [InlineData("<p>Hello <b>bold</b> and <i>it</i> and <del>gone</del></p>", "Hello **bold** and *it* and ~~gone~~")]
    [InlineData("<p><strong>a <b>b</b></strong></p>", "**a b**")]
    [InlineData("<p><b>a</b><b>b</b></p>", "**ab**")]
    [InlineData("<p><b></b>x <i></i>y</p>", "x y")]
    [InlineData("<p>a <code>x</code> b</p>", "a `x` b")]
    [InlineData("<p><code>a`b</code></p>", "``a`b``")]
    [InlineData("<p><code>`a</code></p>", "`` `a ``")]
    [InlineData("<hr>", "---")]
    [InlineData("<div>x</div><hr><div>y</div>", "x\n\n---\n\ny")]
    public void Blocks_And_Inline_Formatting(string html, string expected) => Assert.Equal(expected, Md(html));

    [Theory]
    [InlineData("<a href='/x'>link</a>", "[link](/x)")]
    [InlineData("<a href='/x' title='Say \"hi\"'>t</a>", "[t](/x \"Say \\\"hi\\\"\")")]
    [InlineData("<a href='a b.html'>t</a>", "[t](<a b.html>)")]
    [InlineData("<a href='/w/(x)'>t</a>", "[t](/w/(x))")]
    [InlineData("<a href='/w/x)'>t</a>", "[t](</w/x)>)")]
    [InlineData("<a href='javascript:alert(1)'>t</a>", "t")]
    [InlineData("<a>no href</a>", "no href")]
    [InlineData("<a href='/x'></a>", "")]
    [InlineData("<a href='/gh' aria-label='GitHub'><svg></svg></a>", "[GitHub](/gh)")]
    [InlineData("<a href='/x'><p>one</p><p>two</p></a>", "[one two](/x)")]
    [InlineData("<a href='/post'><h3>Title</h3><p>Summary</p></a>", "### [Title](/post)\n\nSummary")]
    [InlineData("<img src='/a.png' alt='A [b]' title='T'>", "![A \\[b\\]](/a.png \"T\")")]
    [InlineData("<img alt='only alt'>", "only alt")]
    [InlineData("<img src='data:image/png;base64,AAAA' alt='inline'>", "inline")]
    public void Links_And_Images(string html, string expected) => Assert.Equal(expected, Md(html));

    [Fact]
    public void DataUriImages_CanBeKept()
    {
        var options = new MarkdownOptions { KeepDataUriImages = true };
        Assert.Equal("![x](data:image/png;base64,AAAA)", Md("<img src='data:image/png;base64,AAAA' alt=x>", options));
    }

    [Fact]
    public void Urls_ResolveAgainstTheBase()
    {
        const string html = "<head><base href='https://ex.test/dir/'></head><body><a href='page'>p</a> <img src='/i.png' alt=i> <a href='https://other.test/'>o</a></body>";
        Assert.Equal("[p](https://ex.test/dir/page) ![i](https://ex.test/i.png) [o](https://other.test/)", Md(html));
        Assert.Equal("[p](page) ![i](/i.png) [o](https://other.test/)", Md(html, new MarkdownOptions { ResolveUrls = false }));
    }

    [Fact]
    public void Lists_Nest_And_Number()
    {
        Assert.Equal("- one\n- two\n  - nested\n- three", Md("<ul><li>one<li>two<ul><li>nested</ul><li>three</ul>"));
        Assert.Equal("3. a\n4. b\n   1. c", Md("<ol start=3><li>a</li><li>b<ol><li>c</li></ol></li></ol>"));
        Assert.Equal("9. a\n10. b\n    - c", Md("<ol start=9><li>a<li>b<ul><li>c</ul></ol>"));
        Assert.Equal("1. a\n5. b\n6. c", Md("<ol><li>a<li value=5>b<li>c</ol>"));
        Assert.Equal("* a\n* b", Md("<ul><li>a<li>b</ul>", new MarkdownOptions { BulletMarker = '*' }));
    }

    [Fact]
    public void Lists_WithParagraphs_AreLoose()
    {
        Assert.Equal("- para\n\n  second\n\n- next", Md("<ul><li><p>para</p><p>second</p></li><li>next</li></ul>"));
    }

    [Fact]
    public void ListDirectlyInsideList_IsIndentedUnderThePreviousItem()
    {
        Assert.Equal("- a\n  - b\n- c", Md("<ul><li>a</li><ul><li>b</li></ul><li>c</li></ul>"));
    }

    [Fact]
    public void AdjacentLists_StaySeparate()
    {
        Assert.Equal("- a\n\n* b", Md("<ul><li>a</ul><ul><li>b</ul>"));
        Assert.Equal("1. a\n\n1) b", Md("<ol><li>a</ol><ol><li>b</ol>"));
    }

    [Fact]
    public void TaskLists()
    {
        Assert.Equal("- [x] done\n- [ ] todo", Md("<ul><li><input type=checkbox checked> done</li><li><input type=checkbox> todo</li></ul>"));
    }

    [Fact]
    public void BlockQuotes_Nest()
    {
        Assert.Equal("> quote\n>\n> > deep\n>\n> - x", Md("<blockquote><p>quote</p><blockquote>deep</blockquote><ul><li>x</li></ul></blockquote>"));
        Assert.Equal("- item\n\n  > quoted", Md("<ul><li>item<blockquote>quoted</blockquote></li></ul>"));
    }

    [Fact]
    public void CodeBlocks_AreFenced_WithTheLanguage()
    {
        Assert.Equal("```csharp\nvar x = 1;\n\nif (x) { }\n```", Md("<pre><code class='language-csharp'>var x = 1;\n\nif (x) { }\n</code></pre>"));
        Assert.Equal("```\n  indented *not* emphasis\n```", Md("<pre>  indented <b>*not*</b> emphasis</pre>"));
        Assert.Equal("````\na ``` b\n````", Md("<pre>a ``` b</pre>"));
        Assert.Equal("- item\n\n  ```\n  code\n  line2\n  ```", Md("<ul><li>item<pre>code\nline2</pre></li></ul>"));
        Assert.Equal("```py\nx\n```", Md("<pre class='lang-py'>x</pre>"));
        Assert.Equal("```\nx\n```", Md("<pre><code class='language-a`b'>x</code></pre>"));
        Assert.Equal("", Md("<pre></pre>"));
    }

    [Fact]
    public void LineBreaks()
    {
        Assert.Equal("a\\\nb\n\nc", Md("<p>a<br>b<br><br>c</p>"));
        Assert.Equal("a  \nb", Md("<p>a<br>b</p>", new MarkdownOptions { LineBreak = MarkdownLineBreak.TwoSpaces }));
        Assert.Equal("end", Md("<p>end<br></p>"));
        Assert.Equal("> a\\\n> b", Md("<blockquote>a<br>b</blockquote>"));
    }

    [Fact]
    public void Emphasis_DoesNotSpanBlocks()
    {
        Assert.Equal("**a**\n\n**b**", Md("<b><p>a</p><p>b</p></b>"));
        Assert.Equal("**a**\n\n**b**", Md("<p><b>a<br><br>b</b></p>"));
        Assert.Equal("## **Bold heading**", Md("<b><h2>Bold heading</h2></b>"));
    }

    [Fact]
    public void Tables_AreGitHubPipeTables()
    {
        const string html = "<table><caption>Cap</caption><thead><tr><th>A</th><th align=right>B</th><th style='text-align: center'>C</th></tr></thead>"
            + "<tbody><tr><td>1 | 2</td><td><b>x</b><br>y</td><td><code>a|b</code></td></tr><tr><td colspan=2>wide</td><td>z</td></tr></tbody></table>";
        Assert.Equal("Cap\n\n| A | B | C |\n| --- | ---: | :---: |\n| 1 \\| 2 | **x**<br>y | `a\\|b` |\n| wide | | z |", Md(html));
    }

    [Fact]
    public void Tables_WithoutHeader_UseTheFirstRow_AndPadShortRows()
    {
        Assert.Equal("| a | b |\n| --- | --- |\n| c | |", Md("<table><tr><td>a<td>b<tr><td>c</table>"));
        Assert.Equal("x\n\n| a |\n| --- |\n\ny", Md("<p>x</p><table><tr><td>a</table><p>y</p>"));
    }

    [Fact]
    public void Tables_InsideCells_AreFlattened()
    {
        Assert.Equal("| outer | a b |\n| --- | --- |", Md("<table><tr><td>outer<td><table><tr><td>a<td>b</table></table>"));
    }

    [Theory]
    [InlineData("<p>1. not a list</p>", "1\\. not a list")]
    [InlineData("<p>2) no</p>", "2\\) no")]
    [InlineData("<p># not heading</p>", "\\# not heading")]
    [InlineData("<p>- no</p>", "\\- no")]
    [InlineData("<p>+ no</p>", "\\+ no")]
    [InlineData("<p>---</p>", "\\---")]
    [InlineData("<p>&gt; no</p>", "\\> no")]
    [InlineData("<p>a - b # c 1. d &gt; e</p>", "a - b # c 1. d > e")]
    [InlineData("<p>* star _under_ snake_case</p>", "\\* star \\_under\\_ snake_case")]
    [InlineData("<p>[x] &lt;div&gt; a\\b `c` ~d</p>", "\\[x\\] \\<div> a\\\\b \\`c\\` \\~d")]
    [InlineData("<p>AT&amp;T &amp;copy; &amp;#1;</p>", "AT&T \\&copy; \\&#1;")]
    [InlineData("<h2>C# notes #</h2>", "## C# notes \\#")]
    public void Escaping(string html, string expected) => Assert.Equal(expected, Md(html));

    [Fact]
    public void Skipped_Content()
    {
        Assert.Equal("text", Md("<head><title>T</title><style>p{}</style></head><body><script>x()</script><template><p>t</p></template><p>text</p><select><option>o</select></body>"));
    }

    [Fact]
    public void Element_IncludesItself_Document_UsesTheBody()
    {
        using var parser = new HtmlParser("<html><head><title>T</title></head><body><h1 id=h>Head</h1><ul id=l><li>a</ul></body></html>");
        var doc = parser.Parse();
        Assert.Equal("# Head", doc.QuerySelector("#h")!.ToMarkdown());
        Assert.Equal("- a", doc.QuerySelector("#l")!.ToMarkdown());
        Assert.Equal("# Head\n\n- a", doc.ToMarkdown());
        Assert.Equal("a", doc.QuerySelector("#l")!.FirstChild!.FirstChild!.ToMarkdown());
    }

    [Fact]
    public void DefinitionLists()
    {
        Assert.Equal("**Term**\n\nDef", Md("<dl><dt>Term</dt><dd>Def</dd></dl>"));
    }

    [Fact]
    public void InvalidBullet_Throws()
    {
        Assert.Throws<ArgumentException>(() => Md("<p>x</p>", new MarkdownOptions { BulletMarker = 'x' }));
    }

    [Fact]
    public void VeryDeepTree_DoesNotOverflowTheStack()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 100_000; i++) sb.Append("<div><span>");
        sb.Append("deep");
        var md = Md(sb.ToString());
        Assert.Equal("deep", md);

        sb.Clear();
        for (int i = 0; i < 2_000; i++) sb.Append("<blockquote>");
        sb.Append("q");
        Assert.EndsWith("> q", Md(sb.ToString()));
    }

    [Fact]
    public void RandomMarkup_ConvertsWithoutErrors()
    {
        var rng = new Random(42);
        string[] tags = ["p", "b", "i", "a href=x", "ul", "ol", "li", "blockquote", "h2", "code", "pre", "table", "tr", "td", "th", "br", "div", "del", "img src=y", "input type=checkbox", "dl", "dt", "dd"];
        string[] words = ["alpha", "be*ta", "_x_", "1.", "#", "-", "a|b", "[k]", "&lt;", "&amp;", "`t`", "~~", "&gt; q", "\\", "!"];
        for (int i = 0; i < 2000; i++)
        {
            var sb = new StringBuilder();
            int n = rng.Next(1, 40);
            for (int k = 0; k < n; k++)
            {
                var tag = tags[rng.Next(tags.Length)];
                switch (rng.Next(3))
                {
                    case 0: sb.Append('<').Append(tag).Append('>'); break;
                    case 1: sb.Append("</").Append(tag.Split(' ')[0]).Append('>'); break;
                    default: sb.Append(' ').Append(words[rng.Next(words.Length)]).Append(' '); break;
                }
            }
            var md = Md(sb.ToString());
            Assert.DoesNotContain("\n\n\n", md);
            Assert.False(md.EndsWith(' ') || md.EndsWith('\n'), md);
        }
    }
}
