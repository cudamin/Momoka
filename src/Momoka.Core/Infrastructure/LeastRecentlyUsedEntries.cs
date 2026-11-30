using System.Diagnostics.CodeAnalysis;

namespace Momoka.Infrastructure;

/// <summary>Maintains the entry order. The owning cache holds its lock during each operation.</summary>
internal sealed class LeastRecentlyUsedEntries<TKey, TValue>
    where TKey : notnull
{
    private readonly Dictionary<TKey, LinkedListNode<Entry>> _entries;
    private readonly LinkedList<Entry> _order = new();

    public LeastRecentlyUsedEntries(int capacity = 0)
    {
        _entries = new Dictionary<TKey, LinkedListNode<Entry>>(capacity);
    }

    public int Count => _entries.Count;

    public IReadOnlyList<TKey> Keys => _order.Select(entry => entry.Key).ToList();

    public bool TryGet(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        if (!_entries.TryGetValue(key, out var node))
        {
            value = default;
            return false;
        }

        Promote(node);
        value = node.Value.Value;
        return true;
    }

    public bool TryReplace(TKey key, TValue value)
    {
        if (!_entries.TryGetValue(key, out var node)) return false;
        node.Value = new Entry(key, value);
        Promote(node);
        return true;
    }

    public void Add(TKey key, TValue value)
    {
        var node = new LinkedListNode<Entry>(new Entry(key, value));
        _entries.Add(key, node);
        _order.AddFirst(node);
    }

    public bool Remove(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        if (!_entries.Remove(key, out var node))
        {
            value = default;
            return false;
        }

        _order.Remove(node);
        value = node.Value.Value;
        return true;
    }

    public bool TryRemoveOldest([MaybeNullWhen(false)] out TValue value)
    {
        if (_order.Last is { } oldest) return Remove(oldest.Value.Key, out value);
        value = default;
        return false;
    }

    public void Clear()
    {
        _entries.Clear();
        _order.Clear();
    }

    private void Promote(LinkedListNode<Entry> node)
    {
        _order.Remove(node);
        _order.AddFirst(node);
    }

    private readonly record struct Entry(TKey Key, TValue Value);
}
