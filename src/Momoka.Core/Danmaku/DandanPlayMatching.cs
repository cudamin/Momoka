using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Momoka.Configuration;
using Momoka.Emby;

namespace Momoka.Danmaku;

/// <summary>弹弹play 搜索用的 TMDB 编号；<see cref="Type"/> 对应官方 <c>tmdbIdType</c>（0 电视剧，1 电影）。</summary>
public readonly record struct DandanPlayTmdbId(int Id, bool IsMovie)
{
    public int Type => IsMovie ? 1 : 0;
}

/// <summary>
/// 标题搜索不等于文件识别。优先用 TMDB 编号确认作品；按标题搜索时只自动接受唯一的精确标题，
/// 续季按标题里的季标记核对，特别篇留给手动选择。
/// </summary>
public static class DandanPlayMatching
{
    private static readonly Regex OrdinalSeason = new(@"([0-9]{1,2})(?:st|nd|rd|th)\s*Season",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ChineseSeason = new(@"第\s*([0-9]{1,2}|[一二三四五六七八九十]{1,3})\s*[季期部]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex EnglishSeason = new(
        @"(?<![A-Za-z0-9])(?:Season|Series|S)\s*([0-9]{1,2})(?=$|[^A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex TrailingYear = new(@"\s*[\(（\[【]\s*(?<year>(?:19|20)\d{2})\s*[\)）\]】]\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex JellyfinTmdbTag = new(@"\s*\{tmdbid=([0-9]+)\}\s*",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ExplicitSeasonEpisode = new(
        @"(?:^|[^A-Za-z0-9])S\s*\d{1,2}\s*E\s*\d{1,6}(?=$|[^A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ExplicitZeroSeason = new(
        @"(?:^|[^A-Za-z0-9])(?:S|Season|Series)\s*0+(?=$|[^A-Za-z0-9])|第\s*(?:0+|零+)\s*[季期部]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex[] SeasonPatterns = [OrdinalSeason, ChineseSeason, EnglishSeason];

    public static string Title(EmbyItem item) => WithoutTitleTag(item,
        item.Type == EmbyItemType.Episode && !string.IsNullOrWhiteSpace(item.SeriesName) ? item.SeriesName : item.Name);

    internal static string WithoutTitleTag(EmbyItem item, string title)
    {
        if (item.Source?.Connection.IsJellyfin != true || !JellyfinTmdbTag.IsMatch(title)) return title;
        // Jellyfin 标题可把编号和年份一起保留；去除这类年份，避免标题搜索误把年份当片名。
        return TrailingYear.Replace(WithoutJellyfinTmdbTags(title), "").Trim();
    }

    internal static int? JellyfinTaggedTitleYear(EmbyItem item, string title)
    {
        if (item.Source?.Connection.IsJellyfin != true || !JellyfinTmdbTag.IsMatch(title)) return null;
        var year = TrailingYear.Match(WithoutJellyfinTmdbTags(title)).Groups["year"];
        return year.Success && int.TryParse(year.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value : null;
    }

    private static string WithoutJellyfinTmdbTags(string title) => JellyfinTmdbTag.Replace(title, " ").Trim();

    public static string? EpisodeNumber(EmbyItem item) => item.Type == EmbyItemType.Episode
        && item.ParentIndexNumber is not 0 && item.IndexNumber is > 0
            ? item.IndexNumber.Value.ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>电影自己的 TMDB 编号。手动匹配缓存键只认结构化编号，不跟着标题标记改变。</summary>
    public static DandanPlayTmdbId? MovieTmdb(EmbyItem item, bool allowTitleTag = true) =>
        item.Type == EmbyItemType.Movie ? ReadTmdb(item, isMovie: true, allowTitleTag) : null;

    /// <summary>父剧条目的 TMDB 编号；不能拿单集条目自己的编号搜剧。</summary>
    public static DandanPlayTmdbId? SeriesTmdb(EmbyItem item) =>
        item.Type == EmbyItemType.Series ? ReadTmdb(item, isMovie: false, allowTitleTag: true) : null;

    private static DandanPlayTmdbId? ReadTmdb(EmbyItem item, bool isMovie, bool allowTitleTag)
    {
        // 字典比较器不由这里决定（服务器大小写可能不同），逐项忽略大小写找。
        var value = item.ProviderIds
            .FirstOrDefault(pair => string.Equals(pair.Key, "Tmdb", StringComparison.OrdinalIgnoreCase)).Value;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
            return new(id, isMovie);
        if (!allowTitleTag || item.Source?.Connection.IsJellyfin != true) return null;

        // Jellyfin 可能把媒体命名里的编号留在标题中，而不填 ProviderIds。只认一个有效标记。
        var tags = JellyfinTmdbTag.Matches(item.Name);
        if (tags.Count != 1) return null;
        value = tags[0].Groups[1].Value;
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0
            ? new(id, isMovie) : null;
    }

    /// <summary>
    /// TMDB 编号已经确认作品，标题不同（本地化译名）也接受；候选仍须唯一。续季先看季条目自己的正式片名
    /// （第 2 季可能叫「圣诞服女郎」，弹幕站也没有季号），再用标题里的季标记核对，
    /// 裸标题仍只认第一季，避免 S02E06 悄悄挂到第一季第六集。全剧目录没有服务端集号筛选，
    /// 必须从候选的剧集标题读到当前集号。特别篇不走自动匹配。
    /// </summary>
    public static DandanPlayEpisode? UniqueTmdbMatch(EmbyItem item, IReadOnlyList<DandanPlayEpisode> candidates,
        bool hasMore = false, string? seasonTitle = null, bool requireExplicitNumber = false, string? seriesTitle = null)
    {
        if (hasMore || !DanmakuMatchRules.CanAutoMatch(item)) return null;
        if (item.Type == EmbyItemType.Movie) return requireExplicitNumber ? null : Unique(candidates);
        var season = item.ParentIndexNumber!.Value;
        var title = DanmakuMatchRules.MatchTitle(item, seriesTitle);
        if (SeasonNumber(title) is { } titledSeason && titledSeason != season) return null;
        var episodes = candidates.Where(candidate => !HasInvalidSeasonMarker(candidate.AnimeTitle)
            && DanmakuMatchRules.Accepts(item, candidate, requireExplicitNumber));
        // 续作换名：季条目的正式片名就是作品名（「圣诞服女郎」= 第 2 季），候选不必写「第 N 季」。
        return UniqueSeasonWork(episodes, season, seasonTitle, title)
            ?? Unique(episodes.Where(candidate => SeasonAgrees(candidate, season)));
    }

    /// <summary>
    /// 季条目名对得上唯一一份候选时直接采用；季名是「第 2 季」这类通用名或一份都对不上时返回空，
    /// 调用方仍按季标记的老规则走。
    /// </summary>
    private static DandanPlayEpisode? UniqueSeasonWork(IEnumerable<DandanPlayEpisode> candidates, int season,
        string? seasonTitle, string seriesTitle)
    {
        if (!TrySeasonWorkTitle(seasonTitle, out var work, seriesTitle)) return null;
        var normalized = Normalize(work);
        // 候选自己写了季号时不接受别的季；没有季号的候选才是这一支要接的情形。
        return Unique(candidates.Where(candidate => SeasonCompatible(candidate.AnimeTitle, season)
            && CandidateWork(candidate.AnimeTitle) == normalized));
    }

    private static DandanPlayEpisode? Unique(IEnumerable<DandanPlayEpisode> candidates)
    {
        var groups = candidates.GroupBy(CandidateKey).ToArray();
        if (groups.Length != 1) return null;
        var episodes = groups[0].Select(candidate => candidate.EpisodeId).Distinct().ToArray();
        return episodes.Length == 1 ? groups[0].First() : null;
    }

    /// <summary>
    /// 季条目自己的名字。续作经常换一个正式片名（第 2 季叫「青春猪头少年不会梦到圣诞服女郎」），
    /// 弹幕站的作品也用这个名字，季号标记反而不存在。纯「第 2 季」「Season 2」这类通用名不算片名。
    /// </summary>
    public static bool TrySeasonWorkTitle(string? seasonName, out string title, string? seriesTitle = null)
    {
        title = "";
        if (string.IsNullOrWhiteSpace(seasonName)) return false;
        var name = seasonName.Trim();
        if (SeasonNumber(name) is not null)
        {
            // 带季标记的季名：去掉标记后还剩字才算正式片名，「第 2 季」只剩空。
            if (!TrySplitSeason(name, out var baseTitle, out _)) return false;
            name = baseTitle;
        }
        name = DanmakuMatchRules.WorkTitle(name);
        // 「作品名 Season 2」剥掉季号后与系列同名，不能用这个裸标题来证明候选属于第二季。
        if (name.Length < 2 || seriesTitle is not null && Normalize(name) == CandidateWork(seriesTitle)) return false;
        title = name;
        return true;
    }

    /// <summary>候选的作品名：去掉季标记、年份、方括号标签与平台后缀，只留作品本身。</summary>
    private static string CandidateWork(string candidateTitle) =>
        Normalize(DanmakuMatchRules.WorkTitle(
            TrySplitSeason(candidateTitle, out var baseTitle, out _) ? baseTitle : candidateTitle));

    /// <summary>候选没写季号时不算反证；写了就必须和当前季一致。</summary>
    private static bool SeasonCompatible(string title, int season) => SeasonNumber(title) is not { } marked
        || marked == season;

    /// <summary>
    /// 编号通道已经确认作品，优先按 AnimeId 归并同一作品的平台行；缺失编号时才退回完整标题。
    /// 只按去标点标题会把《工作细胞》与《工作细胞!!》并成一组。
    /// </summary>
    private static string CandidateKey(DandanPlayEpisode candidate) => candidate.AnimeId > 0
        ? "id:" + candidate.AnimeId.ToString(CultureInfo.InvariantCulture)
        : "title:" + Normalize(candidate.AnimeTitle);

    private static bool SeasonAgrees(DandanPlayEpisode candidate, int season) =>
        (SeasonNumber(candidate.AnimeTitle) ?? DanmakuMatchRules.ExplicitEpisodeSeason(candidate.EpisodeTitle) ?? 1) == season;

    public static DandanPlayEpisode? UniqueMatch(EmbyItem item, IReadOnlyList<DandanPlayEpisode> candidates,
        bool hasMore = false, string? seriesTitle = null, string? seasonTitle = null, bool requireExplicitNumber = false)
    {
        // 官方 hasMore 或本地截断表示还有未见候选，当前页的一项不能证明唯一。
        if (hasMore) return null;
        var title = DanmakuMatchRules.MatchTitle(item, seriesTitle);
        if (item.Type != EmbyItemType.Episode)
        {
            if (item.Type != EmbyItemType.Movie || requireExplicitNumber) return null;
            var normalizedTitle = Normalize(title);
            var movieMatches = candidates.Where(candidate => Normalize(candidate.AnimeTitle) == normalizedTitle).ToArray();
            return movieMatches.Length == 1 ? movieMatches[0] : null;
        }

        var season = item.ParentIndexNumber ?? 0;
        if (season < 1 || item.IndexNumber is not > 0) return null;
        // 续作换名时片名搜索只搜得到上一季的作品名，季条目名才是这一季的作品名。
        var episodes = candidates.Where(candidate => !HasInvalidSeasonMarker(candidate.AnimeTitle)
            && DanmakuMatchRules.Accepts(item, candidate, requireExplicitNumber));
        if (UniqueSeasonWork(episodes, season, seasonTitle, title) is { } bySeasonName) return bySeasonName;
        // 一套 SeriesName 经常覆盖多季；相同标题的 S02E06 不能悄悄挂到第一季第六集。
        var seasonOfSeries = SeasonNumber(title);
        var normalizedSeriesTitle = Normalize(title);
        var matches = episodes
            .Where(candidate => SameSeason(candidate, normalizedSeriesTitle, season, seasonOfSeries))
            .ToArray();
        // 长篇连载常按篇章拆成独立作品行（「凡人修仙传 慕兰之战」），行名是系列名加篇章名、没有季标记，
        // 集号却是全剧连续编号。只有第一季、候选写出当前集号且这一行唯一时才认，避免挂到别的篇章。
        if (matches.Length == 0 && seasonOfSeries is null && season == 1 && item.IndexNumber is { } number)
            matches = [.. episodes.Where(candidate => SameWorkArc(candidate, normalizedSeriesTitle, number))
                .DistinctBy(candidate => candidate.EpisodeId)];
        return matches.Length == 1 ? matches[0] : null;
    }

    /// <summary>
    /// 系列名 + 篇章名的作品行是否就是当前集：篇章名本身不能带季／特别篇等另起编号的标记，
    /// 剧集标题必须明确写出与当前集相同的集号。两个篇章同集号时调用方会因不唯一而放弃。
    /// </summary>
    private static bool SameWorkArc(DandanPlayEpisode candidate, string normalizedSeriesTitle, int episode)
    {
        if (DanmakuMatchRules.ExplicitEpisodeNumber(candidate.EpisodeTitle) != episode) return false;
        if (HasInvalidSeasonMarker(candidate.AnimeTitle) || SeasonNumber(candidate.AnimeTitle) is not null
            || candidate.AnimeTitle.Contains('季')
            || candidate.AnimeTitle.Contains("Season", StringComparison.OrdinalIgnoreCase)) return false;
        var work = Normalize(DanmakuMatchRules.WorkTitle(candidate.AnimeTitle));
        return work.Length > normalizedSeriesTitle.Length
            && work.StartsWith(normalizedSeriesTitle, StringComparison.Ordinal);
    }

    internal static bool HasInvalidSeasonMarker(string? title) =>
        !string.IsNullOrWhiteSpace(title)
        && (ExplicitSeasonEpisode.IsMatch(title) || ExplicitZeroSeason.IsMatch(title));

    /// <summary>标题里明确写出的季号；没有季标记时返回 null，不把「没有」当成第一季。</summary>
    public static int? SeasonNumber(string? title) =>
        !string.IsNullOrWhiteSpace(title) && TrySplitSeason(title, out _, out var season) ? season : null;

    private static bool SameSeason(DandanPlayEpisode candidate, string seriesTitle, int season, int? seasonOfSeries)
    {
        var normalized = Normalize(candidate.AnimeTitle);
        if (normalized == seriesTitle)
        {
            // 同名先核对作品和剧集的季标记，两处都没有时只认第一季。
            return seasonOfSeries is { } pinned ? pinned == season : SeasonAgrees(candidate, season);
        }
        if (seasonOfSeries is not null) return false;
        return TrySplitSeason(candidate.AnimeTitle, out var baseTitle, out var candidateSeason)
            && candidateSeason == season
            && Normalize(baseTitle) == seriesTitle;
    }

    internal static bool TrySplitSeason(string title, out string baseTitle, out int season)
    {
        baseTitle = "";
        season = 0;
        foreach (var pattern in SeasonPatterns)
        {
            var match = pattern.Match(title);
            if (!match.Success || !TrySeasonValue(match.Groups[1].Value, out season)) continue;
            baseTitle = Clean(title.Remove(match.Index, match.Length));
            return true;
        }
        return false;
    }

    private static bool TrySeasonValue(string value, out int season)
    {
        season = 0;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            season = number;
            return number is >= 1 and <= 99;
        }
        var ten = value.IndexOf('十');
        if (ten < 0)
        {
            if (value.Length != 1 || !TryDigit(value[0], out number)) return false;
            season = number;
            return number is >= 1 and <= 9;
        }
        if (value.Length > ten + 2) return false;
        var tens = ten == 0 ? 1 : TryDigit(value[0], out var digit) ? digit : -1;
        var ones = ten == value.Length - 1 ? 0 : TryDigit(value[ten + 1], out var tail) ? tail : -1;
        if (tens < 1 || ones < 0) return false;
        season = tens * 10 + ones;
        return season is >= 10 and <= 99;
    }

    private static bool TryDigit(char value, out int number)
    {
        number = value switch
        {
            '一' => 1,
            '二' => 2,
            '三' => 3,
            '四' => 4,
            '五' => 5,
            '六' => 6,
            '七' => 7,
            '八' => 8,
            '九' => 9,
            _ => -1,
        };
        return number > 0;
    }

    private static string Clean(string value)
    {
        value = TrailingYear.Replace(value, "");
        return value.Trim(' ', '\t', '-', '—', '–', '_', ':', '：', '·', '(', ')', '（', '）', '[', ']', '【', '】');
    }

    private static string Normalize(string value) => new(value.Normalize(NormalizationForm.FormKC)
        .Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    public static bool CanRender(MpvSettings settings) => settings.Backend == MpvBackendKind.BuiltInLibMpv;

    public static bool IsConfigured(AppSettings settings) => settings.Danmaku.Enabled && CanRender(settings.Mpv);
}
