using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Momoka.Emby;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

internal sealed record FnNasPageRequest(Type Page, IServiceProvider Services, string? SourceKey = null, string? LibraryId = null);

/// <summary>飞牛原生设置页共用来源绑定和离页清理。访问权限与异步操作仍由各自的视图模型核对。</summary>
public abstract class FnNasSessionPage : Page, IShellContent, ISessionScopedPage
{
    internal abstract FnNasSessionViewModel ViewModel { get; }
    public bool IsCurrentSession => ViewModel.IsCurrentSession;
    public string? SourceKey => ViewModel.SourceKey;
    public object? NavigationRequest { get; private set; }

    protected FnNasSessionPage()
    {
        Loaded += (_, _) => HomeMotion.Reveal((FrameworkElement)Content);
        Unloaded += (_, _) => Release();
    }

    protected sealed override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not FnNasPageRequest request || request.Page != GetType()) return;
        NavigationRequest = request;
        Attach(request);
        _ = LoadAsync(request);
    }

    internal virtual void Attach(FnNasPageRequest request) =>
        ViewModel.Attach(request.Services.GetRequiredService<EmbySession>(), request.SourceKey);

    internal virtual Task LoadAsync(FnNasPageRequest request) => ViewModel.ReloadAsync();

    protected sealed override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Release();
        base.OnNavigatedFrom(e);
    }

    public void Release()
    {
        ViewModel.Cancel();
        CloseDialog();
        if (Content is FrameworkElement layout) HomeMotion.Stop(layout);
    }

    internal virtual void CloseDialog() { }
}
