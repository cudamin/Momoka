using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Shell.Windowing;
using Windows.System;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 真实 PlayerPage、菜单和 Click。键盘兜底只进入宿主的接收器，不给桌面发按键。
    private async Task PlayerVersionMenuAsync()
    {
        using var playerTitle = UsePlayerProbeTitleBar();
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var scope = fixture.Session.Capture();
        var settings = fixture.Settings;
        settings.Playback.ReportProgressToServer = false;
        settings.Playback.SkipSections = SkipSectionMode.Ask;
        settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        settings.Mpv.Backend = MpvBackendKind.BuiltInLibMpv;
        settings.Danmaku.Enabled = false;
        var paths = CreateProbePaths("player-version-menu");
        using var client = new DandanPlayClient(settings, paths.Root, new RejectNetwork());
        var backend = new VersionMenuProbeBackend();
        var shaders = new ShaderGroupResolver(settings.Shaders);
        var playback = new PlaybackService(fixture.Session, settings, () => backend,
            new PlaybackPlanner(settings, shaders), allowPlayback: false);
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images, shaders, fixture.Dispatcher, client);
        var window = _window!;
        var originalTop = window.TopMost;
        var handle = new SkipProbeHandle();
        var page = new PlayerPage();
        var reveal = Get<ChromeReveal>(page, "_chrome");
        var transport = Get<Grid>(page, "TransportRow");
        var title = Get<Grid>(page, "TitleStrip");
        var rail = Get<Border>(page, "Rail");
        var version = Get<Button>(page, "VersionButton");
        var subtitles = Get<Button>(page, "SubtitleButton");
        var menu = Get<MenuFlyout>(page, "VersionMenu");
        var subtitleMenu = Get<MenuFlyout>(page, "SubtitleMenu");
        var defects = new List<string>();
        var trace = new List<object>();
        var completed = false;
        var step = "setup";
        var began = fixture.Transport.Requests.Count;
        var keyboard = (IWin32KeySink)page;
        // 新片故意复用同一组源对象。若旧 Click 漏了代次检查，不能靠找不到媒体源而碰巧通过。
        var main = new MediaSource { Id = "first", Name = "标准版", Container = "mkv" };
        var alternative = new MediaSource { Id = "second", Name = "加长版", Container = "mkv" };
        EmbyItem Film(string id) => scope.Bind(new EmbyItem
        {
            Id = id,
            Name = "匿名影片 " + id,
            Type = EmbyItemType.Movie,
            MediaSources = [main, alternative],
            RunTimeTicks = TimeSpan.FromSeconds(1500).Ticks
        });
        try
        {
            page.Attach(vm, new ShellPage(), window);
            _root.Children.Add(page);
            if (!DualScreenProbe.IsSecondary) window.TopMost = true;
            Field(playback, "_current", handle);
            typeof(PlaybackService).GetProperty(nameof(PlaybackService.PlayingSource))!.SetValue(playback, main);
            Field(vm, "_activeIntent", Get<StartIntent>(vm, "_startIntent").Begin());
            Field(vm, "_playbackScope", scope);
            Field(vm, "_playerUp", true);
            await ChangeFilmAsync("A");
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAtClientSizeAsync(page, 960, 620);
            Call(page, "Hold", false, Enum.Parse(Get<object>(page, "_holds").GetType(), "Shot"), null);
            Call(page, "ArrangeTransport");
            Require(!reveal.HoldChrome && !reveal.KeepChrome && version.Visibility == Visibility.Visible,
                "匿名影片的版本入口不可用或另有控件钉住播放层");

            await VerifyOwnershipAsync("subtitle", subtitles, subtitleMenu);
            await VerifyOwnershipAsync("version", version, menu);

            step = "old-entry";
            var old = await OpenAsync(version, menu, alternative);
            var before = vm.CaptureInteraction();
            var validated = backend.Validations;
            await ChangeFilmAsync("B");
            Require(!vm.IsCurrentInteraction(before) && ReferenceEquals(old.Tag, alternative)
                && vm.Versions.Any(value => ReferenceEquals(value, old.Tag)), "换片的旧回调反例未保留同一版本对象");
            var oldClicks = 0;
            old.Click += (_, _) => oldClicks++;
            if (menu.IsOpen && old.IsLoaded)
            {
                History("stale-open");
                if (!DualScreenProbe.IsSecondary) await SaveProbeScreenAsync("player-version-stale-screen.png", PopupContaining(old));
                new MenuFlyoutItemAutomationPeer(old).Invoke();
                await UntilAsync(() => oldClicks == 1);
            }
            else History("stale-closed");
            await CloseAsync(menu);
            await SettleAsync();
            trace.Add(new { step, oldClicks, before = validated, after = backend.Validations, vm.PlayingItemId });
            Require(backend.Validations == validated && vm.PlayingItemId == "B", "上一部的旧菜单尝试切换当前影片");

            step = "fresh-entry";
            var fresh = await OpenAsync(version, menu, alternative);
            Require(!ReferenceEquals(fresh, old) && !fresh.IsChecked, "新菜单复用旧行或选错版本");
            var clicks = 0;
            fresh.Click += (_, _) => clicks++;
            new MenuFlyoutItemAutomationPeer(fresh).Invoke();
            await UntilAsync(() => clicks == 1 && backend.Validations == validated + 1);
            await UntilAsync(() => !menu.IsOpen && !reveal.HoldChrome);
            await SettleAsync();
            trace.Add(new { step, clicks, before = validated, after = backend.Validations, vm.PlayingItemId });
            Require(clicks == 1 && backend.Validations == validated + 1 && vm.PlayingItemId == "B",
                "当前菜单的调用应只触达一次拒播边界");
            Require(backend.Starts == 0 && fixture.Actions.Plays == 0 && Writes() == 0, "版本探针意外播放或请求写入");
            Require(defects.Count == 0, string.Join("，", defects));
            completed = true;
        }
        finally
        {
            try
            {
                menu.Hide();
                subtitleMenu.Hide();
                Field(playback, "_current", null);
                Field(vm, "_playerUp", false);
                page.Detach();
                page.Shutdown();
                _root.Children.Remove(page);
                await vm.ShutdownAsync();
            }
            finally
            {
                window.TopMost = originalTop;
                await WritePerformanceEvidenceAsync("player-version-menu.json", new
                {
                    completed,
                    step,
                    trace,
                    defects,
                    backend.Validations,
                    backend.Starts,
                    fixture.Actions.Plays,
                    writes = Writes(),
                    input = "UIA Button and MenuFlyoutItem, IWin32KeySink, ChromeReveal.Pointer (no native injection)",
                    secondary = DualScreenProbe.IsSecondary,
                    restoredTop = window.TopMost == originalTop
                });
            }
        }

        int Writes() => fixture.Transport.Requests.Skip(began).Count(request => !request.StartsWith("GET ", StringComparison.Ordinal));

        async Task ChangeFilmAsync(string id)
        {
            Call(playback, "RaiseNowPlaying", Film(id), playback.Generation, false);
            await UntilAsync(() => vm.PlayingItemId == id && vm.VersionControlsVisible && vm.Versions.Count == 2);
            Require(vm.IsPlayingVersion(main) && !vm.IsPlayingVersion(alternative), "匿名影片的两个版本状态错误");
        }

        void History(string state) => trace.Add(new
        {
            step,
            state,
            vm.PlayingItemId,
            vm.SkipOffered,
            versionOpen = menu.IsOpen,
            subtitleOpen = subtitleMenu.IsOpen,
            reveal.HoldChrome,
            reveal.State.Bar,
            transport.IsHitTestVisible,
            transport.Opacity,
            focus = (FocusManager.GetFocusedElement(_root.XamlRoot) as FrameworkElement)?.GetType().Name
        });

        async Task<RadioMenuFlyoutItem> OpenAsync(Button button, MenuFlyout flyout, MediaSource? source)
        {
            Require(!menu.IsOpen && !subtitleMenu.IsOpen && !reveal.HoldChrome, "前一轮菜单未完成交接");
            reveal.Reset(Environment.TickCount64);
            Edge(true);
            await LayoutAsync(page);
            Require(button.IsEnabled && button.ActualWidth > 0 && button.Focus(FocusState.Keyboard)
                && ReferenceEquals(FocusManager.GetFocusedElement(_root.XamlRoot), button), "菜单按钮无法接收焦点");
            var opens = 0;
            void Click(object sender, RoutedEventArgs args) => opens++;
            button.Click += Click;
            try
            {
                new ButtonAutomationPeer(button).Invoke();
                await UntilAsync(() => opens == 1 && flyout.IsOpen && flyout.Items.OfType<RadioMenuFlyoutItem>()
                    .Any(item => item.IsLoaded && item.IsEnabled && ReferenceEquals(item.Tag, source)));
            }
            finally { button.Click -= Click; }
            var row = flyout.Items.OfType<RadioMenuFlyoutItem>().Single(item => ReferenceEquals(item.Tag, source));
            Require(row.Focus(FocusState.Keyboard) && ReferenceEquals(FocusManager.GetFocusedElement(_root.XamlRoot), row),
                "菜单项无法接收键盘焦点");
            History("open");
            return row;
        }

        void Edge(bool edge)
        {
            var height = page.ActualHeight;
            reveal.Pointer(height * (edge ? .96 : .5), height, edge ? ChromePart.Bar : ChromePart.None, -1, Environment.TickCount64);
            Call(page, "Render");
        }

        async Task CloseAsync(MenuFlyout flyout)
        {
            flyout.Hide();
            await UntilAsync(() => !flyout.IsOpen && !reveal.HoldChrome && OpenMenuPopups().Length == 0);
            History("closed");
        }

        bool Delete()
        {
            Require(!Native.CtrlHeld && !Native.AltHeld && !Native.ShiftHeld, "修饰键按下时不能判断快捷键归属");
            var consumed = keyboard.Handle((int)VirtualKey.Delete, extended: true);
            keyboard.Handle((int)VirtualKey.Delete, extended: true, released: true);
            return consumed;
        }

        void Offer()
        {
            var skip = new SkipSection(SkipSectionKind.Opening, 30, 120, "片头");
            Get<SkipCoordinator>(vm, "_skips").Begin([skip], 1500);
            handle.Status = new PlayerStatus { Position = 31, Duration = 1500, Loaded = true };
            Call(vm, "ApplyStatus", handle.Status);
            vm.ApplySkipOffer();
            Require(vm.SkipOffered, "跳过提示未准备好，不能核对按键穿透");
        }

        async Task VerifyOwnershipAsync(string label, Button button, MenuFlyout flyout)
        {
            step = label;
            Offer();
            var row = await OpenAsync(button, flyout, button == version ? alternative : null);
            if (!DualScreenProbe.IsSecondary) await SaveProbeScreenAsync($"player-version-{label}-screen.png", PopupContaining(row));
            Require(flyout.IsOpen && row.IsLoaded && vm.SkipOffered, "截图期间菜单或提示已离开");
            var held = reveal.HoldChrome;
            var handled = Delete();
            var offered = vm.SkipOffered;
            History("key");
            Edge(false);
            await SettleAsync();
            var active = flyout.IsOpen && row.IsLoaded && reveal.State.Bar && transport.IsHitTestVisible;
            Require(title.Visibility == Visibility.Collapsed && !title.IsHitTestVisible
                && rail.Visibility == Visibility.Collapsed && !rail.IsHitTestVisible,
                $"{label} 菜单展开时标题或音量条仍可见或占用输入");
            if (!DualScreenProbe.IsSecondary && flyout.IsOpen && row.IsLoaded)
                await SaveProbeScreenAsync($"player-version-{label}-center-screen.png", PopupContaining(row));
            History("center");
            if (!held || handled || !offered || !active) defects.Add($"{label} 菜单钉住={held}、兜底吞键={handled}、提示保留={offered}、中心仍可用={active}");
            await CloseAsync(flyout);
            if (!vm.SkipOffered) Offer();
            var returned = Delete();
            History("handoff");
            Require(returned && !vm.SkipOffered, "菜单关闭后快捷键没有还给播放页");
            trace.Add(new { step, held, handled, offered, active, returned });
        }
    }

    private sealed class VersionMenuProbeBackend : IPlaybackBackend
    {
        internal int Validations { get; private set; }
        internal int Starts { get; private set; }
        public string DisplayName => "匿名版本边界";
        public string? Validate()
        {
            Validations++;
            return "版本菜单检查只允许验证请求，不启动播放";
        }

        public Task<IPlaybackHandle> StartAsync(PlaybackRequest request, CancellationToken cancellationToken)
        {
            Starts++;
            throw new InvalidOperationException("禁止起播");
        }
    }
}
