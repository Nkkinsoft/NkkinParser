using System.Collections.Frozen;

namespace NkkinParser.Sanitization;

/// <summary>
/// Cleans untrusted HTML with allow-lists, so that what is left can be shown on a page without
/// running script. Safe by default: only formatting, structure, links and images are kept, every
/// event-handler attribute is dropped, URLs must use an allowed scheme (<c>http</c>, <c>https</c>,
/// <c>mailto</c>, <c>tel</c> or a relative URL), and <c>style</c> keeps only allowed properties
/// whose values cannot load anything.
/// </summary>
/// <remarks>
/// <para>The input is parsed as a fragment by the same HTML5 tree construction as the rest of the
/// library, so entities, broken tags and misnesting are resolved the way a browser resolves them
/// before anything is checked; the result is then serialized again. Sanitizing the output a second
/// time gives the same string.</para>
/// <para>Some elements are never kept, whatever <see cref="AllowedTags"/> holds, and are removed with
/// their content: <c>script</c>, <c>style</c>, <c>iframe</c>, <c>frame</c>, <c>frameset</c>, <c>object</c>,
/// <c>embed</c>, <c>applet</c>, <c>param</c>, <c>base</c>, <c>meta</c>, <c>link</c>, <c>noscript</c>,
/// <c>noembed</c>, <c>noframes</c>, <c>template</c>, <c>xmp</c>, <c>plaintext</c>, <c>svg</c> and <c>math</c>.
/// Attribute names starting with <c>on</c> are never kept either.</para>
/// <para>Change the settings before sharing an instance: <see cref="Sanitize(string)"/> only reads
/// them, so one configured instance can be used from several threads.</para>
/// </remarks>
public sealed class HtmlSanitizer
{
    private static readonly FrozenSet<string> NeverKept = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "script", "style", "iframe", "frame", "frameset", "object", "embed", "applet", "param", "base", "meta",
        "link", "noscript", "noembed", "noframes", "template", "xmp", "plaintext", "svg", "math");

    // Removed with their content when not allowed: their text is not page content.
    private static readonly FrozenSet<string> DropContent = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "head", "title", "textarea", "select", "option", "optgroup", "datalist", "button", "canvas", "audio", "video",
        "picture", "map", "dialog");

    /// <summary>The tags kept by default.</summary>
    public static IReadOnlyCollection<string> DefaultAllowedTags { get; } = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "a", "abbr", "acronym", "address", "article", "aside", "b", "bdi", "bdo", "big", "blockquote", "br", "caption",
        "center", "cite", "code", "col", "colgroup", "data", "dd", "del", "details", "dfn", "div", "dl", "dt", "em",
        "figcaption", "figure", "font", "footer", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hgroup", "hr", "i",
        "img", "ins", "kbd", "li", "main", "mark", "nav", "ol", "p", "pre", "q", "rp", "rt", "ruby", "s", "samp",
        "section", "small", "span", "strike", "strong", "sub", "summary", "sup", "table", "tbody", "td", "tfoot", "th",
        "thead", "time", "tr", "tt", "u", "ul", "var", "wbr");

    /// <summary>The attributes kept by default (on any allowed tag).</summary>
    public static IReadOnlyCollection<string> DefaultAllowedAttributes { get; } = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "abbr", "align", "alt", "border", "cellpadding", "cellspacing", "cite", "class", "color", "colspan", "datetime",
        "dir", "face", "headers", "height", "href", "hreflang", "id", "lang", "nowrap", "open", "rel", "reversed",
        "rowspan", "scope", "size", "span", "src", "srcset", "sizes", "start", "style", "summary", "target", "title",
        "translate", "type", "valign", "value", "width");

    /// <summary>The attributes whose value is a URL, checked against <see cref="AllowedSchemes"/> by default.</summary>
    public static IReadOnlyCollection<string> DefaultUriAttributes { get; } = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "action", "background", "cite", "data", "formaction", "href", "longdesc", "poster", "src", "srcset", "usemap",
        "xlink:href");

    /// <summary>The URL schemes kept by default.</summary>
    public static IReadOnlyCollection<string> DefaultAllowedSchemes { get; } = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "http", "https", "mailto", "tel");

    /// <summary>The CSS properties kept in <c>style</c> attributes by default.</summary>
    public static IReadOnlyCollection<string> DefaultAllowedCssProperties { get; } = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "background-color", "border", "border-bottom", "border-collapse", "border-color", "border-left", "border-radius",
        "border-right", "border-spacing", "border-style", "border-top", "border-width", "caption-side", "clear", "color",
        "direction", "display", "float", "font", "font-family", "font-size", "font-style", "font-variant", "font-weight",
        "height", "letter-spacing", "line-height", "list-style-type", "margin", "margin-bottom", "margin-left",
        "margin-right", "margin-top", "max-height", "max-width", "min-height", "min-width", "padding", "padding-bottom",
        "padding-left", "padding-right", "padding-top", "table-layout", "text-align", "text-decoration",
        "text-indent", "text-transform", "vertical-align", "white-space", "width", "word-break", "word-spacing",
        "overflow-wrap");

    private static readonly FrozenSet<string> CssFunctions = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "rgb", "rgba", "hsl", "hsla", "calc");

    // Declared after the default sets, which its constructor copies.
    private static readonly HtmlSanitizer Shared = new();

    /// <summary>Creates a sanitizer with the default allow-lists.</summary>
    public HtmlSanitizer()
    {
        AllowedTags = new HashSet<string>(DefaultAllowedTags, StringComparer.OrdinalIgnoreCase);
        AllowedAttributes = new HashSet<string>(DefaultAllowedAttributes, StringComparer.OrdinalIgnoreCase);
        UriAttributes = new HashSet<string>(DefaultUriAttributes, StringComparer.OrdinalIgnoreCase);
        AllowedSchemes = new HashSet<string>(DefaultAllowedSchemes, StringComparer.OrdinalIgnoreCase);
        AllowedCssProperties = new HashSet<string>(DefaultAllowedCssProperties, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Tags that are kept (case-insensitive). Others are removed, keeping their children unless <see cref="KeepChildrenOfRemovedElements"/> is off.</summary>
    public ISet<string> AllowedTags { get; }

    /// <summary>Attributes that are kept on allowed tags (case-insensitive). Names starting with <c>on</c> are dropped even if listed.</summary>
    public ISet<string> AllowedAttributes { get; }

    /// <summary>Attributes whose value is a URL: they are kept only when the URL is relative or uses an allowed scheme.</summary>
    public ISet<string> UriAttributes { get; }

    /// <summary>URL schemes allowed in <see cref="UriAttributes"/> (without the colon).</summary>
    public ISet<string> AllowedSchemes { get; }

    /// <summary>CSS properties kept in <c>style</c> attributes. Declarations whose value could load a resource or run script (<c>url()</c>, <c>expression()</c>, escapes, comments, <c>@</c>, unknown functions) are dropped whatever the property.</summary>
    public ISet<string> AllowedCssProperties { get; }

    /// <summary>When a tag is not allowed, keep its children in its place (the default) instead of removing the whole subtree. Never applies to the elements that are never kept.</summary>
    public bool KeepChildrenOfRemovedElements { get; set; } = true;

    /// <summary>Keep comments. Off by default.</summary>
    public bool AllowComments { get; set; }

    /// <summary>Allow <c>data:image/(png|gif|jpeg|webp|avif)</c> URLs in <c>img src</c>. Off by default. SVG data URLs are never allowed.</summary>
    public bool AllowDataImages { get; set; }

    /// <summary>Allow <c>data-*</c> attributes on allowed tags. Off by default.</summary>
    public bool AllowDataAttributes { get; set; }

    /// <summary>Allow <c>aria-*</c> attributes on allowed tags. Off by default.</summary>
    public bool AllowAriaAttributes { get; set; }

    /// <summary>Add <c>rel="noopener noreferrer"</c> to links that open a new window (<c>target</c> other than <c>_self</c>/<c>_parent</c>/<c>_top</c>). On by default.</summary>
    public bool AddNoopenerToTargetLinks { get; set; } = true;

    /// <summary>When set, relative URLs in <see cref="UriAttributes"/> are made absolute against this base.</summary>
    public Uri? BaseUri { get; set; }

    /// <summary>Sanitizes <paramref name="html"/> with the default settings.</summary>
    public static string SanitizeHtml(string html) => Shared.Sanitize(html);

    /// <summary>Parses <paramref name="html"/> as body content, removes everything that is not allowed and returns the cleaned markup.</summary>
    public string Sanitize(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        if (html.Length == 0) return string.Empty;
        string result = Pass(html, out bool removed);

        // Removing or unwrapping elements can leave markup that parses into a different tree (a
        // paragraph left directly in a table is moved out of it, a list item left inside another
        // closes it). Sanitize the output again until it no longer changes, so what is returned is
        // exactly what a browser will build from it.
        for (int round = 0; removed && round < 8; round++)
        {
            string again = Pass(result, out removed);
            if (again == result) break;
            result = again;
        }
        return result;
    }

    private string Pass(string html, out bool removed)
    {
        var host = new Element { TagName = "body" };
        foreach (var node in HtmlParser.ParseFragment(html, "body", ElementNamespace.Html))
            host.AppendChildUnchecked(node);
        removed = Walk(host);
        return host.InnerHtml;
    }

    /// <summary>
    /// Sanitizes the descendants of <paramref name="root"/> in place (the root itself is left as it is).
    /// For a whole document, pass its <see cref="Document.Body"/>.
    /// </summary>
    public void SanitizeChildren(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        root.MarkIndexDirty();
        try { Walk(root); }
        finally { (root as Document)?.RefreshDocumentElement(); }
    }

    // Returns true when the output may not parse back to the same tree (an element was unwrapped, or the parser left content where it cannot be reparsed).
    private bool Walk(Node root)
    {
        bool removed = false;
        Node? node = root.FirstChild;
        while (node is not null)
        {
            Node? next;
            switch (node)
            {
                case Element element:
                    next = Visit(element, root, ref removed);
                    break;
                case Text text:
                    if (node.Parent is Element { Namespace: ElementNamespace.Html, TagName: "table" or "tbody" or "thead" or "tfoot" or "tr" }
                        && !IsWhitespace(text.Data))
                        removed = true; // reparsed, this text would move out of the table
                    next = Following(node, root, skipChildren: true);
                    break;
                case Comment comment when AllowComments && IsSafeComment(comment.Data):
                    next = Following(node, root, skipChildren: true);
                    break;
                default:
                    next = Following(node, root, skipChildren: true);
                    node.Detach();
                    break;
            }
            node = next;
        }
        return removed;
    }

    // Returns the next node to visit.
    private Node? Visit(Element element, Node root, ref bool removed)
    {
        string tag = element.TagName;
        bool html = element.Namespace == ElementNamespace.Html;
        bool allowed = html && AllowedTags.Contains(tag) && !NeverKept.Contains(tag);

        if (allowed)
        {
            // An element the parser left where it cannot be reparsed (a paragraph directly in a
            // table) is moved by the next parse, so ask for another pass.
            if (element.Parent is Element { Namespace: ElementNamespace.Html } container
                && (!FitsTableParent(container.TagName, tag) || CannotNest(element, container)))
                removed = true;
            SanitizeAttributes(element);
            return Following(element, root, skipChildren: false);
        }

        if (!html || NeverKept.Contains(tag) || DropContent.Contains(tag) || !KeepChildrenOfRemovedElements || element.FirstChild is null)
        {
            // Removing a whole subtree leaves its siblings as they were parsed, except that a space
            // beside it can end up at a block edge, which the parser trims: check text neighbours again.
            if (element.PreviousSibling is Text || element.NextSibling is Text) removed = true;
            var after = Following(element, root, skipChildren: true);
            element.Detach();
            return after;
        }

        // Unwrap: the children take the element's place and are visited next. Their new place can
        // parse differently (a list item that ends up in another), so the output is checked again.
        removed = true;
        var parent = element.Parent!;
        var first = element.FirstChild;
        while (element.FirstChild is { } child)
        {
            child.Detach();
            parent.InsertBeforeUnchecked(child, element);
        }
        element.Detach();
        return first;
    }

    // Nestings that misnested markup can produce (through the adoption agency) but that a parse of
    // the serialized markup cannot: a link inside a link, a paragraph or list item directly inside
    // another.
    private static bool CannotNest(Element element, Element parent)
    {
        string tag = element.TagName;
        if (tag is "li" or "dd" or "dt" or "p") return parent.TagName == tag || (tag is "dd" or "dt" && parent.TagName is "dd" or "dt");
        if (tag != "a") return false;
        for (var n = parent; n is not null; n = n.Parent as Element)
            if (n.Namespace == ElementNamespace.Html && n.TagName == "a") return true;
        return false;
    }

    private static bool FitsTableParent(string parent, string child) => parent switch
    {
        "table" => child is "caption" or "colgroup" or "col" or "tbody" or "thead" or "tfoot" or "tr",
        "tbody" or "thead" or "tfoot" => child == "tr",
        "tr" => child is "td" or "th",
        "colgroup" => child == "col",
        _ => true,
    };

    private static bool IsWhitespace(string text)
    {
        foreach (char c in text) if (c is not (' ' or '\t' or '\n' or '\r' or '\f')) return false;
        return true;
    }

    private static Node? Following(Node node, Node root, bool skipChildren)
    {
        if (!skipChildren && node.FirstChild is not null) return node.FirstChild;
        for (var n = node; n is not null && !ReferenceEquals(n, root); n = n.Parent)
            if (n.NextSibling is not null) return n.NextSibling;
        return null;
    }

    private static bool IsSafeComment(string data) =>
        !data.Contains("--", StringComparison.Ordinal) && !data.Contains('<') && !data.Contains('>');

    private void SanitizeAttributes(Element element)
    {
        var attributes = element.ReadAttributes;
        int count = attributes.Count;
        if (count == 0) return;

        List<string>? remove = null;
        List<(string Name, string Value)>? replace = null;
        for (int i = 0; i < count; i++)
        {
            string name = attributes.GetNameAt(i);
            if (!IsAttributeNameAllowed(name))
            {
                (remove ??= []).Add(name);
                continue;
            }

            bool isStyle = name.Equals("style", StringComparison.OrdinalIgnoreCase);
            bool isUri = !isStyle && UriAttributes.Contains(name);
            if (!isStyle && !isUri) continue;

            ReadOnlySpan<char> rawSpan = attributes.GetValueSpanAt(i);
            string value = rawSpan.ToString();
            string? kept = isStyle
                ? SanitizeStyleValue(value)
                : name.Equals("srcset", StringComparison.OrdinalIgnoreCase)
                    ? SanitizeSrcset(element, value)
                    : SanitizeUrl(element, name, value);

            if (kept is null) (remove ??= []).Add(name);
            else if (!ReferenceEquals(kept, value) && kept != value) (replace ??= []).Add((name, kept));
        }

        if (remove is not null) foreach (var name in remove) element.Attributes.Remove(name);
        if (replace is not null) foreach (var (name, value) in replace) element.Attributes.Set(name, value);

        if (AddNoopenerToTargetLinks && element.TagName is "a" or "area" or "form"
            && attributes.TryGetSpan("target", out var target) && OpensNewWindow(target))
        {
            element.Attributes.Set("rel", MergeRel(attributes["rel"]));
        }
    }

    private bool IsAttributeNameAllowed(string name)
    {
        if (name.Length >= 2 && (name[0] | 0x20) == 'o' && (name[1] | 0x20) == 'n') return false;
        if (AllowedAttributes.Contains(name)) return true;
        if (AllowDataAttributes && name.Length > 5 && name.StartsWith("data-", StringComparison.OrdinalIgnoreCase)) return true;
        if (AllowAriaAttributes && name.Length > 5 && name.StartsWith("aria-", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool OpensNewWindow(ReadOnlySpan<char> target)
    {
        var t = target.Trim();
        return !t.IsEmpty
            && !t.Equals("_self", StringComparison.OrdinalIgnoreCase)
            && !t.Equals("_parent", StringComparison.OrdinalIgnoreCase)
            && !t.Equals("_top", StringComparison.OrdinalIgnoreCase);
    }

    private static string MergeRel(string? rel)
    {
        var tokens = new List<string>((rel ?? "").Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries));
        if (!tokens.Contains("noopener", StringComparer.OrdinalIgnoreCase)) tokens.Add("noopener");
        if (!tokens.Contains("noreferrer", StringComparer.OrdinalIgnoreCase)) tokens.Add("noreferrer");
        return string.Join(' ', tokens);
    }

    private string? SanitizeStyleValue(string value)
    {
        var css = SanitizeStyle(value);
        return css.Length == 0 ? null : css;
    }

    private string? SanitizeSrcset(Element element, string value)
    {
        var candidates = SrcsetParser.Parse(value);
        var kept = new List<string>(candidates.Count);
        foreach (var (url, descriptor) in candidates)
        {
            var safe = SanitizeUrl(element, "src", url);
            if (safe is null) return null; // one bad candidate drops the attribute
            kept.Add(descriptor.Length == 0 ? safe : safe + " " + descriptor);
        }
        return kept.Count == 0 ? null : string.Join(", ", kept);
    }

    /// <summary>Returns the URL to keep, or <see langword="null"/> when its scheme is not allowed.</summary>
    private string? SanitizeUrl(Element element, string attribute, string value)
    {
        // Browsers strip leading/trailing C0 controls and spaces, and remove tabs and newlines anywhere.
        var trimmed = value.AsSpan().Trim("\u0000\u0001\u0002\u0003\u0004\u0005\u0006\u0007\u0008\u0009\u000A\u000B\u000C\u000D\u000E\u000F\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001A\u001B\u001C\u001D\u001E\u001F ");
        string url = trimmed.ContainsAny('\t', '\n', '\r')
            ? trimmed.ToString().Replace("\t", "").Replace("\n", "").Replace("\r", "")
            : trimmed.ToString();

        // Reject backslash and mixed-slash protocol-relative URLs (\\, /\, \/) which browsers normalize to //.
        if (url.Length >= 2 && url[0] is '/' or '\\' && url[1] is '/' or '\\' && (url[0] == '\\' || url[1] == '\\'))
            return null;

        int colon = url.IndexOf(':');
        int delimiter = url.IndexOfAny(['/', '?', '#']);
        bool hasScheme = colon > 0 && (delimiter < 0 || colon < delimiter);
        if (hasScheme)
        {
            var scheme = url.AsSpan(0, colon);
            if (!IsSchemeName(scheme)) return null;
            if (scheme.Equals("data", StringComparison.OrdinalIgnoreCase))
                return AllowDataImages && attribute.Equals("src", StringComparison.OrdinalIgnoreCase)
                    && element.TagName == "img" && IsSafeDataImage(url) ? url : null;
            if (!AllowedSchemes.Contains(scheme.ToString())) return null;
            return url;
        }

        // A colon before the first delimiter that is not a valid scheme (":x", "1:x") is unsafe to guess about.
        if (colon == 0) return null;

        if (BaseUri is not null && Uri.TryCreate(BaseUri, url, out var absolute)
            && AllowedSchemes.Contains(absolute.Scheme))
            return absolute.AbsoluteUri;
        return url;
    }

    private static bool IsSchemeName(ReadOnlySpan<char> scheme)
    {
        if (scheme.IsEmpty || !char.IsAsciiLetter(scheme[0])) return false;
        foreach (char c in scheme)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.')) return false;
        return true;
    }

    private static bool IsSafeDataImage(string url)
    {
        var rest = url.AsSpan(5);
        foreach (var type in (ReadOnlySpan<string>)["image/png", "image/gif", "image/jpeg", "image/webp", "image/avif"])
        {
            if (rest.StartsWith(type, StringComparison.OrdinalIgnoreCase)
                && rest.Length > type.Length && rest[type.Length] is ';' or ',')
                return true;
        }
        return false;
    }

    private string SanitizeStyle(string style)
    {
        var result = new System.Text.StringBuilder();
        foreach (var declaration in SplitDeclarations(style))
        {
            int colon = declaration.IndexOf(':');
            if (colon <= 0) continue;
            string property = declaration[..colon].Trim();
            string value = declaration[(colon + 1)..].Trim();
            if (property.Length == 0 || value.Length == 0) continue;
            if (!AllowedCssProperties.Contains(property)) continue;
            if (!IsSafeCssValue(value)) continue;
            if (result.Length > 0) result.Append(' ');
            result.Append(property.ToLowerInvariant()).Append(": ").Append(value).Append(';');
        }
        return result.ToString();
    }

    private static IEnumerable<string> SplitDeclarations(string style)
    {
        int start = 0, depth = 0;
        char quote = '\0';
        for (int i = 0; i < style.Length; i++)
        {
            char c = style[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '"' or '\'') quote = c;
            else if (c == '(') depth++;
            else if (c == ')') depth = Math.Max(0, depth - 1);
            else if (c == ';' && depth == 0)
            {
                yield return style[start..i];
                start = i + 1;
            }
        }
        if (quote == '\0' && depth == 0) yield return style[start..];
    }

    private static bool IsSafeCssValue(string value)
    {
        // Escapes, comments, at-rules, markup and other declarations could all hide what follows.
        if (value.AsSpan().IndexOfAny("\\@<>{};`&") >= 0) return false;
        if (value.Contains("/*", StringComparison.Ordinal)) return false;
        if (value.Contains("expression", StringComparison.OrdinalIgnoreCase)
            || value.Contains("javascript", StringComparison.OrdinalIgnoreCase)
            || value.Contains("vbscript", StringComparison.OrdinalIgnoreCase)
            || value.Contains("behavior", StringComparison.OrdinalIgnoreCase)
            || value.Contains("binding", StringComparison.OrdinalIgnoreCase))
            return false;

        // Every function must be one of the harmless ones (blocks url(), image(), image-set(), var(), etc.)
        // while allowing nested grouping parens inside allowed functions like calc((100% - 20px) / 2).
        int parenDepth = 0;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c < 0x20 || c == 0x7F) return false;

            if (c == '(')
            {
                int j = i;
                while (j > 0 && (char.IsAsciiLetterOrDigit(value[j - 1]) || value[j - 1] == '-')) j--;
                if (j < i)
                {
                    if (!CssFunctions.Contains(value[j..i])) return false;
                }
                else if (parenDepth == 0)
                {
                    return false;
                }
                parenDepth++;
            }
            else if (c == ')')
            {
                if (parenDepth == 0) return false;
                parenDepth--;
            }
        }
        return parenDepth == 0;
    }
}
