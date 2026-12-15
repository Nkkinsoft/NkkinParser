using System.Buffers;
using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace NkkinParser;

/// <summary>
/// Decodes HTML character references (named, decimal and hex) in text and attribute values,
/// following the WHATWG "character reference state" rules.
/// </summary>
public static class HtmlEntityDecoder
{
    // Decoded text is never longer than the reference it replaces, so an input-sized buffer always fits.
    private const int StackBufferChars = 512;

    private static readonly FrozenDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> Names =
        HtmlEntityTable.Map.GetAlternateLookup<ReadOnlySpan<char>>();

    // Replacement for the C1 control range 0x80-0x9F, which numeric references map to windows-1252.
    private static readonly char[] C1 =
    {
        '€', '\u0081', '‚', 'ƒ', '„', '…', '†', '‡',
        'ˆ', '‰', 'Š', '‹', 'Œ', '\u008D', 'Ž', '\u008F',
        '\u0090', '‘', '’', '“', '”', '•', '–', '—',
        '˜', '™', 'š', '›', 'œ', '\u009D', 'ž', 'Ÿ',
    };

    /// <summary>Decodes all character references in <paramref name="input"/> as they appear in text, returning the input unchanged when it contains none.</summary>
    public static string Decode(ReadOnlySpan<char> input) => Decode(input, inAttribute: false);

    /// <summary>Decodes all character references in <paramref name="input"/>.</summary>
    /// <param name="input">The text to decode.</param>
    /// <param name="inAttribute">
    /// True for an attribute value: a named reference without a trailing semicolon is then left
    /// as-is when followed by <c>=</c> or an alphanumeric, so <c>?a=1&amp;copy=2</c> survives.
    /// </param>
    [SkipLocalsInit] // the buffer is only read where DecodeCore wrote it
    public static string Decode(ReadOnlySpan<char> input, bool inAttribute)
    {
        int firstAmp = input.IndexOf('&');
        if (firstAmp < 0) return input.ToString();

        char[]? rented = null;
        Span<char> buffer = input.Length <= StackBufferChars
            ? stackalloc char[StackBufferChars]
            : (rented = ArrayPool<char>.Shared.Rent(input.Length));
        try
        {
            int written = DecodeCore(input, buffer, inAttribute, firstAmp);
            return new string(buffer.Slice(0, written));
        }
        finally
        {
            if (rented != null) ArrayPool<char>.Shared.Return(rented);
        }
    }

    /// <summary>Decodes <paramref name="input"/> (text rules) into <paramref name="destination"/> and returns the number of chars written; the destination must be at least as long as the input.</summary>
    public static int DecodeIntoSpan(ReadOnlySpan<char> input, Span<char> destination)
    {
        if (destination.Length < input.Length)
            throw new ArgumentException("Destination must be at least as long as the input.", nameof(destination));
        return DecodeCore(input, destination, inAttribute: false, input.IndexOf('&'));
    }

    /// <summary>Decodes an attribute value (see <see cref="Decode(ReadOnlySpan{char}, bool)"/>).</summary>
    public static string DecodeIntoPooled(ReadOnlySpan<char> input) => Decode(input, inAttribute: true);

    private static int DecodeCore(ReadOnlySpan<char> input, Span<char> dest, bool inAttribute, int firstAmp)
    {
        if (firstAmp < 0)
        {
            input.CopyTo(dest);
            return input.Length;
        }

        int w = 0, r = 0, amp = firstAmp;
        while (true)
        {
            input.Slice(r, amp - r).CopyTo(dest.Slice(w));
            w += amp - r;
            r = amp;

            int consumed = TryDecodeReference(input.Slice(r), inAttribute, dest.Slice(w), out int produced);
            if (consumed == 0)
            {
                dest[w++] = '&';
                r++;
            }
            else
            {
                w += produced;
                r += consumed;
            }

            int rel = input.Slice(r).IndexOf('&');
            if (rel < 0)
            {
                input.Slice(r).CopyTo(dest.Slice(w));
                return w + input.Length - r;
            }
            amp = r + rel;
        }
    }

    // `s` starts at an ampersand. Returns the number of input chars consumed (0 = not a reference).
    private static int TryDecodeReference(ReadOnlySpan<char> s, bool inAttribute, Span<char> dest, out int produced)
    {
        produced = 0;
        if (s.Length < 2) return 0;
        return s[1] == '#' ? TryDecodeNumeric(s, dest, out produced) : TryDecodeNamed(s, inAttribute, dest, out produced);
    }

    private static int TryDecodeNumeric(ReadOnlySpan<char> s, Span<char> dest, out int produced)
    {
        produced = 0;
        int i = 2;
        bool hex = i < s.Length && (s[i] == 'x' || s[i] == 'X');
        if (hex) i++;

        int digitsStart = i;
        uint value = 0;
        bool overflow = false;
        for (; i < s.Length; i++)
        {
            int d = HexValue(s[i]);
            if (d < 0 || (!hex && d > 9)) break;
            if (!overflow)
            {
                value = value * (hex ? 16u : 10u) + (uint)d;
                if (value > 0x10FFFF) overflow = true;
            }
        }
        if (i == digitsStart) return 0;
        if (i < s.Length && s[i] == ';') i++;

        if (overflow || value == 0 || (value >= 0xD800 && value <= 0xDFFF)) value = 0xFFFD;
        else if (value >= 0x80 && value <= 0x9F) value = C1[value - 0x80];

        if (value > 0xFFFF)
        {
            uint v = value - 0x10000;
            dest[0] = (char)(0xD800 + (v >> 10));
            dest[1] = (char)(0xDC00 + (v & 0x3FF));
            produced = 2;
        }
        else
        {
            dest[0] = (char)value;
            produced = 1;
        }
        return i;
    }

    private static int TryDecodeNamed(ReadOnlySpan<char> s, bool inAttribute, Span<char> dest, out int produced)
    {
        produced = 0;
        int limit = Math.Min(s.Length, HtmlEntityTable.MaxNameLength + 1);
        int i = 1;
        while (i < limit && char.IsAsciiLetterOrDigit(s[i])) i++;
        if (i == 1) return 0;

        // Exact match including the semicolon always wins.
        if (i < s.Length && s[i] == ';' && Names.TryGetValue(s.Slice(1, i), out var withSemi))
        {
            withSemi.CopyTo(dest);
            produced = withSemi.Length;
            return i + 1;
        }

        // Otherwise the longest legacy name (valid without a semicolon) that prefixes the run.
        for (int len = Math.Min(i - 1, HtmlEntityTable.MaxLegacyNameLength); len >= 2; len--)
        {
            if (!Names.TryGetValue(s.Slice(1, len), out var legacy)) continue;
            int end = 1 + len;
            if (inAttribute && end < s.Length && (s[end] == '=' || char.IsAsciiLetterOrDigit(s[end]))) return 0;
            legacy.CopyTo(dest);
            produced = legacy.Length;
            return end;
        }
        return 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int HexValue(char c) =>
        c >= '0' && c <= '9' ? c - '0' :
        c >= 'a' && c <= 'f' ? c - 'a' + 10 :
        c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;

    /// <summary>
    /// Fast path for decoding when the input is known to contain no entities.
    /// Uses SIMD to quickly scan for '&amp;' characters.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe bool ContainsEntity(ReadOnlySpan<char> input)
    {
        if (Vector128.IsHardwareAccelerated && input.Length >= 16)
        {
            var amp = Vector128.Create((ushort)'&');
            int i = 0;
            for (; i + Vector128<ushort>.Count <= input.Length; i += Vector128<ushort>.Count)
            {
                var chunk = Vector128.Load((ushort*)Unsafe.AsPointer(in input[i]));
                var mask = Vector128.Equals(chunk, amp).ExtractMostSignificantBits();
                if (mask != 0) return true;
            }
        }
        return input.IndexOf('&') >= 0;
    }
}