using System.Text;
using NkkinParser.Extraction;
using Xunit;

namespace NkkinParser.Tests;

/// <summary>ExtractArticle: the main content of a page without its navigation, sidebars, footers and comments.</summary>
public class ArticleTests
{
    private const string Paragraph1 =
        "The river had risen overnight, and by morning the lower fields were under water. Farmers gathered at the bridge, " +
        "comparing notes on the levels, the forecast and the long history of floods in the valley.";
    private const string Paragraph2 =
        "Officials said the dam upstream was holding, but they asked residents near the banks to move livestock, " +
        "secure their homes and prepare for more rain, which was expected to arrive late in the afternoon.";
    private const string Paragraph3 =
        "By evening the water had started to fall again. Volunteers handed out sandbags, the school opened its hall, " +
        "and the town council promised a full review of the warning system, the drainage and the road closures.";

    private static string BlogPage(string extraBody = "") => $$"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
          <title>Floods close the valley road | The Valley Times</title>
          <meta property="og:site_name" content="The Valley Times">
          <meta property="article:published_time" content="2026-12-01T08:00:00Z">
          <base href="https://news.example.com/2026/12/">
        </head>
        <body>
          <header class="site-header"><a href="/">The Valley Times</a>
            <nav class="menu"><a href="/news">News</a> <a href="/sport">Sport</a> <a href="/weather">Weather</a></nav>
          </header>
          <div class="layout">
            <aside class="sidebar"><h3>Most read</h3><ul><li><a href="/a">One story</a></li><li><a href="/b">Another story</a></li></ul></aside>
            <article class="post">
              <h1>Floods close the valley road</h1>
              <p class="byline">By <a rel="author" href="/staff/sam">Sam Rivera</a></p>
              <div class="share-buttons"><a href="https://social.example/share">Share</a> <a href="https://chat.example/share">Send</a></div>
              <div class="entry-content">
                <p>{{Paragraph1}}</p>
                <p>{{Paragraph2}}</p>
                <figure><img src="flood.jpg" alt="The bridge at dawn"><figcaption>The bridge at dawn.</figcaption></figure>
                <p>{{Paragraph3}}</p>
                <pre><code class="language-text">level: 4.2 m</code></pre>
              </div>
              <div class="related-posts"><h3>Related</h3><ul><li><a href="/x">Earlier flood</a></li><li><a href="/y">Dam history</a></li></ul></div>
            </article>
            <section id="comments" class="comments"><h3>3 comments</h3><p>Great reporting, thanks for the update on the river.</p></section>
          </div>
          {{extraBody}}
          <footer class="site-footer"><p>Copyright The Valley Times</p><a href="/privacy">Privacy</a></footer>
          <script>track();</script>
        </body>
        </html>
        """;

    [Fact]
    public void BlogPost_KeepsTheArticle_AndDropsTheRest()
    {
        var doc = HtmlParser.Parse(BlogPage());
        var article = doc.ExtractArticle()!;
        string text = article.Text;

        Assert.Contains("The river had risen overnight", text);
        Assert.Contains("Officials said the dam upstream", text);
        Assert.Contains("By evening the water had started to fall", text);
        Assert.Contains("level: 4.2 m", text);
        Assert.Contains("The bridge at dawn", text);

        foreach (var boilerplate in new[] { "Most read", "Weather", "Share", "Related", "comments", "Copyright", "Privacy", "track()" })
            Assert.DoesNotContain(boilerplate, text);
    }

    [Fact]
    public void BlogPost_TitleBylineAndMetadata()
    {
        var article = HtmlParser.Parse(BlogPage()).ExtractArticle()!;
        Assert.Equal("Floods close the valley road", article.Title);
        Assert.Equal("By Sam Rivera", article.Byline);
        Assert.Equal("The Valley Times", article.SiteName);
        Assert.Equal("en", article.Language);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero), article.Published);
        Assert.StartsWith("The river had risen overnight", article.Excerpt);
        Assert.DoesNotContain("Floods close the valley road", article.Text); // the heading repeats the title
        Assert.True(article.Length > 400);
    }

    [Fact]
    public void Content_IsACopy_WithAbsoluteUrlsAndNoPresentationalAttributes()
    {
        var doc = HtmlParser.Parse(BlogPage());
        string before = doc.DocumentElement!.OuterHtml;
        var article = doc.ExtractArticle()!;

        Assert.Equal(before, doc.DocumentElement!.OuterHtml); // the document is unchanged
        Assert.Null(article.Content.Parent);
        Assert.Equal("https://news.example.com/2026/12/flood.jpg", article.Content.QuerySelector("img")!.GetAttribute("src"));
        Assert.Equal("The bridge at dawn", article.Content.QuerySelector("img")!.GetAttribute("alt"));
        Assert.Empty(article.Content.QuerySelectorAll("[class]:not(code)"));
        Assert.Equal("language-text", article.Content.QuerySelector("code")!.ClassName);

        var kept = doc.ExtractArticle(new ArticleOptions { KeepClasses = true, ResolveUrls = false })!;
        Assert.Equal("flood.jpg", kept.Content.QuerySelector("img")!.GetAttribute("src"));
        Assert.NotEmpty(kept.Content.QuerySelectorAll(".entry-content"));
    }

    [Fact]
    public void Markdown_And_Html_Outputs()
    {
        var article = HtmlParser.Parse(BlogPage()).ExtractArticle()!;
        Assert.Contains("The river had risen overnight", article.ToMarkdown());
        Assert.Contains("```text", article.ToMarkdown());
        Assert.Contains("<p>The river had risen overnight", article.Html);
    }

    [Fact]
    public void LinkHeavyLists_AreRemoved_ButContentListsStay()
    {
        string lists = """
            <div class="tags"><ul><li><a href="/t/1">flood</a></li><li><a href="/t/2">river</a></li><li><a href="/t/3">valley</a></li></ul></div>
            """;
        var article = HtmlParser.Parse(BlogPage(lists).Replace("<p>" + Paragraph3 + "</p>",
            "<p>" + Paragraph3 + "</p><ul><li>Move livestock to higher ground, away from the banks.</li><li>Keep sandbags at every door that faces the river.</li></ul>")).ExtractArticle()!;
        Assert.Contains("Move livestock to higher ground", article.Text);
        Assert.DoesNotContain("valley\n", article.Text);
    }

    [Fact]
    public void HiddenElements_AreRemoved()
    {
        var page = BlogPage().Replace("<p>" + Paragraph2 + "</p>",
            "<p>" + Paragraph2 + "</p><p hidden>Secret one.</p><p style=\"display: none\">Secret two.</p><p aria-hidden=\"true\">Secret three.</p>");
        var text = HtmlParser.Parse(page).ExtractArticle()!.Text;
        Assert.DoesNotContain("Secret", text);
    }

    [Fact]
    public void ShortPage_StillReturnsItsText()
    {
        var article = HtmlParser.Parse("<title>Note</title><body><div class='content'><p>Just one short paragraph of text here.</p></div><footer>f</footer>").ExtractArticle();
        Assert.NotNull(article);
        Assert.Contains("Just one short paragraph", article!.Text);
    }

    [Fact]
    public void EmptyPage_ReturnsNull()
    {
        Assert.Null(HtmlParser.Parse("<title>x</title><body><script>a()</script></body>").ExtractArticle());
        Assert.Null(HtmlParser.Parse("<frameset><frame src=a></frameset>").ExtractArticle());
    }

    [Fact]
    public void SiblingParagraphs_SplitAcrossContainers_AreJoined()
    {
        var sb = new StringBuilder("<title>Long read about rivers and the people who live by them</title><body><nav>a b c</nav><main>");
        for (int i = 0; i < 4; i++)
            sb.Append($"<div class='chunk'><p>{Paragraph1} Part {i}.</p><p>{Paragraph2}</p></div>");
        sb.Append("</main></body>");
        var article = HtmlParser.Parse(sb.ToString()).ExtractArticle()!;
        for (int i = 0; i < 4; i++) Assert.Contains($"Part {i}.", article.Text);
    }

    [Fact]
    public void TitleWithoutSiteName()
    {
        Assert.Equal("A guide to keeping bees in the city",
            HtmlParser.Parse("<title>A guide to keeping bees in the city - Garden Weekly</title><p>" + Paragraph1 + "</p>").ExtractArticle()!.Title);
        Assert.Equal("Bees",
            HtmlParser.Parse("<title>Bees</title><p>" + Paragraph1 + "</p>").ExtractArticle()!.Title);
    }

    [Fact]
    public void DeepInput_DoesNotOverflow()
    {
        const int depth = 100_000;
        var html = "<title>Deep</title>" + string.Concat(Enumerable.Repeat("<div>", depth)) + "<p>" + Paragraph1 + "</p>";
        var article = HtmlParser.Parse(html).ExtractArticle();
        Assert.NotNull(article);
        Assert.Contains("The river had risen", article!.Text);
    }

    [Fact]
    public void RandomMarkup_NeverThrows()
    {
        string[] vocabulary =
        [
            "<div>", "</div>", "<p>", "</p>", "<b>", "<a href=x>", "</a>", "<ul>", "<li>", "</ul>", "<table>", "<tr>", "<td>",
            "</table>", "<pre>", "</pre>", "<h1>", "<h2>", "<article>", "<nav>", "<aside>", "<footer>", "<div class=comment>",
            "<div class=content>", "<p class=byline>", "<img src=a>", "<figure>", "<form>", "<input>", "<!--c-->", "<svg>",
            "<math>", "<script>", "</script>", "text, more text", " ", "Lorem ipsum dolor sit amet, consectetur.", "<br>",
        ];
        var rng = new Random(20261219);
        for (int i = 0; i < 1500; i++)
        {
            var sb = new StringBuilder("<title>Random page</title>");
            for (int n = rng.Next(1, 80); n > 0; n--) sb.Append(vocabulary[rng.Next(vocabulary.Length)]);
            var article = HtmlParser.Parse(sb.ToString()).ExtractArticle();
            if (article is null) continue;
            Assert.Null(article.Content.Parent);
            _ = article.Text;
            _ = article.ToMarkdown();
        }
    }
}
