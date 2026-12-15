namespace NkkinParser;

/// <summary>Serializes a DOM subtree back to HTML.</summary>
public static class HtmlSerializer
{
    /// <summary>
    /// Serializes <paramref name="node"/>. With <paramref name="outer"/> the node's own tag is
    /// included; otherwise only its children are written. Text and attribute values are
    /// entity-escaped, except text inside script/style-like elements, which is written verbatim.
    /// </summary>
    [System.Runtime.CompilerServices.SkipLocalsInit]
    public static string Serialize(Node node, bool outer = false)
    {
        Span<char> initialBuffer = stackalloc char[1024];
        var builder = new ValueStringBuilder(initialBuffer);

        try
        {
            SerializeIterative(ref builder, node, outer);
            return builder.ToString();
        }
        finally
        {
            builder.Dispose();
        }
    }

    private static void SerializeIterative(ref ValueStringBuilder builder, Node root, bool outer)
    {
        var stack = new Stack<(Node Node, bool IsEnd, bool Outer)>();
        stack.Push((root, false, outer));

        while (stack.Count > 0)
        {
            var (node, isEnd, isOuter) = stack.Pop();

            if (node is Element el)
            {
                if (isEnd)
                {
                    if (isOuter && !HtmlUtils.IsVoidElement(el.TagName))
                    {
                        builder.Append("</");
                        builder.Append(el.TagName);
                        builder.Append('>');
                    }
                }
                else
                {
                    if (isOuter)
                    {
                        builder.Append('<');
                        builder.Append(el.TagName);
                        var attributes = el.ReadAttributes;
                        for (int i = 0; i < attributes.Count; i++)
                        {
                            builder.Append(' ');
                            builder.Append(attributes.GetNameAt(i));
                            builder.Append("=\"");
                            Escape(ref builder, attributes.GetValueSpanAt(i), HtmlUtils.AttributeEscapeChars);
                            builder.Append('\"');
                        }
                        builder.Append('>');

                        // The parser drops one newline right after <pre>, <textarea> and <listing>,
                        // so content that starts with one needs an extra newline to survive a
                        // serialize -> reparse round trip.
                        if (el.Namespace == ElementNamespace.Html &&
                            el.TagName is "pre" or "textarea" or "listing" &&
                            el.FirstChild is Text { Data: [ '\n', .. ] })
                        {
                            builder.Append('\n');
                        }

                        if (!HtmlUtils.IsVoidElement(el.TagName))
                            stack.Push((el, true, true));
                    }

                    // Push children in reverse order so they pop in document order
                    for (var child = el.LastChild; child != null; child = child.PreviousSibling)
                        stack.Push((child, false, true));
                }
            }
            else if (node is Text text)
            {
                if (text.Parent is Element parent && HtmlUtils.IsRawTextContainer(parent.TagName))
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
            else if (node is Document doc)
            {
                for (var child = doc.LastChild; child != null; child = child.PreviousSibling)
                    stack.Push((child, false, true));
            }
            else if (node is Doctype doctype)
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
            else if (node is ProcessingInstruction pi)
            {
                builder.Append("<?");
                builder.Append(pi.Target);
                builder.Append(' ');
                builder.Append(pi.Data);
                builder.Append("?>");
            }
        }
    }

    private static void AppendQuoted(ref ValueStringBuilder builder, string value)
    {
        char quote = value.Contains('"') ? '\'' : '"';
        builder.Append(quote);
        builder.Append(value);
        builder.Append(quote);
    }

    // Copies `value`, replacing '&', '<', '>' (and '"' for attributes) with entities. Runs of
    // characters that need no escaping are appended in one go.
    private static void Escape(ref ValueStringBuilder builder, ReadOnlySpan<char> value, System.Buffers.SearchValues<char> special)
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
