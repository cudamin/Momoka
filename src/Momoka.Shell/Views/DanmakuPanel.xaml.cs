using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Mpv;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>集成播放页的弹幕面板。请求与偏好写入在驻留 view model，页面只画与接输入。</summary>
public sealed partial class DanmakuPanel : UserControl
{
    private PlayerViewModel? _viewModel;
    private PlayerViewModel.InteractionContext _context;
    private readonly ObservableCollection<DanmakuSearchHit> _dandanResults = [];
    private readonly ObservableCollection<DanmakuSearchHit> _customResults = [];
    private SearchPane _dandanPane = null!;
    private SearchPane _customPane = null!;
    private bool _seeding;
    private bool _sourceModeSeeding;
    private bool _changingSourceMode;
    private bool _selectionSync;
    private IReadOnlyList<DanmakuSource> _searchSources = [];
    private bool _closed;
    private int _candidatesVersion = -1;
    private readonly ObservableCollection<string> _fontFamilies = [];

    public DanmakuPanel()
    {
        InitializeComponent();
        DensityModeBox.ItemsSource = new[] { "正常", "较多", "重叠" }.Select(UiText.Translate).ToArray();
        BorderStyleBox.ItemsSource = new[] { "描边", "重墨", "45° 投影" }.Select(UiText.Translate).ToArray();
        FontFamilyBox.ItemsSource = _fontFamilies;
        Results.ItemsSource = _dandanResults;
        CustomResults.ItemsSource = _customResults;
        _dandanPane = new(DanmakuSource.DandanPlay, _dandanResults, Results, SearchButton, TitleBox, EpisodeBox,
            MatchModeBox, TmdbIdBox, TmdbRow, null, null);
        _customPane = new(DanmakuSource.DanmuApi, _customResults, CustomResults, CustomSearchButton,
            CustomTitleBox, CustomEpisodeBox, null, null, null, SeasonBox, new(DateYearBox, DateMonthBox, DateDayBox));
        Loaded += (_, _) =>
        {
            _closed = false;
            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged -= OnPlayerChanged;
                _viewModel.PropertyChanged += OnPlayerChanged;
            }
            _ = LoadFontsAsync();
        };
        Unloaded += (_, _) =>
        {
            if (XamlRoot is not null) return;
            Close();
        };
    }

    internal void Attach(PlayerViewModel viewModel)
    {
        ResetPane(_dandanPane);
        ResetPane(_customPane);
        _candidatesVersion = -1;
        _viewModel = viewModel;
        _context = viewModel.CaptureInteraction();
        DataContext = viewModel;
        var title = viewModel.DanmakuSearchTitle;
        var episode = viewModel.DanmakuSearchEpisode;
        TitleBox.Text = title;
        CustomTitleBox.Text = title;
        EpisodeBox.Text = episode;
        CustomEpisodeBox.Text = episode;
        TmdbIdBox.Text = viewModel.DanmakuSearchTmdb?.Id.ToString(CultureInfo.InvariantCulture) ?? "";
        MatchModeBox.SelectedIndex = viewModel.DanmakuSearchTmdb is null ? 0 : 1;
        SeasonBox.Text = viewModel.DanmakuSearchSeason;
        // 首播日期默认留空，只有用户手输或点「自动填充」才参与 danmu_api 筛选。
        DateYearBox.Text = "";
        DateMonthBox.Text = "";
        DateDayBox.Text = "";
        DateHint.Visibility = Visibility.Collapsed;
        SessionMessage.Visibility = Visibility.Collapsed;
        PanelTabs.SelectedItem = DisplayTab;
        SeedSources(viewModel);
        Seed();
    }

    internal void Close()
    {
        if (_closed) return;
        _closed = true;
        CancelPaneSearch(_dandanPane);
        CancelPaneSearch(_customPane);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnPlayerChanged;
        }
    }

    private bool Current()
    {
        if (!_closed && _viewModel is { DanmakuAvailable: true } vm && vm.IsCurrentPlayback(_context)) return true;
        SessionMessage.Text = UiText.Translate("播放或弹幕连接已切换，请重新打开面板。");
        SessionMessage.Visibility = Visibility.Visible;
        ShowToggle.Visibility = Visibility.Collapsed;
        PanelTabs.Visibility = Visibility.Collapsed;
        StatusStrip.Visibility = Visibility.Collapsed;
        Matching.Visibility = Visibility.Collapsed;
        Filters.Visibility = Visibility.Collapsed;
        SettingsButton.Visibility = Visibility.Collapsed;
        Appearance.Visibility = Visibility.Collapsed;
        LoadButton.Visibility = Visibility.Collapsed;
        PanelScroll.ChangeView(null, 0, null, true);
        return false;
    }

    private void OnTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_viewModel is null || !Current()) return;
        SessionMessage.Visibility = Visibility.Collapsed;
        ShowSection();
        PanelScroll.ChangeView(null, 0, null, true);
    }

    private void ShowSection()
    {
        // 关掉显示仍可预先匹配。重新开启后保留原来的选页和输入。
        var show = ShowToggle.IsOn;
        var matching = !show || PanelTabs.SelectedItem == MatchTab;
        PanelTabs.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Matching.Visibility = matching ? Visibility.Visible : Visibility.Collapsed;
        Appearance.Visibility = show && PanelTabs.SelectedItem == DisplayTab ? Visibility.Visible : Visibility.Collapsed;
        Filters.Visibility = show && PanelTabs.SelectedItem == FilterTab ? Visibility.Visible : Visibility.Collapsed;
        StatusStrip.Visibility = Filters.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        LoadButton.Visibility = matching && SelectedHit is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerViewModel.DanmakuShown) && Current()) Seed();
        else if (e.PropertyName == nameof(PlayerViewModel.DanmakuConnectionVersion) && Current() && _viewModel is { } vm)
        {
            ResetPane(_dandanPane);
            ResetPane(_customPane);
            LoadButton.Visibility = Visibility.Collapsed;
            SeedSources(vm);
            SeedSourceModes();
        }
        else if (e.PropertyName == nameof(PlayerViewModel.DanmakuCandidatesVersion) && Current()) SeedCandidates();
        else if (e.PropertyName == nameof(PlayerViewModel.DanmakuAvailable) && _viewModel is { DanmakuAvailable: false }) Current();
    }

    private void Seed()
    {
        if (_viewModel is null) return;
        _seeding = true;
        try
        {
            var settings = _viewModel.DanmakuPreferences;
            ShowToggle.IsOn = settings.Show;
            ShowSection();
            OpacitySlider.Value = settings.Opacity;
            FontSlider.Value = settings.FontSize;
            SpeedSlider.Value = settings.Speed;
            AreaSlider.Value = settings.Area;
            DensitySlider.Value = settings.Density;
            ScaleCheck.IsChecked = settings.ScaleWithWindow;
            SubtitleCheck.IsChecked = settings.AvoidSubtitles;
            OverlapCheck.IsChecked = settings.PreventOverlap;
            OverlapCheck.Visibility = settings.DensityMode == 2 ? Visibility.Collapsed : Visibility.Visible;
            SpeedSyncCheck.IsChecked = settings.SpeedSyncPlayback;
            BoldCheck.IsChecked = settings.Bold;
            DensityModeBox.SelectedIndex = settings.DensityMode;
            BorderStyleBox.SelectedIndex = settings.BorderStyle;
            if (!_fontFamilies.Contains(settings.FontFamily)) _fontFamilies.Insert(0, settings.FontFamily);
            FontFamilyBox.SelectedItem = settings.FontFamily;
            ScrollCheck.IsChecked = settings.Scroll;
            TopCheck.IsChecked = settings.Top;
            BottomCheck.IsChecked = settings.Bottom;
            ColorCheck.IsChecked = settings.Color;
            RepeatCheck.IsChecked = settings.Deduplicate;
            if (BlockBox.FocusState == FocusState.Unfocused) BlockBox.Text = settings.BlockedWords;
            Labels();
        }
        finally { _seeding = false; }
        SeedSourceModes();
        SeedCandidates();
    }

    private async Task LoadFontsAsync()
    {
        if (_viewModel is null) return;
        var catalogue = await _viewModel.DanmakuFontsAsync().ConfigureAwait(true);
        if (_closed || _viewModel is null || XamlRoot is null) return;
        _seeding = true;
        try
        {
            _fontFamilies.Clear();
            foreach (var family in catalogue.Families) _fontFamilies.Add(family.Name);
        }
        finally { _seeding = false; }
        if (Current()) Seed();
    }

    private async void OnSearch(object sender, RoutedEventArgs e)
    {
        if (!Current() || _viewModel is null) return;
        var pane = ReferenceEquals(sender, CustomSearchButton) ? _customPane : _dandanPane;
        if (!IsActivePane(pane)) return;
        ClearSelection();
        SessionMessage.Visibility = Visibility.Collapsed;
        int? season = null;
        DanmakuAirDate? airDate = null;
        DandanPlayTmdbId? tmdb = null;
        // 隐藏的集数框里可能还留着草稿；电影不带集数发请求。
        var episode = pane.Episode.Visibility == Visibility.Visible ? pane.Episode.Text.Trim() : null;
        if (pane.Official && pane.Mode?.SelectedIndex == 1)
        {
            if (!int.TryParse(pane.Tmdb?.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            {
                SearchMessage(UiText.Translate("TMDB ID 请输入正整数，或切换到片名匹配。"));
                return;
            }
            tmdb = new(id, _viewModel.DanmakuSearchIsMovie);
        }
        if (!pane.Official)
        {
            // 电影没有季；隐藏的季草稿不参与校验或请求，避免换片后把上一部剧的季号带出去。
            if (pane.Season is { Visibility: Visibility.Visible }
                && !TryOptionalNumber(pane.Season.Text, 0, 99, out season))
            {
                SearchMessage(UiText.Translate("季数请输入 0～99 的整数，留空表示不限。"));
                return;
            }
            if (pane.Date is { } fields)
            {
                var text = AirDateText(fields);
                if (text is null)
                {
                    SearchMessage(UiText.Translate("首播日期请填写四位年份；月、日可留空或成对填写。"));
                    return;
                }
                if (text.Length > 0)
                {
                    if (!DanmakuAirDate.TryParse(text, out var parsedDate))
                    {
                        SearchMessage(UiText.Translate("首播日期请填写有效的年月日，例如 2024-04-07。"));
                        return;
                    }
                    airDate = parsedDate;
                }
            }
        }
        CancelPaneSearch(pane);
        var cancellation = new CancellationTokenSource();
        pane.Cancellation = cancellation;
        var request = ++pane.Request;
        var connectionVersion = _viewModel.DanmakuConnectionVersion;
        pane.Button.IsEnabled = false;
        pane.Touched = true;
        try
        {
            var batches = await _viewModel.SearchDanmakuSourcesAsync(pane.Title.Text, episode, season, airDate, tmdb,
                only: [pane.Source], cancellationToken: cancellation.Token).ConfigureAwait(true);
            if (request != pane.Request || !Current() || connectionVersion != _viewModel.DanmakuConnectionVersion) return;
            pane.Results.Clear();
            pane.ConnectionVersion = connectionVersion;
            foreach (var batch in batches)
            {
                foreach (var match in batch.Result.Episodes)
                    pane.Results.Add(new DanmakuSearchHit(match, pane.Source, ""));
            }
            UpdatePaneResults(pane);
        }
        catch (OperationCanceledException)
        {
            // 关闭、切换来源或匹配方式会取消请求；取消不作为搜索失败提示。
        }
        catch (Exception)
        {
            if (!_closed && request == pane.Request && IsActivePane(pane) && Current()
                && connectionVersion == _viewModel.DanmakuConnectionVersion)
                SearchMessage(UiText.Translate("搜索弹幕失败，请稍后重试。"));
        }
        finally
        {
            if (ReferenceEquals(pane.Cancellation, cancellation)) pane.Cancellation = null;
            cancellation.Dispose();
            if (!_closed && request == pane.Request) pane.Button.IsEnabled = true;
        }
    }

    private void SearchMessage(string message)
    {
        SessionMessage.Text = message;
        SessionMessage.Visibility = Visibility.Visible;
        SessionMessage.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    /// <summary>年／月／日三格拼成 danmu_api 的筛选值：都空返回空串，只有年返回年份，月日必须成对。</summary>
    private static string? AirDateText(DateFields fields)
    {
        var year = fields.Year.Text.Trim();
        var month = fields.Month.Text.Trim();
        var day = fields.Day.Text.Trim();
        if (year.Length == 0 && month.Length == 0 && day.Length == 0) return "";
        if (year.Length != 4 || !int.TryParse(year, NumberStyles.None, CultureInfo.InvariantCulture, out _)) return null;
        if (month.Length == 0 && day.Length == 0) return year;
        if (month.Length == 0 || day.Length == 0) return null;
        return $"{year}-{month.PadLeft(2, '0')}-{day.PadLeft(2, '0')}";
    }

    private async void OnAutoFillDate(object sender, RoutedEventArgs e)
    {
        if (!Current() || _viewModel is null || !IsActivePane(_customPane)) return;
        var connection = _viewModel.DanmakuConnectionVersion;
        AutoFillDateButton.IsEnabled = false;
        DateHint.Visibility = Visibility.Collapsed;
        try
        {
            var text = await _viewModel.DanmakuEntryAirDateAsync().ConfigureAwait(true);
            if (!Current() || connection != _viewModel.DanmakuConnectionVersion) return;
            if (text.Length == 0)
            {
                DateHint.Text = UiText.Translate("当前条目没有可用的首播日期，请手动填写。");
                DateHint.Visibility = Visibility.Visible;
                return;
            }
            var parts = text.Split('-', StringSplitOptions.TrimEntries);
            DateYearBox.Text = parts[0];
            DateMonthBox.Text = parts.Length == 3 ? parts[1] : "";
            DateDayBox.Text = parts.Length == 3 ? parts[2] : "";
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!_closed && Current() && connection == _viewModel.DanmakuConnectionVersion)
            {
                DateHint.Text = UiText.Translate("无法获取首播日期，请手动填写。");
                DateHint.Visibility = Visibility.Visible;
            }
        }
        finally { if (!_closed) AutoFillDateButton.IsEnabled = true; }
    }

    private static bool TryOptionalNumber(string? text, int minimum, int maximum, out int? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!int.TryParse(text.Trim(), out var parsed) || parsed < minimum || parsed > maximum) return false;
        value = parsed;
        return true;
    }

    private bool IsActivePane(SearchPane pane) => Matching.Visibility == Visibility.Visible
        && (pane.Official ? DandanSearchSection : CustomSearchSection).Visibility == Visibility.Visible;

    private DanmakuSearchHit? SelectedHit => IsActivePane(_customPane) ? CustomResults.SelectedItem as DanmakuSearchHit
        : IsActivePane(_dandanPane) ? Results.SelectedItem as DanmakuSearchHit : null;

    private void OnResultSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_selectionSync) return;
        _selectionSync = true;
        try
        {
            if (ReferenceEquals(sender, Results) && Results.SelectedItem is not null) CustomResults.SelectedItem = null;
            else if (ReferenceEquals(sender, CustomResults) && CustomResults.SelectedItem is not null) Results.SelectedItem = null;
        }
        finally { _selectionSync = false; }
        LoadButton.Visibility = SelectedHit is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearSelection()
    {
        _selectionSync = true;
        try
        {
            Results.SelectedItem = null;
            CustomResults.SelectedItem = null;
            LoadButton.Visibility = Visibility.Collapsed;
        }
        finally { _selectionSync = false; }
    }

    private async void OnLoad(object sender, RoutedEventArgs e)
    {
        if (!Current() || _viewModel is null || SelectedHit is not { } hit) return;
        var pane = hit.Source == DanmakuSource.DanmuApi ? _customPane : _dandanPane;
        if (!pane.Results.Contains(hit) || pane.ConnectionVersion != _viewModel.DanmakuConnectionVersion) return;
        LoadButton.IsEnabled = false;
        try { await _viewModel.LoadDanmakuAsync(hit.Episode, hit.Source).ConfigureAwait(true); }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!_closed && Current() && IsActivePane(pane) && pane.ConnectionVersion == _viewModel.DanmakuConnectionVersion)
                SearchMessage(UiText.Translate("加载弹幕失败，请重试。"));
        }
        finally { if (!_closed) LoadButton.IsEnabled = true; }
    }

    private void SeedSources(PlayerViewModel viewModel)
    {
        var options = viewModel.DanmakuSearchSources();
        _searchSources = [.. options.Select(option => option.Source)];
        var singleSource = options.Count == 1;
        SearchHeadingRow.Visibility = options.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SingleLibrary.Visibility = singleSource ? Visibility.Visible : Visibility.Collapsed;
        SingleSourceLabel.Visibility = singleSource ? Visibility.Visible : Visibility.Collapsed;
        SingleSourceLabel.Text = singleSource ? UiText.Translate(options[0].Label) : "";
        SearchTabs.Visibility = options.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (singleSource) SearchTabs.SelectedItem = options[0].Source == DanmakuSource.DanmuApi ? CustomSectionLabel : DandanSectionLabel;
        UpdateSections();
    }

    private void OnSearchTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_viewModel is null || !Current()) return;
        ClearSelection();
        SessionMessage.Visibility = Visibility.Collapsed;
        UpdateSections();
    }

    private void UpdateSections()
    {
        var official = _searchSources.Contains(DanmakuSource.DandanPlay);
        var custom = _searchSources.Contains(DanmakuSource.DanmuApi);
        var useCustom = custom && (!official || SearchTabs.SelectedItem == CustomSectionLabel);
        DandanSearchSection.Visibility = official && !useCustom ? Visibility.Visible : Visibility.Collapsed;
        CustomSearchSection.Visibility = useCustom ? Visibility.Visible : Visibility.Collapsed;
        var movie = _viewModel?.DanmakuSearchIsMovie == true;
        _dandanPane.UpdateVisibility(movie);
        _customPane.UpdateVisibility(movie);
    }

    private void OnMatchModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_viewModel is null || !Current()) return;
        ResetPane(_dandanPane);
        LoadButton.Visibility = Visibility.Collapsed;
        UpdateSections();
        SessionMessage.Visibility = Visibility.Collapsed;
    }

    private static void CancelPaneSearch(SearchPane pane)
    {
        pane.Cancellation?.Cancel();
        pane.Cancellation = null;
    }

    private void ResetPane(SearchPane pane)
    {
        pane.Request++;
        CancelPaneSearch(pane);
        pane.Results.Clear();
        pane.Touched = false;
        pane.ConnectionVersion = 0;
        pane.List.Visibility = Visibility.Collapsed;
        pane.Button.IsEnabled = true;
    }

    private void UpdatePaneResults(SearchPane pane)
    {
        pane.List.Visibility = pane.Results.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (pane.Results.Count == 0 || !IsActivePane(pane)) return;
        // 列表刚拿到项时还没有高度，立刻 StartBringIntoView 会空转；先让它自己排一次版再滚。
        pane.List.UpdateLayout();
        pane.List.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    /// <summary>首播日期的三个输入格：年必填，月、日可留空或成对填写。</summary>
    private sealed record DateFields(TextBox Year, TextBox Month, TextBox Day);

    /// <summary>一个来源的输入、搜索按钮与结果栏；两份互不共享草稿、请求代次或取消。</summary>
    private sealed class SearchPane(
        DanmakuSource source,
        ObservableCollection<DanmakuSearchHit> results,
        ListView list,
        Button button,
        TextBox title,
        TextBox episode,
        ComboBox? mode,
        TextBox? tmdb,
        Grid? tmdbRow,
        TextBox? season,
        DateFields? date)
    {
        internal DanmakuSource Source { get; } = source;
        internal ObservableCollection<DanmakuSearchHit> Results { get; } = results;
        internal ListView List { get; } = list;
        internal Button Button { get; } = button;
        internal TextBox Title { get; } = title;
        internal TextBox Episode { get; } = episode;
        internal ComboBox? Mode { get; } = mode;
        internal TextBox? Tmdb { get; } = tmdb;
        internal Grid? TmdbRow { get; } = tmdbRow;
        internal TextBox? Season { get; } = season;
        internal DateFields? Date { get; } = date;
        internal bool Official { get; } = source == DanmakuSource.DandanPlay;
        internal int Request { get; set; }
        internal int ConnectionVersion { get; set; }
        internal CancellationTokenSource? Cancellation { get; set; }
        internal bool Touched { get; set; }

        internal void UpdateVisibility(bool movie)
        {
            var byTmdb = Official && Mode?.SelectedIndex == 1;
            if (TmdbRow is not null) TmdbRow.Visibility = byTmdb ? Visibility.Visible : Visibility.Collapsed;
            Title.Visibility = byTmdb ? Visibility.Collapsed : Visibility.Visible;
            Episode.Visibility = movie ? Visibility.Collapsed : Visibility.Visible;
            // 电影没有季：收起季输入；集数同样不显示、不发送。
            if (Season is not null) Season.Visibility = movie ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void OnShowToggled(object sender, RoutedEventArgs e)
    {
        if (_seeding || _viewModel is null || !Current()) return;
        SessionMessage.Visibility = Visibility.Collapsed;
        _viewModel.ChangeDanmakuPreferences(settings => settings.Show = ShowToggle.IsOn);
        Seed();
        PanelScroll.ChangeView(null, 0, null, true);
    }

    private void SeedSourceModes()
    {
        if (_viewModel is null || _changingSourceMode) return;
        var current = _viewModel.DanmakuPreferences.Source;
        var dandan = _viewModel.DanmakuSourceReady(DanmakuSource.DandanPlay);
        var custom = _viewModel.DanmakuSourceReady(DanmakuSource.DanmuApi);
        List<SourceModeChoice> choices = [];
        if (dandan || current == DanmakuSourceMode.DandanPlay) choices.Add(new(UiText.Translate("弹弹play"), DanmakuSourceMode.DandanPlay));
        if (custom || current == DanmakuSourceMode.DanmuApi) choices.Add(new("danmu_api", DanmakuSourceMode.DanmuApi));
        if (dandan && custom || current == DanmakuSourceMode.Both) choices.Add(new(UiText.Translate("两者合并"), DanmakuSourceMode.Both));
        _sourceModeSeeding = true;
        try
        {
            SourceModeBox.ItemsSource = choices;
            SourceModeBox.DisplayMemberPath = nameof(SourceModeChoice.Label);
            SourceModeBox.SelectedItem = choices.FirstOrDefault(choice => choice.Mode == current);
            SourceModeSection.Visibility = choices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            MergeHint.Visibility = current == DanmakuSourceMode.Both ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _sourceModeSeeding = false; }
    }

    private void OnSourceModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_sourceModeSeeding || _viewModel is null || !Current()) return;
        if (SourceModeBox.SelectedItem is not SourceModeChoice choice) return;
        if (_viewModel.DanmakuPreferences.Source == choice.Mode) return;
        _changingSourceMode = true;
        try { _viewModel.ChangeDanmakuPreferences(settings => settings.Source = choice.Mode); }
        finally { _changingSourceMode = false; }
        SeedSources(_viewModel);
        SeedSourceModes();
    }

    private sealed record SourceModeChoice(string Label, DanmakuSourceMode Mode);

    /// <summary>自动匹配到零弹幕时，宿主已经把同作品候选算好；面板打开或收到新版本就直接列出来。</summary>
    private void SeedCandidates()
    {
        if (_viewModel is null || _viewModel.DanmakuCandidatesVersion == _candidatesVersion) return;
        _candidatesVersion = _viewModel.DanmakuCandidatesVersion;
        var candidates = _viewModel.DanmakuCandidates;
        if (candidates.Count == 0) return;
        var pane = _viewModel.DanmakuCandidatesSource == DanmakuSource.DanmuApi ? _customPane : _dandanPane;
        if (!_searchSources.Contains(pane.Source) || pane.Touched) return;
        if (!IsLoaded)
        {
            PanelTabs.SelectedItem = MatchTab;
            SearchTabs.SelectedItem = pane.Official ? DandanSectionLabel : CustomSectionLabel;
        }
        pane.Request++;
        CancelPaneSearch(pane);
        pane.Results.Clear();
        pane.Touched = true;
        pane.ConnectionVersion = _viewModel.DanmakuConnectionVersion;
        foreach (var candidate in candidates)
            pane.Results.Add(new DanmakuSearchHit(candidate, pane.Source, ""));
        UpdateSections();
        UpdatePaneResults(pane);
    }

    private void OnStyleChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_seeding || _viewModel is null || !Current()) return;
        _viewModel.ChangeDanmakuPreferences(settings =>
        {
            settings.Opacity = OpacitySlider.Value;
            settings.FontSize = FontSlider.Value;
            settings.Speed = SpeedSlider.Value;
            settings.Area = AreaSlider.Value;
            settings.Density = (int)DensitySlider.Value;
        });
        Labels();
    }

    private void Labels()
    {
        OpacityLabel.Text = $"{OpacitySlider.Value:0}%";
        FontLabel.Text = $"{FontSlider.Value:0}";
        SpeedLabel.Text = $"{SpeedSlider.Value:0.0}×";
        AreaLabel.Text = $"{AreaSlider.Value:0}%";
        DensityLabel.Text = $"{DensitySlider.Value:0}";
    }

    private void OnFiltersChanged(object sender, RoutedEventArgs e)
    {
        if (_seeding || _viewModel is null || !Current()) return;
        _viewModel.ChangeDanmakuPreferences(settings =>
        {
            settings.Scroll = ScrollCheck.IsChecked == true;
            settings.Top = TopCheck.IsChecked == true;
            settings.Bottom = BottomCheck.IsChecked == true;
            settings.Color = ColorCheck.IsChecked == true;
            settings.Deduplicate = RepeatCheck.IsChecked == true;
        });
    }

    private void OnBlockLostFocus(object sender, RoutedEventArgs e)
    {
        if (!_seeding && _viewModel is not null && Current())
            _viewModel.ChangeDanmakuPreferences(settings => settings.BlockedWords = BlockBox.Text);
    }

    private void OnAppearanceChoiceChanged(object sender, SelectionChangedEventArgs e) => ApplyAppearance();
    private void OnAppearanceChanged(object sender, RoutedEventArgs e) => ApplyAppearance();

    private void ApplyAppearance()
    {
        if (_seeding || _viewModel is null || !Current()) return;
        _viewModel.ChangeDanmakuPreferences(settings =>
        {
            settings.ScaleWithWindow = ScaleCheck.IsChecked == true;
            settings.AvoidSubtitles = SubtitleCheck.IsChecked == true;
            settings.PreventOverlap = OverlapCheck.IsChecked == true;
            settings.SpeedSyncPlayback = SpeedSyncCheck.IsChecked == true;
            settings.Bold = BoldCheck.IsChecked == true;
            settings.DensityMode = DensityModeBox.SelectedIndex;
            settings.BorderStyle = BorderStyleBox.SelectedIndex;
            if (FontFamilyBox.SelectedItem is string font) settings.FontFamily = font;
        });
    }

    private void OnRestoreAppearance(object sender, RoutedEventArgs e)
    {
        if (Current()) _viewModel?.ChangeDanmakuPreferences(settings => settings.RestoreAppearance());
    }

    private void OnSettings(object sender, RoutedEventArgs e) => _viewModel?.RequestSettings(PlayerSettingsLinks.For("danmaku")!);
}
