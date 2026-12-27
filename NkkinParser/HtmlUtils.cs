using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace NkkinParser;

internal static class HtmlUtils
{
    private static readonly char[] HtmlWhitespace = { ' ', '\t', '\n', '\r', '\f' };

    public static ReadOnlySpan<char> ExtractTagName(ReadOnlySpan<char> tag)
    {
        int i = 0;
        while (i < tag.Length && (tag[i] == '<' || tag[i] == '/')) i++;
        int start = i;
        while (i < tag.Length && !IsHtmlSpace(tag[i]) && tag[i] != '>' && tag[i] != '/') i++;
        return tag.Slice(start, i - start);
    }

    // HTML "space characters" per the spec (space, tab, LF, FF, CR).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsHtmlSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    // HTML "space characters" per the spec (space, tab, LF, FF, CR) - used to split
    // the class attribute. String.Split(' ') alone misses tab/CR/LF-separated classes.
    public static string[] SplitClassList(string value) =>
        value.Split(HtmlWhitespace, StringSplitOptions.RemoveEmptyEntries);

    // The attributes whose values attribute selectors compare ASCII case-insensitively on HTML elements
    // (HTML standard, "case-sensitivity of selectors"), unless the selector has an explicit "s" flag.
    private static readonly System.Collections.Frozen.FrozenSet<string> CaseInsensitiveAttributeValues =
        System.Collections.Frozen.FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
            "accept", "accept-charset", "align", "alink", "axis", "bgcolor", "charset", "checked", "clear", "codetype",
            "color", "compact", "declare", "defer", "dir", "direction", "disabled", "enctype", "face", "frame",
            "hreflang", "http-equiv", "lang", "language", "link", "media", "method", "multiple", "nohref", "noresize",
            "noshade", "nowrap", "readonly", "rel", "rev", "rules", "scope", "scrolling", "selected", "shape", "target",
            "text", "type", "valign", "valuetype", "vlink");

    public static bool IsCaseInsensitiveAttributeValue(string name) => CaseInsensitiveAttributeValues.Contains(name);

    // CSS/HTML attribute-value comparison folds only ASCII A–Z. OrdinalIgnoreCase also
    // folds non-ASCII letters, so it is not the correct final comparison for selectors.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static char FoldAscii(char c) => (uint)(c - 'A') <= 'Z' - 'A' ? (char)(c | 0x20) : c;

    public static bool AttributeValueEquals(ReadOnlySpan<char> left, ReadOnlySpan<char> right, bool asciiIgnoreCase)
    {
        if (!asciiIgnoreCase) return left.SequenceEqual(right);
        if (left.Length != right.Length) return false;
        // Fast vectorized path for common ASCII values; exact UTF-16 comparison for other code units.
        if (System.Text.Ascii.EqualsIgnoreCase(left, right)) return true;
        for (int i = 0; i < left.Length; i++)
            if (FoldAscii(left[i]) != FoldAscii(right[i])) return false;
        return true;
    }

    public static bool AttributeValueStartsWith(ReadOnlySpan<char> value, ReadOnlySpan<char> prefix, bool asciiIgnoreCase) =>
        value.Length >= prefix.Length && AttributeValueEquals(value[..prefix.Length], prefix, asciiIgnoreCase);

    public static bool AttributeValueEndsWith(ReadOnlySpan<char> value, ReadOnlySpan<char> suffix, bool asciiIgnoreCase) =>
        value.Length >= suffix.Length && AttributeValueEquals(value[^suffix.Length..], suffix, asciiIgnoreCase);

    public static bool AttributeValueContains(ReadOnlySpan<char> value, ReadOnlySpan<char> needle, bool asciiIgnoreCase)
    {
        if (!asciiIgnoreCase) return value.IndexOf(needle, StringComparison.Ordinal) >= 0;
        if (needle.IsEmpty) return true;
        // OrdinalIgnoreCase is a fast superset of the ASCII-only search. Accept its first match
        // only if it passes the exact comparison; a Unicode-only fold can otherwise be a false hit.
        int first = value.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
        if (first < 0) return false;
        if (AttributeValueEquals(value.Slice(first, needle.Length), needle, true)) return true;

        // Rare Unicode false hit: continue with a linear KMP search, not repeated substring
        // rescans that can go quadratic on long adversarial values.
        int[]? rented = null;
        Span<int> prefix = needle.Length <= 128 ? stackalloc int[needle.Length]
            : (rented = ArrayPool<int>.Shared.Rent(needle.Length)).AsSpan(0, needle.Length);
        try
        {
            prefix[0] = 0;
            for (int i = 1, matched = 0; i < needle.Length; i++)
            {
                char c = FoldAscii(needle[i]);
                while (matched > 0 && c != FoldAscii(needle[matched])) matched = prefix[matched - 1];
                if (c == FoldAscii(needle[matched])) matched++;
                prefix[i] = matched;
            }
            for (int i = first + 1, matched = 0; i < value.Length; i++)
            {
                char c = FoldAscii(value[i]);
                while (matched > 0 && c != FoldAscii(needle[matched])) matched = prefix[matched - 1];
                if (c == FoldAscii(needle[matched])) matched++;
                if (matched == needle.Length) return true;
            }
            return false;
        }
        finally
        {
            if (rented is not null) ArrayPool<int>.Shared.Return(rented);
        }
    }

    public static bool AttributeWordContains(ReadOnlySpan<char> value, ReadOnlySpan<char> word, bool asciiIgnoreCase)
    {
        if (!asciiIgnoreCase) return ClassListContains(value, word, StringComparison.Ordinal);
        if (word.IsEmpty) return false;
        int i = 0;
        while (i < value.Length)
        {
            while (i < value.Length && IsHtmlSpace(value[i])) i++;
            int start = i;
            while (i < value.Length && !IsHtmlSpace(value[i])) i++;
            if (i > start && AttributeValueEquals(value.Slice(start, i - start), word, true)) return true;
        }
        return false;
    }

    /// <summary>True if the whitespace-separated <paramref name="classList"/> contains <paramref name="cls"/> (allocation-free).</summary>
    public static bool ClassListContains(ReadOnlySpan<char> classList, ReadOnlySpan<char> cls, StringComparison comparison)
    {
        if (cls.IsEmpty) return false;

        int i = 0;
        while (i < classList.Length)
        {
            while (i < classList.Length && IsHtmlSpace(classList[i])) i++;
            int start = i;
            while (i < classList.Length && !IsHtmlSpace(classList[i])) i++;
            if (i > start && classList.Slice(start, i - start).Equals(cls, comparison)) return true;
        }
        return false;
    }

    /// <summary>
    /// True if a start-tag token ends with the self-closing flag. A "/" right before ">" only counts when
    /// it is not the end of an unquoted attribute value: per the tokenizer rules <c>&lt;a href=x/&gt;</c>
    /// has the value <c>x/</c> and is not self-closing, while <c>&lt;br/&gt;</c> and <c>&lt;a b="x"/&gt;</c> are.
    /// </summary>
    public static bool IsSelfClosingStartTag(ReadOnlySpan<char> tag)
    {
        if (tag.Length < 3 || !tag.EndsWith("/>", StringComparison.Ordinal)) return false;

        int i = 1;
        while (i < tag.Length && !IsHtmlSpace(tag[i]) && tag[i] != '>' && tag[i] != '/') i++; // tag name
        while (i < tag.Length)
        {
            char c = tag[i];
            if (IsHtmlSpace(c)) { i++; continue; }
            if (c == '>') return false;
            if (c == '/') { if (i + 1 < tag.Length && tag[i + 1] == '>') return true; i++; continue; }

            // Attribute name (a leading '=' belongs to it).
            i++;
            while (i < tag.Length && !IsHtmlSpace(tag[i]) && tag[i] is not ('=' or '>' or '/')) i++;
            while (i < tag.Length && IsHtmlSpace(tag[i])) i++;
            if (i >= tag.Length || tag[i] != '=') continue;

            i++;
            while (i < tag.Length && IsHtmlSpace(tag[i])) i++;
            if (i >= tag.Length) return false;
            if (tag[i] is '"' or '\'')
            {
                int close = tag.Slice(i + 1).IndexOf(tag[i]);
                if (close < 0) return false;
                i += close + 2;
            }
            else
            {
                // Unquoted value: runs to whitespace or '>', swallowing any '/'.
                while (i < tag.Length && !IsHtmlSpace(tag[i]) && tag[i] != '>') i++;
            }
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsVoidElement(string tag) =>
        tag is "area" or "base" or "basefont" or "bgsound" or "br" or "col" or "embed" or "frame" or "hr" or "img" or "input"
            or "keygen" or "link" or "meta" or "param" or "source" or "track" or "wbr";

    // The elements the parser's whitespace model treats as inline (whitespace next to them is kept).
    // Must stay the same list as HtmlParser.IsInlineElement; SerializerOptionsTests checks it.
    public static bool IsPhrasingElement(string tag) =>
        tag is "a" or "abbr" or "b" or "bdi" or "bdo" or "big" or "button" or "cite" or "code" or "data" or "del"
            or "dfn" or "em" or "font" or "i" or "img" or "input" or "ins" or "kbd" or "label" or "mark" or "q"
            or "s" or "samp" or "select" or "small" or "span" or "strike" or "strong" or "sub" or "sup" or "time"
            or "tt" or "u" or "var" or "nobr";

    // Elements whose text children are serialized verbatim, never entity-escaped. Not <noscript>: the
    // standard writes it verbatim only when scripting is on, and the parser works with scripting off,
    // so its content is markup and text inside it must be escaped to reparse as text.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsRawTextContainer(string tag) =>
        tag is "script" or "style" or "xmp" or "iframe" or "noembed" or "noframes" or "plaintext";

    public static readonly SearchValues<char> TextEscapeChars = SearchValues.Create("&<>");
    public static readonly SearchValues<char> AttributeEscapeChars = SearchValues.Create("&<>\"");

    /// <summary>
    /// Fast SIMD-accelerated check for HTML special characters that need escaping.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe bool NeedsHtmlEscape(ReadOnlySpan<char> input)
    {
        if (Vector128.IsHardwareAccelerated && input.Length >= 16)
        {
            var amp = Vector128.Create((ushort)'&');
            var lt = Vector128.Create((ushort)'<');
            var gt = Vector128.Create((ushort)'>');

            int i = 0;
            fixed (char* ptr = input)
            {
                for (; i + Vector128<ushort>.Count <= input.Length; i += Vector128<ushort>.Count)
                {
                    var chunk = Vector128.Load((ushort*)(ptr + i));
                    var mask = Vector128.Equals(chunk, amp)
                        | Vector128.Equals(chunk, lt)
                        | Vector128.Equals(chunk, gt);
                    if (mask.ExtractMostSignificantBits() != 0) return true;
                }
            }

            // Check remaining characters
            for (; i < input.Length; i++)
            {
                char c = input[i];
                if (c == '&' || c == '<' || c == '>') return true;
            }
            return false;
        }

        return input.IndexOfAny(TextEscapeChars) >= 0;
    }

    /// <summary>
    /// Fast SIMD-accelerated check for attribute special characters that need escaping.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe bool NeedsAttributeEscape(ReadOnlySpan<char> input)
    {
        if (Vector128.IsHardwareAccelerated && input.Length >= 16)
        {
            var amp = Vector128.Create((ushort)'&');
            var lt = Vector128.Create((ushort)'<');
            var gt = Vector128.Create((ushort)'>');
            var quot = Vector128.Create((ushort)'"');

            int i = 0;
            fixed (char* ptr = input)
            {
                for (; i + Vector128<ushort>.Count <= input.Length; i += Vector128<ushort>.Count)
                {
                    var chunk = Vector128.Load((ushort*)(ptr + i));
                    var mask = Vector128.Equals(chunk, amp)
                        | Vector128.Equals(chunk, lt)
                        | Vector128.Equals(chunk, gt)
                        | Vector128.Equals(chunk, quot);
                    if (mask.ExtractMostSignificantBits() != 0) return true;
                }
            }

            for (; i < input.Length; i++)
            {
                char c = input[i];
                if (c == '&' || c == '<' || c == '>' || c == '"') return true;
            }
            return false;
        }

        return input.IndexOfAny(AttributeEscapeChars) >= 0;
    }
}