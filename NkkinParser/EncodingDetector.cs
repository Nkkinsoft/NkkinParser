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
                int afterName = pos + MetaTagLower.Length;
                int closeOffset = FindMetaTagEnd(snippet, afterName);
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

            pos++;
        }

        return Encoding.UTF8;
    }

    private static bool IsMetaTagBoundary(byte value) =>
        value is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or (byte)'\f' or (byte)'/' or (byte)'>';

    private static int FindMetaTagEnd(ReadOnlySpan<byte> bytes, int start)
    {
        byte quote = 0;
        for (int i = start; i < bytes.Length; i++)
        {
            byte value = bytes[i];
            if (quote != 0)
            {
                if (value == quote) quote = 0;
            }
            else if (value is (byte)'\'' or (byte)'"')
            {
                quote = value;
            }
            else if (value == (byte)'>')
            {
                return i;
            }
        }
        return -1;
    }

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

        ReadOnlySpan<char> parameters = content.AsSpan();
        int start = 0;
        while (start <= parameters.Length)
        {
            int separator = parameters.Slice(start).IndexOf(';');
            var part = (separator < 0 ? parameters.Slice(start) : parameters.Slice(start, separator)).Trim();
            int equals = part.IndexOf('=');
            if (equals >= 0 && part[..equals].Trim().Equals("charset", StringComparison.OrdinalIgnoreCase))
            {
                var value = part[(equals + 1)..].Trim();
                if (value.Length >= 2 && value[0] is '"' or '\'' && value[^1] == value[0])
                    value = value[1..^1];
                return value.ToString();
            }
            if (separator < 0) break;
            start += separator + 1;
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
