using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Interop;
using Momoka.Shell.Platform;
using Momoka.Shell.Views;
using Momoka.Updates;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private readonly List<SettingsWindow> _openingProbeWindows = [];

    private Task SettingsOpeningAsync() => SettingsOpeningAsync(inspect: false);

    private async Task SettingsOpeningAsync(bool inspect, bool motionOnly = false, string? selectionTheme = null, bool appearanceOnly = false)
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync("a.invalid", "a");
        await fixture.SelectAsync("b.invalid", "b");
        fixture.Capabilities.InterfaceFlavor = ServerInterfaceFlavor.Generic;
        fixture.Capabilities.Sources = fixture.Session.Sources.Select(scope =>
            new ServerSettingsSource(scope, MediaServerKind.Emby, true)).ToArray();
        if (selectionTheme is not null) PrepareSelectionHost(fixture.Settings.Ui, selectionTheme);
        var paths = CreateProbePaths(selectionTheme is null ? "settings-opening" : "selection-window-" + selectionTheme);
        var fonts = new FontLibrary();
        Field(fonts, "_scan", Task.FromResult(FontCatalogue.Empty.Including("Segoe UI").Including(UiAppearanceProfile.DefaultFamily)));
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        using var moviePilotService = new MoviePilotService(moviePilot, new MoviePilotCredentials(PassthroughSecretProtector.Instance), fixture.Settings);
        using var updates = new UpdateClient(new RejectNetwork());
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("设置开窗检查禁止播放"),
            new PlaybackPlanner(fixture.Settings, new ShaderGroupResolver(fixture.Settings.Shaders),
                paths.ShaderCacheDirectory, paths.ScreenshotDirectory), allowPlayback: false);
        using var services = new ServiceCollection()
            .AddSingleton(fixture.SettingsService).AddSingleton(paths)
            .AddSingleton(fixture.Session).AddSingleton(fixture.Images)
            .AddSingleton(fixture.Services.GetRequiredService<Media.DetailHeroCache>())
            .AddSingleton<IServerCapabilities>(fixture.Capabilities)
            .AddSingleton<ISecretProtector>(PassthroughSecretProtector.Instance)
            .AddSingleton<ISystemLauncher>(fixture.Launcher).AddSingleton<IStartupRegistration>(fixture.Startup)
            .AddSingleton(new ShaderStaging(fixture.Settings)).AddSingleton(fonts)
            .AddSingleton(new AudioDeviceCatalogue(() => null)).AddSingleton(playback)
            .AddSingleton(moviePilotService)
            .AddSingleton(new MoviePilotCredentials(PassthroughSecretProtector.Instance))
            .AddSingleton(updates).BuildServiceProvider();
        var timing = new List<string>();
        var theme = ThemeHost.Current.Id;
        var watch = Stopwatch.StartNew();
        var window = SettingsWindow.TryCreate(_window) ?? throw new InvalidOperationException("正式设置窗口创建失败");
        _openingProbeWindows.Add(window);
        timing.Add($"创建 {watch.ElapsedMilliseconds} ms；显示={Native.IsWindowVisible(window.Handle)}");
        OverlappedPresenter? presenter = null;
        var wasTopMost = false;
        try
        {
            ThemeHost.Apply(fixture.Settings.Ui);
            window.Show(new SettingsRequest(services, selectionTheme is null ? "界面" : "主页"));
            timing.Add($"首次导航和显示 {watch.ElapsedMilliseconds} ms");
            var page = window.Page ?? throw new InvalidOperationException("正式设置页未导航");
            Require(Get<Action?>(page.ViewModel, "_clearHeroCache") is not null, "初次设置页未绑定详情背景清理");
            await LayoutSettingsAsync(page);
            await WaitForDiagnosticsFrameAsync();
            timing.Add($"首次正文稳定 {watch.ElapsedMilliseconds} ms；行={page.Realised}");
            if (selectionTheme is not null)
            {
                await CaptureSelectionHostAsync(page, fixture.Settings.Ui, selectionTheme, null, window);
                return;
            }
            if (appearanceOnly)
            {
                await SettingsAppearanceAsync(page, window, fixture);
                timing.Add($"完整外观走查完成 {watch.ElapsedMilliseconds} ms");
                File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "settings-appearance-times.txt"), timing);
                return;
            }
            if (motionOnly)
            {
                presenter = (OverlappedPresenter)Get<Window>(window, "_window").AppWindow.Presenter;
                wasTopMost = presenter.IsAlwaysOnTop;
                presenter.IsAlwaysOnTop = true;
                await CheckWindowAnimationAsync(page, window, fixture, services);
                await CheckWindowAnimationResetAsync(page, window, fixture);
                return;
            }

            // 2026-11-14 用户报「点完设置会自动跑到主窗口后面，再点一次设置也不会跑到前面」。这一步走用户
            // 真正走的那条路：先把主窗口提到前面（盖住设置窗口），再按一次设置。Window.Activate 对已经
            // 看得见的窗口只 SetActiveWindow、不改 z 序，所以 Show 必须自己 MoveInZOrderAtTop。
            // 放在 presenter.IsAlwaysOnTop 之前：那个开关是探针为了拍图自己加的置顶，会把这里要验的东西
            // 整个盖过去。
            _window!.Activate();
            window.Show(new SettingsRequest(services, "界面"));
            await LayoutAsync(page);
            await WaitForDiagnosticsFrameAsync();
            // 主窗口激活与设置窗置前的系统通知先后不保证与调用同序；给短暂落定时间，但仍然必须自己回到最前。
            try { await UntilAsync(() => SettingsWindowIsInFront(window), 120); }
            catch (TimeoutException) { Require(false, "主窗口在前时再按设置，设置窗口没有回到主窗口前面"); }
            timing.Add($"重按设置回到最前 {watch.ElapsedMilliseconds} ms");

            // 2026-11-15 用户再报「点完设置自动跑到主窗口后面」：Show 跑在主窗口那颗设置按钮的 Click 里，
            // 事件返回后主窗口的 XAML 岛把前台与键盘焦点收回去，刚提上来的设置窗口又被压到后面。这里按真实
            // 顺序摆出「Show 之后同一拍主窗口抢回前台」，Show 排在下一拍的那一次「激活 + 提到最前」必须把
            // 它重新拿回来。放到 HWND_BOTTOM 而不是把主窗口提到 HWND_TOP：后者的成败取决于当下谁在前台，
            // 换一台机器就可能没摆成；「设置窗口在最底下」是确定的，这一条回归才有前提。
            window.Show(new SettingsRequest(services, "界面"));
            _window.Activate();
            Native.SetWindowPos(window.Handle, Native.HwndBottom, 0, 0, 0, 0,
                Native.SwpNoMove | Native.SwpNoSize | Native.SwpNoActivate);
            Require(!SettingsWindowIsInFront(window), "设置窗口没能摆到主窗口后面，这条回归没有可量的前提");
            await LayoutAsync(page);
            await WaitForDiagnosticsFrameAsync();
            Require(SettingsWindowIsInFront(window), "主窗口在设置窗显现后抢回前台，下一拍没有把设置窗口重新提到前面");
            timing.Add($"主窗口抢回前台后设置窗回到最前 {watch.ElapsedMilliseconds} ms");

            var appWindow = AppWindow.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(window.Handle));
            presenter = (OverlappedPresenter)appWindow.Presenter;
            wasTopMost = presenter.IsAlwaysOnTop;
            presenter.IsAlwaysOnTop = true;
            var groups = page.ViewModel.CategoryGroups;
            var sections = page.ViewModel.Sections;
            var windowRoot = (FrameworkElement)Get<Window>(window, "_window").Content;
            for (var visit = 0; visit < 4; visit++)
            {
                await ResizeSettingsProbeWindowAsync(Get<Window>(window, "_window"), visit % 2 == 0 ? 1100 : 760, 760);
                await WaitForDiagnosticsFrameAsync();
                await CompositionPlaybackProbe.SaveSettingsScreenAsync(window.Handle, windowRoot,
                    Path.Combine(_options.Paths.LogDirectory, $"settings-opening-{visit}-screen.png"));
                if (visit % 2 == 0) Native.SendMessage(window.Handle, Native.WmClose, IntPtr.Zero, IntPtr.Zero);
                else window.Hide();
                Require(!window.IsOpen && !Native.IsWindowVisible(window.Handle), "隐藏未完成");
                watch.Restart();
                window.Show(new SettingsRequest(services));
                await LayoutSettingsAsync(page);
                await WaitForDiagnosticsFrameAsync();
                timing.Add($"重开 {visit + 1}：{watch.ElapsedMilliseconds} ms；行={page.Realised}");
                await CompositionPlaybackProbe.SaveSettingsScreenAsync(window.Handle, windowRoot,
                    Path.Combine(_options.Paths.LogDirectory, $"settings-reopened-{visit}-screen.png"));
                Require(ReferenceEquals(page, window.Page) && ReferenceEquals(sections, page.ViewModel.Sections),
                    "重开丢失缓存页面或草稿集合");
                Require(ReferenceEquals(groups, page.ViewModel.CategoryGroups), "插件不变仍重新构建聚合目录");
            }
            foreach (var current in Momoka.Theming.UiThemes.All)
            {
                ThemeHost.Apply(current.Id);
                await UntilAsync(() => ThemeHost.Current.Id == current.Id
                    && Get<Microsoft.UI.Xaml.Media.SolidColorBrush>(window, "_canvas").Color
                        == SettingsWindow.SelectCanvasColor(
                            (SettingsWindow.SettingsSystemAppearance)Call(window, "ReadSystemAppearance")!,
                            ThemeHost.ToColor(current.Colors.Window), window.BackdropState.Mica));
                await WaitForDiagnosticsFrameAsync();
                await CompositionPlaybackProbe.SaveSettingsScreenAsync(window.Handle, windowRoot,
                    Path.Combine(_options.Paths.LogDirectory, $"settings-opening-{current.Id}-screen.png"));
            }

            ThemeHost.Apply(fixture.Settings.Ui);

            // 2026-12-12 用户令「右键菜单里点播放设置中的选项唤出设置页面时，设置页面要显示在画面最前方」。
            // 放在所有拍照之后：这一段要在设置窗正中盖一扇置顶替身窗，会把焦前台与 z 序搅一遍 ——
            // 早先把它排在拍照循环前面时，后面那几张「客户区边缘」的像素取样就红在这上面（同一条 case
            // 去掉这段即绿，2026-12-12 实测）。拍照都拍完了再来搅，照片与其它读数就还干净。
            await VerifySettingsAbovePinnedPlayerAsync(window);
            timing.Add($"置顶画面替身之上 {watch.ElapsedMilliseconds} ms");

            if (inspect)
            {
                var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var controls = new Microsoft.UI.Xaml.Controls.StackPanel { Spacing = 12, Margin = new Thickness(24, 60, 24, 24) };
                var reopen = new Microsoft.UI.Xaml.Controls.Button { Content = "重新打开聚合设置" };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(reopen, "SettingsOpeningReopen");
                reopen.Click += (_, _) => window.Show(new SettingsRequest(services));
                var done = new Microsoft.UI.Xaml.Controls.Button { Content = "完成开窗检查" };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(done, "SettingsOpeningDone");
                done.Click += (_, _) => finished.TrySetResult();
                controls.Children.Add(reopen);
                controls.Children.Add(done);
                _root.Children.Add(controls);
                try { await finished.Task.WaitAsync(TimeSpan.FromMinutes(3)); }
                finally { _root.Children.Remove(controls); }
            }
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "settings-opening-times.txt"), timing);
        }
        finally
        {
            window.Hide();
            if (presenter is not null) presenter.IsAlwaysOnTop = wasTopMost;
            Get<Window>(window, "_window").Content = null;
            await playback.ShutdownAsync();
            ThemeHost.Apply(theme);
        }
    }

    /// <summary>
    /// 设置窗口压得住「独占画面那扇置顶窗」。
    /// <para>
    /// 独占模式的画面在 mpv 自己的顶层窗里（见 <see cref="SettingsWindow"/> 类头），uosc 顶栏那颗图钉立的
    /// 是 mpv 的 <c>ontop</c>：那扇窗一置顶，主窗口让位（<c>HostWindow.StandAsideForOwnWindow</c>）管不着它，
    /// 设置窗口只 <c>MoveInZOrderAtTop</c> 也压不过同带里的另一扇窗 —— 2026-12-12 用户报「设置页面要显示在
    /// 画面最前方」就是这一档。
    /// </para>
    /// <para>
    /// 这里不播任何片子、不碰 mpv：拿一扇自己的置顶框架窗当那扇画面的替身，盖在设置窗正中，然后量三件 ——
    /// ①替身不借置顶时确实盖住设置窗（不然这条回归没有可量的前提）；②<see cref="SettingsWindow.HoldAbovePlayer"/>
    /// 之后设置窗翻到它上面；③撤销之后层级还回去（借出去的要还，否则设置窗收起来会一直飘在别的应用上）。
    /// 量的是屏幕上那一点归谁（<see cref="SettingsWindowIsInFront"/>），不是「有没有调过某个 API」。
    /// </para>
    /// </summary>
    private async Task VerifySettingsAbovePinnedPlayerAsync(SettingsWindow window)
    {
        var stand = new Window
        {
            Content = new Microsoft.UI.Xaml.Controls.Grid
            {
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black)
            },
            Title = "Momoka 独占画面替身（置顶）"
        };
        _shortcutProbeWindows.Add(stand);
        var presenter = (OverlappedPresenter)stand.AppWindow.Presenter;
        var handle = Microsoft.UI.Win32Interop.GetWindowFromWindowId(stand.AppWindow.Id);
        var evidence = Path.Combine(_options.Paths.LogDirectory, "settings-above-player-readings.txt");

        void Read(string stage)
        {
            var above = Get<bool>(window, "_abovePlayer");
            var settingsTopMost = ((long)Native.GetWindowLongPtr(window.Handle, Native.GwlExStyle) & Native.WsExTopMost) != 0;
            var standTopMost = ((long)Native.GetWindowLongPtr(handle, Native.GwlExStyle) & Native.WsExTopMost) != 0;
            Native.GetWindowRect(window.Handle, out var rect);
            var hit = Native.WindowFromPoint(new NativePoint
            {
                X = (rect.Left + rect.Right) / 2,
                Y = (rect.Top + rect.Bottom) / 2
            });
            var root = Native.GetAncestor(hit, Native.GaRoot);
            File.AppendAllText(evidence,
                $"{stage}: abovePlayer={above}; settings=0x{window.Handle:X}; stand=0x{handle:X}; " +
                $"hit=0x{hit:X}; hitRoot=0x{root:X}; hitIsSettings={root == window.Handle}; hitIsStand={root == handle}; " +
                $"settingsTopMost={settingsTopMost}; standTopMost={standTopMost}; " +
                $"settingsRect={rect.Width}x{rect.Height}\n");
        }

        async Task WaitUntilAsync(Func<bool> ready, string message)
        {
            try { await UntilAsync(ready); }
            catch (TimeoutException) { Require(false, message); }
        }

        try
        {
            presenter.IsAlwaysOnTop = true;
            Require(Native.GetWindowRect(window.Handle, out var frame), "量不到设置窗口的位置");

            // 替身盖在设置窗正中那一块：WindowFromPoint 问的就是那一点归谁。
            var width = Math.Min(320, Math.Max(80, frame.Right - frame.Left));
            var height = Math.Min(240, Math.Max(80, frame.Bottom - frame.Top));
            stand.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
                (frame.Left + frame.Right - width) / 2, (frame.Top + frame.Bottom - height) / 2, width, height));
            stand.Activate();
            await UntilAsync(() => Native.IsWindowVisible(handle));
            await SettleAsync();
            Require(!SettingsWindowIsInFront(window), "置顶替身没盖住设置窗口，这条回归没有可量的前提");
            Read("covered");

            window.HoldAbovePlayer(true);
            await WaitUntilAsync(() => SettingsWindowIsInFront(window), "画面窗口置顶时，设置窗口没有翻到它上面");
            Read("above");

            // 现场留档：这一刻设置窗应压在置顶替身（＝独占画面那扇窗）之上。Mica 是半透明材质，
            // 截图里仍可能透出下层的黑色替身，所以层级不靠肉眼判断 —— 以 Read("above") 的中心点命中
            // 与 topmost 样式读数为准，这张图只留当时的设置页与替身位置。
            await SettleAsync();
            Require(SettingsWindowIsInFront(window), "设置窗口翻到画面之上后又被压了回去");
            await CompositionPlaybackProbe.SaveSettingsScreenAsync(window.Handle, (FrameworkElement)Get<Window>(window, "_window").Content,
                Path.Combine(_options.Paths.LogDirectory, "settings-above-pinned-player-screen.png"));
            Read("above-after-capture");

            window.HoldAbovePlayer(false);
            await WaitUntilAsync(() => !SettingsWindowIsInFront(window), "撤销之后设置窗口仍压在置顶窗上面");
            Read("released");
        }
        finally
        {
            presenter.IsAlwaysOnTop = false;
            _shortcutProbeWindows.Remove(stand);
            stand.Close();

            // 兜底与还原。这一段自己抢过前台、把设置窗塞到过替身底下、还拨过它的 topmost 标志；
            // 断言中途失败时那一档可能还挂着，所以退出 band 放在这里无条件再走一遍（幂等）。
            window.HoldAbovePlayer(false);
            var host = Get<Window>(window, "_window");
            host.Activate();
            host.AppWindow.MoveInZOrderAtTop();
            await SettleAsync();
        }
    }

    /// <summary>
    /// 设置窗口此刻是不是压在主窗口前面：取窗口正中间那一点，看命中的是不是它自己（含它的子窗口）。
    /// 这是屏幕上量出来的层级，不是 API 有没有被调用 —— Activate 照旧调了，窗口却仍在主窗口底下，
    /// 正是 2026-11-14 用户报的那个现象。
    /// </summary>
    private static bool SettingsWindowIsInFront(SettingsWindow window)
    {
        if (!Native.GetWindowRect(window.Handle, out var frame)) return false;

        var hit = Native.WindowFromPoint(new NativePoint
        {
            X = (frame.Left + frame.Right) / 2,
            Y = (frame.Top + frame.Bottom) / 2
        });
        return hit != IntPtr.Zero && Native.GetAncestor(hit, Native.GaRoot) == window.Handle;
    }

    // 从生产回退分支的 Open 开始。这里不伪造 WinUI 建窗异常，也不声称覆盖 TryCreate 的失败触发。
    private Task InlineSettingsHostAsync() => InlineSettingsHostAsync(null);

    private async Task InlineSettingsHostAsync(string? selectionTheme)
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        fixture.Settings.Ui.EmbyRealtimeNotifications = false;
        fixture.Settings.Ui.SidebarExpanded = false;
        if (selectionTheme is not null) PrepareSelectionHost(fixture.Settings.Ui, selectionTheme);
        using var preference = new ProbeMotionScope();
        HomeMotion.ApplyPreference(false);
        var shell = new ShellPage();
        var actions = new KeyboardJourneyActions(shell);
        var fonts = new FontLibrary();
        Field(fonts, "_scan", Task.FromResult(FontCatalogue.Empty.Including("Segoe UI").Including(UiAppearanceProfile.DefaultFamily)));
        using var updates = new UpdateClient(new RejectNetwork());
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("页内设置检查禁止播放"),
            new PlaybackPlanner(fixture.Settings, new ShaderGroupResolver(fixture.Settings.Shaders)), allowPlayback: false);
        using var additional = new ServiceCollection().AddSingleton(new ShaderStaging(fixture.Settings)).AddSingleton(fonts)
            .AddSingleton(new AudioDeviceCatalogue(() => null)).AddSingleton(playback).AddSingleton(updates)
            .AddSingleton(new MoviePilotCredentials(PassthroughSecretProtector.Instance)).BuildServiceProvider();
        var services = new KeyboardJourneyServices(fixture.Services, additional, actions);
        var host = _window ?? throw new InvalidOperationException("页内设置检查缺少匿名宿主");
        var original = host.ClientSize;
        var scale = _root.XamlRoot.RasterizationScale;
        try
        {
            shell.Attach(services);
            Field(shell, "_window", host);
            _root.Children.Add(shell);
            await LayoutAtClientSizeAsync(shell, 1100, 760);
            await EnterSidebarAsync(shell);
            var prior = shell.Pages.BackStack.Count;
            Require(shell.Pages.Content is HomePage, "页内设置检查没有从主页开始");
            var request = new SettingsRequest(services) { ReadLibraryDirectory = () => shell.LibraryViews };
            Call(shell, "Open", typeof(SettingsPage), request, Localization.UiText.Translate("设置"), "settings");
            await UntilAsync(() => shell.Pages.Content is SettingsPage { IsReady: true, IsLoaded: true });
            var page = (SettingsPage)shell.Pages.Content;
            if (selectionTheme is not null)
            {
                await CaptureSelectionHostAsync(page, fixture.Settings.Ui, selectionTheme, shell, null);
                Require(actions.Plays == 0, "页内设置对照意外播放");
                return;
            }
            var search = Get<AutoSuggestBox>(page, "SettingsSearchBox");
            var content = Get<Grid>(page, "SettingsContent");
            var header = Get<Border>(shell, "TitleBarBackground");
            foreach (var width in new[] { 1100, 760 })
            {
                await LayoutAtClientSizeAsync(shell, width, 760);
                await LayoutSettingsAsync(page);
                Require(Math.Abs(shell.ActualWidth - width) < 2 && !shell.SettingsWindowState.Created
                    && ReferenceEquals(shell.SettingsRoot, page) && shell.Pages.BackStack.Count == prior + 1
                    && header.Visibility == Visibility.Visible && Get<TextBlock>(shell, "AppTitleLabel").Text == "Momoka"
                    && Get<Grid>(shell, "TrailBar").Visibility == Visibility.Collapsed
                    && !Descendants(page).OfType<Border>().Any(item => item.Name == "SettingsWindowTitleBar"),
                    "页内设置错误地增加独立标题、面包屑或导航层级");
                KeyboardJourneyProbeRules.RequireInlineLayout(Top(header, shell) + header.ActualHeight,
                    Top(page, shell), Top(search, shell), Top(content, shell), content.ActualHeight,
                    shell.ActualHeight, search.ActualHeight);
                Require(Left(content, shell) >= Left(search, shell) + search.ActualWidth - 1
                    || Top(content, shell) >= Top(search, shell) + search.ActualHeight - 1,
                    "页内设置搜索框与正文重叠");
                await WaitForDiagnosticsFrameAsync();
                await SaveProbeScreenAsync($"settings-inline-host-{width}-screen.png");
            }
            var empty = Get<TextBlock>(page, "SettingsSearchEmpty");
            search.Text = "zz-no-momoka-setting-431";
            await UntilAsync(() => empty.Visibility == Visibility.Visible && page.ViewModel.SettingsSearchQuery == search.Text);
            search.Text = "";
            await UntilAsync(() => empty.Visibility == Visibility.Collapsed && page.ViewModel.SettingsSearchQuery.Length == 0);
            search.IsSuggestionListOpen = false;
            Invoke(Get<Button>(shell, "BackButton"));
            await UntilAsync(() => shell.Pages.Content is HomePage { IsReady: true } && shell.Pages.BackStack.Count == prior);
            Require(shell.SettingsRoot is null && shell.Pages.CanGoForward && actions.Plays == 0, "页内设置返回后仍挂载或意外播放");
        }
        finally
        {
            RemoveNavigatingSidebar(shell);
            host.SetTitleBarHoles();
            ResizeProbeClient((int)Math.Round(original.Width / scale), (int)Math.Round(original.Height / scale));
            await playback.ShutdownAsync();
        }
    }

    // 只驱动独立设置窗。旧 GPU 值由匿名夹具提供，不经真实程序设置，也不作为 GPU 加速证据。
    private async Task CheckWindowAnimationResetAsync(SettingsPage page, SettingsWindow window, Fixture fixture)
    {
        var service = fixture.SettingsService;
        var paths = fixture.Services.GetRequiredService<AppPaths>();
        Require(_options.ProbeShell && _options.AnonymousProbe && !DualScreenProbe.IsSecondary
            && ReferenceEquals(Get<ISettingsService>(page.ViewModel, "_settings"), service)
            && ReferenceEquals(service.Settings, fixture.Settings)
            && Path.GetDirectoryName(paths.Root) == Path.Combine(_options.Paths.Root, "fixtures"),
            "恢复默认仅允许本次匿名设置窗和独立夹具");
        var scroll = Get<ScrollViewer>(page, "SettingsScroll");
        var search = Get<AutoSuggestBox>(page, "SettingsSearchBox");
        var ui = fixture.Settings.Ui;
        var accounts = Accounts(fixture.Settings);
        Require(accounts.Length == 2 && accounts.Distinct().Count() == 2, "恢复前缺少两组匿名身份");
        var restoreTheme = ThemeHost.Capture();
        var trailers = ShellPrefs.Trailers;
        var alignment = CardCaption.LeftAligned ? CardCaption.Left : CardCaption.Center;
        var stage = "预置精简和兼容值";
        var steps = new List<object>();
        var saves = 0;
        var preferences = 0;
        var shell = 0;
        void Saved(object? sender, EventArgs args) => saves++;
        void Changed() => preferences++;
        void Applied(UiSettings _) => shell++;
        try
        {
            SeedAnimationCompatibility(fixture, true);
            var original = await ShowAnimationControlsAsync(page);
            var acceleration = AccelerationControl(original) ?? throw new InvalidOperationException("恢复默认前缺少硬件加速开关");
            if (!acceleration.IsOn)
                acceleration.IsOn = true;
            await UntilAsync(() => acceleration.IsOn && ui.UiAnimationHardwareAcceleration && HomeMotion.HardwareAccelerationRequested);
            Require(ui.UiAnimationHardwareAcceleration && HomeMotion.HardwareAccelerationRequested, "恢复默认前未启用硬件加速");
            await SelectAnimationLevelAsync(original.Combo, UiAnimationLevel.Reduced);
            await LayoutSettingsAsync(page);
            await VerifyAnimationControlsAsync(page, original, UiAnimationLevel.Reduced, true);
            await CaptureAsync(original, "before");

            // 先让真实字号发生一次持久化变化，校准保存观察器，避免外观恢复在默认值上空跑。
            stage = "调整基础字号";
            service.SaveStateChanged += Saved;
            HomeMotion.PreferenceChanged += Changed;
            ShellPrefs.Changed += Applied;
            var size = await SearchAsync<NumberBox>("界面基础字号", "界面", "界面基础字号");
            var range = FrameworkElementAutomationPeer.CreatePeerForElement(size)?.GetPattern(PatternInterface.RangeValue)
                as IRangeValueProvider ?? throw new InvalidOperationException("基础字号没有 UIA RangeValue");
            Require(size.Value == 14 && !ui.Appearance.SeparateModes, "字号校准缺少默认起点");
            range.SetValue(18);
            await UntilAsync(() => size.Value == 18 && ui.Appearance.Shared.FontSize == 18);
            await LayoutSettingsAsync(page);
            CheckSaved(confirmed: false, appearanceSave: true);
            stage = "只恢复当前外观";
            saves = 0;
            var appearance = await SearchAsync<Button>("恢复当前外观", "界面", "恢复当前外观，恢复默认");
            Invoke(appearance);
            await UntilAsync(() => size.Value == 14 && ui.Appearance.Shared.FontSize == 14);
            await LayoutSettingsAsync(page);
            CheckSaved(confirmed: false, appearanceSave: true);

            stage = "定位全局恢复";
            saves = 0;
            var main = Snapshot(paths.SettingsFile);
            var backup = Snapshot(paths.SettingsBackupFile);
            var reset = await SearchAsync<Button>("恢复默认设置", "关于", "恢复默认设置，恢复默认");
            stage = "取消全局恢复";
            await ConfirmAsync(reset, accept: false);
            Require(Unchanged(paths.SettingsFile, main) && Unchanged(paths.SettingsBackupFile, backup),
                "取消恢复后主文件或备份的字节或写入时间改变");
            CheckSaved(confirmed: false);
            stage = "确认全局恢复";
            await ConfirmAsync(reset, accept: true);
            await UntilAsync(() => page.ViewModel.NoticeOpen && page.ViewModel.NoticeSeverity == InfoBarSeverity.Success
                && Descendants(page).OfType<InfoBar>().Any(bar => bar.IsOpen && bar.IsLoaded && bar.ActualHeight > 0
                    && bar.Visibility == Visibility.Visible && bar.Severity == InfoBarSeverity.Success
                    && bar.Message == page.ViewModel.NoticeMessage && bar.Message?.Contains("改回装机时的样子", StringComparison.Ordinal) == true));
            Require(File.ReadAllBytes(paths.SettingsBackupFile).SequenceEqual(main.Bytes), "全局恢复未保留前一份匿名设置");
            CheckSaved(confirmed: true);
            stage = "复查重建后的下拉框";
            var selected = await SearchAsync<ComboBox>("UI 动画", "界面", "UI 动画");
            var rebuilt = ReadAnimationControls(page);
            Require(ReferenceEquals(rebuilt.Combo, selected) && !ReferenceEquals(original.Section, rebuilt.Section),
                "恢复后搜索未进入重建的界面偏好");
            await VerifyAnimationControlsAsync(page, rebuilt, UiAnimationLevel.Full, false);
            await CaptureAsync(rebuilt, "after");
            CheckSaved(confirmed: true);
            stage = "完成";
        }
        finally
        {
            service.SaveStateChanged -= Saved;
            HomeMotion.PreferenceChanged -= Changed;
            ShellPrefs.Changed -= Applied;
            CardCaption.Apply(alignment);
            if (!ReferenceEquals(trailers, ShellPrefs.Trailers)) ShellPrefs.ApplyTrailers(trailers);
            restoreTheme();
            await WritePerformanceEvidenceAsync("motion-preferences-reset.json", new
            {
                stage,
                gpuSource = "anonymous-fixture",
                searchSource = "AutoSuggestBox.Text",
                levelSource = "UIA.SelectionItem",
                buttonSource = "UIA.Invoke",
                saves,
                preferences,
                shell,
                steps
            });
        }

        void CheckSaved(bool confirmed, bool appearanceSave = false)
        {
            var saved = new SettingsStore(paths, PassthroughSecretProtector.Instance).LoadStrict();
            var level = confirmed ? UiAnimationLevel.Full : UiAnimationLevel.Reduced;
            var effective = HomeMotion.SystemAnimationsEnabled ? level : UiAnimationLevel.Off;
            CheckAnimationResetArchive(File.ReadAllText(paths.SettingsFile), confirmed, appearanceSave, saves, preferences, shell);
            Require(ReferenceEquals(ui, fixture.Settings.Ui) && ui.AnimationLevel == level && ui.GpuAnimationsEnabled == !confirmed
                && saved.Ui.AnimationLevel == level && saved.Ui.GpuAnimationsEnabled == !confirmed
                && ui.UiAnimationHardwareAcceleration == !confirmed && saved.Ui.UiAnimationHardwareAcceleration == !confirmed
                && saved.Ui.Appearance.Shared.FontSize == ui.Appearance.Shared.FontSize
                && HomeMotion.PreferenceLevel == level && HomeMotion.GpuPreferenceEnabled == !confirmed && HomeMotion.EffectiveLevel == effective
                && HomeMotion.HardwareAccelerationRequested == !confirmed
                && Accounts(fixture.Settings).SequenceEqual(accounts) && Accounts(saved).SequenceEqual(accounts)
                && !service.HasUnsavedChanges && !page.ViewModel.HasUnsavedChanges && fixture.Actions.Plays == 0,
                stage + " 后内存、存档、实际效果、身份或保存状态异常");
            steps.Add(new
            {
                stage,
                saves,
                preferences,
                shell,
                level = level.ToString(),
                gpu = saved.Ui.GpuAnimationsEnabled,
                effective = effective.ToString(),
                saved.Ui.Appearance.Shared.FontSize,
                accountsKept = accounts.Length
            });
        }

        async Task<T> SearchAsync<T>(string query, string category, string name) where T : Control
        {
            var waiting = "results";
            T? control = null;
            try
            {
                Require(search.Focus(FocusState.Keyboard), "搜索框不能聚焦");
                // Focus 的 GotFocus 通知可能稍后送达。先让真实控件完成这一拍，
                // 再模拟用户提交，避免旧的聚焦通知撤销同一调用栈内刚提交的搜索。
                await WaitForDiagnosticsFrameAsync();
                search.Text = query;
                await UntilAsync(() => page.ViewModel.SettingsSearchResults.FirstOrDefault()?.Label == query);
                waiting = "navigation";
                Invoke(Get<Button>(page, "SettingsSearchButton"));
                await UntilAsync(() => page.SelectedCategory == category && !search.IsSuggestionListOpen);
                await LayoutSettingsAsync(page);
                waiting = "focus";
                control = SettingsControl<T>(page, name);
                await UntilAsync(() => Visible(control) && Descendants(control).Any(item =>
                    ReferenceEquals(item, FocusManager.GetFocusedElement(page.XamlRoot))));
                search.Text = "";
                waiting = "complete";
                return control;
            }
            finally
            {
                var focused = FocusManager.GetFocusedElement(page.XamlRoot);
                steps.Add(new
                {
                    query,
                    waiting,
                    selected = page.SelectedCategory,
                    text = search.Text,
                    result = page.ViewModel.SettingsSearchResults.FirstOrDefault()?.Label,
                    visible = control is not null && Visible(control),
                    focused = focused?.GetType().Name,
                    focusName = focused is DependencyObject element ? AutomationProperties.GetName(element) : null,
                    page.SearchNavigationReading
                });
            }
        }

        async Task ConfirmAsync(Button reset, bool accept)
        {
            ContentDialog? Open() => VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>()
                .SingleOrDefault(dialog => dialog.Title is "恢复默认设置");
            Require(Open() is null && Visible(reset) && reset.Focus(FocusState.Keyboard), "恢复默认按钮不可用");
            Invoke(reset);
            await UntilAsync(() => Open() is { IsLoaded: true });
            var dialog = Open()!;
            ContentDialogResult? result = null;
            void Closed(ContentDialog sender, ContentDialogClosedEventArgs args) => result = args.Result;
            dialog.Closed += Closed;
            try
            {
                await LayoutAsync(dialog);
                Require(dialog.XamlRoot == page.XamlRoot && dialog.DefaultButton == ContentDialogButton.Close
                    && dialog.Content is string message && message.Contains("不会退出登录", StringComparison.Ordinal)
                    && dialog.CloseButtonText == "取消" && dialog.PrimaryButtonText == "恢复默认"
                    && Get<bool>(page.ViewModel, "_restoring") && saves == 0 && preferences == 0 && shell == 0,
                    "确认框的默认选择、提示或确认前的通知错误");
                var button = DialogDismiss.TemplatePart(dialog, accept ? "PrimaryButton" : "CloseButton") as Button
                    ?? throw new InvalidOperationException("确认框缺少操作按钮");
                Require(button.IsLoaded && button.ActualHeight > 0 && button.Focus(FocusState.Keyboard), "确认框按钮不可达");
                Invoke(button);
                await UntilAsync(() => result.HasValue && Open() is null && !Get<bool>(page.ViewModel, "_restoring"), 240);
                Require(result == (accept ? ContentDialogResult.Primary : ContentDialogResult.None), "确认框返回了错误的结果");
                steps.Add(new { stage, dialogResult = result.ToString() });
                await LayoutSettingsAsync(page);
            }
            finally
            {
                dialog.Closed -= Closed;
                if (!result.HasValue && ReferenceEquals(dialog, Open())) dialog.Hide();
            }
        }

        async Task CaptureAsync(AnimationControls current, string moment)
        {
            // 关于页含路径，只拍界面页的动画档位。弹窗由两个实际 Closed 结果留证。
            var file = $"motion-preferences-reset-{moment}-screen.png";
            await WaitForDiagnosticsFrameAsync();
            Require(page.SelectedCategory == "界面" && SettingsWindowIsInFront(window) && Visible(current.Combo), "重置截图目标不可见");
            await CompositionPlaybackProbe.SaveSettingsScreenAsync(window.Handle, (FrameworkElement)Get<Window>(window, "_window").Content,
                Path.Combine(_options.Paths.LogDirectory, file));
            steps.Add(new { stage, file });
        }

        bool Visible(FrameworkElement item)
        {
            if (!item.IsLoaded || item.XamlRoot != page.XamlRoot || item.Visibility != Visibility.Visible) return false;
            var bounds = item.TransformToVisual(scroll).TransformBounds(new Windows.Foundation.Rect(0, 0, item.ActualWidth, item.ActualHeight));
            return bounds.Width > 0 && bounds.Height > 0 && bounds.Top >= -1 && bounds.Left >= -1
                && bounds.Bottom <= scroll.ActualHeight + 1 && bounds.Right <= scroll.ActualWidth + 1;
        }

        static (string Server, string Account)[] Accounts(AppSettings settings) => settings.Servers
            .SelectMany(server => server.Accounts.Select(account => (server.Id, account.Id))).ToArray();
        static (DateTime Stamp, byte[] Bytes) Snapshot(string path) => (File.GetLastWriteTimeUtc(path), File.ReadAllBytes(path));
        static bool Unchanged(string path, (DateTime Stamp, byte[] Bytes) snapshot) =>
            File.GetLastWriteTimeUtc(path) == snapshot.Stamp && File.ReadAllBytes(path).SequenceEqual(snapshot.Bytes);
    }

    private async Task CheckWindowAnimationAsync(SettingsPage page, SettingsWindow window, Fixture fixture, IServiceProvider services)
    {
        var host = Get<Window>(window, "_window");
        var values = fixture.Settings.Ui;
        HomeMotion.ApplyPreference(values.AnimationLevel, values.GpuAnimationsEnabled);
        var records = new List<object>();
        var stage = "首开";
        try
        {
            foreach (var gpu in new[] { true, false })
            {
                stage = gpu ? "精简，标题栏关闭" : "完整，隐藏";
                SeedAnimationCompatibility(fixture, gpu);
                var level = gpu ? UiAnimationLevel.Reduced : UiAnimationLevel.Full;
                await ResizeSettingsProbeWindowAsync(host, gpu ? 1100 : 760, 760);
                // 让关键词列表与界面卡片排序都走过正式 Loaded，再验证切分类、隐藏和恢复。
                await LayoutSettingsAsync(page, "字幕");
                await LayoutSettingsAsync(page, "界面");
                var before = await ShowAnimationControlsAsync(page);
                Require(!HasLegacyGpuEntry(before) && values.GpuAnimationsEnabled == gpu && HomeMotion.GpuPreferenceEnabled == gpu,
                    "独立窗的兼容字段或档位入口不符");
                await SelectAnimationLevelAsync(before.Combo, UiAnimationLevel.Off);
                await LayoutSettingsAsync(page);
                var hidden = ReadAnimationControls(page);
                await VerifyAnimationControlsAsync(page, hidden, UiAnimationLevel.Off, gpu);
                Require(values.GpuAnimationsEnabled == gpu && !HomeMotion.AnimationsEnabled && HomeMotion.GpuPreferenceEnabled == gpu && !HasLegacyGpuEntry(hidden),
                    "关闭后出现闲置选项或旧偏好改变");
                await RecordAsync(hidden, UiAnimationLevel.Off, gpu);

                var system = HomeMotion.SystemAnimationsEnabled;
                await SelectAnimationLevelAsync(hidden.Combo, level);
                await LayoutSettingsAsync(page);
                var (dependentRows, motion, start) = await StartDependentRowAsync(page);
                if (system)
                {
                    await UntilAsync(() => motion.LastBeganAt >= start);
                    Require(motion.IsAnimating && motion.LastEndedAt == 0 && motion.AddedFromOpacity == 0,
                        "关窗前没有捕获详情页从属行的真实淡入");
                }
                var inFlight = SettingsRowsProbeExecution.Read(motion);
                var rows = Get<Dictionary<ItemsControl, SettingsRowsMotion>>(page, "_rowMotions").Values.ToArray();
                var priorities = Get<Dictionary<ListView, SettingsPriorityMotion>>(page, "_priorityMotions").Values.ToArray();
                Require(priorities.Length > 0 && priorities.All(m => WatchCount(m) == 1 && WatchingSystem(m)),
                    "切换分类后没有已接线的排序列表");
                var surface = (Border)VisualTreeHelper.GetParent(dependentRows);
                if (gpu) Native.SendMessage(window.Handle, Native.WmClose, IntPtr.Zero, IntPtr.Zero);
                else window.Hide();
                var stopped = SettingsRowsProbeExecution.Read(motion);
                Require(!window.IsOpen && !Native.IsWindowVisible(window.Handle) && WatchCount(page) == 0
                    && page.IsContentMotionSettled && surface.Clip is null && double.IsNaN(surface.Height)
                    && Get<SettingsRowsFades>(motion, "_fades").Count == 0 && (!system || stopped.LastEndedAt >= inFlight.LastBeganAt),
                    "独立窗退出未释放页面回调、裁切或行动画");
                await Task.Delay(200);
                Require(SettingsRowsProbeExecution.Read(motion) == stopped && !motion.IsAnimating, "隐藏后旧动画回调改写了状态");
                records.Add(new
                {
                    stage,
                    system,
                    inFlight,
                    stopped,
                    hiddenLoaded = page.IsLoaded,
                    pageWatches = WatchCount(page),
                    rowWatches = rows.Sum(WatchCount),
                    rowCount = rows.Length,
                    rowSystem = rows.Count(WatchingSystem),
                    priorityCount = priorities.Length,
                    priorityWatches = priorities.Sum(WatchCount),
                    prioritySystem = priorities.Count(WatchingSystem),
                    priorityLayout = priorities.Count(WatchingLayout)
                });
                Require(rows.Length > 0 && rows.All(m => WatchCount(m) == 0 && !WatchingSystem(m)),
                    "独立窗隐藏后设置行仍在监听动效偏好");
                Require(priorities.All(m => WatchCount(m) == 0 && !WatchingSystem(m) && !WatchingLayout(m) && !m.IsAnimating),
                    "独立窗隐藏后排序列表仍在监听偏好、测量布局或播放回弹");
                // 单独注入隐藏期间迟到的控件通知，正常切档仍由 UIA 完成。
                var cached = hidden.Combo;
                var previous = cached.SelectedItem;
                Require(cached.IsLoaded && previous is not null && cached.SelectedIndex == (int)level,
                    "隐藏前没有保留原动画下拉");
                var late = gpu ? -1 : (int)UiAnimationLevel.Off;
                cached.SelectedIndex = late;
                Require(cached.SelectedIndex == late && !ReferenceEquals(previous, cached.SelectedItem)
                    && values.AnimationLevel == level && values.GpuAnimationsEnabled == gpu
                    && HomeMotion.PreferenceLevel == level && !fixture.SettingsService.HasUnsavedChanges,
                    "隐藏期间的下拉通知未送达或改变了偏好");
                window.Show(new SettingsRequest(services, "界面"));
                await LayoutSettingsAsync(page);
                var restored = await ShowAnimationControlsAsync(page);
                Require(ReferenceEquals(cached, restored.Combo) && cached.SelectedIndex == (int)level
                    && ReferenceEquals(cached.SelectedItem, previous), "重开没有纠正缓存下拉框的迟到选择");
                await VerifyAnimationControlsAsync(page, restored, level, gpu);
                var attached = Get<Dictionary<ItemsControl, SettingsRowsMotion>>(page, "_rowMotions").Values.ToArray();
                var active = Get<Dictionary<ListView, SettingsPriorityMotion>>(page, "_priorityMotions").Values.ToArray();
                Require(window.IsOpen && ReferenceEquals(page, window.Page) && WatchCount(page) == 1
                    && attached.Length > 0 && attached.All(m => WatchCount(m) == 1 && WatchingSystem(m))
                    && active.Length > 0 && active.All(m => WatchCount(m) == 1 && WatchingSystem(m)
                        && WatchingLayout(m) == HomeMotion.DecorativeAnimationsEnabled)
                    && values.AnimationLevel == level && values.GpuAnimationsEnabled == gpu
                    && !fixture.SettingsService.HasUnsavedChanges && fixture.Actions.Plays == 0,
                    "独立窗重开丢失缓存、重复接线或偏好错误");
                await RecordAsync(restored, level, gpu);
            }
            stage = "完成";
        }
        finally
        {
            await WritePerformanceEvidenceAsync("motion-preferences-window.json", new
            {
                stage,
                gpuSource = "anonymous-fixture",
                levelSource = "UIA.SelectionItem",
                dependentRow = "详情页自动播放",
                records
            });
        }

        static bool WatchingSystem(object motion) => Get<SettingsMotionSubscription>(motion, "_systemMotion").IsWatching;
        static bool WatchingLayout(SettingsPriorityMotion motion) => Get<bool>(motion, "_watchingLayout");

        async Task RecordAsync(AnimationControls current, UiAnimationLevel level, bool gpu)
        {
            var name = $"motion-preferences-window-{level}-gpu{(gpu ? 1 : 0)}-screen.png";
            var scroll = Get<ScrollViewer>(page, "SettingsScroll");
            var targets = current.Section.Rows.Take(2)
                .Select(row => (FrameworkElement)current.Rows.ContainerFromItem(row)).ToArray();
            targets[^1].StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 1 });
            await UntilAsync(() => SettingsWindowIsInFront(window) && targets.All(Visible));
            await WaitForDiagnosticsFrameAsync();
            Require(targets.All(Visible), "独立设置窗截图目标不在可见区域");
            await CompositionPlaybackProbe.SaveSettingsScreenAsync(window.Handle, (FrameworkElement)host.Content,
                Path.Combine(_options.Paths.LogDirectory, name));
            var priorities = Get<Dictionary<ListView, SettingsPriorityMotion>>(page, "_priorityMotions").Values.ToArray();
            records.Add(new
            {
                stage,
                name,
                level = level.ToString(),
                gpu,
                pageWatches = WatchCount(page),
                priorityCount = priorities.Length,
                priorityWatches = priorities.Sum(WatchCount),
                prioritySystem = priorities.Count(WatchingSystem),
                priorityLayout = priorities.Count(WatchingLayout),
                title = new ComboBoxAutomationPeer(current.Combo).GetName(),
                gpuVisible = AccelerationControl(current) is not null
            });

            bool Visible(FrameworkElement row)
            {
                var bounds = row.TransformToVisual(scroll).TransformBounds(new Windows.Foundation.Rect(0, 0, row.ActualWidth, row.ActualHeight));
                return row.IsLoaded && row.Visibility == Visibility.Visible && bounds.Height > 0 && bounds.Width > 0
                    && bounds.Top >= -1 && bounds.Left >= -1 && bounds.Bottom <= scroll.ActualHeight + 1 && bounds.Right <= scroll.ActualWidth + 1;
            }
        }
    }
}
