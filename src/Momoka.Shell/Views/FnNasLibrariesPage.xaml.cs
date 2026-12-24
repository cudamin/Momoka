using Microsoft.Extensions.DependencyInjection;
using Momoka.Emby;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

internal sealed record FnNasLibrariesRequest(IServiceProvider Services, string? SourceKey = null)
{
    public string? LibraryId { get; init; }
}

public sealed partial class FnNasLibrariesPage : Page, IShellContent, ISessionScopedPage
{
    private FnNasLibrariesRequest? _request;

    public bool IsCurrentSession => ViewModel.IsCurrentSession;
    public string? SourceKey => ViewModel.SourceKey;
    private readonly FnNasAdminDialogs _dialogs = new("FnNasLibrariesConfirmDialog", () => UiText.Translate("取消"));
    internal FnNasLibrariesViewModel ViewModel { get; } = new();
    public object? NavigationRequest => _request;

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
        Loaded += (_, _) => HomeMotion.Reveal(PageLayout);
        Unloaded += (_, _) => Release();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not FnNasLibrariesRequest request) return;
        _request = request;
        // 此页唯一服务解析点；外部交互通过视图模型及已捕获的会话身份。
        ViewModel.Attach(request.Services.GetRequiredService<EmbySession>(), request.SourceKey);
        ViewModel.UseRemovalService(request.Services.GetRequiredService<Momoka.Shell.Services.FnNasLibraryRemovalService>());
        _ = LoadAsync(request);
    }

    private async Task LoadAsync(FnNasLibrariesRequest request)
    {
        await ViewModel.ReloadAsync();
        // 从库卡「库设置」直达时，列表读完后打开对应库的编辑表单。
        if (request.LibraryId is not { Length: > 0 } id || !ViewModel.CanUse) return;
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

    public void Release()
    {
        ViewModel.Cancel();
        if (_dialogs.Current is FnNasRemovedFilesDialog recovery) recovery.Release();
        else _dialogs.Current?.Hide();
        HomeMotion.Stop(PageLayout);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Release();
        base.OnNavigatedFrom(e);
    }
}
