using System.Diagnostics.CodeAnalysis;

namespace Momoka.Infrastructure;

/// <summary>
/// A cache bounded by the number of entries. A lookup hit or replacement promotes the entry,
/// and an insertion beyond capacity evicts the least recently used entry.
/// </summary>
public sealed class LruCache<TKey, TValue>
    where TKey : notnull
{
    private readonly LeastRecentlyUsedEntries<TKey, TValue> _entries;
    private readonly object _gate = new();

    public LruCache(int capacity)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "容量至少为 1");

        Capacity = capacity;
        _entries = new LeastRecentlyUsedEntries<TKey, TValue>(capacity);
    }

    public int Capacity { get; }

    public int Count
    {
        get
        {
            lock (_gate) return _entries.Count;
        }
    }

    /// <summary>The keys held, most recently used first. For tests: eviction order is the whole contract.</summary>
    public IReadOnlyList<TKey> Keys
    {
        get
        {
            lock (_gate) return _entries.Keys;
        }
    }

    public bool TryGet(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        lock (_gate) return _entries.TryGet(key, out value);
    }

    /// <summary>Adds or replaces, and evicts down to <see cref="Capacity"/>.</summary>
    public void Set(TKey key, TValue value)
    {
        lock (_gate)
        {
            if (_entries.TryReplace(key, value)) return;
            _entries.Add(key, value);
            if (_entries.Count > Capacity) _entries.TryRemoveOldest(out _);
        }
    }

    /// <summary>Drops one entry without touching the rest. Used when a cached query is known to be stale.</summary>
    public bool Remove(TKey key)
    {
        lock (_gate) return _entries.Remove(key, out _);
    }

    public void Clear()
    {
        lock (_gate) _entries.Clear();
    }
}
