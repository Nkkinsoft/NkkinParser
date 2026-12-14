using Xunit;

namespace NkkinParser.Tests;

/// <summary>
/// Regression tests for the insertion-mode rewrite of tree construction (one case per group of
/// html5lib failures it fixed). Each expectation is what the WHATWG algorithm builds, serialized.
/// </summary>
public class TreeConstructionSpecTests
{
    private static string Parse(string html)
    {
        using var parser = new HtmlParser(html);
        return HtmlSerializer.Serialize(parser.Parse());
    }

    private static string Body(string html)
    {
        using var parser = new HtmlParser(html);
        return parser.Parse().Body!.InnerHtml;
    }

    [Theory]
    // Comments before <html> and after </html> stay at the document level.
    [InlineData("<!-- a --><html></html><!-- b -->", "<!-- a --><html><head></head><body></body></html><!-- b -->")]
    // A comment after </body> goes into <html>.
    [InlineData("<p>x</p></body><!--c-->", "<html><head></head><body><p>x</p></body><!--c--></html>")]
    // Processing instructions; an "xml" target stays a bogus comment.
    [InlineData("<?php echo 1 ?><p>x", "<?php echo 1 ?><html><head></head><body><p>x</p></body></html>")]
    [InlineData("<?xml version=\"1.0\"?><p>", "<!--?xml version=\"1.0\"?--><html><head></head><body><p></p></body></html>")]
    // Frameset documents.
    [InlineData("<frameset><frame src=a></frameset><noframes>n</noframes>", "<html><head></head><frameset><frame src=\"a\"></frameset><noframes>n</noframes></html>")]
    // <noscript> in the head is markup (scripting is off).
    [InlineData("<head><noscript><link rel=a></noscript></head>", "<html><head><noscript><link rel=\"a\"></noscript></head><body></body></html>")]
    public void Document_IsBuiltAsTheStandardSays(string html, string expected) => Assert.Equal(expected, Parse(html));

    [Theory]
    // Foreign content inside a table is foster-parented before it.
    [InlineData("<table><svg><g/></svg><tr><td>x", "<svg><g></g></svg><table><tbody><tr><td>x</td></tr></tbody></table>")]
    // A <form> directly in a table is inserted and closed at once; a hidden input stays in the table.
    [InlineData("<table><form><input type=hidden></form><tr><td>x", "<table><form></form><input type=\"hidden\"><tbody><tr><td>x</td></tr></tbody></table>")]
    // A <button> closes an open <button>, even across a <div>.
    [InlineData("<button><div><button>x", "<button><div></div></button><button>x</button>")]
    // </br> acts as <br>.
    [InlineData("<div></br>x</div>", "<div><br>x</div>")]
    // A <select> inside a <select> closes it, and the tag is dropped.
    [InlineData("<select><option>a<select>b", "<select><option>a</option></select>b")]
    // HTML inside a MathML text integration point.
    [InlineData("<math><mi><b>x</b></mi></math>", "<math><mi><b>x</b></mi></math>")]
    // <font color> breaks out of SVG.
    [InlineData("<svg><font color=red>x</font></svg>", "<svg></svg><font color=\"red\">x</font>")]
    // <selectedcontent> shows a copy of the selected option.
    [InlineData("<select><button><selectedcontent></selectedcontent></button><option>A<option selected>B</select>",
        "<select><button><selectedcontent>B</selectedcontent></button><option>A</option><option selected=\"\">B</option></select>")]
    [InlineData("<select><button><selectedcontent></selectedcontent></button><option>A<option>B</select>",
        "<select><button><selectedcontent>A</selectedcontent></button><option>A</option><option>B</option></select>")]
    public void Body_IsBuiltAsTheStandardSays(string html, string expected) => Assert.Equal(expected, Body(html));

    [Fact]
    public void Plaintext_MakesTheRestOfTheInputText()
    {
        using var parser = new HtmlParser("<p>x<plaintext>a</p><b>");
        var plaintext = parser.Parse().QuerySelector("plaintext")!;
        Assert.Equal("a</p><b>", plaintext.TextContent);
        Assert.Null(plaintext.FirstChild!.NextSibling);
    }

    [Fact]
    public void Doctype_KeepsItsIdentifiers_AndTheyDecideQuirksMode()
    {
        // HTML 3.2 means quirks mode: a <table> no longer closes an open <p>.
        const string quirks = "<!DOCTYPE html PUBLIC \"-//W3C//DTD HTML 3.2 Final//EN\"><p><table>";
        using var parser = new HtmlParser(quirks);
        var doc = parser.Parse();
        var doctype = Assert.IsType<Doctype>(doc.FirstChild);
        Assert.Equal("-//W3C//DTD HTML 3.2 Final//EN", doctype.PublicId);
        Assert.Equal(string.Empty, doctype.SystemId);
        Assert.Equal("<p><table></table></p>", doc.Body!.InnerHtml);

        // A standards doctype: the <table> closes the <p>.
        Assert.Equal("<p></p><table></table>", Body("<!DOCTYPE html><p><table>"));

        const string strict = "<!DOCTYPE html PUBLIC \"-//W3C//DTD HTML 4.01//EN\" \"http://www.w3.org/TR/html4/strict.dtd\"><p>";
        Assert.StartsWith("<!DOCTYPE html PUBLIC \"-//W3C//DTD HTML 4.01//EN\" \"http://www.w3.org/TR/html4/strict.dtd\">", Parse(strict));
    }

    [Fact]
    public void NullCharacters_BecomeReplacementCharacters()
    {
        using var parser = new HtmlParser("<body><! a\0b>");
        var comment = Assert.IsType<Comment>(parser.Parse().Body!.FirstChild);
        Assert.Equal(" a�b", comment.Data);

        // A NUL in SVG becomes U+FFFD but does not stop a later <frameset> from replacing the body.
        Assert.Equal("<html><head></head><frameset></frameset></html>", Parse("<svg>\0</svg><frameset>"));
    }

    [Fact]
    public void ProcessingInstruction_IsANodeOfItsOwn()
    {
        using var parser = new HtmlParser("<p><?target some data?></p>");
        var pi = Assert.IsType<ProcessingInstruction>(parser.Parse().QuerySelector("p")!.FirstChild);
        Assert.Equal("target", pi.Target);
        Assert.Equal("some data", pi.Data);
        Assert.Equal(NodeType.ProcessingInstruction, pi.NodeType);
        Assert.Throws<InvalidOperationException>(() => pi.AppendChild(new Text { Data = "x" }));
        var clone = Assert.IsType<ProcessingInstruction>(pi.CloneNode());
        Assert.Equal("some data", clone.Data);
    }

    [Theory]
    [InlineData("<form><form>", "<form><form></form></form>")]
    [InlineData("<br>BC<form>D<div>E</form>F</div>G", "<br>BC<form>D<div>E</div></form>FG")]
    public void TemplateFragment_AllowsNestedForms(string html, string expected)
    {
        var nodes = HtmlParser.ParseFragment(html, "template");
        Assert.Equal(expected, string.Concat(nodes.Select(n => HtmlSerializer.Serialize(n, outer: true))));
    }

    [Fact]
    public async Task DeeplyNestedFormattingElements_ParseInLinearTime()
    {
        // 50,000 open <b> elements: finding a formatting element on the stack used to scan it from the
        // bottom on every tag and every text run (several seconds); from the top it takes milliseconds.
        string html = string.Concat(Enumerable.Repeat("<b>x", 50_000));
        var task = Task.Run(() =>
        {
            using var parser = new HtmlParser(html);
            return parser.Parse().Body!.FirstChild!.NodeType;
        });
        Assert.Same(task, await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(3))));
        Assert.Equal(NodeType.Element, await task);
    }

    [Fact]
    public void RawTextFragment_ReplacesNullCharacters()
    {
        var nodes = HtmlParser.ParseFragment("a\0b", "textarea");
        Assert.Equal("a�b", Assert.IsType<Text>(Assert.Single(nodes)).Data);
    }
}
