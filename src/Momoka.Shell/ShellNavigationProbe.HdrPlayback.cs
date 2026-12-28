using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Localization;
using Momoka.Shell.Platform;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task PlayerHdrPlaybackAsync()
    {
        using var playerTitle = UsePlayerProbeTitleBar();
        using var fixture = CreateFixture();
        var settings = fixture.Settings;
        settings.Mpv.Backend = MpvBackendKind.BuiltInLibMpv;
        settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        settings.Video.HdrMode = "tonemap";
        settings.Video.TemporaryWindowsHdr = false;
        settings.Danmaku.Enabled = false;
        var paths = fixture.Services.GetRequiredService<AppPaths>();
        // PlayLocalAsync checks existence. Only the in-memory backend receives this empty local file.
        using var marker = new FileStream(Path.Combine(paths.Root, "hdr-local.mkv"), FileMode.CreateNew,
            FileAccess.Write, FileShare.Read | FileShare.Delete, 1, FileOptions.DeleteOnClose);
        var backend = new HdrMenuBackend(marker.Name);
        var shaders = new ShaderGroupResolver(settings.Shaders);
        var playback = new PlaybackService(fixture.Session, settings, () => backend, new PlaybackPlanner(settings, shaders));
        playback.AttachHdr((_, _) => backend.Screen, backend);
        using var client = new DandanPlayClient(settings, Path.Combine(paths.Root, "cache"), new RejectNetwork());
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images,
            shaders, new UiDispatcher(_root.DispatcherQueue), client);
        var page = new PlayerPage();
        page.Attach(vm, new ShellPage(), _window!);
        _root.Children.Add(page);
        var menu = Get<MenuFlyout>(page, "PictureMenu");
        var item = new EmbyItem { Id = "hdr-local", Name = "HDR 离线验证", Type = EmbyItemType.Movie };
        var playing = playback.PlayLocalAsync(new() { Path = marker.Name, Title = item.Name, Item = item }, CancellationToken.None);
        var originalTopMost = _window!.TopMost;
        try
        {
            ResizeProbeClient(1100, 760);
            _window.TopMost = true;
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAsync(page);
            await UntilAsync(() => vm.Tracks.Any(track => track.Type == "video") && playback.HdrInfo is
            { Source: VideoRange.Pq, Actual: HdrTarget.Sdr, Reason: HdrReason.ToneMap }, 200);

            await SelectOutputAsync("hdr-passthrough", capture: true);
            await UntilAsync(() => playback.HdrInfo is
            { Preferences.Mode: "passthrough", Actual: HdrTarget.Sdr, Reason: HdrReason.OutputFailed }, 200);
            await CheckDialogAsync("fallback", "SDR (BT.709)", HdrReason.OutputFailed);

            backend.RejectPq = false;
            await SelectOutputAsync("hdr-retry");
            await UntilAsync(() => playback.HdrInfo is
            { Preferences.Mode: "passthrough", Actual: HdrTarget.Pq, Reason: HdrReason.WindowsOn }, 200);
            await CheckDialogAsync("recovered", "HDR (PQ / BT.2020)", HdrReason.WindowsOn);

            var active = backend.Screen;
            backend.Screen = active with { Enabled = false, UserEnabledButInactive = true, CanSwitch = false, PeakNits = null, WhiteNits = null };
            await UntilAsync(() => playback.HdrInfo is { Actual: HdrTarget.Sdr, Reason: HdrReason.WindowsInactive }, 200);
            await CheckDialogAsync("inactive", "SDR (BT.709)", HdrReason.WindowsInactive);
            backend.Screen = active;
            await UntilAsync(() => playback.HdrInfo is { Actual: HdrTarget.Pq, Reason: HdrReason.WindowsOn }, 200);

            await SelectOutputAsync("hdr-tonemap");
            await UntilAsync(() => playback.HdrInfo is
            { Preferences.Mode: "tonemap", Actual: HdrTarget.Sdr, Reason: HdrReason.ToneMap }, 200);
            Require(backend.Properties["target-peak"] == "auto" && backend.Properties["target-colorspace-hint"] == "no",
                "切回 SDR 后仍保留 HDR 峰值或颜色空间提示");
            await SelectOutputAsync("hdr-auto");
            await UntilAsync(() => playback.HdrInfo is
            { Preferences.Mode: "", Actual: HdrTarget.Pq, Reason: HdrReason.WindowsOn }, 200);
            Require(settings.Video.HdrMode == "tonemap" && !settings.Video.TemporaryWindowsHdr,
                "自动适配改变了全局偏好或授予了系统切换权限");
        }
        finally
        {
            menu.Hide();
            _window.TopMost = originalTopMost;
            page.Detach();
            await backend.StopAsync();
            try { await playing; }
            finally
            {
                page.Shutdown();
                _root.Children.Remove(page);
                await vm.ShutdownAsync();
            }
        }
        Require(!playback.IsPlaying && playback.HdrInfo is null && backend.DisplayWrites == 0 && fixture.Transport.Requests.Count == 0,
            "离线 HDR 播放没有收尾，或尝试了系统写入或网络访问");

        async Task OpenAsync()
        {
            await UntilAsync(() => !menu.IsOpen && OpenMenuPopups().Length == 0);
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAsync(page);
            await WaitForDiagnosticsFrameAsync();
            menu.ShowAt(page, new FlyoutShowOptions { Position = new Windows.Foundation.Point(80, 80) });
            await UntilAsync(() => menu.IsOpen && menu.Items.Count > 0);
            await LayoutAsync(page);
        }

        async Task InvokeAndCloseAsync(MenuFlyoutItem item)
        {
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Closed(object? sender, object args) => closed.TrySetResult();
            menu.Closed += Closed;
            try
            {
                new MenuFlyoutItemAutomationPeer(item).Invoke();
                // The automation peer can leave an ancestor flyout open after invoking a nested row.
                await WaitForDiagnosticsFrameAsync();
                if (menu.IsOpen) menu.Hide();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(4));
                await WaitForDiagnosticsFrameAsync();
            }
            finally { menu.Closed -= Closed; }
        }

        async Task SelectOutputAsync(string action, bool capture = false)
        {
            await OpenAsync();
            var rows = menu.Items;
            foreach (var label in new[] { "画面", "HDR 相关", "输出模式" })
            {
                var group = rows.OfType<MenuFlyoutSubItem>().SingleOrDefault(entry => entry.Text == UiText.Translate(label))
                    ?? throw new InvalidOperationException("缺少画面菜单：" + label);
                await UntilAsync(() => group.IsLoaded);
                var expand = FrameworkElementAutomationPeer.CreatePeerForElement(group)?.GetPattern(PatternInterface.ExpandCollapse)
                    as IExpandCollapseProvider ?? throw new InvalidOperationException("无法展开菜单：" + label);
                group.Focus(FocusState.Programmatic);
                expand.Expand();
                await UntilAsync(() => group.Items[0].IsLoaded && group.Items[0].ActualHeight > 0);
                rows = group.Items;
            }
            var choices = rows.OfType<MenuFlyoutItem>().ToArray();
            Require(choices.Select(choice => choice.Text).SequenceEqual(new[]
                { "自动适配显示器", "映射到 SDR", "HDR 输出（按显示器能力映射）", "重新检测 HDR 输出" }.Select(UiText.Translate)),
                "HDR 输出模式菜单没有完整显示四个操作");
            var row = choices.Single(choice => choice.Tag is PlayerMenuNode node && node.HostAction == action);
            await LayoutAsync(row);
            if (capture)
            {
                await WaitForDiagnosticsFrameAsync();
                // A flyout may be hosted outside the XAML island. Capture only this row's actual presenter.
                DependencyObject? parent = row;
                while (parent is not null and not MenuFlyoutPresenter) parent = VisualTreeHelper.GetParent(parent);
                var presenter = parent as MenuFlyoutPresenter ?? throw new InvalidOperationException("未找到 HDR 子菜单宿主");
                Require(presenter.IsLoaded && presenter.ActualWidth > 0 && choices.All(item => item.IsLoaded && item.ActualHeight > 0),
                    "HDR 子菜单尚未完成布局");
                await SaveSettledFrameAsync(presenter, "player-hdr-menu-render.png");
            }
            Require(row.IsLoaded && row.IsEnabled && row.Visibility == Visibility.Visible, "HDR 菜单不可操作：" + action);
            await InvokeAndCloseAsync(row);
        }

        async Task CheckDialogAsync(string stage, string target, HdrReason reason)
        {
            await OpenAsync();
            var info = menu.Items.OfType<MenuFlyoutItem>().Single(row => row.Text == UiText.Translate("播放信息…"));
            await LayoutAsync(info);
            await InvokeAndCloseAsync(info);
            await UntilAsync(() => DialogsFor(page.XamlRoot).Length == 1);
            var dialog = DialogsFor(page.XamlRoot).Single();
            try
            {
                await LayoutAsync(dialog);
                var body = (TextBlock)((ScrollViewer)dialog.Content).Content;
                var text = body.Text;
                Require(body.IsLoaded && body.ActualHeight > 0 && text.Contains("HDR (PQ)", StringComparison.Ordinal)
                    && text.Contains(UiText.Translate("HDR 输出（按显示器能力映射）"), StringComparison.Ordinal)
                    && text.Contains(UiText.Format("{0} · Windows HDR {1} · 显示输出位深 {2}",
                        UiText.Format("显示器 {0}", 2), UiText.Translate(reason == HdrReason.WindowsInactive
                            ? "已选择开启，当前未生效" : "开启"), "10 bit"), StringComparison.Ordinal)
                    && text.Contains(UiText.Format("实际渲染目标 {0} · {1}", target, HdrText.Reason(reason)), StringComparison.Ordinal)
                    && !text.Contains(backend.Screen.Id, StringComparison.Ordinal), "播放信息缺失或与当前目标不符：" + stage);
                Require(text.Contains("850 nits", StringComparison.Ordinal) == (reason == HdrReason.WindowsOn)
                    && text.Contains("180 nits", StringComparison.Ordinal) == (reason == HdrReason.WindowsOn), "峰值或参考白显示错误：" + stage);
                Require(settings.Video.HdrMode == "tonemap" && !settings.Video.TemporaryWindowsHdr,
                    "播放菜单改变了全局偏好或授予了系统切换权限");
                await SaveProbeScreenAsync($"player-hdr-info-{stage}-screen.png", PopupContaining(dialog));
                new ButtonAutomationPeer(Descendants(dialog).OfType<Button>().Single(button => button.Name == "CloseButton")).Invoke();
                await UntilAsync(() => !DialogsFor(page.XamlRoot).Contains(dialog));
            }
            finally { if (DialogsFor(page.XamlRoot).Contains(dialog)) dialog.Hide(); }
        }
    }

    private sealed class HdrMenuBackend(string path) : IPlaybackBackend, IPlaybackHandle, IPlayerControl,
        IFileScopedPlayerControl, IHdrDisplayControl
    {
        private readonly TaskCompletionSource<PlaybackExit> _exit = Pending<PlaybackExit>();
        public volatile HdrDisplay Screen = new("private-screen-marker", 2, true, true, true, 850, 180, 10);
        public ConcurrentDictionary<string, string> Properties { get; } = new(StringComparer.Ordinal);
        public volatile bool RejectPq = true;
        public int DisplayWrites;
        public HdrDisplay Read(string id) => id == Screen.Id ? Screen : new();
        public bool SetEnabled(string id, bool enabled)
        {
            Interlocked.Increment(ref DisplayWrites);
            return false;
        }

        public string DisplayName => "HDR 离线后端";
        public string? Validate() => null;
        public Task<IPlaybackHandle> StartAsync(PlaybackRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Require(request.MediaUrl.IsFile && request.MediaUrl.LocalPath == path && request.Hdr is { Temporary: false },
                "HDR 菜单探针只接受未授权切屏的匿名本地文件");
            foreach (var (name, value) in request.PlayerOptions) Properties[name] = value;
            return Task.FromResult<IPlaybackHandle>(this);
        }

        public bool HasControlChannel => true;
        public bool? PictureInHostWindow => true;
        public bool IsPaused => false;
        public long FileGeneration => 7;
        public PlayerStatus Status { get; } = new() { Loaded = true, Position = 10, Duration = 120 };
        public event Action<bool>? PauseChanged { add { } remove { } }
        public event Action<PlayerStatus>? StatusChanged { add { } remove { } }
        public event Action<IReadOnlyList<MpvTrack>>? TracksChanged { add { } remove { } }
        public Task<double?> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult<double?>(Status.Position);
        public Task<PlaybackExit> WaitForExitAsync(CancellationToken cancellationToken) => _exit.Task.WaitAsync(cancellationToken);
        public Task StopAsync()
        {
            _exit.TrySetResult(new(PlaybackEndReason.Stopped, Status.Position, 0, null));
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task ShowMessageAsync(string text) => Task.CompletedTask;
        public Task SetPropertyAsync(string name, object? value, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<MpvTrack>> GetTracksAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MpvTrack>>([new(1, "video", null, "HDR", true, true) { Codec = "hevc" }]);
        public Task<double?> GetNumberAsync(string name, CancellationToken cancellationToken) => Task.FromResult<double?>(null);
        public Task<string?> GetTextAsync(string name, CancellationToken cancellationToken) => Task.FromResult(name switch
        {
            "current-vo" => "gpu-next",
            "current-gpu-context" => "d3d11",
            "vid" => "1",
            "video-params/gamma" => "pq",
            "video-target-params/gamma" => Properties.GetValueOrDefault("target-trc"),
            "video-target-params/primaries" => Properties.GetValueOrDefault("target-prim"),
            _ => Properties.GetValueOrDefault(name)
        });

        public Task<bool> CommandAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<bool> CommandForFileAsync(long expectedFileGeneration, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (expectedFileGeneration != FileGeneration || arguments is not ["set", var name, var value]
                || RejectPq && name == "target-trc" && value == "pq") return Task.FromResult(false);
            Properties[name] = value;
            return Task.FromResult(true);
        }
    }
}
