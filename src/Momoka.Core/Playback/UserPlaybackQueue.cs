using System.Collections.ObjectModel;
using Momoka.Emby;

namespace Momoka.Playback;

/// <summary>An explicit play-all/shuffle order; unlike a season's navigation list it must not be refilled.</summary>
public sealed class UserPlaybackQueue : ReadOnlyCollection<EmbyItem>, System.Collections.ICollection
{
    public UserPlaybackQueue(IEnumerable<EmbyItem> items) : this(items.ToArray(), -1) { }

    private UserPlaybackQueue(IList<EmbyItem> order, int index) : base(order) => CurrentIndex = index;

    internal static UserPlaybackQueue Create(IEnumerable<EmbyItem> items, bool shuffle) =>
        new(shuffle ? Shuffled(items, Random.Shared) : items.ToArray(), -1);

    // Plex 的公开入口允许固定种子。保留原先从末尾交换的顺序，四个入口共用一次复制。
    internal static EmbyItem[] Shuffled(IEnumerable<EmbyItem> items, Random random)
    {
        var order = items.ToArray();
        for (var index = order.Length - 1; index > 0; index--)
        {
            var swap = random.Next(index + 1);
            (order[index], order[swap]) = (order[swap], order[index]);
        }
        return order;
    }

    // 只有本类拥有顺序数组。每个位置共享它，不能通过 ReadOnlyCollection 的同步对象取回可写数组。
    object System.Collections.ICollection.SyncRoot => this;
    internal UserPlaybackQueue At(int index) => new(Items, index);

    /// <summary>The active slot disambiguates versions that also occur elsewhere in this queue.</summary>
    public int CurrentIndex { get; init; }

    public int IndexOfCurrent(string identityKey) => CurrentIndex >= 0 && CurrentIndex < Count
        && this[CurrentIndex].IdentityKey == identityKey ? CurrentIndex : EpisodeNavigation.IndexOf(this, identityKey);

    public UserPlaybackQueue Rebind(IEnumerable<EmbyItem> items) => new(items) { CurrentIndex = CurrentIndex };

    public UserPlaybackQueue ReplaceCurrent(string identityKey, EmbyItem replacement)
    {
        var index = IndexOfCurrent(identityKey);
        if (index < 0) return this;
        var items = this.ToArray();
        items[index] = replacement;
        return new(items, index);
    }
}
