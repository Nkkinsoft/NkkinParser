using System.Text;

namespace NkkinParser.Markdown;

// HTML to Markdown (CommonMark plus GitHub's tables, strikethrough and task lists). The walk is
// iterative, like every other tree walk in the library; the only nesting is one level for table
// cells, which are converted on their own and never convert a nested table as a table.
internal static class MarkdownConverter
{
    public static string Convert(Node node, MarkdownOptions options)
    {
        _ = options.Bullet; // validates BulletMarker before any work
        Node? root = node is Document document ? (Node?)document.Body ?? document.DocumentElement : node;
        if (root is null) return string.Empty;

        var context = new Context(options, BaseFor(node, options));
        var writer = new MarkdownWriter(options, cell: false);
        Walk(root, includeRoot: node is not Document, writer, context);
        return writer.ToString();
    }

    private sealed class Context(MarkdownOptions options, Uri? baseUri)
    {
        public readonly MarkdownOptions Options = options;
        public readonly Uri? BaseUri = baseUri;
        public readonly List<ListState> Lists = new();
        public int LastListEnd = -1;          // writer length when the last list ended
        public string? BlockLinkTarget;       // a link wrapping a heading: the link goes on the heading
        public Element? BlockLinkElement;
        public Element? BlockLinkHeading;
    }

    private struct ListState
    {
        public bool Ordered;
        public bool Alternate; // follows another list directly: a different marker keeps them apart
        public bool Indented;  // a list directly inside another list, indented under its last item
        public int Items;
        public int Next;
    }

    private enum Visit { Skip, Entered }

    private static void Walk(Node root, bool includeRoot, MarkdownWriter writer, Context context)
    {
        Node? current = includeRoot ? root : root.FirstChild;
        while (current != null)
        {
            if (Enter(current, writer, context) == Visit.Entered)
            {
                if (current.FirstChild is { } child)
                {
                    current = child;
                    continue;
                }
                Exit((Element)current, writer, context);
            }

            // Leave finished elements until a sibling is found.
            while (true)
            {
                if (ReferenceEquals(current, root)) return;
                if (current!.NextSibling is { } next)
                {
                    current = next;
                    break;
                }
                current = current.Parent;
                if (current is null) return;
                if (ReferenceEquals(current, root))
                {
                    if (includeRoot) Exit((Element)current, writer, context);
                    return;
                }
                Exit((Element)current, writer, context);
            }
        }
    }

    private static Visit Enter(Node node, MarkdownWriter writer, Context context)
    {
        if (node is Text text)
        {
            writer.WriteText(text.Data);
            return Visit.Skip;
        }
        if (node is not Element element) return Visit.Skip;
        if (element.Namespace != ElementNamespace.Html)
            return element.Namespace == ElementNamespace.MathMl ? Visit.Entered : Visit.Skip;

        switch (element.TagName)
        {
            case "script" or "style" or "template" or "noscript" or "head" or "title" or "meta" or "link" or "base"
                or "select" or "textarea" or "iframe" or "object" or "embed" or "audio" or "video"
                or "canvas" or "map" or "frameset" or "frame" or "noframes" or "datalist" or "dialog":
                return Visit.Skip;
            case "br":
                writer.LineBreak();
                return Visit.Skip;
            case "hr":
                writer.ThematicBreak();
                return Visit.Skip;
            case "pre" or "listing" or "xmp" or "plaintext":
                writer.CodeBlock(element.TextContent, CodeLanguage(element));
                return Visit.Skip;
            case "code" or "kbd" or "samp" or "tt":
                writer.CodeSpan(element.TextContent);
                return Visit.Skip;
            case "img":
                WriteImage(element, writer, context);
                return Visit.Skip;
            case "input":
                if (element.GetAttribute("type") is { } type && type.Equals("checkbox", StringComparison.OrdinalIgnoreCase))
                    writer.TaskMarker(element.HasAttribute("checked"));
                return Visit.Skip;
            case "table" when !writer.IsCell && !writer.IsSingleLine:
                WriteTable(element, writer, context);
                return Visit.Skip;
        }

        EnterElement(element, writer, context);
        return Visit.Entered;
    }

    private static void EnterElement(Element element, MarkdownWriter writer, Context context)
    {
        string tag = element.TagName;
        switch (tag)
        {
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                writer.BlockBreak(2);
                writer.BeginHeading(tag[1] - '0');
                if (context.BlockLinkTarget is { } blockLink && context.BlockLinkHeading is null)
                {
                    context.BlockLinkHeading = element;
                    writer.OpenMark("[", "](" + blockLink + ")");
                }
                return;
            case "blockquote":
                writer.BlockBreak(2);
                writer.PushContainer("> ", marker: null);
                return;
            case "ul" or "ol" or "menu":
                writer.BlockBreak(InListItem(element) || IsListInList(element) ? 1 : 2);
                // <ul><li>a</li><ul>…</ul></ul>: indent it under the item before it, as browsers show it.
                bool indented = IsListInList(element) && context.Lists.Count > 0 && context.Lists[^1].Items > 0;
                if (indented)
                {
                    var outer = context.Lists[^1];
                    int width = outer.Ordered ? Math.Max(0, outer.Next - 1).ToString().Length + 2 : 2;
                    writer.PushContainer(new string(' ', width), marker: null);
                }
                context.Lists.Add(new ListState
                {
                    Indented = indented,
                    Ordered = tag == "ol",
                    Alternate = context.LastListEnd == writer.Length && writer.Length > 0,
                    Next = tag == "ol" ? ListStart(element) : 1,
                });
                return;
            case "li":
            {
                writer.BlockBreak(1);
                string marker = context.Options.Bullet;
                if (context.Lists.Count > 0 && ReferenceEquals(element.Parent, ListOwner(element)))
                {
                    var state = context.Lists[^1];
                    state.Items++;
                    context.Lists[^1] = state;
                    if (state.Alternate && !state.Ordered) marker = marker[0] == '-' ? "* " : "- ";
                    if (state.Ordered)
                    {
                        if (element.GetAttribute("value") is { } value && int.TryParse(value.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int v) && v >= 0) state.Next = v;
                        marker = Math.Min(state.Next, 999_999_999) + (state.Alternate ? ") " : ". ");
                        state.Next++;
                        context.Lists[^1] = state;
                    }
                }
                writer.PushContainer(new string(' ', marker.Length), marker);
                return;
            }
            case "dt":
                writer.BlockBreak(2);
                writer.OpenMark("**", "**");
                return;
            case "strong" or "b":
                writer.OpenMark("**", "**");
                return;
            case "em" or "i" or "cite" or "dfn" or "var":
                writer.OpenMark("*", "*");
                return;
            case "del" or "s" or "strike":
                writer.OpenMark("~~", "~~");
                return;
            case "a":
                if (LinkTarget(element, context) is { } target)
                {
                    if (context.BlockLinkElement is null && ContainsHeading(element))
                    {
                        // A card link around a heading: link the heading and keep the rest as blocks.
                        context.BlockLinkElement = element;
                        context.BlockLinkTarget = target;
                        context.BlockLinkHeading = null;
                        return;
                    }
                    writer.OpenMark("[", "](" + target + ")");
                    writer.BeginSingleLine();
                }
                return;
            case "td" or "th":
                if (element.PreviousElementSibling is not null) writer.CellSeparator();
                return;
        }

        int lines = BlockLines(tag);
        if (lines > 0) writer.BlockBreak(lines);
    }

    private static void Exit(Element element, MarkdownWriter writer, Context context)
    {
        if (element.Namespace != ElementNamespace.Html) return;
        string tag = element.TagName;
        switch (tag)
        {
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                if (ReferenceEquals(context.BlockLinkHeading, element)) writer.CloseMark();
                writer.EndHeading();
                writer.BlockBreak(2);
                return;
            case "blockquote":
                writer.PopContainer();
                writer.BlockBreak(2);
                return;
            case "ul" or "ol" or "menu":
                if (context.Lists.Count > 0)
                {
                    if (context.Lists[^1].Indented) writer.PopContainer();
                    context.Lists.RemoveAt(context.Lists.Count - 1);
                }
                writer.BlockBreak(InListItem(element) || IsListInList(element) ? 1 : 2);
                context.LastListEnd = writer.Length;
                return;
            case "li":
                writer.PopContainer();
                writer.BlockBreak(1);
                return;
            case "dt":
                writer.CloseMark();
                writer.BlockBreak(2);
                return;
            case "strong" or "b" or "em" or "i" or "cite" or "dfn" or "var" or "del" or "s" or "strike":
                writer.CloseMark();
                return;
            case "a":
                if (ReferenceEquals(context.BlockLinkElement, element))
                {
                    context.BlockLinkElement = null;
                    context.BlockLinkTarget = null;
                    context.BlockLinkHeading = null;
                    return;
                }
                if (LinkTarget(element, context) is not null)
                {
                    // An icon link (<a aria-label="GitHub"><svg>…) has no text: its label stands in.
                    if (!writer.TopMarkEmitted && Label(element) is { } label) writer.WriteText(label);
                    writer.EndSingleLine();
                    writer.CloseMark();
                }
                return;
        }

        int lines = BlockLines(tag);
        if (lines > 0) writer.BlockBreak(lines);
    }

    // 2 = paragraph-like (blank line around it), 1 = its own line.
    private static int BlockLines(string tag) => tag switch
    {
        "p" or "div" or "section" or "article" or "header" or "footer" or "nav" or "aside" or "main" or "figure"
            or "figcaption" or "address" or "fieldset" or "legend" or "form" or "details" or "summary" or "center"
            or "caption" or "hgroup" or "search" or "dl" or "dd" or "body" or "html" or "table" => 2,
        "tr" or "thead" or "tbody" or "tfoot" => 1,
        _ => 0
    };

    private static string? Label(Element anchor)
    {
        var label = anchor.GetAttribute("aria-label");
        if (string.IsNullOrWhiteSpace(label)) label = anchor.GetAttribute("title");
        return string.IsNullOrWhiteSpace(label) ? null : label;
    }

    private static bool ContainsHeading(Element element)
    {
        foreach (var descendant in element.Descendants())
            if (descendant is { Namespace: ElementNamespace.Html, TagName: "h1" or "h2" or "h3" or "h4" or "h5" or "h6" }) return true;
        return false;
    }

    private static bool IsListInList(Element list) =>
        list.Parent is Element { Namespace: ElementNamespace.Html, TagName: "ul" or "ol" or "menu" };

    private static bool InListItem(Element list) => list.Parent is Element { Namespace: ElementNamespace.Html, TagName: "li" };

    private static Element? ListOwner(Element item)
    {
        for (var parent = item.Parent as Element; parent != null; parent = parent.Parent as Element)
            if (parent is { Namespace: ElementNamespace.Html, TagName: "ul" or "ol" or "menu" }) return parent;
        return null;
    }

    private static int ListStart(Element list) =>
        list.GetAttribute("start") is { } start && int.TryParse(start.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int n) && n >= 0 ? n : 1;

    private static string CodeLanguage(Element pre)
    {
        var code = pre.FirstElementChild is { TagName: "code" } inner && inner.NextElementSibling is null ? inner : null;
        return LanguageFromClass(code?.GetAttribute("class")) ?? LanguageFromClass(pre.GetAttribute("class")) ?? string.Empty;
    }

    private static string? LanguageFromClass(string? classes)
    {
        if (classes is null) return null;
        foreach (var range in classes.AsSpan().SplitAny(" \t\n\f\r"))
        {
            var token = classes.AsSpan(range);
            foreach (var prefix in (ReadOnlySpan<string>)["language-", "lang-"])
            {
                if (token.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && token.Length > prefix.Length)
                {
                    var name = token.Slice(prefix.Length);
                    // A fence's info string cannot hold a backtick, and anything odd is safer left out.
                    foreach (char c in name)
                        if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '+' or '#' or '.' or '_')) return null;
                    return name.ToString();
                }
            }
        }
        return null;
    }

    private static Uri? BaseFor(Node node, MarkdownOptions options)
    {
        if (!options.ResolveUrls) return null;
        var document = node as Document ?? node.OwnerDocument;
        return document?.ResolveUrl(string.Empty);
    }

    private static string? Resolve(string? url, Context context)
    {
        if (url is null) return null;
        var trimmed = url.Trim();
        if (trimmed.Length == 0) return trimmed;
        if (context.BaseUri is null) return trimmed;
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absolute) && (!absolute.IsFile || trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase)))
            return trimmed;
        return Uri.TryCreate(context.BaseUri, trimmed, out var resolved) ? resolved.AbsoluteUri : trimmed;
    }

    private static string? LinkTarget(Element anchor, Context context)
    {
        var href = anchor.GetAttribute("href");
        if (href is null) return null;
        href = href.Trim();
        if (href.Length == 0 || href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) return null;
        return Destination(Resolve(href, context)!) + Title(anchor.GetAttribute("title"));
    }

    private static void WriteImage(Element image, MarkdownWriter writer, Context context)
    {
        var alt = image.GetAttribute("alt") ?? string.Empty;
        var src = image.GetAttribute("src")?.Trim();
        if (string.IsNullOrEmpty(src) ||
            (!context.Options.KeepDataUriImages && src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)))
        {
            writer.WriteText(alt);
            return;
        }
        var sb = new StringBuilder(alt.Length + src.Length + 8);
        sb.Append("![");
        MarkdownWriter.AppendEscapedInline(sb, MarkdownText.Collapse(alt), writer.IsCell);
        sb.Append("](").Append(Destination(Resolve(src, context)!)).Append(Title(image.GetAttribute("title"))).Append(')');
        writer.WriteRaw(sb.ToString());
    }

    // A link destination: bare when it can be, in <...> when it holds spaces or parentheses that
    // would end it early.
    private static string Destination(string url)
    {
        url = url.Replace("\n", string.Empty).Replace("\r", string.Empty);
        if (url.Length == 0) return "<>";
        int depth = 0;
        bool bare = true;
        foreach (char c in url)
        {
            if (c == '(') depth++;
            else if (c == ')' && --depth < 0) bare = false;
            else if (c is ' ' or '<' or '>' || char.IsControl(c)) bare = false;
        }
        if (bare && depth == 0) return url.Replace("\\", "\\\\");
        return "<" + url.Replace("\\", "\\\\").Replace("<", "%3C").Replace(">", "%3E") + ">";
    }

    private static string Title(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return string.Empty;
        var text = MarkdownText.Collapse(title).Replace("\\", "\\\\").Replace("\"", "\\\"");
        return " \"" + text + "\"";
    }

    private static void WriteTable(Element table, MarkdownWriter writer, Context context)
    {
        var rows = new List<Element>();
        int headerRows = 0;
        Element? caption = null;
        // thead rows first, then the body rows and tr children in order, then tfoot, as the table shows them.
        foreach (var section in table.Children)
        {
            if (section.Namespace != ElementNamespace.Html) continue;
            if (section.TagName == "caption") caption ??= section;
            else if (section.TagName == "thead")
            {
                int before = rows.Count;
                AddRows(section, rows, insertAt: headerRows);
                headerRows += rows.Count - before;
            }
        }
        foreach (var section in table.Children)
        {
            if (section.Namespace != ElementNamespace.Html) continue;
            if (section.TagName == "tr") rows.Add(section);
            else if (section.TagName == "tbody") AddRows(section, rows, insertAt: -1);
        }
        foreach (var section in table.Children)
            if (section is { Namespace: ElementNamespace.Html, TagName: "tfoot" }) AddRows(section, rows, insertAt: -1);

        var grid = new List<List<string>>(rows.Count);
        var alignments = new List<char>();
        int columns = 0;
        foreach (var row in rows)
        {
            var cells = new List<string>();
            foreach (var cell in row.Children)
            {
                if (cell is not { Namespace: ElementNamespace.Html, TagName: "td" or "th" }) continue;
                if (grid.Count == 0) alignments.Add(Alignment(cell));
                cells.Add(ConvertCell(cell, context));
                int span = cell.GetAttribute("colspan") is { } cs && int.TryParse(cs.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int n) ? Math.Clamp(n, 1, 1000) : 1;
                for (int i = 1; i < span; i++)
                {
                    cells.Add(string.Empty);
                    if (grid.Count == 0) alignments.Add(alignments[^1]);
                }
            }
            if (cells.Count == 0) continue;
            columns = Math.Max(columns, cells.Count);
            grid.Add(cells);
        }

        writer.BlockBreak(2);
        if (caption is not null)
        {
            var captionText = ConvertCell(caption, context);
            if (captionText.Length > 0)
            {
                writer.WriteRaw(captionText);
                writer.BlockBreak(2);
            }
        }
        if (columns == 0) return;

        var line = new StringBuilder();
        for (int r = 0; r < grid.Count; r++)
        {
            line.Clear().Append('|');
            for (int c = 0; c < columns; c++)
            {
                var value = c < grid[r].Count ? grid[r][c] : string.Empty;
                line.Append(' ').Append(value).Append(value.Length == 0 ? "|" : " |");
            }
            writer.TableLine(line.ToString());
            if (r == 0)
            {
                line.Clear().Append('|');
                for (int c = 0; c < columns; c++)
                {
                    char align = c < alignments.Count ? alignments[c] : ' ';
                    line.Append(align switch { 'c' => " :---: |", 'r' => " ---: |", 'l' => " :--- |", _ => " --- |" });
                }
                writer.TableLine(line.ToString());
            }
        }
        writer.BlockBreak(2);
    }

    private static void AddRows(Element section, List<Element> rows, int insertAt)
    {
        foreach (var row in section.Children)
        {
            if (row is not { Namespace: ElementNamespace.Html, TagName: "tr" }) continue;
            if (insertAt < 0) rows.Add(row);
            else rows.Insert(insertAt++, row);
        }
    }

    private static char Alignment(Element cell)
    {
        var align = cell.GetAttribute("align");
        if (align is null && cell.GetAttribute("style") is { } style)
        {
            int at = style.IndexOf("text-align", StringComparison.OrdinalIgnoreCase);
            if (at >= 0)
            {
                int colon = style.IndexOf(':', at);
                if (colon >= 0)
                {
                    int end = style.IndexOf(';', colon);
                    align = style.Substring(colon + 1, (end < 0 ? style.Length : end) - colon - 1);
                }
            }
        }
        return align?.Trim().ToLowerInvariant() switch
        {
            "center" => 'c',
            "right" or "end" => 'r',
            "left" or "start" => 'l',
            _ => ' '
        };
    }

    private static string ConvertCell(Element cell, Context context)
    {
        var writer = new MarkdownWriter(context.Options, cell: true);
        var saved = context.Lists.Count;
        Walk(cell, includeRoot: false, writer, context);
        if (context.Lists.Count > saved) context.Lists.RemoveRange(saved, context.Lists.Count - saved);
        return writer.ToString();
    }
}
