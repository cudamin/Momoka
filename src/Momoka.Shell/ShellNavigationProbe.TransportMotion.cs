using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 真实 Button → VM → PlaybackService → 匿名句柄。只有收到正确命令才模拟播放器的状态回报。
    private Task TransportMotionAsync() => RunTransportMotionAsync(volumeCapture: null);

    private async Task RunTransportMotionAsync(bool? volumeCapture)
    {
        using var playerTitle = UsePlayerProbeTitleBar();
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        fixture.Settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        fixture.Settings.Playback.ReportProgressToServer = false;
        var paths = new AppPaths(Path.Combine(_options.Paths.Root, "transport-motion"));
        paths.EnsureCreated();
        using var client = new DandanPlayClient(fixture.Settings, paths.Root, new RejectNetwork());
        var shaders = new ShaderGroupResolver(fixture.Settings.Shaders);
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("图标探针禁止创建播放后端"),
            new PlaybackPlanner(fixture.Settings, shaders), allowPlayback: false);
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images,
            shaders, fixture.Dispatcher, client)
        { Title = "离线播放图标检查" };
        var handle = new TransportProbeHandle();
        var request = new PlaybackRequest { MediaUrl = new Uri("file:///C:/offline/not-played.mp4"), Title = vm.Title };
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var tracksType = typeof(PlaybackService).Assembly.GetType("Momoka.Playback.PlaybackTrackState")!;
        var tracks = Activator.CreateInstance(tracksType, flags, null, [new Momoka.Emby.MediaSource(), request], null)!;
        var attemptType = typeof(PlaybackService).GetNestedType("PlayingAttempt", BindingFlags.NonPublic)!;
        var attempt = Activator.CreateInstance(attemptType, flags, null,
            [handle, request, playback.Generation, tracks, fixture.Session.Capture()], null)!;
        Field(playback, "_current", handle);
        Field(playback, "_active", attempt);
        var original = HomeMotion.PreferenceLevel;
        var originalGpu = HomeMotion.GpuPreferenceEnabled;
        using var preference = volumeCapture.HasValue ? UsePerformanceMotion(fixture.Settings.Ui) : null;
        var page = new PlayerPage();
        var readings = new List<object>();
        var completed = false;
        page.Attach(vm, new ShellPage(), _window!);
        _root.Children.Add(page);
        try
        {
            if (!volumeCapture.HasValue) HomeMotion.ApplyPreference(true);
            // 该夹具只摆控制层，不进入视频窗口。按进场相同的生命周期监听两处动画开关。
            Get<MotionPreferenceWatch>(page, "_playerPreferences").Start();
            // 宽窗隐藏了重复的播放键。窄窗同时露出原生播放键和音量条。
            ResizeProbeClient(560, 680);
            Call(vm, "ApplyStatus", handle.Status);
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAsync(page);
            var play = Get<MorphingStateGlyph>(page, "PlayMotion");
            var mute = Get<MorphingStateGlyph>(page, "MuteMotion");
            await UntilAsync(() => play.ActualWidth > 0 && mute.ActualWidth > 0 && play.Glyphs.Count == 2 && mute.Glyphs.Count == 2);
            End(play, false, "\uE769");
            End(mute, false, "\uE767");
            if (volumeCapture is bool capture)
            {
                await ProbeVolumeButtonAsync(capture, fixture, page, vm, handle, mute);
                return;
            }
            await SaveRenderAsync(page, "transport-playing.png");
            await PressAsync(play, true);
            await PressAsync(mute, true);
            await SaveRenderAsync(page, "transport-paused-muted.png");
            await PressAsync(play, false, disableDuring: true);
            await PressAsync(mute, false);
            HomeMotion.ApplyPreference(true);
            var expected = HomeMotion.AnimationsEnabled ? TimeSpan.FromMilliseconds(220) : TimeSpan.Zero;
            Require(new[] { "TitleStrip", "TransportRow", "Rail" }.All(name =>
                Get<FrameworkElement>(page, name).OpacityTransition?.Duration == expected), "重新开启动画未恢复三条边的偏好");
            Require(fixture.Actions.Plays == 0 && handle.Presses == 4, "播放/静音命令次数不正确");
            foreach (var accelerated in new[] { false, true })
            {
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, accelerated);
                await PressAsync(play, true);
                await PressAsync(mute, true);
                await PressAsync(play, false);
                await PressAsync(mute, false);
            }
            Require(fixture.Actions.Plays == 0 && handle.Presses == 12, "精简档图标命令有遗漏或重复");
            completed = true;

            async Task PressAsync(MorphingStateGlyph glyph, bool alternate, bool disableDuring = false)
            {
                var button = Get<Button>(page, glyph.IsTransport ? "PlayButton" : "MuteButton");
                var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button) ?? new ButtonAutomationPeer(button);
                Require(button.Visibility == Visibility.Visible && button.IsEnabled && button.ActualWidth > 0
                    && !string.IsNullOrWhiteSpace(peer.GetName()), "播放按钮未显示或缺读屏名称：" + button.Name);
                var before = handle.Presses;
                ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
                await UntilAsync(() => handle.Presses > before);
                Require(handle.Presses == before + 1 && (glyph.IsTransport ? handle.Status.Paused : handle.Status.Muted) == alternate
                    && glyph.IsAlternate != alternate, "内核回报之前图标已变，或命令发错：" + button.Name);
                var enabled = HomeMotion.AnimationsEnabled;
                Call(vm, "ApplyStatus", handle.Status);
                Require(glyph.IsAlternate == alternate && glyph.IsAnimating == enabled, "状态未驱动图标：" + button.Name);
                if (!enabled) Require(glyph.LastPath == "Static" && glyph.LastRenderingCount == 0 && glyph.LastFallbackReason is null,
                    "关闭动画时仍在驱动图标：" + button.Name);
                if (enabled && HomeMotion.PreferenceLevel == UiAnimationLevel.Reduced)
                {
                    var fade = Get<Storyboard>(glyph, "_fade");
                    fade.Pause();
                    try
                    {
                        fade.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(45));
                        await WaitForDiagnosticsFrameAsync();
                        var opacities = glyph.Glyphs.Select(icon => icon.Opacity).ToArray();
                        Require(glyph.LastPath == "Storyboard" && glyph.LastRenderingCount == 0 && glyph.LastFallbackReason is null
                            && fade.Children.Count == 2 && opacities.All(value => value is > 0 and < 1)
                            && Math.Abs(opacities.Sum() - 1) < .002 && glyph.MorphPath?.Visibility != Visibility.Visible,
                            "精简档应只交接两端图标，不应显示形变路径：" + button.Name);
                        readings.Add(new { button.Name, alternate, glyph.Progress, opacities, HomeMotion.GpuPreferenceEnabled, level = "Reduced" });
                        if (glyph.IsTransport && alternate && !HomeMotion.GpuPreferenceEnabled)
                            await SaveProbeScreenAsync("transport-reduced-mid-screen.png");
                    }
                    finally { fade.Resume(); }
                }
                else if (enabled)
                {
                    await UntilAsync(() => glyph.Progress is > 0.001 and < 0.999 || !glyph.IsAnimating);
                    Require(glyph.Progress is > 0 and < 1, "未采到图标中间帧：" + button.Name);
                    if (glyph.IsTransport)
                    {
                        Require(glyph.MorphPath is
                        {
                            Visibility: Visibility.Visible, Opacity: > 0, Fill: not null,
                            Data: PathGeometry { Figures.Count: 2 } geometry
                        } && geometry.Figures[1].StartPoint.X is > 10.5 and < 11.5,
                            "播放图标未产生中间轮廓");
                    }
                    else Require(glyph.LastPath == "Rendering" && glyph.LastRenderingCount > 0 && glyph.LastFallbackReason is null
                        && glyph.Glyphs.All(icon => icon.Opacity is > 0 and < 1), "有声和静音未按渲染帧交接");
                    readings.Add(new { button.Name, alternate, glyph.Progress, disableDuring });
                }
                if (disableDuring)
                {
                    var badge = Get<Border>(page, "PulseBadge");
                    var scale = Get<ScaleTransform>(page, "PulseScale");
                    Require(badge.Visibility == Visibility.Visible, "恢复播放未给出图标回执");
                    var strips = new[] { "TitleStrip", "TransportRow", "Rail" }
                        .Select(name => Get<FrameworkElement>(page, name)).ToArray();
                    var targets = strips.Select(strip => strip.Opacity).ToArray();
                    HomeMotion.ApplyPreference(false);
                    Require(strips.All(strip => strip.OpacityTransition?.Duration == TimeSpan.Zero)
                        && strips.Select(strip => strip.Opacity).SequenceEqual(targets), "关动画改变控制层目标或遗留过渡");
                    await Task.Delay(20);
                    Require(badge.Visibility == Visibility.Visible && badge.Opacity == 1
                        && scale.ScaleX == 1 && scale.ScaleY == 1, "中断后应继续显示完整的静态回执");
                    await SaveProbeScreenAsync("transport-disabled-screen.png");
                    await UntilAsync(() => badge.Visibility == Visibility.Collapsed);
                }
                if (enabled && !disableDuring) await UntilAsync(() => !glyph.IsAnimating);
                End(glyph, alternate, glyph.IsTransport ? alternate ? "\uE768" : "\uE769" : alternate ? "\uE74F" : "\uE767");
            }

            void End(MorphingStateGlyph glyph, bool alternate, string icon)
            {
                Require(!glyph.IsAnimating && glyph.Progress == (alternate ? 1 : 0) && glyph.IsAlternate == alternate
                    && glyph.CurrentGlyph is FontIcon { Opacity: 1 } current && current.Glyph == icon
                    && glyph.Glyphs[alternate ? 0 : 1].Opacity == 0 && glyph.MorphPath?.Visibility != Visibility.Visible,
                    "终态图标与播放状态不一致：" + glyph.Name);
                readings.Add(new { glyph.Name, alternate, glyph.Progress, icon, settled = true });
            }
        }
        finally
        {
            if (!volumeCapture.HasValue) HomeMotion.ApplyPreference(original, originalGpu);
            Field(playback, "_active", null);
            Field(playback, "_current", null);
            page.Detach();
            page.Shutdown();
            _root.Children.Remove(page);
            page.ReleaseVideoSurface();
            await vm.ShutdownAsync();
            if (!volumeCapture.HasValue)
                File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, "transport-motion.json"),
                    JsonSerializer.Serialize(new { completed, handle.Presses, readings }));
        }
    }

    private sealed class TransportProbeHandle : IPlaybackHandle, IPlayerControl
    {
        public int Presses { get; private set; }
        public TaskCompletionSource<long>? MuteReceived { get; set; }
        public PlayerStatus Status { get; private set; } = new() { Loaded = true, Duration = 600, Position = 120, Volume = 75, VolumeKnown = true };
        public bool IsPaused => Status.Paused;
        public bool HasControlChannel => true;
        public bool? PictureInHostWindow => true;
        public event Action<bool>? PauseChanged { add { } remove { } }
        public event Action<PlayerStatus>? StatusChanged { add { } remove { } }
        public event Action<IReadOnlyList<MpvTrack>>? TracksChanged { add { } remove { } }
        public Task<bool> CommandAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            if (arguments is not ["cycle", "pause"]) return Task.FromResult(false);
            Status = Status with { Paused = !Status.Paused };
            Presses++;
            return Task.FromResult(true);
        }
        public Task SetPropertyAsync(string name, object? value, CancellationToken cancellationToken)
        {
            if (name == "mute" && value is bool mute)
            {
                Status = Status with { Muted = mute };
                Presses++;
                MuteReceived?.TrySetResult(System.Diagnostics.Stopwatch.GetTimestamp());
            }
            return Task.CompletedTask;
        }
        public Task<double?> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult<double?>(Status.Position);
        public Task<PlaybackExit> WaitForExitAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("禁止播放");
        public Task StopAsync() => Task.CompletedTask;
        public Task ShowMessageAsync(string text) => Task.CompletedTask;
        public Task<IReadOnlyList<MpvTrack>> GetTracksAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<MpvTrack>>([]);
        public Task<double?> GetNumberAsync(string name, CancellationToken cancellationToken) => Task.FromResult<double?>(null);
        public Task<string?> GetTextAsync(string name, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
