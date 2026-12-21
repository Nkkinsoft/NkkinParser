using System.Text;

namespace NkkinParser;

/// <summary>Readable-text extraction: the text a reader sees, with line breaks where blocks end.</summary>
public static class PlainTextExtensions
{
    /// <summary>
    /// Returns the human-readable text of <paramref name="node"/>. Unlike <see cref="Node.TextContent"/>,
    /// which concatenates every text node, this puts paragraphs, headings and other blocks on their own
    /// lines (with a blank line after paragraphs and headings), turns <c>br</c> into a line break,
    /// separates table cells with a tab, keeps <c>pre</c> text verbatim and skips content nobody reads
    /// (<c>script</c>, <c>style</c>, <c>template</c>, <c>noscript</c> and the <c>head</c>). For a
    /// <see cref="Document"/>, only the body is read.
    /// The walk is iterative, so very deep trees are fine.
    /// </summary>
    public static string ToPlainText(this Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        Node? root = node is Document document ? (Node?)document.Body ?? document.DocumentElement : node;
        if (root is null) return string.Empty;
        if (root is Element rootElement && IsSkipped(rootElement)) return string.Empty;
        if (root is Text onlyText) return onlyText.Data;

        var writer = new Writer();
        Node? current = root.FirstChild;
        int preDepth = root is Element { Namespace: ElementNamespace.Html, TagName: "pre" or "listing" or "textarea" } ? 1 : 0;

        while (current != null)
        {
            bool descend = false;
            switch (current)
            {
                case Text text:
                    writer.WriteText(text.Data, preDepth > 0);
                    break;
                case Element element when !IsSkipped(element):
                    if (element.Namespace == ElementNamespace.Html && element.TagName == "br") writer.LineBreak();
                    else if (element.Namespace == ElementNamespace.Html && element.TagName == "hr") writer.BlockBreak(1);
                    else
                    {
                        BeforeElement(writer, element);
                        if (element.Namespace == ElementNamespace.Html && element.TagName is "pre" or "listing" or "textarea") preDepth++;
                        descend = element.FirstChild is not null;
                        if (!descend) AfterElement(writer, element, ref preDepth);
                    }
                    break;
            }

            if (descend)
            {
                current = current.FirstChild;
                continue;
            }

            // Leave finished elements, emitting their closing breaks, until a sibling is found.
            while (current != null && !ReferenceEquals(current, root) && current.NextSibling == null)
            {
                current = current.Parent;
                if (current is Element closed && !ReferenceEquals(current, root)) AfterElement(writer, closed, ref preDepth);
            }
            if (current == null || ReferenceEquals(current, root)) break;
            current = current.NextSibling;
        }

        return writer.ToString();
    }

    private static bool IsSkipped(Element element) =>
        element.TagName is "script" or "style" ||
        (element.Namespace == ElementNamespace.Html &&
         element.TagName is "template" or "noscript" or "head" or "title" or "meta" or "link");

    private static void BeforeElement(Writer writer, Element element)
    {
        if (element.Namespace != ElementNamespace.Html) return;
        int lines = BlockLines(element.TagName);
        if (lines > 0) writer.BlockBreak(lines);
        else if (element.TagName is "td" or "th" && element.PreviousElementSibling is not null) writer.Tab();
    }

    private static void AfterElement(Writer writer, Element element, ref int preDepth)
    {
        if (element.Namespace != ElementNamespace.Html) return;
        if (element.TagName is "pre" or "listing" or "textarea") preDepth--;
        int lines = BlockLines(element.TagName);
        if (lines > 0) writer.BlockBreak(lines);
    }

    // 2 = paragraph-like (blank line around it), 1 = block on its own line, 0 = inline.
    private static int BlockLines(string tag) => tag switch
    {
        "p" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "blockquote" or "pre" or "listing" or "figure"
            or "table" or "ul" or "ol" or "dl" or "address" or "fieldset" => 2,
        "div" or "section" or "article" or "header" or "footer" or "nav" or "aside" or "main" or "li" or "dt" or "dd"
            or "tr" or "caption" or "form" or "figcaption" or "details" or "summary" or "legend" or "option"
            or "tbody" or "thead" or "tfoot" or "hgroup" or "menu" or "center" or "dialog" or "search" => 1,
        _ => 0
    };

    // Collects text, merging requested breaks so blocks never produce runs of empty lines.
    private sealed class Writer
    {
        private readonly StringBuilder _sb = new();
        private int _pendingLines;   // newlines requested since the last text
        private bool _pendingSpace;  // collapsed whitespace waiting for the next word
        private bool _pendingTab;

        public void WriteText(string data, bool verbatim)
        {
            if (data.Length == 0) return;
            if (verbatim)
            {
                Flush();
                _sb.Append(data);
                return;
            }

            int i = 0;
            while (i < data.Length)
            {
                if (HtmlUtils.IsHtmlSpace(data[i]))
                {
                    while (i < data.Length && HtmlUtils.IsHtmlSpace(data[i])) i++;
                    if (_sb.Length > 0) _pendingSpace = true;
                    continue;
                }
                int start = i;
                while (i < data.Length && !HtmlUtils.IsHtmlSpace(data[i])) i++;
                Flush();
                _sb.Append(data, start, i - start);
            }
        }

        public void LineBreak()
        {
            if (_sb.Length == 0) return;
            _pendingSpace = false;
            _pendingTab = false;
            _pendingLines++;
            if (_pendingLines > 2) _pendingLines = 2;
        }

        public void BlockBreak(int lines)
        {
            if (_sb.Length == 0) return;
            _pendingSpace = false;
            _pendingTab = false;
            if (lines > _pendingLines) _pendingLines = lines;
        }

        public void Tab()
        {
            if (_sb.Length == 0 || _pendingLines > 0) return;
            _pendingSpace = false;
            _pendingTab = true;
        }

        private void Flush()
        {
            if (_pendingLines > 0)
            {
                TrimTrailingSpaces();
                _sb.Append('\n', _pendingLines);
            }
            else if (_pendingTab) _sb.Append('\t');
            else if (_pendingSpace) _sb.Append(' ');
            _pendingLines = 0;
            _pendingSpace = false;
            _pendingTab = false;
        }

        private void TrimTrailingSpaces()
        {
            int end = _sb.Length;
            while (end > 0 && _sb[end - 1] is ' ' or '\t') end--;
            _sb.Length = end;
        }

        public override string ToString()
        {
            TrimTrailingSpaces();
            return _sb.ToString();
        }
    }
}
