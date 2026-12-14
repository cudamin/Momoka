using System.Diagnostics.CodeAnalysis;

namespace Momoka.Infrastructure;

/// <summary>
/// A cache bounded by the number of entries. A lookup hit or replacement promotes the entry,
/// and an insertion beyond capacity evicts the least recently used entry.
/// </summary>
public sealed class LruCache<TKey, TValue>
    where TKey : notnull
{
    private readonly BudgetCache<TKey, TValue> _entries;

    public LruCache(int capacity)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "容量至少为 1");

        Capacity = capacity;
        _entries = new BudgetCache<TKey, TValue>(capacity, static _ => 1, capacity);
    }

    public int Capacity { get; }

    public int Count => _entries.Count;

    /// <summary>The keys held, most recently used first. For tests: eviction order is the whole contract.</summary>
    public IReadOnlyList<TKey> Keys => _entries.Keys;

    public bool TryGet(TKey key, [MaybeNullWhen(false)] out TValue value) => _entries.TryGet(key, out value);

    /// <summary>Adds or replaces, and evicts down to <see cref="Capacity"/>.</summary>
    public void Set(TKey key, TValue value) => _entries.Set(key, value);

    /// <summary>Drops one entry without touching the rest. Used when a cached query is known to be stale.</summary>
    public bool Remove(TKey key) => _entries.Remove(key);

    public void Clear() => _entries.Clear();
}
