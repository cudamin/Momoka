using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Updates;
using Windows.System;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>Single inspect task held at concrete stages for real keyboard input from the coordinating run.</summary>
    private async Task KeyboardJourneyAsync(bool failFocusName = false, bool manual = false, bool resumeFromSearch = false, bool resumeFromResult = false)
    {
        var resumeFromAnonymousSeed = resumeFromSearch || resumeFromResult;
        KeyboardJourneyProbeRules.RequireResumeMode(manual, resumeFromAnonymousSeed);
        using var cancelled = new CancellationTokenSource();
        using var fixture = CreateFixture();
        var server = new KeyboardJourneyProbeServer { Poster = await FixtureImageAsync(400, 600) };
        fixture.Transport.Reply = server.ReplyAsync;
        fixture.Settings.AggregateMode = true;
        fixture.Settings.Ui.AnimationsEnabled = true;
        fixture.Settings.Ui.ShowHomeBanner = false;
        fixture.Settings.MoviePilot.Enabled = false;
        fixture.Settings.MoviePilot.AniBtEnabled = false;
        using var originalMotion = new ProbeMotionScope();
        var shell = new ShellPage();
        var actions = new KeyboardJourneyActions(shell);
        var fonts = new FontLibrary();
        Field(fonts, "_scan", Task.FromResult(FontCatalogue.Empty));
        using var updates = new UpdateClient(new RejectNetwork());
        // ShowSettings 检查空闲播放状态。只配匿名依赖，媒体启动和 HTTP 一律拒绝。
        fixture.Settings.Ui.EmbyRealtimeNotifications = false;
        fixture.Settings.Danmaku.Enabled = false;
        using var offline = new DandanPlayClient(fixture.Settings, fixture.Services.GetRequiredService<AppPaths>().Root, new RejectNetwork());
        var shaders = new ShaderGroupResolver(fixture.Settings.Shaders);
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("键盘夹具禁止起播"),
            new PlaybackPlanner(fixture.Settings, shaders), allowPlayback: false);
        var idle = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images,
            shaders, fixture.Dispatcher, offline, fonts);
        using var supplemental = new ServiceCollection().AddSingleton(new ShaderStaging(fixture.Settings)).AddSingleton(fonts)
            .AddSingleton(new AudioDeviceCatalogue(() => null)).AddSingleton(playback).AddSingleton(updates)
            .AddSingleton(new MoviePilotCredentials(PassthroughSecretProtector.Instance)).BuildServiceProvider();
        var services = new KeyboardJourneyServices(fixture.Services, supplemental, actions);
        shell.Attach(services);
        Field(shell, "_window", _window);
        var snapshot = new List<object>();
        var keys = 0;
        var lastKey = "";
        var keyTarget = "";
        nint keyWindow = 0;
        KeyboardJourneyPresses? stageKeys = null;
        string? cancelSource = null;
        KeyboardSettingsTabSequence? settingsTabs = null;
        var settingsTabObservations = new List<object>();
        var run = Guid.NewGuid().ToString("N");
        SettingsWindow? settingsWindow = null;
        var topMost = _window!.TopMost;
        // 账号菜单在独立 Popup，来源选择阶段只观察这个分支。
        var accountMenuBody = Get<FrameworkElement>(shell, "AccountMenuBody");
        KeyboardManualPrompt? prompt = null;
        KeyboardManualPrompt? settingsPrompt = null;
        if (manual) prompt = new KeyboardManualPrompt(CancelManual);
        Grid? manualHost = null;
        if (prompt is not null)
        {
            prompt.Surface.Margin = new Thickness(0, 40, 0, 0);
            manualHost = new Grid();
            manualHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            manualHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(shell, 1);
            manualHost.Children.Add(shell);
            // 平台默认 TabIndex 也是 Int32.MaxValue；同指数按子树次序，工具取消放在产品树之后。
            manualHost.Children.Add(prompt.Surface);
            _root.Children.Add(manualHost);
            prompt.Show("preparing");
        }
        else _root.Children.Add(shell);
        Grid? settingsPromptHost = null;
        List<(FrameworkElement Element, int Row)>? settingsOriginalRows = null;
        FrameworkElement? settingsTabWitnessHost = null;
        KeyEventHandler? settingsTabWitness = null;
        var settingsTabGeneration = 0;
        try
        {
            shell.PlayerRoot.Attach(idle, shell, _window);
            HomeMotion.ApplyPreference(true);
            _window.TopMost = true;
            ResizeProbeClient(1280, 800);
            if (resumeFromAnonymousSeed)
            {
                // Only seed the fixed anonymous identity and the preceding navigation. These are not manual steps in this run.
                var seededServer = fixture.SettingsService.ResolveServer(KeyboardJourneyProbeServer.Address);
                var seededAccount = fixture.SettingsService.ResolveAccount(seededServer, KeyboardJourneyProbeServer.Username);
                await fixture.Session.SignInAsync(seededServer, seededAccount, KeyboardJourneyProbeServer.Password,
                    KeyboardJourneyProbeServer.Username, rememberPassword: false, cancelled.Token);
                await fixture.SelectAsync("keyboard-b.invalid", KeyboardJourneyProbeServer.Username);
                await (Task)Call(shell, "EnterShellAsync")!;
                shell.OpenSearch();
                await UntilAsync(() => shell.Pages.Content is LibraryPage ready && ready.SearchState.IsSearch && ready.IsReady);
                Read("anonymous-first-six-seeded", _window.Handle);
            }
            else
            {
                shell.SignInRoot.Prepare();
                await LayoutAsync(shell);
                var signIn = shell.SignInRoot;
                var address = Get<TextBox>(signIn, "ServerBox");
                if (failFocusName) AutomationProperties.SetName(address, "错误名称夹具");
                await FocusAsync(address, "KeyboardJourneyAddress");
                await Stage("address-ready", "type https://keyboard-a.invalid then Enter", _window.Handle, address,
                    () => signIn.ViewModel.Step == ViewModels.SignInStep.Credential && !signIn.ViewModel.Busy);
                Require(!signIn.ViewModel.NoticeOpen, "匿名连接没有成功到账号页");
                var user = Get<TextBox>(signIn, "UserBox");
                await FocusAsync(user, "KeyboardJourneyUsername");
                var password = Get<PasswordBox>(signIn, "PasswordInput");
                await Stage("username-ready", "Ctrl+A, type keyboard-user, then Enter", _window.Handle, user,
                    () => signIn.ViewModel.Username == KeyboardJourneyProbeServer.Username && IsWithin(password));
                RequireFocus(password);
                AutomationProperties.SetAutomationId(password, "KeyboardJourneyPassword");
                await Stage("password-ready", "type the anonymous password then Enter", _window.Handle, password,
                    () => fixture.Session.IsSignedIn && !shell.SignInVisible && shell.Pages.Content is HomePage { IsReady: true });
                Require(server.AuthenticationPosts == 1, "真实表单未且仅提交一次匿名登录");
                await fixture.SelectAsync("keyboard-b.invalid", KeyboardJourneyProbeServer.Username);
                var second = fixture.Session.Capture();
                var first = fixture.Session.Sources.Single(scope => scope.Connection.ApiBase.Host == "keyboard-a.invalid");
                fixture.Session.SelectSource(first);
                await (Task)Call(shell, "EnterShellAsync")!;
                await LayoutAsync(shell);
                var account = Get<Button>(shell, "AccountButton");
                await FocusAsync(account, "KeyboardJourneyAccount");
                var accountMenu = Get<Flyout>(shell, "AccountMenu");
                await Stage("account-ready", "press Enter to open the account menu", _window.Handle, account,
                    () => accountMenu.IsOpen && AccountPopupPresent());
                var select = Descendants(Get<FrameworkElement>(shell, "AccountMenuBody")).OfType<Button>()
                    .Single(button => AutomationProperties.GetAutomationId(button) == "AccountSelect:" + second.Key);
                await FocusAsync(select, "KeyboardJourneySecondSource");
                await Stage("source-ready", "press Enter to select keyboard-b.invalid", _window.Handle, select,
                    () => KeyboardJourneyProbeRules.SourceReady(fixture.Session.Capture().Connection.ApiBase.Host == "keyboard-b.invalid",
                        shell.Pages.Content is HomePage { IsReady: true }, accountMenu.IsOpen, AccountPopupPresent()));
                Require(!accountMenu.IsOpen && !AccountPopupPresent(), "选来源后账号菜单仍未结束关闭");
                // 700 DIP 起居中搜索框会收起放大镜。保留 Enter 触发按钮的键盘步骤。
                await LayoutAtClientSizeAsync(shell, 660, 760);
                var openSearch = Get<Button>(shell, "SearchButton");
                KeyboardJourneyProbeRules.RequireSearchEntry(shell.ActualWidth,
                    openSearch is { IsLoaded: true, Visibility: Visibility.Visible, IsEnabled: true, ActualWidth: > 0, ActualHeight: > 0 },
                    Get<AutoSuggestBox>(shell, "TitleSearchBox").Visibility == Visibility.Visible);
                await FocusAsync(openSearch, "KeyboardJourneyOpenSearch");
                await Stage("search-entry-ready", "press Enter to open search", _window.Handle, openSearch,
                    () => shell.Pages.Content is LibraryPage search && search.SearchState.IsSearch);
            }
            var searchPage = (LibraryPage)shell.Pages.Content;
            var titleSearch = Get<AutoSuggestBox>(shell, "TitleSearchBox");
            var searchInput = Get<AutoSuggestBox>(searchPage, "SearchInput");
            if (resumeFromResult)
            {
                // The previous run already witnessed the user's query; this run seeds only the same anonymous result.
                await searchPage.SubmitSearchAsync(KeyboardJourneyProbeServer.Keyword);
                Read("anonymous-search-seeded", _window.Handle);
            }
            else
            {
                await FocusAsync(searchInput, "KeyboardJourneySearch");
                await Stage("search-ready", "type keyboard-query then Enter", _window.Handle, searchInput,
                    () => !searchPage.ViewModel.Busy && searchPage.ViewModel.Cards.Count == 1
                        && searchPage.ViewModel.SearchText == KeyboardJourneyProbeServer.Keyword);
            }
            Require(ExpectedResult(searchPage), "搜索没有保留唯一影片和目标来源");
            HomeMotion.ApplyPreference(false);
            await LayoutAtClientSizeAsync(shell, 760, 760);
            await UntilAsync(() => titleSearch.Visibility == Visibility.Collapsed && searchInput.Text == KeyboardJourneyProbeServer.Keyword);
            var result = Descendants(searchPage).OfType<Button>().FirstOrDefault(button => button.Content is PosterCard { Card.Item.Id: KeyboardJourneyProbeServer.MovieId });
            Control resultTarget;
            if (result is null)
            {
                // ItemsView's item container is the actual navigation target; its Enter invokes the card, never the playback overlay.
                var wall = Get<ItemsView>(searchPage, "CardWall");
                var container = KeyboardJourneyProbeRules.FindResult(Descendants(wall).OfType<ItemContainer>(),
                    item => Descendants(item).OfType<PosterCard>().FirstOrDefault()?.Card?.Item.Id,
                    KeyboardJourneyProbeServer.MovieId);
                Require(container is not null, "实际搜索结果没有可聚焦导航容器");
                resultTarget = container!;
            }
            else resultTarget = result;
            await FocusAsync(resultTarget, "KeyboardJourneyResult");
            await Stage("result-ready", "press Enter to open the selected movie details", _window.Handle, resultTarget,
                () => shell.Pages.Content is DetailPage { IsReady: true });
            var detail = (DetailPage)shell.Pages.Content;
            Require(detail.ViewModel.CurrentItem?.Id == KeyboardJourneyProbeServer.MovieId && actions.Plays == 0, "结果Enter未进详情或触发播放");
            detail.AttachWindow(_window);
            var settingsItem = Get<NavigationViewItem>(shell, "SidebarSettings");
            await LayoutAsync(shell);
            Require(settingsItem is
            {
                IsLoaded: true, Visibility: Visibility.Visible, IsEnabled: true,
                SelectsOnInvoked: false, ActualWidth: > 0, ActualHeight: > 0
            }
                && Get<Grid>(shell, "SidebarHost").Visibility == Visibility.Visible
                && Get<Button>(shell, "SettingsButton").Visibility == Visibility.Collapsed,
                "详情页没有可聚焦的侧栏设置入口");
            await FocusAsync(settingsItem, "KeyboardJourneyOpenSettings");
            await Stage("settings-entry-ready", "press Enter to open settings", _window.Handle, settingsItem,
                () => shell.SettingsRoot is { IsReady: true });
            settingsWindow = Get<SettingsWindow?>(shell, "_settingsWindow")
                ?? throw new InvalidOperationException("触发了设置页内回退，独立窗路径未验证");
            _openingProbeWindows.Add(settingsWindow);
            var settings = shell.SettingsRoot!;
            Require(settingsWindow.IsOpen && ReferenceEquals(settingsWindow.Page, settings)
                && ReferenceEquals(shell.Pages.Content, detail), "设置没有进入独立窗口或替换了详情页");
            await LayoutSettingsAsync(settings);
            var windowRoot = (Grid)Get<Window>(settingsWindow, "_window").Content;
            var caption = windowRoot.Children.OfType<Border>().Single(item => item.Name == "SettingsWindowTitleBar");
            Require(caption.Child is null && Get<Window>(settingsWindow, "_window").Title.Length == 0,
                "正式设置窗口标题栏出现额外标题或内容");
            var searchBox = Get<AutoSuggestBox>(settings, "SettingsSearchBox");
            var content = Get<Grid>(settings, "SettingsContent");
            KeyboardJourneyProbeRules.RequireSettingsLayout(Top(caption, windowRoot) + caption.ActualHeight,
                Top(settings, windowRoot), Top(searchBox, windowRoot), Top(content, windowRoot),
                windowRoot.ActualHeight, searchBox.ActualHeight, content.ActualHeight);
            Require(Left(content, windowRoot) >= Left(searchBox, windowRoot) + searchBox.ActualWidth - 1
                || Top(content, windowRoot) >= Top(searchBox, windowRoot) + searchBox.ActualHeight - 1,
                "设置搜索框与正文重叠");
            await WaitForDiagnosticsFrameAsync();
            await CompositionPlaybackProbe.SaveSettingsScreenAsync(settingsWindow.Handle, windowRoot,
                Path.Combine(_options.Paths.LogDirectory, "keyboard-journey-settings-open-screen.png"));
            await WritePerformanceEvidenceAsync("keyboard-journey-settings-open.json", new
            {
                run,
                process = Environment.ProcessId,
                main = _window.Handle.ToInt64(),
                settings = settingsWindow.Handle.ToInt64(),
                mainWidth = shell.ActualWidth,
                settingsWidth = windowRoot.ActualWidth,
                settingsHeight = windowRoot.ActualHeight,
                captionBottom = Top(caption, windowRoot) + caption.ActualHeight,
                pageTop = Top(settings, windowRoot),
                searchTop = Top(searchBox, windowRoot),
                contentTop = Top(content, windowRoot),
                priorPage = shell.Pages.Content.GetType().Name,
                trigger = settingsItem.Name,
                manualPromptInserted = false,
                plays = actions.Plays
            });
            if (manual)
            {
                var settingsFrameworkWindow = Get<Window>(settingsWindow, "_window");
                settingsPromptHost = settingsFrameworkWindow.Content as Grid
                    ?? throw new InvalidOperationException("手动设置窗口缺少实际内容");
                Require(settingsPromptHost.RowDefinitions.Count == 2, "手动设置提示需要正式标题栏与正文两行");
                settingsPrompt = new KeyboardManualPrompt(CancelManual);
                settingsOriginalRows = settingsPromptHost.Children.OfType<FrameworkElement>()
                    .Select(element => (element, Grid.GetRow(element))).ToList();
                // 保持原 Window.Content、标题栏与 Frame；只在两行之间插入工具提示，不触发整树卸载/自动重新聚焦。
                settingsPromptHost.RowDefinitions.Insert(1, new RowDefinition { Height = GridLength.Auto });
                foreach (var (element, row) in settingsOriginalRows)
                    if (row >= 1) Grid.SetRow(element, row + 1);
                Grid.SetRow(settingsPrompt.Surface, 1);
                settingsPromptHost.Children.Add(settingsPrompt.Surface);
            }
            await LayoutAsync(settings);
            var settingsSearch = Get<AutoSuggestBox>(settings, "SettingsSearchBox");
            await FocusAsync(settingsSearch, "KeyboardJourneySettingsSearch");
            var tabSequence = new KeyboardSettingsTabSequence();
            settingsTabs = tabSequence;
            var tabGeneration = ++settingsTabGeneration;
            settingsTabWitness = (_, args) =>
            {
                var tab = args.Key == VirtualKey.Tab;
                if (!tab || stageKeys is null || Native.GetForegroundWindow() != settingsWindow.Handle || !IsWithin(settings)) return;
                var shift = Native.ShiftHeld;
                var control = Native.CtrlHeld;
                var alt = Native.AltHeld;
                var repeated = args.KeyStatus.WasKeyDown;
                var wasInSearch = IsWithin(settingsSearch);
                // PreviewKeyDown先于原生Tab导航；下一UI回调只读取焦点，不模拟按键或程序搬焦点。
                settings.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    if (cancelled.IsCancellationRequested || tabGeneration != settingsTabGeneration
                        || stageKeys is null || Native.GetForegroundWindow() != settingsWindow.Handle || !IsWithin(settings)) return;
                    var nowInSearch = IsWithin(settingsSearch);
                    tabSequence.Observe(tab, shift, control, alt, repeated, wasInSearch, nowInSearch);
                    settingsTabObservations.Add(new { shift, control, alt, repeated, wasInSearch, nowInSearch, steps = tabSequence.Steps });
                    Read("settings-tab-observed", settingsWindow.Handle);
                });
            };
            settingsTabWitnessHost = settings;
            settingsTabWitnessHost.AddHandler(UIElement.PreviewKeyDownEvent, settingsTabWitness, handledEventsToo: true);
            try
            {
                await Stage("settings-ready", "press Tab then Shift+Tab to return to the settings search field", settingsWindow.Handle, settingsSearch,
                    () => tabSequence.Complete && IsWithin(settingsSearch));
            }
            finally
            {
                ++settingsTabGeneration;
                settingsTabWitnessHost.RemoveHandler(UIElement.PreviewKeyDownEvent, settingsTabWitness);
                settingsTabWitnessHost = null;
                settingsTabWitness = null;
            }
            RequireFocus(settingsSearch);
            await CompositionPlaybackProbe.SaveSettingsScreenAsync(settingsWindow.Handle, windowRoot,
                Path.Combine(_options.Paths.LogDirectory, "keyboard-journey-settings-760-screen.png"));
            await Stage("settings-close-ready", "press Alt+F4 to hide the settings window", settingsWindow.Handle, settingsSearch,
                () => !settingsWindow.IsOpen);
            Require(ReferenceEquals(shell.Pages.Content, detail), "关闭设置改变了详情主体");
            _window.Activate();
            var back = Get<Button>(shell, "BackButton");
            await FocusAsync(back, "KeyboardJourneyBack");
            await Stage("back-ready", "press Alt+Left to return to search", _window.Handle, back,
                () => shell.Pages.Content is LibraryPage restored && restored.SearchState.IsSearch && restored.ViewModel.IsReady);
            var restoredSearch = (LibraryPage)shell.Pages.Content;
            var restoredInput = Get<AutoSuggestBox>(restoredSearch, "SearchInput");
            await UntilAsync(() => titleSearch.Visibility == Visibility.Collapsed && restoredInput.Text == KeyboardJourneyProbeServer.Keyword);
            KeyboardJourneyProbeRules.RequireFinal(restoredInput.Text,
                ExpectedResult(restoredSearch),
                actions.Plays, server.AuthenticationPosts, server.RejectedWrites);
            await SaveProbeScreenAsync("keyboard-journey-return-760-screen.png");
            WriteStage("complete", "completed", _window.Handle);
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested)
        {
            WriteStage("cancelled", "cancelled", settingsWindow?.Handle ?? _window.Handle);
            throw;
        }
        finally
        {
            settingsWindow?.Hide();
            ++settingsTabGeneration;
            if (settingsTabWitness is not null) settingsTabWitnessHost?.RemoveHandler(UIElement.PreviewKeyDownEvent, settingsTabWitness);
            if (settingsPromptHost is not null && settingsPrompt is not null && settingsOriginalRows is not null)
            {
                settingsPromptHost.Children.Remove(settingsPrompt.Surface);
                settingsPromptHost.RowDefinitions.RemoveAt(1);
                foreach (var (element, row) in settingsOriginalRows) Grid.SetRow(element, row);
            }
            Call(shell, "StopMoviePilotMonitoring");
            Get<BrowsePresentation>(shell, "_browsePresentation").Stop();
            (shell.Pages.Content as IShellContent)?.Release();
            shell.SignInRoot.Detach();
            Field(shell, "_window", null);
            if (manualHost is not null)
            {
                manualHost.Children.Remove(shell);
                Grid.SetRow(shell, 0);
                _root.Children.Remove(manualHost);
            }
            else _root.Children.Remove(shell);
            shell.PlayerRoot.Detach();
            shell.PlayerRoot.Shutdown();
            await idle.ShutdownAsync();
            _window.TopMost = topMost;
            _window.PlaybackTitleBar = false;
            _window.SetTitleBarHoles();
            originalMotion.Restore();
        }

        static bool ExpectedResult(LibraryPage page)
        {
            var cards = page.ViewModel.Cards;
            var card = cards.Count == 1 ? cards[0] : null;
            return KeyboardJourneyProbeRules.ExpectedResult(cards.Count, card?.Item.Id, card?.Scope?.Connection.ApiBase.Host);
        }
        bool IsWithin(DependencyObject target)
        {
            for (var focus = FocusManager.GetFocusedElement(target is FrameworkElement frame ? frame.XamlRoot : shell.XamlRoot) as DependencyObject;
                focus is not null; focus = VisualTreeHelper.GetParent(focus))
                if (ReferenceEquals(focus, target)) return true;
            return false;
        }
        bool AccountPopupPresent()
        {
            var body = Get<FrameworkElement>(shell, "AccountMenuBody");
            return VisualTreeHelper.GetOpenPopupsForXamlRoot(shell.XamlRoot)
                .Any(popup => popup.Child is DependencyObject child && Descendants(child).Any(node => ReferenceEquals(node, body)));
        }
        void RequireFocus(FrameworkElement target)
        {
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(target) ?? throw new InvalidOperationException("缺少自动化peer");
            try { KeyboardJourneyProbeRules.RequireFocus(peer.GetName(), peer.GetAutomationControlType().ToString(), IsWithin(target)); }
            catch (InvalidOperationException error)
            {
                var actual = FocusManager.GetFocusedElement(target.XamlRoot) as FrameworkElement;
                var bounds = target.TransformToVisual(target.XamlRoot.Content).TransformBounds(new Windows.Foundation.Rect(0, 0, target.ActualWidth, target.ActualHeight));
                throw new InvalidOperationException($"{error.Message}：target={target.Name}/{AutomationProperties.GetAutomationId(target)}，"
                    + $"name={peer.GetName()} role={peer.GetAutomationControlType()}，focus={actual?.Name}/{actual?.GetType().Name}，"
                    + $"within={IsWithin(target)} visible={target.Visibility} bounds={bounds.X:0.#},{bounds.Y:0.#},{bounds.Width:0.#},{bounds.Height:0.#}", error);
            }
            if (target is AutoSuggestBox)
            {
                var input = Descendants(target).OfType<TextBox>().SingleOrDefault(box => box.Name == "TextBox")
                    ?? throw new InvalidOperationException("搜索控件缺少实际原生输入层");
                var inputPeer = FrameworkElementAutomationPeer.CreatePeerForElement(input)
                    ?? throw new InvalidOperationException("搜索输入层缺少自动化peer");
                KeyboardJourneyProbeRules.RequireName(inputPeer.GetName(), peer.GetName());
            }
        }
        async Task FocusAsync(Control target, string id)
        {
            AutomationProperties.SetAutomationId(target, id);
            await LayoutAsync(target);
            for (var attempt = 0; attempt < 40; attempt++)
            {
                cancelled.Token.ThrowIfCancellationRequested();
                target.Focus(FocusState.Keyboard);
                await Task.Delay(50, cancelled.Token);
                if (IsWithin(target)) break;
            }
            RequireFocus(target);
            if (id == "KeyboardJourneyAddress")
                KeyboardJourneyProbeRules.RequireName(FrameworkElementAutomationPeer.CreatePeerForElement(target)!.GetName(), "服务器地址");
        }
        async Task Stage(string stage, string input, IntPtr hwnd, FrameworkElement target, Func<bool> ready)
        {
            var before = keys;
            var activePrompt = settingsWindow?.IsOpen == true ? settingsPrompt : prompt;
            activePrompt?.Show(stage, resumeFromSearch, resumeFromResult);
            if (activePrompt is not null)
            {
                await LayoutAsync(activePrompt.Surface);
                KeyboardJourneyProbeRules.RequireVisiblePrompt(activePrompt.ReadGeometry());
            }
            var settingsStage = stage is "settings-ready" or "settings-close-ready";
            FrameworkElement host = settingsStage ? shell.SettingsRoot ?? throw new InvalidOperationException("设置窗已关闭")
                : stage == "source-ready" ? accountMenuBody : shell;
            var root = host.XamlRoot;
            Require(root is not null && ReferenceEquals(target.XamlRoot, root) && IsWithin(target), "键盘阶段起始焦点已变化");
            var observed = new KeyboardJourneyPresses(stage, hwnd);
            // 系统组合键可能直接由窗口或加速键处理。只在目标窗口当前内容岛观察，不接管消息。
            Microsoft.UI.Input.InputKeyboardSource? system = null;
            if (stage is "settings-close-ready" or "back-ready")
                system = Microsoft.UI.Input.InputKeyboardSource.GetForIsland(root!.ContentIsland)
                    ?? throw new InvalidOperationException("目标窗口没有系统组合键输入源");
            void Observe(VirtualKey key, bool repeated)
            {
                if (!ReferenceEquals(stageKeys, observed) || cancelled.IsCancellationRequested
                    || key is not (VirtualKey.Enter or VirtualKey.Tab or VirtualKey.F4 or VirtualKey.Left)) return;
                var source = settingsStage ? settingsWindow?.Handle ?? 0 : _window.Handle;
                var origin = stage == "settings-ready" && observed.Count == 1 ? host : target;
                var focused = origin.IsLoaded && ReferenceEquals(origin.XamlRoot, root) && ReferenceEquals(host.XamlRoot, root) && IsWithin(origin);
                if (!observed.Observe(key.ToString(), source, Native.GetForegroundWindow(), focused,
                    Native.ShiftHeld, Native.CtrlHeld, Native.AltHeld, repeated)) return;
                keyWindow = source;
                lastKey = key.ToString();
                keys++;
            }
            KeyEventHandler witness = (_, args) => Observe(args.Key, args.KeyStatus.WasKeyDown);
            void SystemKey(Microsoft.UI.Input.InputKeyboardSource sender, Microsoft.UI.Input.KeyEventArgs args) =>
                Observe(args.VirtualKey, args.KeyStatus.WasKeyDown);
            keyWindow = 0;
            keyTarget = AutomationProperties.GetAutomationId(target);
            lastKey = "";
            if (system is not null) system.SystemKeyDown += SystemKey;
            else host.AddHandler(UIElement.PreviewKeyDownEvent, witness, handledEventsToo: true);
            try
            {
                stageKeys = observed;
                WriteStage(stage, input, hwnd);
                var waits = (manual ? KeyboardJourneyProbeRules.ManualStageMilliseconds : KeyboardJourneyProbeRules.AutomaticStageMilliseconds) / 50;
                for (var attempt = 0; attempt < waits; attempt++)
                {
                    cancelled.Token.ThrowIfCancellationRequested();
                    if (observed.Invalid || !observed.Complete && (stage is "settings-close-ready" or "back-ready") && ready())
                    {
                        Read(stage + "-invalid", hwnd);
                        throw new InvalidOperationException("未收到目标窗口和焦点上的正确首按：" + stage);
                    }
                    if (observed.Complete && ready())
                    {
                        KeyboardJourneyProbeRules.RequireKeyProgress(before, keys);
                        Read(stage + "-passed", hwnd);
                        return;
                    }
                    await Task.Delay(50, cancelled.Token);
                }
                Read(stage + "-timeout", hwnd);
                throw new TimeoutException("未完成真实键盘阶段：" + stage);
            }
            finally
            {
                stageKeys = null;
                if (system is not null) system.SystemKeyDown -= SystemKey;
                else host.RemoveHandler(UIElement.PreviewKeyDownEvent, witness);
            }
        }
        void WriteStage(string stage, string input, IntPtr hwnd)
        {
            prompt?.Show(stage, resumeFromSearch, resumeFromResult);
            settingsPrompt?.Show(stage, resumeFromSearch, resumeFromResult);
            Read(stage, hwnd);
            File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, "keyboard-journey-stage.json"), JsonSerializer.Serialize(new
            {
                stage,
                input = stage == "password-ready" ? "使用屏内匿名口令并按 Enter"
                    : manual ? KeyboardJourneyProbeRules.ManualInstruction(stage, resumeFromSearch, resumeFromResult) : input,
                process = Environment.ProcessId,
                hwnd = hwnd.ToInt64(),
                run,
                keys,
                manual,
                resumedFromSearch = resumeFromSearch,
                resumedFromResult = resumeFromResult,
                seededIdentity = resumeFromAnonymousSeed,
                seededSearch = resumeFromResult,
                physicalInputRequired = true
            }));
        }
        void Read(string stage, IntPtr hwnd)
        {
            var focus = FocusManager.GetFocusedElement(shell.SettingsRoot?.XamlRoot ?? shell.XamlRoot) as FrameworkElement;
            var peer = focus is null ? null : FrameworkElementAutomationPeer.CreatePeerForElement(focus);
            snapshot.Add(new
            {
                stage,
                process = Environment.ProcessId,
                hwnd = hwnd.ToInt64(),
                run,
                keys,
                lastKey,
                keyTarget,
                keyWindow = keyWindow.ToInt64(),
                stageKeys = stageKeys?.Count,
                stageKeyValid = stageKeys?.Complete,
                page = shell.Pages.Content?.GetType().Name,
                source = fixture.Session.IsSignedIn ? fixture.Session.Capture().Connection.ApiBase.Host : null,
                focus = focus?.Name,
                automationId = focus is null ? null : AutomationProperties.GetAutomationId(focus),
                automationName = peer?.GetName(),
                role = peer?.GetAutomationControlType().ToString(),
                programmaticFocus = true,
                physicalKeysObserved = keys > 0,
                narratorTested = false,
                resumedFromSearch = resumeFromSearch,
                resumedFromResult = resumeFromResult,
                seededIdentity = resumeFromAnonymousSeed,
                seededSearch = resumeFromResult,
                cancelSource,
                promptGeometry = (settingsWindow?.IsOpen == true ? settingsPrompt : prompt)?.ReadGeometry(),
                settingsTabSequence = settingsTabs?.Steps,
                settingsTabKeys = settingsTabObservations.ToArray(),
                plays = actions.Plays,
                server.AuthenticationPosts,
                server.RejectedWrites
            });
            File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, "keyboard-journey-receipt.json"), JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
        }
        void CancelManual(string source)
        {
            cancelSource ??= source;
            Read("cancel-requested", settingsWindow?.IsOpen == true ? settingsWindow.Handle : _window.Handle);
            cancelled.Cancel();
        }
    }

    private sealed class KeyboardJourneyServices(IServiceProvider core, IServiceProvider supplemental, IShellActions actions) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IShellActions) ? actions : supplemental.GetService(serviceType) ?? core.GetService(serviceType);
    }

    private sealed class KeyboardJourneyActions(ShellPage shell) : IShellActions
    {
        private IShellActions Navigation => shell;
        internal int Plays { get; private set; }
        public void OpenItem(EmbyItem item)
        {
            if (item.Type != EmbyItemType.Movie) throw new InvalidOperationException("键盘夹具只打开影片详情");
            Navigation.OpenItem(item);
        }
        public Task PlayAsync(EmbyItem item, EmbyItem? parent = null, PlaybackChoice? choice = null, IReadOnlyList<EmbyItem>? episodes = null)
        { Plays++; throw new InvalidOperationException("键盘夹具禁止播放"); }
        public void Notify(string message, InfoBarSeverity severity = InfoBarSeverity.Informational) => Navigation.Notify(message, severity);
        public void ReportMarkedWatched(EmbyItem item) => throw new InvalidOperationException("键盘夹具禁止写入");
        public void RefreshFavorites(EmbyItem? changed = null) => Navigation.RefreshFavorites(changed);
        public bool TryOpenLibrary(string id, EmbySessionScope? source = null) => Navigation.TryOpenLibrary(id, source);
        public void OpenGenre(string genre, EmbySessionScope? source = null) => Navigation.OpenGenre(genre, source);
        public void OpenRow(HomeLayout.HomeRowTarget target, EmbySessionScope? source = null) => Navigation.OpenRow(target, source);
        public void OpenSignIn(ServerProfile? server = null, bool newAccount = false) => Navigation.OpenSignIn(server, newAccount);
        public Task SwitchProfileAsync(ServerProfile server, AccountProfile? account) => Navigation.SwitchProfileAsync(server, account);
        public void SetTitleStrip(TitleStrip strip) => Navigation.SetTitleStrip(strip);
        public bool MoviePilotEnabled => false;
        public bool AniBtEnabled => false;
        public bool MoviePilotMediaManagementEnabled => false;
        public bool MoviePilotSmartReorganizeEnabled => false;
        public event EventHandler? MoviePilotAvailabilityChanged { add { } remove { } }
        public void OpenMoviePilotMedia(MoviePilotMedia media, MoviePilotSubscription? subscription = null) => throw new InvalidOperationException("键盘夹具不打开MP");
        public void SearchMoviePilotVersions(EmbyItem item) => throw new InvalidOperationException("键盘夹具不查询MP");
        public void SearchAniBtVersions(EmbyItem item) => throw new InvalidOperationException("键盘夹具不查询AniBT");
        public void ShowMoviePilotReorganize(MoviePilotTransferContext context) => throw new InvalidOperationException("键盘夹具禁止写入");
        public void ShowMoviePilotHistoryAction(EmbySessionScope scope, EmbyItem item, MoviePilotHistoryAction action) => throw new InvalidOperationException("键盘夹具禁止写入");
        public void ShowAniBtScrape(EmbySessionScope scope, EmbyItem item) => throw new InvalidOperationException("键盘夹具禁止写入");
        public void ShowMissingEpisodes(EmbyItem item, IReadOnlyList<EmbyItem> missing) => throw new InvalidOperationException("键盘夹具不打开缺集");
    }
}
