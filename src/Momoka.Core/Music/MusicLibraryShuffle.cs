using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Momoka.Emby;

namespace Momoka.Music;

/// <summary>一次进库的曲目顺序。每次读取返回新的分页位置，列表、重试和播放队列可独立向前读。</summary>
internal sealed record MusicLibraryShuffle
{
    private const string Incomplete = "歌曲列表已变化或未完整返回，请刷新音乐库。";
    private static readonly ConditionalWeakTable<object, ConcurrentDictionary<string, string>> FirstTracks = new();
    private readonly EmbySessionScope _scope;
    private readonly string? _rootId;
    private readonly string? _previousFirst;
    private readonly int _seed = Random.Shared.Next();
    private int Total { get; init; }
    private int Remaining { get; init; }
    private ImmutableDictionary<int, int> Swaps { get; init; } = ImmutableDictionary<int, int>.Empty;
    private EmbyItem[] Buffer { get; init; } = [];

    internal MusicLibraryShuffle(EmbySessionScope scope, string? rootId)
    {
        _scope = scope;
        _rootId = rootId;
        FirstTracks.GetOrCreateValue(scope.UserStateOwner).TryGetValue(rootId ?? "", out _previousFirst);
    }

    // 只有仍在前台的页面能登记首曲。刷新沿用进入时的参照，离页后的队列补读不会影响下次打开。
    internal void RememberFirst(EmbyItem first) =>
        FirstTracks.GetOrCreateValue(_scope.UserStateOwner)[_rootId ?? ""] = first.Id;

    internal static async Task<IReadOnlyList<EmbyItem>> CompleteQueueAsync(EmbySessionScope scope,
        IReadOnlyList<EmbyItem> displayed, MusicLibraryShuffle? next, CancellationToken token)
    {
        var items = new List<EmbyItem>(displayed);
        while (next is not null)
        {
            var (page, continuation) = await next.ReadAsync(token).ConfigureAwait(false);
            items.AddRange(page.Items.Where(item => MusicCatalog.IsAudio(item.Type)));
            next = continuation;
        }
        scope.ThrowIfUnavailable();
        token.ThrowIfCancellationRequested();
        return items;
    }

    internal async Task<(ItemsResult Page, MusicLibraryShuffle? Next)> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var firstPage = Total == 0;
        var random = new Random(HashCode.Combine(_seed, Remaining));
        var total = Total;
        var remaining = Remaining;
        var swaps = Swaps;
        EmbyItem[] tracks;
        if (firstPage)
        {
            var first = await FetchAsync(0, null, token).ConfigureAwait(false);
            total = first.TotalRecordCount;
            tracks = first.Items.ToArray();
            if (total > MusicCatalog.PageSize) remaining = (total - 1) / MusicCatalog.PageSize;
        }
        else tracks = [.. Buffer];

        EmbyItem[] surplus = [];
        if (remaining > 0)
        {
            // 从未取的第 1..remaining 页中抽一页，用末页补空位。只记实际交换，避免按服务端总数预分配。
            var slot = random.Next(1, remaining + 1);
            var page = swaps.GetValueOrDefault(slot, slot);
            var result = await FetchAsync(page * MusicCatalog.PageSize, total, token).ConfigureAwait(false);
            var incoming = result.Items.ToArray();
            if (firstPage)
            {
                // 每个后页被抽中的概率是 1 / remaining。按页长分配首屏名额，避免大库每次都显示原首页的一半。
                random.Shuffle(tracks);
                random.Shuffle(incoming);
                var take = (int)(incoming.Length * (double)remaining * MusicCatalog.PageSize / total + random.NextDouble());
                var keep = MusicCatalog.PageSize - take;
                surplus = [.. tracks.AsSpan(keep), .. incoming.AsSpan(take)];
                incoming.AsSpan(0, take).CopyTo(tracks.AsSpan(keep));
            }
            else
            {
                // 未显示的曲目与下一页再混合，已经显示的行不移动。
                EmbyItem[] pool = [.. tracks, .. incoming];
                random.Shuffle(pool);
                var count = Math.Min(pool.Length, MusicCatalog.PageSize);
                tracks = pool[..count];
                surplus = pool[count..];
            }
            swaps = swaps.SetItem(slot, swaps.GetValueOrDefault(remaining, remaining)).Remove(remaining);
            remaining--;
        }

        if (firstPage || Remaining == 0) random.Shuffle(tracks);
        if (firstPage && tracks.Length > 1 && tracks[0].Id == _previousFirst)
        {
            var other = random.Next(1, tracks.Length);
            (tracks[0], tracks[other]) = (tracks[other], tracks[0]);
        }
        var next = remaining == 0 && surplus.Length == 0 ? null : this with
        {
            Total = total,
            Remaining = remaining,
            Swaps = swaps,
            Buffer = surplus
        };
        return (new ItemsResult { Items = [.. tracks], TotalRecordCount = total }, next);
    }

    private async Task<ItemsResult> FetchAsync(int offset, int? expectedTotal, CancellationToken token)
    {
        var page = await ReadAtAsync(offset).ConfigureAwait(false);
        // 有的来源会主动缩小每次返回的条数。按实际收到的数量补到本段末尾，不能跳过中间的歌曲。
        if (expectedTotal is { } total && total != page.TotalRecordCount) throw new InvalidOperationException(Incomplete);
        var length = Math.Min(MusicCatalog.PageSize, page.TotalRecordCount - offset);
        if (page.Items.Count > length && length > 0) throw new InvalidOperationException(Incomplete);
        if (page.Items.Count >= length) return page;
        if (page.Items.Count == 0) throw new InvalidOperationException(Incomplete);
        var items = new List<EmbyItem>(page.Items);
        while (items.Count < length)
        {
            var more = await ReadAtAsync(offset + items.Count).ConfigureAwait(false);
            if (more.Items.Count == 0 || more.TotalRecordCount != page.TotalRecordCount) throw new InvalidOperationException(Incomplete);
            items.AddRange(more.Items.Take(length - items.Count));
        }
        return new ItemsResult { Items = items, TotalRecordCount = page.TotalRecordCount };

        Task<ItemsResult> ReadAtAsync(int start)
        {
            var query = MusicCatalog.Query(_rootId, null, null, MusicSection.Tracks, start, null);
            return _scope.ExecuteAsync((client, cancellation) => client.GetItemsAsync(query, cancellation), token);
        }
    }
}
