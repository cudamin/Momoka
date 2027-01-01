using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI.Input;
using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.Graphics;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private static async Task<(EmbyItem[] Libraries, EmbyItem[] Movies)> PrepareHeaderAsync(Fixture fixture)
    {
        fixture.Session.TakeRestoredViews();
        fixture.Settings.Ui.ShowHomeBanner = true;
        fixture.Settings.Ui.HomeLibraryPlacement = HomeLibraryPlacement.BelowCarousel;
        var libraries = Enumerable.Range(0, 4)
            .Select(index => ProbeLibrary("header-chrome-library-" + index, "匿名媒体库 " + (index + 1))).ToArray();
        foreach (var library in libraries) fixture.Session.Capture().Bind(library);
        fixture.Settings.Ui.HomeRows = HomeLayout.Save(HomeLayout.Plan(null, libraries));
        foreach (var row in fixture.Settings.Ui.HomeRows)
            row.Visible = row.Key == HomeLayout.Libraries || libraries.Any(library => row.Key == HomeLayout.LibraryKey(library));
        var artwork = await FixtureImageAsync(1280, 720);
        var movies = HomeMovies("header-chrome-film-", 24);
        var reply = HomeReplies(_ => artwork, latest: movies, views: libraries);
        fixture.Transport.Reply = (request, token) =>
        {
            Require(request.Method == HttpMethod.Get, "主页标题栏探针禁止服务器写入");
            return reply(request, token);
        };
        return (libraries, movies);
    }

    // 在同一个匿名窗口里走滚动、离页返回和播放标题栏交接。这里只切换窗口区域，不创建播放服务。
    private async Task FixedHomeHeaderAsync()
    {
        var window = _window ?? throw new InvalidOperationException("没有探针窗口");
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var (libraries, _) = await PrepareHeaderAsync(fixture);
        var shell = AddSidebarShell(fixture, forwardTitleStrip: true);
        var reads = new List<string>();
        try
        {
            await LayoutAtClientSizeAsync(shell, 1240, 760);
            await EnterSidebarAsync(shell);
            var home = (HomePage)shell.Pages.Content;
            var scroll = Get<ScrollView>(home, "Scroller");
            await UntilAsync(() => !home.ViewModel.Busy && scroll.ScrollableHeight > 400 && home.BannerShown);
            var title = Get<Grid>(shell, "AppTitleBar");
            var account = Get<Grid>(shell, "AccountCluster");
            var background = Get<Border>(shell, "TitleBarBackground");
            var regions = Get<InputNonClientPointerSource>(window, "_nonClient");
            foreach (var offset in new[] { 0, 240, 240, 236, 228, 0, 300 })
            {
                await ScrollProbeAsync(scroll, offset);
                await LayoutAsync(shell);
                Require(Math.Abs(scroll.VerticalOffset - offset) <= 1, "滚动未到位");
                Read($"scroll-{offset}");
            }
            var ink = ShellSelfCheck.ReadInk(shell, window);
            Require(ink.Ok, ink.Detail);
            shell.SetTitleStrip(TitleStrip.PagePainted);
            Require(!ShellSelfCheck.ReadInk(shell, window).Ok, "首页误报详情档没有被拒绝");
            shell.SetTitleStrip(TitleStrip.Plain);
            Require(ShellSelfCheck.ReadInk(shell, window).Ok, "标题墨色未恢复");
            await SaveRenderAsync(shell, "home-header-fixed-render.png");
            shell.OpenChild(LibraryRequest.For(fixture.Services, libraries[0]));
            await UntilAsync(() => shell.ActiveContentReady && shell.Pages.Content is LibraryPage);
            await LayoutAsync(shell);
            Read("library");
            Call(shell, "GoBack");
            await UntilAsync(() => shell.ActiveContentReady && shell.Pages.Content is HomePage page && page.IsLoaded
                && Get<double?>(page, "_restoredScroll") is null && Get<double?>(page, "_headerRestoreTarget") is null
                && Math.Abs(Get<ScrollView>(page, "Scroller").VerticalOffset - 300) <= 1);
            await LayoutAsync(shell);
            Read("return");
            var before = fixture.Transport.Requests.Count;
            window.PlaybackTitleBar = true;
            Require(!Has(NonClientRegionKind.Minimize) && !Has(NonClientRegionKind.Maximize) && !Has(NonClientRegionKind.Close)
                && !Has(NonClientRegionKind.Caption) && Has(NonClientRegionKind.Passthrough), "播放标题栏没有完整接管输入");
            Require(Windowing.HostWindow.BrowseTitleBarHeight(shell.XamlRoot) == 0, "播放仍为浏览标题栏留白");
            window.PlaybackTitleBar = false;
            await LayoutAsync(shell);
            Read("restored");
            Require(fixture.Actions.Plays == 0 && fixture.Transport.Requests.All(value => value.StartsWith("GET ", StringComparison.Ordinal)),
                "固定标题栏探针产生了播放或写入");
            reads.Add($"handoff reads={fixture.Transport.Requests.Count - before}, plays={fixture.Actions.Plays}");

            bool Has(NonClientRegionKind kind) => regions.GetRegionRects(kind).Any(rect => rect.Width > 0 && rect.Height > 0);

            void Read(string stage)
            {
                var buttons = ShellSelfCheck.SystemButtons(window);
                Require(buttons.Ok && !window.PlaybackTitleBar && Has(NonClientRegionKind.Caption) && Has(NonClientRegionKind.Passthrough),
                    stage + " 标题栏拖动、控件命中或系统按钮失效，" + buttons.Detail);
                Require(title.Visibility == Visibility.Visible && account.Visibility == Visibility.Visible
                    && background.Visibility == Visibility.Visible && !background.IsHitTestVisible
                    && Math.Abs(background.ActualHeight - 48) < 1 && Math.Abs(background.ActualWidth - shell.ActualWidth) < 1,
                    stage + " 标题栏、账号或背景未按固定侧栏呈现");
                Require(Windowing.HostWindow.BrowseTitleBarHeight(shell.XamlRoot) == 48, stage + " 弹窗未避开浏览标题栏");
                reads.Add($"{stage} title={title.ActualHeight} background={background.ActualWidth}x{background.ActualHeight} {buttons.Detail}");
            }
        }
        finally
        {
            HomeHeaderChromeProbeCleanup.Run(
            [
                () => File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "home-header-fixed.txt"), reads),
                () => fixture.Actions.TitleStripChanged = null,
                () => RemoveNavigatingSidebar(shell)
            ],
            [
                () => window.PlaybackTitleBar = false,
                () => window.SetTitleBarHoles(),
                () => ResizeProbeClient(1420, 980)
            ]);
        }
    }

    private async Task HomeHeaderChromeAsync()
    {
        var window = _window ?? throw new InvalidOperationException("主页标题栏探针缺少已创建的窗口");
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var (libraries, movies) = await PrepareHeaderAsync(fixture);
        var shell = AddSidebarShell(fixture, forwardTitleStrip: true);
        var originalTheme = ThemeHost.Current;
        var snapshots = new List<object>();
        var layouts = new List<object>();
        var returns = new List<object>();
        Exception? probeFailure = null;
        try
        {
            await LayoutAtClientSizeAsync(shell, 1240, 760);
            ReadLayout(1240, "initial-shell-layout", false);
            await (Task)Call(shell, "EnterShellAsync")!;
            await UntilAsync(() => shell.ActiveContentReady && shell.Pages.Content is HomePage home && !home.ViewModel.Busy);
            Require(window.UsesCustomTitleBar, "主页标题栏检查缺少真实自定义非客户区");
            foreach (var width in new[] { 1240, 760 })
            {
                var home = (HomePage)shell.Pages.Content;
                using (BeginProbeResize())
                {
                    ResizeProbeClient(width == 1240 ? 690 : 960, 760);
                    await LayoutAsync(home);
                    ResizeProbeClient(width, 760);
                    await LayoutAsync(home);
                    Require(Get<bool>(window, "_titleBarRegionsPending"), "拖边中重复提交了标题栏区域");
                }
                ReadLayout(width, "home-layout", true);
                Require(!Get<bool>(window, "_titleBarRegionsPending"), "松手后标题栏区域仍未生效");
                var buttons = ShellSelfCheck.SystemButtons(window);
                Require(buttons.Ok, buttons.Detail);
                var search = shell.ProbeSearchHole();
                if (width == 1240) Require(search is not null, "宽窗恢复后标题搜索框未出现");
                if (search is { } box)
                {
                    var y = box.Y + box.Height / 2;
                    Require(ShellSelfCheck.HitAt(window, box.X + box.Width / 2, y) == Interop.Native.HitClient
                        && ShellSelfCheck.HitAt(window, box.X - 12, y) == Interop.Native.HitCaption,
                        "松手后搜索框和左侧拖动区未随最新布局对齐");
                }
                snapshots.Add(new { width, stage = "resize-release", buttons.Detail, searchVisible = search is not null });
                var scroll = Get<ScrollView>(home, "Scroller");
                await UntilAsync(() => scroll.ScrollableHeight > 400 && home.BannerShown);
                await ScrollProbeAsync(scroll, 0);
                Read("top");
                if (width == 1240) await SaveProbeScreenAsync("home-header-chrome-top-1240-screen.png");
                // 商店侧栏始终保留标题栏和三键。滚动正文不能收走焦点或重放已退役的顶栏动画。
                var headerButton = Get<Button>(shell, "NavToggleButton");
                Require(headerButton.Focus(FocusState.Keyboard), "侧栏折叠按钮无法接收键盘焦点");
                await ScrollProbeAsync(scroll, 240);
                Read("down");
                HomeHeaderChromeProbeReadings.ScrollWithHeaderFocus(240, scroll.VerticalOffset,
                    ReferenceEquals(FocusManager.GetFocusedElement(shell.XamlRoot), headerButton));
                if (width == 1240) await SaveProbeScreenAsync("home-header-chrome-down-1240-screen.png");
                await Task.Delay(150);
                Read("stopped");
                await ScrollProbeAsync(scroll, 236);
                Read("reverse-jitter");
                await ScrollProbeAsync(scroll, 228);
                Read("up");
                Require(Get<Border>(shell, "TitleBarBackground").Visibility == Visibility.Visible,
                    "上滚后侧栏同色的标题栏背景消失");
                await SaveProbeScreenAsync($"home-header-chrome-up-{width}-screen.png");

                // A horizontal shelf runs its actual ScrollView event without changing the page's direction.
                var shelf = home.HomeRows.OfType<CardShelf>().First(value => value.Cards.Count == movies.Length);
                var row = (FrameworkElement)Get<ItemsRepeater>(home, "ShelfRepeater").GetOrCreateElement(home.HomeRows.IndexOf(shelf));
                await LayoutAsync(row);
                ReadLayout(width, "shelf-layout", true);
                var strip = HomeFoldMotion.Find<ShelfStrip>(row)!;
                var horizontal = Get<ScrollView>(strip, "Scroller");
                await UntilAsync(() => horizontal.ScrollableWidth > 32);
                var target = Math.Min(180, horizontal.ScrollableWidth);
                horizontal.ScrollTo(target, 0, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
                await UntilAsync(() => Math.Abs(horizontal.HorizontalOffset - target) < 1);
                Require(Math.Abs(scroll.VerticalOffset - 228) <= 1, "横向货架改变了主页纵向位置");
                Read("horizontal");

                if (width == 1240)
                {
                    foreach (var theme in UiThemes.All)
                    {
                        ThemeHost.Apply(theme);
                        await LayoutAsync(shell);
                        Read("theme-" + theme.Id);
                    }
                    ThemeHost.Apply(originalTheme);
                    await LayoutAsync(shell);
                    ReadLayout(width, "theme-restored", true);
                }
                // 2026-12-21 沉浸模式退役：不再有显示模式切换后回到顶部的那一段。
                await ScrollProbeAsync(scroll, 300);
                Read("before-leave");
                ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
                await LayoutAsync(shell);
                Read("appearance-reapplied");
                var preserved = scroll.VerticalOffset;
                shell.OpenChild(LibraryRequest.For(fixture.Services, libraries[0]));
                await UntilAsync(() => shell.ActiveContentReady && shell.Pages.Content is LibraryPage);
                Read("other-page");
                Call(shell, "GoBack");
                await UntilAsync(() => shell.Pages.Content is HomePage);
                home = (HomePage)shell.Pages.Content;
                scroll = Get<ScrollView>(home, "Scroller");
                var returnBegan = Environment.TickCount64;
                var returnAttempts = 0;
                ObserveReturn(ReturnReading());
                // IsReady and the old offset survive warm-cache navigation. Loaded consumes _restoredScroll;
                // only that visit's loaded/arranged page and completed restore may satisfy the probe.
                await HomeHeaderChromeProbeReadings.WaitForReturnAsync(() =>
                {
                    shell.UpdateLayout();
                    return ReturnReading();
                }, ObserveReturn, () => Task.Delay(25));
                await LayoutAsync(home);
                await WaitForDiagnosticsFrameAsync();
                ObserveReturn(ReturnReading());
                Require(HomeHeaderChromeProbeReadings.ReturnReady(ReturnReading()),
                    "正式返回主页的加载、布局或滚动恢复在读取前失效");
                Read("history-return");
                Require(Math.Abs(scroll.VerticalOffset - preserved) <= 1, "正式返回主页没有恢复深处滚动位置");
                await ScrollProbeAsync(scroll, 0);
                Read("back-to-top");
                if (width == 760) await SaveProbeScreenAsync("home-header-chrome-top-760-screen.png");

                HomeHeaderChromeReturnReading ReturnReading() => new(
                    ReferenceEquals(shell.Pages.Content, home), shell.ActiveContentReady, home.IsLoaded, scroll.IsLoaded,
                    scroll.ScrollPresenter?.IsLoaded == true, home.XamlRoot is not null,
                    Get<double?>(home, "_restoredScroll") is not null, Get<double?>(home, "_headerRestoreTarget") is not null,
                    width - Get<Grid>(shell, "SidebarHost").ActualWidth, home.ActualWidth, home.ActualHeight, scroll.ViewportHeight, scroll.ExtentHeight,
                    preserved, scroll.VerticalOffset);

                void ObserveReturn(HomeHeaderChromeReturnReading reading)
                {
                    returns.Add(new
                    {
                        width,
                        attempt = returnAttempts++,
                        elapsedMilliseconds = Environment.TickCount64 - returnBegan,
                        ready = HomeHeaderChromeProbeReadings.ReturnReady(reading),
                        reading
                    });
                }

                void Read(string stage)
                {
                    var current = shell.Pages.Content as HomePage;
                    ReadLayout(width, stage, current is not null);
                    var background = Get<Border>(shell, "TitleBarBackground");
                    var source = Get<InputNonClientPointerSource>(window, "_nonClient");
                    Require(Interop.Native.GetClientRect(window.Handle, out var client), "读取非客户区前无法确定窗口尺寸");
                    var scale = shell.XamlRoot.RasterizationScale;
                    var caption = Regions(NonClientRegionKind.Caption);
                    var reading = new HomeHeaderChromeReading(
                        Get<Grid>(shell, "AppTitleBar").Visibility == Visibility.Visible,
                        Get<Grid>(shell, "AccountCluster").Visibility == Visibility.Visible,
                        background.Visibility == Visibility.Visible, background.IsHitTestVisible,
                        background.ActualHeight, background.ActualWidth, shell.ActualWidth,
                        window.PlaybackTitleBar, window.TitleBarMetrics.Height, window.TitleBarMetrics.RightInset,
                        window.TitleBarHoles?.Count ?? 0, Regions(NonClientRegionKind.Passthrough).Length,
                        caption.Any(rect => rect.X == 0 && rect.Y == 0 && rect.Width >= client.Width && rect.Height >= 48 * scale - 1),
                        Regions(NonClientRegionKind.Minimize).Length > 0,
                        Regions(NonClientRegionKind.Maximize).Length > 0,
                        Regions(NonClientRegionKind.Close).Length > 0);
                    snapshots.Add(new
                    {
                        width,
                        stage,
                        theme = ThemeHost.Current.Id,
                        title = shell.TitleStripNow.ToString(),
                        offset = current is null ? (double?)null : Get<ScrollView>(current, "Scroller").VerticalOffset,
                        viewport = current is null ? (double?)null : Get<ScrollView>(current, "Scroller").ViewportHeight,
                        extent = current is null ? (double?)null : Get<ScrollView>(current, "Scroller").ExtentHeight,
                        reading,
                        caption,
                        focus = (FocusManager.GetFocusedElement(shell.XamlRoot) as FrameworkElement)?.Name
                    });
                    Require(shell.TitleStripNow == TitleStrip.Plain, stage + " 固定标题栏没有使用普通标题墨色");
                    HomeHeaderChromeProbeReadings.State(reading);
                    RectInt32[] Regions(NonClientRegionKind kind) => source.GetRegionRects(kind)
                        .Where(rect => rect.Width > 0 && rect.Height > 0).ToArray();
                }
            }
            Require(fixture.Actions.Plays == 0 && fixture.Transport.Requests.All(value => value.StartsWith("GET ", StringComparison.Ordinal)),
                "主页标题栏匿名探针产生播放或服务器写入");
        }
        catch (Exception error)
        {
            probeFailure = error;
            throw;
        }
        finally
        {
            // Retain partial observations on failure; no test can overwrite the user's real settings.
            // Every detach is attempted; the cleanup runner's outer finally always attempts global restoration.
            HomeHeaderChromeProbeCleanup.Run(
            [
                () => File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, "home-header-chrome.json"),
                    JsonSerializer.Serialize(new { snapshots, layouts, returns, plays = fixture.Actions.Plays, mediaLoaded = false, realNetwork = false },
                        new JsonSerializerOptions { WriteIndented = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals })),
                () => Call(shell, "StopMoviePilotMonitoring"),
                () => Call(shell, "ReleaseContent"),
                () => shell.SignInRoot.Detach(),
                () => fixture.Actions.TitleStripChanged = null,
                () => Field(shell, "_window", null),
                () => _root.Children.Remove(shell)
            ],
            [
                () => window.PlaybackTitleBar = false,
                () => window.SetTitleBarHoles(),
                () => ThemeHost.Apply(originalTheme),
                () => ResizeProbeClient(1420, 980)
            ], probeFailure);
        }

        void ReadLayout(int requestedWidth, string stage, bool fullHome)
        {
            var clientRead = Interop.Native.GetClientRect(window.Handle, out var client);
            var page = shell.Pages.Content as HomePage;
            var sidebar = Get<Grid>(shell, "SidebarHost");
            if (fullHome) Require(sidebar.Visibility == Visibility.Visible && sidebar.ActualWidth > 0,
                "宽窗或中窗的侧栏没有实际占位");
            var reading = new HomeHeaderChromeLayoutReading(requestedWidth, clientRead, client.Width,
                Interop.Native.GetDpiForWindow(window.Handle), shell.XamlRoot.RasterizationScale,
                shell.ActualWidth, page?.ActualWidth, sidebar.ActualWidth,
                page?.TransformToVisual(shell).TransformPoint(new Windows.Foundation.Point()).X ?? 0);
            layouts.Add(new { stage, fullHome, theme = ThemeHost.Current.Id, reading });
            // Record the rejected width before throwing, and validate before any width-labelled screenshot.
            HomeHeaderChromeProbeReadings.Layout(reading, fullHome);
        }
    }
}
