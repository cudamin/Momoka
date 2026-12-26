using System.Text.Json.Nodes;

namespace Momoka.Emby;

/// <summary>Jellyfin binds these query values to enums; Emby's additional field names cause HTTP 400.</summary>
public static class JellyfinQuery
{
    private static readonly HashSet<string> Fields = new(StringComparer.Ordinal)
    {
        "AirTime", "CanDelete", "CanDownload", "ChannelInfo", "Chapters", "Trickplay", "ChildCount",
        "CumulativeRunTimeTicks", "CustomRating", "DateCreated", "DateLastMediaAdded", "DisplayPreferencesId",
        "Etag", "ExternalUrls", "Genres", "ItemCounts", "MediaSourceCount", "MediaSources", "OriginalTitle",
        "Overview", "ParentId", "Path", "People", "PlayAccess", "ProductionLocations", "ProviderIds",
        "PrimaryImageAspectRatio", "RecursiveItemCount", "Settings", "SeriesStudio", "SortName",
        "SpecialEpisodeNumbers", "Studios", "Taglines", "Tags", "RemoteTrailers", "MediaStreams",
        "SeasonUserData", "DateLastRefreshed", "DateLastSaved", "RefreshState", "ChannelImage",
        "EnableMediaSourceDisplay", "Width", "Height", "ExtraIds", "LocalTrailerCount", "IsHD", "SpecialFeatureCount"
    };

    private static readonly HashSet<string> Sorts = new(StringComparer.Ordinal)
    {
        "Default", "AiredEpisodeOrder", "Album", "AlbumArtist", "Artist", "DateCreated", "OfficialRating",
        "DatePlayed", "PremiereDate", "StartDate", "SortName", "Name", "Random", "Runtime", "CommunityRating",
        "ProductionYear", "PlayCount", "CriticRating", "IsFolder", "IsUnplayed", "IsPlayed", "SeriesSortName",
        "VideoBitRate", "AirTime", "Studio", "IsFavoriteOrLiked", "DateLastContentAdded", "SeriesDatePlayed",
        "ParentIndexNumber", "IndexNumber"
    };

    public static string FilterFields(string fields) => string.Join(',', fields.Split(',').Where(Fields.Contains));

    /// <summary>
    /// 页面请求的字段：先过白名单，再补上菜单要用的 <c>CanDelete</c>／<c>CanDownload</c>。
    /// Emby 分支不经过这里 —— 这两个字段只有 Jellyfin 菜单按条目判定（删除/下载）会读，不能改 Emby 的请求。
    /// </summary>
    public static string MenuFields(string fields)
    {
        var kept = FilterFields(fields);
        return kept.Length == 0 ? "CanDelete,CanDownload" : kept + ",CanDelete,CanDownload";
    }
    public static bool SupportsSort(string sort) => sort.Split(',').All(Sorts.Contains);
    public static string FilterSort(string sort) => SupportsSort(sort) ? sort : EmbySortBy.Name;

    /// <summary>
    /// 解析 <c>/Items/Filters</c> 的一个数组：10.10 的 <c>Genres</c> 是 <c>{ Id, Name }</c>，其它列表或
    /// 老服务器可能直接给字符串。对象取 Name 显示、Id 作查询值（缺一个时用另一个兜底）；字符串两者相同。
    /// 去重按值保留第一条，排序沿用原来按显示名去重排序的口径（年份倒序，其余升序）。
    /// </summary>
    public static IReadOnlyList<FilterValue> ParseFilterValues(string key, JsonArray? values)
    {
        if (values is null) return [];

        var options = new List<FilterValue>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in values)
        {
            string? label;
            string? value;
            if (node is JsonObject entry)
            {
                label = ReadText(entry, "Name");
                value = ReadText(entry, "Id");
                if (string.IsNullOrWhiteSpace(label)) label = value;
                if (string.IsNullOrWhiteSpace(value)) value = label;
            }
            else
            {
                label = node?.ToString();
                value = label;
            }

            if (string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(value)) continue;
            label = label!.Trim();
            value = value!.Trim();
            if (label.Length == 0 || value.Length == 0 || !seen.Add(value)) continue;
            options.Add(new FilterValue(value, label));
        }

        return key == EmbyFilterBy.Keys.Years
            ? [.. options.OrderByDescending(option => option.Name, StringComparer.Ordinal)]
            : [.. options.OrderBy(option => option.Name, StringComparer.Ordinal)];
    }

    private static string? ReadText(JsonObject entry, string name)
    {
        foreach (var pair in entry)
            if (pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase) && pair.Value is JsonValue value
                && value.TryGetValue<string>(out var text))
                return text;
        return null;
    }
}
