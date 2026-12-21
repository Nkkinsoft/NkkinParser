using System.Text.Json;

namespace NkkinParser.Extraction;

/// <summary>
/// What a page says about itself: title, description, canonical URL, language, Open Graph and
/// Twitter card properties, other <c>&lt;meta&gt;</c> values, feeds, icons and JSON-LD structured data.
/// URLs are resolved against <c>&lt;base href&gt;</c> and <see cref="Document.BaseUri"/>.
/// </summary>
public sealed class PageMetadata
{
    internal PageMetadata() { }

    /// <summary>The <c>&lt;title&gt;</c>, else <c>og:title</c>, else <c>twitter:title</c>; empty when none.</summary>
    public string Title { get; internal set; } = string.Empty;

    /// <summary>The <c>description</c> meta, else <c>og:description</c>, else <c>twitter:description</c>.</summary>
    public string? Description { get; internal set; }

    /// <summary>The <c>&lt;link rel="canonical"&gt;</c> URL, else <c>og:url</c>.</summary>
    public Uri? CanonicalUrl { get; internal set; }

    /// <summary>The <c>lang</c> of the <c>html</c> element, else the <c>content-language</c> meta.</summary>
    public string? Language { get; internal set; }

    /// <summary>The <c>&lt;meta charset&gt;</c> (or the charset of a <c>content-type</c> meta) as written.</summary>
    public string? Charset { get; internal set; }

    /// <summary>The <c>author</c> meta, else <c>article:author</c>.</summary>
    public string? Author { get; internal set; }

    /// <summary>The comma-separated <c>keywords</c> meta, split and trimmed.</summary>
    public IReadOnlyList<string> Keywords { get; internal set; } = [];

    /// <summary>The <c>robots</c> meta.</summary>
    public string? Robots { get; internal set; }

    /// <summary>The <c>og:image</c>, else <c>twitter:image</c>, resolved.</summary>
    public Uri? Image { get; internal set; }

    /// <summary>The <c>og:site_name</c>.</summary>
    public string? SiteName { get; internal set; }

    /// <summary>The <c>og:type</c>.</summary>
    public string? Type { get; internal set; }

    /// <summary>The <c>article:published_time</c> (or <c>og:published_time</c>, <c>date</c>, <c>pubdate</c>) when it parses as a date.</summary>
    public DateTimeOffset? Published { get; internal set; }

    /// <summary>The <c>article:modified_time</c> (or <c>og:updated_time</c>) when it parses as a date.</summary>
    public DateTimeOffset? Modified { get; internal set; }

    /// <summary>The icons (<c>&lt;link rel="icon"&gt;</c>, <c>shortcut icon</c>, <c>apple-touch-icon</c>), resolved, in document order.</summary>
    public IReadOnlyList<Uri> Icons { get; internal set; } = [];

    /// <summary>The RSS and Atom feeds (<c>&lt;link rel="alternate"&gt;</c> with a feed type), resolved.</summary>
    public IReadOnlyList<Uri> Feeds { get; internal set; } = [];

    /// <summary>Language alternates (<c>&lt;link rel="alternate" hreflang&gt;</c>): hreflang to URL.</summary>
    public IReadOnlyDictionary<string, Uri> Alternates { get; internal set; } = new Dictionary<string, Uri>();

    /// <summary>
    /// Open Graph and related properties (<c>&lt;meta property&gt;</c>: <c>og:*</c>, <c>article:*</c>,
    /// <c>book:*</c>, <c>profile:*</c>, <c>music:*</c>, <c>video:*</c>, <c>fb:*</c>), first value of each,
    /// keys lower-cased. All values are in <see cref="OpenGraphValues"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string> OpenGraph { get; internal set; } = new Dictionary<string, string>();

    /// <summary>Every value of each Open Graph property, in document order (for example several <c>og:image</c>).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> OpenGraphValues { get; internal set; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>Twitter card properties (<c>twitter:*</c>, from <c>name</c> or <c>property</c>), first value of each, keys lower-cased.</summary>
    public IReadOnlyDictionary<string, string> Twitter { get; internal set; } = new Dictionary<string, string>();

    /// <summary>Every other <c>&lt;meta name&gt;</c> (and <c>http-equiv</c>) value, first of each, keys lower-cased.</summary>
    public IReadOnlyDictionary<string, string> Meta { get; internal set; } = new Dictionary<string, string>();

    /// <summary>
    /// The JSON-LD blocks (<c>&lt;script type="application/ld+json"&gt;</c>) that parse, in document
    /// order. A block holding an array contributes each item. Blocks that are not valid JSON are skipped.
    /// </summary>
    public IReadOnlyList<JsonElement> JsonLd { get; internal set; } = [];

    /// <summary>
    /// The JSON-LD objects whose <c>@type</c> is <paramref name="type"/> (or contains it), at any depth
    /// (top-level items, <c>@graph</c> arrays and nested objects such as an article's author), in
    /// document order. For example <c>FindJsonLd("Product")</c>. <c>schema:Product</c> and
    /// <c>https://schema.org/Product</c> match <c>Product</c> too.
    /// </summary>
    public IReadOnlyList<JsonElement> FindJsonLd(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var found = new List<JsonElement>();
        var pending = new Stack<JsonElement>();
        for (int i = JsonLd.Count - 1; i >= 0; i--) pending.Push(JsonLd[i]);
        while (pending.Count > 0)
        {
            var item = pending.Pop();
            if (item.ValueKind == JsonValueKind.Array)
            {
                for (int i = item.GetArrayLength() - 1; i >= 0; i--) pending.Push(item[i]);
                continue;
            }
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (HasType(item, type)) found.Add(item);
            var nested = new List<JsonElement>();
            foreach (var property in item.EnumerateObject())
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) nested.Add(property.Value);
            for (int i = nested.Count - 1; i >= 0; i--) pending.Push(nested[i]);
        }
        return found;
    }

    private static bool HasType(JsonElement item, string type)
    {
        if (!item.TryGetProperty("@type", out var value)) return false;
        if (value.ValueKind == JsonValueKind.String) return Matches(value.GetString(), type);
        if (value.ValueKind == JsonValueKind.Array)
            foreach (var entry in value.EnumerateArray())
                if (entry.ValueKind == JsonValueKind.String && Matches(entry.GetString(), type)) return true;
        return false;
    }

    // "Product", "schema:Product" and "https://schema.org/Product" all name the Product type.
    private static bool Matches(string? value, string type)
    {
        if (value is null) return false;
        if (value.Equals(type, StringComparison.OrdinalIgnoreCase)) return true;
        int cut = Math.Max(value.LastIndexOf('/'), value.LastIndexOf(':'));
        return cut >= 0 && value.AsSpan(cut + 1).Equals(type, StringComparison.OrdinalIgnoreCase);
    }

    internal static PageMetadata Read(Document document)
    {
        var metadata = new PageMetadata();
        var meta = new Dictionary<string, string>(StringComparer.Ordinal);
        var openGraph = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var twitter = new Dictionary<string, string>(StringComparer.Ordinal);
        var icons = new List<Uri>();
        var feeds = new List<Uri>();
        var alternates = new Dictionary<string, Uri>(StringComparer.OrdinalIgnoreCase);
        var jsonLd = new List<JsonElement>();
        Uri? canonical = null;
        string? charset = null;

        var root = document.DocumentElement;
        if (root is null) return metadata;
        var baseUri = document.GetEffectiveBaseUri();
        metadata.Language = NullIfEmpty(root.GetAttribute("lang")?.Trim());

        foreach (var element in root.Descendants())
        {
            if (element.Namespace != ElementNamespace.Html) continue;
            switch (element.TagName)
            {
                case "meta":
                    ReadMeta(element, meta, openGraph, twitter, ref charset);
                    break;
                case "link":
                    ReadLink(baseUri, element, icons, feeds, alternates, ref canonical);
                    break;
                case "script" when IsJsonLd(element.GetAttribute("type")):
                    ReadJsonLd(element.TextContent, jsonLd);
                    break;
            }
        }

        string? Og(string key) => openGraph.TryGetValue(key, out var values) ? values[0] : null;
        string? Tw(string key) => twitter.GetValueOrDefault(key);
        string? Meta(string key) => meta.GetValueOrDefault(key);

        var title = document.Title;
        metadata.Title = title.Length > 0 ? title : Og("og:title") ?? Tw("twitter:title") ?? string.Empty;
        metadata.Description = Meta("description") ?? Og("og:description") ?? Tw("twitter:description");
        metadata.CanonicalUrl = canonical ?? Document.ResolveUrlWithBase(Og("og:url"), baseUri);
        metadata.Language ??= NullIfEmpty(Meta("content-language"));
        metadata.Charset = charset;
        metadata.Author = Meta("author") ?? Og("article:author");
        metadata.Keywords = Meta("keywords") is { } keywords
            ? keywords.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];
        metadata.Robots = Meta("robots");
        metadata.Image = Document.ResolveUrlWithBase(Og("og:image") ?? Og("og:image:url") ?? Og("og:image:secure_url") ?? Tw("twitter:image") ?? Tw("twitter:image:src"), baseUri);
        metadata.SiteName = Og("og:site_name");
        metadata.Type = Og("og:type");
        metadata.Published = ParseDate(Og("article:published_time") ?? Og("og:published_time") ?? Meta("date") ?? Meta("pubdate"));
        metadata.Modified = ParseDate(Og("article:modified_time") ?? Og("og:updated_time"));
        metadata.Icons = icons;
        metadata.Feeds = feeds;
        metadata.Alternates = alternates;
        metadata.Meta = meta;
        metadata.Twitter = twitter;
        var first = new Dictionary<string, string>(openGraph.Count, StringComparer.Ordinal);
        var all = new Dictionary<string, IReadOnlyList<string>>(openGraph.Count, StringComparer.Ordinal);
        foreach (var (key, values) in openGraph)
        {
            first[key] = values[0];
            all[key] = values;
        }
        metadata.OpenGraph = first;
        metadata.OpenGraphValues = all;
        metadata.JsonLd = jsonLd;
        return metadata;
    }

    private static void ReadMeta(Element element, Dictionary<string, string> meta, Dictionary<string, List<string>> openGraph,
        Dictionary<string, string> twitter, ref string? charset)
    {
        if (element.GetAttribute("charset") is { } declared && charset is null)
            charset = NullIfEmpty(declared.Trim());

        var content = element.GetAttribute("content");
        if (content is null) return;
        content = content.Trim();

        var property = element.GetAttribute("property")?.Trim().ToLowerInvariant();
        var name = element.GetAttribute("name")?.Trim().ToLowerInvariant();
        var httpEquiv = element.GetAttribute("http-equiv")?.Trim().ToLowerInvariant();

        if (!string.IsNullOrEmpty(property) && IsOpenGraph(property))
        {
            if (!openGraph.TryGetValue(property, out var values)) openGraph[property] = values = [];
            values.Add(content);
            return;
        }

        string? key = !string.IsNullOrEmpty(name) ? name : !string.IsNullOrEmpty(property) ? property : null;
        if (key is not null && key.StartsWith("twitter:", StringComparison.Ordinal))
        {
            twitter.TryAdd(key, content);
            return;
        }
        if (key is not null)
        {
            meta.TryAdd(key, content);
            return;
        }
        if (!string.IsNullOrEmpty(httpEquiv))
        {
            meta.TryAdd(httpEquiv, content);
            if (httpEquiv == "content-type" && charset is null)
            {
                int at = content.IndexOf("charset=", StringComparison.OrdinalIgnoreCase);
                if (at >= 0)
                {
                    var rest = content.AsSpan(at + 8);
                    int semi = rest.IndexOf(';');
                    if (semi >= 0) rest = rest[..semi];
                    charset = NullIfEmpty(rest.Trim().Trim("\"'").Trim().ToString());
                }
            }
        }
    }

    private static bool IsOpenGraph(string property) =>
        property.StartsWith("og:", StringComparison.Ordinal) || property.StartsWith("article:", StringComparison.Ordinal)
        || property.StartsWith("book:", StringComparison.Ordinal) || property.StartsWith("profile:", StringComparison.Ordinal)
        || property.StartsWith("music:", StringComparison.Ordinal) || property.StartsWith("video:", StringComparison.Ordinal)
        || property.StartsWith("fb:", StringComparison.Ordinal);

    private static void ReadLink(Uri? baseUri, Element element, List<Uri> icons, List<Uri> feeds,
        Dictionary<string, Uri> alternates, ref Uri? canonical)
    {
        var rel = element.GetAttribute("rel");
        var href = element.GetAttribute("href");
        if (rel is null || href is null) return;
        var tokens = rel.ToLowerInvariant().Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries);
        var url = Document.ResolveUrlWithBase(href, baseUri);
        if (url is null) return;

        if (tokens.Contains("canonical")) canonical ??= url;
        if (tokens.Contains("icon") || tokens.Contains("apple-touch-icon") || tokens.Contains("apple-touch-icon-precomposed"))
            icons.Add(url);
        if (tokens.Contains("alternate"))
        {
            var type = element.GetAttribute("type")?.Trim().ToLowerInvariant();
            if (type is "application/rss+xml" or "application/atom+xml" or "application/feed+json") feeds.Add(url);
            if (element.GetAttribute("hreflang") is { } lang && lang.Trim().Length > 0) alternates.TryAdd(lang.Trim(), url);
        }
    }

    private static bool IsJsonLd(string? type) =>
        type is not null && type.Trim().Split(';')[0].Trim().Equals("application/ld+json", StringComparison.OrdinalIgnoreCase);

    private static void ReadJsonLd(string text, List<JsonElement> items)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            using var json = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
                MaxDepth = 256,
            });
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray()) items.Add(item.Clone());
            }
            else items.Add(root.Clone());
        }
        catch (JsonException)
        {
            // Not valid JSON: pages often ship broken blocks; skip them.
        }
    }

    private static Uri? Resolve(Document document, string? url) =>
        string.IsNullOrWhiteSpace(url) ? null : document.ResolveUrl(url);

    private static DateTimeOffset? ParseDate(string? value) =>
        value is not null && DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var date) ? date : null;

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
