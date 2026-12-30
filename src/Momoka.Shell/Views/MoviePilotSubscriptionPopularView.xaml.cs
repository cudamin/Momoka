using System.Collections.Specialized;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>
/// 热门订阅标签的视图：把排序／风格／评分三项接到 <see cref="MoviePilotPopularViewModel"/>，
/// 胶囊的选中态、滑块防抖和结果模板都住在这里。协议、分页和去重不在视图。
/// </summary>
public sealed partial class MoviePilotSubscriptionPopularView : UserControl
{
    private readonly ViewDebounce _ratingDebounce;
    private bool _syncing;

    internal MoviePilotPopularViewModel ViewModel { get; } = new();

    public MoviePilotSubscriptionPopularView()
    {
        InitializeComponent();

        // 滑块按住拖时会走过每一个整步；等手停下再发请求，和网页端一次选定的手感一致。
        _ratingDebounce = new(DispatcherQueue, TimeSpan.FromMilliseconds(350), ApplyRating);
        Unloaded += (_, _) => _ratingDebounce.Stop();
        Loaded += (_, _) =>
        {
            if (RatingSlider.Value != ViewModel.MinRating) _ratingDebounce.Restart();
        };
        ViewModel.Items.CollectionChanged += OnItemsChanged;
    }

    internal void Deactivate()
    {
        // 先退出查询，再记住手指离开滑块时的值。返回时只需按新值拉一次第一页。
        ViewModel.Deactivate();
        _ratingDebounce.Stop();
        ApplyRating();
    }

    internal void Release()
    {
        _ratingDebounce.Stop();
        ViewModel.Release();
    }

    private void ApplyRating() => ViewModel.SetMinRating(RatingSlider.Value);

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs args) => ApplyWallMetrics(args.NewSize.Width);

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs args) => ApplyWallMetrics(PopularRoot.ActualWidth);

    /// <summary>
    /// 热门海报墙也按媒体库的算法摊格子（<see cref="LibraryCardMetrics.FitWall"/>，目标 152、列距 16、行距 18）：
    /// 窗口变宽时列数与格宽一起变，最后一张贴住右边，不把余量留成一条空带。
    /// </summary>
    private void ApplyWallMetrics(double available)
    {
        if (!double.IsFinite(available) || available <= 0) return;
        var (columns, cell) = LibraryCardMetrics.FitWall(available, 152);
        ResultsLayout.MinItemWidth = cell;
        ResultsLayout.MaximumRowsOrColumns = columns;
        foreach (var card in ViewModel.Items) card.CardWidth = cell;
    }

    /// <summary>页面换连接或换媒体类型后重建筛选条：风格表跟着电影／电视剧换。</summary>
    internal void Refresh()
    {
        _ratingDebounce.Stop();
        _syncing = true;
        RatingSlider.Value = ViewModel.MinRating;
        _syncing = false;
        BuildSortChips();
        BuildGenreChips();
        Bindings.Update();
    }

    private void BuildSortChips()
    {
        SortChips.Children.Clear();
        AddChip(SortChips, UiText.Translate("时间"), MoviePilotPopularFilter.SortTime, "PopularSortTime");
        AddChip(SortChips, UiText.Translate("热度"), MoviePilotPopularFilter.SortCount, "PopularSortCount");
        AddChip(SortChips, UiText.Translate("评分"), MoviePilotPopularFilter.SortRating, "PopularSortRating");
        SyncChecks();
    }

    private void BuildGenreChips()
    {
        GenreChips.Children.Clear();
        AddChip(GenreChips, UiText.Translate("全部"), "", "PopularGenreAll");
        foreach (var genre in ViewModel.Genres)
            AddChip(GenreChips, genre.Label, genre.Id, "PopularGenre" + genre.Id);
        SyncChecks();
    }

    private void AddChip(Panel host, string label, string id, string automationId)
    {
        var chip = new ToggleButton
        {
            Content = label,
            Tag = id,
            Style = (Style)Resources["PopularChipStyle"]
        };
        AutomationProperties.SetAutomationId(chip, automationId);
        AutomationProperties.SetName(chip, label);
        chip.Click += OnChipClick;
        host.Children.Add(chip);
    }

    /// <summary>单选胶囊：点已选中的那颗只把勾按回去，不把筛选清空。</summary>
    private void OnChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: string id } chip) return;
        if (chip.IsChecked != true) chip.IsChecked = true;

        if (SortChips.Children.Contains(chip)) ViewModel.SelectSort(id);
        else ViewModel.SelectGenre(id);
        SyncChecks();
    }

    private void SyncChecks()
    {
        foreach (var chip in SortChips.Children.OfType<ToggleButton>())
            chip.IsChecked = chip.Tag as string == ViewModel.SortType;
        foreach (var chip in GenreChips.Children.OfType<ToggleButton>())
            chip.IsChecked = chip.Tag as string == ViewModel.GenreId;
    }

    private void OnRatingChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (!_syncing && IsLoaded) _ratingDebounce.Restart();
    }

    private void OnOpenCard(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: MoviePilotPopularCard card } button) return;
        Page? page = null;
        for (var parent = VisualTreeHelper.GetParent(this); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is Page owner) { page = owner; break; }
        var surface = (VisualTreeHelper.GetParent(button) as Panel)?.Children.OfType<Border>()
            .FirstOrDefault(element => element.Name == "PopularPosterSurface");
        if (page is null) { _ = ViewModel.OpenAsync(card); return; }
        MoviePilotPosterTransition.Navigate(page, surface, surface?.Background as ImageBrush, card.Media,
            () => _ = ViewModel.OpenAsync(card));
    }

    private void OnRetry(object sender, RoutedEventArgs e) => ViewModel.Retry();

    private void OnLoadMore(object sender, RoutedEventArgs e) => _ = ViewModel.LoadMoreAsync();
}
