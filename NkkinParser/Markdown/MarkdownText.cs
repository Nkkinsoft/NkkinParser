using System.Buffers;
using System.Text;

namespace NkkinParser.Markdown;

internal static class MarkdownText
{
    // HTML whitespace only: U+00A0 (&nbsp;) and other Unicode spaces are content.
    public static readonly SearchValues<char> HtmlWhitespace = SearchValues.Create(" \t\n\f\r");

    // Trims and collapses HTML whitespace to single spaces.
    public static string Collapse(string text)
    {
        var span = text.AsSpan();
        int start = span.IndexOfAnyExcept(HtmlWhitespace);
        if (start < 0) return string.Empty;
        int end = span.LastIndexOfAnyExcept(HtmlWhitespace);
        span = span.Slice(start, end - start + 1);
        if (span.IndexOfAny(HtmlWhitespace) < 0) return span.Length == text.Length ? text : span.ToString();

        var sb = new StringBuilder(span.Length);
        while (span.Length > 0)
        {
            int word = span.IndexOfAny(HtmlWhitespace);
            if (word < 0)
            {
                sb.Append(span);
                break;
            }
            sb.Append(span.Slice(0, word)).Append(' ');
            span = span.Slice(word);
            span = span.Slice(span.IndexOfAnyExcept(HtmlWhitespace));
        }
        return sb.ToString();
    }
}
