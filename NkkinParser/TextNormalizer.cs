using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace NkkinParser;

/// <summary>Collapses runs of whitespace in text.</summary>
public static unsafe class TextNormalizer
{
    /// <summary>True when <paramref name="input"/> is empty or made only of whitespace (<see cref="char.IsWhiteSpace(char)"/>), i.e. when <see cref="Normalize"/> would return an empty string.</summary>
    internal static bool IsWhiteSpaceOnly(ReadOnlySpan<char> input)
    {
        foreach (char c in input)
        {
            if ((uint)(c - '!') < 0x7F - '!') return false; // printable ASCII: the common case, decided at once
            if (!char.IsWhiteSpace(c)) return false;
        }
        return true;
    }

    /// <summary>
    /// <see cref="Normalize"/>, plus one space in front when <paramref name="lead"/> and one at the end
    /// when <paramref name="trail"/>, built as a single string. The input must hold non-whitespace.
    /// </summary>
    [SkipLocalsInit]
    // A string that is already collapsed (single plain spaces only) is its own result: with lead/trail
    // set from its first/last character, the output would be the same characters.
    internal static string NormalizeWithEdgeSpaces(string input, bool lead, bool trail)
        => NeedsCollapse(input) ? NormalizeWithEdgeSpaces(input.AsSpan(), lead, trail) : input;

    internal static string NormalizeWithEdgeSpaces(ReadOnlySpan<char> input, bool lead, bool trail)
    {
        if (!lead && !trail && !NeedsCollapse(input)) return input.ToString();

        char[]? rented = null;
        int capacity = input.Length + 2;
        Span<char> buffer = capacity <= 512 ? stackalloc char[512] : (rented = ArrayPool<char>.Shared.Rent(capacity));
        try
        {
            int pos = 0;
            if (lead) buffer[pos++] = ' ';
            pos += NormalizeIntoSpan(input, buffer.Slice(pos));
            if (trail) buffer[pos++] = ' ';
            return new string(buffer.Slice(0, pos));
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