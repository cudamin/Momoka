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
    private async Task HomeHeaderChromeAsync()
    {
        var window = _window ?? throw new InvalidOperationException("主页标题栏探针缺少已创建的窗口");
        using var fixture = await CreateFixture().SelectDefaultAsync();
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
        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        fixture.Actions.TitleStripChanged = shell.SetTitleStrip;
        fixture.Actions.HomeHeaderChanged = shell.RefreshHomeHeader;
        // Lend the existing anonymous HWND only; AttachWindow would attach a real player service.
        Field(shell, "_window", window);
        _root.Children.Add(shell);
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
                Read("top", HomeHeaderMode.Top);
                if (width == 1240) await SaveProbeScreenAsync("home-header-chrome-top-1240-screen.png");
                // 商店侧栏始终保留标题栏和三键。滚动正文不能收走焦点或重放已退役的顶栏动画。
                var headerButton = Get<Button>(shell, "NavToggleButton");
                Require(headerButton.Focus(FocusState.Keyboard), "侧栏折叠按钮无法接收键盘焦点");
                await ScrollProbeAsync(scroll, 240);
                Read("down", HomeHeaderMode.Top);
                HomeHeaderChromeProbeReadings.ScrollWithHeaderFocus(240, scroll.VerticalOffset,
                    ReferenceEquals(FocusManager.GetFocusedElement(shell.XamlRoot), headerButton));
                if (width == 1240) await SaveProbeScreenAsync("home-header-chrome-down-1240-screen.png");
                await Task.Delay(150);
                Read("stopped", HomeHeaderMode.Top);
                await ScrollProbeAsync(scroll, 236);
                Read("reverse-jitter", HomeHeaderMode.Top);
                await ScrollProbeAsync(scroll, 228);
                Read("up", HomeHeaderMode.Top);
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
                Read("horizontal", HomeHeaderMode.Top);

                if (width == 1240)
                {
                    foreach (var theme in UiThemes.All)
                    {
                        ThemeHost.Apply(theme);
                        await LayoutAsync(shell);
                        Read("theme-" + theme.Id, HomeHeaderMode.Top);
                    }
                    ThemeHost.Apply(originalTheme);
                    await LayoutAsync(shell);
                    ReadLayout(width, "theme-restored", true);
                }
                // 2026-12-21 沉浸模式退役：不再有显示模式切换后回到顶部的那一段。
                await ScrollProbeAsync(scroll, 300);
                Read("before-leave", HomeHeaderMode.Top);
                ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
                await LayoutAsync(shell);
                Read("appearance-reapplied", HomeHeaderMode.Top);
                var preserved = scroll.VerticalOffset;
                shell.OpenChild(LibraryRequest.For(fixture.Services, libraries[0]));
                await UntilAsync(() => shell.ActiveContentReady && shell.Pages.Content is LibraryPage);
                Read("other-page", HomeHeaderMode.Top);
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
                Read("history-return", HomeHeaderMode.Top);
                Require(Math.Abs(scroll.VerticalOffset - preserved) <= 1, "正式返回主页没有恢复深处滚动位置");
                await ScrollProbeAsync(scroll, 0);
                Read("back-to-top", HomeHeaderMode.Top);
                if (width == 760) await SaveProbeScreenAsync("home-header-chrome-top-760-screen.png");

                HomeHeaderChromeReturnReading ReturnReading() => new(
                    ReferenceEquals(shell.Pages.Content, home), shell.ActiveContentReady, home.IsLoaded, scroll.IsLoaded,
                    scroll.ScrollPresenter?.IsLoaded == true, home.XamlRoot is not null,
                    Get<double?>(home, "_restoredScroll") is not null, Get<bool>(home, "_restoringHeaderScroll"),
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

                void Read(string stage, HomeHeaderMode expected)
                {
                    var current = shell.Pages.Content as HomePage;
                    ReadLayout(width, stage, current is not null);
                    var background = Get<Border>(shell, "HomeHeaderBackground");
                    var source = Get<InputNonClientPointerSource>(window, "_nonClient");
                    Require(Interop.Native.GetClientRect(window.Handle, out var client), "读取非客户区前无法确定窗口尺寸");
                    var scale = shell.XamlRoot.RasterizationScale;
                    var caption = Regions(NonClientRegionKind.Caption);
                    var reading = new HomeHeaderChromeReading(
                        Get<Grid>(shell, "AppTitleBar").Visibility == Visibility.Visible,
                        Get<Grid>(shell, "AccountCluster").Visibility == Visibility.Visible,
                        background.Visibility == Visibility.Visible, background.IsHitTestVisible,
                        background.ActualHeight, background.ActualWidth, shell.ActualWidth,
                        window.BrowseTitleBarHidden, window.TitleBarMetrics.Height, window.TitleBarMetrics.RightInset,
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
                        mode = (current?.HeaderMode ?? HomeHeaderMode.Top).ToString(),
                        expectedMode = expected.ToString(),
                        offset = current is null ? (double?)null : Get<ScrollView>(current, "Scroller").VerticalOffset,
                        viewport = current is null ? (double?)null : Get<ScrollView>(current, "Scroller").ViewportHeight,
                        extent = current is null ? (double?)null : Get<ScrollView>(current, "Scroller").ExtentHeight,
                        reading,
                        caption,
                        focus = (FocusManager.GetFocusedElement(shell.XamlRoot) as FrameworkElement)?.Name
                    });
                    Require((current?.HeaderMode ?? HomeHeaderMode.Top) == expected,
                        $"主页顶部档位错误：{stage} expected={expected} actual={current?.HeaderMode}");
                    HomeHeaderChromeProbeReadings.State(expected, reading);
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
                () => fixture.Actions.HomeHeaderChanged = null,
                () => Field(shell, "_window", null),
                () => _root.Children.Remove(shell)
            ],
            [
                () => window.BrowseTitleBarHidden = false,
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
