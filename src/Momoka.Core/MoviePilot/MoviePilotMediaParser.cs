using System.Globalization;
using System.Text.Json;

namespace Momoka.MoviePilot;

/// <summary>
/// 把 <c>media/search</c> 的回话拆成 <see cref="MoviePilotMedia"/>，以及把一条结果拼成订阅正文。
/// <para>
/// 「每种输入有唯一正确答案」的活，按项目规矩住在 Core 并配测试（见 <c>MoviePilotTests</c>），夹具用真机抄下来
/// 的 JSON。对形状和字段名都放宽，理由同 <see cref="MoviePilotProbe.Names"/>：认不出来会在屏上显示成「没搜到」，
/// 而「没搜到」和「拆错了」长得一模一样，所以宁可多认几种写法，也不因为一个字段名对不上就整片空掉。
/// </para>
/// </summary>
public static class MoviePilotMediaParser
{
    /// <summary>
    /// 一片搜索结果。<c>media/search</c> 在这台服务器上回的是裸数组；万一被信封或某个键（<c>list</c>/<c>items</c>/
    /// <c>data</c>）包了一层也认，免得服务器换个版本就整片空掉。
    /// </summary>
    public static IReadOnlyList<MoviePilotMedia> Parse(JsonElement data)
    {
        if (FindArray(data) is not { } array) return [];

        var list = new List<MoviePilotMedia>();
        foreach (var item in array.EnumerateArray())
            if (ToMedia(item) is { } media)
                list.Add(media);

        return list;
    }

    /// <summary>
    /// 新增订阅的正文：只带 MoviePilot 真正会读的那几项 —— <c>name</c>、<c>type</c>，以及身份对
    /// <c>media_source</c>+<c>media_id</c>。空值一律不放进去。
    /// <para>
    /// <b>故意不带 <c>year</c></b>：真机实测（v3.0.1）订阅回「请求参数不正确」的病根就在这里 —— 订阅 schema 的
    /// <c>year</c> 是 <c>Optional[str]</c>，而我们的 <see cref="MoviePilotMedia.Year"/> 是数字，发过去 pydantic v2
    /// 不把 int 当 str，整条请求 422。年份本就多余：<c>media_source</c>+<c>media_id</c>（TMDB id 那一对）已经唯一
    /// 定位这部片，服务器会自己按它取全元数据。少发一个字段，就少一处能把整次订阅顶回来的地方。
    /// </para>
    /// </summary>
    public static IReadOnlyDictionary<string, object?> SubscribeBody(MoviePilotMedia media)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["name"] = media.Title
        };

        if (!string.IsNullOrWhiteSpace(media.Type)) body["type"] = media.Type;
        if (!string.IsNullOrWhiteSpace(media.MediaSource)) body["media_source"] = media.MediaSource;
        if (!string.IsNullOrWhiteSpace(media.MediaId)) body["media_id"] = media.MediaId;
        if (media.Type == MoviePilotTransferRequest.TypeSeries && media.Season is >= 0) body["season"] = media.Season.Value;

        return body;
    }

    /// <summary>
    /// 一片资源搜索结果（<c>search/media/{id}</c> 回的 <c>Context</c> 列表）拆成种子行。没有 <c>torrent_info</c>
    /// 或它没有标题的跳过。身份对由调用方按「搜的是哪部片」传进来，盖在每一条上 —— 精确搜出来的种子都属于那一部。
    /// </summary>
    public static IReadOnlyList<MoviePilotResource> ParseResources(JsonElement data, string? mediaSource, string? mediaId,
        MoviePilotMedia? selected = null)
    {
        if (FindArray(data) is not { } array) return [];

        var list = new List<MoviePilotResource>();
        var index = 0;
        foreach (var context in array.EnumerateArray())
        {
            if (ToResource(context, mediaSource, mediaId, selected) is { } resource)
                list.Add(resource with { SearchResultIndex = index });
            index++;
        }

        return list;
    }

    /// <summary>
    /// 下载正文：整份 <c>torrent_info</c> 原样回传给 <c>download/add</c> 的 <c>torrent_in</c>（它收的是完整对象，
    /// 不是一个链接），带上完整媒体身份；未指定下载器或路径时保留 MoviePilot 默认规则。
    /// </summary>
    public static IReadOnlyDictionary<string, object?> DownloadBody(MoviePilotResource resource, MoviePilotDownloadOptions? options = null)
    {
        if (resource.DownloadProblem is { } problem) throw new MoviePilotOperationBlockedException(problem);
        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["torrent_in"] = resource.TorrentInfo
        };

        if (options?.Media is { } media)
        {
            media.RequireResource(resource);
            body["media_in"] = media.MediaInfo;
        }
        else if (resource.MediaInfo.ValueKind == JsonValueKind.Object) body["media_in"] = resource.MediaInfo;
        else if (!string.IsNullOrWhiteSpace(resource.MediaSource) && !string.IsNullOrWhiteSpace(resource.MediaId))
        {
            body["media_source"] = resource.MediaSource;
            body["media_id"] = resource.MediaId;
        }

        if (!string.IsNullOrWhiteSpace(options?.Downloader)) body["downloader"] = options.Downloader;
        if (!string.IsNullOrWhiteSpace(options?.SavePath)) body["save_path"] = options.SavePath;
        return body;
    }

    private static MoviePilotResource? ToResource(JsonElement context, string? mediaSource, string? mediaId,
        MoviePilotMedia? selected)
    {
        if (context.ValueKind != JsonValueKind.Object) return null;

        // 常态是 Context 外面包一层 torrent_info（search/media 和 search/title 都这样）。万一某个版本直接回一层
        // 扁的种子对象（没有 torrent_info 外壳），就把这一层当种子用 —— 认不出来会在屏上变成「没搜到」，和真的
        // 没结果长得一样，所以宁可多认一种形状（同 Parse/Names 的宽容）。
        var torrent = context.TryGetProperty("torrent_info", out var wrapped) && wrapped.ValueKind == JsonValueKind.Object
            ? wrapped
            : context;

        var title = Text(torrent, "title");
        if (string.IsNullOrWhiteSpace(title)) return null;

        var resolution = context.TryGetProperty("meta_info", out var meta) && meta.ValueKind == JsonValueKind.Object
            ? Text(meta, "resource_pix")
            : null;

        var media = context.TryGetProperty("media_info", out var info) && info.ValueKind == JsonValueKind.Object
            ? ToMedia(info) : null;
        var completeMedia = media is { CanSubscribe: true, Type: "电影" or "电视剧" };
        var exact = selected is not null;
        var conflicting = exact && (media is null || !completeMedia ||
            media.MediaSource != selected!.MediaSource || media.MediaId != selected.MediaId ||
            media.Type != selected.Type ||
            context.TryGetProperty("media_info_is_target", out var isTarget) && isTarget.ValueKind == JsonValueKind.False ||
            Text(context, "match_status") is { } status && status != "exact");
        var snapshot = completeMedia && !conflicting ? info.Clone() : default;
        string? source;
        string? id;
        if (!string.IsNullOrWhiteSpace(mediaSource) && !string.IsNullOrWhiteSpace(mediaId))
            (source, id) = (mediaSource, mediaId);
        else if (media is { CanSubscribe: true })
            (source, id) = (media.MediaSource, media.MediaId);
        else
        {
            source = Text(torrent, "media_source");
            id = Text(torrent, "media_id");
            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(id)) (source, id) = (null, null);
        }
        var published = Text(torrent, "pubdate");
        DateTimeOffset? publishedAt = DateTimeOffset.TryParse(published, CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal, out var time) ? time : null;
        // 上游卡片读 media_info.title / meta_info.name，种子标题另行保留；候选或否决目标不能借目标片名显示。
        var recognizedTitle = !conflicting &&
            !(context.TryGetProperty("media_info_is_target", out var target) && target.ValueKind == JsonValueKind.False) &&
            (Text(context, "match_status") is not { } match || match == "exact")
            ? media?.Title : null;
        if (string.IsNullOrWhiteSpace(recognizedTitle)) recognizedTitle = MetadataText(meta, "name");

        return new MoviePilotResource
        {
            Title = title!,
            RecognizedTitle = recognizedTitle,
            Description = Text(torrent, "description"),
            SiteName = Text(torrent, "site_name"),
            SiteId = Number(torrent, "site") is > 0 and var siteId ? siteId : null,
            Size = Long(torrent, "size"),
            Seeders = Math.Max(0, Number(torrent, "seeders") ?? 0),
            Peers = Math.Max(0, Number(torrent, "peers") ?? 0),
            Resolution = resolution,
            VideoCodec = MetadataText(meta, "video_encode"),
            // “质量”筛选对应前端 edition，不能把底层 resource_type 当成它。
            Edition = MetadataText(meta, "edition"),
            ReleaseGroup = MetadataText(meta, "resource_team"),
            WebSource = MetadataText(meta, "web_source"),
            ResourceType = MetadataText(meta, "resource_type"),
            ResourceEffect = MetadataText(meta, "resource_effect"),
            SeasonEpisode = MetadataText(meta, "season_episode"),
            Seasons = MoviePilotResourceGrouping.Numbers(meta, "season_list", "begin_season", "end_season"),
            Episodes = MoviePilotResourceGrouping.Numbers(meta, "episode_list", "begin_episode", "end_episode"),
            PageUrl = Text(torrent, "page_url"),
            PublishedText = published ?? Text(torrent, "date_elapsed"),
            PublishedAt = publishedAt,
            Promotion = Text(torrent, "volume_factor"),
            DownloadFactor = Factor(torrent, "downloadvolumefactor"),
            UploadFactor = Factor(torrent, "uploadvolumefactor"),
            FreeUntil = Text(torrent, "freedate") ?? Text(torrent, "freedate_diff"),
            HitAndRun = torrent.TryGetProperty("hit_and_run", out var hr) && hr.ValueKind == JsonValueKind.True,
            Labels = Labels(torrent),
            TorrentInfo = torrent.Clone(),
            MediaSource = source,
            MediaId = id,
            MediaType = exact ? selected!.Type : media?.Type,
            MediaInfo = snapshot,
            DownloadProblem = conflicting ? "资源未带回与所选来源、编号和类型一致的媒体信息，请重新搜索或在 MoviePilot 核对" : null
        };
    }

    /// <summary>一条 <c>MediaInfo</c> 拆成模型；没有标题的当噪声跳过 —— 一张没有名字的卡片没什么可显示的。</summary>
    private static MoviePilotMedia? ToMedia(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;

        var title = Text(item, "title");
        if (string.IsNullOrWhiteSpace(title)) return null;

        var source = Text(item, "media_source") ?? Text(item, "source");
        var id = Text(item, "media_id");
        if (string.IsNullOrWhiteSpace(id))
        {
            id = source switch
            {
                "themoviedb" => Text(item, "tmdb_id"),
                "douban" => Text(item, "douban_id"),
                "bangumi" => Text(item, "bangumi_id"),
                "anilist" => Text(item, "anilist_id"),
                "imdb" => Text(item, "imdb_id"),
                "tvdb" => Text(item, "tvdb_id"),
                _ => null
            };
        }

        return new MoviePilotMedia
        {
            Title = title!,
            Year = Number(item, "year"),
            Rating = Factor(item, "vote_average") is > 0 and <= 10 and var rating ? rating : null,
            Popularity = Factor(item, "popularity") is > 0 and var popularity ? popularity : null,
            Season = Number(item, "season") is >= 0 and var season ? season : null,
            Type = Text(item, "type"),
            Overview = Text(item, "overview"),
            PosterUrl = Text(item, "poster_path"),
            MediaSource = source,
            MediaId = id
        };
    }

    /// <summary>裸数组直接用；对象就从常见的几个键里找那一片数组。</summary>
    private static JsonElement? FindArray(JsonElement data)
    {
        if (data.ValueKind == JsonValueKind.Array) return data;

        if (data.ValueKind == JsonValueKind.Object)
            foreach (var key in (string[])["list", "items", "data", "results"])
                if (data.TryGetProperty(key, out var nested) && nested.ValueKind == JsonValueKind.Array)
                    return nested;

        return null;
    }

    /// <summary>一个字符串成员：字符串原样，数字取其文本（<c>media_id</c>、<c>year</c> 都可能以数字回来）。</summary>
    private static string? Text(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var value)) return null;

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() is { Length: > 0 } text ? text : null,
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    /// <summary>一个整数成员：数字直接取，字符串（如 <c>"2014"</c>）再试着解析一次。取不到就是 null。</summary>
    private static int? Number(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var value)) return null;

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), out var parsed) => parsed,
            _ => null
        };
    }

    private static double? Factor(JsonElement root, string name) =>
        double.TryParse(Text(root, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
        double.IsFinite(value) && value >= 0 ? value : null;

    private static string? MetadataText(JsonElement root, string name) =>
        Text(root, name)?.Trim() is { Length: > 0 } value ? value : null;

    private static IReadOnlyList<string> Labels(JsonElement torrent)
    {
        if (!torrent.TryGetProperty("labels", out var labels)) return [];
        if (labels.ValueKind == JsonValueKind.String)
            return (labels.GetString() ?? "").Split([',', '|'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (labels.ValueKind != JsonValueKind.Array) return [];
        return labels.EnumerateArray()
            .Select(label => label.ValueKind == JsonValueKind.String ? label.GetString() : Text(label, "name") ?? Text(label, "label"))
            .Where(label => !string.IsNullOrWhiteSpace(label))
            .Select(label => label!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>体积可能以浮点数回传；仅接受有限、非负且未越界的字节数。</summary>
    private static long Long(JsonElement root, string name)
    {
        if (!decimal.TryParse(Text(root, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ||
            number < 0 || number > long.MaxValue) return 0;
        return (long)number;
    }
}
