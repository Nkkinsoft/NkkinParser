using Xunit;

namespace NkkinParser.Tests;

/// <summary>Misnested formatting cases with the results a WHATWG-conformant browser produces.</summary>
public class AdoptionAgencySpecTests
{
    private static string Body(string html)
    {
        using var parser = new HtmlParser("<body>" + html + "</body>");
        var doc = parser.Parse();
        var body = doc.QuerySelector("body");
        Assert.NotNull(body);
        return body!.InnerHtml;
    }

    [Theory]
    [InlineData("<b>1<p>2</b>3</p>", "<b>1</b><p><b>2</b>3</p>")]
    [InlineData("<a>1<a>2</a>", "<a>1</a><a>2</a>")]
    [InlineData("<b><i>x</b>y</i>", "<b><i>x</i></b><i>y</i>")]
    [InlineData("<p>1<b>2<i>3</b>4</i>5</p>", "<p>1<b>2<i>3</i></b><i>4</i>5</p>")]
    [InlineData("<b>1</b><p>2</p>", "<b>1</b><p>2</p>")]
    [InlineData("<p><b>x</p>y", "<p><b>x</b></p><b>y</b>")]
    [InlineData("<b>1<div>2<div>3</b>4</div>5</div>", "<b>1</b><div><b>2</b><div><b>3</b>4</div>5</div>")]
    [InlineData("<p><b>x</p><p>y", "<p><b>x</b></p><p><b>y</b></p>")]
    [InlineData("<table><tr><td><b>x</td><td>y</td></tr></table>", "<table><tbody><tr><td><b>x</b></td><td>y</td></tr></tbody></table>")]
    [InlineData("<b>a<table><tr><td>x</td></tr></table>b", "<b>a<table><tbody><tr><td>x</td></tr></tbody></table>b</b>")]
    [InlineData("<i>a<b>b</i>c</b>d", "<i>a<b>b</b></i><b>c</b>d")]
    public void MisnestedFormatting_MatchesBrowsers(string html, string expected) =>
        Assert.Equal(expected, Body(html));
}
