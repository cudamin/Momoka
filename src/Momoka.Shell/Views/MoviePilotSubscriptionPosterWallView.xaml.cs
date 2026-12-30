using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>
/// 订阅库「详情」标签的海报墙：电影／电视剧各一面，按当前入口只留相应的一支；汇总库两支都铺。
/// 卡片、海报读取、悬停预览和订阅菜单全部沿用 <see cref="MoviePilotSubscriptionPoster"/> 那一套，
/// 这里只接事件，不另造卡。
/// <para>
/// 格宽照媒体库（<see cref="LibraryCardMetrics.FitWall"/>）：先按目标 170 定列数，再把可用宽度摊给
/// 这几列，卡片按格宽画 —— 从前写死 170、外部再让 18 的缝，窗口一宽右边就空一片。
/// </para>
/// </summary>
public sealed partial class MoviePilotSubscriptionPosterWallView : UserControl
{
    private readonly MoviePilotHomeSubscriptions _standalone = new();
    private readonly List<ObservableCollection<MoviePilotSubscriptionCard>> _observed = [];
    private MoviePilotHomeSubscriptions? _owner;
    private MoviePilotService? _service;
    private Action<MoviePilotSubscription>? _open;
    private string _key = MoviePilotSubscriptionsRequest.LibraryKey;
    private bool _showHeads = true;

    internal MoviePilotSubscriptionsViewModel ViewModel => (_owner ?? _standalone).ViewModel;

    public MoviePilotSubscriptionPosterWallView() => InitializeComponent();

    /// <summary>接到宿主页面自己的订阅数据上；<paramref name="showHeads"/> 只在汇总库那支为真，避免与页标题重名。</summary>
    internal void Attach(MoviePilotHomeSubscriptions owner, MoviePilotService service,
        Action<MoviePilotSubscription>? open, string key, bool showHeads)
    {
        _owner = owner;
        _service = service;
        _open = open;
        _key = key;
        _showHeads = showHeads;
        ViewModel.UseConfirm(ConfirmDialog.ForLibrary(this, dialog => MoviePilotDialog.ShowAsync(dialog, service)));
        Observe(ViewModel.Movies);
        Observe(ViewModel.Series);
        Bindings.Update();
        ApplyWallMetrics(WallRoot.ActualWidth);
    }

    /// <summary>松开属主：页面释放时调，之后 <see cref="ViewModel"/> 回到控件自己的备用属主。</summary>
    internal void Detach()
    {
        foreach (var cards in _observed) cards.CollectionChanged -= OnCardsChanged;
        _observed.Clear();
        _owner = null;
        _service = null;
        _open = null;
        Bindings.Update();
    }

    private void Observe(ObservableCollection<MoviePilotSubscriptionCard> cards)
    {
        if (_observed.Contains(cards)) return;
        _observed.Add(cards);
        cards.CollectionChanged += OnCardsChanged;
    }

    private void OnCardsChanged(object? sender, NotifyCollectionChangedEventArgs args) => ApplyWallMetrics(WallRoot.ActualWidth);

    private void OnWallSizeChanged(object sender, SizeChangedEventArgs args) => ApplyWallMetrics(args.NewSize.Width);

    /// <summary>
    /// 与媒体库同一套算法（<see cref="LibraryCardMetrics.FitWall"/>，列距 16／行距 24 写在 XAML 里）：
    /// 列数、格宽一次算齐，再把格宽写回墙里每一张卡 —— 卡片自己的宽度和封面解码宽都跟着它走。
    /// </summary>
    private void ApplyWallMetrics(double available)
    {
        if (!double.IsFinite(available) || available <= 0) return;
        var (columns, cell) = LibraryCardMetrics.FitWall(available, CardSize.PosterWidth);
        foreach (var layout in new[] { MoviesLayout, SeriesLayout })
        {
            layout.MinItemWidth = cell;
            layout.MaximumRowsOrColumns = columns;
        }
        ApplyCardWidth(ViewModel.Movies, cell);
        ApplyCardWidth(ViewModel.Series, cell);
    }

    private static void ApplyCardWidth(ObservableCollection<MoviePilotSubscriptionCard> cards, int width)
    {
        foreach (var card in cards) card.CardWidth = width;
    }

    private Visibility HeadsVisibility => _showHeads ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>电影这一支：入口不是电视剧、且这一排有东西或有提示，才留位置。</summary>
    private Visibility MoviesSectionVisibility(Visibility visible, bool notice)
        => _key != HomeLayout.MoviePilotSeries && (visible == Visibility.Visible || notice)
            ? Visibility.Visible : Visibility.Collapsed;

    private Visibility SeriesSectionVisibility(Visibility visible, bool notice)
        => _key != HomeLayout.MoviePilotMovies && (visible == Visibility.Visible || notice)
            ? Visibility.Visible : Visibility.Collapsed;

    private void Open(MoviePilotSubscriptionCard card)
    {
        if (ViewModel.Owns(card)) _open?.Invoke(card.Subscription);
    }

    private void OnPosterOpen(object? sender, EventArgs args)
    {
        if (sender is not MoviePilotSubscriptionPoster { Card: { } card } poster
            || !ViewModel.Owns(card) || _open is null) return;
        Page? page = null;
        for (var parent = VisualTreeHelper.GetParent(this); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is Page owner) { page = owner; break; }
        if (page is null) { Open(card); return; }
        MoviePilotPosterTransition.Navigate(page, poster.ConnectedPosterSurface, poster.ConnectedPosterBrush, card.Subscription.Media,
            () => Open(card));
    }

    private void OnPosterRequested(object? sender, EventArgs args)
    {
        if (sender is MoviePilotSubscriptionPoster { Card: { } card }) _ = ViewModel.LoadPosterAsync(card);
    }

    private void OnPosterPreviewRequested(object? sender, EventArgs args)
    {
        if (sender is MoviePilotSubscriptionPoster { Card: { } card }) _ = ViewModel.LoadPreviewBackdropAsync(card);
    }

    private void OnPosterDetailsRequested(object? sender, EventArgs args)
    {
        if (sender is MoviePilotSubscriptionPoster { Card: { } card }) Open(card);
    }

    /// <summary>悬停预览右上角的「编辑订阅」：这条标签里唯一会打开编辑弹窗的入口。</summary>
    private void OnPosterEditRequested(object? sender, EventArgs args)
    {
        if (sender is not MoviePilotSubscriptionPoster { Card: { } card }) return;
        _ = ViewModel.EditAsync(card,
            (subscription, save, remove) => MoviePilotSubscriptionEditor.ShowAsync(this, subscription, _service, save, remove));
    }

    private void OnPosterMenu(object? sender, EventArgs args)
    {
        if (sender is not MoviePilotSubscriptionPoster { Card: { } card } poster) return;
        if (_service is { } service)
            ViewModel.UseConfirm(ConfirmDialog.ForLibrary(this, dialog => MoviePilotDialog.ShowAsync(dialog, service)));
        MoviePilotSubscriptionMenu.Create(this, ViewModel, card, () => Open(card), _service).ShowAtMenuAnchor(poster.MenuAnchor);
    }
}
