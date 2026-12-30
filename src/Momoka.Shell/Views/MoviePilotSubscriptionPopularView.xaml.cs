using System.Collections.Specialized;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>菜单打开时的选项快照。仅点击选项才会提交筛选。</summary>
public sealed record PopularFilterChoice(string AutomationId, string Label, bool IsChecked, Action Select)
{
    public Visibility CheckVisibility => IsChecked ? Visibility.Visible : Visibility.Collapsed;
    public override string ToString() => Label;
}

/// <summary>热门订阅的独立筛选菜单与海报墙。查询和分页由视图模型负责。</summary>
public sealed partial class MoviePilotSubscriptionPopularView : UserControl
{
    private readonly ViewDebounce _ratingDebounce;
    private bool _syncing;

    internal MoviePilotPopularViewModel ViewModel { get; } = new();

    public MoviePilotSubscriptionPopularView()
    {
        InitializeComponent();
        AutomationProperties.SetLabeledBy(SortList, SortButton);
        AutomationProperties.SetLabeledBy(GenreList, GenreButton);
        // 滑块按住拖时会走过每一个整步；等手停下再发请求，和网页端一次选定的手感一致。
        _ratingDebounce = new(DispatcherQueue, TimeSpan.FromMilliseconds(350), ApplyRating);
        Unloaded += (_, _) =>
        {
            _ratingDebounce.Stop();
            CloseMenus();
        };
        Loaded += (_, _) =>
        {
            if (RatingSlider.Value != ViewModel.MinRating) _ratingDebounce.Restart();
        };
        ViewModel.Items.CollectionChanged += OnItemsChanged;
    }

    internal void Deactivate()
    {
        // 先退出查询，再记住手指离开滑块时的值。返回时只需按新值拉一次第一页。
        CloseMenus();
        ViewModel.Deactivate();
        _ratingDebounce.Stop();
        ApplyRating();
    }

    internal void Release()
    {
        _ratingDebounce.Stop();
        CloseMenus();
        ViewModel.Release();
    }

    private void ApplyRating() => ViewModel.SetMinRating(RatingSlider.Value);

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs args)
    {
        RatingFilter.Width = Math.Min(RatingFilter.MaxWidth, args.NewSize.Width);
        ApplyWallMetrics(args.NewSize.Width);
    }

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

    internal void Refresh()
    {
        CloseMenus();
        _ratingDebounce.Stop();
        _syncing = true;
        RatingSlider.Value = ViewModel.MinRating;
        _syncing = false;
        UpdateRatingReadout();
        UpdateLabels();
        Bindings.Update();
    }

    private void OnRatingChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        UpdateRatingReadout();
        if (!_syncing && IsLoaded) _ratingDebounce.Restart();
    }

    private void UpdateRatingReadout()
    {
        RatingReadout.Text = MoviePilotPopularViewModel.RatingLabel(RatingSlider.Value);
        AutomationProperties.SetItemStatus(RatingSlider, RatingReadout.Text);
    }

    private static readonly (string Key, string Label, string AutomationId)[] SortOptions =
    [
        (MoviePilotPopularFilter.SortTime, "时间", "PopularSortTime"),
        (MoviePilotPopularFilter.SortCount, "热度", "PopularSortCount"),
        (MoviePilotPopularFilter.SortRating, "评分", "PopularSortRating")
    ];

    private void UpdateLabels()
    {
        SortButtonText.Text = UiText.Translate(SortOptions.Single(option => option.Key == ViewModel.SortType).Label);
        GenreButtonText.Text = ViewModel.Genres.FirstOrDefault(genre => genre.Id == ViewModel.GenreId)?.Label ?? UiText.Translate("全部");
        AutomationProperties.SetItemStatus(SortButton, SortButtonText.Text);
        AutomationProperties.SetItemStatus(GenreButton, GenreButtonText.Text);
    }

    private void OnMenuOpening(object sender, object e)
    {
        // 每次按当前条件生成勾选状态，电影和电视剧使用各自的风格表。
        if (ReferenceEquals(sender, SortMenu))
            SortList.ItemsSource = SortOptions.Select(option => new PopularFilterChoice(option.AutomationId,
                UiText.Translate(option.Label), ViewModel.SortType == option.Key, () => ViewModel.SelectSort(option.Key))).ToArray();
        else if (ReferenceEquals(sender, GenreMenu))
            GenreList.ItemsSource = ViewModel.Genres.Select(genre => new PopularFilterChoice("PopularGenre" + genre.Id,
                genre.Label, ViewModel.GenreId == genre.Id, () => ViewModel.SelectGenre(genre.Id)))
                .Prepend(new("PopularGenreAll", UiText.Translate("全部"), ViewModel.GenreId.Length == 0, () => ViewModel.SelectGenre(""))).ToArray();
        ChevronFor(sender).Glyph = "\uE70E";
    }

    private void OnGenreMenuOpened(object sender, object e)
    {
        // 弹层在 Opened 后仍会交接初始焦点。每次打开都生成新快照，旧请求不能改动下一次菜单。
        var choices = GenreList.ItemsSource;
        if (GenreList.Items.OfType<PopularFilterChoice>().FirstOrDefault(choice => choice.IsChecked) is not { } current) return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!GenreMenu.IsOpen || !ReferenceEquals(GenreList.ItemsSource, choices) || !GenreList.IsLoaded) return;
            GenreList.UpdateLayout();
            if (GenreList.ContainerFromItem(current) is not ListViewItem row) return;

            // 短表已生成全部行。直接按布局位置移动列表自己的视口，避免异步滚动与首次聚焦互相覆盖。
            for (var parent = VisualTreeHelper.GetParent(row); parent is not null && parent != GenreList;
                parent = VisualTreeHelper.GetParent(parent))
            {
                if (parent is not ScrollViewer scroll) continue;
                var top = row.TransformToVisual(GenreList.ItemsPanelRoot).TransformPoint(new()).Y;
                scroll.ChangeView(null, Math.Clamp(top, 0, scroll.ScrollableHeight), null, disableAnimation: true);
                break;
            }
            row.Focus(FocusState.Programmatic);
        });
    }

    private FontIcon ChevronFor(object menu) => ReferenceEquals(menu, SortMenu) ? SortChevron : GenreChevron;

    private void OnMenuClosed(object sender, object e) => ChevronFor(sender).Glyph = "\uE70D";

    private void OnChoiceClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not PopularFilterChoice choice) return;
        CloseMenus();
        choice.Select();
        UpdateLabels();
    }

    private void CloseMenus()
    {
        if (SortMenu.IsOpen) SortMenu.Hide();
        if (GenreMenu.IsOpen) GenreMenu.Hide();
    }

    private void OnOpenCard(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MoviePilotPopularCard card }) _ = ViewModel.OpenAsync(card);
    }

    private void OnRetry(object sender, RoutedEventArgs e) => ViewModel.Retry();

    private void OnLoadMore(object sender, RoutedEventArgs e) => _ = ViewModel.LoadMoreAsync();
}
