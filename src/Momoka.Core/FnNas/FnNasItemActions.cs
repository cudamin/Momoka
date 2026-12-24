using System.Text.Json.Nodes;
using Momoka.Emby;

namespace Momoka.FnNas;

/// <summary>
/// 飞牛「更多」菜单里那几条写操作的请求正文。官方前端 0.9.8 的字段名与取值来自
/// <c>item/refresh</c>、<c>scrap/search</c>、<c>scrap/rescrap</c>、<c>scrap/:guid</c> 与
/// <c>item/:guid</c> 的调用处；拼正文放在 Core，好让每条请求都有离线测试。
/// <para>
/// 这些是服务器的「命令」而不是本客户端的抽象。字段名写错时服务器常常仍回 200 加一个
/// 业务错误码，屏上只看见「失败」—— 所以宁可在这里一条条钉住。
/// </para>
/// </summary>
public static class FnNasItemActions
{
    public const string SearchByTitle = "title";
    public const string SearchByImdbId = "imdb_id";
    public const string SearchByTmdbId = "tmdb_id";

    /// <summary>刷新模式：官方前端是数字，0 覆盖全部、1 只补缺失。</summary>
    public const int RefreshAll = 0;
    public const int RefreshMissing = 1;

    public static int RefreshMode(string mode) => mode == "all" ? RefreshAll : RefreshMissing;

    public static JsonObject SearchScrap(string itemGuid, string source, string keyword, string language) => new()
    {
        ["item_guid"] = itemGuid,
        ["source"] = source,
        ["source_keyword"] = keyword.Trim(),
        ["lan"] = language
    };

    public static JsonObject Refresh(string itemGuid, int mode) => new()
    {
        ["item_guid"] = itemGuid,
        ["refresh_mode"] = mode
    };

    /// <summary>
    /// 媒体库刷新：库卡上的「刷新」只带 <c>mdb_guid</c>（官方直播库 <c>JT</c>），
    /// 刷新元数据弹窗另带 <c>refresh_mode</c>（<c>bq</c> 的 Library 分支）。两处字段名不同：
    /// 条目的 <c>item/refresh</c> 是 <c>item_guid</c>，库是 <c>mdb_guid</c>。
    /// </summary>
    public static JsonObject RefreshLibrary(string mdbGuid, int? mode = null)
    {
        var body = new JsonObject { ["mdb_guid"] = mdbGuid };
        if (mode is { } value) body["refresh_mode"] = value;
        return body;
    }

    /// <summary>库封面的当前值：官方 <c>R.mdb.getPoster({guid})</c>（POST，正文只有 guid）。</summary>
    public static JsonObject LibraryPoster(string guid) => new() { ["guid"] = guid };

    /// <summary>封面模式：官方枚举 Multiple=0（posters 拼封面墙）、Single=1（单张 poster）。</summary>
    public const int PosterMultiple = 0;
    public const int PosterSingle = 1;

    /// <summary>保存库封面：<paramref name="poster"/> 是现有路径或上传后的 <c>hash_path</c>。</summary>
    public static JsonObject SetLibraryPoster(string guid, int posterType, string? poster) => new()
    {
        ["guid"] = guid,
        ["poster_type"] = posterType,
        ["poster"] = poster ?? ""
    };

    /// <summary>
    /// 继续观看卡「重新播放」（官方 <c>RestartPlay</c>）：向 <c>POST play/record</c> 交一条
    /// <c>ts=0</c> 的记录把服务器断点归零，再起播。字段顺序照官方 <c>{media_guid, item_guid, ts:0}</c>。
    /// </summary>
    public static JsonObject RestartRecord(string itemGuid, string mediaGuid) => new()
    {
        ["media_guid"] = mediaGuid,
        ["item_guid"] = itemGuid,
        ["ts"] = 0
    };

    /// <summary>
    /// 删除条目（或它的某个版本）。官方前端在「管理版本」里删一个文件时仍走同一条
    /// <c>DELETE item/:guid</c>，只是把 <c>media_guids</c> 点名。
    /// </summary>
    public static JsonObject Delete(bool deleteFile, IEnumerable<string> mediaGuids)
    {
        var array = new JsonArray();
        foreach (var guid in mediaGuids.Where(guid => guid.Length > 0).Distinct(StringComparer.Ordinal))
            array.Add(guid);

        return new JsonObject
        {
            ["delete_file"] = deleteFile ? 1 : 0,
            ["media_guids"] = array
        };
    }

    /// <summary>
    /// 解除匹配：官方 <c>DELETE scrap/:guid</c> 正文只剩 <c>media_guids</c>（<c>guid</c> 是路径参数，SDK 会从正文删掉）。
    /// 卡片菜单传空数组（整条解除），文件视图点名单个文件。
    /// </summary>
    public static JsonObject Unscrap(IEnumerable<string> mediaGuids)
    {
        var array = new JsonArray();
        foreach (var guid in mediaGuids.Where(guid => guid.Length > 0).Distinct(StringComparer.Ordinal))
            array.Add(guid);
        return new JsonObject { ["media_guids"] = array };
    }

    /// <summary>
    /// 「管理剧集」批量改季/集号（官方 <c>AG</c> → <c>POST scrap/rescrap/batch</c>）：
    /// <c>{media_items:[{media_guid, season_number, episode_number, source:"trim_id", source_id}]}</c>。
    /// </summary>
    public static JsonObject BatchRescrap(string trimId, IEnumerable<FnNasEpisodeChange> items)
    {
        var array = new JsonArray();
        foreach (var item in items)
        {
            array.Add(new JsonObject
            {
                ["media_guid"] = item.MediaGuid,
                ["season_number"] = item.SeasonNumber,
                ["episode_number"] = item.EpisodeNumber,
                ["source"] = "trim_id",
                ["source_id"] = trimId
            });
        }
        return new JsonObject { ["media_items"] = array };
    }

    /// <summary>
    /// 「管理剧集」批量删除（官方 <c>jG</c> → <c>DELETE item/media/batch</c>）：
    /// <c>{delete_file, media_guids}</c>；<c>delete_file=1</c> 是「移出并删除文件」，<c>0</c> 是「仅移出」。
    /// </summary>
    public static JsonObject BatchDeleteMedia(bool deleteFile, IEnumerable<string> mediaGuids)
    {
        var array = new JsonArray();
        foreach (var guid in mediaGuids.Where(guid => guid.Length > 0).Distinct(StringComparer.Ordinal))
            array.Add(guid);
        return new JsonObject
        {
            ["delete_file"] = deleteFile ? 1 : 0,
            ["media_guids"] = array
        };
    }

    /// <summary>人物刷新元数据（官方 <c>bq</c> 的 Person 分支 → <c>POST person/refresh</c>）。</summary>
    public static JsonObject PersonRefresh(string guid, int mode) => new()
    {
        ["guid"] = guid,
        ["refresh_mode"] = mode
    };

    /// <summary>人物编辑表单的读取正文（官方 <c>ZW</c> → <c>POST person/getEditDetail {guid}</c>）。</summary>
    public static JsonObject PersonEditDetail(string guid) => new() { ["guid"] = guid };

    /// <summary>
    /// 手动匹配提交的那一份。剧／季是「一叠文件」，官方前端给它 <c>media_guids: []</c>；
    /// 电影和单集点名自己那几个文件。季集号只在剧集类型上出现，方式和官方前端一致。
    /// </summary>
    public static JsonObject Rescrap(EmbyItem item, FnNasScrapResult result, IReadOnlyList<FnNasVersion> files)
    {
        var body = new JsonObject
        {
            ["item_guid"] = item.Id,
            ["source"] = result.Source,
            ["source_id"] = result.SourceId,
            ["type"] = result.Type.Length > 0 ? result.Type : DefaultType(item),
            ["media_guids"] = MediaGuids(item, files)
        };

        if (item.Type is EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.Episode)
        {
            body["season_number"] = item.Type == EmbyItemType.Episode
                ? item.ParentIndexNumber ?? 0
                : item.Type == EmbyItemType.Season ? item.IndexNumber ?? 0 : 0;
            body["episode_number"] = item.Type == EmbyItemType.Episode ? item.IndexNumber ?? 0 : 0;
            body["scrap_tv_type"] = item.Type switch
            {
                EmbyItemType.Series => "MultiSeasonMultiEpisode",
                EmbyItemType.Season => "MultiEpisode",
                _ => "SingleEpisode"
            };
        }

        return body;
    }

    private static string DefaultType(EmbyItem item) => item.Type switch
    {
        EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.Episode => "TV",
        _ => "Movie"
    };

    /// <summary>
    /// 文件视图单文件手动匹配（官方 0.9.8 <c>mW</c>）：正文点名这一个文件的 <c>media_guids</c>；
    /// 剧集类型才附季/集号与 <c>scrap_tv_type</c>（<c>kG</c> 的取值规则）。
    /// </summary>
    public static JsonObject FileRescrap(string itemGuid, FnNasScrapResult result, string mediaGuid,
        int? seasonNumber = null, int? episodeNumber = null)
    {
        var array = new JsonArray();
        if (mediaGuid.Length > 0) array.Add(mediaGuid);
        var body = new JsonObject
        {
            ["item_guid"] = itemGuid,
            ["source"] = result.Source,
            ["source_id"] = result.SourceId,
            ["type"] = result.Type,
            ["media_guids"] = array
        };
        if (result.Type == "TV")
        {
            // 官方 DG/OG：集号空或非正 → -1；季号空且集号已知 → 归第 1 季。
            var episode = episodeNumber is > 0 ? episodeNumber.Value : -1;
            var season = seasonNumber is > 0 ? seasonNumber.Value : (episode != -1 ? 1 : -1);
            body["season_number"] = season;
            body["episode_number"] = episode;
            body["scrap_tv_type"] = ScrapTvType(season, episode);
        }
        return body;
    }

    /// <summary>官方 <c>kG(e,t)</c>：季未知（-1）与集未知（-1）的四种组合。</summary>
    public static string ScrapTvType(int seasonNumber, int episodeNumber) =>
        seasonNumber == -1
            ? (episodeNumber == -1 ? "MultiSeasonMultiEpisode" : "MultiEpisode")
            : (episodeNumber == -1 ? "MultiEpisode" : "SingleEpisode");

    private static JsonArray MediaGuids(EmbyItem item, IReadOnlyList<FnNasVersion> files)
    {
        // 剧和季是一叠文件：服务器的「整理整份文件夹」路径认空清单，逐集点名会把整部剧拆成几十次匹配。
        if (item.Type is EmbyItemType.Series or EmbyItemType.Season) return new JsonArray();

        var array = new JsonArray();
        foreach (var guid in files.Select(file => file.MediaGuid).Where(guid => guid.Length > 0).Distinct(StringComparer.Ordinal))
            array.Add(guid);
        return array;
    }
}

/// <summary>`scrap/search` 返回的一条候选。只读我们提交时要带回去的字段。</summary>
public sealed record FnNasScrapResult(string Title, string Source, string SourceId, string Type, string ReleaseDate)
{
    public static FnNasScrapResult From(JsonObject value) => new(
        Text(value, "title") is { Length: > 0 } title ? title : Text(value, "name"),
        Text(value, "source"),
        Text(value, "source_id"),
        Text(value, "type"),
        Text(value, "release_date") is { Length: > 0 } release ? release : Text(value, "first_air_date"));

    private static string Text(JsonObject value, string key) => value[key] switch
    {
        JsonValue scalar => scalar.ToString(),
        _ => ""
    };
}

/// <summary>`media/itemfile/:guid` 的一个文件，也就是「版本」表上的一行。</summary>
public sealed record FnNasVersion(string MediaGuid, string Path, long? Size, string Resolution)
{
    public static FnNasVersion From(JsonObject value) => new(
        Text(value, "media_guid"),
        Text(value, "file_path") is { Length: > 0 } path ? path : Text(value, "path"),
        Long(value, "file_size") ?? Long(value, "size"),
        Text(value, "resolution") is { Length: > 0 } resolution ? resolution : Height(value));

    /// <summary>版本表第二行：清晰度、体积，有什么说什么。</summary>
    public string Detail
    {
        get
        {
            var parts = new List<string>(2);
            if (Resolution.Length > 0) parts.Add(Resolution);
            if (Size is > 0) parts.Add(SizeText(Size.Value));
            return string.Join(" · ", parts);
        }
    }

    private static string Text(JsonObject value, string key) => value[key] switch
    {
        JsonValue scalar => scalar.ToString(),
        _ => ""
    };

    private static long? Long(JsonObject value, string key) =>
        value[key] is JsonValue scalar && long.TryParse(scalar.ToString(), out var number) ? number : null;

    /// <summary>
    /// 服务器有时只给高度而没有 <c>resolution</c>。这一份响应里没有宽度，档位只能按高度读 ——
    /// 与 <see cref="MediaResolution.Describe"/> 同一套档位，宽银幕片源在这里仍会掉档，要等服务器
    /// 把 <c>resolution</c> 发下来才对得上。
    /// </summary>
    private static string Height(JsonObject value) =>
        Long(value, "height") is { } height and > 0 and <= int.MaxValue
            ? MediaResolution.Describe(null, (int)height)
            : "";

    private static string SizeText(long bytes)
    {
        var gib = bytes / 1024d / 1024 / 1024;
        return gib >= 1 ? $"{gib:0.##} GB" : $"{bytes / 1024d / 1024:0.#} MB";
    }
}
