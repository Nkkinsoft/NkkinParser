namespace NkkinParser.Extraction;

/// <summary>
/// The main content of a page, as <see cref="ExtractionExtensions.ExtractArticle"/> finds it: the article
/// text without navigation, sidebars, footers, comments, share buttons and ads, plus its title and byline.
/// </summary>
public sealed class Article
{
    internal Article(Element content, string title, string? byline, string? excerpt, string? siteName,
        string? language, DateTimeOffset? published, int length)
    {
        Content = content;
        Title = title;
        Byline = byline;
        Excerpt = excerpt;
        SiteName = siteName;
        Language = language;
        Published = published;
        Length = length;
    }

    /// <summary>
    /// The cleaned content in a detached <c>&lt;div&gt;</c>: a copy, so the source document is unchanged.
    /// Links and images use absolute URLs (when <see cref="ArticleOptions.ResolveUrls"/> is on) and only
    /// presentational attributes such as <c>class</c> and <c>style</c> are removed.
    /// </summary>
    public Element Content { get; }

    /// <summary>The article's title: the page title without the site name, or the main heading.</summary>
    public string Title { get; }

    /// <summary>The author line (a <c>rel="author"</c> link, a "byline" element or the author meta), or null.</summary>
    public string? Byline { get; }

    /// <summary>The page description, else the first paragraph of the content, or null.</summary>
    public string? Excerpt { get; }

    /// <summary>The site name from <c>og:site_name</c>, or null.</summary>
    public string? SiteName { get; }

    /// <summary>The page language (<c>&lt;html lang&gt;</c> or the language meta), or null.</summary>
    public string? Language { get; }

    /// <summary>The publication time from the page's metadata, or null.</summary>
    public DateTimeOffset? Published { get; }

    /// <summary>The number of characters of text in the content.</summary>
    public int Length { get; }

    /// <summary>The content as HTML (the children of <see cref="Content"/>).</summary>
    public string Html => Content.InnerHtml;

    /// <summary>The content as readable plain text (see <see cref="PlainTextExtensions.ToPlainText"/>).</summary>
    public string Text => Content.ToPlainText();

    /// <summary>The content as Markdown (see <see cref="MarkdownExtensions.ToMarkdown"/>).</summary>
    public string ToMarkdown(Markdown.MarkdownOptions? options = null) => Content.ToMarkdown(options);
}

/// <summary>Settings for <see cref="ExtractionExtensions.ExtractArticle"/>.</summary>
public sealed class ArticleOptions
{
    internal static readonly ArticleOptions Default = new();

    /// <summary>
    /// The least text, in characters, an extraction should find. When a pass finds less, the next pass
    /// keeps more of the page (no removal of likely boilerplate, then no class weighting, then no
    /// conditional cleaning), and the longest result is used. Default 500.
    /// </summary>
    public int MinTextLength { get; init; } = 500;

    /// <summary>Makes <c>href</c>, <c>src</c> and <c>srcset</c> URLs absolute, using <c>&lt;base href&gt;</c> and <see cref="Document.BaseUri"/>. Default true.</summary>
    public bool ResolveUrls { get; init; } = true;

    /// <summary>Keeps <c>class</c> and <c>id</c> attributes in the content (they are removed by default).</summary>
    public bool KeepClasses { get; init; }
}
