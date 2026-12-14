using System.Diagnostics.CodeAnalysis;

namespace Momoka.Infrastructure;

/// <summary>
/// A cache bounded by the total size its entries claim, rather than by how many there are.
/// <para>
/// Image caches use this when the cost per entry varies. A carousel backdrop can come back as 1280×720
/// or 1280×1600 depending on what the server stored, and the decoded surface follows.
/// </para>
/// <para>
/// The caller supplies the cost because only it knows what the value keeps alive. The cache evaluates
/// the cost function before taking its lock.
/// </para>
/// </summary>
public sealed class BudgetCache<TKey, TValue>
    where TKey : notnull
{
    private readonly Dictionary<TKey, LinkedListNode<Entry>> _entries;
    private readonly LinkedList<Entry> _order = new();
    private readonly object _gate = new();
    private readonly Func<TValue, long> _cost;
    private long _bytes;

    /// <param name="capacityBytes">
    /// The most the cache may hold. Zero means it stores nothing — useful for a caller that has switched
    /// the cache off without changing the rest of its code.
    /// </param>
    /// <param name="cost">What one value occupies. Negative answers are treated as zero.</param>
    public BudgetCache(long capacityBytes, Func<TValue, long> cost)
        : this(capacityBytes, cost, 0) { }

    internal BudgetCache(long capacityBytes, Func<TValue, long> cost, int initialCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacityBytes);
        ArgumentNullException.ThrowIfNull(cost);

        CapacityBytes = capacityBytes;
        _cost = cost;
        _entries = new(initialCapacity);
    }

    public long CapacityBytes { get; }

    /// <summary>What the entries currently claim, in the same unit the cost function returns.</summary>
    public long Bytes
    {
        get
        {
            lock (_gate) return _bytes;
        }
    }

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
            lock (_gate) return _order.Select(entry => entry.Key).ToList();
        }
    }

    public bool TryGet(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var node))
            {
                value = default;
                return false;
            }

            _order.Remove(node);
            _order.AddFirst(node);
            value = node.Value.Value;
            return true;
        }
    }

    /// <summary>
    /// Adds or replaces, then evicts the least recently used entries until the total fits. Returns false
    /// when the value alone is larger than the whole budget — storing it would evict everything else and
    /// still overrun, so the honest answer is that this cache cannot hold it.
    /// </summary>
    public bool Set(TKey key, TValue value)
    {
        var cost = Math.Max(0, _cost(value));

        lock (_gate)
        {
            var previous = RemoveEntry(key);
            if (CapacityBytes <= 0 || cost > CapacityBytes) return false;

            // Compare the remaining space before adding so two valid costs cannot overflow a long.
            while (cost > CapacityBytes - _bytes && _order.Last is { } oldest)
            {
                if (RemoveEntry(oldest.Value.Key) is null) break;
            }

            var entry = new Entry(key, value, cost);
            if (previous is null) previous = new LinkedListNode<Entry>(entry);
            else previous.Value = entry;
            _entries.Add(key, previous);
            _order.AddFirst(previous);
            _bytes += cost;

            return true;
        }
    }

    /// <summary>Drops one entry without touching the rest.</summary>
    public bool Remove(TKey key)
    {
        lock (_gate) return RemoveEntry(key) is not null;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _order.Clear();
            _bytes = 0;
        }
    }

    private LinkedListNode<Entry>? RemoveEntry(TKey key)
    {
        if (!_entries.Remove(key, out var node)) return null;
        _order.Remove(node);
        _bytes -= node.Value.Cost;
        return node;
    }

    private readonly record struct Entry(TKey Key, TValue Value, long Cost);
}
