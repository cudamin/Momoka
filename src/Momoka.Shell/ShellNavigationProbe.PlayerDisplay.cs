using Microsoft.Extensions.DependencyInjection;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.Foundation;
using Windows.System;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 仅输入、身份与设置目录是匿名边界；开关经过真实 MenuFlyout 控件、宿主动作、保存和页面绑定。
    private Task PlayerDisplayAsync() => PlayerDisplayAsync(inspect: false);

    private async Task PlayerDisplayAsync(bool inspect)
    {
        using var playerTitle = UsePlayerProbeTitleBar();
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var settings = fixture.Settings;
        settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        settings.Danmaku.Enabled = false;
        settings.Playback.ReportProgressToServer = false;
        var paths = fixture.Services.GetRequiredService<AppPaths>();
        using var client = new DandanPlayClient(settings, paths.Root, new RejectNetwork());
        var shaders = new ShaderGroupResolver(settings.Shaders);
        var playback = new PlaybackService(fixture.Session, settings, () => throw new InvalidOperationException("播放显示检查禁止真实播放"),
            new PlaybackPlanner(settings, shaders), allowPlayback: false);
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images, shaders, fixture.Dispatcher, client);
        var handle = new PlayerDisplayHandle();
        var request = new PlaybackRequest { MediaUrl = new Uri("file:///C:/offline/not-played.mp4"), Title = "匿名播放显示夹具" };
        var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var tracksType = typeof(PlaybackService).Assembly.GetType("Momoka.Playback.PlaybackTrackState")!;
        var tracks = Activator.CreateInstance(tracksType, flags, null, [new MediaSource(), request], null)!;
        var attemptType = typeof(PlaybackService).GetNestedType("PlayingAttempt", System.Reflection.BindingFlags.NonPublic)!;
        var attempt = Activator.CreateInstance(attemptType, flags, null, [handle, request, playback.Generation, tracks, fixture.Session.Capture()], null)!;
        Field(playback, "_current", handle);
        Field(playback, "_active", attempt);
        Call(playback, "Subscribe", attempt);
        var page = new PlayerPage();
        page.Attach(vm, new ShellPage(), _window!);
        _root.Children.Add(page);
        var menu = Get<MenuFlyout>(page, "PictureMenu");
        var file = Get<Border>(page, "SubtitleBox");
        var group = Get<Border>(page, "FileGroupBox");
        var title = Get<Border>(page, "TitleBox");
        var rate = Get<Border>(page, "NetworkSpeedBox");
        var layer = Get<Grid>(page, "NetworkSpeedLayer");
        var text = Get<TextBlock>(page, "NetworkSpeedText");
        var chrome = Get<ChromeReveal>(page, "_chrome");
        var trace = new List<string> { inspect
            ? "input=real keyboard; anonymous status events; no media load"
            : "input=MenuFlyoutItemAutomationPeer.Invoke; anonymous status events; no native input or media load" };
        var completed = false;
        try
        {
            var image = new BitmapImage();
            using (var stream = new MemoryStream(await FixtureImageAsync(640, 360)).AsRandomAccessStream()) await image.SetSourceAsync(stream);
            Get<Grid>(page, "VideoHost").Background = new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill };
            vm.CurrentItem = new EmbyItem
            {
                Id = "display-movie",
                Name = "匿名影片",
                Type = EmbyItemType.Movie,
                MediaSources = [new MediaSource { Path = "C:/offline/Anonymous.Movie.2160p.HEVC-OfflineStudio.mkv" }]
            };
            vm.Title = "匿名影片";
            vm.Subtitle = "8.4 GB · 2160p · HEVC · AAC";
            handle.Publish(new PlayerStatus
            {
                Loaded = true,
                PictureStarted = true,
                Duration = 1500,
                Position = 120,
                NetworkSource = true,
                NetworkBytesPerSecond = 12300000
            });
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAtClientSizeAsync(page, 1100, 640);
            Require(settings.Playback.ShowFileInfo && settings.Playback.ShowNetworkSpeed, "两项显示默认值没有开启");
            await CheckAsync("both-enabled", true, true);
            CheckLayout(movie: true);
            await SaveProbeScreenAsync("player-display-enabled-screen.png");
            if (inspect)
            {
                await InspectShortcutsAsync();
                completed = true;
                return;
            }

            await CheckAutoPlayMenuAsync();

            // 四种组合都由真实菜单行到达；每步重新开菜单核对勾，再严格重读本次匿名设置。
            await ToggleAsync(PlayerMenuCatalog.FileInfoAction, expected: false);
            await CheckAsync("file-hidden", false, true);
            await SaveProbeScreenAsync("player-display-file-hidden-screen.png");
            await ToggleAsync(PlayerMenuCatalog.NetworkSpeedAction, expected: false);
            await CheckAsync("both-hidden", false, false);
            await SaveProbeScreenAsync("player-display-both-hidden-screen.png");
            await ToggleAsync(PlayerMenuCatalog.FileInfoAction, expected: true);
            await CheckAsync("speed-hidden", true, false);
            await ToggleAsync(PlayerMenuCatalog.NetworkSpeedAction, expected: true);
            await CheckAsync("both-restored", true, true);
            await CheckShortcutRoutesAsync();

            foreach (var (bytes, network, expected) in new (double?, bool, string?)[]
                { (0, true, "↓ 0 B/s"), (null, true, null), (12300000, false, null), (12300000, true, "↓ 12.3 MB/s") })
            {
                handle.Publish(handle.Status with { NetworkBytesPerSecond = bytes, NetworkSource = network });
                await LayoutAsync(page);
                Require(vm.NetworkSpeedText == expected && (rate.Visibility == Visibility.Visible) == (expected is not null),
                    $"网速字段处理错误 bytes={bytes} network={network} text={text.Text}");
                trace.Add($"reading bytes={bytes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown"} network={network} text={vm.NetworkSpeedText ?? "hidden"}");
            }

            await CheckTextOnlyLayoutAsync();
            var groupedMovie = vm.CurrentItem;
            vm.CurrentItem = new EmbyItem { Id = "display-no-group", Type = EmbyItemType.Movie };
            await LayoutAsync(page);
            Require(group.Visibility == Visibility.Collapsed && file.Visibility == Visibility.Visible, "无组名电影仍留下独立空块");
            vm.CurrentItem = groupedMovie;
            await LayoutAsync(page);
            Require(group.Visibility == Visibility.Visible && vm.FileGroup == "OfflineStudio", "电影换回后没有恢复当前组名");
            vm.Title = "匿名影片长标题用于验证窄窗里片名与组名分别省略且不撞到窗口按钮";
            await LayoutAtClientSizeAsync(page, 620, 540);
            CheckLayout(movie: true);
            var width = rate.Width;
            rate.Width = 3200;
            await LayoutAsync(page);
            Require(!Fits(), "布局探针没有拒绝故意越界的网速字段");
            rate.Width = width;
            await LayoutAsync(page);
            CheckLayout(movie: true);
            await SaveProbeScreenAsync("player-display-movie-narrow-screen.png");
            _window!.Fullscreen = true;
            page.ApplyChromeScale();
            await LayoutAsync(page);
            CheckLayout(movie: true);
            await SaveProbeScreenAsync("player-display-fullscreen-screen.png");
            _window.Fullscreen = false;
            page.ApplyChromeScale();
            await LayoutAtClientSizeAsync(page, 620, 540);
            vm.CurrentItem = new EmbyItem { Id = "display-episode", Type = EmbyItemType.Episode };
            vm.Title = "匿名剧集 S01E01 第一集";
            await LayoutAsync(page);
            CheckLayout(movie: false);
            _window!.Fullscreen = true;
            page.ApplyChromeScale();
            await LayoutAsync(page);
            CheckLayout(movie: false);
            _window.Fullscreen = false;
            page.ApplyChromeScale();
            await LayoutAtClientSizeAsync(page, 1100, 640);

            // 停掉探针取景保持，给正式显隐模型一个无指针状态。缓冲只显示独立网速层。
            Call(page, "Hold", false, Enum.Parse(Get<object>(page, "_holds").GetType(), "Shot"), null);
            Get<DispatcherTimer>(page, "_ticker").Stop();
            chrome.WindowFocused = false;
            chrome.Reset(Environment.TickCount64);
            handle.Publish(handle.Status with { Buffering = true });
            Call(page, "Render");
            await LayoutAsync(page);
            Require(!chrome.State.Title && layer.Visibility == Visibility.Visible && layer.Opacity == 1
                && Get<Grid>(page, "TitleStrip").Opacity == 0 && !layer.IsHitTestVisible, "缓冲时没有独立显示网速，或唤起了标题条");
            trace.Add($"buffering networkLayer={layer.Visibility}/{layer.Opacity} title={chrome.State.Title} hit={layer.IsHitTestVisible}");
            await SaveProbeScreenAsync("player-display-buffering-screen.png");
            var menuHold = Enum.Parse(Get<object>(page, "_holds").GetType(), "Menu");
            Call(page, "Hold", true, menuHold, null);
            Call(page, "Render");
            await LayoutAsync(page);
            Require(layer.Opacity == 0, "缓冲中的网速未随普通播放菜单立即隐藏");
            Call(page, "Hold", false, menuHold, null);
            chrome.Reset(Environment.TickCount64);
            Call(page, "Render");
            await LayoutAsync(page);
            Require(layer.Opacity == 1, "关闭普通播放菜单后缓冲网速未恢复");
            trace.Add("buffering ordinary-menu hidden=0 restored=1");
            handle.Publish(handle.Status with { Buffering = false });
            Call(page, "Render");
            await LayoutAsync(page);
            Require(layer.Opacity == 0, "缓冲结束后网速没有回归标题淡出状态");
            Require(fixture.Actions.Plays == 0 && handle.Commands.All(command => command.StartsWith(
                "script-message|" + VideoWindowContract.PlayerDisplay + "|", StringComparison.Ordinal)), "播放显示开关误发播放或其他 mpv 命令");
            completed = true;
        }
        catch (Exception error)
        {
            trace.Add("failure=" + error);
            throw;
        }
        finally
        {
            trace.Add($"completed={completed} plays={fixture.Actions.Plays} commands={handle.Commands.Count}");
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "player-display.txt"), trace);
            menu.Hide();
            _window!.Fullscreen = false;
            Field(playback, "_active", null);
            Field(playback, "_current", null);
            page.Detach();
            page.Shutdown();
            _root.Children.Remove(page);
            await vm.ShutdownAsync();
        }

        async Task CheckShortcutRoutesAsync()
        {
            // 自动回归只越过操作系统按键边界，执行器与独占宿主事件均使用生产路径。
            var previousPicture = handle.PictureInHostWindow;
            var previousPreparation = Get<bool?>(vm, "_preparingPictureInHost");
            try
            {
                Field(vm, "_preparingPictureInHost", null);
                foreach (var native in new[] { false, true })
                {
                    handle.PictureInHostWindow = !native;
                    Require(vm.HeadlessPlayback == native, "匿名句柄未控制集成与独占路由");
                    foreach (var (action, key, showFile, showSpeed) in new[]
                    {
                        (PlayerMenuCatalog.NetworkSpeedAction, VirtualKey.N, true, false),
                        (PlayerMenuCatalog.FileInfoAction, VirtualKey.F, false, false),
                        (PlayerMenuCatalog.NetworkSpeedAction, VirtualKey.N, false, true),
                        (PlayerMenuCatalog.FileInfoAction, VirtualKey.F, true, true)
                    })
                    {
                        var stroke = new KeyStroke(key.ToString(), true, false, false);
                        Require(ShortcutCatalog.Lookup(settings.Shortcuts.Bindings, stroke) == action, "默认显示快捷键派发错误");
                        if (native) handle.Receive(VideoWindowContract.Shortcut, action);
                        else Require(Call(page, "ExecuteShortcut", action, key, false, false) is true, "集成快捷键执行器未接手显示动作");
                        await UntilAsync(() => settings.Playback.ShowFileInfo == showFile && settings.Playback.ShowNetworkSpeed == showSpeed);
                        await Get<Task>(vm, "_pictureCommandTask");
                        await CheckAsync($"shortcut-{(native ? "host-message" : "executor")}-{action}", showFile, showSpeed);
                        await CheckSavedMenuAsync(action, action == PlayerMenuCatalog.FileInfoAction ? showFile : showSpeed, "shortcut");
                        if (native) Require(handle.Commands.Last() == $"script-message|{VideoWindowContract.PlayerDisplay}|{(showFile ? "yes" : "no")}|{(showSpeed ? "yes" : "no")}|yes",
                            "独占快捷键没有推送本次显示偏好");
                    }
                }
                Require(handle.Commands.Count == 4, "显示快捷键重复发送独占偏好，或集成模式误发原生命令");
                Require(Get<DispatcherTimer?>(vm, "_nativeShortcutLayoutTimer") is not { IsEnabled: true },
                    "显示路由检查意外启动真实窗口键盘布局轮询");
            }
            finally
            {
                handle.PictureInHostWindow = previousPicture;
                Field(vm, "_preparingPictureInHost", previousPreparation);
            }
            trace.Add("shortcut-route integrated=ExecuteShortcut native=IPlayerHostMessages; native-input=false native-window=false");
        }

        async Task InspectShortcutsAsync()
        {
            trace.Add("input=real keyboard expected=Ctrl+N,Ctrl+F,Ctrl+N,Ctrl+F; operating-system delivery observed by PreviewKeyDown");
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stage = 0;
            var busy = false;
            Task pendingStep = Task.CompletedTask;
            var close = new Button
            {
                Content = "请按 Ctrl+N → Ctrl+F → Ctrl+N → Ctrl+F",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = false
            };
            AutomationProperties.SetAutomationId(close, "InspectPlayerDisplayDone");
            close.Click += (_, _) => done.TrySetResult();
            void Observe(object sender, KeyRoutedEventArgs args)
            {
                if (busy || stage >= 4 || args.Key is not (VirtualKey.N or VirtualKey.F)
                    || !Interop.Native.CtrlHeld || Interop.Native.AltHeld || Interop.Native.ShiftHeld || args.KeyStatus.WasKeyDown) return;
                busy = true;
                pendingStep = CheckKeyAsync(args);
            }
            async Task CheckKeyAsync(KeyRoutedEventArgs args)
            {
                try
                {
                    var expectedKey = stage % 2 == 0 ? VirtualKey.N : VirtualKey.F;
                    Require(args.Handled && args.Key == expectedKey, "实际显示快捷键未被生产入口接手，或按键顺序错误");
                    var action = args.Key == VirtualKey.N ? PlayerMenuCatalog.NetworkSpeedAction : PlayerMenuCatalog.FileInfoAction;
                    var showFile = stage is 0 or 3;
                    var showSpeed = stage >= 2;
                    await UntilAsync(() => settings.Playback.ShowFileInfo == showFile && settings.Playback.ShowNetworkSpeed == showSpeed);
                    await CheckAsync($"keyboard-{stage + 1}", showFile, showSpeed);
                    await CheckSavedMenuAsync(action, action == PlayerMenuCatalog.FileInfoAction ? showFile : showSpeed, "keyboard");
                    await SaveProbeScreenAsync($"player-display-keyboard-{stage + 1}-screen.png");
                    trace.Add($"keyboard-step={++stage} key=Ctrl+{args.Key} handled={args.Handled}");
                    File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "player-display.txt"), trace);
                    if (stage == 4)
                    {
                        Require(fixture.Actions.Plays == 0 && handle.Commands.Count == 0, "实际显示快捷键误发播放或原生命令");
                        close.Content = "返回检查台";
                        close.IsEnabled = true;
                    }
                    page.Focus(FocusState.Programmatic);
                }
                catch (Exception error) { done.TrySetException(error); }
                finally { busy = false; }
            }
            KeyEventHandler witness = Observe;
            page.AddHandler(UIElement.PreviewKeyDownEvent, witness, true);
            _root.Children.Add(close);
            try
            {
                page.Focus(FocusState.Programmatic);
                await done.Task.WaitAsync(TimeSpan.FromMinutes(12));
            }
            finally
            {
                page.RemoveHandler(UIElement.PreviewKeyDownEvent, witness);
                // 超时只停止等待；已接收的按键仍持有页面和匿名设置，必须等它收尾再交给外层拆页。
                try { await pendingStep; }
                finally { _root.Children.Remove(close); }
            }
        }

        async Task CheckTextOnlyLayoutAsync()
        {
            var originalTitle = vm.Title;
            var originalSubtitle = vm.Subtitle;
            var fixedWidth = page.ActualWidth;
            var fixedHeight = page.ActualHeight;
            vm.Title = "短片";
            await LayoutAsync(page);
            var shortTitleWidth = title.ActualWidth;
            vm.Title = "匿名影片标题仅变长用于验证绑定完成后重新测量并扩展标题宽度";
            await LayoutAsync(page);
            var longTitleWidth = title.ActualWidth;
            Require(longTitleWidth > shortTitleWidth + 40, "固定窗口仅改长片名后仍按旧文字宽度省略");
            CheckLayout(movie: true);
            vm.Title = "短片";
            await LayoutAsync(page);
            Require(Math.Abs(title.ActualWidth - shortTitleWidth) <= 1, "固定窗口片名缩短后标题宽度未恢复");
            vm.Subtitle = "HEVC";
            await LayoutAsync(page);
            var shortFileWidth = file.ActualWidth;
            vm.Subtitle = "20.5 GB · 3840×2160 · HEVC Main 10 · Dolby TrueHD Atmos";
            await LayoutAsync(page);
            Require(file.ActualWidth > shortFileWidth + 40, "固定窗口仅改长文件信息后仍按旧文字宽度省略");
            CheckLayout(movie: true);
            Require(Math.Abs(page.ActualWidth - fixedWidth) <= 1 && Math.Abs(page.ActualHeight - fixedHeight) <= 1,
                "文字重排检查意外依赖窗口尺寸变化");
            trace.Add($"text-only title={shortTitleWidth:0.0}->{longTitleWidth:0.0}->{title.ActualWidth:0.0} file={shortFileWidth:0.0}->{file.ActualWidth:0.0} client={fixedWidth:0}x{fixedHeight:0}");
            vm.Title = originalTitle;
            vm.Subtitle = originalSubtitle;
            await LayoutAsync(page);
        }

        async Task CheckAutoPlayMenuAsync()
        {
            var originalItem = vm.CurrentItem;
            var originalPreference = settings.Playback.AutoPlayNextEpisode;
            try
            {
                foreach (var (type, visible, name) in new[]
                {
                    (EmbyItemType.Movie, false, "movie"),
                    (EmbyItemType.Episode, true, "episode"),
                    (EmbyItemType.Movie, false, "movie-return"),
                    (EmbyItemType.Episode, true, "episode-return")
                })
                {
                    vm.CurrentItem = new EmbyItem { Id = "autoplay-" + name, Type = type };
                    page.ShowChromeForShot(null, sampleMinimize: false);
                    menu.ShowAt(page, new FlyoutShowOptions { Position = new Point(80, 80) });
                    await UntilAsync(() => menu.IsOpen && menu.Items.Count > 0);
                    await LayoutAsync(page);
                    var rows = menu.Items.OfType<ToggleMenuFlyoutItem>()
                        .Where(row => row.Text == UiText.Translate("自动播放下一集")).ToArray();
                    Require(rows.Length == (visible ? 1 : 0), $"{name} 自动播放下一集显隐错误");
                    Require(settings.Playback.AutoPlayNextEpisode == originalPreference
                        && rows.All(row => row.IsChecked == originalPreference), $"{name} 重建菜单改变了连播偏好或勾选");
                    Require(menu.Items.Zip(menu.Items.Skip(1)).All(pair =>
                        pair.First is not MenuFlyoutSeparator || pair.Second is not MenuFlyoutSeparator),
                        $"{name} 隐藏连播后留下连续分隔线");
                    await SaveProbeScreenAsync($"player-autoplay-{name}-screen.png", PopupContaining(menu.Items[0]));
                    trace.Add($"autoplay item={type} visible={visible} preference={originalPreference}");
                    await CloseMenuAsync();
                }
            }
            finally
            {
                await CloseMenuAsync();
                vm.CurrentItem = originalItem;
            }
        }

        async Task<ToggleMenuFlyoutItem> OpenToggleAsync(string action)
        {
            await UntilAsync(() => !menu.IsOpen && OpenMenuPopups().Length == 0);
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAsync(page);
            menu.ShowAt(page, new FlyoutShowOptions { Position = new Point(80, 80) });
            await UntilAsync(() => menu.IsOpen && menu.Items.Count > 0);
            await LayoutAsync(page);
            var navigation = menu.Items.OfType<MenuFlyoutSubItem>().Single(group => group.Items.OfType<MenuFlyoutItem>()
                .Any(row => row.Tag is PlayerMenuNode { HostAction: PlayerMenuCatalog.NetworkSpeedAction }));
            await UntilAsync(() => navigation.IsLoaded);
            var expand = FrameworkElementAutomationPeer.CreatePeerForElement(navigation)?.GetPattern(PatternInterface.ExpandCollapse)
                as IExpandCollapseProvider ?? throw new InvalidOperationException("导航子菜单无法展开");
            navigation.Focus(FocusState.Programmatic);
            expand.Expand();
            var row = navigation.Items.OfType<ToggleMenuFlyoutItem>().Single(item => item.Tag is PlayerMenuNode node && node.HostAction == action);
            await UntilAsync(() => row.IsLoaded && row.ActualHeight > 0);
            Require(row.IsEnabled && row.Name == (action == PlayerMenuCatalog.NetworkSpeedAction ? "PlayerNetworkSpeedToggle" : "PlayerFileInfoToggle"),
                "显示开关没有真实可用的控件句柄");
            Require(row.KeyboardAcceleratorTextOverride == PlayerMenuCatalog.ShortcutTexts(settings.Shortcuts.Bindings).GetValueOrDefault(action),
                "显示开关菜单提示没有使用当前快捷键");
            return row;
        }

        async Task CloseMenuAsync()
        {
            menu.Hide();
            await UntilAsync(() => !menu.IsOpen && OpenMenuPopups().Length == 0);
            await LayoutAsync(page);
        }

        async Task ToggleAsync(string action, bool expected)
        {
            var row = await OpenToggleAsync(action);
            Require(row.IsChecked != expected, "开关前档位错误：" + action);
            new MenuFlyoutItemAutomationPeer(row).Invoke();
            await UntilAsync(() => row.IsChecked == expected);
            await CloseMenuAsync();
            await CheckSavedMenuAsync(action, expected, "invoke");
        }

        async Task CheckSavedMenuAsync(string action, bool expected, string input)
        {
            var row = await OpenToggleAsync(action);
            Require(row.IsChecked == expected, "重开菜单后勾选未保存：" + action);
            await CloseMenuAsync();
            Require(await fixture.SettingsService.FlushAsync(), "匿名设置保存失败");
            var saved = new SettingsStore(paths, PassthroughSecretProtector.Instance).LoadStrict();
            Require(saved.Playback.ShowFileInfo == settings.Playback.ShowFileInfo
                && saved.Playback.ShowNetworkSpeed == settings.Playback.ShowNetworkSpeed, "菜单选择没有写入匿名设置");
            trace.Add($"{input}={action} checked={expected} hint={row.KeyboardAcceleratorTextOverride} savedFile={saved.Playback.ShowFileInfo} savedSpeed={saved.Playback.ShowNetworkSpeed}");
        }

        async Task CheckAsync(string state, bool showFile, bool showSpeed)
        {
            await LayoutAsync(page);
            Require((file.Visibility == Visibility.Visible) == showFile && (rate.Visibility == Visibility.Visible) == showSpeed
                && (group.Visibility == Visibility.Visible) == (showFile && vm.IsMovieFileInfo && !string.IsNullOrEmpty(vm.FileGroup))
                && title.Visibility == Visibility.Visible && title.ActualWidth > 0 && vm.Title.Length > 0
                && (!showSpeed || text.Text == "↓ 12.3 MB/s"), "两项显示互相影响或片名消失：" + state);
            Require(!showSpeed || Fits(), "网速越出画面或未靠右：" + state);
            trace.Add($"state={state} file={file.Visibility} speed={rate.Visibility} title={vm.Title} readout={text.Text}");
        }

        bool Fits()
        {
            var bounds = Bounds(rate);
            return bounds.Left >= 0 && bounds.Right <= page.ActualWidth + 1
                && Math.Abs(page.ActualWidth - bounds.Right - rate.Margin.Right) <= 1
                && bounds.Bottom <= page.ActualHeight && !text.IsTextTrimmed;
        }

        void CheckLayout(bool movie)
        {
            var titleBounds = Bounds(title);
            var fileBounds = Bounds(file);
            var rateBounds = Bounds(rate);
            var buttons = Bounds(Get<StackPanel>(page, "WindowButtons"));
            Require(Fits() && fileBounds.Left >= 0 && fileBounds.Right <= page.ActualWidth + 1, "标题辅助信息越界");
            Require(fileBounds.Top >= titleBounds.Bottom && fileBounds.Right <= rateBounds.Left - 1,
                $"文件信息未留在标题下方并避让网速：title={titleBounds} file={fileBounds} rate={rateBounds}");
            var groupBounds = Bounds(group);
            Require(movie ? group.Visibility == Visibility.Visible && vm.FileGroup == "OfflineStudio"
                    && groupBounds.Left >= titleBounds.Right - 1 && groupBounds.Right <= buttons.Left + 1
                    && Math.Abs(groupBounds.Bottom - titleBounds.Bottom) <= 1
                : group.Visibility == Visibility.Collapsed, "电影组名没有独立放在片名后，或剧集留下了组名块");
            trace.Add($"layout movie={movie} fullscreen={_window!.Fullscreen} size={page.ActualWidth:0}x{page.ActualHeight:0} title={titleBounds} group={groupBounds}/{group.Visibility} file={fileBounds} rate={rateBounds}");
            // 网速容器无底色且文字垂直居中，核对实际可见文字而非透明内边距。
            var ink = Bounds(text);
            trace.Add($"speedInk={ink} buttons={buttons}");
            Require(ink.Top >= buttons.Bottom - 1, "网速文字未放在窗口按钮下方");
        }

        Rect Bounds(FrameworkElement element)
        {
            var origin = element.TransformToVisual(page).TransformPoint(new Point());
            return new(origin.X, origin.Y, element.ActualWidth, element.ActualHeight);
        }
    }

    private sealed class PlayerDisplayHandle : IPlaybackHandle, IPlayerControl, IPlayerHostMessages
    {
        public event Action<string, string>? HostMessageReceived;
        public void Receive(params string[] arguments)
        {
            if (VideoWindowContract.Parse(arguments) is { } message) HostMessageReceived?.Invoke(message.Key, message.Value);
        }
        public PlayerStatus Status { get; private set; } = new();
        public void Publish(PlayerStatus status) { Status = status; StatusChanged?.Invoke(status); }
        public List<string> Commands { get; } = [];
        public bool HasControlChannel => true;
        public bool? PictureInHostWindow { get; set; } = true;
        public bool IsPaused => Status.Paused;
        public event Action<PlayerStatus>? StatusChanged;
        public event Action<bool>? PauseChanged { add { } remove { } }
        public event Action<IReadOnlyList<MpvTrack>>? TracksChanged { add { } remove { } }
        public Task<double?> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult<double?>(Status.Position);
        public TaskCompletionSource<PlaybackExit>? SimulatedExit { get; init; }
        public Task<PlaybackExit> WaitForExitAsync(CancellationToken cancellationToken) =>
            SimulatedExit?.Task.WaitAsync(cancellationToken) ?? throw new InvalidOperationException("禁止播放");
        public Task StopAsync()
        {
            SimulatedExit?.TrySetResult(new(PlaybackEndReason.Stopped, Status.Position, 0, null));
            return Task.CompletedTask;
        }
        public Task ShowMessageAsync(string message) => Task.CompletedTask;
        public Task SetPropertyAsync(string name, object? value, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<MpvTrack>> GetTracksAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<MpvTrack>>([]);
        public Task<double?> GetNumberAsync(string name, CancellationToken cancellationToken) => Task.FromResult<double?>(null);
        public Task<string?> GetTextAsync(string name, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public Task<bool> CommandAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            Commands.Add(string.Join('|', arguments));
            return Task.FromResult(true);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
