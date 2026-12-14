using System.Collections.Immutable;
using System.Linq;
using Xunit;

namespace NkkinParser.Tests;

public class SelectorTests
{
    [Fact]
    public void Selectors_ShouldNotBeBlockedByTextNodes()
    {
        var html = "<div>Text content <p>Found me</p></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        // The 'p' is a sibling of a Text node. The current bug will miss it.
        var paras = doc.QuerySelectorAll("p");
        Assert.Single(paras);
        Assert.Equal("p", paras[0].TagName);
    }

    [Fact]
    public void Indexing_ShouldNotBeBlockedByTextNodes()
    {
        var html = "<div>Text content <p class='target'>Found me</p></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var index = new Indexing.DocumentIndex(doc, new ArenaAllocator());
        var elements = index.GetByClass("target");

        Assert.Single(elements);
    }

    [Fact]
    public void ClassMatching_ShouldBeExact()
    {
        var html = "<div class='interactive-element'></div><div class='active'></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var active = doc.QuerySelectorAll(".active");
        Assert.Single(active); // Should NOT match 'interactive-element'
    }

    [Fact]
    public void CommaSeparatedSelectorList_MatchesUnionOfBranches()
    {
        var html = "<div><a href='/x'>Link</a><p>Para</p><span class='c'>Span</span><div id='search'>Search</div></div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        var results = doc.QuerySelectorAll("a[href], p, span.c, #search");

        Assert.Equal(4, results.Length);
        Assert.Contains(results, e => e.TagName == "a");
        Assert.Contains(results, e => e.TagName == "p");
        Assert.Contains(results, e => e.TagName == "span");
        Assert.Contains(results, e => e.Attributes.Get("id") == "search");
    }

    [Fact]
    public void CommaSeparatedSelectorList_DoesNotDuplicateElementMatchingMultipleBranches()
    {
        var html = "<div id='both' class='both'>Match</div>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();

        // The div matches both '#both' and '.both' - it should only appear once.
        var results = doc.QuerySelectorAll("#both, .both");

        Assert.Single(results);
    }

    [Fact]
    public void CommaSeparatedSelectorList_ReturnsDocumentOrder_WithAndWithoutIndex()
    {
        var html = "<main><p id='first'></p><a id='second'></a><p id='third'></p></main>";
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();
        using var arena = new ArenaAllocator();
        var index = new Indexing.DocumentIndex(doc, arena);

        var expected = new[] { "first", "second", "third" };
        Assert.Equal(expected, doc.QuerySelectorAll("a, p").Select(e => e.Attributes.Get("id")).ToArray());
        Assert.Equal(expected, doc.QuerySelectorAll("a, p", index).Select(e => e.Attributes.Get("id")).ToArray());
        Assert.Equal("first", doc.QuerySelector("a, p", index)!.Attributes.Get("id"));
    }

    [Fact]
    public void SelectorCache_DoesNotLeakIndexAcrossDifferentDocuments()
    {
        var htmlA = "<div><span id='target'>A</span></div>";
        var htmlB = "<div><p id='target'>B</p></div>";

        using var parserA = new HtmlParser(htmlA);
        var docA = parserA.Parse();
        using var arenaA = new ArenaAllocator();
        var indexA = new Indexing.DocumentIndex(docA, arenaA);

        using var parserB = new HtmlParser(htmlB);
        var docB = parserB.Parse();
        using var arenaB = new ArenaAllocator();
        var indexB = new Indexing.DocumentIndex(docB, arenaB);

        // Same selector text, same shared static cache, two different documents/indexes.
        var resultA = docA.QuerySelector("#target", indexA);
        var resultB = docB.QuerySelector("#target", indexB);

        Assert.NotNull(resultA);
        Assert.Equal("span", resultA!.TagName);
        Assert.NotNull(resultB);
        Assert.Equal("p", resultB!.TagName);
    }

    [Fact]
    public void Query_WithIndexFromAnotherDocument_UsesTheQueriedDocument()
    {
        var indexedDocument = HtmlParser.Parse("<p class=source>source</p>");
        var otherDocument = HtmlParser.Parse("<span class=target>target</span>");
        var index = new Indexing.DocumentIndex(indexedDocument);

        Assert.Equal("target", otherDocument.QuerySelector(".target", index)!.TextContent);
        Assert.Null(otherDocument.QuerySelector(".source", index));
        Assert.Equal(new[] { "target" }, otherDocument.QuerySelectorAll("span", index).Select(e => e.TextContent).ToArray());
    }

    [Fact]
    public void DocumentIndex_LookupsCannotMutateItsInternalCandidates()
    {
        var document = HtmlParser.Parse("<p class=target>keep</p>");
        var index = new Indexing.DocumentIndex(document);
        var exposed = index.GetByClass("target")!;
        exposed.Clear();

        Assert.Equal("keep", document.QuerySelector(".target", index)!.TextContent);
        Assert.Single(index.GetByClass("target")!);
    }

    [Fact]
    public void SelectionAndIndexing_HandleDeepTreesWithoutRecursiveTraversal()
    {
        const int depth = 10_000;
        var document = new Document();
        var root = new Element { TagName = "root" };
        document.DocumentElement = root;
        document.AppendChild(root);

        var current = root;
        for (int i = 0; i < depth; i++)
        {
            var child = new Element { TagName = "div" };
            current.AppendChild(child);
            current = child;
        }
        current.Attributes.Add("id", "deepest");

        using var arena = new ArenaAllocator();
        var index = new Indexing.DocumentIndex(document, arena);

        Assert.Equal(depth, document.QuerySelectorAll("div").Length);
        Assert.Same(current, document.QuerySelector("#deepest", index));
    }
}
