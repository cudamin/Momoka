using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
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
