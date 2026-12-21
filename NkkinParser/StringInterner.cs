using System.Runtime.CompilerServices;

namespace NkkinParser;

/// <summary>
/// A string interner optimized for HTML tag/attribute names: an open-addressed, FNV-1a hashed
/// table that grows as needed, so a document with an unbounded number of distinct names can
/// never fill it up. Interned strings are ordinary managed strings that live as long as the
/// table (i.e. the parser) does.
/// </summary>
public sealed class StringInterner
{
    private const int MaxStackName = 128;

    private Entry[] _entries = [];
    private int _mask;
    private int _count;

    private struct Entry
    {
        public string? Value;
        public int Hash;
    }

    /// <summary>Creates an interner.</summary>
    /// <param name="arena">Retained for API compatibility; interned strings are managed and do not use the arena.</param>
    /// <param name="capacity">Initial number of slots (rounded up to a power of two). The table grows automatically.</param>
    public StringInterner(ArenaAllocator arena, int capacity = 256)
    {
        _ = arena;
        const int MaxCapacity = 1 << 30;
        if (capacity > MaxCapacity)
            throw new ArgumentOutOfRangeException(nameof(capacity), $"Capacity cannot exceed {MaxCapacity}.");
        int size = 16;
        while (size < capacity) size <<= 1;
        _entries = new Entry[size];
        _mask = size - 1;
    }

    /// <summary>Returns the canonical instance of <paramref name="span"/>, adding it on first sight.</summary>
    public string Intern(ReadOnlySpan<char> span)
    {
        if (span.IsEmpty) return string.Empty;
        return Lookup(span, Hash(span));
    }

    /// <summary>
    /// Like <see cref="Intern"/> but folds ASCII upper-case letters first, as HTML requires for
    /// tag and attribute names. Non-ASCII characters are left untouched.
    /// </summary>
    public string InternLowercase(ReadOnlySpan<char> span)
    {
        if (span.IsEmpty) return string.Empty;
        if (span.IndexOfAnyInRange('A', 'Z') < 0) return Intern(span);

        Span<char> buffer = span.Length <= MaxStackName ? stackalloc char[MaxStackName] : new char[span.Length];
        buffer = buffer.Slice(0, span.Length);
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            buffer[i] = (uint)(c - 'A') <= 'Z' - 'A' ? (char)(c | 0x20) : c;
        }
        return Intern(buffer);
    }

    private string Lookup(ReadOnlySpan<char> span, int hash)
    {
        var entries = _entries;
        int index = hash & _mask;

        while (true)
        {
            ref var entry = ref entries[index];
            if (entry.Value is null)
            {
                string s = new string(span);
                entry.Value = s;
                entry.Hash = hash;
                if (++_count > (entries.Length >> 1)) Grow();
                return s;
            }

            if (entry.Hash == hash && span.SequenceEqual(entry.Value))
                return entry.Value;

            index = (index + 1) & _mask;
        }
    }

    private void Grow()
    {
        var old = _entries;
        var entries = new Entry[old.Length << 1];
        int mask = entries.Length - 1;

        foreach (var e in old)
        {
            if (e.Value is null) continue;
            int i = e.Hash & mask;
            while (entries[i].Value is not null) i = (i + 1) & mask;
            entries[i] = e;
        }

        _entries = entries;
        _mask = mask;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Hash(ReadOnlySpan<char> span)
    {
        // FNV-1a
        uint hash = 2166136261;
        foreach (char c in span)
            hash = (hash ^ c) * 16777619;
        return (int)hash;
    }

    /// <summary>Gets the current number of interned strings.</summary>
    public int Count => _count;

    /// <summary>Clears all interned strings.</summary>
    public void Clear()
    {
        Array.Clear(_entries, 0, _entries.Length);
        _count = 0;
    }
}