using System.Collections.Immutable;
using NkkinParser.Extraction;

namespace NkkinParser;

/// <summary>Extraction helpers: tables to rows, links and images with absolute URLs, and page metadata.</summary>
public static class ExtractionExtensions
{
    /// <summary>Reads the page's metadata: title, description, canonical URL, Open Graph, Twitter, other meta, feeds, icons and JSON-LD.</summary>
    public static PageMetadata ExtractMetadata(this Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return PageMetadata.Read(document);
    }

    /// <summary>
    /// Finds the page's main content, the way reader views do: the article text without navigation,
    /// sidebars, footers, comments, share buttons and ads, with its title, byline and excerpt. Returns null
    /// when the page has no text to speak of. The document is not changed: the content is a copy.
    /// </summary>
    public static Article? ExtractArticle(this Document document, ArticleOptions? options = null) =>
        ArticleExtractor.Extract(document, options);

    /// <summary>
    /// Every <c>form</c> under <paramref name="root"/>, in document order, with its action URL, method and
    /// fields (see <see cref="HtmlForm"/>). Template content is skipped.
    /// </summary>
    public static ImmutableArray<HtmlForm> ExtractForms(this Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var builder = ImmutableArray.CreateBuilder<HtmlForm>();
        foreach (var element in Elements(root))
            if (element is { Namespace: ElementNamespace.Html, TagName: "form" }) builder.Add(HtmlForm.Read(element));
        return builder.ToImmutable();
    }

    /// <summary>Reads this <c>form</c> element (see <see cref="HtmlForm"/>).</summary>
    /// <exception cref="ArgumentException">The element is not a <c>form</c>.</exception>
    public static HtmlForm ReadForm(this Element form)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (form is not { Namespace: ElementNamespace.Html, TagName: "form" })
            throw new ArgumentException("The element is not a form.", nameof(form));
        return HtmlForm.Read(form);
    }

    /// <summary>Reads this <c>table</c> element into rows of cell texts (see <see cref="HtmlTable"/>).</summary>
    /// <exception cref="ArgumentException">The element is not a <c>table</c>.</exception>
    public static HtmlTable ReadTable(this Element table) => HtmlTable.Read(table);

    /// <summary>Reads every <c>table</c> under <paramref name="root"/> (nested ones included, each on its own), in document order.</summary>
    public static ImmutableArray<HtmlTable> ExtractTables(this Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var builder = ImmutableArray.CreateBuilder<HtmlTable>();
        foreach (var element in Elements(root))
            if (element is { Namespace: ElementNamespace.Html, TagName: "table" }) builder.Add(HtmlTable.Read(element));
        return builder.ToImmutable();
    }

    /// <summary>
    /// Every link under <paramref name="root"/> (<c>a</c> and <c>area</c> with an <c>href</c>), in document
    /// order, with its absolute URL and readable text. Template content is skipped.
    /// </summary>
    public static ImmutableArray<PageLink> ExtractLinks(this Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var builder = ImmutableArray.CreateBuilder<PageLink>();
        var resolver = new UrlResolver(root);
        foreach (var element in Elements(root))
        {
            if (element.Namespace != ElementNamespace.Html || element.TagName is not ("a" or "area")) continue;
            var href = element.GetAttribute("href");
            if (href is null) continue;
            builder.Add(new PageLink(element, href, resolver.Resolve(href), LinkText(element),
                element.GetAttribute("rel"), element.GetAttribute("title")));
        }
        return builder.ToImmutable();
    }

    /// <summary>Every <c>img</c> under <paramref name="root"/> that has a <c>src</c> or <c>srcset</c>, with absolute URLs.</summary>
    public static ImmutableArray<PageImage> ExtractImages(this Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var builder = ImmutableArray.CreateBuilder<PageImage>();
        var resolver = new UrlResolver(root);
        foreach (var element in Elements(root))
        {
            if (element is not { Namespace: ElementNamespace.Html, TagName: "img" }) continue;
            var src = element.GetAttribute("src")?.Trim();
            var srcset = element.GetAttribute("srcset");
            var parsedCandidates = srcset is null ? null : SrcsetParser.Parse(srcset);
            var candidates = parsedCandidates is null ? [] : ResolveSrcset(resolver, parsedCandidates);
            Uri? resolvedUrl;
            if (string.IsNullOrEmpty(src))
            {
                if (parsedCandidates is null || parsedCandidates.Count == 0) continue;
                src = parsedCandidates[0].Url;
                resolvedUrl = null;
                foreach (var raw in parsedCandidates)
                {
                    if (resolver.Resolve(raw.Url) is { } uri)
                    {
                        src = raw.Url;
                        resolvedUrl = uri;
                        break;
                    }
                }
            }
            else
            {
                resolvedUrl = resolver.Resolve(src);
            }
            builder.Add(new PageImage(element, src, resolvedUrl, element.GetAttribute("alt"),
                Dimension(element.GetAttribute("width")), Dimension(element.GetAttribute("height")), candidates));
        }
        return builder.ToImmutable();
    }

    private static IEnumerable<Element> Elements(Node root)
    {
        if (root is Element self)
        {
            yield return self;
            foreach (var e in self.Descendants()) yield return e;
        }
        else if (root is Document { DocumentElement: { } documentElement })
        {
            yield return documentElement;
            foreach (var e in documentElement.Descendants()) yield return e;
        }
    }

    private static string LinkText(Element link)
    {
        // Links hold phrasing content, so the collapsed text content reads as the plain text would.
        var text = TextNormalizer.Normalize(link.TextContent);
        if (text.Length > 0) return text;
        var alts = new List<string>();
        foreach (var image in link.Descendants())
            if (image is { TagName: "img" } && image.GetAttribute("alt") is { Length: > 0 } alt) alts.Add(alt.Trim());
        return string.Join(" ", alts);
    }

    private static List<(Uri Url, string Descriptor)> ResolveSrcset(UrlResolver resolver, List<(string Url, string Descriptor)> parsed)
    {
        var result = new List<(Uri, string)>(parsed.Count);
        foreach (var (url, descriptor) in parsed)
        {
            if (resolver.Resolve(url) is { } resolved) result.Add((resolved, descriptor));
        }
        return result;
    }

    // Resolves URLs like Document.ResolveUrl, with the base URL (from <base href> or
    // Document.BaseUri) looked up once instead of once per URL.
    private readonly struct UrlResolver(Node root)
    {
        private readonly Uri? _base = (root as Document ?? root.OwnerDocument)?.ResolveUrl("");

        public Uri? Resolve(string url)
        {
            var trimmed = url.Trim();
            if (trimmed.Length == 0) return _base;
            // System.Uri reads "/path" (Unix) and "//host" as file:// URIs; in HTML they are relative.
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absolute)
                && (!absolute.IsFile || trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase)))
                return absolute;
            return _base is not null && Uri.TryCreate(_base, trimmed, out var resolved) ? resolved : null;
        }
    }

    private static int? Dimension(string? value) =>
        value is not null && int.TryParse(value.Trim(), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : null;
}
