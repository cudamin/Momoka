using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Navigation;
using Momoka.Emby;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

internal sealed record FnNasUsersRequest(IServiceProvider Services, string? SourceKey = null);

public sealed partial class FnNasUsersPage : Page, IShellContent, ISessionScopedPage
{
    private FnNasUsersRequest? _request;

    public bool IsCurrentSession => ViewModel.IsCurrentSession;
    public string? SourceKey => ViewModel.SourceKey;
    private readonly FnNasAdminDialogs _dialogs = new("FnNasUsersConfirmDialog", () => UiText.Translate("取消"));
    internal FnNasUsersViewModel ViewModel { get; } = new();
    public object? NavigationRequest => _request;

    public FnNasUsersPage()
    {
        InitializeComponent();

        // Only fixed, index-based choices are localized; selected values keep their original indices.
        for (var index = 0; index < FnNasUserPermission.Items.Count; index++)
            if (FnNasUserPermission.Items[index] is string label) FnNasUserPermission.Items[index] = UiText.Translate(label);
        ViewModel.UseConfirm(_dialogs.For(this));
        Loaded += (_, _) => HomeMotion.Reveal(PageLayout);
        Unloaded += (_, _) => Release();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not FnNasUsersRequest request) return;
        _request = request;
        // 此页唯一服务解析点；外部交互通过视图模型及已捕获的会话身份。
        ViewModel.Attach(request.Services.GetRequiredService<EmbySession>(), request.SourceKey);
        _ = ViewModel.ReloadAsync();
    }

    private void OnUserClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FnNasUserRow row) ViewModel.Open(row);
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
