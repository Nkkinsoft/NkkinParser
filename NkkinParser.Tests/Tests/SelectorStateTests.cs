using Xunit;

namespace NkkinParser.Tests;

/// <summary>:lang(), :dir(), :default, :in-range/:out-of-range, :open, :heading and :defined.</summary>
public class SelectorStateTests
{
    private static string[] Ids(Document doc, string selector) =>
        doc.QuerySelectorAll(selector).Select(e => e.Id).Where(id => id.Length > 0).ToArray();

    [Fact]
    public void Lang_UsesTheNearestLangAttribute_WithExtendedFiltering()
    {
        var doc = HtmlParser.Parse("""
            <html lang="en-US"><body>
            <p id=a>English</p>
            <div lang="de-CH"><p id=b>Swiss German</p><p id=c lang="fr">French</p></div>
            <p id=d lang="">unknown</p>
            <p id=e lang="zh-Hant-TW">Chinese</p>
            <svg><text id=f xml:lang="es">hola</text></svg>
            </body></html>
            """);
        Assert.Equal(["a"], Ids(doc, "p:lang(en)"));
        Assert.Equal(["a"], Ids(doc, "p:lang(EN-us)"));
        Assert.Empty(Ids(doc, "p:lang(en-GB)"));
        Assert.Equal(["b"], Ids(doc, "p:lang(\"*-CH\")"));
        Assert.Equal(["b", "c"], Ids(doc, "p:lang(de, fr)"));
        Assert.Equal(["e"], Ids(doc, "p:lang(zh-TW)")); // extended filtering skips the script subtag
        Assert.Equal(["a", "b", "c", "e"], Ids(doc, "p:lang(\\*)"));
        Assert.Equal(["f"], Ids(doc, "text:lang(es)"));
    }

    [Fact]
    public void Dir_InheritsAndReadsTextForAuto()
    {
        var doc = HtmlParser.Parse("""
            <p id=a>plain</p>
            <div dir=rtl><p id=b>inherits rtl</p><p id=c dir=ltr>back to ltr</p></div>
            <p id=d dir=auto>שלום world</p>
            <p id=e dir=auto>hello עולם</p>
            <p id=f><bdi id=g>مرحبا</bdi></p>
            """);
        Assert.Equal(["b", "d"], Ids(doc, "p:dir(rtl)"));
        Assert.Equal(["a", "c", "e", "f"], Ids(doc, "p:dir(ltr)"));
        Assert.Equal(["g"], Ids(doc, "bdi:dir(rtl)"));
        Assert.Empty(doc.QuerySelectorAll(":dir(sideways)")); // an invalid argument matches nothing
    }

    [Fact]
    public void Default_CheckedSelectedAndFirstSubmitButton()
    {
        var doc = HtmlParser.Parse("""
            <form id=f1>
              <input id=c1 type=checkbox checked><input id=c2 type=checkbox>
              <select><option id=o1>a</option><option id=o2 selected>b</option></select>
              <button id=b0 type=button>no</button>
              <button id=b1>first submit</button>
              <input id=b2 type=submit>
            </form>
            <form id=f2><input id=b3 type=image src=x></form>
            <button id=b4 form=f2>outside, but owned by f2 and later in the tree</button>
            <button id=b5>no form</button>
            """);
        Assert.Equal(["c1", "o2", "b1", "b3"], Ids(doc, ":default"));
    }

    [Fact]
    public void InRange_And_OutOfRange()
    {
        var doc = HtmlParser.Parse("""
            <input id=n1 type=number min=1 max=10 value=5>
            <input id=n2 type=number min=1 max=10 value=11>
            <input id=n3 type=number min=1 value=-2.5>
            <input id=n4 type=number min=1 max=10>
            <input id=n5 type=number value=50>
            <input id=r1 type=range value=500>
            <input id=d1 type=date min=2026-01-01 max=2026-12-31 value=2027-01-05>
            <input id=d2 type=date min=2026-01-01 value=2026-06-01>
            <input id=t1 type=time min=22:00 max=06:00 value=23:30>
            <input id=t2 type=time min=22:00 max=06:00 value=12:00>
            <input id=x1 type=text min=1 max=2 value=5>
            <input id=dis type=number min=1 max=2 value=5 disabled>
            """);
        Assert.Equal(["n1", "n4", "r1", "d2", "t1"], Ids(doc, ":in-range"));
        Assert.Equal(["n2", "n3", "d1", "t2"], Ids(doc, ":out-of-range"));
    }

    [Fact]
    public void Open_Heading_Defined()
    {
        var doc = HtmlParser.Parse("""
            <details id=d1 open><summary>s</summary></details><details id=d2></details><dialog id=g1 open>x</dialog>
            <h1 id=h1>a</h1><h2 id=h2>b</h2><h3 id=h3>c</h3><h6 id=h6>d</h6><header id=hd>not a heading</header>
            <my-widget id=w>custom</my-widget><svg><g id=s></g></svg>
            """);
        Assert.Equal(["d1", "g1"], Ids(doc, ":open"));
        Assert.Equal(["h1", "h2", "h3", "h6"], Ids(doc, ":heading"));
        Assert.Equal(["h1", "h3"], Ids(doc, ":heading(1, 3)"));
        Assert.Empty(doc.QuerySelectorAll(":heading(7)"));
        Assert.Contains("s", Ids(doc, ":defined"));
        Assert.DoesNotContain("w", Ids(doc, ":defined"));
        Assert.Equal(["w"], Ids(doc, ":not(:defined)"));
    }

    [Fact]
    public void NewPseudoClasses_WorkInMatchesAndClosest()
    {
        var doc = HtmlParser.Parse("<div lang=fr><p><span id=s>x</span></p></div>");
        var span = doc.GetElementById("s")!;
        Assert.True(span.Matches(":lang(fr)"));
        Assert.Equal("div", span.Closest("[lang]:lang(fr)")!.TagName);
    }
}
