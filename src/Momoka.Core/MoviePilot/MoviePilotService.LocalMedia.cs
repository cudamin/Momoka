using System.Globalization;
using System.Text.Json;

namespace Momoka.MoviePilot;

public sealed partial class MoviePilotService
{
    /// <summary>把当前连接的搜索候选及人工指定季集解析为可供本机整理使用的资料。</summary>
    public async Task<MoviePilotLocalRecognition> ResolveLocalMediaAsync(MoviePilotMedia media, int? season, int? episode, CancellationToken cancellationToken = default, string? episodeGroup = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var identity = RequireResultConnection(media.ConnectionStamp);
        if (!IsValidLocalMediaCandidate(media)) throw new MoviePilotException("请选择具有有效身份的电影或电视剧候选");
        media = media with { MediaSource = LocalMediaSource(media.MediaSource!) };
        if (media.Type == "电影" ? season is not null || episode is not null : season is not (>= 0 and <= 10000) || episode is not (>= 1 and <= 10000))
            throw new MoviePilotException("电影不使用季集编号；电视剧必须填写明确的单季单集编号");
        if (media.Type == "电视剧" && !string.Equals(media.MediaSource, "themoviedb", StringComparison.OrdinalIgnoreCase))
            throw new MoviePilotException("当前只支持通过 TMDB 核对电视剧单集身份；此来源无法验证单集编号，请改用 TMDB 候选后再入库");
        var detail = await MediaDetailAsync(media, cancellationToken).ConfigureAwait(false);
        CheckIdentity(identity, cancellationToken);
        RequireResultConnection(media.ConnectionStamp);
        var result = new MoviePilotLocalRecognition { Detail = detail, Season = season, Episode = episode };
        if (media.Type != "电视剧") return await WithPeopleAsync(result, cancellationToken).ConfigureAwait(false);

        var group = episodeGroup?.Trim() ?? "";
        var requestedSeason = season ?? throw new MoviePilotException("电视剧必须填写明确的季集编号");
        var requestedEpisode = episode ?? throw new MoviePilotException("电视剧必须填写明确的季集编号");
        var episodeData = await ResolveEpisodeDataAsync(media, requestedSeason, requestedEpisode, group, identity, cancellationToken).ConfigureAwait(false);
        var resolvedSeason = MoviePilotSubscription.Number(episodeData, "season_number") ?? requestedSeason;
        var resolvedEpisode = MoviePilotSubscription.Number(episodeData, "episode_number") ?? requestedEpisode;
        var episodeId = MoviePilotSubscription.Text(episodeData, "id");
        if (!LocalNumericId(episodeId))
            throw new MoviePilotException("MoviePilot 单集资料缺少有效的单集 ID，不能生成可信的单集 NFO");
        result = result with
        {
            Season = resolvedSeason,
            Episode = resolvedEpisode,
            EpisodeId = episodeId,
            EpisodeTitle = LocalOptionalText(episodeData, "name"),
            EpisodeOverview = LocalOptionalText(episodeData, "overview"),
            EpisodeAirDate = LocalOptionalText(episodeData, "air_date"),
            EpisodeImageUrl = LocalEpisodeImage(LocalOptionalText(episodeData, "still_path"), detail)
        };
        return await WithPeopleAsync(result, cancellationToken).ConfigureAwait(false);

        async Task<MoviePilotLocalRecognition> WithPeopleAsync(MoviePilotLocalRecognition recognition, CancellationToken token)
        {
            if (!string.Equals(media.MediaSource, "themoviedb", StringComparison.OrdinalIgnoreCase)) return recognition;
            try
            {
                var people = await MediaPeopleAsync(detail.Media, token).ConfigureAwait(false);
                CheckIdentity(identity, token);
                RequireResultConnection(media.ConnectionStamp);
                // 仅本机元数据限制非导演头像成本；导演可能位于长演员列表之后，仍独立保留。
                var directors = people.Where(person => string.Equals(person.Job, "Director", StringComparison.OrdinalIgnoreCase));
                var actors = people.Where(person => !string.Equals(person.Job, "Director", StringComparison.OrdinalIgnoreCase)).Take(30);
                return recognition with { People = actors.Concat(directors).ToArray() };
            }
            catch (OperationCanceledException) { throw; }
            catch (MoviePilotException) { return recognition; }
        }
    }

    /// <summary>
    /// 仅把文件名及相对目录文本交给 MP 识别，不要求 MP 可见文件，不调用整理或刮削写入接口。
    /// </summary>
    public async Task<MoviePilotLocalRecognition> RecognizeLocalFileAsync(string fileNameOrContext, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var context = fileNameOrContext?.Trim() ?? "";
        if (context.Length == 0) throw new MoviePilotException("请先选择要识别的影视文件");
        // MoviePilot v3 @ 5cea0898 的 app/api/endpoints/media.py::_build_recognize_metainfo
        // 只在输入有路径分隔符、媒体扩展名且不是 URL 时才走 MetaInfoPath。根目录文件名须带 ./。
        if (!context.Contains('/') && !context.Contains('\\')) context = "./" + context;
        var identity = CaptureIdentity();
        var stamp = TransferConnectionStamp(identity);
        var path = "media/recognize?title=" + Uri.EscapeDataString(context);
        var data = await CallAsync((address, token, client) => client.GetAsync(address, token, path, cancellationToken),
            cancellationToken, identity).ConfigureAwait(false);
        CheckIdentity(identity, cancellationToken);
        var meta = MoviePilotSubscription.Member(data, "meta_info");
        var info = MoviePilotSubscription.Member(data, "media_info");
        // 上游同文件 recognize 在无媒体命中时仍返回 MetaBase.to_dict()；只保留用于人工校正的安全投影。
        if (meta.ValueKind == JsonValueKind.Object && info.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            throw new MoviePilotLocalUnrecognizedException(LocalParsedMetadata(meta));
        if (meta.ValueKind != JsonValueKind.Object || info.ValueKind != JsonValueKind.Object)
            throw new MoviePilotException("MoviePilot 未识别到有效的电影或电视剧，请核对文件名后重新识别");
        var media = MoviePilotMediaParser.Parse(JsonSerializer.SerializeToElement(new[] { info })).SingleOrDefault();
        if (media is null || !IsValidLocalMediaCandidate(media))
            throw new MoviePilotException("MoviePilot 未识别到有效的电影或电视剧，请核对文件名后重新识别");
        media = media with { MediaSource = LocalMediaSource(media.MediaSource!), ConnectionStamp = stamp };
        ValidateLocalParsedIdentity(meta, media);
        int? season = null;
        int? episode = null;
        if (media.Type == "电视剧")
        {
            season = LocalSingleNumber(meta, "begin_season", "end_season", "season_list", "total_season", 0, "季");
            episode = LocalSingleNumber(meta, "begin_episode", "end_episode", "episode_list", "total_episode", 1, "集");
            // MoviePilot 的 episode_group 会重编号集数；ResolveLocalMediaAsync 会以组内编号定位
            // 单集，再用该集的 TMDB id 映射回原始季集，最终只把原始坐标交给本机 NFO。
        }
        RequireResultConnection(stamp);
        var episodeGroup = MoviePilotSubscription.Text(meta, "episode_group").Trim();
        var result = await ResolveLocalMediaAsync(media, season, episode, cancellationToken, episodeGroup).ConfigureAwait(false);
        CheckIdentity(identity, cancellationToken);
        RequireResultConnection(stamp);
        return result;
    }

    private async Task<JsonElement> ResolveEpisodeDataAsync(MoviePilotMedia media, int groupSeason, int groupEpisode, string episodeGroup, SessionIdentity identity, CancellationToken cancellationToken)
    {
        var path = "tmdb/" + Uri.EscapeDataString(media.MediaId!) + "/" + groupSeason.ToString(CultureInfo.InvariantCulture);
        if (episodeGroup.Length > 0) path += "?episode_group=" + Uri.EscapeDataString(episodeGroup);
        var grouped = await CallAsync((address, token, client) => client.GetAsync(address, token, path, cancellationToken),
            cancellationToken, identity).ConfigureAwait(false);
        CheckIdentity(identity, cancellationToken);
        RequireResultConnection(media.ConnectionStamp);
        if (grouped.ValueKind != JsonValueKind.Array)
            throw new MoviePilotException("MoviePilot 未返回有效的单集资料，请重新识别");
        var matches = grouped.EnumerateArray().Where(item => MoviePilotSubscription.Number(item, "episode_number") == groupEpisode).ToArray();
        if (matches.Length != 1)
            throw new MoviePilotException("MoviePilot 未返回唯一的剧集组单集资料，请核对季集编号后重新识别");
        var groupedEpisode = matches[0];
        var episodeId = MoviePilotSubscription.Text(groupedEpisode, "id");
        var originalSeason = MoviePilotSubscription.Number(groupedEpisode, "season_number");
        if (!LocalNumericId(episodeId) || originalSeason is not (>= 0 and <= 10000))
            throw new MoviePilotException("MoviePilot 剧集组资料缺少可信的 TMDB 单集身份，不能自动入库");
        var showId = MoviePilotSubscription.Text(groupedEpisode, "show_id");
        if (showId.Length > 0 && showId != media.MediaId)
            throw new MoviePilotException("MoviePilot 剧集组单集身份与电视剧不匹配，不能自动入库");
        if (episodeGroup.Length == 0)
        {
            if (MoviePilotSubscription.Number(groupedEpisode, "season_number") != groupSeason)
                throw new MoviePilotException("MoviePilot 未返回唯一且季集一致的单集资料，请核对季集编号后重新识别");
            return groupedEpisode;
        }

        var originalPath = "tmdb/" + Uri.EscapeDataString(media.MediaId!) + "/" + originalSeason.Value.ToString(CultureInfo.InvariantCulture);
        var original = await CallAsync((address, token, client) => client.GetAsync(address, token, originalPath, cancellationToken),
            cancellationToken, identity).ConfigureAwait(false);
        CheckIdentity(identity, cancellationToken);
        RequireResultConnection(media.ConnectionStamp);
        if (original.ValueKind != JsonValueKind.Array)
            throw new MoviePilotException("MoviePilot 未返回有效的原始季集资料，不能自动入库");
        var originals = original.EnumerateArray().Where(item => MoviePilotSubscription.Text(item, "id") == episodeId).ToArray();
        if (originals.Length != 1 || MoviePilotSubscription.Number(originals[0], "season_number") != originalSeason
            || MoviePilotSubscription.Number(originals[0], "episode_number") is not (> 0 and <= 10000))
            throw new MoviePilotException("MoviePilot 剧集组无法唯一映射到原始季集，不能自动入库");
        return originals[0];
    }

    /// <summary>检查本机整理可安全解析的 MoviePilot 影视候选身份，不依赖服务连接或 UI 状态。</summary>
    public static bool IsValidLocalMediaCandidate(MoviePilotMedia? media)
    {
        if (media is null || media.Type is not ("电影" or "电视剧") || !media.CanSubscribe) return false;
        var source = LocalMediaSource(media.MediaSource!);
        var id = media.MediaId!;
        // MoviePilot v3 @ 5cea0898 app/schemas/types.py::MediaSource：首字母及开放插件标识。
        if (source.Length is 0 or > 64 || source[0] is < 'a' or > 'z'
            || !source.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-')) return false;
        return source switch
        {
            "musicbrainz" or "theaudiodb" or "doubanmusic" => false,
            "themoviedb" or "douban" or "bangumi" or "anilist" or "tvdb" => LocalNumericId(id),
            "imdb" => id.StartsWith("tt", StringComparison.Ordinal) && LocalNumericId(id[2..]),
            _ => id.Length is > 0 and <= 256 && !id.Any(char.IsWhiteSpace) && !id.Any(char.IsControl)
        };
    }

    private static bool LocalNumericId(string id) => id.Length is > 0 and <= 20 && id.All(char.IsAsciiDigit) && id.Any(character => character != '0');

    private static string LocalMediaSource(string source) => source.Trim().ToLowerInvariant() switch
    {
        "tmdb" => "themoviedb",
        "audio_db" => "theaudiodb",
        "douban_music" => "doubanmusic",
        var normalized => normalized
    };

    private static MoviePilotLocalParsedMetadata LocalParsedMetadata(JsonElement meta)
    {
        // MetaBase.to_dict 的 name 是处理后的片名；title/org_string 可能含路径，不作为显示回退。
        var name = MoviePilotSubscription.Member(meta, "name") is { ValueKind: JsonValueKind.String } value ? value.GetString() ?? "" : "";
        if (name.Length > 512 || name.Any(char.IsControl)) name = "";
        name = name.Trim();
        if (name.Contains('/') || name.Contains('\\')
            || (name.Length >= 2 && char.IsAsciiLetter(name[0]) && name[1] == ':')
            || Uri.TryCreate(name, UriKind.Absolute, out _)) name = "";
        var type = MoviePilotSubscription.Text(meta, "type");
        if (type is not ("电影" or "电视剧")) type = "";
        var yearText = MoviePilotSubscription.Text(meta, "year").Trim();
        int? year = int.TryParse(yearText, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedYear)
            && parsedYear is >= 1800 and <= 9999 ? parsedYear : null;
        int? season = null;
        int? episode = null;
        // 剧集组坐标尚未核对原始季集，不把它们预填为原始 TMDB 编号。
        if (type == "电视剧" && MoviePilotSubscription.Text(meta, "episode_group").Trim().Length == 0)
        {
            try
            {
                season = LocalSingleNumber(meta, "begin_season", "end_season", "season_list", "total_season", 0, "季");
                episode = LocalSingleNumber(meta, "begin_episode", "end_episode", "episode_list", "total_episode", 1, "集");
            }
            catch (MoviePilotException)
            {
                // 只保留明确单季单集；范围、冲突及缺字段交给人工填写，不保留首季或首集。
                season = null;
                episode = null;
            }
        }
        return new() { Title = name, MediaType = type, Year = year, Season = season, Episode = episode };
    }

    private static void ValidateLocalParsedIdentity(JsonElement meta, MoviePilotMedia media)
    {
        var source = LocalMediaSource(MoviePilotSubscription.Text(meta, "media_source"));
        var id = MoviePilotSubscription.Text(meta, "media_id");
        var type = MoviePilotSubscription.Text(meta, "type");
        if ((source.Length > 0 && !string.Equals(source, media.MediaSource, StringComparison.OrdinalIgnoreCase))
            || (id.Length > 0 && id != media.MediaId) || (type.Length > 0 && type != "未知" && type != media.Type))
            throw new MoviePilotException("文件解析信息与 MoviePilot 媒体身份不匹配，请核对文件名后重新识别");
    }

    private static int LocalSingleNumber(JsonElement meta, string beginName, string endName, string listName, string totalName, int minimum, string label)
    {
        var numbers = new List<int>();
        var begin = MoviePilotSubscription.Member(meta, beginName);
        Add(begin);
        Add(MoviePilotSubscription.Member(meta, endName));
        var list = MoviePilotSubscription.Member(meta, listName);
        if (list.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 1) Reject();
            foreach (var value in list.EnumerateArray())
            {
                if (value.ValueKind == JsonValueKind.Null) Reject();
                Add(value);
            }
        }
        var total = MoviePilotSubscription.Member(meta, totalName);
        if (total.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)
            && (!int.TryParse(MoviePilotSubscription.Scalar(total), NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count is < 0 or > 1)) Reject();
        if (numbers.Count == 0 || numbers.Distinct().Count() != 1) Reject();
        if (begin.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null && (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)) Reject();
        return numbers[0];

        void Add(JsonElement value)
        {
            if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return;
            if (!int.TryParse(MoviePilotSubscription.Scalar(value), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                || number < minimum || number > 10000) Reject();
            numbers.Add(number);
        }
        void Reject() => throw new MoviePilotException($"文件的{label}编号缺失、冲突或包含范围；首版仅支持明确的单季单集，请核对文件名后重新识别");
    }

    private static string? LocalOptionalText(JsonElement data, string name) =>
        MoviePilotSubscription.Text(data, name).Trim() is { Length: > 0 } value ? value : null;

    private static string? LocalEpisodeImage(string? image, MoviePilotMediaDetail detail)
    {
        if (image is null || !image.StartsWith('/')) return image;
        // 上游 TMDB 图片域名可配置；优先沿用已核对作品图片的域名及大小路径。
        foreach (var artwork in new[] { detail.Media.PosterUrl, detail.Media.BackdropUrl })
        {
            if (!Uri.TryCreate(artwork, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) continue;
            var marker = uri.AbsolutePath.IndexOf("/t/p/", StringComparison.Ordinal);
            if (marker < 0) continue;
            var sizeEnd = uri.AbsolutePath.IndexOf('/', marker + 5);
            if (sizeEnd >= 0) return uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath[..sizeEnd] + image;
        }
        return MoviePilotMediaDetail.Image(image);
    }
}
