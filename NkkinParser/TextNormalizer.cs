using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace NkkinParser;

/// <summary>Collapses runs of whitespace in text.</summary>
public static unsafe class TextNormalizer
{
    // HTML's ASCII whitespace: space, tab, LF, FF and CR. Text in a document collapses only these, as
    // browsers do: U+00A0 (&nbsp;) and the other Unicode spaces are ordinary characters and are kept.
    internal static readonly SearchValues<char> HtmlWhitespace = SearchValues.Create(" \t\n\f\r");

    /// <summary>True when <paramref name="input"/> is empty or holds only HTML whitespace (space, tab, LF, FF, CR).</summary>
    internal static bool IsHtmlWhitespaceOnly(ReadOnlySpan<char> input) => input.IndexOfAnyExcept(HtmlWhitespace) < 0;

    // The HTML whitespace characters other than the plain space: each one always changes when collapsed.
    private static readonly SearchValues<char> HtmlWhitespaceExceptSpace = SearchValues.Create("\t\n\f\r");

    /// <summary>
    /// True when <paramref name="input"/> needs no collapsing: its only HTML whitespace is single plain
    /// spaces. Edges are not trimmed, so a single leading or trailing space counts as collapsed.
    /// </summary>
    internal static bool IsCollapsedHtml(ReadOnlySpan<char> input) =>
        input.IndexOfAny(HtmlWhitespaceExceptSpace) < 0 && input.IndexOf("  ", StringComparison.Ordinal) < 0;

    /// <summary>
    /// Copies <paramref name="input"/> into <paramref name="destination"/> with every run of HTML whitespace
    /// turned into one space (edges are collapsed, not trimmed) and returns the length written.
    /// <paramref name="destination"/> may be the same memory as <paramref name="input"/>: the write position
    /// never passes the read position.
    /// </summary>
    internal static int CollapseHtmlWhitespace(ReadOnlySpan<char> input, Span<char> destination)
    {
        // Prose is mostly single spaces, which stay as they are. So instead of stopping at every space,
        // jump between the places that change: a tab, newline, form feed or carriage return, or two
        // spaces in a row. Everything between them is copied in one block.
        int w = 0, i = 0;
        int nextControl = -1, nextDouble = -1; // absolute positions, recomputed once passed (-1: unknown)
        while (i < input.Length)
        {
            if (nextControl != int.MaxValue && nextControl < i)
            {
                int k = input.Slice(i).IndexOfAny(HtmlWhitespaceExceptSpace);
                nextControl = k < 0 ? int.MaxValue : i + k;
            }
            if (nextDouble != int.MaxValue && nextDouble < i)
            {
                int k = input.Slice(i).IndexOf("  ", StringComparison.Ordinal);
                nextDouble = k < 0 ? int.MaxValue : i + k;
            }
            int stop = Math.Min(nextControl, nextDouble);
            if (stop == int.MaxValue)
            {
                input.Slice(i).CopyTo(destination.Slice(w));
                return w + input.Length - i;
            }
            if (stop > i)
            {
                input.Slice(i, stop - i).CopyTo(destination.Slice(w));
                w += stop - i;
            }
            // One space for the whole run, unless the run began with a single space already copied.
            if (w == 0 || destination[w - 1] != ' ' || stop == 0 || input[stop - 1] != ' ') destination[w++] = ' ';
            int run = input.Slice(stop).IndexOfAnyExcept(HtmlWhitespace);
            if (run < 0) return w;
            i = stop + run;
        }
        return w;
    }

    /// <summary>Trims HTML whitespace from both ends and collapses each inner run to one space (U+00A0 is kept).</summary>
    [SkipLocalsInit]
    internal static string NormalizeHtml(ReadOnlySpan<char> input)
    {
        int start = input.IndexOfAnyExcept(HtmlWhitespace);
        if (start < 0) return string.Empty;
        int end = input.LastIndexOfAnyExcept(HtmlWhitespace);
        var trimmed = input.Slice(start, end - start + 1);
        if (IsCollapsedHtml(trimmed)) return trimmed.ToString();

        char[]? rented = null;
        Span<char> buffer = trimmed.Length <= 512 ? stackalloc char[512] : (rented = ArrayPool<char>.Shared.Rent(trimmed.Length));
        try
        {
            return new string(buffer.Slice(0, CollapseHtmlWhitespace(trimmed, buffer)));
        }
        finally
        {
            if (rented != null) ArrayPool<char>.Shared.Return(rented);
        }
    }

    // True when collapsing would change an already-trimmed span: two whitespace characters in a row,
    // or any whitespace other than a plain space.
    private static bool NeedsCollapse(ReadOnlySpan<char> sliced)
    {
        for (int idx = 0; idx < sliced.Length; idx++)
        {
            char c = sliced[idx];
            if ((uint)(c - '!') < 0x7F - '!') continue;
            if (char.IsWhiteSpace(c))
            {
                if (c != ' ') return true;
                if (idx + 1 < sliced.Length && char.IsWhiteSpace(sliced[idx + 1])) return true;
            }
        }
        return false;
    }

    /// <summary>Trims <paramref name="input"/> and collapses each whitespace run to a single space.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string Normalize(ReadOnlySpan<char> input)
    {
        if (input.IsEmpty) return string.Empty;

        // Skip leading whitespace
        int start = 0;
        while (start < input.Length && char.IsWhiteSpace(input[start])) start++;
        if (start == input.Length) return string.Empty;

        // Skip trailing whitespace
        int end = input.Length - 1;
        while (end > start && char.IsWhiteSpace(input[end])) end--;
        var sliced = input.Slice(start, end - start + 1);

        bool needsCollapse = NeedsCollapse(sliced);

        if (!needsCollapse) return sliced.ToString();

        // SIMD accelerated collapse
        return CollapseWhitespaceSimd(sliced);
    }

    // Alternates between a vectorized bulk-copy of each non-whitespace run and a scalar
    // collapse of each whitespace run. The previous version fell back to a purely scalar
    // per-character loop for the *entire remainder* of the string the moment it saw a single
    // whitespace character in a 16-char chunk - which is nearly every real HTML text node -
    // so the SIMD path contributed almost nothing in practice. This version keeps vectorizing
    // after each whitespace run instead of giving up.
    // SkipLocalsInit: the buffer is only read where it was written. Zeroing an 8 KB stack buffer for
    // every text node used to cost more than the collapse itself.
    [SkipLocalsInit]
    private static string CollapseWhitespaceSimd(ReadOnlySpan<char> input)
    {
        char[]? rented = null;
        Span<char> buffer = input.Length <= 1024 ? stackalloc char[1024] : (rented = ArrayPool<char>.Shared.Rent(input.Length));

        try
        {
            int destIdx = 0;
            int i = 0;
            int length = input.Length;

            while (i < length)
            {
                int runStart = i;
                int stop = FindNextWhitespaceOrNonAscii(input, i);

                if (stop > runStart)
                {
                    input.Slice(runStart, stop - runStart).CopyTo(buffer.Slice(destIdx));
                    destIdx += stop - runStart;
                }

                i = stop;
                if (i >= length) break;

                if (char.IsWhiteSpace(input[i]))
                {
                    buffer[destIdx++] = ' ';
                    i++;
                    while (i < length && char.IsWhiteSpace(input[i])) i++;
                }
                else
                {
                    // Non-ASCII, non-whitespace character (rare here - entities are already
                    // decoded by the time text reaches Normalize). Copy verbatim and resume
                    // vectorized scanning from the next position.
                    buffer[destIdx++] = input[i];
                    i++;
                }
            }

            return new string(buffer.Slice(0, destIdx));
        }
        finally
        {
            if (rented != null) ArrayPool<char>.Shared.Return(rented);
        }
    }

    // Scans forward from `start`, returning the index of the next character that is either
    // ASCII whitespace or non-ASCII (>= 0x80). Non-ASCII is treated conservatively as "needs
    // scalar handling" because several Unicode code points above 0x7F are also whitespace
    // (e.g. U+00A0, U+2028) and a cheap ASCII-only vector mask can't rule that out. Everything
    // before the returned index is guaranteed non-whitespace ASCII and safe to bulk-copy as-is.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int FindNextWhitespaceOrNonAscii(ReadOnlySpan<char> input, int start)
    {
        int length = input.Length;
        int i = start;

        fixed (char* ptr = input)
        {
            if (Vector256.IsHardwareAccelerated)
            {
                var vSpace = Vector256.Create((ushort)' ');
                var vTab = Vector256.Create((ushort)'\t');
                var vCr = Vector256.Create((ushort)'\r');
                var vLf = Vector256.Create((ushort)'\n');
                var vVTab = Vector256.Create((ushort)'\v');
                var vFf = Vector256.Create((ushort)'\f');
                var vNonAscii = Vector256.Create((ushort)0x80);

                while (i + Vector256<ushort>.Count <= length)
                {
                    var chunk = Vector256.Load((ushort*)(ptr + i));
                    var stopMask = Vector256.Equals(chunk, vSpace) | Vector256.Equals(chunk, vTab) |
                                   Vector256.Equals(chunk, vCr) | Vector256.Equals(chunk, vLf) |
                                   Vector256.Equals(chunk, vVTab) | Vector256.Equals(chunk, vFf) |
                                   Vector256.GreaterThanOrEqual(chunk, vNonAscii);

                    var bits = stopMask.ExtractMostSignificantBits();
                    if (bits != 0) return i + BitOperations.TrailingZeroCount(bits);

                    i += Vector256<ushort>.Count;
                }
            }
            else if (Vector128.IsHardwareAccelerated)
            {
                var vSpace = Vector128.Create((ushort)' ');
                var vTab = Vector128.Create((ushort)'\t');
                var vCr = Vector128.Create((ushort)'\r');
                var vLf = Vector128.Create((ushort)'\n');
                var vVTab = Vector128.Create((ushort)'\v');
                var vFf = Vector128.Create((ushort)'\f');
                var vNonAscii = Vector128.Create((ushort)0x80);

                while (i + Vector128<ushort>.Count <= length)
                {
                    var chunk = Vector128.Load((ushort*)(ptr + i));
                    var stopMask = Vector128.Equals(chunk, vSpace) | Vector128.Equals(chunk, vTab) |
                                   Vector128.Equals(chunk, vCr) | Vector128.Equals(chunk, vLf) |
                                   Vector128.Equals(chunk, vVTab) | Vector128.Equals(chunk, vFf) |
                                   Vector128.GreaterThanOrEqual(chunk, vNonAscii);

                    var bits = stopMask.ExtractMostSignificantBits();
                    if (bits != 0) return i + BitOperations.TrailingZeroCount(bits);

                    i += Vector128<ushort>.Count;
                }
            }

            while (i < length)
            {
                char c = ptr[i];
                if (c >= 0x80 || c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\v' || c == '\f') break;
                i++;
            }
        }

        return i;
    }

    /// <summary>
    /// Normalizes whitespace using SIMD for bulk operations where possible.
    /// This version is optimized for the common case of mixed ASCII text with occasional whitespace.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int NormalizeIntoSpan(ReadOnlySpan<char> input, Span<char> destination)
    {
        if (destination.Length < input.Length)
            throw new ArgumentException("Destination must be at least as long as the input.", nameof(destination));

        if (input.IsEmpty) return 0;

        // Skip leading whitespace
        int start = 0;
        while (start < input.Length && char.IsWhiteSpace(input[start])) start++;
        if (start == input.Length) return 0;

        // Skip trailing whitespace
        int end = input.Length - 1;
        while (end > start && char.IsWhiteSpace(input[end])) end--;
        var sliced = input.Slice(start, end - start + 1);

        bool needsCollapse = NeedsCollapse(sliced);

        if (!needsCollapse)
        {
            sliced.CopyTo(destination);
            return sliced.Length;
        }

        // Collapse needed: copy each run of plain ASCII in one go (Span.CopyTo is vectorized) and
        // turn each whitespace run into one space. (The previous hand-vectorized copy forgot to advance
        // the destination after its vector loop, so runs of 16+ characters came out corrupted.)
        int destIdx = 0;
        int i = 0;
        int length = sliced.Length;

        while (i < length)
        {
            int runStart = i;
            int stop = FindNextWhitespaceOrNonAscii(sliced, i);

            if (stop > runStart)
            {
                sliced.Slice(runStart, stop - runStart).CopyTo(destination.Slice(destIdx));
                destIdx += stop - runStart;
            }

            i = stop;
            if (i >= length) break;

            if (char.IsWhiteSpace(sliced[i]))
            {
                destination[destIdx++] = ' ';
                i++;
                while (i < length && char.IsWhiteSpace(sliced[i])) i++;
            }
            else
            {
                destination[destIdx++] = sliced[i];
                i++;
            }
        }

        return destIdx;
    }
}