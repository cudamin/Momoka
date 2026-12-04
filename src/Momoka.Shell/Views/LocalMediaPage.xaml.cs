using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

internal sealed record LocalMediaRequest(IServiceProvider Services)
{
    internal Func<HttpMessageHandler>? TmdbTransport { get; init; }
}

public sealed partial class LocalMediaPage : Page, IShellContent
{
    public LocalMediaViewModel ViewModel { get; } = new();
    private LocalMediaRequest? _request;
    private MoviePilotService? _moviePilot;
    private ContentDialog? _confirmation;
    private LocalMediaManageDialog? _manager;
    private bool _released;
    public object? NavigationRequest => _request;

    public LocalMediaPage()
    {
        InitializeComponent();
        ViewModel.Confirm = ConfirmAsync;
    }

    protected override void OnNavigatedTo(NavigationEventArgs args)
    {
        base.OnNavigatedTo(args);
        if (args.Parameter is LocalMediaRequest request) Attach(request);
    }

    internal void Attach(LocalMediaRequest request)
    {
        _request = request;
        _released = false;
        _moviePilot = request.Services.GetRequiredService<MoviePilotService>();
        ViewModel.TmdbTransport = request.TmdbTransport;
        ViewModel.Attach(request.Services.GetRequiredService<ISettingsService>(), request.Services.GetRequiredService<ISecretProtector>(), _moviePilot);
        if (request.Services.GetService<Services.LocalLibraryCoordinator>() is { } coordinator) ViewModel.UseLibraries(coordinator);
        _moviePilot.AvailabilityChanged += AvailabilityChanged;
    }

    private void AvailabilityChanged(object? sender, EventArgs args)
    {
        // 立即取消，避免已排队的 UI 回调让失效连接再执行一个文件。
        if (ViewModel.IsMoviePilot) ViewModel.Stop();
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_released) return;
            if (ViewModel.IsMoviePilot) _manager?.CancelConfirmation();
            ViewModel.RefreshAvailability();
        });
    }

    public static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private void OnNewLibrary(object sender, RoutedEventArgs args) => ViewModel.NewLibrary();
    private async void OnSaveLibraryRow(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: LocalMediaLibraryRow row }) await ViewModel.SaveLibraryAsync(row);
    }
    private async void OnRemoveLibraryRow(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: LocalMediaLibraryRow row }) await ViewModel.RemoveLibraryAsync(row);
    }
    private async void OnPickLibraryDirectory(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: LocalMediaLibraryRow row }) return;
        if (await PickFolderAsync("选择媒体库目录") is { } path && !_released) row.Directory = path;
    }
    private async void OnPickMetadataDirectory(object sender, RoutedEventArgs args)
    {
        if (await PickFolderAsync("选择元数据目录") is { } path && !_released) ViewModel.MetadataDirectory = path;
    }
    private async void OnSaveMetadataDirectory(object sender, RoutedEventArgs args) => await ViewModel.SaveMetadataDirectoryAsync();
    private async void OnResetMetadataDirectory(object sender, RoutedEventArgs args) => await ViewModel.ResetMetadataDirectoryAsync();
    private void OnSaveToken(object sender, RoutedEventArgs args) { ViewModel.SaveToken(LocalMediaToken.Password); LocalMediaToken.Password = ""; }
    private void OnClearToken(object sender, RoutedEventArgs args) { ViewModel.SaveToken(""); LocalMediaToken.Password = ""; }
    private async void OnManageFiles(object sender, RoutedEventArgs args)
    {
        if (_released || ViewModel.Busy || _manager is not null || _confirmation is not null || XamlRoot is not { } root) return;
        try
        {
            _manager = new LocalMediaManageDialog(ViewModel, root);
            LocalMediaManage.IsEnabled = false;
            await _manager.ShowAsync();
        }
        catch (Exception)
        {
            if (!_released) ViewModel.Notice = UiText.Translate("无法打开入库管理，请重试。");
        }
        finally
        {
            _manager = null;
            if (!_released)
            {
                LocalMediaManage.IsEnabled = true;
                LocalMediaManage.Focus(FocusState.Programmatic);
            }
        }
    }
    private async Task<string?> PickFolderAsync(string title)
    {
        if (ViewModel.Busy || XamlRoot?.ContentIslandEnvironment.AppWindowId is not { Value: not 0 } id) return null;
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(id) { Title = title };
            return (await picker.PickSingleFolderAsync())?.Path;
        }
        catch (Exception) { ViewModel.Notice = "无法打开文件夹选择器，也可以直接填写目录路径（支持本机盘符与 \\\\服务器\\共享）。"; return null; }
    }
    private async Task<bool> ConfirmAsync(string message)
    {
        if (_released || XamlRoot is null || _confirmation is not null) return false;
        if (_manager is { } manager) return await manager.ConfirmAsync(message);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = UiText.Translate("确认本机整理"),
            Content = new ScrollViewer { MaxHeight = 360, Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, MaxWidth = 520 } },
            PrimaryButtonText = UiText.Translate("移除媒体库"),
            CloseButtonText = UiText.Translate("取消"),
            DefaultButton = ContentDialogButton.Close
        };
        AutomationProperties.SetAutomationId(dialog, "LocalMediaConfirm");
        _confirmation = dialog;
        try { return await dialog.ShowAsync() == ContentDialogResult.Primary && !_released; }
        finally { _confirmation = null; }
    }
    public void Release()
    {
        _released = true;
        _manager?.Release();
        _confirmation?.Hide();
        if (_moviePilot is { } service) service.AvailabilityChanged -= AvailabilityChanged;
        _moviePilot = null;
        ViewModel.Dispose();
        LocalMediaToken.Password = "";
    }
    protected override void OnNavigatedFrom(NavigationEventArgs args) { Release(); base.OnNavigatedFrom(args); }
}
