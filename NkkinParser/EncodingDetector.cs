using System.Collections.Frozen;
using System.Text;

namespace NkkinParser;

/// <summary>Sniffs a document's character encoding from a BOM or an early <c>&lt;meta charset&gt;</c> tag.</summary>
public static class EncodingDetector
{
    // Fast path for the labels seen in practice. Per the WHATWG Encoding Standard, the
    // "ascii"/"latin1"/"iso-8859-1" family are labels of windows-1252 (a superset that
    // differs from strict Latin-1 in 0x80-0x9F), so they are resolved through the code-page
    // provider below instead of Encoding.Latin1/ASCII. Everything else falls through to
    // Encoding.GetEncoding and then to CodePagesEncodingProvider, which ships in the shared
    // framework (no extra package dependency) and covers windows-125x, iso-8859-x, etc.
    private static readonly FrozenDictionary<string, Encoding> CommonCharsets =
        new Dictionary<string, Encoding>(StringComparer.OrdinalIgnoreCase)
        {
            ["utf-8"] = Encoding.UTF8,
            ["utf8"] = Encoding.UTF8,
            ["utf-16"] = Encoding.Unicode,
            ["utf-16le"] = Encoding.Unicode,
            ["ucs-2"] = Encoding.Unicode,
            ["unicode"] = Encoding.Unicode,
            ["utf-16be"] = Encoding.BigEndianUnicode,
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> Windows1252Labels =
        new[] { "us-ascii", "ascii", "iso-8859-1", "iso8859-1", "latin1", "latin-1", "l1", "cp1252", "x-cp1252" }
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Resolves an encoding label (as found in a <c>Content-Type</c> header or <c>&lt;meta charset&gt;</c>)
    /// the way browsers do, or returns <see langword="null"/> for an unknown label.
    /// </summary>
    public static Encoding? GetEncoding(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        return ResolveCharset(label.Trim().Trim('"', '\''));
    }

    private static Encoding? ResolveCharset(string name)
    {
        // WHATWG: x-user-defined is not a real code page; treat it as windows-1252 (its ASCII half matches).
        if (name.Equals("x-user-defined", StringComparison.OrdinalIgnoreCase)) name = "windows-1252";
        if (CommonCharsets.TryGetValue(name, out var known)) return known;
        if (Windows1252Labels.Contains(name)) name = "windows-1252";
        try { return CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name); }
        catch (ArgumentException) { return null; } // unknown label: keep sniffing / fall back to UTF-8
    }

    private static readonly byte[] MetaTagLower = "<meta"u8.ToArray();

    /// <summary>Returns the detected encoding, defaulting to UTF-8.</summary>
    public static Encoding Detect(ReadOnlySpan<byte> bytes) => Detect(bytes, transportEncoding: null);

    /// <summary>
    /// Returns the encoding to decode <paramref name="bytes"/> with, in the WHATWG order of priority:
    /// a byte-order mark, then <paramref name="transportEncoding"/> (the charset of an HTTP
    /// <c>Content-Type</c> header), then an early <c>&lt;meta charset&gt;</c>, then UTF-8.
    /// </summary>
    public static Encoding Detect(ReadOnlySpan<byte> bytes, Encoding? transportEncoding)
    {
        // 1. Check for BOM
        if (bytes.Length >= 4)
        {
            if (bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF) return Encoding.GetEncoding("utf-32BE");
            if (bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00) return Encoding.UTF32;
        }
        if (bytes.Length >= 3)
        {
            if (bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8;
        }
        if (bytes.Length >= 2)
        {
            if (bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode;
            if (bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode;
        }

        if (transportEncoding is not null) return transportEncoding;

        // 2. Sniff meta tags in the first 1024 bytes, scanning the raw bytes directly instead
        // of decoding the whole window to a string up front - only the (small) matched tag
        // gets decoded, and only if a <meta> tag is actually present. Skip HTML comments so
        // commented-out <meta> tags cannot override encoding detection.
        int limit = Math.Min(bytes.Length, 1024);
        var snippet = bytes.Slice(0, limit);

        int pos = 0;
        while (pos < snippet.Length)
        {
            int lt = snippet.Slice(pos).IndexOf((byte)'<');
            if (lt < 0) break;
            pos += lt;

            // Skip HTML comments: <!-- ... -->
            if (pos + 4 <= snippet.Length &&
                snippet[pos + 1] == (byte)'!' &&
                snippet[pos + 2] == (byte)'-' &&
                snippet[pos + 3] == (byte)'-')
            {
                int commentEnd = snippet.Slice(pos + 2).IndexOf("-->"u8);
                if (commentEnd < 0) break;
                pos = pos + 2 + commentEnd + 3;
                continue;
            }

            if (pos + MetaTagLower.Length < snippet.Length &&
                StartsWithAsciiCaseInsensitive(snippet.Slice(pos), MetaTagLower) &&
                IsMetaTagBoundary(snippet[pos + MetaTagLower.Length]))
            {
                int closeOffset = SkipTag(snippet, pos + 1);
                if (closeOffset < 0) break;
                var tagBytes = snippet.Slice(pos, closeOffset - pos + 1);
                var charsetName = GetMetaCharset(tagBytes);
                if (charsetName is not null)
                {
                    var resolved = ResolveCharset(charsetName);
                    // WHATWG: a <meta> that claims UTF-16/32 is wrong by construction (the
                    // bytes it was read from were ASCII-compatible), so it means UTF-8.
                    if (resolved is UnicodeEncoding or UTF32Encoding) return Encoding.UTF8;
                    if (resolved is not null) return resolved;
                }

                pos = closeOffset + 1;
                continue;
            }

            // Any other tag is skipped with its attributes, as the standard's prescan does, so a
            // "<meta" inside an attribute value (<div title="<meta charset=x>">) is not taken for one.
            // "<!...>", "</...>" and "<?...>" that are not tags end at the next '>'.
            int nameStart = pos + 1 < snippet.Length && snippet[pos + 1] == (byte)'/' ? pos + 2 : pos + 1;
            if (nameStart < snippet.Length && IsAsciiLetter(snippet[nameStart]))
            {
                int end = SkipTag(snippet, nameStart);
                if (end < 0) break;
                pos = end + 1;
                continue;
            }
            if (pos + 1 < snippet.Length && snippet[pos + 1] is (byte)'!' or (byte)'/' or (byte)'?')
            {
                int gt = snippet.Slice(pos + 1).IndexOf((byte)'>');
                if (gt < 0) break;
                pos = pos + 1 + gt + 1;
                continue;
            }

            pos++;
        }

        return Encoding.UTF8;
    }

    private static bool IsAsciiLetter(byte value) => (uint)((value | 0x20) - 'a') <= 'z' - 'a';

    private static bool IsSpace(byte value) =>
        value is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or (byte)'\f';

    // From the first letter of a tag name, returns the offset of the '>' that ends the tag, reading
    // attributes as the prescan's "get an attribute" does (a quote opens a value only after '='), or -1.
    private static int SkipTag(ReadOnlySpan<byte> bytes, int i)
    {
        while (i < bytes.Length && !IsSpace(bytes[i]) && bytes[i] is not ((byte)'>' or (byte)'/')) i++;
        while (i < bytes.Length)
        {
            byte b = bytes[i];
            if (b == (byte)'>') return i;
            if (IsSpace(b) || b == (byte)'/') { i++; continue; }

            // Attribute name: a leading '=' belongs to it.
            i++;
            while (i < bytes.Length && !IsSpace(bytes[i]) && bytes[i] is not ((byte)'>' or (byte)'/' or (byte)'=')) i++;
            while (i < bytes.Length && IsSpace(bytes[i])) i++;
            if (i >= bytes.Length || bytes[i] != (byte)'=') continue;
            i++;
            while (i < bytes.Length && IsSpace(bytes[i])) i++;
            if (i >= bytes.Length) return -1;
            if (bytes[i] is (byte)'"' or (byte)'\'')
            {
                int close = bytes.Slice(i + 1).IndexOf(bytes[i]);
                if (close < 0) return -1;
                i += close + 2;
            }
            else
            {
                while (i < bytes.Length && !IsSpace(bytes[i]) && bytes[i] != (byte)'>') i++;
            }
        }
        return -1;
    }

    private static bool IsMetaTagBoundary(byte value) =>
        value is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or (byte)'\f' or (byte)'/' or (byte)'>';

    private static string? GetMetaCharset(ReadOnlySpan<byte> tagBytes)
    {
        var tag = Encoding.ASCII.GetString(tagBytes);
        ReadOnlySpan<char> span = tag.AsSpan();
        int i = "<meta".Length;
        string? charset = null;
        string? httpEquiv = null;
        string? content = null;

        while (i < span.Length)
        {
            while (i < span.Length && (char.IsWhiteSpace(span[i]) || span[i] == '/')) i++;
            if (i >= span.Length || span[i] == '>') break;

            int nameStart = i;
            while (i < span.Length && !char.IsWhiteSpace(span[i]) && span[i] is not ('=' or '/' or '>')) i++;
            if (i == nameStart)
            {
                i++;
                continue;
            }

            var name = span.Slice(nameStart, i - nameStart);
            while (i < span.Length && char.IsWhiteSpace(span[i])) i++;

            ReadOnlySpan<char> value = default;
            if (i < span.Length && span[i] == '=')
            {
                i++;
                while (i < span.Length && char.IsWhiteSpace(span[i])) i++;
                if (i < span.Length && span[i] is '"' or '\'')
                {
                    char quote = span[i++];
                    int valueStart = i;
                    while (i < span.Length && span[i] != quote) i++;
                    value = span.Slice(valueStart, i - valueStart);
                    if (i < span.Length) i++;
                }
                else
                {
                    int valueStart = i;
                    while (i < span.Length && !char.IsWhiteSpace(span[i]) && span[i] != '>') i++;
                    value = span.Slice(valueStart, i - valueStart);
                }
            }

            if (name.Equals("charset", StringComparison.OrdinalIgnoreCase) && charset is null)
                charset = value.ToString();
            else if (name.Equals("http-equiv", StringComparison.OrdinalIgnoreCase) && httpEquiv is null)
                httpEquiv = value.ToString();
            else if (name.Equals("content", StringComparison.OrdinalIgnoreCase) && content is null)
                content = value.ToString();
        }

        if (charset is not null) return charset;
        if (!string.Equals(httpEquiv?.Trim(), "content-type", StringComparison.OrdinalIgnoreCase) || content is null)
            return null;

        return ExtractCharsetFromContent(content.AsSpan());
    }

    // WHATWG "algorithm for extracting a character encoding from a meta element".
    internal static string? ExtractCharsetFromContent(ReadOnlySpan<char> content)
    {
        int i = 0;
        while (i < content.Length)
        {
            int found = content.Slice(i).IndexOf("charset", StringComparison.OrdinalIgnoreCase);
            if (found < 0) return null;
            int pos = i + found + "charset".Length;
            while (pos < content.Length && HtmlUtils.IsHtmlSpace(content[pos])) pos++;
            if (pos >= content.Length || content[pos] != '=')
            {
                i = i + found + "charset".Length;
                continue;
            }
            pos++;
            while (pos < content.Length && HtmlUtils.IsHtmlSpace(content[pos])) pos++;
            if (pos >= content.Length) return null;

            if (content[pos] is '"' or '\'')
            {
                char quote = content[pos++];
                int close = content.Slice(pos).IndexOf(quote);
                if (close < 0) return null;
                var quoted = content.Slice(pos, close).Trim();
                return quoted.IsEmpty ? null : quoted.ToString();
            }

            int end = pos;
            while (end < content.Length && content[end] != ';' && !HtmlUtils.IsHtmlSpace(content[end])) end++;
            var unquoted = content.Slice(pos, end - pos);
            return unquoted.IsEmpty ? null : unquoted.ToString();
        }
        return null;
    }

    // Case-insensitive ASCII prefix check over raw bytes (prefixLower must already be lowercase).
    private static bool StartsWithAsciiCaseInsensitive(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> prefixLower)
    {
        if (haystack.Length < prefixLower.Length) return false;
        for (int i = 0; i < prefixLower.Length; i++)
        {
            byte h = haystack[i];
            if (h is >= (byte)'A' and <= (byte)'Z') h = (byte)(h + 32);
            if (h != prefixLower[i]) return false;
        }
        return true;
    }
}
