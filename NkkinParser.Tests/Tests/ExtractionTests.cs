using NkkinParser;
using NkkinParser.Extraction;
using Xunit;

namespace NkkinParser.Tests;

public class ExtractionTests
{
    private static Document Parse(string html, string? baseUri = null)
    {
        var document = HtmlParser.Parse(html);
        if (baseUri is not null) document.BaseUri = new Uri(baseUri);
        return document;
    }

    // ---- Tables -------------------------------------------------------------------------------

    [Fact]
    public void Table_WithTheadAndBody()
    {
        var table = Parse("""
            <table><caption> Prices </caption>
              <thead><tr><th>Name</th><th>Price</th></tr></thead>
              <tbody><tr><td>Apple</td><td>1.20</td></tr><tr><td>Pear <b>(ripe)</b></td><td>0.90</td></tr></tbody>
              <tfoot><tr><td>Total</td><td>2.10</td></tr></tfoot>
            </table>
            """).ExtractTables().Single();

        Assert.Equal("Prices", table.Caption);
        Assert.Equal(["Name", "Price"], table.Headers);
        Assert.Equal(2, table.ColumnCount);
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal(["Pear (ripe)", "0.90"], table.Rows[1]);
        Assert.Equal(["Total", "2.10"], table.Rows[2]);
        Assert.Equal("1.20", table.ToDictionaries()[0]["Price"]);
    }

    [Fact]
    public void Table_LeadingThRowIsTheHeader()
    {
        var table = Parse("<table><tr><th>A<th>B<tr><td>1<td>2</table>").ExtractTables()[0];
        Assert.Equal(["A", "B"], table.Headers);
        Assert.Single(table.Rows);
    }

    [Fact]
    public void Table_WithoutHeader()
    {
        var table = Parse("<table><tr><td>1<td>2<tr><td>3</table>").ExtractTables()[0];
        Assert.Empty(table.Headers);
        Assert.Equal(["3", ""], table.Rows[1]);
        Assert.Equal(["Column1", "Column2"], table.ToDictionaries()[0].Keys);
    }

    [Fact]
    public void Table_ExpandsRowspanAndColspan()
    {
        var table = Parse("""
            <table>
              <tr><th rowspan=2>Region</th><th colspan=2>Sales</th></tr>
              <tr><th>Q1</th><th>Q2</th></tr>
              <tr><td rowspan=2>North</td><td>10</td><td>20</td></tr>
              <tr><td>30</td><td>40</td></tr>
              <tr><td colspan="3px">all</td></tr>
            </table>
            """).ExtractTables()[0];

        Assert.Equal(2, table.HeaderRows.Count);
        Assert.Equal(["Region", "Sales Q1", "Sales Q2"], table.Headers);
        Assert.Equal(["North", "10", "20"], table.Rows[0]);
        Assert.Equal(["North", "30", "40"], table.Rows[1]);
        Assert.Equal(["all", "all", "all"], table.Rows[2]);
    }

    [Fact]
    public void Table_RowspanZeroReachesTheEndOfTheGroup()
    {
        var table = Parse("<table><tbody><tr><td rowspan=0>x<td>1<tr><td>2<tr><td>3</tbody><tbody><tr><td>a<td>b</tbody></table>").ExtractTables()[0];
        Assert.Equal(["x", "2"], table.Rows[1]);
        Assert.Equal(["x", "3"], table.Rows[2]);
        Assert.Equal(2, table.ColumnCount);
        Assert.Equal(["a", "b"], table.Rows[3]);
    }

    [Fact]
    public void Table_NestedTablesAreSeparate()
    {
        var tables = Parse("<table><tr><td>outer<table><tr><td>inner</table></td><td>2</table>").ExtractTables();
        Assert.Equal(2, tables.Length);
        Assert.StartsWith("outer", tables[0].Rows[0][0]);
        Assert.EndsWith("inner", tables[0].Rows[0][0]);
        Assert.Equal("2", tables[0].Rows[0][1]);
        Assert.Equal(["inner"], tables[1].Rows[0]);
    }

    [Fact]
    public void Table_DuplicateHeadersGetSuffixes_AndCsvQuotes()
    {
        var table = Parse("<table><tr><th>A<th>A<th><tr><td>x,y<td>say \"hi\"<td>z</table>").ExtractTables()[0];
        Assert.Equal(["A", "A_2", "Column3"], table.ToDictionaries()[0].Keys);
        Assert.Equal("A,A,\r\n\"x,y\",\"say \"\"hi\"\"\",z\r\n", table.ToCsv());
    }

    [Fact]
    public void Table_HugeSpansAreCapped()
    {
        var table = Parse("<table><tr><td colspan=999999999 rowspan=999999>x</table>").ExtractTables()[0];
        Assert.Equal(1000, table.ColumnCount);
        Assert.Single(table.Rows);
    }

    [Fact]
    public void ReadTable_RejectsOtherElements()
    {
        var div = Parse("<div></div>").QuerySelector("div")!;
        Assert.Throws<ArgumentException>(() => div.ReadTable());
    }

    // ---- Links and images ---------------------------------------------------------------------

    [Fact]
    public void Links_AreResolvedAgainstBase()
    {
        var document = Parse("""
            <head><base href="/docs/"></head>
            <body>
              <a href="intro.html" rel="nofollow ugc" title="t">  Intro
                 page </a>
              <a href="https://other.test/x"><img alt="Logo"></a>
              <a name="no-href">x</a>
              <map><area href="/area" alt="A"></map>
              <template><a href="/inert">no</a></template>
            </body>
            """, "https://site.test/home/index.html");

        var links = document.ExtractLinks();
        Assert.Equal(3, links.Length);
        Assert.Equal("https://site.test/docs/intro.html", links[0].Url!.AbsoluteUri);
        Assert.Equal("Intro page", links[0].Text);
        Assert.True(links[0].IsNoFollow);
        Assert.Equal("t", links[0].Title);
        Assert.Equal("Logo", links[1].Text);
        Assert.True(links[1].IsExternalTo(document.BaseUri!));
        Assert.False(links[0].IsExternalTo(document.BaseUri!));
        Assert.Equal("https://site.test/area", links[2].Url!.AbsoluteUri);
    }

    [Fact]
    public void Links_WithoutBaseKeepOnlyAbsoluteUrls()
    {
        var links = Parse("<a href=/x>x</a><a href=https://a.test/>a</a>").ExtractLinks();
        Assert.Null(links[0].Url);
        Assert.Equal("/x", links[0].Href);
        Assert.NotNull(links[1].Url);
    }

    [Fact]
    public void Images_WithSrcset()
    {
        var images = Parse("<img src=a.png alt=A width=10 height=x><img srcset='b.png 1x, c.png 2x'><img>", "https://s.test/p/").ExtractImages();
        Assert.Equal(2, images.Length);
        Assert.Equal("https://s.test/p/a.png", images[0].Url!.AbsoluteUri);
        Assert.Equal("A", images[0].Alt);
        Assert.Equal(10, images[0].Width);
        Assert.Null(images[0].Height);
        Assert.Equal("b.png", images[1].Src);
        Assert.Equal(2, images[1].Candidates.Count);
        Assert.Equal("2x", images[1].Candidates[1].Descriptor);
        Assert.Equal("https://s.test/p/c.png", images[1].Candidates[1].Url.AbsoluteUri);
    }

    // ---- Metadata -----------------------------------------------------------------------------

    private const string ArticlePage = """
        <!DOCTYPE html>
        <html lang="fr-FR">
        <head>
          <meta charset="utf-8">
          <title>  Mon article  </title>
          <meta name="Description" content=" Un résumé ">
          <meta name="keywords" content="html, parser , ,dotnet">
          <meta name="author" content="Nadia">
          <meta name="robots" content="index,follow">
          <meta property="og:title" content="OG title">
          <meta property="og:type" content="article">
          <meta property="og:image" content="/img/1.png">
          <meta property="og:image" content="/img/2.png">
          <meta property="og:site_name" content="Le site">
          <meta property="article:published_time" content="2026-03-01T10:00:00+01:00">
          <meta name="twitter:card" content="summary_large_image">
          <meta property="twitter:site" content="@site">
          <link rel="canonical" href="/articles/42">
          <link rel="icon" href="/favicon.ico"><link rel="apple-touch-icon" href="/apple.png">
          <link rel="alternate" type="application/rss+xml" href="/feed.xml">
          <link rel="alternate" hreflang="en" href="https://site.test/en/articles/42">
          <script type="application/ld+json">
            {"@context":"https://schema.org","@graph":[
              {"@type":"WebSite","name":"Le site"},
              {"@type":["Article","NewsArticle"],"headline":"Mon article","author":{"@type":"Person","name":"Nadia"}}]}
          </script>
          <script type="application/ld+json">[{"@type":"schema:BreadcrumbList"},{"@type":"Product","name":"P"}]</script>
          <script type="application/ld+json">{ broken json </script>
        </head>
        <body><p>Text</p></body></html>
        """;

    [Fact]
    public void Metadata_ReadsTheUsualFields()
    {
        var metadata = Parse(ArticlePage, "https://site.test/articles/42?ref=x").ExtractMetadata();
        Assert.Equal("Mon article", metadata.Title);
        Assert.Equal("Un résumé", metadata.Description);
        Assert.Equal("fr-FR", metadata.Language);
        Assert.Equal("utf-8", metadata.Charset);
        Assert.Equal("Nadia", metadata.Author);
        Assert.Equal(["html", "parser", "dotnet"], metadata.Keywords);
        Assert.Equal("index,follow", metadata.Robots);
        Assert.Equal("https://site.test/articles/42", metadata.CanonicalUrl!.AbsoluteUri);
        Assert.Equal("https://site.test/img/1.png", metadata.Image!.AbsoluteUri);
        Assert.Equal("Le site", metadata.SiteName);
        Assert.Equal("article", metadata.Type);
        Assert.Equal(new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero), metadata.Published!.Value.ToUniversalTime());
        Assert.Equal(["https://site.test/favicon.ico", "https://site.test/apple.png"], metadata.Icons.Select(u => u.AbsoluteUri));
        Assert.Equal("https://site.test/feed.xml", metadata.Feeds.Single().AbsoluteUri);
        Assert.Equal("https://site.test/en/articles/42", metadata.Alternates["en"].AbsoluteUri);
        Assert.Equal(2, metadata.OpenGraphValues["og:image"].Count);
        Assert.Equal("OG title", metadata.OpenGraph["og:title"]);
        Assert.Equal("summary_large_image", metadata.Twitter["twitter:card"]);
        Assert.Equal("@site", metadata.Twitter["twitter:site"]);
        Assert.Equal("Un résumé", metadata.Meta["description"]);
        Assert.False(metadata.Meta.ContainsKey("twitter:card"));
    }

    [Fact]
    public void Metadata_JsonLd()
    {
        var metadata = Parse(ArticlePage).ExtractMetadata();
        Assert.Equal(3, metadata.JsonLd.Count); // the graph object, then the two array items; broken JSON skipped
        var article = Assert.Single(metadata.FindJsonLd("Article"));
        Assert.Equal("Mon article", article.GetProperty("headline").GetString());
        Assert.Single(metadata.FindJsonLd("NewsArticle"));
        Assert.Single(metadata.FindJsonLd("BreadcrumbList"));
        Assert.Equal("P", metadata.FindJsonLd("product")[0].GetProperty("name").GetString());
        Assert.Equal("Nadia", Assert.Single(metadata.FindJsonLd("Person")).GetProperty("name").GetString()); // nested objects too
    }

    [Fact]
    public void Metadata_FallsBackToOpenGraph()
    {
        var metadata = Parse("""
            <meta property="og:title" content="Only OG"><meta property="og:description" content="D">
            <meta property="og:url" content="https://site.test/x"><meta name="twitter:image" content="https://img.test/t.png">
            <meta http-equiv="Content-Type" content="text/html; charset=ISO-8859-1">
            """).ExtractMetadata();
        Assert.Equal("Only OG", metadata.Title);
        Assert.Equal("D", metadata.Description);
        Assert.Equal("https://site.test/x", metadata.CanonicalUrl!.AbsoluteUri);
        Assert.Equal("https://img.test/t.png", metadata.Image!.AbsoluteUri);
        Assert.Equal("ISO-8859-1", metadata.Charset);
        Assert.Empty(metadata.JsonLd);
    }

    [Fact]
    public void Metadata_EmptyDocument()
    {
        var metadata = Parse("").ExtractMetadata();
        Assert.Equal("", metadata.Title);
        Assert.Null(metadata.Description);
        Assert.Empty(metadata.Keywords);
    }
}
