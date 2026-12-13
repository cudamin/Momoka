using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Momoka.Emby;

namespace Momoka.Danmaku;

/// <summary>danmu_api 自动匹配的文件名与集号核对规则。</summary>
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
            ? seriesYear is > 0 ? seriesYear : DandanPlayMatching.JellyfinTaggedTitleYear(item, taggedTitle) ?? productionYear
            : productionYear is > 0 ? productionYear : item.PremiereDate?.Year
                ?? DandanPlayMatching.JellyfinTaggedTitleYear(item, taggedTitle);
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
                ? null : DandanPlayMatching.JellyfinTaggedTitleYear(item, title);
        }

        if (item.ProductionYear is > 0) return item.ProductionYear;
        if (item.PremiereDate is { } premiere && premiere.Year > 0) return premiere.Year;
        return seriesYear is > 0 ? seriesYear : DandanPlayMatching.JellyfinTaggedTitleYear(item, item.Name);
    }

    /// <summary>
    /// 匹配用的作品名。单集缺 <see cref="EmbyItem.SeriesName"/>（飞牛详情只给集名）时借所属剧名，
    /// 避免拿「第 1 集」这类集名去搜索；已有剧名的单集与电影仍用条目自己的标题。
    /// </summary>
    public static string MatchTitle(EmbyItem item, string? seriesTitle = null) =>
        item.Type == EmbyItemType.Episode && string.IsNullOrWhiteSpace(item.SeriesName)
            && !string.IsNullOrWhiteSpace(seriesTitle)
                ? DandanPlayMatching.WithoutTitleTag(item, seriesTitle.Trim())
                : DandanPlayMatching.Title(item);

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
        if (item.Type == EmbyItemType.Episode && DandanPlayMatching.HasInvalidSeasonMarker(candidate.AnimeTitle))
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
            if (DandanPlayMatching.TrySplitSeason(candidateTitle, out var candidateBase, out var candidateSeason))
            {
                if (candidateSeason != season) return false;
                candidateTitle = candidateBase;
                candidateHasSeason = true;
            }
            if (DandanPlayMatching.TrySplitSeason(series, out var seriesBase, out var seriesSeason))
            {
                if (seriesSeason != season) return false;
                series = seriesBase;
            }
        }

        // 续作换名（第 2 季叫「圣诞服女郎」）：季条目的片名就是这一季的作品名，候选可以不带季标记，
        // 但若候选显式写了季号，上面必须先确认与当前季一致。
        if (item.Type == EmbyItemType.Episode && DandanPlayMatching.TrySeasonWorkTitle(seasonTitle, out var seasonWork, series)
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
                    && SameWorkArc(item, candidate, seriesYear, seriesTitle))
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

    private static bool SameWorkArc(EmbyItem item, DandanPlayEpisode candidate, int? seriesYear, string? seriesTitle)
    {
        if (DandanPlayMatching.HasInvalidSeasonMarker(candidate.AnimeTitle)) return false;
        var airingYear = item.ProductionYear is > 0 ? item.ProductionYear : item.PremiereDate?.Year;
        var referenceYear = ReferenceYear(item, seriesYear, seriesTitle);
        if (CandidateYear(candidate) is { } year)
        {
            if (referenceYear is > 0 && year < referenceYear) return false;
            if (airingYear is > 0 && airingYear >= referenceYear.GetValueOrDefault() && year > airingYear) return false;
            if (airingYear is null && referenceYear is > 0 && year != referenceYear) return false;
        }
        var series = MatchTitle(item, seriesTitle);
        if (DandanPlayMatching.SeasonNumber(series) is not null) return false;
        if (ExplicitEpisodeSeason(candidate.EpisodeTitle) is { } episodeSeason && episodeSeason != 1) return false;
        if (DandanPlayMatching.TrySplitSeason(candidate.AnimeTitle, out _, out _)
            || candidate.AnimeTitle.Contains('季')
            || candidate.AnimeTitle.Contains("Season", StringComparison.OrdinalIgnoreCase)) return false;
        var work = WorkTitle(candidate.AnimeTitle);
        if (work.Length == 0) return false;
        var normalizedWork = Normalize(work);
        var normalizedSeries = Normalize(series);
        if (normalizedSeries.Length >= 2 && normalizedWork.Length > normalizedSeries.Length
            && normalizedWork.StartsWith(normalizedSeries, StringComparison.Ordinal)) return true;
        if (!string.IsNullOrWhiteSpace(seriesTitle))
        {
            var normalizedParent = Normalize(seriesTitle);
            if (normalizedParent.Length >= 2 && normalizedWork.Length > normalizedParent.Length
                && normalizedWork.StartsWith(normalizedParent, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static string Normalize(string value) => new(value.Normalize(NormalizationForm.FormKC)
        .Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
}
