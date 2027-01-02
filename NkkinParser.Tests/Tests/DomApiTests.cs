using NkkinParser.Indexing;
using Xunit;

namespace NkkinParser.Tests;

public class DomApiTests
{
    [Fact]
    public void StaticParse_String_ReturnsUsableTree()
    {
        var doc = HtmlParser.Parse("<title> My   page </title><p>x</p>");
        Assert.Equal("My page", doc.Title);
        Assert.Equal("head", doc.Head!.TagName);
        Assert.Equal("body", doc.Body!.TagName);
        Assert.Equal("x", doc.QuerySelector("p")!.TextContent);
    }

    [Fact]
    public void Element_Navigation()
    {
        var doc = HtmlParser.Parse("<ul id=list class='a b a'> <li>1</li> text <li>2</li><!--c--><li>3</li> </ul>");
        var ul = doc.QuerySelector("ul")!;
        var items = ul.Children.ToList();

        Assert.Equal("list", ul.Id);
        Assert.Equal(new[] { "a", "b" }, ul.ClassList);
        Assert.True(ul.HasClass("b"));
        Assert.False(ul.HasClass("B"));
        Assert.Equal(3, ul.ChildElementCount);
        Assert.Equal("1", ul.FirstElementChild!.TextContent);
        Assert.Equal("3", ul.LastElementChild!.TextContent);
        Assert.Same(items[1], items[0].NextElementSibling);
        Assert.Same(items[1], items[2].PreviousElementSibling);
        Assert.Same(ul, items[0].ParentElement);
        Assert.Same(doc, items[0].OwnerDocument);
        Assert.Equal(new[] { "ul", "body", "html" }, items[0].Ancestors().Select(e => e.TagName));
        Assert.Equal(new[] { "li", "li", "li" }, ul.Descendants().Select(e => e.TagName));
        Assert.True(ul.Contains(items[2].FirstChild));
        Assert.Null(ul.GetAttribute("missing"));
        Assert.Equal("", doc.QuerySelector("li")!.GetAttribute("class") ?? "");
    }

    [Fact]
    public void Descendants_SkipTemplateContentUnlessRootedAtTheTemplate()
    {
        var doc = HtmlParser.Parse("<div><template><p>t</p></template><span>s</span></div>");
        var div = doc.QuerySelector("div")!;
        Assert.Equal(new[] { "template", "span" }, div.Descendants().Select(e => e.TagName));
        Assert.Equal(new[] { "p" }, div.FirstElementChild!.Descendants().Select(e => e.TagName));
    }

    [Fact]
    public void Matches_And_Closest()
    {
        var doc = HtmlParser.Parse("<div class=card><p><a href=/x>go</a></p></div>");
        var link = doc.QuerySelector("a")!;

        Assert.True(link.Matches("div.card a[href]"));
        Assert.False(link.Matches("span"));
        Assert.Same(doc.QuerySelector(".card"), link.Closest(".card"));
        Assert.Same(link, link.Closest("a"));
        Assert.Null(link.Closest("table"));
    }

    [Fact]
    public void Attributes_SetReplaceAndRemove()
    {
        var doc = HtmlParser.Parse("<p id=a title=short data-x=1>x</p>");
        var p = doc.QuerySelector("p")!;

        p.SetAttribute("TITLE", "a much longer title than before");
        p.SetAttribute("id", "b");
        p.SetAttribute("Lang", "ar");
        Assert.True(p.RemoveAttribute("data-x"));
        Assert.False(p.RemoveAttribute("data-x"));

        Assert.Equal("<p id=\"b\" title=\"a much longer title than before\" lang=\"ar\">x</p>", p.OuterHtml);
        Assert.Equal("ar", p.Attributes["lang"]);

        // Many growing edits stay correct (the value buffer is compacted along the way).
        for (int i = 0; i < 200; i++) p.SetAttribute("title", new string('t', i));
        Assert.Equal(new string('t', 199), p.GetAttribute("title"));
        Assert.Equal("b", p.Id);
        Assert.Equal("ar", p.GetAttribute("lang"));
    }

    [Fact]
    public void Classes_AddAndRemove()
    {
        var doc = HtmlParser.Parse("<p class='a  b'>x</p>");
        var p = doc.QuerySelector("p")!;

        p.AddClass("c");
        p.AddClass("a");
        Assert.Equal(new[] { "a", "b", "c" }, p.ClassList);
        p.RemoveClass("B"); // class names compare exactly, as classList does: nothing to remove
        Assert.Equal(new[] { "a", "b", "c" }, p.ClassList);
        p.RemoveClass("b");
        Assert.Equal("a c", p.ClassName);
        Assert.Same(p, doc.QuerySelector(".c"));
    }

    [Fact]
    public void Mutation_BuildAndRearrange()
    {
        var doc = HtmlParser.Parse("<ul><li>1</li><li>2</li></ul>");
        var ul = doc.QuerySelector("ul")!;

        var li = doc.CreateElement("LI");
        li.AppendChild(doc.CreateTextNode("0"));
        ul.InsertBefore(li, ul.FirstChild);

        var last = ul.LastElementChild!;
        ul.InsertBefore(last, ul.FirstChild); // move: detached from the old spot first

        var comment = doc.CreateComment("end");
        ul.AppendChild(comment);

        Assert.Equal("<ul><li>2</li><li>0</li><li>1</li><!--end--></ul>", ul.OuterHtml);

        ul.QuerySelector("li")!.Remove();
        ul.RemoveChild(comment);
        Assert.Equal("<ul><li>0</li><li>1</li></ul>", ul.OuterHtml);

        var replacement = doc.CreateElement("p");
        replacement.SetTextContent("replaced");
        ul.ReplaceWith(replacement);
        Assert.Equal("<p>replaced</p>", doc.Body!.InnerHtml);
        Assert.Null(ul.Parent);
    }

    [Fact]
    public void Mutation_RejectsInvalidTrees()
    {
        var doc = HtmlParser.Parse("<div><p>x</p></div>");
        var div = doc.QuerySelector("div")!;
        var p = doc.QuerySelector("p")!;

        Assert.Throws<ArgumentException>(() => p.AppendChild(div));          // ancestor into descendant
        Assert.Throws<ArgumentException>(() => div.AppendChild(div));        // into itself
        Assert.Throws<ArgumentException>(() => div.AppendChild(new Document()));
        Assert.Throws<InvalidOperationException>(() => p.FirstChild!.AppendChild(new Text()));
        Assert.Throws<ArgumentException>(() => div.InsertBefore(new Text(), doc.Body!));
        Assert.Throws<ArgumentException>(() => div.RemoveChild(doc.Body!));
        Assert.Throws<InvalidOperationException>(() => new Element().ReplaceWith(new Text()));
    }

    [Fact]
    public void Mutation_KeepsDocumentElementInSync()
    {
        var doc = HtmlParser.Parse("<p>x</p>");
        var html = doc.DocumentElement!;
        html.Remove();
        Assert.Null(doc.DocumentElement);

        var root = doc.CreateElement("html");
        doc.AppendChild(root);
        Assert.Same(root, doc.DocumentElement);
    }

    [Fact]
    public void Mutation_MovingRootOutOfDocument_RefreshesBothDocuments()
    {
        var source = HtmlParser.Parse("<p>source</p>");
        var target = HtmlParser.Parse("<section></section>");
        var movedRoot = source.DocumentElement!;

        target.QuerySelector("section")!.AppendChild(movedRoot);

        Assert.Null(source.DocumentElement);
        Assert.Null(source.QuerySelector("p"));

        var secondSource = HtmlParser.Parse("<p>second</p>");
        target.InsertBefore(secondSource.DocumentElement!, target.DocumentElement);

        Assert.Null(secondSource.DocumentElement);
        Assert.Same(target.FirstChild, target.DocumentElement);
    }

    [Fact]
    public void QueriesAndIndex_SeeMutations()
    {
        var doc = HtmlParser.Parse("<div id=box></div>");
        var span = doc.CreateElement("span");
        span.ClassName = "new";
        doc.QuerySelector("#box")!.AppendChild(span);

        Assert.Same(span, doc.QuerySelector("#box > span.new"));
        Assert.Same(span, doc.QuerySelector(".new", new DocumentIndex(doc)));
    }

    [Fact]
    public void CloneNode_CopiesDeepAndShallow()
    {
        var doc = HtmlParser.Parse("<div id=a class=c><p>x<b>y</b></p><!--z--></div>");
        var div = doc.QuerySelector("div")!;

        var deep = (Element)div.CloneNode();
        var shallow = (Element)div.CloneNode(deep: false);

        Assert.Null(deep.Parent);
        Assert.Equal(div.OuterHtml, deep.OuterHtml);
        Assert.Equal("<div id=\"a\" class=\"c\"></div>", shallow.OuterHtml);

        deep.SetAttribute("id", "copy");
        deep.QuerySelector("b")!.SetTextContent("changed");
        Assert.Equal("a", div.Id);
        Assert.Equal("xy", div.QuerySelector("p")!.TextContent);

        var docCopy = (Document)doc.CloneNode();
        Assert.NotNull(docCopy.DocumentElement);
        Assert.Equal(doc.OuterHtml, docCopy.OuterHtml);
    }

    [Fact]
    public void CloneNode_DeepTree_DoesNotOverflow()
    {
        var html = string.Concat(Enumerable.Repeat("<div>", 100_000)) + "x";
        var doc = HtmlParser.Parse(html);
        var copy = doc.CloneNode();
        Assert.Equal(100_000 + 2, ((Document)copy).DocumentElement!.Descendants().Count());
    }

    [Theory]
    [InlineData(null, "https://site.test/dir/page", "next", "https://site.test/dir/next")]
    [InlineData(null, "https://site.test/dir/page", "/root", "https://site.test/root")]
    [InlineData(null, "https://site.test/dir/page", "//cdn.test/a.js", "https://cdn.test/a.js")]
    [InlineData(null, "https://site.test/dir/page", "https://other.test/x", "https://other.test/x")]
    [InlineData("https://base.test/b/", "https://site.test/dir/page", "x", "https://base.test/b/x")]
    [InlineData("https://base.test/b/", "https://site.test/dir/page", "", "https://base.test/b/")]
    [InlineData("/sub/", "https://site.test/dir/page", "x", "https://site.test/sub/x")]
    [InlineData(null, null, "https://abs.test/", "https://abs.test/")]
    [InlineData(null, null, "relative", null)]
    [InlineData(null, null, "/rooted", null)]
    public void ResolveUrl_UsesBaseElementAndBaseUri(string? baseHref, string? documentUrl, string href, string? expected)
    {
        var head = baseHref is null ? "" : $"<base href='{baseHref}'>";
        var doc = HtmlParser.Parse($"{head}<a href='{href}'>x</a>");
        if (documentUrl is not null) doc.BaseUri = new Uri(documentUrl);

        Assert.Equal(expected, doc.QuerySelector("a")!.ResolveUrl()?.AbsoluteUri);
    }

    [Fact]
    public void ResolveUrl_MissingAttribute_IsNull()
    {
        var doc = HtmlParser.Parse("<img>");
        doc.BaseUri = new Uri("https://site.test/");
        Assert.Null(doc.QuerySelector("img")!.ResolveUrl("src"));
    }

    [Fact]
    public void ResolveUrl_DetachedElement_AllowsExplicitFileUris()
    {
        var link = new Element();
        link.SetAttribute("href", "file:///C:/pages/index.html");
        Assert.Equal("file:///C:/pages/index.html", link.ResolveUrl()!.AbsoluteUri);
    }
}
