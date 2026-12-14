using System.Collections.Concurrent;

namespace NkkinParser.Selectors;

/// <summary>
/// Thread-safe, bounded cache of compiled selectors. Hits are lock-free; eviction uses a
/// second-chance (CLOCK) policy that approximates LRU: entries hit since they were last
/// considered survive one more round.
/// </summary>
public sealed class SelectorCache
{
    private sealed class Entry(CompiledSelector selector)
    {
        public readonly CompiledSelector Selector = selector;
        public int Referenced;
    }

    private readonly ConcurrentDictionary<string, Entry> _cache = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new(); // guarded by _gate
    private readonly Lock _gate = new();
    private readonly int _maxSize;

    /// <summary>Creates a cache holding at most <paramref name="maxSize"/> selectors.</summary>
    public SelectorCache(int maxSize = 256)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSize);
        _maxSize = maxSize;
    }

    // CompiledSelector holds only the parsed selector AST (document-independent), so a single
    // cached instance is safe to reuse across queries against different documents/indexes.
    /// <summary>Returns the compiled form of <paramref name="selector"/>, compiling and caching it on first use.</summary>
    public CompiledSelector GetOrAdd(string selector)
    {
        ArgumentNullException.ThrowIfNull(selector);

        if (_cache.TryGetValue(selector, out var hit))
        {
            if (Volatile.Read(ref hit.Referenced) == 0) Volatile.Write(ref hit.Referenced, 1);
            return hit.Selector;
        }

        var compiled = new CompiledSelector(selector); // parse outside the lock

        lock (_gate)
        {
            if (_cache.TryGetValue(selector, out hit)) return hit.Selector; // lost a race

            // Bounded: each pass clears a referenced entry's flag, so this terminates.
            for (int budget = _order.Count * 2 + 1; _cache.Count >= _maxSize && _order.TryDequeue(out var key); budget--)
            {
                if (budget > 0 && _cache.TryGetValue(key, out var candidate) &&
                    Interlocked.Exchange(ref candidate.Referenced, 0) == 1)
                {
                    _order.Enqueue(key); // recently used: second chance
                    continue;
                }
                _cache.TryRemove(key, out _);
            }

            _cache[selector] = new Entry(compiled);
            _order.Enqueue(selector);
        }

        return compiled;
    }

    /// <summary>Removes every cached selector.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _cache.Clear();
            _order.Clear();
        }
    }

    /// <summary>Number of cached selectors.</summary>
    public int Count => _cache.Count;
}
