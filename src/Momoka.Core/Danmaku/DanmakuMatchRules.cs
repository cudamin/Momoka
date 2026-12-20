using System.Text.RegularExpressions;
using Momoka.Emby;

namespace Momoka.Danmaku;

/// <summary>弹弹play 搜索用的 TMDB 编号；<see cref="Type"/> 对应官方 <c>tmdbIdType</c>（0 电视剧，1 电影）。</summary>
public readonly record struct DandanPlayTmdbId(int Id, bool IsMovie)
{
    public int Type => IsMovie ? 1 : 0;
}

/// <summary>
/// 弹弹play 与 danmu_api 的全部自动匹配判定：TMDB 编号、Jellyfin 标题标签、季集与候选确认、
/// 续季片名核对以及长篇连载篇章匹配，共用同一份标题归一化与篇章前缀逻辑。
/// </summary>
public static class DanmakuMatchRules
{
    private static readonly Regex ChineseEpisode = new(@"第\s*(?<episode>\d{1,6})\s*[集话話期]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LatinEpisode = new(@"(?:^|[\s\[【(（])(?:EP?|Episode)\s*(?<episode>\d{1,6})(?=$|[\s\]】)）.,，。:：-])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex SeasonEpisode = new(@"(?:^|[^0-9A-Za-z])S(?<season>\d{1,2})\s*E(?<episode>\d{1,6})(?=$|[^0-9])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex PlatformSuffix = new(@"\s*from\s+(\S+)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex BracketedTag = new(@"[\(（\[【][^\)）\]】]*[\)）\]】]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex YearTag = new(@"[\(（\[【]\s*((?:19|20)\d{2})\s*[\)）\]】]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ExtraOrPreview = new(
        @"预告(?:片|版|篇|PV|\d|$|[\s\]】)）.,，。:：\-_/])"
        + @"|抢先看|先导片|宣传片|幕后花絮|精彩花絮|精彩看点|片花"
        + @"|(?:^|[\s\[【(（集话話期\d\-_/])(?:先导|花絮|彩蛋|幕后|特辑|番外|特别篇|总集篇)(?=$|[\s\]】)）.,，。:：\-_/\d篇片版])"
        + @"|(?:^|[\s\[【(（集话話期\-_/])(?:PV|CM|SP|OVA|OAD|Preview|Trailer|Teaser)(?=$|[\s\]】)）.,，。:：\-_/\d])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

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

    public static bool CanAutoMatch(EmbyItem item) => item.Type switch
    {
        EmbyItemType.Movie => true,
        // 续季也自动匹配；季号只用来核对候选，特别篇（第 0 季）仍留给手动选择。
        EmbyItemType.Episode => item.ParentIndexNumber is >= 1 && item.IndexNumber is > 0,
        _ => false
    };

    public static string MatchFileName(EmbyItem item, int? seriesYear = null, string? seriesTitle = null)
    {
        var taggedTitle = item.Type == EmbyItemType.Episode && !string.IsNullOrWhiteSpace(item.SeriesName)
            ? item.SeriesName
            : item.Type == EmbyItemType.Episode && !string.IsNullOrWhiteSpace(seriesTitle) ? seriesTitle : item.Name;
        var title = MatchTitle(item, seriesTitle).Trim();
        // 单集的 ProductionYear 是这一集的播出年；连载多年的动画要拿整部剧的首播年去匹配，否则续集匹配不到。
        var productionYear = item.Type == EmbyItemType.Episode && seriesYear is > 0
            ? seriesYear
            : item.ProductionYear;
        var yearValue = item.Type == EmbyItemType.Episode
            ? seriesYear is > 0 ? seriesYear : JellyfinTaggedTitleYear(item, taggedTitle) ?? productionYear
            : productionYear is > 0 ? productionYear : item.PremiereDate?.Year
                ?? JellyfinTaggedTitleYear(item, taggedTitle);
        var year = yearValue is > 0
            ? $" ({yearValue.Value.ToString(CultureInfo.InvariantCulture)})"
            : "";
        if (item.Type != EmbyItemType.Episode) return $"{title}{year}";
        var season = item.ParentIndexNumber ?? 0;
        var episode = item.IndexNumber ?? 0;
        return $"{title}{year} S{season:00}E{episode:00}";
    }

    /// <summary>候选年份核对使用同一来源：元数据年份优先，Jellyfin 编号标题的年份仅作缺值回退。</summary>
    public static int? ReferenceYear(EmbyItem item, int? seriesYear = null, string? seriesTitle = null)
    {
        if (item.Type == EmbyItemType.Episode)
        {
            if (seriesYear is > 0) return seriesYear;
            return TaggedYear(seriesTitle) ?? TaggedYear(item.SeriesName) ?? TaggedYear(item.Name);

            int? TaggedYear(string? title) => string.IsNullOrWhiteSpace(title)
                ? null : JellyfinTaggedTitleYear(item, title);
        }

        if (item.ProductionYear is > 0) return item.ProductionYear;
        if (item.PremiereDate is { } premiere && premiere.Year > 0) return premiere.Year;
        return seriesYear is > 0 ? seriesYear : JellyfinTaggedTitleYear(item, item.Name);
    }

    /// <summary>
    /// 匹配用的作品名。单集缺 <see cref="EmbyItem.SeriesName"/>（飞牛详情只给集名）时借所属剧名，
    /// 避免拿「第 1 集」这类集名去搜索；已有剧名的单集与电影仍用条目自己的标题。
    /// </summary>
    public static string MatchTitle(EmbyItem item, string? seriesTitle = null) =>
        item.Type == EmbyItemType.Episode && string.IsNullOrWhiteSpace(item.SeriesName)
            && !string.IsNullOrWhiteSpace(seriesTitle)
                ? WithoutTitleTag(item, seriesTitle.Trim())
                : Title(item);

    /// <summary>danmu_api 文件名匹配：续季（季 ≥ 2）时需要候选明确写出同季的集号。</summary>
    public static bool Accepts(EmbyItem item, DandanPlayEpisode? match, bool requireExplicitNumber = false)
    {
        if (match is null) return false;
        if (item.Type != EmbyItemType.Episode) return item.Type == EmbyItemType.Movie && !requireExplicitNumber;
        if (item.IndexNumber is not > 0) return false;
        if (IsExtraOrPreview(match.EpisodeTitle)) return false;
        var marker = EpisodeMarker(match.EpisodeTitle);
        if (!marker.Success) return !requireExplicitNumber;
        return Number(marker.Groups["episode"]) == item.IndexNumber
            && (!marker.Groups["season"].Success || Number(marker.Groups["season"]) == item.ParentIndexNumber);
    }

    /// <summary>识别预告、花絮、PV、番外等非正片条目，避免与同集号的正片混淆。</summary>
    public static bool IsExtraOrPreview(string? title) =>
        !string.IsNullOrWhiteSpace(title) && ExtraOrPreview.IsMatch(title);

    /// <summary>只认标题里明确写出的集号；没有写就不拿它当反证。</summary>
    public static int? ExplicitEpisodeNumber(string? title) => Number(EpisodeMarker(title).Groups["episode"]);

    internal static int? ExplicitEpisodeSeason(string title) => Number(SeasonEpisode.Match(title).Groups["season"]);

    private static Match EpisodeMarker(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return Match.Empty;
        var match = SeasonEpisode.Match(title);
        if (!match.Success) match = ChineseEpisode.Match(title);
        if (!match.Success) match = LatinEpisode.Match(title);
        return match;
    }

    private static int? Number(Group digits) =>
        digits.Success && int.TryParse(digits.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && number > 0 ? number : null;

    /// <summary>
    /// danmu_api 搜索结果的作品名形如「工作细胞(2018)【日番】from bilibili」。
    /// 去掉平台后缀、年份与方括号标签后，用于和当前剧名比较。
    /// </summary>
    public static string WorkTitle(string? animeTitle) =>
        BracketedTag.Replace(PlatformSuffix.Replace(animeTitle ?? "", ""), " ").Trim();

    private static int? WorkYear(string? animeTitle)
    {
        var match = YearTag.Match(animeTitle ?? "");
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            ? year : null;
    }

    private static int? CandidateYear(DandanPlayEpisode candidate) =>
        WorkYear(candidate.AnimeTitle)
        ?? (DanmakuAirDate.TryParse(candidate.AirDate, out var date) ? date.Year : null);

    /// <summary>danmu_api 常把同一作品拆成多个平台行；只有同作品同季才算可替换的候选。</summary>
    public static bool SameWork(EmbyItem item, DandanPlayEpisode candidate, int? seriesYear,
        string? seriesTitle = null, string? seasonTitle = null)
    {
        if (item.Type == EmbyItemType.Episode && HasInvalidSeasonMarker(candidate.AnimeTitle))
            return false;
        var season = item.ParentIndexNumber ?? 0;
        var sequel = item.Type == EmbyItemType.Episode && season > 1;
        // 日期只作年份证据。剧集不能早于剧首播，也不可能在所播单集之后才首播。
        var airingYear = item.ProductionYear is > 0 ? item.ProductionYear : item.PremiereDate?.Year;
        var referenceYear = ReferenceYear(item, seriesYear, seriesTitle);
        if (CandidateYear(candidate) is { } year)
        {
            if (referenceYear is > 0 && (sequel ? year < referenceYear : year != referenceYear)) return false;
            if (item.Type == EmbyItemType.Episode && airingYear is > 0
                && airingYear >= referenceYear.GetValueOrDefault() && year > airingYear) return false;
        }

        var candidateTitle = candidate.AnimeTitle;
        var series = MatchTitle(item, seriesTitle);
        var episodeSeason = item.Type == EmbyItemType.Episode ? ExplicitEpisodeSeason(candidate.EpisodeTitle) : null;
        if (episodeSeason is not null && episodeSeason != season) return false;
        var candidateHasSeason = episodeSeason is not null;
        if (item.Type == EmbyItemType.Episode)
        {
            // 季号可能写在括号中。先核对并剥离季标记，之后的标题清理不能抹掉错误季号。
            if (TrySplitSeason(candidateTitle, out var candidateBase, out var candidateSeason))
            {
                if (candidateSeason != season) return false;
                candidateTitle = candidateBase;
                candidateHasSeason = true;
            }
            if (TrySplitSeason(series, out var seriesBase, out var seriesSeason))
            {
                if (seriesSeason != season) return false;
                series = seriesBase;
            }
        }

        // 续作换名（第 2 季叫「圣诞服女郎」）：季条目的片名就是这一季的作品名，候选可以不带季标记，
        // 但若候选显式写了季号，上面必须先确认与当前季一致。
        if (item.Type == EmbyItemType.Episode && TrySeasonWorkTitle(seasonTitle, out var seasonWork, series)
            && Normalize(WorkTitle(candidateTitle)) == Normalize(seasonWork)) return true;

        if (sequel && !candidateHasSeason) return false;
        var work = WorkTitle(candidateTitle);
        if (work.Length == 0) return false;
        var normalizedWork = Normalize(work);
        var normalizedSeries = Normalize(series);
        return normalizedWork == normalizedSeries
            || item.Type == EmbyItemType.Episode && !string.IsNullOrWhiteSpace(seriesTitle)
                && normalizedWork == Normalize(seriesTitle);
    }

    /// <summary>从完整搜索结果确认同作品同集。同一作品在不同平台的镜像可以轮流读取。</summary>
    public static IReadOnlyList<DandanPlayEpisode> Alternatives(EmbyItem item,
        IReadOnlyList<DandanPlayEpisode> candidates, long attemptedId, int? seriesYear, string? seriesTitle = null,
        string? seasonTitle = null, bool hasMore = false)
    {
        if (hasMore) return [];
        var (rows, _) = ConfirmCandidates(item, candidates, seriesYear, seriesTitle, seasonTitle);
        return [.. rows.Where(candidate => candidate.EpisodeId != attemptedId)];
    }

    internal static (IReadOnlyList<DandanPlayEpisode> Rows, bool Ambiguous) ConfirmCandidates(EmbyItem item,
        IReadOnlyList<DandanPlayEpisode> candidates, int? seriesYear, string? seriesTitle, string? seasonTitle,
        bool filenameMatch = false)
    {
        if (!CanAutoMatch(item)) return ([], false);
        var requireEpisodeNumber = !filenameMatch || candidates.Count != 1 || item.ParentIndexNumber is > 1;
        var rows = candidates.Where(candidate =>
                (item.Type == EmbyItemType.Movie
                    ? ExplicitEpisodeNumber(candidate.EpisodeTitle) is null
                    : Accepts(item, candidate, requireExplicitNumber: requireEpisodeNumber))
                && SameWork(item, candidate, seriesYear, seriesTitle, seasonTitle))
            .DistinctBy(candidate => candidate.EpisodeId).ToArray();
        // 长篇连载在平台常带篇章或年番副标题（「凡人修仙传：风起天南」「牧神记 年番1」），精确同名未命中时
        // 仅对第一季、候选明确写出当前集号且年份与季标记均不冲突的篇章行放行，仍走下方的唯一性核对。
        if (rows.Length == 0 && item.Type == EmbyItemType.Episode && item.ParentIndexNumber == 1
            && item.IndexNumber is > 0)
        {
            rows = candidates.Where(candidate =>
                    Accepts(item, candidate, requireExplicitNumber: true)
                    && SameWorkArc(item, candidate, seriesTitle)
                    && ArcYearAgrees(item, candidate, seriesYear, seriesTitle))
                .DistinctBy(candidate => candidate.EpisodeId).ToArray();
        }
        if (rows.Length > 1)
        {
            // 两个不同库只有在同作品同年份且确属不同平台时才能互换。同平台重号留给手动选择。
            var works = rows.Select(row => (Normalize(WorkTitle(row.AnimeTitle)), CandidateYear(row))).Distinct();
            var platforms = rows.Select(row => PlatformSuffix.Match(row.AnimeTitle).Groups[1].Value).ToArray();
            if (works.Skip(1).Any() || platforms.Contains("")
                || platforms.Distinct(StringComparer.OrdinalIgnoreCase).Count() != rows.Length) return ([], true);
        }
        return (rows, false);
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
        if (hasMore || !CanAutoMatch(item)) return null;
        if (item.Type == EmbyItemType.Movie) return requireExplicitNumber ? null : Unique(candidates);
        var season = item.ParentIndexNumber!.Value;
        var title = MatchTitle(item, seriesTitle);
        if (SeasonNumber(title) is { } titledSeason && titledSeason != season) return null;
        var episodes = candidates.Where(candidate => !HasInvalidSeasonMarker(candidate.AnimeTitle)
            && Accepts(item, candidate, requireExplicitNumber));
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
        name = WorkTitle(name);
        // 「作品名 Season 2」剥掉季号后与系列同名，不能用这个裸标题来证明候选属于第二季。
        if (name.Length < 2 || seriesTitle is not null && Normalize(name) == CandidateWork(seriesTitle)) return false;
        title = name;
        return true;
    }

    /// <summary>候选的作品名：去掉季标记、年份、方括号标签与平台后缀，只留作品本身。</summary>
    private static string CandidateWork(string candidateTitle) =>
        Normalize(WorkTitle(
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
        (SeasonNumber(candidate.AnimeTitle) ?? ExplicitEpisodeSeason(candidate.EpisodeTitle) ?? 1) == season;

    /// <summary>
    /// 标题搜索不等于文件识别。优先用 TMDB 编号确认作品；按标题搜索时只自动接受唯一的精确标题，
    /// 续季按标题里的季标记核对，特别篇留给手动选择。
    /// </summary>
    public static DandanPlayEpisode? UniqueMatch(EmbyItem item, IReadOnlyList<DandanPlayEpisode> candidates,
        bool hasMore = false, string? seriesTitle = null, string? seasonTitle = null, bool requireExplicitNumber = false)
    {
        // 官方 hasMore 或本地截断表示还有未见候选，当前页的一项不能证明唯一。
        if (hasMore) return null;
        var title = MatchTitle(item, seriesTitle);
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
            && Accepts(item, candidate, requireExplicitNumber));
        if (UniqueSeasonWork(episodes, season, seasonTitle, title) is { } bySeasonName) return bySeasonName;
        // 一套 SeriesName 经常覆盖多季；相同标题的 S02E06 不能悄悄挂到第一季第六集。
        var seasonOfSeries = SeasonNumber(title);
        var normalizedSeriesTitle = Normalize(title);
        var matches = episodes
            .Where(candidate => SameSeason(candidate, normalizedSeriesTitle, season, seasonOfSeries))
            .ToArray();
        // 长篇连载常按篇章拆成独立作品行（「凡人修仙传 慕兰之战」），行名是系列名加篇章名、没有季标记，
        // 集号却是全剧连续编号。只有第一季、候选写出当前集号且这一行唯一时才认，避免挂到别的篇章。
        if (matches.Length == 0 && seasonOfSeries is null && season == 1)
            matches = [.. episodes.Where(candidate => SameWorkArc(item, candidate, seriesTitle))
                .DistinctBy(candidate => candidate.EpisodeId)];
        return matches.Length == 1 ? matches[0] : null;
    }

    /// <summary>
    /// 长篇连载第一季的篇章行核对：候选作品名必须是当前系列名加篇章副标题，不带季号、零季或特别篇标记，
    /// 且剧集标题明确写出当前集号。两个来源共用同一份标题归一化与前缀核对。
    /// </summary>
    private static bool SameWorkArc(EmbyItem item, DandanPlayEpisode candidate, string? seriesTitle)
    {
        if (HasInvalidSeasonMarker(candidate.AnimeTitle)) return false;
        if (item.IndexNumber is not > 0 || ExplicitEpisodeNumber(candidate.EpisodeTitle) != item.IndexNumber) return false;
        if (ExplicitEpisodeSeason(candidate.EpisodeTitle) is { } episodeSeason && episodeSeason != 1) return false;
        var series = MatchTitle(item, seriesTitle);
        if (SeasonNumber(series) is not null) return false;
        if (TrySplitSeason(candidate.AnimeTitle, out _, out _)
            || candidate.AnimeTitle.Contains('季')
            || candidate.AnimeTitle.Contains("Season", StringComparison.OrdinalIgnoreCase)) return false;
        var work = WorkTitle(candidate.AnimeTitle);
        if (work.Length == 0) return false;
        var normalizedWork = Normalize(work);
        if (ArcOf(normalizedWork, series)) return true;
        return !string.IsNullOrWhiteSpace(seriesTitle) && ArcOf(normalizedWork, seriesTitle);
    }

    /// <summary>篇章候选的年份只作证据：不早于剧首播年，也不晚于当前单集播出年。</summary>
    private static bool ArcYearAgrees(EmbyItem item, DandanPlayEpisode candidate, int? seriesYear, string? seriesTitle)
    {
        var airingYear = item.ProductionYear is > 0 ? item.ProductionYear : item.PremiereDate?.Year;
        var referenceYear = ReferenceYear(item, seriesYear, seriesTitle);
        if (CandidateYear(candidate) is not { } year) return true;
        if (referenceYear is > 0 && year < referenceYear) return false;
        if (airingYear is > 0 && airingYear >= referenceYear.GetValueOrDefault() && year > airingYear) return false;
        return airingYear is not null || referenceYear is not > 0 || year == referenceYear;
    }

    /// <summary>归一化后的作品名必须以系列名开头且更长；单字系列名不参与篇章前缀匹配，避免误挂到其他作品。</summary>
    private static bool ArcOf(string normalizedWork, string series)
    {
        var normalizedSeries = Normalize(series);
        return normalizedSeries.Length >= 2 && normalizedWork.Length > normalizedSeries.Length
            && normalizedWork.StartsWith(normalizedSeries, StringComparison.Ordinal);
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
}
