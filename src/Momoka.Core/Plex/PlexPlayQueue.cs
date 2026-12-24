using System.Text.Json.Nodes;
using Momoka.Emby;

namespace Momoka.Plex;

/// <summary>
/// 将 Plex 容器展开为本地播放队列。只读、显式携带 <c>X-Plex-Container-Start/Size</c>，
/// 遇到页重复、总数变化或空页提前结束时中止，避免把半份队列当成完整播放列表。
/// </summary>
public static class PlexPlayQueue
{
    public const int PageSize = 200;
    public const int MaxItems = 50_000;

    public static async Task<IReadOnlyList<EmbyItem>> CollectAsync(PlexClient client, PlexConnection connection,
        EmbyItem container, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(container);
        var collected = new List<EmbyItem>();
        var active = new HashSet<string>(StringComparer.Ordinal);
        await ExpandAsync(client, connection, container, collected, active, ct).ConfigureAwait(false);
        return collected;
    }

    public static IReadOnlyList<EmbyItem> Shuffle(IReadOnlyList<EmbyItem> items, Random random)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(random);
        var result = items.ToArray();
        for (var index = result.Length - 1; index > 0; index--)
        {
            var swap = random.Next(index + 1);
            (result[index], result[swap]) = (result[swap], result[index]);
        }
        return result;
    }

    private static async Task ExpandAsync(PlexClient client, PlexConnection connection, EmbyItem container,
        List<EmbyItem> collected, HashSet<string> active, CancellationToken ct)
    {
        if (container.Type == EmbyItemType.Playlist && container.PlexPlaylistType == "audio")
            throw new NotSupportedException("音频播放列表请从音乐页面播放");
        var kind = container.Type switch
        {
            EmbyItemType.Series or EmbyItemType.Season => "children:" + container.Id,
            EmbyItemType.BoxSet => "collection:" + container.Id,
            EmbyItemType.Playlist => "playlist:" + container.Id,
            _ => null
        };
        if (kind is null) throw new NotSupportedException("该 Plex 条目不支持展开播放队列");
        if (!active.Add(kind)) throw new InvalidDataException("Plex 容器出现循环引用，已停止展开");
        try
        {
            switch (container.Type)
            {
                case EmbyItemType.Series:
                    await ExpandSeriesAsync(client, connection, container.Id, collected, active, ct).ConfigureAwait(false);
                    break;
                case EmbyItemType.Season:
                    await ExpandEpisodesAsync(client, connection, container.Id, container.SeriesId ?? "", collected, ct)
                        .ConfigureAwait(false);
                    break;
                case EmbyItemType.BoxSet:
                    await ExpandMembersAsync(client, connection, container, PlexContainerKind.Collection, collected, active, ct)
                        .ConfigureAwait(false);
                    break;
                case EmbyItemType.Playlist:
                    await ExpandMembersAsync(client, connection, container, PlexContainerKind.Playlist, collected, active, ct)
                        .ConfigureAwait(false);
                    break;
            }
        }
        finally { active.Remove(kind); }
    }

    private static async Task ExpandSeriesAsync(PlexClient client, PlexConnection connection, string seriesId,
        List<EmbyItem> collected, HashSet<string> active, CancellationToken ct)
    {
        var series = PlexContainerIdentity.Id(seriesId);
        var seasons = await ReadChildrenAsync(client, connection, series, item => item.Type == EmbyItemType.Season, ct)
            .ConfigureAwait(false);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var season in seasons)
        {
            if (!PlexContainerIdentity.IsId(season.Id) || !seen.Add(season.Id)) continue;
            await ExpandEpisodesAsync(client, connection, season.Id, series, collected, ct).ConfigureAwait(false);
        }
    }

    private static async Task ExpandEpisodesAsync(PlexClient client, PlexConnection connection, string seasonId,
        string seriesId, List<EmbyItem> collected, CancellationToken ct)
    {
        var season = PlexContainerIdentity.Id(seasonId);
        var raw = await ReadRawChildrenAsync(client, connection, season, ct).ConfigureAwait(false);
        foreach (var value in raw)
        {
            var item = PlexMediaAdapter.Item(value);
            if (item.Type != EmbyItemType.Episode && PlexMediaAdapter.Text(value, "type") != "episode") continue;
            if (!PlexContainerIdentity.IsId(item.Id) || !IsPlayable(item)) continue;
            item.Type = EmbyItemType.Episode;
            item.IsFolder = false;
            item.ParentId = season;
            item.SeasonId = season;
            if (seriesId.Length > 0) item.SeriesId = seriesId;
            Add(collected, item);
        }
    }

    private static async Task ExpandMembersAsync(PlexClient client, PlexConnection connection, EmbyItem container,
        PlexContainerKind kind, List<EmbyItem> collected, HashSet<string> active, CancellationToken ct)
    {
        var stub = new PlexContainer(container, kind, container.PlexSectionId, null, false, false);
        int? declaredTotal = null;
        var seenPages = new HashSet<string>(StringComparer.Ordinal);
        for (var start = 0; ;)
        {
            ct.ThrowIfCancellationRequested();
            var page = await client.GetContainerMembersAsync(connection, stub, start, PageSize, ct).ConfigureAwait(false);
            if (declaredTotal is { } previous && page.DeclaredTotal is { } declared && declared != previous)
                throw new InvalidDataException("Plex 播放清单在展开期间发生变化，请重试");
            if (page.DeclaredTotal is { } total) declaredTotal = total;
            var identity = string.Join('\n', page.Items.Select(item => item.Item.Id + ":" + item.EntryId));
            if (page.Items.Count > 0 && !seenPages.Add(identity))
                throw new InvalidDataException("Plex 重复返回同一页播放清单，无法确认完整内容");
            foreach (var member in page.Items)
            {
                ct.ThrowIfCancellationRequested();
                var item = member.Item;
                if (item.Type is EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.BoxSet
                    or EmbyItemType.Playlist)
                {
                    await ExpandAsync(client, connection, item, collected, active, ct).ConfigureAwait(false);
                    continue;
                }
                if (!PlexContainerIdentity.IsId(item.Id) || !IsPlayable(item)) continue;
                Add(collected, item);
            }
            if (!page.HasMore) break;
            start = checked(start + page.Items.Count);
            if (start > MaxItems)
                throw new InvalidDataException("Plex 播放清单过大，无法全部展开");
        }
    }

    private static async Task<List<EmbyItem>> ReadChildrenAsync(PlexClient client, PlexConnection connection,
        string ratingKey, Func<EmbyItem, bool> filter, CancellationToken ct)
    {
        var raw = await ReadRawChildrenAsync(client, connection, ratingKey, ct).ConfigureAwait(false);
        return raw.Select(PlexMediaAdapter.Item).Where(filter).ToList();
    }

    private static async Task<List<JsonObject>> ReadRawChildrenAsync(PlexClient client, PlexConnection connection,
        string ratingKey, CancellationToken ct)
    {
        var values = new List<JsonObject>();
        await ForEachPageAsync(async (start, size) =>
            await client.GetChildrenAsync(connection, ratingKey, start, size, ct).ConfigureAwait(false),
            root => PlexMediaAdapter.Items(root).ToList(), values, ct).ConfigureAwait(false);
        return values;
    }

    private static async Task ForEachPageAsync(Func<int, int, Task<JsonObject>> fetch,
        Func<JsonObject, List<JsonObject>> select, List<JsonObject> output, CancellationToken ct)
    {
        int? declaredTotal = null;
        var seenPages = new HashSet<string>(StringComparer.Ordinal);
        for (var start = 0; ;)
        {
            ct.ThrowIfCancellationRequested();
            var root = await fetch(start, PageSize).ConfigureAwait(false);
            var declared = PlexContainerIdentity.Count(root, "totalSize");
            if (declaredTotal is { } previous && declared is { } current && current != previous)
                throw new InvalidDataException("Plex 播放清单在展开期间发生变化，请重试");
            if (declared is { } total) declaredTotal = total;
            var page = select(root);
            var identity = string.Join('\n', page.Select(value => PlexMediaAdapter.Text(value, "ratingKey")
                + ":" + PlexMediaAdapter.Text(value, "playlistItemID")));
            if (page.Count > 0 && !seenPages.Add(identity))
                throw new InvalidDataException("Plex 重复返回同一页播放清单，无法确认完整内容");
            if (page.Count == 0)
            {
                if (declaredTotal is { } expected && start < expected)
                    throw new InvalidDataException("Plex 播放清单没有完整返回，请稍后重试");
                break;
            }
            if (page.Count > MaxItems || output.Count + page.Count > MaxItems)
                throw new InvalidDataException("Plex 播放清单过大，无法全部展开");
            output.AddRange(page);
            start = checked(start + page.Count);
            if (declaredTotal is { } known)
            {
                if (start > known)
                    throw new InvalidDataException("Plex 返回的播放清单数量与声明不一致");
                if (start == known) break;
                continue;
            }
            if (page.Count < PageSize) break;
        }
    }

    private static bool IsPlayable(EmbyItem item) => item.IsPlayable
        && item.Type is not (EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.BoxSet or EmbyItemType.Playlist
            or EmbyItemType.CollectionFolder or EmbyItemType.Person);

    private static void Add(List<EmbyItem> collected, EmbyItem item)
    {
        if (collected.Count >= MaxItems)
            throw new InvalidDataException("Plex 播放清单过大，无法全部展开");
        collected.Add(item);
    }
}
