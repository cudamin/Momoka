using Momoka.Configuration;

namespace Momoka.Emby;

/// <summary>
/// 首页「接下来看」那一排的卡片文案，照 Jellyfin 网页端：剧名在上，下一行是「SxxExx - 集名」。
/// <para>
/// 2026-11-28 用户对照网页端截图指出：Momoka 把集名放在标题、把「S01E01 · 剧名」放在第二行，
/// 网页端相反；用户令保留 <c>SxxExx</c> 的写法，只改这一排。这里只接管 Jellyfin 的单集，
/// 其它来源返回 <see langword="null"/>，让卡片继续用 <see cref="EmbyItem.Name"/> 与
/// <see cref="EmbyItem.CardSubtitle"/>，不碰继续观看、库墙和详情页。
/// </para>
/// </summary>
public static class HomeNextUpText
{
    public static string? Title(EmbyItem item, MediaServerKind kind)
    {
        if (kind != MediaServerKind.Jellyfin || item.Type != EmbyItemType.Episode) return null;
        return item.SeriesName?.Trim() is { Length: > 0 } series ? series : null;
    }

    public static string? Subtitle(EmbyItem item, MediaServerKind kind) =>
        kind == MediaServerKind.Jellyfin && item.Type == EmbyItemType.Episode
            ? ItemDetail.EpisodeLabel(item)
            : null;
}
