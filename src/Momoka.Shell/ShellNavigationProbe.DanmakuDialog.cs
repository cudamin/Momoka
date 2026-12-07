using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Shell.Windowing;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task DanmakuStandaloneDialogAsync()
    {
        using var fixture = CreateFixture();
        fixture.Settings.Mpv.Pipeline = VideoPipelineKind.Standalone;
        fixture.Settings.Danmaku.Enabled = true;
        fixture.Settings.Danmaku.AutoMatch = false;
        fixture.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
        var paths = new AppPaths(Path.Combine(_options.Paths.Root, "danmaku-standalone-dialog"));
        paths.EnsureCreated();
        using var client = new DandanPlayClient(fixture.Settings, Path.Combine(paths.Root, "cache"), new RejectNetwork(),
            credentials: new DanmakuProbeCredentials("offline-dialog-app", "offline-dialog-secret"));
        var shaders = new ShaderGroupResolver(fixture.Settings.Shaders);
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("独占弹幕弹窗探针禁止创建播放后端"),
            new PlaybackPlanner(fixture.Settings, shaders, paths.ShaderCacheDirectory, paths.ScreenshotDirectory), allowPlayback: false);
        Field(playback, "_current", new DanmakuProbeHandle());
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images, shaders, fixture.Dispatcher, client);
        vm.Connect();
        Field(vm, "_nowPlaying", new EmbyItem
        {
            Type = EmbyItemType.Movie,
            Name = "匿名独占弹幕弹窗",
            ProviderIds = { ["Tmdb"] = "209867" }
        });
        var shell = new ShellPage();
        Field(shell, "_window", _window);
        typeof(PlayerPage).GetProperty("ViewModel", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(shell.PlayerRoot, vm);
        _root.Children.Add(shell);
        var policyBefore = _window!.TopMost;
        var nativeBefore = NativeTopMost(_window.Handle);
        HostWindow? blocker = null;
        ContentDialog? open = null;
        var calls = 0;
        void Requested()
        {
            calls++;
            Call(shell, "OnDanmakuRequested");
        }
        vm.DanmakuRequested += Requested;
        try
        {
            ResizeProbeClient(1100, 900);
            await LayoutAsync(shell);
            _window.TopMost = false;
            Require(Native.SetWindowPos(_window.Handle, Native.HwndNoTopMost, 0, 0, 0, 0,
                Native.SwpNoMove | Native.SwpNoSize | Native.SwpNoActivate), "无法建立主窗口非置顶前件");
            var blockerContent = new Grid { Background = (Brush)Application.Current.Resources["EgWindowBrush"] };
            blockerContent.Children.Add(new TextBlock
            {
                Text = "匿名置顶遮挡窗：只用于验证弹幕设置前置与恢复，不播放媒体。",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(32),
                Style = (Style)Application.Current.Resources["EgBodyStyle"]
            });
            blocker = new HostWindow { Content = blockerContent, FreeSizing = true };
            blocker.Show(false, _options.Screen);
            Require(Native.GetWindowRect(_window.Handle, out var frame), "无法读取主窗口位置");
            Require(Native.SetWindowPos(blocker.Handle, Native.HwndTopMost, frame.Left, frame.Top, frame.Width, frame.Height,
                Native.SwpNoActivate), "无法建立匿名置顶遮挡窗");
            blocker.TopMost = true;
            blocker.Activate();
            await LayoutAsync(blockerContent);
            WriteNativeState("遮挡窗首次布局后");
            // Show/岛首帧会排入窗口样式更新；先等其完成，再建立要与生产弹框比较的原生层级。
            await WaitForDiagnosticsFrameAsync();
            Require(Native.SetWindowPos(_window.Handle, Native.HwndNoTopMost, 0, 0, 0, 0,
                Native.SwpNoMove | Native.SwpNoSize | Native.SwpNoActivate), "无法在匿名遮挡窗首帧后建立主窗非置顶前件");
            Require(Native.SetWindowPos(blocker.Handle, Native.HwndTopMost, 0, 0, 0, 0,
                Native.SwpNoMove | Native.SwpNoSize | Native.SwpNoActivate), "无法在匿名遮挡窗首帧后建立置顶前件");
            blocker.Activate();
            WriteNativeState("遮挡前件");
            Require(NativeTopMost(blocker.Handle), "匿名遮挡窗未进入原生置顶带");
            Require(!NativeTopMost(_window.Handle), "主窗非置顶前件失效");
            Require(WindowAbove(blocker.Handle, _window.Handle), "匿名置顶窗没有排在主窗前面，见原生层级诊断");
            Require(!_window.TopMost, "主窗口图钉策略不应被遮挡前件改变");
            await CompositionPlaybackProbe.SaveScreenAsync(blocker, Path.Combine(_options.Paths.LogDirectory,
                "player-danmaku-dialog-covered-screen.png"), validateEdges: false);

            for (var cycle = 1; cycle <= 2; cycle++)
            {
                NotifyMenu();
                WriteNativeState($"第{cycle}轮请求后");
                await UntilAsync(() => OpenDialog() is not null && Get<bool>(shell, "_danmakuDialogOpen"));
                open = OpenDialog()!;
                await LayoutAsync(open);
                var panel = open.Content as DanmakuPanel ?? throw new InvalidOperationException("独占请求没有建立正式弹幕面板");
                Require(Get<ComboBox>(panel, "MatchModeBox").Visibility == Visibility.Visible
                    && Get<Grid>(panel, "TmdbRow").Visibility == Visibility.Visible
                    && Get<TextBox>(panel, "TmdbIdBox").Text == "209867", "真实弹幕对话框未显示 TMDB 匹配控件");
                await UntilAsync(() => NativeTopMost(_window.Handle) && WindowAbove(_window.Handle, blocker.Handle));
                Require(!_window.TopMost, "弹窗临时前置修改了主窗口图钉策略");
                blocker.Activate();
                await UntilAsync(() => WindowAbove(blocker.Handle, _window.Handle));
                Require(ReferenceEquals(OpenDialog(), open), "独占窗重新激活时原弹幕对话框意外关闭");
                NotifyMenu();
                await UntilAsync(() => WindowAbove(_window.Handle, blocker.Handle));
                await LayoutAsync(open);
                Require(OpenDialogs().Count() == 1 && ReferenceEquals(OpenDialog(), open), "重复独占请求创建了多张弹幕对话框");
                // 此处不能使用 SaveProbeScreenAsync：它会自行置顶，掩盖本项要测的生产前置行为。
                await CompositionPlaybackProbe.SaveScreenAsync(_window.Handle, Path.Combine(_options.Paths.LogDirectory,
                    $"player-danmaku-dialog-open-{cycle}-screen.png"), allowOwnedPopups: true);
                var close = Descendants(open).OfType<Button>().Single(button => button.Name == "CloseButton"
                    && Equals(button.Content, open.CloseButtonText));
                ((IInvokeProvider)new ButtonAutomationPeer(close).GetPattern(PatternInterface.Invoke)).Invoke();
                await UntilAsync(() => OpenDialog() is null && !Get<bool>(shell, "_danmakuDialogOpen"));
                open = null;
                await UntilAsync(() => !NativeTopMost(_window.Handle) && WindowAbove(blocker.Handle, _window.Handle));
                Require(!_window.TopMost && Get<int>(_window, "_dialogFrontHolds") == 0, "关闭弹幕设置没有归还原生层级或临时持有权");
            }
            Require(calls == 4 && fixture.Actions.Plays == 0, "独占消息没有到达正式宿主或意外请求播放");
            File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, "player-danmaku-dialog.txt"),
                "匿名假在播句柄；正式VM消息→宿主弹幕请求→真实ContentDialog。匿名置顶窗先盖住非置顶主窗；两轮弹窗临时进入置顶带并压过遮挡窗，遮挡窗再次激活后重复请求将同一张弹框重新前置；UIA关闭后原生/图钉策略恢复。未创建解码器、真实服务器或发送弹幕；uosc物理点击另验。\n");
        }
        finally
        {
            try
            {
                open?.Hide();
                foreach (var dialog in OpenDialogs().ToArray()) dialog.Hide();
                await UntilAsync(() => !Get<bool>(shell, "_danmakuDialogOpen"));
            }
            finally
            {
                vm.DanmakuRequested -= Requested;
                try { blocker?.Dispose(); }
                finally
                {
                    _window.TopMost = policyBefore;
                    var restored = Native.SetWindowPos(_window.Handle, nativeBefore ? Native.HwndTopMost : Native.HwndNoTopMost,
                        0, 0, 0, 0, Native.SwpNoMove | Native.SwpNoSize | Native.SwpNoActivate);
                    _root.Children.Remove(shell);
                    shell.PlayerRoot.Shutdown();
                    await vm.ShutdownAsync();
                    Require(restored, "探针结束后无法还原主窗口原生层级");
                }
            }
        }

        void NotifyMenu() => Call(vm, "OnVideoWindowMessage",
            new PlaybackUpdate<(string, string)>(playback.Generation, (MpvDanmaku.Menu, "open")));
        IEnumerable<ContentDialog> OpenDialogs() => VisualTreeHelper.GetOpenPopupsForXamlRoot(shell.XamlRoot)
            .Where(popup => popup.Child is not null).SelectMany(popup => Descendants(popup.Child))
            .OfType<ContentDialog>().Where(dialog => dialog.Content is DanmakuPanel).Distinct();
        ContentDialog? OpenDialog() => OpenDialogs().SingleOrDefault();
        void WriteNativeState(string stage) => File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "player-danmaku-dialog-native.txt"),
            $"{stage}: host=0x{_window.Handle:X}, policy={_window.TopMost}, native={NativeTopMost(_window.Handle)}, "
            + $"blocker=0x{blocker?.Handle:X}, blockerPolicy={blocker?.TopMost}, blockerNative={blocker is not null && NativeTopMost(blocker.Handle)}, "
            + $"blockerAbove={blocker is not null && WindowAbove(blocker.Handle, _window.Handle)}, "
            + $"calls={calls}, dialogOpen={Get<bool>(shell, "_danmakuDialogOpen")}, popups={VisualTreeHelper.GetOpenPopupsForXamlRoot(shell.XamlRoot).Count}\n");
    }

    private static bool NativeTopMost(IntPtr window) =>
        (Native.GetWindowLongPtr(window, Native.GwlExStyle).ToInt64() & Native.WsExTopMost) != 0;

    private static bool WindowAbove(IntPtr above, IntPtr below)
    {
        var seen = new HashSet<IntPtr>();
        for (var current = Native.GetWindow(below, 3); current != IntPtr.Zero && seen.Add(current); current = Native.GetWindow(current, 3))
            if (current == above) return true;
        return false;
    }
}
