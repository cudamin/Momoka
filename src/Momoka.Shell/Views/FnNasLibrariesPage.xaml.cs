using Microsoft.Extensions.DependencyInjection;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class FnNasLibrariesPage : FnNasSessionPage
{
    internal override FnNasLibrariesViewModel ViewModel { get; } = new();
    private readonly FnNasAdminDialogs _dialogs = new("FnNasLibrariesConfirmDialog", () => UiText.Translate("取消"));

    public FnNasLibrariesPage()
    {
        InitializeComponent();

        // Only fixed, index-based choices are localized; selected values keep their original indices.
        for (var index = 0; index < FnNasPlaylistMode.Items.Count; index++)
            if (FnNasPlaylistMode.Items[index] is string label) FnNasPlaylistMode.Items[index] = UiText.Translate(label);
        for (var index = 0; index < FnNasPlaylistRefresh.Items.Count; index++)
            if (FnNasPlaylistRefresh.Items[index] is string label) FnNasPlaylistRefresh.Items[index] = UiText.Translate(label);
        for (var index = 0; index < FnNasViewType.Items.Count; index++)
            if (FnNasViewType.Items[index] is string label) FnNasViewType.Items[index] = UiText.Translate(label);
        ViewModel.UseConfirm(_dialogs.For(this));
        ViewModel.PickPlaylist = () => FnNasPlaylistFile.PickAsync(XamlRoot);
    }

    internal override void Attach(FnNasPageRequest request)
    {
        base.Attach(request);
        ViewModel.UseRemovalService(request.Services.GetRequiredService<Momoka.Shell.Services.FnNasLibraryRemovalService>());
    }

    internal override async Task LoadAsync(FnNasPageRequest request)
    {
        await base.LoadAsync(request);
        // 等候期间页面可能已进入另一个来源。只打开本次导航指定的库。
        if (!ReferenceEquals(request, NavigationRequest) || request.LibraryId is not { Length: > 0 } id || !ViewModel.CanUse) return;
        var row = ViewModel.Libraries.FirstOrDefault(library => string.Equals(library.Id, id, StringComparison.Ordinal));
        if (row is not null) await ViewModel.OpenAsync(row);
    }

    private async void OnLibraryClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FnNasLibraryRow row) await ViewModel.OpenAsync(row);
    }
    private async void OnScan(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FnNasLibraryRow row }) await ViewModel.ScanAsync(row);
    }
    private async void OnMoveUp(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FnNasLibraryRow row }) await ViewModel.MoveAsync(row, -1);
    }
    private async void OnMoveDown(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FnNasLibraryRow row }) await ViewModel.MoveAsync(row, 1);
    }
    private void OnRemoveFolder(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FnNasChoice row }) ViewModel.RemoveFolder(row);
    }
    private async void OnDirectoryClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FnNasChoice row) await ViewModel.BrowseDirectoryAsync(row);
    }

    internal override void CloseDialog()
    {
        if (_dialogs.Current is FnNasRemovedFilesDialog recovery) recovery.Release();
        else _dialogs.Current?.Hide();
    }
}
