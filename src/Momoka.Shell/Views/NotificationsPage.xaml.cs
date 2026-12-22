using Microsoft.Extensions.DependencyInjection;
using Momoka.Diagnostics;
using Momoka.Services;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>What <see cref="NotificationsPage"/> needs; see <see cref="LibraryRequest"/> for why it is passed.</summary>
internal sealed record NotificationsRequest(IServiceProvider Services, string? SourceKey = null);

/// <summary>
/// 设置 → 通知：Emby 服务器上当前用户的通知条目，本页是官方网页端通知设置的应用内复刻 ——
/// 列表、添加、编辑、删除、测试，全部经 <see cref="NotificationsViewModel"/> 走服务器，本地一个字节不存。
/// <para>
/// 本页留在 code-behind 的只有三件事：导航参数进 <c>Attach</c>、列表点击进视图模型、以及把编辑器对话框
/// 和服务挑选对话框接给视图模型 —— 那两样需要这里的 <c>XamlRoot</c>。
/// </para>
/// </summary>
public sealed partial class NotificationsPage : Page, IShellContent, ISessionScopedPage
{
    private const string Category = "通知";

    private NotificationsRequest? _request;

    public NotificationsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => HomeMotion.Reveal(PageLayout);
        Unloaded += (_, _) => HomeMotion.Stop(PageLayout);

        ViewModel.UseConfirm(ConfirmDialog.For(this));
        ViewModel.ShowEditor = ShowEditorAsync;
        ViewModel.PickService = PickServiceAsync;
        // 「Emby 实时库通知」拨动后让主页当场重挂实时通道；视图模型自身不引用 ShellPrefs。
        ViewModel.RealtimeSettingChanged = ShellPrefs.ApplyEmbyRealtime;
    }

    internal NotificationsViewModel ViewModel { get; } = new();

    public bool IsCurrentSession => ViewModel.IsCurrentSession;
    public string? SourceKey => ViewModel.SourceKey;

    /// <summary>True once the first load has finished; read by the self-check.</summary>
    internal bool IsReady => ViewModel.IsReady;

    /// <summary>多少条通知列表建了行，以及树上一共画出了几行 —— 两个数对不上就是模板出的事。</summary>
    internal (int Bound, int Drawn) Realised
    {
        get
        {
            var drawn = 0;
            Count(this, ref drawn);
            return (ViewModel.Entries.Count, drawn);
        }
    }

    public object? NavigationRequest => _request;

    /// <summary>
    /// 通知接管那一格（2026-09-29 加、2026-09-30 改名；做的事是进度到阈值补报播放停止）：屏上那个开关的值，
    /// 以及它与设置文档里的值对上了没有。自检读这一条。
    /// <para>
    /// 这是这一页唯一一处本地设置，绳子只有一根（视图模型 ↔ settings.json），断了屏上照样画得出来：拨一下、
    /// 开关跟着动、重启回到旧值 —— 没有报错、没有信号。所以判据落在「控件显示的就是文档里存着的」上，
    /// 而不是落在「控件存在」上。
    /// </para>
    /// </summary>
    internal (bool Enabled, bool Bound) StopReport =>
        (StopReportToggle?.IsOn ?? false,
         StopReportToggle is not null && StopReportToggle.IsOn == ViewModel.StopReportEnabled);

    /// <summary>
    /// 自检读数：这张手写卡片的说明此刻真收起来了没有，以及它与「隐藏功能下方说明」
    /// （<see cref="SettingRow.NotesHidden"/>）那一档对上了没有。
    /// <para>
    /// 2026-09-30 用户报「我不是开启了 隐藏功能下方说明 为什么下面的说明不隐藏？」—— 手写卡片不经过设置行的
    /// 模板，这条开关得自己接一次，而它当时没接：拨了没反应，没有报错也没有信号。判据落在「屏上那个 TextBlock
    /// 真的收起来了」上，不落在「卡片还在」上。
    /// </para>
    /// </summary>
    internal (bool Hidden, bool Follows) NoteState =>
        (StopReportNote?.Visibility == Visibility.Collapsed,
         StopReportNote is not null
             && (StopReportNote.Visibility == Visibility.Collapsed) == SettingRow.NotesHidden);

    /// <summary>
    /// 「Emby 实时库通知」那一格（2026-12-22）：屏上开关值、与设置文档是否一致、以及卡片是否只在已连接
    /// Emby 服务器时显示。自检与探针读这一条。
    /// </summary>
    internal (bool Enabled, bool Bound, bool Visible) EmbyRealtime =>
        (EmbyRealtimeToggle?.IsOn ?? false,
         EmbyRealtimeToggle is not null && EmbyRealtimeToggle.IsOn == ViewModel.EmbyRealtimeNotifications,
         EmbyRealtimeCard is not null && EmbyRealtimeCard.Visibility == Visibility.Visible
             && ViewModel.EmbyRealtimeVisibility == Visibility.Visible);

    /// <summary>「Emby 实时库通知」的说明是否跟着「隐藏功能下方说明」收放。</summary>
    internal bool EmbyRealtimeNoteFollows => EmbyRealtimeNote is not null
        && (EmbyRealtimeNote.Visibility == Visibility.Collapsed) == SettingRow.NotesHidden;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        if (e.Parameter is not NotificationsRequest request)
        {
            Log.Warn(Category, "导航参数缺失");
            return;
        }

        _request = request;
        Tag = "notifications";

        var services = request.Services;
        ViewModel.Attach(
            services.GetRequiredService<Momoka.Emby.EmbySession>(),
            services.GetRequiredService<ISettingsService>(),
            request.SourceKey);
        _ = ViewModel.ReloadAsync();
    }

    public void Release() => ViewModel.Cancel();

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Release();
        base.OnNavigatedFrom(e);
    }

    private void OnEntryPicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is NotificationRow row) ViewModel.EditCommand.Execute(row);
    }

    /// <summary>编辑器对话框。XamlRoot 在这里读 —— 构造时页面还没有树，早读是空的。</summary>
    private async Task ShowEditorAsync(NotificationEditorContext context)
    {
        if (XamlRoot is not { } root) return;

        var dialog = new NotificationEditDialog(context)
        {
            XamlRoot = root,
            RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light
        };

        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception error)
        {
            // 一次只许一个对话框；撞上另一个就当作用户收了手，编辑器里没保存的东西本来就不该落库。
            Log.Warn(Category, "无法显示通知编辑器", error);
        }
    }

    /// <summary>多于一个通知服务时挑一个。一个就径直用它 —— 这台服务器上只有 Webhooks 一种，大多数人也一样。</summary>
    private async Task<Momoka.Emby.NotificationServiceInfo?> PickServiceAsync(
        List<Momoka.Emby.NotificationServiceInfo> services)
    {
        if (XamlRoot is not { } root) return null;

        var dialog = new NotificationServicePicker(services)
        {
            XamlRoot = root,
            RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light
        };

        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception error)
        {
            Log.Warn(Category, "无法显示通知服务挑选框", error);
            return null;
        }

        return dialog.Picked;
    }

    /// <summary>Counts realised entry containers, off the tree rather than off the collection — the same
    /// reasoning as <see cref="ServersPage.Realised"/>.</summary>
    private static void Count(DependencyObject node, ref int drawn)
    {
        if (node is ContentPresenter presenter && presenter.Content is NotificationRow) drawn++;

        var children = VisualTreeHelper.GetChildrenCount(node);
        for (var index = 0; index < children; index++)
            Count(VisualTreeHelper.GetChild(node, index), ref drawn);
    }
}
