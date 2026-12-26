namespace Momoka.MoviePilot;

public enum MoviePilotPromotionFilter { All, Free, Discount }
public enum MoviePilotResourceSort { Original, Site, Size, Seeders, PublishedAt }

internal static class ResourceFacetKey
{
    internal const string Site = "site";
    internal const string Season = "season";
    internal const string WebSource = "webSource";
    internal const string Subtitle = "subtitle";
    internal const string Promotion = "promotion";
    internal const string Video = "video";
    internal const string Edition = "edition";
    internal const string Resolution = "resolution";
    internal const string Group = "group";
}

/// <summary>过滤只作用于本次返回的资源，不重新访问站点，也不改变下载所用的原始身份。</summary>
public sealed record MoviePilotResourceFilter
{
    /// <summary>网页端字幕分区的候选只有站点明确标注的这两个标签，选项收集与结果匹配共用。</summary>
    public static IReadOnlySet<string> SubtitleLabels { get; } = new HashSet<string>(StringComparer.Ordinal) { "中字", "特效" };

    public string Text { get; init; } = "";
    public string Site { get; init; } = "";
    public string Resolution { get; init; } = "";
    public string Label { get; init; } = "";
    public string VideoCodec { get; init; } = "";
    public string Edition { get; init; } = "";
    public string ReleaseGroup { get; init; } = "";
    // 同维度多选取并集，不同维度取交集；多选非空时优先于旧单值，兼容版本页的预选条件。
    public IReadOnlyList<string> Sites { get; init; } = [];
    public IReadOnlyList<string> Resolutions { get; init; } = [];
    public IReadOnlyList<string> Labels { get; init; } = [];
    public IReadOnlyList<string> VideoCodecs { get; init; } = [];
    public IReadOnlyList<string> Editions { get; init; } = [];
    public IReadOnlyList<string> ReleaseGroups { get; init; } = [];
    // 网页端综合筛选的「源」取 meta_info.web_source；「字幕」只认站点明确标注的中字／特效。
    public IReadOnlyList<string> WebSources { get; init; } = [];
    public IReadOnlyList<string> Subtitles { get; init; } = [];
    // 网页端促销分区直接列 torrent_info.volume_factor 原值；旧回包只有倍率时用 PromotionLabel 补齐。
    public IReadOnlyList<string> Promotions { get; init; } = [];
    // 网页端「季」筛选按 meta_info.season_episode 原值（含 S01E05 这类单集）匹配。
    public IReadOnlyList<string> SeasonEpisodes { get; init; } = [];
    public IReadOnlyList<int> Seasons { get; init; } = [];
    public IReadOnlyList<int> Episodes { get; init; } = [];
    public IReadOnlyList<double> PromotionFactors { get; init; } = [];
    public int? Season { get; init; }
    public int? Episode { get; init; }
    public MoviePilotPromotionFilter Promotion { get; init; }
    public MoviePilotResourceSort Sort { get; init; }
    public bool SortDescending { get; init; } = true;
    public bool SeededOnly { get; init; }
    public bool ExcludeHitAndRun { get; init; }
    public int? PublishedWithinDays { get; init; }

    // 每组只在这里声明一次。普通字段直接比较，字幕和季集各有自己的候选与匹配方式。
    private sealed record Facet(string Key, Func<MoviePilotResourceFilter, IReadOnlyList<string>> Selected,
        Func<MoviePilotResource, IReadOnlyList<string>, bool> Matches, Action<MoviePilotResource, Choices> Collect);

    private static Facet Single(string key, Func<MoviePilotResourceFilter, IReadOnlyList<string>> selected,
        Func<MoviePilotResource, string?> read) => new(key, selected,
            (resource, choices) => read(resource) is { } value && choices.Contains(value, StringComparer.OrdinalIgnoreCase),
            (resource, choices) => choices.Add(read(resource)));

    private static readonly Facet[] Facets =
    [
        Single(ResourceFacetKey.Site, f => f.Sites, r => r.SiteName),
        new(ResourceFacetKey.Season, f => f.SeasonEpisodes,
            (r, selected) => selected.Any(value => MoviePilotSeasonEpisodeOptions.Matches(r, value)),
            (r, choices) =>
            {
                if (!string.IsNullOrWhiteSpace(r.SeasonEpisode)) choices.Add(r.SeasonEpisode.Trim());
                else
                {
                    foreach (var season in r.Seasons) choices.Add($"S{season:00}");
                }
            }),
        Single(ResourceFacetKey.WebSource, f => f.WebSources, r => r.WebSource),
        new(ResourceFacetKey.Subtitle, f => f.Subtitles,
            (r, selected) => r.Labels.Any(label => SubtitleLabels.Contains(label) && selected.Contains(label, StringComparer.OrdinalIgnoreCase)),
            (r, choices) =>
            {
                foreach (var label in r.Labels)
                    if (SubtitleLabels.Contains(label)) choices.Add(label);
            }),
        Single(ResourceFacetKey.Promotion, f => f.Promotions, r => r.PromotionLabel),
        Single(ResourceFacetKey.Video, f => f.VideoCodecs, r => r.VideoCodec),
        Single(ResourceFacetKey.Edition, f => f.Editions, r => r.Edition),
        Single(ResourceFacetKey.Resolution, f => f.Resolutions, r => r.Resolution),
        Single(ResourceFacetKey.Group, f => f.ReleaseGroups, r => r.ReleaseGroup)
    ];

    private sealed class Choices
    {
        private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Values { get; } = [];

        public void Add(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value) && _seen.Add(value)) Values.Add(value);
        }
    }

    public bool Matches(MoviePilotResource resource, DateTimeOffset now) =>
        MatchesFacets(resource, null) && MatchesAdditional(resource, now);

    internal bool HasSameFacetSelections(MoviePilotResourceFilter other) => Facets.All(facet =>
        facet.Selected(this).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(facet.Selected(other)));

    /// <summary>同一次筛选返回排序后的原资源和各组可选值。附加条件和排序不改变候选。</summary>
    internal (IEnumerable<MoviePilotResource> Results, IReadOnlyDictionary<string, IReadOnlyList<string>> Choices)
        ApplyWithChoices(IEnumerable<MoviePilotResource> resources, DateTimeOffset now)
    {
        var collected = Facets.ToDictionary(facet => facet.Key, _ => new Choices());
        var results = new List<MoviePilotResource>();
        foreach (var resource in resources)
            if (MatchesFacets(resource, collected) && MatchesAdditional(resource, now)) results.Add(resource);

        var choices = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var facet in Facets)
        {
            // 即使其它条件使结果为空，也保留已选值供用户撤销。
            var available = collected[facet.Key];
            foreach (var value in facet.Selected(this)) available.Add(value);
            choices[facet.Key] = facet.Key == ResourceFacetKey.Season
                ? MoviePilotSeasonEpisodeOptions.Order(available.Values) : available.Values;
        }
        return (SortResults(results), choices);
    }

    // MoviePilot-Frontend 7c695cf767a69349b8e8db7a7d5da5a100e804f9, useTorrentFilter.ts collectOptions。
    // 候选只看其余八组。全中时贡献全部，差一组时只给这一组，差两组时没有任何可用候选。
    private bool MatchesFacets(MoviePilotResource resource, Dictionary<string, Choices>? collected)
    {
        Facet? missed = null;
        foreach (var facet in Facets)
        {
            var selected = facet.Selected(this);
            if (selected.Count == 0 || facet.Matches(resource, selected)) continue;
            if (collected is null || missed is not null) return false;
            missed = facet;
        }
        if (collected is null) return true;
        if (missed is not null)
        {
            missed.Collect(resource, collected[missed.Key]);
            return false;
        }
        foreach (var facet in Facets) facet.Collect(resource, collected[facet.Key]);
        return true;
    }

    private bool MatchesAdditional(MoviePilotResource resource, DateTimeOffset now)
    {
        // 旧单选与季号只在对应多选为空时生效，不反向限制该组的候选。
        if (SeasonEpisodes.Count == 0 && (Seasons.Count > 0 ? !Seasons.Any(resource.Seasons.Contains) :
            Season is { } season && !resource.Seasons.Contains(season))) return false;
        // 按集筛选认两处：meta 里解析出的集号，或标题／描述里写着集号（E05、第5集这些写法，见
        // MoviePilotEpisodePattern）—— 服务器 meta 偶尔整段没解析出来，标题里明写着的不该跟着丢。
        if (Episodes.Count > 0 ? !Episodes.Any(episode => MatchesEpisode(resource, episode)) :
            Episode is { } selectedEpisode && !MatchesEpisode(resource, selectedEpisode)) return false;
        if (!MatchesSingle(resource.SiteName, Site, Sites) || !MatchesSingle(resource.Resolution, Resolution, Resolutions) ||
            !MatchesSingle(resource.VideoCodec, VideoCodec, VideoCodecs) || !MatchesSingle(resource.Edition, Edition, Editions) ||
            !MatchesSingle(resource.ReleaseGroup, ReleaseGroup, ReleaseGroups)) return false;
        if (Labels.Count > 0 ? !Labels.Any(label => resource.Labels.Contains(label, StringComparer.OrdinalIgnoreCase)) :
            Label.Length > 0 && !resource.Labels.Contains(Label, StringComparer.OrdinalIgnoreCase)) return false;
        if (PromotionFactors.Count > 0 &&
            (resource.DownloadFactor is not { } factor || !PromotionFactors.Contains(factor))) return false;
        if (SeededOnly && resource.Seeders <= 0 || ExcludeHitAndRun && resource.HitAndRun) return false;
        if (Promotion == MoviePilotPromotionFilter.Free && !resource.IsFree ||
            Promotion == MoviePilotPromotionFilter.Discount && !resource.HasDiscount) return false;
        if (PublishedWithinDays is { } days &&
            (resource.PublishedAt is not { } published || published < now.AddDays(-days))) return false;

        var searchable = $"{resource.Title} {resource.DisplayTitle} {resource.RecognizedSubtitle} {resource.Description} {resource.SiteName} {resource.Resolution} " +
            $"{resource.VideoCodec} {resource.Edition} {resource.ReleaseGroup} {resource.WebSource} {resource.ResourceEffect} {resource.LabelsText}";
        return Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(word => searchable.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    public IEnumerable<MoviePilotResource> Apply(IEnumerable<MoviePilotResource> resources, DateTimeOffset now) =>
        SortResults(resources.Where(resource => Matches(resource, now)));

    private IEnumerable<MoviePilotResource> SortResults(IEnumerable<MoviePilotResource> filtered)
    {
        // 与网页卡片视图一致：默认顺序保留服务器的分组位置；字段与方向独立。
        // 缺失的体积、时间或站点留在末尾，同值使用 LINQ 的稳定排序，不翻转整个列表。
        return Sort switch
        {
            MoviePilotResourceSort.Site => SortDescending
                ? filtered.OrderBy(resource => string.IsNullOrWhiteSpace(resource.SiteName))
                    .ThenByDescending(resource => resource.SiteName, StringComparer.CurrentCultureIgnoreCase)
                : filtered.OrderBy(resource => string.IsNullOrWhiteSpace(resource.SiteName))
                    .ThenBy(resource => resource.SiteName, StringComparer.CurrentCultureIgnoreCase),
            MoviePilotResourceSort.Size => SortDescending
                ? filtered.OrderBy(resource => resource.Size <= 0).ThenByDescending(resource => resource.Size)
                : filtered.OrderBy(resource => resource.Size <= 0).ThenBy(resource => resource.Size),
            MoviePilotResourceSort.Seeders => SortDescending
                ? filtered.OrderByDescending(resource => resource.Seeders)
                : filtered.OrderBy(resource => resource.Seeders),
            MoviePilotResourceSort.PublishedAt => SortDescending
                ? filtered.OrderBy(resource => resource.PublishedAt is null).ThenByDescending(resource => resource.PublishedAt)
                : filtered.OrderBy(resource => resource.PublishedAt is null).ThenBy(resource => resource.PublishedAt),
            _ => filtered
        };
    }

    private static bool MatchesSingle(string? value, string single, IReadOnlyList<string> multiple) =>
        multiple.Count > 0 || single.Length == 0 || string.Equals(value, single, StringComparison.OrdinalIgnoreCase);

    private static bool MatchesEpisode(MoviePilotResource resource, int episode) => resource.Episodes.Contains(episode) ||
        MoviePilotEpisodePattern.Contains(resource.Title, episode) || MoviePilotEpisodePattern.Contains(resource.Description, episode);
}
