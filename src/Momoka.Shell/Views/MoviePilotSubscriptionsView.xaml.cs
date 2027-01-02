using Momoka.Shell.ViewModels;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

public sealed partial class MoviePilotSubscriptionsView : UserControl
{
    internal MoviePilotSubscriptionsViewModel? ViewModel => Row?.Owner.ViewModel;

    public static readonly DependencyProperty RowProperty = DependencyProperty.Register(
        nameof(Row), typeof(MoviePilotHomeRow), typeof(MoviePilotSubscriptionsView),
        new PropertyMetadata(null, (owner, _) => ((MoviePilotSubscriptionsView)owner).Bindings.Update()));

    public MoviePilotHomeRow? Row
    {
        get => (MoviePilotHomeRow?)GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    public MoviePilotSubscriptionsView() => InitializeComponent();

    // HomeRows 按 MoviePilotHomeRow.HasContent 选择要展示的排。提示条单独可见时，横排不占位。
    private string CategoryNote(string movies, string series) => Row?.IsMovie == true ? movies : series;
    private Visibility StripVisibility(Visibility movies, Visibility series) => Row?.IsMovie == true ? movies : series;

    private void OnPosterOpen(object? sender, EventArgs args)
    {
        if (Row?.Owner is not { } source || sender is not MoviePilotSubscriptionPoster { Card: { } card } poster
            || !source.ViewModel.Owns(card)) return;
        // 2026-11-29 用户令「首页订阅列表点封面改为进媒体详情页」：编辑订阅留在悬停预览的「编辑订阅」
        // 和「更多」菜单里，封面本身不再直接弹编辑框。
        Page? page = null;
        for (var parent = VisualTreeHelper.GetParent(this); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is Page owner) { page = owner; break; }
        if (page is null) { source.Open(card); return; }
        MoviePilotPosterTransition.Navigate(page, poster.ConnectedPosterSurface, poster.ConnectedPosterBrush, card.Subscription.Media,
            () => source.Open(card));
    }
    private void OnLibraryRequested(object sender, EventArgs args) => Row?.OpenLibrary();
    private void OnPosterRequested(object? sender, EventArgs args)
    { if (sender is MoviePilotSubscriptionPoster { Card: { } card }) _ = ViewModel?.LoadPosterAsync(card); }
    private void OnPosterPreviewRequested(object? sender, EventArgs args)
    { if (sender is MoviePilotSubscriptionPoster { Card: { } card }) _ = ViewModel?.LoadPreviewBackdropAsync(card); }
    private void OnPosterDetailsRequested(object? sender, EventArgs args)
    { if (sender is MoviePilotSubscriptionPoster { Card: { } card }) Row?.Owner.Open(card); }
    /// <summary>悬停预览的编辑入口；封面本身只进详情。</summary>
    private void OnPosterEditRequested(object? sender, EventArgs args)
    {
        if (Row?.Owner is not { } source || sender is not MoviePilotSubscriptionPoster { Card: { } card }) return;
        _ = source.ViewModel.EditAsync(card,
            (subscription, save, remove) => MoviePilotSubscriptionEditor.ShowAsync(this, subscription, source.Service, save, remove));
    }
    private void OnPosterMenu(object? sender, EventArgs args)
    {
        if (Row?.Owner is not { } source || sender is not MoviePilotSubscriptionPoster { Card: { } card } poster) return;
        if (source.Service is { } service)
            source.ViewModel.UseConfirm(ConfirmDialog.ForLibrary(this, dialog => MoviePilotDialog.ShowAsync(dialog, service)));
        MoviePilotSubscriptionMenu.Create(this, source.ViewModel, card, () => source.Open(card), source.Service)
            .ShowAtMenuAnchor(poster.MenuAnchor);
    }
}
