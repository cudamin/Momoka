using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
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
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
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
            Require(await icon.WaitForFrameAsync(), "仅图标阶段未提交解码后的首帧");
            Require(opened, "图标尚未打开就开始创建外壳，首帧会只剩底色");
            firstCenter = Center(markBefore);
            Require(_root.Children.Count == 1 && icon.Content is Grid { Children.Count: 1 } backdrop
                && ReferenceEquals(backdrop.Children[0], markBefore) && backdrop.Background is SolidColorBrush brush
                && brush.Color == ThemeHost.ToColor(savedTheme.Colors.Window)
                && Math.Abs(firstCenter.X - _root.ActualWidth / 2) <= 1
                && Math.Abs(firstCenter.Y - _root.ActualHeight / 2) <= 1,
                "首帧应只有主题底色和居中图标");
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
            var search = Get<Button>(shell, "SearchButton");
            await UntilAsync(() => search.Visibility == Visibility.Visible && search.ActualWidth > 0);
            await LayoutAsync(shell);
            Require(!startup.IsCompleted && shell.Pages.Content is null, "未停在首屏目录读取期间");
            var mark = Get<Image>(shell, "StartupMark");
            var nextCenter = Center(mark);
            Require(ReferenceEquals(mark.Source, icon.Source) && Math.Abs(firstCenter.X - nextCenter.X) <= 1
                && Math.Abs(firstCenter.Y - nextCenter.Y) <= 1, $"双环未原位复用首帧图标 {firstCenter} → {nextCenter}");

            // 使用控件实际中心做 XAML 命中检查，只有可操作时才调用正式 UIA 入口。
            var exposed = CanSearch();
            if (exposed) InvokeSearch();
            await LayoutAsync(shell);
            var cover = Get<Grid>(shell, "StartupCover");
            var orbit = Get<RotateTransform>(shell, "StartupOrbit");
            if (HomeMotion.AnimationsEnabled)
                await UntilAsync(() => orbit.Angle > 0 && Get<RotateTransform>(shell, "StartupInnerOrbit").Angle < 0);
            await SaveProbeScreenAsync("startup-orbit.png");
            var point = search.TransformToVisual(_root).TransformPoint(new(search.ActualWidth / 2, search.ActualHeight / 2));
            var hits = VisualTreeHelper.FindElementsInHostCoordinates(point, _root).ToArray();
            Require(hits.Contains(cover) && !hits.Contains(search) && !search.IsEnabled,
                "启动画面未接住标题入口处的输入");
            var glow = Get<RadialGradientBrush>(shell, "StartupGlow");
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
                    && glow.GradientStops.Count == 2 && glow.GradientStops[0].Color == ThemeHost.ToColor(theme.Colors.Accent)
                    && !CanSearch(), $"切换 {theme.Id} 后启动光晕或输入保护错误");
                await SaveProbeScreenAsync($"startup-{theme.Id}-{(theme.IsDark ? "dark" : "light")}.png");
            }
            ThemeHost.Apply(savedTheme);
            HomeMotion.ApplyPreference(false);
            await UntilAsync(() => orbit.Angle == 0);
            Require(!CanSearch(), "停动画时提前解除输入保护");
            HomeMotion.ApplyPreference(true);
            directory.SetResult(Items(0, 0));
            await startup;
            await UntilAsync(() => shell.ActiveContentReady);
            Require(!exposed && shell.Pages.Content is HomePage && !shell.Pages.CanGoBack,
                $"启动期间搜索可操作={exposed}，目录返回后页面={shell.Pages.Content?.GetType().Name}，应停留主页");
            await UntilAsync(CanSearch);
            Require(cover.Visibility == Visibility.Collapsed && orbit.Angle == 0, "启动层或旋转动画没有清理");
            InvokeSearch();
            await UntilAsync(() => shell.Pages.Content is LibraryPage && shell.Pages.CanGoBack);

            bool CanSearch()
            {
                var center = search.TransformToVisual(_root).TransformPoint(new(search.ActualWidth / 2, search.ActualHeight / 2));
                return search.IsEnabled && VisualTreeHelper.FindElementsInHostCoordinates(center, _root).Contains(search);
            }

            void InvokeSearch() => ((IInvokeProvider)new ButtonAutomationPeer(search).GetPattern(PatternInterface.Invoke)).Invoke();
        }
        finally
        {
            directory.TrySetCanceled();
            HomeMotion.ApplyPreference(motion);
            Call(shell, "StopMoviePilotMonitoring");
            shell.Favorites.Dispose();
            Call(shell, "ReleaseContent");
            shell.SignInRoot.Detach();
            _root.Children.Remove(shell);
            ThemeHost.Apply(savedTheme);
            ResizeInspect(1420, 980);
        }

        Windows.Foundation.Point Center(Image image) => image.TransformToVisual(_root)
            .TransformPoint(new(image.ActualWidth / 2, image.ActualHeight / 2));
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
            Require(address.IsEnabled && address.FocusState != FocusState.Unfocused,
                "无账号且关动画时，启动后未将焦点交给登录表单");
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
