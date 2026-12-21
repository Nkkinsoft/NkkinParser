using System.Buffers;

namespace NkkinParser;

/// <summary>Serializes a DOM subtree back to HTML.</summary>
public static class HtmlSerializer
{
    // Output is handed to a TextWriter in chunks of about this many characters.
    private const int ChunkSize = 16 * 1024;

    // Indentation stops growing past this many levels.
    internal const int MaxIndentLevels = 64;

    /// <summary>
    /// Serializes <paramref name="node"/>. With <paramref name="outer"/> the node's own tag is
    /// included; otherwise only its children are written. Text and attribute values are
    /// entity-escaped, except text inside script/style-like elements, which is written verbatim.
    /// </summary>
    public static string Serialize(Node node, bool outer = false) => Serialize(node, HtmlSerializerOptions.Default, outer);

    /// <summary>
    /// Serializes <paramref name="node"/> with <paramref name="options"/>, for example
    /// <see cref="HtmlSerializerOptions.Pretty"/> or <see cref="HtmlSerializerOptions.Minified"/>.
    /// </summary>
    [System.Runtime.CompilerServices.SkipLocalsInit]
    public static string Serialize(Node node, HtmlSerializerOptions options, bool outer = false)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(options);
        Span<char> initialBuffer = stackalloc char[1024];
        var builder = new ValueStringBuilder(initialBuffer);
        try
        {
            new Walk(node, outer, options).Run(ref builder, int.MaxValue);
            return builder.ToString();
        }
        finally
        {
            builder.Dispose();
        }
    }

    /// <summary>
    /// Writes <paramref name="node"/> to <paramref name="writer"/> in chunks, without building the whole
    /// HTML as one string first (for large documents written to a file or a stream).
    /// </summary>
    [System.Runtime.CompilerServices.SkipLocalsInit]
    public static void Serialize(Node node, TextWriter writer, HtmlSerializerOptions? options = null, bool outer = false)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(writer);
        var walk = new Walk(node, outer, options ?? HtmlSerializerOptions.Default);
        Span<char> initialBuffer = stackalloc char[1024];
        var builder = new ValueStringBuilder(initialBuffer);
        try
        {
            bool done;
            do
            {
                done = walk.Run(ref builder, ChunkSize);
                writer.Write(builder.AsSpan());
                builder.Length = 0;
            } while (!done);
        }
        finally
        {
            builder.Dispose();
        }
    }

    /// <summary>
    /// Writes <paramref name="node"/> to <paramref name="writer"/> asynchronously, in chunks of about
    /// 16K characters, for writers such as an ASP.NET Core response that do not allow synchronous writes.
    /// </summary>
    public static async Task SerializeAsync(Node node, TextWriter writer, HtmlSerializerOptions? options = null,
        bool outer = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(writer);
        var walk = new Walk(node, outer, options ?? HtmlSerializerOptions.Default);
        char[] buffer = ArrayPool<char>.Shared.Rent(ChunkSize * 2);
        try
        {
            bool done;
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                done = walk.RunInto(ref buffer, out int length);
                await writer.WriteAsync(buffer.AsMemory(0, length), cancellationToken).ConfigureAwait(false);
            } while (!done);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    // The walk's position lives on the heap (an explicit stack), so it can stop after any node and
    // resume: that is how output is handed to a writer in chunks. Iterative: no recursion, so deep
    // trees cannot overflow the call stack.
    private sealed class Walk
    {
        private readonly Stack<Item> _stack = new();
        private readonly HtmlSerializerOptions _options;
        private readonly bool _rootIsDocument;
        private bool _written;

        // `Depth` is the indentation level; `Break` writes a line break and indentation before the item.
        // `Verbatim` marks content under pre, textarea, script and the like, where no break may be added.
        private readonly record struct Item(Node Node, bool IsEnd, bool Outer, int Depth, bool Break, bool Verbatim);

        public Walk(Node root, bool outer, HtmlSerializerOptions options)
        {
            _options = options;
            _rootIsDocument = root is Document;
            if (root is Document || (root is Element && !outer))
            {
                // Only the children are written, starting at the left margin.
                PushChildren(root, parentDepth: -1, verbatim: root is Element e && InsideVerbatim(e));
            }
            else
            {
                _stack.Push(new Item(root, false, true, 0, false, root.Parent is Element p && InsideVerbatim(p)));
            }
        }

        // Fills a pooled array with the next chunk (growing it when one node is larger than a chunk).
        [System.Runtime.CompilerServices.SkipLocalsInit]
        public bool RunInto(ref char[] buffer, out int length)
        {
            Span<char> initialBuffer = stackalloc char[1024];
            var builder = new ValueStringBuilder(initialBuffer);
            try
            {
                bool done = Run(ref builder, ChunkSize);
                var chunk = builder.AsSpan();
                if (chunk.Length > buffer.Length)
                {
                    ArrayPool<char>.Shared.Return(buffer);
                    buffer = ArrayPool<char>.Shared.Rent(chunk.Length);
                }
                chunk.CopyTo(buffer);
                length = chunk.Length;
                return done;
            }
            finally
            {
                builder.Dispose();
            }
        }

        // Writes nodes until the output reaches `limit` characters or the walk ends; true when it ended.
        public bool Run(ref ValueStringBuilder builder, int limit)
        {
            var options = _options;
            while (_stack.Count > 0)
            {
                if (builder.Length >= limit) return false;
                var (node, isEnd, isOuter, depth, lineBreak, verbatim) = _stack.Pop();

                if (node is Comment && options.OmitComments && !isEnd) continue;
                if (lineBreak)
                {
                    if (_written) builder.Append(options.NewLine);
                    // Capped, so very deep input cannot make the output grow with the square of its depth.
                    for (int i = Math.Min(depth, MaxIndentLevels); i > 0; i--) builder.Append(options.IndentChars);
                }
                _written = true;

                if (node is Element el)
                {
                    if (isEnd)
                    {
                        builder.Append("</");
                        builder.Append(el.TagName);
                        builder.Append('>');
                        continue;
                    }

                    if (isOuter)
                    {
                        WriteStartTag(ref builder, el);
                        if (el.Namespace != ElementNamespace.Html || !HtmlUtils.IsVoidElement(el.TagName))
                            _stack.Push(new Item(el, true, true, depth, !verbatim && AllowsBreaks(el) && IsBlockish(LastWritten(el)), verbatim));
                    }
                    PushChildren(el, depth, verbatim);
                }
                else if (node is Text text)
                {
                    // Only the HTML elements are raw text: an SVG <script> or <style> holds ordinary, escaped text.
                    if (text.Parent is Element { Namespace: ElementNamespace.Html } parent && HtmlUtils.IsRawTextContainer(parent.TagName))
                        builder.Append(text.Data);
                    else
                        Escape(ref builder, text.Data, HtmlUtils.TextEscapeChars);
                }
                else if (node is Comment comment)
                {
                    builder.Append("<!--");
                    builder.Append(comment.Data);
                    builder.Append("-->");
                }
                else if (node is Doctype doctype)
                {
                    WriteDoctype(ref builder, doctype);
                }
                else if (node is ProcessingInstruction pi)
                {
                    builder.Append("<?");
                    builder.Append(pi.Target);
                    builder.Append(' ');
                    builder.Append(pi.Data);
                    builder.Append("?>");
                }
            }

            if (options.Indent && _rootIsDocument && _written) builder.Append(options.NewLine);
            return true;
        }

        // Pushes the children in reverse so they pop in document order, one level deeper than the parent.
        // With Indent, a child starts on its own line where the parser drops whitespace (see AllowsBreaks).
        private void PushChildren(Node parent, int parentDepth, bool verbatim)
        {
            bool breaks = !verbatim && AllowsBreaks(parent);
            verbatim |= parent is Element pe && KeepsWhitespace(pe);
            int depth = parentDepth + 1;
            for (var child = parent.LastChild; child != null; child = child.PreviousSibling)
            {
                bool lineBreak = breaks && IsBlockish(child)
                    && (PreviousWritten(child) is not { } previous || IsBlockish(previous));
                _stack.Push(new Item(child, false, true, depth, lineBreak, verbatim));
            }
        }

        // Line breaks are added only where the parser throws whitespace away: inside an HTML element that
        // keeps no whitespace of its own, before a node that is not text or an inline element, and only
        // after the start of the parent or after another such node (whitespace there never reaches the
        // tree; see HtmlParser.InsertCharacters and IsInlineElement). So reparsing gives the same tree.
        private bool AllowsBreaks(Node node)
        {
            if (!_options.Indent) return false;
            if (node is Document) return true;
            // Not inside inline elements: whitespace there can make the parser reopen formatting
            // elements (<a>, <b>, <font>...) that misnested markup left behind.
            return node is Element el && el.Namespace == ElementNamespace.Html && !KeepsWhitespace(el)
                && !HtmlUtils.IsPhrasingElement(el.TagName);
        }

        private static bool KeepsWhitespace(Element el) =>
            el.Namespace == ElementNamespace.Html && (el.TagName is "pre" or "textarea" or "listing" || HtmlUtils.IsRawTextContainer(el.TagName));

        // True when an ancestor (or the element itself) keeps its whitespace, for a walk that starts mid-tree.
        private static bool InsideVerbatim(Element element)
        {
            for (Element? e = element; e is not null; e = e.Parent as Element)
                if (KeepsWhitespace(e)) return true;
            return false;
        }

        private static bool IsBlockish(Node? node) => node switch
        {
            null or Text => false,
            Element e => !HtmlUtils.IsPhrasingElement(e.TagName),
            _ => true, // comments, doctypes, processing instructions
        };

        private Node? PreviousWritten(Node node)
        {
            var previous = node.PreviousSibling;
            while (previous is Comment && _options.OmitComments) previous = previous.PreviousSibling;
            return previous;
        }

        private Node? FirstWritten(Node parent)
        {
            var first = parent.FirstChild;
            while (first is Comment && _options.OmitComments) first = first.NextSibling;
            return first;
        }

        private Node? LastWritten(Node parent)
        {
            var last = parent.LastChild;
            while (last is Comment && _options.OmitComments) last = last.PreviousSibling;
            return last;
        }

        private void WriteStartTag(ref ValueStringBuilder builder, Element el)
        {
            builder.Append('<');
            builder.Append(el.TagName);
            var attributes = el.ReadAttributes;
            for (int i = 0; i < attributes.Count; i++)
            {
                builder.Append(' ');
                builder.Append(attributes.GetNameAt(i));
                var value = attributes.GetValueSpanAt(i);
                // A bare name followed by a name starting with '=' would read as name=value, so keep "" there.
                if (value.IsEmpty && _options.OmitEmptyAttributeValues &&
                    (i + 1 == attributes.Count || !attributes.GetNameAt(i + 1).StartsWith('='))) continue;
                if (_options.OmitAttributeQuotes && CanOmitQuotes(value))
                {
                    builder.Append('=');
                    Escape(ref builder, value, HtmlUtils.AttributeEscapeChars);
                    continue;
                }
                builder.Append("=\"");
                Escape(ref builder, value, HtmlUtils.AttributeEscapeChars);
                builder.Append('\"');
            }
            builder.Append('>');

            // The parser drops one newline right after <pre>, <textarea> and <listing>, so content that
            // starts with one needs an extra newline to survive a serialize -> reparse round trip.
            if (el.Namespace == ElementNamespace.Html &&
                el.TagName is "pre" or "textarea" or "listing" &&
                FirstWritten(el) is Text { Data: ['\n' or '\r', ..] })
            {
                builder.Append('\n');
            }
        }

        // An unquoted value ends at whitespace or '>', and may not contain quotes, '=', '<' or '`'; a
        // trailing '/' would read as a self-closing slash on some elements, so it keeps its quotes too.
        private static bool CanOmitQuotes(ReadOnlySpan<char> value) =>
            !value.IsEmpty && value.IndexOfAny(UnquotedUnsafe) < 0 && value[^1] != '/';

        private static void WriteDoctype(ref ValueStringBuilder builder, Doctype doctype)
        {
            builder.Append("<!DOCTYPE ");
            builder.Append(doctype.Name);
            // Legacy identifiers decide quirks mode, so keep them: reparsing must give the same tree.
            if (doctype.PublicId.Length > 0)
            {
                builder.Append(" PUBLIC ");
                AppendQuoted(ref builder, doctype.PublicId);
                if (doctype.SystemId.Length > 0)
                {
                    builder.Append(' ');
                    AppendQuoted(ref builder, doctype.SystemId);
                }
            }
            else if (doctype.SystemId.Length > 0)
            {
                builder.Append(" SYSTEM ");
                AppendQuoted(ref builder, doctype.SystemId);
            }
            builder.Append('>');
        }
    }

    private static readonly SearchValues<char> UnquotedUnsafe = SearchValues.Create(" \t\n\r\f\"'=<>`");

    private static void AppendQuoted(ref ValueStringBuilder builder, string value)
    {
        char quote = value.Contains('"') ? '\'' : '"';
        builder.Append(quote);
        builder.Append(value);
        builder.Append(quote);
    }

    // Copies `value`, replacing '&', '<', '>' (and '"' for attributes) with entities. Runs of
    // characters that need no escaping are appended in one go.
    private static void Escape(ref ValueStringBuilder builder, ReadOnlySpan<char> value, SearchValues<char> special)
    {
        while (!value.IsEmpty)
        {
            int idx = value.IndexOfAny(special);
            if (idx < 0)
            {
                builder.Append(value);
                return;
            }

            builder.Append(value.Slice(0, idx));
            builder.Append(value[idx] switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                _ => "&quot;",
            });
            value = value.Slice(idx + 1);
        }
    }
}
