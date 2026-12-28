using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Views;
using Momoka.Theming;
using Momoka.Updates;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task UpdateBannerAsync(bool checkFocus)
    {
        using var fixture = CreateFixture();
        var feed = new UpdateProbeFeed();
        using var updates = new UpdateClient(feed);
        var fonts = new FontLibrary();
        Field(fonts, "_scan", Task.FromResult(FontCatalogue.Empty));
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("更新探针禁止播放"),
            new PlaybackPlanner(fixture.Settings, new ShaderGroupResolver(fixture.Settings.Shaders)), allowPlayback: false);
        using var extra = new ServiceCollection().AddSingleton(updates).AddSingleton<Platform.ISystemLauncher>(feed)
            .AddSingleton(new ShaderStaging(fixture.Settings)).AddSingleton(fonts).AddSingleton(playback)
            .AddSingleton(new AudioDeviceCatalogue(() => null))
            .AddSingleton(new MoviePilotCredentials(PassthroughSecretProtector.Instance)).BuildServiceProvider();
        var shell = new ShellPage();
        var services = new KeyboardJourneyServices(fixture.Services, extra, shell);
        shell.Attach(services);
        _root.Children.Add(shell);
        var theme = ThemeHost.Current;
        try
        {
            await shell.StartAsync();
            await LayoutAtClientSizeAsync(shell, 1100, 760);
            var bar = Get<InfoBar>(shell, "Toast");
            if (checkFocus)
            {
                await CheckUpdateFocusAsync(shell, bar, feed);
                return;
            }
            await shell.CheckForUpdatesAsync();
            await CheckAsync(bar, "9.8.0", 0);
            await shell.CheckForUpdatesAsync();
            Require(shell.NoticeShown && bar.ActionButton is HyperlinkButton, "重新提示没有链接");
            shell.Notify("普通提示");
            await LayoutAsync(bar);
            Require(bar.Message == "普通提示" && bar.ActionButton is null && bar.Background is SolidColorBrush { Color.A: > 0 },
                "普通提示残留更新链接或亚克力");
            shell.NotifyDanmakuMatchFailed("弹幕未匹配");
            await LayoutAsync(bar);
            Require(bar.Severity == InfoBarSeverity.Warning && bar.Background is AcrylicBrush && bar.ActionButton is null,
                "弹幕提示样式或链接错误");
            await shell.CheckForUpdatesAsync();
            Require(bar.Severity == InfoBarSeverity.Warning && bar.ActionButton is null, "启动更新抢占了警告");
            shell.DismissNotice();
            await UntilAsync(() => bar.IsOpen && bar.ActionButton is HyperlinkButton);
            InvokeButton(Descendants(bar).OfType<Button>().Single(button => button.Name == "CloseButton"));
            await UntilAsync(() => !bar.IsOpen);
            feed.Preview = true;
            await shell.CheckForUpdatesAsync();
            Require(!bar.IsOpen && feed.Urls.Count == 1, "启动误报预发布或关闭触发下载");
            fixture.Settings.Ui.AutoCheckUpdates = false;
            var requests = feed.Requests;
            await shell.CheckForUpdatesAsync();
            Require(feed.Requests == requests, "关闭启动检查后仍请求发布页");

            shell.Visibility = Visibility.Collapsed;
            ThemeHost.Apply(new UiSettings { AppearanceMode = UiThemes.ModeLight });
            var window = SettingsWindow.TryCreate(_window) ?? throw new InvalidOperationException("设置窗口创建失败");
            _openingProbeWindows.Add(window);
            var real = Get<Window>(window, "_window");
            var presenter = (Microsoft.UI.Windowing.OverlappedPresenter)real.AppWindow.Presenter;
            var wasTopMost = presenter.IsAlwaysOnTop;
            try
            {
                var request = new SettingsRequest(services, "关于");
                window.Show(request);
                presenter.IsAlwaysOnTop = true;
                await ResizeSettingsProbeWindowAsync(real, 760, 900);
                var page = window.Page ?? throw new InvalidOperationException("设置页未导航");
                await LayoutSettingsAsync(page, "关于");
                var check = SettingsControl<Button>(page, "检查新版本，检查更新");
                var update = Get<InfoBar>(page, "UpdateToast");
                Require(update.ActualTheme == ElementTheme.Light, "更新横幅未使用设置窗口的浅色主题");
                InvokeButton(check);
                await UntilAsync(() => update.IsOpen && update.ActionButton is HyperlinkButton);
                window.Hide();
                Require(!update.IsOpen && update.ActionButton is null, "隐藏后仍有旧下载链接");
                window.Show(request);
                await LayoutSettingsAsync(page, "关于");
                check = SettingsControl<Button>(page, "检查新版本，检查更新");
                var delayed = feed.Delay = new(TaskCreationOptions.RunContinuationsAsynchronously);
                requests = feed.Requests;
                InvokeButton(check);
                InvokeButton(check);
                await UntilAsync(() => feed.Requests > requests);
                Require(feed.Requests == requests + 1 && !update.IsOpen, "重复请求或提前展示旧结果");
                window.Hide();
                Require(feed.DelayedToken.IsCancellationRequested, "隐藏设置窗口未取消检查");
                feed.Delay = null;
                window.Show(request);
                await LayoutSettingsAsync(page, "关于");
                check = SettingsControl<Button>(page, "检查新版本，检查更新");
                check.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.65, AnimationDesired = false });
                await LayoutAsync(check);
                InvokeButton(check);
                await UntilAsync(() => update.IsOpen);
                delayed.SetResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
                await CheckAsync(update, "9.9.0", 1, window);
            }
            finally
            {
                window.Hide();
                presenter.IsAlwaysOnTop = wasTopMost;
                real.Content = null;
            }
        }
        finally
        {
            ThemeHost.Apply(theme);
            Call(shell, "StopMoviePilotMonitoring");
            shell.Favorites.Dispose();
            RemoveProbeShell(shell);
            ResizeInspect(1420, 980);
            await playback.ShutdownAsync();
        }

        async Task CheckAsync(InfoBar bar, string version, int previous, SettingsWindow? window = null)
        {
            await UntilAsync(() => bar.IsOpen && bar.ActionButton is HyperlinkButton && bar.Opacity == 1);
            var link = (HyperlinkButton)bar.ActionButton;
            await LayoutAsync(link);
            var backdrop = Descendants(bar).OfType<Border>().Single(b => b.Name == "ContentRoot");
            Require(bar.Severity == InfoBarSeverity.Informational && bar.Background is AcrylicBrush
                && backdrop.Background is SolidColorBrush { Color.A: 0 } && bar.Message.Contains(version, StringComparison.Ordinal)
                && bar.Message.Contains(AppIdentity.Version, StringComparison.Ordinal) && (!feed.Preview || bar.Message.Contains("预发布", StringComparison.Ordinal))
                && Equals(link.Content, "打开下载页") && link.NavigateUri is null
                && feed.Urls.Count == previous, "更新横幅内容、焦点或跳转时机错误：" + bar.Message);
            await WaitForDiagnosticsFrameAsync();
            if (window is null) await SaveProbeScreenAsync("update-startup-screen.png");
            else await CompositionPlaybackProbe.SaveSettingsScreenAsync(window.Handle, (FrameworkElement)Get<Window>(window, "_window").Content,
                Path.Combine(_options.Paths.LogDirectory, "update-settings-screen.png"));
            Require(link.Focus(FocusState.Keyboard), "下载链接无法获得键盘焦点");
            if (previous == 0)
            {
                feed.FailNextOpen = true;
                InvokeHyperlink(link);
                await UntilAsync(() => bar.Message.Contains("重试", StringComparison.Ordinal));
                Require(bar.IsOpen && bar.ActionButton == link, "打开失败后不能重试");
            }
            InvokeHyperlink(link);
            await UntilAsync(() => !bar.IsOpen);
            Require(bar.ActionButton is null && feed.Urls.Count == previous + 1 && feed.Urls[^1] == feed.Page,
                "下载链接次数或版本错误，或关闭后未清理链接");
        }
    }

    // 在匿名登录页和下载链接之间转移键盘焦点。只观察生产计时器，不向桌面发送按键。
    private async Task CheckUpdateFocusAsync(ShellPage shell, InfoBar bar, UpdateProbeFeed feed)
    {
        // 发现服务器按钮会在键盘聚焦时弹出提示，选用无提示的连接按钮，只聚焦不执行命令。
        var origin = Descendants(shell).OfType<Button>().Single(x => AutomationProperties.GetAutomationId(x) == "SignInConnectButton");
        var timer = Get<DispatcherTimer>(shell, "_toast");
        var elapsed = Stopwatch.StartNew();
        var trace = new List<object>();
        var timing = new UpdateFocusProbeEvidence();
        // 观察岛内控件焦点，不抢桌面前台。前台状态必须保持不变，实际 Tab 导航另验。
        var startedInForeground = Interop.Native.GetForegroundWindow() == _window!.Handle;
        var hovered = false;
        bar.GotFocus += Got;
        bar.LostFocus += Lost;
        bar.PointerEntered += Entered;
        bar.Closed += Closed;
        timer.Tick += Tick;
        try
        {
            Require(!bar.IsOpen && !timer.IsEnabled && timer.Interval == TimeSpan.FromSeconds(6)
                && origin.Focus(FocusState.Keyboard), "未能从登录页按钮开始六秒计时检查");
            await UntilAsync(() => Focused(origin));
            await shell.CheckForUpdatesAsync();
            await UntilAsync(() => bar.IsOpen && bar.ActionButton is HyperlinkButton { IsLoaded: true } && bar.Opacity == 1);
            var link = (HyperlinkButton)bar.ActionButton;
            Require(timer.IsEnabled && link.IsTabStop && bar.Message.Contains("9.8.0", StringComparison.Ordinal)
                && AutomationProperties.GetAutomationId(link) == "OpenUpdateDownload" && link.Focus(FocusState.Keyboard),
                "匿名更新下载链接未在计时中获得焦点");
            await UntilAsync(() => Focused(link) && timing.Got >= 0);
            while (elapsed.Elapsed.TotalMilliseconds - timing.Got < 6500)
            {
                Observe(link);
                Require(!timer.IsEnabled && shell.NoticeShown && bar.ActionButton == link && timing.Lost < 0 && timing.Tick < 0,
                    "键盘聚焦时更新横幅没有持续停表");
                await Task.Delay(50);
            }
            await SaveProbeScreenAsync("update-focus-held-screen.png");
            Observe(link);
            Require(origin.Focus(FocusState.Keyboard), "下载链接无法交还焦点");
            await UntilAsync(() => Focused(origin) && timing.Lost >= 0);
            Require(timer.IsEnabled && timing.Lost - timing.Got > 6000, "离开更新横幅后未重新启动倒计时");
            while (bar.IsOpen && elapsed.Elapsed.TotalMilliseconds - timing.Lost < 9500)
            {
                Observe(origin);
                Require(bar.ActionButton == link && (timer.IsEnabled || timing.Tick >= 0), "离焦后倒计时中断或链接被替换");
                await Task.Delay(50);
            }
            Observe(origin);
            timing.Validate();
            Require(!bar.IsOpen && !timer.IsEnabled && bar.ActionButton is null, "自动关闭后仍有计时或残留链接");
            await SaveProbeScreenAsync("update-focus-closed-screen.png");
        }
        finally
        {
            timer.Tick -= Tick;
            bar.GotFocus -= Got;
            bar.LostFocus -= Lost;
            bar.PointerEntered -= Entered;
            bar.Closed -= Closed;
            await WritePerformanceEvidenceAsync("update-focus-timing.json", new
            {
                input = "FocusState.Keyboard",
                startedInForeground,
                timing,
                hovered,
                feed.Requests,
                launches = feed.Urls.Count,
                trace
            });
        }

        void Got(object sender, RoutedEventArgs args) => timing.Focus(elapsed.Elapsed.TotalMilliseconds);
        void Lost(object sender, RoutedEventArgs args) => timing.Blur(elapsed.Elapsed.TotalMilliseconds);
        void Entered(object sender, PointerRoutedEventArgs args) => hovered = true;
        void Tick(object? sender, object args) => timing.Fire(elapsed.Elapsed.TotalMilliseconds);
        void Closed(InfoBar sender, InfoBarClosedEventArgs args) =>
            timing.Close(elapsed.Elapsed.TotalMilliseconds, args.Reason == InfoBarCloseReason.Programmatic);
        bool Focused(Control control) => control.FocusState == FocusState.Keyboard
            && ReferenceEquals(FocusManager.GetFocusedElement(shell.XamlRoot), control);
        void Observe(Control control)
        {
            var focused = Focused(control);
            var foreground = Interop.Native.GetForegroundWindow() == _window!.Handle;
            var popups = OpenProbePopups().Length;
            trace.Add(new { ms = elapsed.Elapsed.TotalMilliseconds, focused, foreground, popups, timer.IsEnabled, bar.IsOpen });
            Require(focused && foreground == startedInForeground && !hovered && popups == 0 && feed.Urls.Count == 0,
                $"更新横幅计时受到干扰：焦点 {focused}，前台 {foreground}，悬停 {hovered}，浮层 {popups}，跳转 {feed.Urls.Count}");
        }
    }

    // 只替换外部发布源和系统浏览器，实际解析、版本选择、窗口与控件都走生产路径。
    private sealed class UpdateProbeFeed : HttpMessageHandler, Platform.ISystemLauncher
    {
        internal TaskCompletionSource<HttpResponseMessage>? Delay { get; set; }
        internal CancellationToken DelayedToken { get; private set; }
        internal bool Preview { get; set; }
        internal bool FailNextOpen { get; set; }
        internal int Requests { get; private set; }
        internal List<string> Urls { get; } = [];
        internal string Page => "https://github.com/cudamin/Momoka/releases/tag/" + (Preview ? "v9.9.0-beta.1" : "v9.8.0");

        public void OpenFolder(string path) => throw new InvalidOperationException("更新探针禁止打开目录");
        public void OpenUrl(string url)
        {
            if (!FailNextOpen) { Urls.Add(url); return; }
            FailNextOpen = false;
            throw new InvalidOperationException("模拟浏览器不可用");
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            if (Delay is not null)
            {
                DelayedToken = cancellationToken;
                return Delay.Task;
            }
            if (request.RequestUri == UpdateClient.ReleasesEndpoint)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"""<feed xmlns="http://www.w3.org/2005/Atom"><entry><link rel="alternate" href="{Page}"/></entry></feed>""")
                });
            Require(request.RequestUri == UpdateClient.OfficialEndpoint, "意外的更新请求");
            return Task.FromResult(Preview ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = new HttpRequestMessage(HttpMethod.Get, Page) });
        }
    }

    private async Task StartupInputAsync()
    {
        var motion = HomeMotion.PreferenceEnabled;
        var savedTheme = ThemeHost.Current;
        using var fixture = await CreateFixture().SelectDefaultAsync();
        // 先消费恢复账号时随附的一次性目录，让本次启动确实需要读取目录。
        await SourceLibraries.LoadAsync(fixture.Session, CancellationToken.None);
        var directory = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Transport.Reply = (request, token) => request.RequestUri!.AbsolutePath.EndsWith("/Views", StringComparison.Ordinal)
            ? directory.Task.WaitAsync(token) : Task.FromResult(FakeTransport.Standard(request));
        ResizeProbeClient(1120, 760);
        var icon = new StartupIconView();
        var markBefore = Get<Image>(icon, "Mark");
        var opened = false;
        markBefore.ImageOpened += (_, _) => opened = true;
        _root.Children.Add(icon);
        Windows.Foundation.Point firstCenter;
        try
        {
            Require(await icon.WaitForFrameAsync(), "图标阶段未提交解码后的首帧");
            Require(opened, "图标尚未打开就开始创建外壳，首帧会只剩底色");
            firstCenter = Center(markBefore);
            Require(_root.Children.Count == 1 && icon.Content is Grid { Children.Count: 2 } grid
                && grid.Children[0] is WelcomeBackdrop && ReferenceEquals(grid.Children[1], markBefore)
                && HasWelcomeLight(icon, savedTheme)
                && Math.Abs(firstCenter.X - _root.ActualWidth / 2) <= 1
                && Math.Abs(firstCenter.Y - _root.ActualHeight / 2) <= 1,
                "首帧应只有登录光幕和居中图标");
            await SaveProbeScreenAsync("startup-icon.png");
        }
        finally { _root.Children.Remove(icon); }

        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        HomeMotion.ApplyPreference(true);
        shell.ShowStartup(icon.Source);
        _root.Children.Add(shell);
        try
        {
            var startup = shell.StartAsync();
            // 宽窗的入口是居中的搜索框。加载期间再切到窄窗，验证两种入口都受启动层保护。
            var wide = Get<AutoSuggestBox>(shell, "TitleSearchBox");
            var search = Get<Button>(shell, "SearchButton");
            await UntilAsync(() => wide.Visibility == Visibility.Visible && wide.ActualWidth > 0
                && search.Visibility == Visibility.Collapsed && Math.Abs(shell.ActualWidth - 1120) < 1);
            await LayoutAsync(shell);
            Require(!startup.IsCompleted && shell.Pages.Content is null, "未停在首屏目录读取期间");
            var cover = Get<Grid>(shell, "StartupCover");
            var content = Get<Grid>(shell, "ShellContent");
            var view = (StartupIconView)cover.Children.Single();
            var mark = Get<Image>(view, "Mark");
            var nextCenter = Center(mark);
            Require(ReferenceEquals(mark.Source, icon.Source) && HasWelcomeLight(view, savedTheme)
                && Math.Abs(firstCenter.X - nextCenter.X) <= 1 && Math.Abs(firstCenter.Y - nextCenter.Y) <= 1,
                $"加载时未原位保留首帧图标与光幕 {firstCenter} → {nextCenter}");

            RequireBlocked(wide);
            await LayoutAsync(shell);
            Require(content.Opacity == 0 && !content.IsHitTestVisible && cover.Opacity == 1,
                "加载中的外壳会从半透明画布下透出来或接走点击");
            await SaveProbeScreenAsync("startup-static.png");
            foreach (var theme in UiThemes.All.Append(UiThemes.System(false)))
            {
                // 直接传 system 色板会重读本机的深浅。用应用的固定外观模式覆盖两种有效状态。
                if (theme.FollowsSystem)
                    ThemeHost.Apply(new UiSettings
                    {
                        Theme = theme.Id,
                        AppearanceMode = theme.IsDark ? UiThemes.ModeDark : UiThemes.ModeLight,
                        TransparencyEffects = ThemeHost.TransparencyEnabled
                    });
                else ThemeHost.Apply(theme);
                await LayoutAsync(cover);
                Require(cover.ActualTheme == (theme.IsDark ? ElementTheme.Dark : ElementTheme.Light)
                    && HasWelcomeLight(view, theme) && Center(mark) == nextCenter && cover.Opacity == 1
                    && !CanSearch(wide), $"切换 {theme.Id} 后登录光幕、图标或输入保护错误");
                await SaveProbeScreenAsync($"startup-{theme.Id}-{(theme.IsDark ? "dark" : "light")}.png");
            }
            ThemeHost.Apply(savedTheme);
            HomeMotion.ApplyPreference(false);
            await LayoutAsync(cover);
            Require(Center(mark) == nextCenter && cover.Opacity == 1 && !CanSearch(wide), "关动画改变了启动画面或输入保护");
            ResizeProbeClient(680, 760);
            await UntilAsync(() => wide.Visibility == Visibility.Collapsed && search.Visibility == Visibility.Visible
                && search.ActualWidth > 0 && Math.Abs(shell.ActualWidth - 680) < 1);
            await LayoutAsync(shell);
            RequireBlocked(search);
            await SaveProbeScreenAsync("startup-narrow-screen.png");
            HomeMotion.ApplyPreference(true);
            directory.SetResult(Items(0, 0));
            await startup;
            await UntilAsync(() => shell.ActiveContentReady);
            Require(shell.Pages.Content is HomePage && !shell.Pages.CanGoBack,
                $"目录返回后页面={shell.Pages.Content?.GetType().Name}，应停留主页");
            await UntilAsync(() => CanSearch(search));
            Require(cover.Visibility == Visibility.Collapsed && cover.Children.Count == 0
                && content.Opacity == 1 && content.IsHitTestVisible, "启动层没有清理或首页尚未恢复");
            Invoke(search);
            await UntilAsync(() => shell.Pages.Content is LibraryPage page && shell.Pages.CanGoBack
                && page.SearchState.IsSearch && page.SearchState.BoxShown && shell.ActiveContentReady);
            if (shell.Pages.Content is not LibraryPage results)
                throw new InvalidOperationException("首屏进入的搜索页在输入前离开");
            var input = Get<AutoSuggestBox>(results, "SearchInput");
            await LayoutAsync(input);
            Require(CanSearch(input), "首屏搜索进入后，内容区搜索框没有恢复输入");
            await SaveProbeScreenAsync("startup-first-search-screen.png");

            IEnumerable<UIElement> AtCenter(Control entry)
            {
                var center = entry.TransformToVisual(_root).TransformPoint(new(entry.ActualWidth / 2, entry.ActualHeight / 2));
                return VisualTreeHelper.FindElementsInHostCoordinates(center, _root);
            }

            bool CanSearch(Control entry) => entry.IsEnabled && AtCenter(entry).Contains(entry);

            void RequireBlocked(Control entry)
            {
                var hits = AtCenter(entry).ToArray();
                Require(hits.Contains(cover) && !hits.Contains(entry) && !entry.IsEnabled,
                    $"启动画面未接住 {entry.Name} 处的输入");
            }
        }
        finally
        {
            directory.TrySetCanceled();
            HomeMotion.ApplyPreference(motion);
            Call(shell, "StopMoviePilotMonitoring");
            shell.Favorites.Dispose();
            RemoveProbeShell(shell);
            ThemeHost.Apply(savedTheme);
            ResizeInspect(1420, 980);
        }

        Windows.Foundation.Point Center(Image image) => image.TransformToVisual(_root)
            .TransformPoint(new(image.ActualWidth / 2, image.ActualHeight / 2));

        static bool HasWelcomeLight(StartupIconView view, UiTheme theme)
        {
            var backdrop = Get<WelcomeBackdrop>(view, "WelcomeBackground");
            var art = Get<Grid>(backdrop, "WelcomeArt");
            if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast) return art.Opacity == 0;
            var accent = ThemeHost.ToColor(theme.Colors.Accent);
            return art.Opacity == 1 && art.ActualWidth == view.ActualWidth && art.ActualHeight == view.ActualHeight
                && Matches("WelcomeWashBrush", theme.IsDark ? 0.30 : 0.05)
                && Matches("WelcomeBeamBrush", theme.IsDark ? 0.22 : 0.04);

            bool Matches(string name, double peak)
            {
                var brush = Get<RadialGradientBrush>(backdrop, name);
                var color = brush.GradientStops[0].Color;
                return color.R == accent.R && color.G == accent.G && color.B == accent.B
                    && color.A == Math.Round(255 * peak) && brush.GradientStops[^1].Color.A == 0;
            }
        }
    }

    private async Task StartupSignInAsync()
    {
        var motion = HomeMotion.PreferenceEnabled;
        using var fixture = CreateFixture();
        var icon = new StartupIconView();
        icon.Source.UriSource = new Uri("ms-appx:///missing-startup-icon.png");
        _root.Children.Add(icon);
        try
        {
            Require(!await icon.WaitForFrameAsync(), "缺失图标不应当作已提交的首帧");
        }
        finally { _root.Children.Remove(icon); }

        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        try
        {
            HomeMotion.ApplyPreference(false);
            ResizeProbeClient(680, 580);
            shell.ShowStartup(icon.Source);
            _root.Children.Add(shell);
            await shell.StartAsync();
            var cover = Get<Grid>(shell, "StartupCover");
            await UntilAsync(() => cover.Visibility == Visibility.Collapsed && shell.SignInVisible && !shell.SignInBusy);
            var address = Get<TextBox>(shell.SignInRoot, "ServerBox");
            Require(Get<Grid>(shell, "ShellContent").Opacity == 1 && cover.Children.Count == 0
                && address.IsEnabled && address.FocusState != FocusState.Unfocused,
                "无账号且关动画时，启动后未将焦点交给登录表单");
            await SaveProbeScreenAsync("startup-signin.png");
            address.Text = "https://startup.invalid";
            Require(address.Text == "https://startup.invalid", "登录页不能输入地址");
        }
        finally
        {
            HomeMotion.ApplyPreference(motion);
            Call(shell, "StopMoviePilotMonitoring");
            shell.Favorites.Dispose();
            shell.SignInRoot.Detach();
            _root.Children.Remove(shell);
            ResizeInspect(1420, 980);
        }
    }
}
