using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private sealed class DanmakuProbeHandle : IPlaybackHandle
    {
        public bool HasControlChannel => false;
        public bool? PictureInHostWindow => true;
        public bool IsPaused => false;
        public event Action<bool>? PauseChanged { add { } remove { } }
        public Task<double?> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult<double?>(100);
        public Task<PlaybackExit> WaitForExitAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("禁止播放");
        public Task StopAsync() => Task.CompletedTask;
        public Task ShowMessageAsync(string text) => Task.CompletedTask;
        public Task SetPropertyAsync(string name, object? value, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<MpvTrack>> GetTracksAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<MpvTrack>>([]);
        public Task<double?> GetNumberAsync(string name, CancellationToken cancellationToken) => Task.FromResult<double?>(null);
        public Task<string?> GetTextAsync(string name, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private async Task DanmakuNoticeAsync()
    {
        using var playerTitle = UsePlayerProbeTitleBar();
        using var fixture = CreateFixture();
        var settings = fixture.Settings;
        settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        settings.Mpv.Backend = MpvBackendKind.BuiltInLibMpv;
        settings.Danmaku.Enabled = settings.Danmaku.Show = true;
        settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
        settings.Danmaku.DanmuApiBaseUrl = "https://danmu.invalid";
        using var transport = new FakeTransport
        {
            Reply = (_, _) => Task.FromResult(Json(new
            {
                success = true,
                errorCode = 0,
                isMatched = false,
                matches = Array.Empty<object>(),
                animes = Array.Empty<object>()
            }))
        };
        using var client = new DandanPlayClient(settings, CreateProbePaths("danmaku-notice").Root, transport);
        var shaders = new ShaderGroupResolver(settings.Shaders);
        var playback = new PlaybackService(fixture.Session, settings, () => throw new InvalidOperationException("禁止实际播放"),
            new PlaybackPlanner(settings, shaders), allowPlayback: false);
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images, shaders, fixture.Dispatcher, client);
        Field(playback, "_current", new DanmakuProbeHandle());
        vm.Connect();
        var shell = new ShellPage();
        var page = Get<PlayerPage>(shell, "Player");
        var toast = Get<InfoBar>(shell, "Toast");
        var originalTheme = ThemeHost.Current;
        var transparency = ThemeHost.TransparencyEnabled;
        page.Attach(vm, shell, _window!);
        vm.DanmakuMatchFailed += shell.NotifyDanmakuMatchFailed;
        _root.Children.Add(shell);
        try
        {
            shell.ShowPlayer(true);
            var image = new BitmapImage();
            using (var stream = new MemoryStream(await FixtureImageAsync(640, 360)).AsRandomAccessStream()) await image.SetSourceAsync(stream);
            Get<Grid>(page, "VideoHost").Background = new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill };
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAtClientSizeAsync(shell, 1100, 640);
            var movie = new EmbyItem { Type = EmbyItemType.Movie, Name = "测试作品" };
            vm.ResetDanmaku(movie);
            await vm.AutoMatchDanmakuAsync(movie);
            await LayoutAsync(shell);
            Require(transport.Requests.Count > 0 && shell.NoticeShown && toast.Severity == InfoBarSeverity.Warning
                && toast.Message.Contains("没有找到匹配", StringComparison.Ordinal), $"弹幕未匹配提示未出现：{vm.DanmakuStatus} / {toast.Message}");
            var backdrop = Descendants(toast).OfType<Border>().Single(b => b.Name == "ContentRoot");
            var close = Descendants(toast).OfType<Button>().Single(b => b.Name == "CloseButton");
            // 焦点停留可暂停倒计时，避免多主题实屏取证把六秒提示耗尽。
            Require(close.Focus(FocusState.Programmatic), "关闭按钮无法取得焦点");
            foreach (var theme in UiThemes.All)
            {
                ThemeHost.Apply(theme);
                await CheckSurfaceAsync(theme.Id == UiThemes.DefaultId ? "dark" : null);
            }
            ThemeHost.Apply(new UiSettings { Theme = UiThemes.DefaultId, AppearanceMode = UiThemes.ModeLight, TransparencyEffects = true });
            await CheckSurfaceAsync("light");
            ThemeHost.Apply(originalTheme, transparencyEnabled: false);
            Require(toast.Background is AcrylicBrush { AlwaysUseFallback: true }, "关闭透明效果时未切换到回退色");
            ThemeHost.Apply(originalTheme, transparency);

            async Task CheckSurfaceAsync(string? shot)
            {
                await LayoutAsync(shell);
                var theme = ThemeHost.Current;
                Require(shell.NoticeShown && toast.Background is AcrylicBrush && backdrop.Background is SolidColorBrush { Color.A: 0 }
                    && toast.ActualTheme == (theme.IsDark ? ElementTheme.Dark : ElementTheme.Light),
                    $"{theme.Id} 匹配提示材质错误：{toast.ActualTheme} / {toast.Background?.GetType().Name} / {(backdrop.Background as SolidColorBrush)?.Color}");
                if (shot is not null) await SaveProbeScreenAsync($"player-danmaku-miss-{shot}-screen.png");
            }
            _window!.Fullscreen = true;
            Field(page, "_onStage", true);
            await LayoutAsync(shell);
            var keys = (Momoka.Shell.Windowing.IWin32KeySink)page;
            const int escape = (int)Windows.System.VirtualKey.Escape;
            Require(shell.NoticeShown && keys.Handle(escape, extended: false) && !shell.NoticeShown, "Esc 未优先关闭提示");
            keys.Handle(escape, extended: false, released: true);
            await UntilAsync(() => !toast.IsOpen);
            Require(_window.Fullscreen && page.Visibility == Visibility.Visible, "首次 Esc 同时退出了全屏或播放");
            keys.Handle(escape, extended: false);
            keys.Handle(escape, extended: false, released: true);
            await UntilAsync(() => !_window.Fullscreen && !Get<bool>(page, "_changingWindow"));
            shell.Notify("普通警告", InfoBarSeverity.Warning);
            await LayoutAsync(shell);
            Require(shell.NoticeShown && toast.Background is SolidColorBrush { Color.A: > 0 }, "普通警告沿用了弹幕提示材质");
            Invoke(close);
            await UntilAsync(() => !toast.IsOpen);

            vm.ResetDanmaku(null);
            _root.Children.Remove(shell);
            using var moviePilot = new MoviePilotClient(new RejectNetwork());
            var preferences = CreateMotionSettingsPage(fixture, moviePilot, CreateProbePaths("danmaku-notice-settings"));
            using (MountProbePage(preferences, restoreWindow: true))
            {
                BeginSettingsFixtureVisit(preferences);
                await preferences.ViewModel.ReloadAsync();
                preferences.SelectedCategory = "弹幕";
                await LayoutAtClientSizeAsync(preferences, 1100, 800);
                await WaitForSettingsSettledAsync(preferences);
                await ToggleMatchNoticeAsync(preferences, fixture, false);
                await SaveProbeScreenAsync("settings-danmaku-match-notice-off-screen.png");
            }
            _root.Children.Add(shell);
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAtClientSizeAsync(shell, 1100, 640);
            var before = transport.Requests.Count;
            var next = new EmbyItem { Type = EmbyItemType.Movie, Name = "另一部测试作品" };
            Field(vm, "_nowPlaying", next);
            vm.ResetDanmaku(next);
            await UntilAsync(() => transport.Requests.Count > before && vm.DanmakuStatus.Contains("没有找到", StringComparison.Ordinal));
            await LayoutAsync(shell);
            Require(!shell.NoticeShown && !toast.IsOpen, "关闭匹配失败提示后仍然弹出通知");
            InvokeButton(Get<Button>(page, "DanmakuButton"));
            await UntilAsync(() => Get<Flyout?>(page, "_danmakuFlyout") is { IsOpen: true, Content: DanmakuPanel { IsLoaded: true } });
            var flyout = Get<Flyout>(page, "_danmakuFlyout");
            var panel = (DanmakuPanel)flyout.Content;
            Get<SelectorBar>(panel, "PanelTabs").SelectedItem = Get<SelectorBarItem>(panel, "MatchTab");
            await LayoutAsync(panel);
            Require(Get<Border>(panel, "StatusStrip").Child is TextBlock { ActualHeight: > 0 } reason
                && reason.Text == vm.DanmakuStatus && Get<StackPanel>(panel, "Matching").ActualHeight > 0,
                "关闭匹配失败提示后面板未显示失败原因或手动搜索入口");
            await SaveProbeScreenAsync("player-danmaku-match-notice-off-screen.png", PopupContaining(panel));
            flyout.Hide();
            await UntilAsync(() => !flyout.IsOpen);
        }
        finally
        {
            ThemeHost.Apply(originalTheme, transparency);
            _window!.Fullscreen = false;
            vm.DanmakuMatchFailed -= shell.NotifyDanmakuMatchFailed;
            Field(playback, "_current", null);
            Field(page, "_onStage", false);
            page.Detach();
            page.Shutdown();
            _root.Children.Remove(shell);
            await vm.ShutdownAsync();
        }
    }
}
