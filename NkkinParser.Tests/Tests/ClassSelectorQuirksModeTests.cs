using NkkinParser.Indexing;
using Xunit;

namespace NkkinParser.Tests;

// Class and id selectors compare as browsers compare them: exactly in a no-quirks document (one with
// <!DOCTYPE html>), ASCII case-insensitively in a quirks-mode document (no or an old DOCTYPE).
// getElementsByClassName follows the same rule; classList (ClassList, HasClass, AddClass, RemoveClass,
// ToggleClass) and getElementById always compare exactly.
public sealed class ClassSelectorQuirksModeTests
{
    private const string Markup = "<div id=Main class='Card big'><p class='card' id=main>x</p><span class='CARD'>y</span></div>";
    private const string Standards = "<!DOCTYPE html>" + Markup;
    private const string Quirks = Markup; // no DOCTYPE

    private static string[] Ids(IEnumerable<Element> elements) => elements.Select(e => e.TagName).ToArray();

    private static string[] Query(Document document, string selector)
    {
        var plain = Ids(document.QuerySelectorAll(selector));
        var indexed = Ids(document.QuerySelectorAll(selector, new DocumentIndex(document)));
        var fromBody = Ids(document.Body!.QuerySelectorAll(selector));
        Assert.Equal(plain, indexed);
        Assert.Equal(plain, fromBody);
        Assert.Equal(plain.FirstOrDefault(), document.QuerySelector(selector)?.TagName);
        Assert.Equal(plain.FirstOrDefault(), document.QuerySelector(selector, new DocumentIndex(document))?.TagName);
        return plain;
    }

    [Theory]
    [InlineData(".card", new[] { "p" }, new[] { "div", "p", "span" })]
    [InlineData(".Card", new[] { "div" }, new[] { "div", "p", "span" })]
    [InlineData(".CARD.big", new string[0], new[] { "div" })]
    [InlineData("#main", new[] { "p" }, new[] { "div", "p" })]
    [InlineData("#MAIN", new string[0], new[] { "div", "p" })]
    [InlineData("div:is(.card, .big)", new[] { "div" }, new[] { "div" })]
    [InlineData("body :not(.card)", new[] { "div", "span" }, new string[0])]
    [InlineData("div:has(> .card)", new[] { "div" }, new[] { "div" })]
    [InlineData("span:has(> .card)", new string[0], new string[0])]
    [InlineData(".card, #MAIN", new[] { "p" }, new[] { "div", "p", "span" })]
    [InlineData("#main#Main", new string[0], new[] { "div", "p" })]
    // Attribute selectors are not class or id selectors: they keep their own rules in either mode.
    [InlineData("[class~=card]", new[] { "p" }, new[] { "p" })]
    [InlineData("[id=main]", new[] { "p" }, new[] { "p" })]
    public void ClassAndIdSelectorsFollowTheDocumentMode(string selector, string[] standards, string[] quirks)
    {
        Assert.Equal(standards, Query(HtmlParser.Parse(Standards), selector));
        Assert.Equal(quirks, Query(HtmlParser.Parse(Quirks), selector));
    }

    [Fact]
    public void MatchesClosestAndQueryValuesFollowTheDocumentMode()
    {
        foreach (var (html, quirks) in new[] { (Standards, false), (Quirks, true) })
        {
            var document = HtmlParser.Parse(html);
            var p = document.QuerySelector("p")!;
            Assert.True(p.Matches(".card"));
            Assert.Equal(quirks, p.Matches(".CARD"));
            Assert.Equal(quirks, p.Matches("#MAIN"));
            Assert.Equal(quirks ? "p" : "div", p.Closest(".Card")!.TagName);
            Assert.Equal(quirks, new NkkinParser.Selectors.CompiledSelector(".CARD").Matches(p));
            Assert.Equal(quirks ? "y" : null, document.QueryValue("span.card::text"));
        }
    }

    [Fact]
    public void StreamQueryFollowsTheDocumentMode()
    {
        Assert.Equal(1, HtmlStreamQuery.Count(Standards, ".card"));
        Assert.Equal(3, HtmlStreamQuery.Count(Quirks, ".card"));
        Assert.Equal(0, HtmlStreamQuery.Count(Standards, "#MAIN"));
        Assert.Equal(2, HtmlStreamQuery.Count(Quirks, "#MAIN"));
    }

    [Fact]
    public void QuirksModeFoldsOnlyAsciiLetters()
    {
        // U+212A KELVIN SIGN and U+017F LONG S fold to "k" and "s" under Unicode rules, not under ASCII ones.
        var document = HtmlParser.Parse("<p class='\u212Aey'>a</p><p class='Key'>b</p><p class='ſ'>c</p><p class='É'>d</p>");
        Assert.Equal(["b"], document.QuerySelectorAll(".key").Select(e => e.TextContent));
        Assert.Empty(document.QuerySelectorAll(".s"));
        Assert.Empty(document.QuerySelectorAll(".é"));
        Assert.Equal(["b"], document.QuerySelectorAll(".key", new DocumentIndex(document)).Select(e => e.TextContent));
        Assert.Equal(["b"], new DocumentIndex(document).GetByClass("KEY").Select(e => e.TextContent));
    }

    [Fact]
    public void GetElementsByClassNameAndTheIndexFollowTheDocumentMode()
    {
        var standards = HtmlParser.Parse(Standards);
        var quirks = HtmlParser.Parse(Quirks);
        Assert.Equal(["p"], Ids(standards.GetElementsByClassName("card")));
        Assert.Equal(["div", "p", "span"], Ids(quirks.GetElementsByClassName("card")));
        Assert.Equal(["p", "span"], Ids(quirks.Body!.FirstElementChild!.GetElementsByClassName("CARD")));
        Assert.Equal(["p"], Ids(new DocumentIndex(standards).GetByClass("card")));
        Assert.Equal(["div", "p", "span"], Ids(new DocumentIndex(quirks).GetByClass("Card")));

        // getElementById compares exactly in either mode.
        Assert.Equal("p", quirks.GetElementById("main")!.TagName);
        Assert.Equal("div", quirks.GetElementById("Main")!.TagName);
        Assert.Null(quirks.GetElementById("MAIN"));
        Assert.True(new DocumentIndex(quirks).TryGetById("Main", out var byId));
        Assert.Equal("div", byId!.TagName);
        Assert.False(new DocumentIndex(quirks).TryGetById("MAIN", out _));
    }

    [Fact]
    public void ClassListComparesExactlyInEitherMode()
    {
        var div = HtmlParser.Parse(Quirks).QuerySelector("div")!;
        Assert.True(div.HasClass("Card"));
        Assert.False(div.HasClass("card"));
        div.AddClass("card");
        Assert.Equal(["Card", "big", "card"], div.ClassList);
        div.RemoveClass("CARD");
        Assert.Equal(["Card", "big", "card"], div.ClassList);
    }

    [Fact]
    public void ElementsOutsideADocumentAreInNoQuirksMode()
    {
        var detached = new Element { TagName = "div" };
        detached.InnerHtml = "<p class=Card>x</p>";
        Assert.Empty(detached.QuerySelectorAll(".card"));
        Assert.Single(detached.QuerySelectorAll(".Card"));
    }

    [Fact]
    public void AnOldDoctypeIsQuirksMode()
    {
        var document = HtmlParser.Parse("<!DOCTYPE HTML PUBLIC \"-//W3C//DTD HTML 4.0 Transitional//EN\"><p class=Card>x</p>");
        Assert.Single(document.QuerySelectorAll(".card"));
        // Limited quirks (HTML 4.01 Transitional with a system id) compares exactly, as no-quirks does.
        var limited = HtmlParser.Parse("<!DOCTYPE HTML PUBLIC \"-//W3C//DTD HTML 4.01 Transitional//EN\" \"http://www.w3.org/TR/html4/loose.dtd\"><p class=Card>x</p>");
        Assert.Empty(limited.QuerySelectorAll(".card"));
    }
}
