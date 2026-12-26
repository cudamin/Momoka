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

    private async Task SettingsOpeningAsync(bool inspect)
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync("a.invalid", "a");
        await fixture.SelectAsync("b.invalid", "b");
        fixture.Capabilities.InterfaceFlavor = ServerInterfaceFlavor.Generic;
        fixture.Capabilities.Sources = fixture.Session.Sources.Select(scope =>
            new ServerSettingsSource(scope, MediaServerKind.Emby, true)).ToArray();
        var paths = CreateProbePaths("settings-opening");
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
            window.Show(new SettingsRequest(services, "界面"));
            timing.Add($"首次导航和显示 {watch.ElapsedMilliseconds} ms");
            var page = window.Page ?? throw new InvalidOperationException("正式设置页未导航");
            Require(Get<Action?>(page.ViewModel, "_clearHeroCache") is not null, "初次设置页未绑定详情背景清理");
            await LayoutSettingsAsync(page);
            await WaitForDiagnosticsFrameAsync();
            timing.Add($"首次正文稳定 {watch.ElapsedMilliseconds} ms；行={page.Realised}");

            // 2026-11-14 用户报「点完设置会自动跑到主窗口后面，再点一次设置也不会跑到前面」。这一步走用户
            // 真正走的那条路：先把主窗口提到前面（盖住设置窗口），再按一次设置。Window.Activate 对已经
            // 看得见的窗口只 SetActiveWindow、不改 z 序，所以 Show 必须自己 MoveInZOrderAtTop。
            // 放在 presenter.IsAlwaysOnTop 之前：那个开关是探针为了拍图自己加的置顶，会把这里要验的东西
            // 整个盖过去。
            _window!.Activate();
            window.Show(new SettingsRequest(services, "界面"));
            await LayoutAsync(page);
            await WaitForDiagnosticsFrameAsync();
            Require(SettingsWindowIsInFront(window), "主窗口在前时再按设置，设置窗口没有回到主窗口前面");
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
            if (!inspect) await SettingsAppearanceAsync(page, window, fixture.Settings);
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
}
