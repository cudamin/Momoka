using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

public sealed partial class MoviePilotResourceBrowserViewModel : ObservableObject
{
    public const string AllLabels = "全部标签";
    public const string AllSeasons = "全部季";
    public const string AllEpisodes = "全部集";
    private readonly List<MoviePilotResourceRow> _all = [];
    private readonly Dictionary<MoviePilotResourceRow, MoviePilotResourceGroup> _groups = [];
    private IReadOnlyList<MoviePilotResourceRow> _visible = [];
    private bool _resetting;
    private bool _syncingCards;
    private int? _seededEpisode;
    private int[] _recommendedIndices = [];
    private bool _recommendedOnly;
    private int _suppressFilterChanged;
    private MoviePilotResourceFilter? _appliedFilter;

    public MoviePilotResourceBrowserViewModel()
    {
        SiteFacet = new("site", "站点", "\uE968", Apply);
        SeasonFacet = new("season", "季", "\uE787", SeasonSelectionChanged);
        WebSourceFacet = new("webSource", "源", "\uE774", Apply);
        SubtitleFacet = new("subtitle", "字幕", "\uED1E", Apply);
        PromotionFacet = new("promotion", "促销状态", "\uE719", Apply);
        VideoFacet = new("video", "视频编码", "\uE714", Apply);
        EditionFacet = new("edition", "质量", "\uE7C1", Apply);
        ResolutionFacet = new("resolution", "分辨率", "\uE7F4", Apply);
        GroupFacet = new("group", "制作组", "\uE902", Apply);
        // 顺序照网页端 TorrentAllFiltersDialog 的 filterTitles：站点、季、源、字幕、促销、编码、质量、分辨率、制作组。
        Facets = [SiteFacet, SeasonFacet, WebSourceFacet, SubtitleFacet, PromotionFacet, VideoFacet, EditionFacet, ResolutionFacet, GroupFacet];
        RefreshFilterCards();
    }

    public MoviePilotResourceFacet SiteFacet { get; }
    public MoviePilotResourceFacet SeasonFacet { get; }
    public MoviePilotResourceFacet WebSourceFacet { get; }
    public MoviePilotResourceFacet SubtitleFacet { get; }
    public MoviePilotResourceFacet PromotionFacet { get; }
    public MoviePilotResourceFacet VideoFacet { get; }
    public MoviePilotResourceFacet EditionFacet { get; }
    public MoviePilotResourceFacet ResolutionFacet { get; }
    public MoviePilotResourceFacet GroupFacet { get; }
    public IReadOnlyList<MoviePilotResourceFacet> Facets { get; }
    /// <summary>综合筛选弹窗里的分组卡片：只放本批结果真有选项的维度，顺序与网页端一致。</summary>
    public ObservableCollection<MoviePilotResourceFacet> DialogFacets { get; } = [];
    public ObservableCollection<MoviePilotResourceChoice> ActiveChoices { get; } = [];

    public ObservableCollection<MoviePilotResourceRow> Rows { get; } = [];
    internal const int CompactCardHeight = 184;

    // 与 WrapRow 按同一顺序换行，逐排恢复快捷项。头两项是计数、排序，末两项是综合筛选、清除。
    internal static int ShortcutLimit(IReadOnlyList<(double Width, double Height)> boxes, double width, double height,
        double spacing, double rowSpacing, double cardHeight)
    {
        var count = boxes.Count - 4;
        if (count == 0) return 0;
        // 矮到放不下一张完整卡片时，仍填满计数、排序和两颗固定操作本来就要占的行。
        var minimum = WrapLayout.Place([boxes[0], boxes[1], boxes[^2], boxes[^1]], width, spacing, rowSpacing).Height;
        var available = Math.Max(minimum, height - cardHeight);
        if (Fits(boxes)) return count;
        var visible = boxes.ToList();
        while (--count > 0)
        {
            visible.RemoveAt(count + 2);
            if (Fits(visible)) return count;
        }
        return 0;

        bool Fits(IReadOnlyList<(double Width, double Height)> items) =>
            WrapLayout.Place(items, width, spacing, rowSpacing).Height <= available;
    }

    // 整批结果决定统一行高，筛选或换排序时不可改用当前屏幕上的几张卡。
    internal IReadOnlyList<MoviePilotResourceRow> UnfilteredRows => _all;
    public ObservableCollection<MoviePilotResourceGroup> Groups { get; } = [];
    public ObservableCollection<string> Labels { get; } = [AllLabels];
    public ObservableCollection<string> Seasons { get; } = [AllSeasons];
    public ObservableCollection<string> Episodes { get; } = [AllEpisodes];
    // 这三组仍是原有单选条件；卡片只投影标量属性，不复制 Core 的匹配规则。
    public ObservableCollection<MoviePilotResourceChoice> EpisodeCards { get; } = [];
    public ObservableCollection<MoviePilotResourceChoice> LabelCards { get; } = [];
    public ObservableCollection<MoviePilotResourceChoice> DateCards { get; } = [];
    public static IReadOnlyList<string> DateLabels { get; } = ["不限时间", "最近 24 小时", "最近 7 天", "最近 30 天", "最近 90 天"];

    [ObservableProperty] public partial string Text { get; set; } = "";
    [ObservableProperty] public partial string SelectedLabel { get; set; } = AllLabels;
    [ObservableProperty] public partial string SelectedSeason { get; set; } = AllSeasons;
    [ObservableProperty] public partial string SelectedEpisode { get; set; } = AllEpisodes;
    public static IReadOnlyList<string> SortLabels { get; } = ["默认排序", "站点", "体积", "做种数", "发布时间"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortLabel), nameof(SortAutomationName))]
    public partial int SortIndex { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortAutomationName))]
    public partial bool SortDescending { get; set; } = true;
    public string SortLabel => SortLabels[SortIndex >= 0 && SortIndex < SortLabels.Count ? SortIndex : 0];
    public string SortAutomationName => $"资源排序：{SortLabel}，{(SortDescending ? "降序" : "升序")}";
    [ObservableProperty] public partial int DateIndex { get; set; }
    [ObservableProperty] public partial bool SeededOnly { get; set; }
    [ObservableProperty] public partial bool ExcludeHitAndRun { get; set; }

    public Visibility FiltersVisibility => _all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>当前这批结果有没有内容（不是当前筛剩几条）：改站点时用它判断要不要保留屏幕上的清单。</summary>
    public bool HasResults => _all.Count > 0;
    public Visibility NoMatchesVisibility => _all.Count > 0 && Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>筛选后的全部站点条目；一组的其余来源仍在这一层，只是不单独铺卡片。</summary>
    public IReadOnlyList<MoviePilotResourceRow> VisibleRows => _visible;

    /// <summary>可见条目集合发生变化（含只增删组内来源、卡片代表不变）。</summary>
    public event EventHandler? VisibleResourcesChanged;
    internal event Action? FilterChanged;

    internal bool ContainsVisibleRow(MoviePilotResourceRow row) => _visible.Contains(row);

    public string CountText
    {
        get
        {
            var visible = _visible.Count;
            if (visible != _all.Count) return UiText.Format("{0} / {1} 个资源", visible, _all.Count);
            return visible == 1 ? UiText.Translate("1 个资源") : UiText.Format("{0} 个资源", visible);
        }
    }
    // 结果徽标使用等宽数字。筛选后最多显示总数减一，兼顾 10、100 等位数变化和本地化文案。
    internal string WidestFilteredCountText => UiText.Format("{0} / {1} 个资源", Math.Max(0, _all.Count - 1), _all.Count);
    public Visibility ActiveChoicesVisibility => ActiveChoices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ResetVisibility => ActiveChoices.Count > 0 || Text.Length > 0 || SelectedLabel != AllLabels ||
        SelectedEpisode != AllEpisodes || SelectedSeason != AllSeasons || DateIndex != 0 ||
        SeededOnly || ExcludeHitAndRun ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EpisodeVisibility => Episodes.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LabelVisibility => Labels.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    public string AdvancedSummary
    {
        get
        {
            var labels = new[] { SelectedEpisode == AllEpisodes ? "" : SelectedEpisode,
                Text.Length > 0 ? "关键词" : "", SelectedLabel == AllLabels ? "" : SelectedLabel,
                DateIndex > 0 ? "时间" : "", SeededOnly ? "有做种" : "", ExcludeHitAndRun ? "排除 HR" : "" };
            var active = string.Join(" · ", labels.Where(label => label.Length > 0));
            return active.Length == 0 ? "综合筛选" : $"筛选 · {active}";
        }
    }

    public bool HasRecommendations => _recommendedIndices.Length > 0;
    public bool RecommendedOnly => _recommendedOnly;
    public Visibility RecommendedVisibility => HasRecommendations ? Visibility.Visible : Visibility.Collapsed;
    public string RecommendationToggleText => UiText.Translate(_recommendedOnly ? "显示全部资源" : "仅看 AI 推荐");
    public int UnmappedRecommendationCount { get; private set; }

    /// <summary>
    /// 换一批结果。<paramref name="autoEpisode"/> 是「这次搜索本来就是为某一集发的」（集页面的版本搜索，见
    /// <see cref="MoviePilotVersionsViewModel"/>）：把它种进集号下拉（meta 没解析出来也在，清掉筛选后还选得回来）
    /// 并自动选中，让结果一出就只剩那一集；用户看得见也随时能改回「全部集」。
    /// </summary>
    internal void SetResults(IEnumerable<MoviePilotResourceRow> rows, int? autoEpisode = null)
    {
        _suppressFilterChanged++;
        try
        {
            ClearRecommendationState();
            _seededEpisode = autoEpisode;
            _all.Clear();
            _all.AddRange(rows);
            RefreshResults(resetFilters: true);
            if (autoEpisode is { } episode) SelectedEpisode = EpisodeChoice(episode);
        }
        finally { _suppressFilterChanged--; }
    }

    internal void AppendResults(IEnumerable<MoviePilotResourceRow> rows)
    {
        _all.AddRange(rows);
        RefreshResults(resetFilters: false);
    }

    /// <summary>应用服务端返回的原始搜索索引。缺失索引只忽略并计数，不猜测显示行号。</summary>
    internal void SetRecommendedResults(IReadOnlyList<int> indices)
    {
        var available = _all.Select(row => row.Resource.SearchResultIndex).Where(index => index is not null)
            .Select(index => index!.Value).ToHashSet();
        var mapped = new List<int>(indices.Count);
        var seen = new HashSet<int>();
        foreach (var index in indices)
            if (available.Contains(index) && seen.Add(index)) mapped.Add(index);
        UnmappedRecommendationCount = indices.Count - mapped.Count;
        _recommendedIndices = mapped.ToArray();
        _recommendedOnly = _recommendedIndices.Length > 0;
        OnPropertyChanged(nameof(HasRecommendations));
        OnPropertyChanged(nameof(RecommendedOnly));
        OnPropertyChanged(nameof(RecommendedVisibility));
        OnPropertyChanged(nameof(RecommendationToggleText));
        Apply();
    }

    internal void ToggleRecommendedOnly()
    {
        if (!HasRecommendations) return;
        _recommendedOnly = !_recommendedOnly;
        OnPropertyChanged(nameof(RecommendedOnly));
        OnPropertyChanged(nameof(RecommendationToggleText));
        Apply();
    }

    internal void ClearRecommendations()
    {
        ClearRecommendationState();
        Apply();
    }

    private void ClearRecommendationState()
    {
        _recommendedIndices = [];
        _recommendedOnly = false;
        UnmappedRecommendationCount = 0;
        OnPropertyChanged(nameof(HasRecommendations));
        OnPropertyChanged(nameof(RecommendedOnly));
        OnPropertyChanged(nameof(RecommendedVisibility));
        OnPropertyChanged(nameof(RecommendationToggleText));
        OnPropertyChanged(nameof(UnmappedRecommendationCount));
    }

    // 最窄卡内宽 236 - 2×14。与模板的 WrapRow 使用同一换行容差。
    internal const double TagLineWidth = 236 - 2 * 14;

    // 默认行高作下限。大字只增加文字占用，固定内距、行距与站点图标保持原尺寸。
    internal static double GridRowHeight(IReadOnlyList<MoviePilotResourceRow> rows, Func<string, bool, double> measure,
        double titleLine = 21, double bodyLine = 18, double captionLine = 16)
    {
        titleLine = Math.Max(21, titleLine);
        bodyLine = Math.Max(18, bodyLine);
        captionLine = Math.Max(16, captionLine);
        var tagLine = captionLine + 4 + 4;
        var compact = CompactCardHeight + 2 * (titleLine - 21) + 2 * (captionLine - 16) + Math.Max(0, captionLine - 20);
        var height = compact;
        foreach (var row in rows)
        {
            // 基础高度含两行标题、一行规格、站点、日期和带操作按钮的底栏。
            var card = compact;
            if (row.SeasonEpisodeVisibility == Visibility.Visible) card += tagLine;
            if (row.ReleaseTitleVisibility == Visibility.Visible) card += 6 + 4 * bodyLine;
            else if (row.TitleMaxLines > 2) card += 2 * titleLine;
            if (row.DescriptionVisibility == Visibility.Visible) card += 6 + 2 * bodyLine;
            ReadOnlySpan<string> tags = [row.WebSource, row.Edition,
                row.ResourceTypeVisibility == Visibility.Visible ? row.ResourceType : "", row.Resolution, row.VideoCodec,
                row.ReleaseGroup, row.EffectVisibility == Visibility.Visible ? row.ResourceEffect : "",
                row.HitAndRunVisibility == Visibility.Visible ? "HR" : "", row.LabelsText];
            var used = 0d;
            for (var i = 0; i < tags.Length; i++)
            {
                if (tags[i].Length == 0) continue;
                var plain = i == tags.Length - 1;
                var width = measure(tags[i], plain) + (plain ? 0 : 10);
                if (used > 0 && used + width > TagLineWidth + WrapLayout.Slack)
                {
                    card += tagLine;
                    used = 0;
                }
                used += width + 4;
            }
            height = Math.Max(card, height);
        }
        return height;
    }

    private void RefreshResults(bool resetFilters)
    {
        _suppressFilterChanged++;
        try
        {
            OnPropertyChanged(nameof(UnfilteredRows));
            // 组对象在这一批结果里保持稳定：换排序或筛掉组内成员时更新内容，不重建对象，
            // 展开状态与列表里正在使用的组引用都不会丢。
            _groups.Clear();
            var byResource = new Dictionary<MoviePilotResource, MoviePilotResourceRow>(ReferenceEqualityComparer.Instance);
            foreach (var row in _all) byResource[row.Resource] = row;
            foreach (var resources in MoviePilotResourceGrouping.Group(_all.Select(row => row.Resource)))
            {
                var members = resources.Select(resource => byResource[resource]).ToArray();
                var group = new MoviePilotResourceGroup(members);
                foreach (var row in members) _groups[row] = group;
            }
            _resetting = true;
            FillChoices(Labels, AllLabels, _all.SelectMany(row => row.Resource.Labels));
            FillNumbers(Seasons, AllSeasons, "S", _all.SelectMany(row => row.Resource.Seasons));
            if (resetFilters)
            {
                SortIndex = 0;
                SortDescending = true;
            }
            else
            {
                var season = SelectedNumber(SelectedSeason);
                var seasons = SeasonFacet.Selected.Select(MoviePilotSeasonEpisodeOptions.SeasonNumber)
                    .Where(number => number is not null).Select(number => number!.Value).ToHashSet();
                FillNumbers(Episodes, AllEpisodes, "E", EpisodeChoices(_all
                    .Where(row => (season is null || row.Resource.Seasons.Contains(season.Value))
                        && (seasons.Count == 0 || row.Resource.Seasons.Any(seasons.Contains)))
                    .SelectMany(row => row.Resource.Episodes)));
            }
            _resetting = false;
            if (resetFilters) Reset();
            else Apply();
            OnPropertyChanged(nameof(FiltersVisibility));
        }
        finally { _resetting = false; _suppressFilterChanged--; }
    }

    [RelayCommand]
    private void Reset()
    {
        _resetting = true;
        Text = "";
        foreach (var facet in Facets)
            foreach (var choice in facet.Choices) choice.Selected = false;
        SelectedLabel = AllLabels;
        SelectedSeason = AllSeasons;
        FillNumbers(Episodes, AllEpisodes, "E", EpisodeChoices(_all.SelectMany(row => row.Resource.Episodes)));
        SelectedEpisode = AllEpisodes;
        // 网页的“清除筛选”不改排序；新搜索才在 SetResults 中恢复默认。
        DateIndex = 0;
        SeededOnly = ExcludeHitAndRun = false;
        _resetting = false;
        Apply();
    }

    partial void OnTextChanged(string value) => Apply();
    partial void OnSelectedLabelChanged(string value) => Apply();
    partial void OnSelectedSeasonChanged(string value)
    {
        if (_resetting) return;
        _resetting = true;
        var season = SelectedNumber(value);
        FillNumbers(Episodes, AllEpisodes, "E", EpisodeChoices(_all
            .Where(row => season is null || row.Resource.Seasons.Contains(season.Value))
            .SelectMany(row => row.Resource.Episodes)));
        SelectedEpisode = AllEpisodes;
        _resetting = false;
        Apply();
    }
    partial void OnSelectedEpisodeChanged(string value) => Apply();
    partial void OnSortIndexChanged(int value) => Apply();
    partial void OnSortDescendingChanged(bool value) => Apply();
    partial void OnDateIndexChanged(int value) => Apply();
    partial void OnSeededOnlyChanged(bool value) => Apply();
    partial void OnExcludeHitAndRunChanged(bool value) => Apply();

    private void SeasonSelectionChanged()
    {
        if (_resetting) return;
        _resetting = true;
        var seasons = SeasonFacet.Selected.Select(MoviePilotSeasonEpisodeOptions.SeasonNumber)
            .Where(number => number is not null).Select(number => number!.Value).ToHashSet();
        FillNumbers(Episodes, AllEpisodes, "E", EpisodeChoices(_all
            .Where(row => seasons.Count == 0 || row.Resource.Seasons.Any(seasons.Contains))
            .SelectMany(row => row.Resource.Episodes)));
        SelectedEpisode = AllEpisodes;
        _resetting = false;
        Apply();
    }

    /// <summary>网页筛选候选仅受其它九维条件约束，已选值始终可见、可取消。</summary>
    // MoviePilot-Frontend 7c695cf767a69349b8e8db7a7d5da5a100e804f9, useTorrentFilter.ts collectOptions。
    private void RefreshFacetChoices()
    {
        var selected = Facets.Select(facet => facet.Selected).ToArray();
        var values = Facets.Select(_ => new List<string>()).ToArray();
        var seen = Facets.Select(_ => new HashSet<string>(StringComparer.OrdinalIgnoreCase)).ToArray();
        foreach (var row in _all)
        {
            var resource = row.Resource;
            var candidates = Facets.Select(facet => FacetValues(resource, facet.Key).ToArray()).ToArray();
            var unmatched = -1;
            for (var index = 0; index < Facets.Count; index++)
            {
                var matches = selected[index].Count == 0 || (ReferenceEquals(Facets[index], SeasonFacet)
                    ? selected[index].Any(value => MoviePilotSeasonEpisodeOptions.Matches(resource, value))
                    : selected[index].Any(value => candidates[index].Contains(value, StringComparer.OrdinalIgnoreCase)));
                if (matches) continue;
                if (unmatched >= 0) { unmatched = -2; break; }
                unmatched = index;
            }
            if (unmatched == -2) continue;
            for (var index = 0; index < Facets.Count; index++)
                if (unmatched < 0 || unmatched == index)
                    foreach (var value in candidates[index]) Add(index, value);
        }
        _resetting = true;
        try
        {
            for (var index = 0; index < Facets.Count; index++)
            {
                foreach (var value in selected[index]) Add(index, value);
                // 本地的关键词、集号、时间和做种等附加条件不改变网页九维的候选。
                var ordered = ReferenceEquals(Facets[index], SeasonFacet)
                    ? MoviePilotSeasonEpisodeOptions.Order(values[index]) : values[index];
                Facets[index].SetChoices(ordered.Select(value => (value, value)));
            }
            Sync(DialogFacets, Facets.Where(facet => facet.Choices.Count > 0).ToArray());
        }
        finally { _resetting = false; }

        void Add(int index, string value)
        {
            if (!string.IsNullOrWhiteSpace(value) && seen[index].Add(value)) values[index].Add(value);
        }
    }

    private static IEnumerable<string> FacetValues(MoviePilotResource resource, string key) => key switch
    {
        "site" => SingleValue(resource.SiteName),
        "season" => !string.IsNullOrWhiteSpace(resource.SeasonEpisode)
            ? [resource.SeasonEpisode.Trim()] : resource.Seasons.Select(season => $"S{season:00}"),
        "webSource" => SingleValue(resource.WebSource),
        "subtitle" => resource.Labels.Where(MoviePilotResourceFilter.SubtitleLabels.Contains),
        "promotion" => SingleValue(resource.PromotionLabel),
        "video" => SingleValue(resource.VideoCodec),
        "edition" => SingleValue(resource.Edition),
        "resolution" => SingleValue(resource.Resolution),
        "group" => SingleValue(resource.ReleaseGroup),
        _ => []
    };

    private static IEnumerable<string> SingleValue(string? value) => string.IsNullOrWhiteSpace(value) ? [] : [value];

    internal MoviePilotResourceFilter CaptureFilter() => new()
    {
        Text = Text,
        Label = SelectedLabel == AllLabels ? "" : SelectedLabel ?? "",
        Sites = SiteFacet.Selected,
        WebSources = WebSourceFacet.Selected,
        Subtitles = SubtitleFacet.Selected,
        Resolutions = ResolutionFacet.Selected,
        VideoCodecs = VideoFacet.Selected,
        Editions = EditionFacet.Selected,
        ReleaseGroups = GroupFacet.Selected,
        Seasons = SeasonFacet.Selected.Select(value => MoviePilotSeasonEpisodeOptions.SeasonNumber(value))
            .Where(number => number is not null).Select(number => number!.Value).ToArray(),
        SeasonEpisodes = SeasonFacet.Selected,
        Promotions = PromotionFacet.Selected,
        Season = SelectedNumber(SelectedSeason),
        Episode = SelectedNumber(SelectedEpisode),
        Sort = (MoviePilotResourceSort)SortIndex,
        SortDescending = SortDescending,
        SeededOnly = SeededOnly,
        ExcludeHitAndRun = ExcludeHitAndRun,
        PublishedWithinDays = DateIndex switch { 1 => 1, 2 => 7, 3 => 30, 4 => 90, _ => null }
    };

    internal void RestoreFilter(MoviePilotResourceFilter? state)
    {
        if (state is null) return;
        _suppressFilterChanged++;
        _resetting = true;
        try
        {
            RestoreFacet(SiteFacet, state.Sites);
            RestoreFacet(SeasonFacet, state.SeasonEpisodes);
            RestoreFacet(WebSourceFacet, state.WebSources);
            RestoreFacet(SubtitleFacet, state.Subtitles);
            RestoreFacet(PromotionFacet, state.Promotions);
            RestoreFacet(VideoFacet, state.VideoCodecs);
            RestoreFacet(EditionFacet, state.Editions);
            RestoreFacet(ResolutionFacet, state.Resolutions);
            RestoreFacet(GroupFacet, state.ReleaseGroups);
            Text = state.Text;
            SelectedLabel = state.Label.Length == 0 ? AllLabels : state.Label;
            if (!Labels.Contains(SelectedLabel)) Labels.Add(SelectedLabel);
            SelectedSeason = state.Season is { } season ? $"S{season:00}" : AllSeasons;
            if (!Seasons.Contains(SelectedSeason)) Seasons.Add(SelectedSeason);
            var selectedSeasons = state.Seasons.ToHashSet();
            FillNumbers(Episodes, AllEpisodes, "E", EpisodeChoices(_all.Where(row =>
                (state.Season is null || row.Resource.Seasons.Contains(state.Season.Value))
                && (selectedSeasons.Count == 0 || row.Resource.Seasons.Any(selectedSeasons.Contains)))
                .SelectMany(row => row.Resource.Episodes).Concat(state.Episode is { } episode ? [episode] : [])));
            SelectedEpisode = state.Episode is { } selectedEpisode ? EpisodeChoice(selectedEpisode) : AllEpisodes;
            SortIndex = Enum.IsDefined(state.Sort) ? (int)state.Sort : 0;
            SortDescending = state.SortDescending;
            DateIndex = state.PublishedWithinDays switch { 1 => 1, 7 => 2, 30 => 3, 90 => 4, _ => 0 };
            SeededOnly = state.SeededOnly;
            ExcludeHitAndRun = state.ExcludeHitAndRun;
            _resetting = false;
            Apply();
        }
        finally { _resetting = false; _suppressFilterChanged--; }
    }

    private static void RestoreFacet(MoviePilotResourceFacet facet, IReadOnlyList<string> selected)
    {
        facet.SetChoices(facet.Choices.Select(choice => choice.Value).Concat(selected)
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(value => (value, value)));
        foreach (var choice in facet.Choices) choice.Selected = selected.Contains(choice.Value, StringComparer.OrdinalIgnoreCase);
    }

    private void Apply()
    {
        if (_resetting) return;
        var filter = CaptureFilter();
        RefreshFacetChoices();
        var byResource = new Dictionary<MoviePilotResource, MoviePilotResourceRow>(ReferenceEqualityComparer.Instance);
        foreach (var row in _all) byResource[row.Resource] = row;
        var desired = filter.Apply(_all.Select(row => row.Resource), DateTimeOffset.Now)
            .Select(resource => byResource[resource]).ToList();
        if (_recommendedOnly && _recommendedIndices.Length > 0)
        {
            var currentlyVisible = desired.Where(row => row.Resource.SearchResultIndex is not null)
                .ToDictionary(row => row.Resource.SearchResultIndex!.Value);
            desired = _recommendedIndices.Where(currentlyVisible.ContainsKey)
                .Select(index => currentlyVisible[index]).ToList();
        }

        // 同一完整发布在多个站点出现时只铺一张卡（网页端 TorrentCard 的 more 列表）：先按当前排序排全部
        // 条目，再按“完整发布名＋体积＋媒体身份”归组，组内第一条成为卡片代表，其余进入「更多来源」。
        // 先重置所有行的组关系，避免筛掉成员后旧引用仍挂在卡片上。
        foreach (var row in _all) row.SetMore([]);
        var grouped = new Dictionary<MoviePilotResourceGroup, List<MoviePilotResourceRow>>();
        foreach (var row in desired)
        {
            var group = _groups[row];
            if (!grouped.TryGetValue(group, out var members)) grouped[group] = members = [];
            members.Add(row);
        }
        var cards = new List<MoviePilotResourceRow>();
        var groups = new List<MoviePilotResourceGroup>();
        foreach (var (group, members) in grouped)
        {
            group.Update(members);
            var card = group.Rows[0];
            card.SetMore(group.Rows.Skip(1).ToArray());
            cards.Add(card);
            groups.Add(group);
        }

        var changed = !_visible.SequenceEqual(desired);
        // 先落地可见集合，Rows 的 CollectionChanged 里算推荐范围时看到的已经是这一批。
        _visible = desired;
        Sync(Rows, cards);
        Sync(Groups, groups);
        if (changed) VisibleResourcesChanged?.Invoke(this, EventArgs.Empty);
        RefreshFilterCards();
        Sync(ActiveChoices, Facets.SelectMany(facet => facet.Choices).Where(choice => choice.Selected)
            .Concat(EpisodeCards.Where(choice => choice.Selected && choice.Value != AllEpisodes))
            .Concat(LabelCards.Where(choice => choice.Selected && choice.Value != AllLabels))
            .Concat(DateCards.Where(choice => choice.Selected && choice.Value != "0")).ToArray());
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(NoMatchesVisibility));
        OnPropertyChanged(nameof(ActiveChoicesVisibility));
        OnPropertyChanged(nameof(ResetVisibility));
        OnPropertyChanged(nameof(EpisodeVisibility));
        OnPropertyChanged(nameof(LabelVisibility));
        OnPropertyChanged(nameof(AdvancedSummary));
        var applied = CaptureFilter();
        var filterChanged = _appliedFilter is null || !SameFilter(_appliedFilter, applied);
        _appliedFilter = applied;
        if (filterChanged && _suppressFilterChanged == 0) FilterChanged?.Invoke();
    }

    private static bool SameFilter(MoviePilotResourceFilter left, MoviePilotResourceFilter right) =>
        left.Text == right.Text && left.Label == right.Label && left.Season == right.Season && left.Episode == right.Episode
        && left.Sort == right.Sort && left.SortDescending == right.SortDescending && left.SeededOnly == right.SeededOnly
        && left.ExcludeHitAndRun == right.ExcludeHitAndRun && left.PublishedWithinDays == right.PublishedWithinDays
        && new[] { left.Sites, left.SeasonEpisodes, left.WebSources, left.Subtitles, left.Promotions,
            left.VideoCodecs, left.Editions, left.Resolutions, left.ReleaseGroups }
            .Zip(new[] { right.Sites, right.SeasonEpisodes, right.WebSources, right.Subtitles, right.Promotions,
                right.VideoCodecs, right.Editions, right.Resolutions, right.ReleaseGroups })
            .All(pair => pair.First.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(pair.Second));

    private void RefreshFilterCards()
    {
        _syncingCards = true;
        try
        {
            SyncFilterCards(EpisodeCards, Episodes.Select(value => (value, value)), "集", AllEpisodes,
                () => SelectedEpisode, value => SelectedEpisode = value);
            SyncFilterCards(LabelCards, Labels.Select(value => (value, value)), "标签", AllLabels,
                () => SelectedLabel, value => SelectedLabel = value);
            SyncFilterCards(DateCards, DateLabels.Select((label, index) => (index.ToString(CultureInfo.InvariantCulture), label)),
                "发布时间", "0", () => DateIndex.ToString(CultureInfo.InvariantCulture),
                value => DateIndex = int.Parse(value, CultureInfo.InvariantCulture));
        }
        finally { _syncingCards = false; }
    }

    private void SyncFilterCards(ObservableCollection<MoviePilotResourceChoice> cards,
        IEnumerable<(string Value, string Label)> values, string category, string all, Func<string> current, Action<string> select)
    {
        var desired = new List<MoviePilotResourceChoice>();
        foreach (var (value, label) in values)
        {
            var card = cards.FirstOrDefault(choice => choice.Value == value);
            if (card is null)
            {
                MoviePilotResourceChoice? created = null;
                created = new(value, label, category, () =>
                {
                    if (_syncingCards || created is null || !cards.Contains(created)) return;
                    if (created.Selected) select(value);
                    else if (current() == value) select(all);
                    // 再点“不限”不能把唯一选中态抹掉；重入由 _syncingCards 挡住。
                    RefreshFilterCards();
                });
                card = created;
            }
            desired.Add(card);
        }
        Sync(cards, desired);
        foreach (var card in cards) card.Selected = card.Value == current();
    }

    internal static void Sync<T>(ObservableCollection<T> rows, IReadOnlyList<T> desired) where T : class
    {
        var keep = desired.ToHashSet();
        for (var index = rows.Count - 1; index >= 0; index--)
            if (!keep.Contains(rows[index])) rows.RemoveAt(index);
        for (var index = 0; index < desired.Count; index++)
        {
            if (index < rows.Count && ReferenceEquals(rows[index], desired[index])) continue;
            var existing = rows.IndexOf(desired[index]);
            if (existing >= 0) rows.Move(existing, index);
            else rows.Insert(index, desired[index]);
        }
    }

    private static int? SelectedNumber(string? value) => value is { Length: > 1 } &&
        int.TryParse(value.AsSpan(1), out var number) ? number : null;

    /// <summary>集号下拉的候选：meta 解析出来的集号，再补上这次搜索种下的目标集（没有就原样）——
    /// 自动筛选被清除或重置后，那个集号还得选得回来。</summary>
    private IEnumerable<int> EpisodeChoices(IEnumerable<int> parsed) =>
        _seededEpisode is { } seeded ? parsed.Append(seeded) : parsed;

    /// <summary>集号在下拉里的写法，和 FillNumbers 的「E」前缀同一格式。</summary>
    private static string EpisodeChoice(int episode) => $"E{episode:00}";

    private static void FillNumbers(ObservableCollection<string> choices, string all, string prefix, IEnumerable<int> values)
    {
        Sync(choices, new[] { all }.Concat(values.Distinct().Order().Select(value => $"{prefix}{value:00}")).ToArray());
    }

    private static void FillChoices(ObservableCollection<string> choices, string all, IEnumerable<string?> values)
    {
        Sync(choices, new[] { all }.Concat(values.Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)).ToArray());
    }
}

/// <summary>One result-filter group. Its choices belong to this result batch and never trigger a new search.</summary>
public sealed partial class MoviePilotResourceFacet(string key, string label, string glyph, Action changed) : ObservableObject
{
    private bool _settingAll;
    public string Key { get; } = key;
    public string Label { get; } = label;
    public string Glyph { get; } = glyph;
    public ObservableCollection<MoviePilotResourceChoice> Choices { get; } = [];
    public IReadOnlyList<string> Selected => Choices.Where(choice => choice.Selected).Select(choice => choice.Value).ToArray();
    public string Summary => FormatSummary(Choices.Count(choice => choice.Selected));
    internal string WidestSummary => FormatSummary(Choices.Count);
    private string FormatSummary(int count) => count == 0 ? Label : $"{Label} · {count}";
    public Visibility Visibility => Choices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SelectionVisibility => Choices.Any(choice => choice.Selected) ? Visibility.Visible : Visibility.Collapsed;

    internal void SetChoices(IEnumerable<(string Value, string Label)> values)
    {
        var desired = values.Select(item => Choices.FirstOrDefault(choice =>
            string.Equals(choice.Value, item.Value, StringComparison.OrdinalIgnoreCase))
            ?? new MoviePilotResourceChoice(item.Value, item.Label, Label, Changed)).ToArray();
        MoviePilotResourceBrowserViewModel.Sync(Choices, desired);
        Announce();
    }

    internal void SetAll(bool selected)
    {
        _settingAll = true;
        foreach (var choice in Choices) choice.Selected = selected;
        _settingAll = false;
        Announce();
        changed();
    }

    [RelayCommand] private void SelectAll() => SetAll(true);
    [RelayCommand] private void Clear() => SetAll(false);

    internal void Announce()
    {
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Visibility));
        OnPropertyChanged(nameof(SelectionVisibility));
    }

    private void Changed()
    {
        if (_settingAll) return;
        Announce();
        changed();
    }
}

public sealed partial class MoviePilotResourceChoice(string value, string label, string category, Action changed) : ObservableObject
{
    public string Value { get; } = value;
    public string Label { get; } = label;
    public string FilterLabel => $"{category} · {Label}";
    public string RemoveName => $"移除筛选：{category} · {Label}";
    public Visibility CheckVisibility => Selected ? Visibility.Visible : Visibility.Collapsed;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CheckVisibility))]
    public partial bool Selected { get; set; }
    partial void OnSelectedChanged(bool value) => changed();
    [RelayCommand] private void Remove() => Selected = false;
}

public sealed partial class MoviePilotResourceGroup : ObservableObject
{
    public MoviePilotResourceGroup(IReadOnlyList<MoviePilotResourceRow> rows)
    {
        Title = rows[0].Title;
        IsExpanded = rows.Count == 1;
        foreach (var row in rows) Rows.Add(row);
    }

    public string Title { get; }
    public ObservableCollection<MoviePilotResourceRow> Rows { get; } = [];
    [ObservableProperty] public partial bool IsExpanded { get; set; }
    public string Summary => string.Join(" · ", new[]
    {
        $"{Rows.Select(row => row.SiteName).Distinct().Count()} 个站点",
        Rows.FirstOrDefault()?.Resource.Resolution,
        Rows.FirstOrDefault()?.Resource.SizeText,
        string.Join(" / ", Rows.Select(row => row.SiteName).Where(name => name.Length > 0).Distinct())
    }.Where(text => !string.IsNullOrEmpty(text)));

    internal void Update(IReadOnlyList<MoviePilotResourceRow> rows)
    {
        MoviePilotResourceBrowserViewModel.Sync(Rows, rows);
        OnPropertyChanged(nameof(Summary));
    }
}
