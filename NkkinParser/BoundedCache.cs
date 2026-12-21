using System.Collections.Concurrent;

namespace NkkinParser;

/// <summary>
/// Thread-safe, bounded string-keyed cache using lock-free reads and CLOCK (second-chance) eviction.
/// </summary>
internal sealed class BoundedCache<TValue>
{
    private sealed class Entry(TValue value)
    {
        public readonly TValue Value = value;
        public int Referenced;
    }

    private readonly ConcurrentDictionary<string, Entry> _cache = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new(); // guarded by _gate
    private readonly Lock _gate = new();
    private readonly int _maxSize;

    public BoundedCache(int maxSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSize);
        _maxSize = maxSize;
    }

    public TValue GetOrAdd(string key, Func<string, TValue> factory)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (_cache.TryGetValue(key, out var hit))
        {
            if (Volatile.Read(ref hit.Referenced) == 0) Volatile.Write(ref hit.Referenced, 1);
            return hit.Value;
        }

        var value = factory(key); // compute outside the lock

        lock (_gate)
        {
            if (_cache.TryGetValue(key, out hit)) return hit.Value; // lost a race

            // Bounded: each pass clears a referenced entry's flag, so this terminates.
            for (int budget = _order.Count * 2 + 1; _cache.Count >= _maxSize && _order.TryDequeue(out var oldest); budget--)
            {
                if (budget > 0 && _cache.TryGetValue(oldest, out var candidate) &&
                    Interlocked.Exchange(ref candidate.Referenced, 0) == 1)
                {
                    _order.Enqueue(oldest); // recently used: second chance
                    continue;
                }
                _cache.TryRemove(oldest, out _);
            }

            _cache[key] = new Entry(value);
            _order.Enqueue(key);
        }

        return value;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _cache.Clear();
            _order.Clear();
        }
    }

    public int Count => _cache.Count;
}
