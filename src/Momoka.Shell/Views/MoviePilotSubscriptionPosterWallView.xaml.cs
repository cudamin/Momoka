using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>
/// 订阅库「详情」标签的海报墙：电影／电视剧各一面，按当前入口只留相应的一支；汇总库两支都铺。
/// 卡片、海报读取、悬停预览和订阅菜单全部沿用 <see cref="MoviePilotSubscriptionPoster"/> 那一套，
/// 这里只接事件，不另造卡。
/// </summary>
public sealed partial class MoviePilotSubscriptionPosterWallView : UserControl
{
    private readonly MoviePilotHomeSubscriptions _standalone = new();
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
        ViewModel.UseConfirm(ConfirmDialog.For(this, dialog => MoviePilotDialog.ShowAsync(dialog, service)));
        Bindings.Update();
    }

    /// <summary>松开属主：页面释放时调，之后 <see cref="ViewModel"/> 回到控件自己的备用属主。</summary>
    internal void Detach()
    {
        _owner = null;
        _service = null;
        _open = null;
        Bindings.Update();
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
        if (sender is MoviePilotSubscriptionPoster { Card: { } card }) Open(card);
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
            ViewModel.UseConfirm(ConfirmDialog.For(this, dialog => MoviePilotDialog.ShowAsync(dialog, service)));
        MoviePilotSubscriptionMenu.Create(this, ViewModel, card, () => Open(card), _service).ShowAt(poster.MenuAnchor);
    }
}
