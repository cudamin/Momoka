using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Interop;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Updates;
using Windows.System;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task BrowseShortcutsAsync()
    {
        using var calendarServer = new CalendarMoviePilotProbeServer(MoviePilotCalendarLayout.Month(DateOnly.FromDateTime(DateTime.Today)),
            await FixtureImageAsync(96, 144));
        using var fixture = CreateFixture(calendarServer);
        fixture.Settings.AggregateMode = false;
        fixture.Settings.Playback.ResumeFromSavedPosition = true;
        var film = ProbeMovie("shortcut-film", "匿名快捷键影片");
        film.RunTimeTicks = TimeSpan.FromMinutes(90).Ticks;
        film.UserData = new() { PlaybackPositionTicks = TimeSpan.FromMinutes(20).Ticks };
        film.MediaSources = [new() { Id = "shortcut-version", Name = "匿名版本", Container = "mkv" }];
        var library = ProbeLibrary("shortcut-library", "匿名电影库");
        var detailReads = 0;
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/Views", StringComparison.Ordinal)) return Task.FromResult(Json(new ItemsResult { Items = [library], TotalRecordCount = 1 }));
            if (path.EndsWith("/Items/" + film.Id, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref detailReads);
                return Task.FromResult(Json(film));
            }
            return Task.FromResult(FakeTransport.Standard(request));
        };
        fixture.Settings.Ui.AnimationsEnabled = false;
        fixture.Settings.Ui.EmbyRealtimeNotifications = false;
        fixture.Settings.Danmaku.Enabled = false;
        var shell = new ShellPage();
        var actions = new KeyboardJourneyActions(shell);
        var fonts = new FontLibrary();
        Field(fonts, "_scan", Task.FromResult(FontCatalogue.Empty));
        using var updates = new UpdateClient(new RejectNetwork());
        using var offline = new DandanPlayClient(fixture.Settings,
            fixture.Services.GetRequiredService<AppPaths>().Root, new RejectNetwork());
        var shaders = new ShaderGroupResolver(fixture.Settings.Shaders);
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("浏览快捷键夹具禁止起播"),
            new PlaybackPlanner(fixture.Settings, shaders), allowPlayback: false);
        var idle = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images,
            shaders, fixture.Dispatcher, offline, fonts);
        using var music = new MusicPlaybackViewModel(playback, fixture.Session, fixture.Images, fixture.Dispatcher, fixture.SettingsService);
        using var supplemental = new ServiceCollection().AddSingleton(new ShaderStaging(fixture.Settings)).AddSingleton(fonts)
            .AddSingleton(new AudioDeviceCatalogue(() => null)).AddSingleton(playback).AddSingleton(updates)
            .AddSingleton(new MoviePilotCredentials(PassthroughSecretProtector.Instance)).BuildServiceProvider();
        shell.Attach(new KeyboardJourneyServices(fixture.Services, supplemental, actions));
        Field(shell, "_window", _window);
        _root.Children.Add(shell);
        using var motion = new ProbeMotionScope();
        var checks = new List<object>();
        var topMost = _window!.TopMost;
        SettingsWindow? settingsWindow = null;
        try
        {
            shell.PlayerRoot.Attach(idle, shell, _window);
            Field(shell, "_music", music);
            Call(shell, "AttachMusic");
            HomeMotion.ApplyPreference(false);
            _window.TopMost = true;
            ResizeProbeClient(1160, 800);
            await FocusShortcutWindowAsync();
            shell.SignInRoot.Prepare();
            await LayoutAsync(shell);
            Require(Get<TextBox>(shell.SignInRoot, "ServerBox").Focus(FocusState.Keyboard), "匿名未登录输入框不能取得焦点");
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.K);
            Require(shell.Pages.Content is null && !shell.SettingsWindowState.Open, "未登录时浏览快捷键穿透");
            Read("signed-out-ignored");

            await fixture.SelectAsync();
            await EnterSidebarAsync(shell);
            var title = Get<AutoSuggestBox>(shell, "TitleSearchBox");
            var editor = PanelPart<TextBox>(title, "TextBox");
            var connection = fixture.Session.Capture().Connection;
            RecentSearch.Remember(fixture.Settings.Ui, connection, "离线关键词");
            Require(editor.Focus(FocusState.Programmatic) && !title.IsSuggestionListOpen,
                "标题栏程序聚焦时不应打开历史");
            Require(FocusManager.TryMoveFocus(FocusNavigationDirection.Previous,
                new FindNextElementOptions { SearchRoot = shell.XamlRoot.Content }), "无法定位标题框前一个焦点");
            await PressShortcutAsync(_window.Handle, VirtualKey.Tab);
            Require(ReferenceEquals(FocusManager.GetFocusedElement(shell.XamlRoot), editor)
                && title.IsSuggestionListOpen && shell.Pages.Content is HomePage, "Tab 到访未在主页展开标题搜索历史");
            await PressShortcutAsync(_window.Handle, VirtualKey.Escape);
            Require(!title.IsSuggestionListOpen && shell.Pages.Content is HomePage
                && ReferenceEquals(FocusManager.GetFocusedElement(shell.XamlRoot), editor), "Esc 未在原页收起标题历史并保留输入焦点");
            await PressShortcutAsync(_window.Handle, VirtualKey.Number1);
            await UntilAsync(() => title.Text == "1");
            Require(!title.IsSuggestionListOpen && shell.Pages.Content is HomePage,
                $"无匹配词时页面为 {shell.Pages.Content?.GetType().Name}，列表展开={title.IsSuggestionListOpen}");
            await PressShortcutAsync(_window.Handle, VirtualKey.Enter);
            await UntilAsync(() => shell.Pages.Content is LibraryPage { IsReady: true } submitted
                && submitted.SearchState.IsSearch && submitted.ViewModel.SearchText == "1" && submitted.ViewModel.Cards.Count == 2);
            Read("title-history-tab-escape-submit");
            await GoHomeAsync();
            await FocusNavigationAsync();
            await CheckBrowseGuideAsync(shell);
            Read("browse-guide-closed");
            await CheckPageShortcutsAsync();
            await FocusNavigationAsync();
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.K);
            await UntilAsync(() => shell.Pages.Content is LibraryPage { IsReady: true } page && page.SearchInputFocused);
            var search = shell.Pages.Content as LibraryPage
                ?? throw new InvalidOperationException("搜索快捷键没有打开媒体库搜索页");
            var input = Get<AutoSuggestBox>(shell, "TitleSearchBox");
            Require(PanelVisible(input) && search.SearchState.IsSearch && search.SearchInputFocused, "Ctrl+K 没有打开搜索并聚焦");
            Read("default-search-focused");
            await SaveProbeScreenAsync("browse-shortcut-search-screen.png");

            await PressShortcutAsync(_window.Handle, VirtualKey.Number1);
            await UntilAsync(() => input.Text == "1");
            var preservedQuery = input.Text;
            await FocusNavigationAsync();
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.K);
            Require(ReferenceEquals(shell.Pages.Content, search) && input.Text == preservedQuery && search.SearchInputFocused,
                "重复搜索快捷键重建了页面、丢失关键词或没有聚焦");
            Read("search-reused-preserved");

            await PressShortcutAsync(_window.Handle, VirtualKey.Control, (VirtualKey)0xBC);
            Require(!shell.SettingsWindowState.Open && search.SearchInputFocused && input.Text == preservedQuery,
                "设置快捷键抢走编辑框输入");
            Read("editor-owned-key");
            await PressShortcutAsync(_window.Handle, VirtualKey.Menu, VirtualKey.Home);
            Require(ReferenceEquals(shell.Pages.Content, search) && search.SearchInputFocused, "Alt+Home 抢走了编辑框输入");
            await PressShortcutAsync(_window.Handle, VirtualKey.F1);
            Require(search.SearchInputFocused && input.Text == preservedQuery
                && !VisualTreeHelper.GetOpenPopupsForXamlRoot(shell.XamlRoot)
                    .SelectMany(popup => Descendants(popup.Child)).OfType<ShortcutGuidePanel>().Any(),
                "F1 在标题搜索编辑时打开了快捷键速查或打断输入");
            Read("title-search-owns-f1");

            var account = Get<Button>(shell, "AccountButton");
            Require(account.Focus(FocusState.Keyboard), "账号按钮不能取得键盘焦点");
            await PressShortcutAsync(_window.Handle, VirtualKey.Enter);
            var menu = Get<Flyout>(shell, "AccountMenu");
            var body = Get<StackPanel>(shell, "AccountMenuBody");
            await UntilAsync(() => menu.IsOpen && body.IsLoaded && body.ActualWidth > 0 && PanelDismissal.HasChildPopup(shell.XamlRoot));
            await LayoutAsync(body);
            Require(menu.IsOpen && !search.SearchInputFocused, "账号弹层尚未取得键盘焦点");
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.K);
            Require(menu.IsOpen && ReferenceEquals(shell.Pages.Content, search) && !search.SearchInputFocused,
                $"浏览快捷键穿透账号弹层，弹层打开={menu.IsOpen}，搜索焦点={search.SearchInputFocused}，前台={Native.GetForegroundWindow() == _window.Handle}");
            menu.Hide();
            await UntilAsync(() => !menu.IsOpen && !PanelDismissal.HasChildPopup(shell.XamlRoot));
            Read("popup-owned-key");

            fixture.Settings.Shortcuts.Bindings[ShortcutCatalog.BrowseSearch] = "Enter";
            await GoHomeAsync();
            Require(shell.Pages.Content is HomePage { IsReady: true }, "改绑 Enter 抢走侧栏主页原生导航");
            Read("native-navigation-owned-enter");
            fixture.Settings.Shortcuts.Bindings.Remove(ShortcutCatalog.BrowseSearch);

            fixture.Settings.Shortcuts.Bindings[ShortcutCatalog.BrowseSearch] = "Ctrl+Shift+K";
            await GoHomeAsync();
            var home = shell.Pages.Content;
            await FocusNavigationAsync();
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.K);
            Require(ReferenceEquals(shell.Pages.Content, home), "改绑后默认搜索键仍然导航");
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.Shift, VirtualKey.K);
            await UntilAsync(() => shell.Pages.Content is LibraryPage { IsReady: true } page && page.SearchInputFocused);
            Read("rebound-search-focused");

            fixture.Settings.Shortcuts.Bindings[ShortcutCatalog.BrowseSearch] = "";
            await GoHomeAsync();
            home = shell.Pages.Content;
            await FocusNavigationAsync();
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.K);
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.Shift, VirtualKey.K);
            Require(ReferenceEquals(shell.Pages.Content, home), "解绑后仍有搜索快捷入口");
            fixture.Settings.Shortcuts.Bindings.Remove(ShortcutCatalog.BrowseSearch);
            Read("unbound-search-ignored");

            // 让正式设置窗按默认层级显示，防止置顶的匿名主窗遮住它。
            _window.TopMost = false;
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, (VirtualKey)0xBC);
            await UntilAsync(() => shell.SettingsRoot is { IsReady: true });
            settingsWindow = Get<SettingsWindow?>(shell, "_settingsWindow")
                ?? throw new InvalidOperationException("浏览快捷键的独立设置窗路径未建立");
            _openingProbeWindows.Add(settingsWindow);
            Require(settingsWindow.IsOpen && ReferenceEquals(shell.Pages.Content, home), "设置快捷键替换了浏览页面");
            var windowRoot = (FrameworkElement)Get<Window>(settingsWindow, "_window").Content;
            await LayoutSettingsAsync(shell.SettingsRoot!);
            await WaitForDiagnosticsFrameAsync();
            await CompositionPlaybackProbe.SaveSettingsScreenAsync(settingsWindow.Handle, windowRoot,
                Path.Combine(_options.Paths.LogDirectory, "browse-shortcut-settings-screen.png"), allowOwnedPopups: false);
            Read("default-settings-opened");
            await PressShortcutAsync(settingsWindow.Handle, VirtualKey.Menu, VirtualKey.F4);
            await UntilAsync(() => !settingsWindow.IsOpen);
            _window.Activate();
            await FocusNavigationAsync();

            fixture.Settings.Shortcuts.Bindings[ShortcutCatalog.BrowseSettings] = "Ctrl+F10";
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, (VirtualKey)0xBC);
            Require(!settingsWindow.IsOpen, "设置改绑后旧键仍打开窗口");
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.F10);
            await UntilAsync(() => settingsWindow.IsOpen && shell.SettingsRoot is { IsReady: true });
            await LayoutSettingsAsync(shell.SettingsRoot!);
            await WaitForDiagnosticsFrameAsync();
            Read("rebound-settings-opened");
            await PressShortcutAsync(settingsWindow.Handle, VirtualKey.Menu, VirtualKey.F4);
            await UntilAsync(() => !settingsWindow.IsOpen);
            _window.Activate();
            await FocusNavigationAsync();
            fixture.Settings.Shortcuts.Bindings[ShortcutCatalog.BrowseSettings] = "";
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, (VirtualKey)0xBC);
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.F10);
            Require(!settingsWindow.IsOpen, "设置解绑后仍打开窗口");
            Read("unbound-settings-ignored");
            await CheckCalendarRefreshAsync();
            Require(actions.Plays == 0 && fixture.Actions.Plays == 1 && fixture.Transport.Requests.All(request => request.StartsWith("GET ", StringComparison.Ordinal)),
                "浏览快捷键匿名流程触发播放或服务器写入");
        }
        finally
        {
            settingsWindow ??= Get<SettingsWindow?>(shell, "_settingsWindow");
            if (settingsWindow is not null && !_openingProbeWindows.Contains(settingsWindow))
                _openingProbeWindows.Add(settingsWindow);
            settingsWindow?.Hide();
            Get<MusicPlayerPage>(shell, "MusicPlayer").Release();
            Call(shell, "StopMoviePilotMonitoring");
            Get<Momoka.Shell.Presentation.BrowsePresentation>(shell, "_browsePresentation").Stop();
            (shell.Pages.Content as IShellContent)?.Release();
            shell.SignInRoot.Detach();
            Field(shell, "_window", null);
            _root.Children.Remove(shell);
            shell.PlayerRoot.Detach();
            shell.PlayerRoot.Shutdown();
            await idle.ShutdownAsync();
            _window.TopMost = topMost;
            _window.PlaybackTitleBar = false;
            _window.SetTitleBarHoles();
            await WritePerformanceEvidenceAsync("browse-shortcuts.json", new
            {
                process = Environment.ProcessId,
                input = "SendInput to the foreground window owned by this probe process",
                checks,
                plays = actions.Plays,
                simulatedPlayRequests = fixture.Actions.Plays,
                detailReads,
                calendarReads = calendarServer.CalendarReads
            });
        }

        async Task CheckPageShortcutsAsync()
        {
            await FocusNavigationAsync();
            var musicPage = Get<MusicPlayerPage>(shell, "MusicPlayer");
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.Shift, VirtualKey.M);
            Require(musicPage.Visibility == Visibility.Collapsed, "没有音乐底栏时误开整窗播放页");
            music.Title = "匿名音乐";
            music.Paused = true;
            music.Visible = true;
            await LayoutAsync(shell);
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.Shift, VirtualKey.M);
            await UntilAsync(() => musicPage.Visibility == Visibility.Visible && _window.PlaybackTitleBar);
            await LayoutAsync(musicPage);
            Require(Get<Grid>(shell, "ContentHost").Visibility == Visibility.Collapsed, "整窗音乐未盖住浏览页");
            await SaveProbeScreenAsync("browse-shortcut-music-screen.png");
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.K);
            Require(shell.Pages.Content is HomePage && musicPage.Visibility == Visibility.Visible, "音乐页快捷键穿透到底页");
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, (VirtualKey)0xBC);
            Require(!shell.SettingsWindowState.Open && musicPage.Visibility == Visibility.Visible, "音乐页打开了底层设置窗口");
            await CheckBrowseGuideAsync(shell, music: true);
            Read("music-guide-closed");
            await PressShortcutAsync(_window.Handle, VirtualKey.Escape);
            await UntilAsync(() => musicPage.Visibility == Visibility.Collapsed && !_window.PlaybackTitleBar);
            music.Visible = false;
            Read("music-expanded-and-collapsed");

            shell.GoTo(HomeLayout.LibraryKey(shell.LibraryViews.Single(view => view.Id == library.Id)));
            await UntilAsync(() => shell.Pages.Content is LibraryPage { IsReady: true, CanUseFilter: true });
            var page = shell.Pages.Content as LibraryPage ?? throw new InvalidOperationException("匿名电影库已离页");
            await FocusNavigationAsync();
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.Shift, VirtualKey.F);
            await UntilAsync(() => page.FilterOverlay.Visibility == Visibility.Visible && page.OverlayMotionSettled);
            await LayoutAsync(page.FilterOverlay);
            await SaveProbeScreenAsync("browse-shortcut-filter-screen.png");
            await PressShortcutAsync(_window.Handle, VirtualKey.Menu, VirtualKey.Home);
            Require(ReferenceEquals(shell.Pages.Content, page) && page.FilterOverlay.Visibility == Visibility.Visible,
                "筛选面板打开时快捷键穿透");
            await PressShortcutAsync(_window.Handle, VirtualKey.Escape);
            await UntilAsync(() => page.FilterOverlay.Visibility == Visibility.Collapsed);
            Read("filter-open-guard-close");

            // 详情页的真实主命令执行到 IShellActions 边界，只收取播放选择，禁止连接播放器和上报。
            fixture.Session.Capture().Bind(film);
            fixture.Actions.CapturePlay = static (_, _) => { };
            shell.OpenDetail(DetailRequest.For(fixture.Services, film));
            await UntilAsync(() => shell.Pages.Content is DetailPage { IsReady: true } detail && detail.ViewModel.PlayCommand.CanExecute(null));
            var details = shell.Pages.Content as DetailPage ?? throw new InvalidOperationException("匿名影片详情已离页");
            await FocusNavigationAsync();
            var before = detailReads;
            film.Name = "刷新后的匿名影片";
            await PressShortcutAsync(_window.Handle, VirtualKey.F5);
            await UntilAsync(() => details.IsReady && details.ViewModel.CurrentItem?.Name == film.Name);
            Require(ReferenceEquals(shell.Pages.Content, details) && detailReads == before + 1, "F5 未在当前详情只重读一次");
            Read("detail-refreshed-once");
            await SaveProbeScreenAsync("browse-shortcut-detail-screen.png");
            await FocusNavigationAsync();
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.Enter);
            Require(fixture.Actions.Plays == 1 && fixture.Actions.LastPlayback is { } captured && captured.Item.Id == film.Id
                && captured.Choice?.Source?.Id == "shortcut-version" && captured.Choice.StartTicks == film.ResumeTicks,
                "Ctrl+Enter 没有按主播放键当前版本和续播点发起一次播放");
            Read("detail-resume-request");
            await PressShortcutAsync(_window.Handle, VirtualKey.Menu, VirtualKey.Home);
            await UntilAsync(() => shell.Pages.Content is HomePage { IsReady: true });
            var home = shell.Pages.Content;
            await FocusNavigationAsync();
            await PressShortcutAsync(_window.Handle, VirtualKey.Menu, VirtualKey.Home);
            Require(ReferenceEquals(shell.Pages.Content, home), "重复 Alt+Home 重建主页");
            Read("home-from-detail-once");
        }

        async Task CheckCalendarRefreshAsync()
        {
            calendarServer.InitialReply.TrySetResult(true);
            calendarServer.StatisticsReply.TrySetResult(true);
            calendarServer.PosterReply.TrySetResult(true);
            fixture.Settings.MoviePilot.CalendarEnabled = true;
            await ConnectMoviePilotAsync(fixture);
            shell.GoTo(MoviePilotCalendarPage.Destination);
            await UntilAsync(() => shell.Pages.Content is MoviePilotCalendarPage { ViewModel.Busy: false } && calendarServer.CalendarReads > 0);
            var calendar = shell.Pages.Content as MoviePilotCalendarPage ?? throw new InvalidOperationException("匿名日历已离页");
            await FocusNavigationAsync();
            var reads = calendarServer.CalendarReads;
            await PressShortcutAsync(_window.Handle, VirtualKey.F5);
            await UntilAsync(() => !calendar.ViewModel.Busy && calendarServer.CalendarReads == reads + 1);
            fixture.Settings.Shortcuts.Bindings["browse-refresh"] = "Ctrl+F9";
            await CheckHintAsync("Ctrl + F9");
            await PressShortcutAsync(_window.Handle, VirtualKey.F5);
            Require(calendarServer.CalendarReads == reads + 1, "日历仍保留独立 F5");
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.F9);
            await UntilAsync(() => !calendar.ViewModel.Busy && calendarServer.CalendarReads == reads + 2);
            fixture.Settings.Shortcuts.Bindings["browse-refresh"] = "";
            await CheckHintAsync("");
            await PressShortcutAsync(_window.Handle, VirtualKey.F5);
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.F9);
            Require(calendarServer.CalendarReads == reads + 2, "日历解绑后仍在刷新");
            Read("calendar-refresh-once-rebind-unbind");

            async Task CheckHintAsync(string expected)
            {
                var menu = (MenuFlyout)calendar.ContextFlyout;
                var item = menu.Items.OfType<MenuFlyoutItem>().Single(entry => entry.Name == "RefreshCalendar");
                try
                {
                    menu.ShowAt(Get<ScrollViewer>(calendar, "CalendarScroll"), new Windows.Foundation.Point(140, 160));
                    await UntilAsync(() => item.IsLoaded && item.IsEnabled && item.ActualWidth > 0);
                    Require(item.KeyboardAcceleratorTextOverride == expected, "日历菜单提示没有跟随改绑或解绑");
                    if (expected.Length > 0) await SaveProbeScreenAsync("browse-shortcut-calendar-screen.png", OpenMenuPopup());
                }
                finally { menu.Hide(); }
                await UntilAsync(() => !menu.IsOpen && !PanelDismissal.HasChildPopup(shell.XamlRoot));
                await FocusNavigationAsync();
            }
        }

        async Task FocusNavigationAsync()
        {
            _window.Activate();
            Require(Get<Button>(shell, "NavToggleButton").Focus(FocusState.Keyboard), "浏览导航无法接收键盘焦点");
            await LayoutAsync(shell);
        }
        async Task GoHomeAsync()
        {
            var home = Get<NavigationViewItem>(shell, "SidebarHome");
            Require(home.IsLoaded && home.Visibility == Visibility.Visible && home.Focus(FocusState.Keyboard),
                "侧栏主页入口不可达");
            await LayoutAsync(shell);
            await PressShortcutAsync(_window.Handle, VirtualKey.Enter);
            await UntilAsync(() => shell.Pages.Content is HomePage { IsReady: true });
        }
        void Read(string stage) => checks.Add(new
        {
            stage,
            page = shell.Pages.Content?.GetType().Name,
            settings = shell.SettingsWindowState.Open,
            searchFocused = shell.Pages.Content is LibraryPage page && page.SearchInputFocused
        });
    }

    private static async Task PressShortcutAsync(IntPtr targetWindow, params VirtualKey[] keys)
    {
        var foreground = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(foreground, out var foregroundProcess);
        Require(targetWindow != IntPtr.Zero && foreground == targetWindow,
            $"快捷键注入目标不是当前探针前台窗口：target={targetWindow:X} actual={foreground:X} actualPid={foregroundProcess} probePid={Environment.ProcessId}");
        Native.GetWindowThreadProcessId(targetWindow, out var process);
        Require(process == Environment.ProcessId && Native.IsWindowEnabled(targetWindow) && Native.IsWindowVisible(targetWindow),
            "快捷键注入目标不是本进程可交互窗口");
        Require(!Native.CtrlHeld && !Native.AltHeld && !Native.ShiftHeld, "用户正按住修饰键，停止快捷键注入");
        Require(ShortcutInput.Press(keys), "Windows 未接受完整快捷键输入");
        await Task.Delay(150);
    }

    private static partial class ShortcutInput
    {
        internal static bool Press(VirtualKey[] keys)
        {
            var inputs = keys.Select(key => Key(key, false)).Concat(keys.Reverse().Select(key => Key(key, true))).ToArray();
            var accepted = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
            if (accepted == inputs.Length) return true;
            var release = keys.Reverse().Select(key => Key(key, true)).ToArray();
            _ = SendInput((uint)release.Length, release, Marshal.SizeOf<Input>());
            return false;
        }
        private static Input Key(VirtualKey key, bool up) => new()
        {
            Type = 1,
            Keyboard = new KeyboardInput { VirtualKey = (ushort)key, Flags = (up ? 0x0002u : 0) | (key == VirtualKey.Home ? 0x0001u : 0) }
        };
        [LibraryImport("user32.dll", SetLastError = true)]
        private static partial uint SendInput(uint count, [In] Input[] inputs, int size);
        [StructLayout(LayoutKind.Sequential)]
        private struct MouseInput
        {
            public int Dx;
            public int Dy;
            public uint Data;
            public uint Flags;
            public uint Time;
            public IntPtr ExtraInfo;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct KeyboardInput
        {
            public ushort VirtualKey;
            public ushort ScanCode;
            public uint Flags;
            public uint Time;
            public IntPtr ExtraInfo;
        }
        [StructLayout(LayoutKind.Explicit)]
        private struct Input
        {
            [FieldOffset(0)] public uint Type;
            [FieldOffset(8)] public MouseInput Mouse;
            [FieldOffset(8)] public KeyboardInput Keyboard;
        }
    }
}
