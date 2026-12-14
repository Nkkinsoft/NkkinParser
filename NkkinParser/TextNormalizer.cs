using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace NkkinParser;

/// <summary>Collapses runs of whitespace in text.</summary>
public static unsafe class TextNormalizer
{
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

        // Check if we need to collapse whitespace
        bool needsCollapse = false;
        for (int idx = 0; idx < sliced.Length; idx++)
        {
            if (char.IsWhiteSpace(sliced[idx]))
            {
                if (idx + 1 < sliced.Length && char.IsWhiteSpace(sliced[idx + 1]))
                {
                    needsCollapse = true;
                    break;
                }
                if (sliced[idx] != ' ') // Tabs, newlines, etc.
                {
                    needsCollapse = true;
                    break;
                }
            }
        }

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
    private static string CollapseWhitespaceSimd(ReadOnlySpan<char> input)
    {
        char[]? rented = null;
        Span<char> buffer = input.Length <= 4096 ? stackalloc char[4096] : (rented = ArrayPool<char>.Shared.Rent(input.Length));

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

        // Fast path: no collapse needed
        bool needsCollapse = false;
        for (int idx = 0; idx < sliced.Length; idx++)
        {
            if (char.IsWhiteSpace(sliced[idx]))
            {
                if (idx + 1 < sliced.Length && char.IsWhiteSpace(sliced[idx + 1]))
                {
                    needsCollapse = true;
                    break;
                }
                if (sliced[idx] != ' ')
                {
                    needsCollapse = true;
                    break;
                }
            }
        }

        if (!needsCollapse)
        {
            sliced.CopyTo(destination);
            return sliced.Length;
        }

        // Collapse needed
        int destIdx = 0;
        int i = 0;
        int length = sliced.Length;

        fixed (char* srcPtr = sliced)
        fixed (char* dstPtr = destination)
        {
            while (i < length)
            {
                int runStart = i;
                int stop = FindNextWhitespaceOrNonAscii(sliced, i);

                if (stop > runStart)
                {
                    if (Vector128.IsHardwareAccelerated && stop - runStart >= 16)
                    {
                        // Use vectorized copy for large runs
                        int copyLen = stop - runStart;
                        int vecCount = copyLen & ~15;
                        for (int v = 0; v < vecCount; v += 16)
                        {
                            var chunk = Vector128.Load((ushort*)(srcPtr + runStart + v));
                            chunk.Store((ushort*)(dstPtr + destIdx + v));
                        }
                        // Copy remainder
                        for (int r = runStart + vecCount; r < stop; r++)
                        {
                            dstPtr[destIdx++] = srcPtr[r];
                        }
                    }
                    else
                    {
                        sliced.Slice(runStart, stop - runStart).CopyTo(destination.Slice(destIdx));
                        destIdx += stop - runStart;
                    }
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
        }

        return destIdx;
    }
}