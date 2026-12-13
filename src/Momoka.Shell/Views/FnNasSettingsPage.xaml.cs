using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Navigation;
using Momoka.Emby;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

internal sealed record FnNasSettingsRequest(IServiceProvider Services, string? SourceKey = null);

public sealed partial class FnNasSettingsPage : Page, IShellContent, ISessionScopedPage
{
    private FnNasSettingsRequest? _request;

    public bool IsCurrentSession => ViewModel.IsCurrentSession;
    public string? SourceKey => ViewModel.SourceKey;
    private readonly FnNasAdminDialogs _dialogs = new("FnNasSettingsConfirmDialog");
    internal FnNasSettingsViewModel ViewModel { get; } = new();
    public object? NavigationRequest => _request;

    public FnNasSettingsPage()
    {
        InitializeComponent();
        ViewModel.UseConfirm(_dialogs.For(this));
        Loaded += (_, _) => HomeMotion.Reveal(PageLayout);
        Unloaded += (_, _) => Release();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not FnNasSettingsRequest request) return;
        _request = request;
        // 此页唯一服务解析点；外部交互通过视图模型及已捕获的会话身份。
        ViewModel.Attach(request.Services.GetRequiredService<EmbySession>(), request.SourceKey);
        _ = ViewModel.ReloadAsync();
    }

    public void Release()
    {
        ViewModel.Cancel();
        _dialogs.Current?.Hide();
        HomeMotion.Stop(PageLayout);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Release();
        base.OnNavigatedFrom(e);
    }
}
