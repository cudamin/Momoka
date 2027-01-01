using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Localization;
using Momoka.Shell.Platform;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 生产播放链只连接 .invalid 假 HTTP 和内存句柄，既不创建原生播放器也不写入观看记录。
    private async Task PlayerBitrateAsync()
    {
        using var title = UsePlayerProbeTitleBar();
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var settings = fixture.Settings;
        settings.Playback.ReportProgressToServer = false;
        settings.Playback.AutoFullscreenOnPlayback = false;
        settings.Mpv.Backend = MpvBackendKind.BuiltInLibMpv;
        settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        settings.Danmaku.Enabled = false;
        var backend = new BitrateProbeBackend();
        var shaders = new ShaderGroupResolver(settings.Shaders);
        var service = new PlaybackService(fixture.Session, settings, () => backend, new PlaybackPlanner(settings, shaders));
        using var client = new DandanPlayClient(settings, CreateProbePaths("player-bitrate").Root, new RejectNetwork());
        var vm = new PlayerViewModel(service, fixture.SettingsService, fixture.Session, fixture.Images, shaders,
            new UiDispatcher(_root.DispatcherQueue), client);
        vm.Connect();
        var page = new PlayerPage();
        var originalTop = _window!.TopMost;
        var button = Get<Button>(page, "BitrateButton");
        var subtitles = Get<Button>(page, "SubtitleButton");
        var menu = Get<MenuFlyout>(page, "BitrateMenu");
        var right = Get<StackPanel>(page, "TransportRight");
        var root = Get<Grid>(page, "Root");
        var trace = new List<object>();
        var notices = new List<string>();
        vm.Noticed += (message, _) => notices.Add(message);
        var stage = "initial";
        var completed = false;
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reject = true;
        var forbidden = false;
        string? playbackError = null;
        var probes = 0;
        var stops = 0;
        var opens = 0;
        var unexpected = 0;
        var menuOpened = 0;
        var menuClosed = 0;
        menu.Opened += OnMenuOpened;
        menu.Closed += OnMenuClosed;
        fixture.Transport.Reply = (request, token) =>
        {
            token.ThrowIfCancellationRequested();
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path.EndsWith("/PlaybackInfo", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref probes) == 1) return pending.Task.WaitAsync(token);
                if (forbidden) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
                return Task.FromResult(playbackError switch
                {
                    null => Info(),
                    "unsupported" => Info(false),
                    _ => Json(new { ErrorCode = playbackError })
                });
            }
            if (request.Method == HttpMethod.Delete && path.EndsWith("/ActiveEncodings", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref stops);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            if (request.Method != HttpMethod.Get)
            {
                Interlocked.Increment(ref unexpected);
                throw new InvalidOperationException("码率探针拒绝其他写请求");
            }
            if (!path.EndsWith("/master.m3u8", StringComparison.Ordinal)) return Task.FromResult(FakeTransport.Standard(request));
            Interlocked.Increment(ref opens);
            return Task.FromResult(reject ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXTINF:6,\npart.ts\n#EXT-X-ENDLIST\n")
                });
        };
        var original = vm.PlayAsync(Film("sample", true));
        try
        {
            await UntilAsync(() => vm.PlayingItemId == "sample" && probes == 1);
            Publish(125.5);
            await UntilAsync(() => !vm.CoverUp);
            page.Attach(vm, new ShellPage(), _window!);
            _root.Children.Add(page);
            if (!DualScreenProbe.IsSecondary) _window.TopMost = true;
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAtClientSizeAsync(page, 960, 620);
            Require(button.Visibility == Visibility.Collapsed && !vm.Bitrates.Visible, "尚未确认能力时显示了码率按钮");
            var before = right.ActualWidth;
            pending.SetResult(Info());
            await UntilAsync(() => button.Visibility == Visibility.Visible && button.ActualWidth > 0);
            await LayoutAsync(page);
            stage = "layout";
            Require(!string.IsNullOrWhiteSpace(new ButtonAutomationPeer(button).GetName()), "缺少码率读屏名称");
            var addedWidth = button.ActualWidth + right.Spacing;
            Require(Math.Abs(right.ActualWidth - before - addedWidth) <= 1, "未确认能力时为码率预留了空格");
            foreach (var width in new[] { 300, 360, 520, 680, 960 })
            {
                root.Width = width;
                await LayoutAsync(page);
                var left = button.TransformToVisual(root).TransformPoint(default).X;
                var sub = subtitles.TransformToVisual(root).TransformPoint(default).X;
                var end = right.TransformToVisual(root).TransformPoint(default).X + right.ActualWidth;
                trace.Add(new { stage, width, left, sub, end });
                Require(button.Visibility == Visibility.Visible && left >= 0 && end <= width + 1
                    && Math.Abs(sub - left - addedWidth) <= 1, $"{width} DIP 码率未紧邻字幕左侧或控制条越界");
            }
            root.Width = double.NaN;
            await LayoutAsync(page);
            stage = "permission";
            var scope = fixture.Session.Capture();
            await OpenAsync("Bitrate_720_4000000", "BitrateOriginal");
            var previous = vm.Bitrates.Rows.Single(row => row.Quality?.Bitrate == 4_000_000);
            Grant(false);
            await UntilAsync(() => !menu.IsOpen && button.Visibility == Visibility.Collapsed);
            await LayoutAsync(page);
            vm.Bitrates.Select(previous);
            Require(!vm.Bitrates.Visible && Math.Abs(right.ActualWidth - before) <= 1
                && backend.Starts.Count == 1 && opens == 0, "撤权后菜单仍可选或留有空位");
            Grant(true);
            await UntilAsync(() => button.Visibility == Visibility.Visible && vm.Bitrates.Visible);
            vm.Bitrates.Select(previous);
            await SettleAsync();
            Require(opens == 0 && backend.Starts.Count == 1, "恢复权限后旧选项仍能切流");

            void Grant(bool allowed)
            {
                fixture.Session.ConfirmCollectionPermission(scope, scope.CanManageCollections, scope.PermissionRevision, transcodeVideo: allowed);
                fixture.Session.NotifyPermissionsChanged(scope);
                trace.Add(new { stage, allowed });
            }

            stage = "failure";
            await SelectAsync("Bitrate_720_4000000", "BitrateOriginal", "direct");
            await UntilAsync(() => opens == 1 && stops == 1 && !vm.CoverUp && notices.Count > 0);
            Require(backend.Starts.Count == 1 && service.IsPlaying && vm.Bitrates.Visible, "转码准备失败后未保留原播放");
            stage = "reopen";
            var beforeReopen = probes;
            await SelectAsync("BitrateOriginal", "BitrateOriginal");
            Require(probes == beforeReopen && backend.Starts.Count == 1 && service.IsPlaying && vm.Bitrates.Visible,
                "换流失败后重开菜单选择当前原画触发了额外请求或中断播放");
            stage = "forbidden";
            forbidden = true;
            await SelectAsync("Bitrate_720_4000000", "BitrateOriginal");
            await UntilAsync(() => !vm.CoverUp && !vm.Bitrates.Visible && button.Visibility == Visibility.Collapsed);
            Require(service.IsPlaying && backend.Starts.Count == 1 && opens == 1 && stops == 1, "转码被拒后未保留播放或未隐藏入口");
            forbidden = false;
            Grant(false);
            Grant(true);
            await UntilAsync(() => vm.Bitrates.Visible && button.Visibility == Visibility.Visible);
            stage = "rate-limited";
            playbackError = "RateLimitExceeded";
            var previousNotices = notices.Count;
            await SelectAsync("Bitrate_720_4000000", "BitrateOriginal");
            await UntilAsync(() => !vm.CoverUp && notices.Count > previousNotices);
            Require(service.IsPlaying && vm.Bitrates.Visible && button.Visibility == Visibility.Visible
                && backend.Starts.Count == 1 && opens == 1 && stops == 1, "限流后未保留播放和重试入口");
            foreach (var error in new[] { "unsupported", "NotAllowed", "NoCompatibleStream" })
            {
                stage = error + "-after-open";
                playbackError = error;
                await SelectAsync("Bitrate_720_4000000", "BitrateOriginal");
                await UntilAsync(() => !vm.CoverUp && !vm.Bitrates.Visible && button.Visibility == Visibility.Collapsed);
                Require(service.IsPlaying && backend.Starts.Count == 1 && opens == 1 && stops == 1,
                    "当前版本在切流时确认不支持，仍发送了转码请求或未隐藏入口");
                playbackError = null;
                Grant(false);
                Grant(true);
                await UntilAsync(() => vm.Bitrates.Visible && button.Visibility == Visibility.Visible);
            }
            reject = false;
            stage = "switch";
            await SelectAsync("Bitrate_720_4000000", "BitrateOriginal");
            await ReadyAsync(2, 150.25);
            var transcoded = backend.Starts.Last().Request;
            Require(transcoded.Transcode?.Stream.Quality.Bitrate == 4_000_000 && transcoded.StartPaused
                && transcoded.StartSeconds == 125.5 && opens == 2, "换档没有保留时刻、暂停或所选码率");
            stage = "restore";
            await SelectAsync("BitrateOriginal", "Bitrate_720_4000000", "selected");
            await ReadyAsync(3, 152);
            await UntilAsync(() => stops == 2);
            var restored = backend.Starts.Last().Request;
            Require(restored.Transcode is null && restored.StartPaused && restored.StartSeconds == 150.25,
                "切回原画未保留时刻和暂停状态");
            stage = "unsupported";
            var stale = await OpenAsync("Bitrate_720_4000000", "BitrateOriginal");
            var requested = probes;
            _ = vm.PlayReplacingAsync(Film("unsupported", false));
            await UntilAsync(() => vm.PlayingItemId == "unsupported" && backend.Starts.Count == 4 && !menu.IsOpen);
            Publish(25);
            await UntilAsync(() => !vm.CoverUp && button.Visibility == Visibility.Collapsed);
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAsync(page);
            if (stale.IsLoaded) new MenuFlyoutItemAutomationPeer(stale).Invoke();
            await SaveProbeScreenAsync("player-bitrate-hidden-screen.png");
            Require(!vm.Bitrates.Visible && Math.Abs(right.ActualWidth - before) <= 1 && probes == requested
                && backend.Starts.Count == 4 && unexpected == 0, "不支持转码时旧菜单仍有效、留空位或发出请求");
            stage = "standalone";
            page.Detach();
            settings.Mpv.Pipeline = VideoPipelineKind.Standalone;
            backend.Standalone = true;
            _ = vm.PlayReplacingAsync(Film("standalone", true));
            await ReadyAsync(5, 58);
            var native = backend.Starts.Last().Handle;
            await UntilAsync(() => native.Commands.Contains("script-message|momoka-bitrate-available|yes"));
            native.Receive(VideoWindowContract.Bitrates, "open");
            const string prefix = "script-message|open-menu|";
            await UntilAsync(() => native.Commands.Any(command => command.StartsWith(prefix, StringComparison.Ordinal)));
            using var json = JsonDocument.Parse(native.Commands.Last(command => command.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..]);
            Require(json.RootElement.GetProperty("type").GetString() == "bitrates", "独占播放器返回了错误菜单");
            var rows = json.RootElement.GetProperty("items").EnumerateArray().ToArray();
            var value = rows.Single(row => row.GetProperty("title").GetString() == "720p · 4 Mbps").GetProperty("value").GetString()!.Split(' ')[^1];
            native.Receive(VideoWindowContract.BitrateIndex, value);
            await ReadyAsync(6, 60);
            var active = backend.Starts.Last();
            active.Handle.Receive(VideoWindowContract.BitrateIndex, value);
            await SettleAsync();
            Require(active.Request.Transcode?.Stream.Quality.Bitrate == 4_000_000 && active.Request.StartSeconds == 58
                && opens == 3 && backend.Starts.Count == 6, "独占码率选择未生效或旧菜单重复切换");
            completed = true;
        }
        finally
        {
            menu.Opened -= OnMenuOpened;
            menu.Closed -= OnMenuClosed;
            menu.Hide();
            _window.TopMost = originalTop;
            page.Detach();
            _root.Children.Remove(page);
            page.Shutdown();
            await service.StopAsync();
            await original;
            await vm.ShutdownAsync();
            await WritePerformanceEvidenceAsync("player-bitrate.json", new
            {
                completed,
                stage,
                trace,
                menuOpened,
                menuClosed,
                probes,
                opens,
                stops,
                unexpected,
                starts = backend.Starts.Count,
                notices,
                input = "WinUI Button and RadioMenuFlyoutItem automation peers, uosc host messages, .invalid HTTP and simulated handles"
            });
        }
        Require(stops == 3 && unexpected == 0, "退出未收回转码会话或发生非预期写入");

        void OnMenuOpened(object? sender, object args) => menuOpened++;
        void OnMenuClosed(object? sender, object args) => menuClosed++;

        static HttpResponseMessage Info(bool supported = true) => Json(new
        {
            PlaySessionId = Guid.NewGuid().ToString("N"),
            MediaSources = new[] { new { Id = "source", SupportsTranscoding = supported } }
        });

        static EmbyItem Film(string id, bool available) => new()
        {
            Name = "星夜列车",
            Id = id,
            Type = EmbyItemType.Movie,
            RunTimeTicks = TimeSpan.FromMinutes(45).Ticks,
            MediaSources = [new() { Id = "source", Container = "mkv", Bitrate = 8_000_000, SupportsTranscoding = available,
                MediaStreams = [new() { Type = "Video", Index = 0, Width = 1920, Height = 1080, Codec = "hevc" },
                    new() { Type = "Audio", Index = 1, Codec = "aac" }] }]
        };

        void Publish(double position) => backend.Starts.Last().Handle.Publish(new PlayerStatus
        {
            Loaded = true,
            PictureStarted = true,
            Duration = 2700,
            Position = position,
            Paused = true,
            Volume = 65,
            VolumeKnown = true
        });

        async Task ReadyAsync(int count, double position)
        {
            await UntilAsync(() => backend.Starts.Count == count && service.Generation == count && vm.Bitrates.Visible);
            Publish(position);
            await UntilAsync(() => !vm.CoverUp && !menu.IsOpen);
            await SettleAsync();
        }

        async Task<RadioMenuFlyoutItem> OpenAsync(string target, string selected)
        {
            await UntilAsync(() => !menu.IsOpen && menuClosed == menuOpened && OpenMenuPopups().Length == 0);
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAsync(page);
            Require(button.Focus(FocusState.Keyboard), "码率按钮无法取得焦点");
            var next = menuOpened + 1;
            new ButtonAutomationPeer(button).Invoke();
            await UntilAsync(() => menuOpened == next && menu.IsOpen && menu.Items.OfType<RadioMenuFlyoutItem>()
                .Any(row => row.Name == target && row.IsLoaded && row.IsEnabled));
            var rows = menu.Items.OfType<RadioMenuFlyoutItem>().ToArray();
            Require(rows[0].Text == UiText.Translate("原画直放") && rows.Single(row => row.IsChecked).Name == selected,
                "原画位置或当前档位勾选错误");
            trace.Add(new { stage, selected, target, labels = rows.Select(row => row.Text).ToArray() });
            return rows.Single(row => row.Name == target);
        }

        async Task SelectAsync(string target, string selected, string? shot = null)
        {
            var row = await OpenAsync(target, selected);
            if (shot is not null)
            {
                await LayoutAsync(row);
                DependencyObject? parent = row;
                while (parent is not null and not MenuFlyoutPresenter) parent = VisualTreeHelper.GetParent(parent);
                var presenter = parent as MenuFlyoutPresenter ?? throw new InvalidOperationException("未找到码率菜单");
                await SaveSettledFrameAsync(presenter, $"player-bitrate-{shot}-render.png");
                if (!DualScreenProbe.IsSecondary) await SaveProbeScreenAsync($"player-bitrate-{shot}-screen.png", PopupContaining(row));
                Require(menu.IsOpen && row.IsLoaded && row.IsEnabled, "码率菜单尚未完成交接");
            }
            new MenuFlyoutItemAutomationPeer(row).Invoke();
            await UntilAsync(() => !menu.IsOpen);
            // IsOpen 先于弹层退场变为 false。等本次 Closed 和旧行卸载后才能再次操作按钮。
            var closing = menuClosed != menuOpened;
            var loaded = row.IsLoaded;
            await UntilAsync(() => menuClosed == menuOpened && !row.IsLoaded && OpenMenuPopups().Length == 0);
            await WaitForDiagnosticsFrameAsync();
            trace.Add(new { stage, closing, loaded, menuClosed });
        }
    }

    private sealed class BitrateProbeBackend : IPlaybackBackend
    {
        public ConcurrentQueue<(PlaybackRequest Request, PlayerDisplayHandle Handle)> Starts { get; } = new();
        public bool Standalone { get; set; }
        public string DisplayName => "离线码率测试";
        public string? Validate() => null;
        public Task<IPlaybackHandle> StartAsync(PlaybackRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Require(request.MediaUrl.Host == "a.invalid" && !request.AudioOnly, "只接受匿名视频");
            var handle = new PlayerDisplayHandle { PictureInHostWindow = !Standalone, SimulatedExit = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            Starts.Enqueue((request, handle));
            return Task.FromResult<IPlaybackHandle>(handle);
        }
    }
}
