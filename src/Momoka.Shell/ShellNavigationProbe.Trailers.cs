using System.Net;
using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task DetailTrailersAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        var poster = await FixtureImageAsync(400, 600);
        var backdrop = await FixtureImageAsync(1600, 900);
        var movie = new EmbyItem
        {
            Id = "movie",
            Name = "预告片 · 离线测试电影",
            Type = EmbyItemType.Movie,
            Overview = "选择服务器提供的预告片，观看前先了解这部影片。",
            LocalTrailerCount = 1,
            RemoteTrailers = [new() { Name = "官方预告", Url = "https://trailers.invalid/watch" }],
            ImageTags = new() { ["Primary"] = "fixture" },
            BackdropImageTags = ["fixture"],
            MediaSources = [new() { Id = "movie-file", Container = "mkv" }]
        };
        var local = new EmbyItem { Id = "trailer", Name = "院线预告", Type = EmbyItemType.Trailer };
        var fail = false;
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/LocalTrailers", StringComparison.Ordinal))
                return Task.FromResult(fail ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Json(new[] { local }));
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new ByteArrayContent(path.Contains("/Primary", StringComparison.Ordinal) ? poster : backdrop) });
            if (path.EndsWith("/Items/movie", StringComparison.Ordinal)) return Task.FromResult(Json(movie));
            if (path.EndsWith("/Similar", StringComparison.Ordinal)) return Task.FromResult(Items(0, 0, "similar"));
            return Task.FromResult(FakeTransport.Standard(request));
        };
        var host = new Grid { Margin = new Thickness(0, 68, 0, 0) };
        var frame = new Frame();
        host.Children.Add(frame);
        _root.Children.Add(host);
        var topMost = _window!.TopMost;
        try
        {
            // 先抬高宿主再开菜单，避免取证时才置顶把原生弹层压在页面后面。
            _window.TopMost = true;
            frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, movie));
            var page = (DetailPage)frame.Content;
            page.AttachWindow(_window!);
            await UntilAsync(() => page.IsReady && page.ViewModel.StillImage is not null);

            // 商店版式的电影只在背景处提供预告，不能让它在「更多」里重复出现。
            var column = Get<Button>(page, "ColumnMoreButton");
            await LayoutAsync(column);
            Require(page.ViewModel.StoreMode && page.ViewModel.TrailerButtonVisibility == Visibility.Collapsed
                && !(await MoreRowsAsync(page, column)).Any(row => row.Text == "预告片"), "商店版式的预告入口在更多菜单重复出现");
            page.Release();
            // 普通视频也有服务器预告资源，实际可见的列操作排在两档宽度均走同一入口。
            movie.Type = EmbyItemType.Video;
            frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, movie));
            page = (DetailPage)frame.Content;
            page.AttachWindow(_window!);
            await UntilAsync(() => page.IsReady && !page.ViewModel.StoreMode && page.ViewModel.TrailerVisibility == Visibility.Visible);
            Require(page.FindName("ColumnTrailerButton") is null && page.FindName("CompactTrailerButton") is null,
                "操作排里还留着预告片那颗键");
            foreach (var width in new[] { 1280, 760 })
            {
                await ResizeResponsiveAsync(page, width, 900);
                await LayoutAsync(page);
                var more = Get<Button>(page, "ColumnMoreButton");
                Require(PanelVisible(more) && more.IsEnabled, $"{width}：页面没有可操作的更多入口");
                Require(page.ViewModel.TrailerButtonVisibility == Visibility.Visible,
                    $"{width}：有资源时入口没有跟着菜单显示");
                await SaveProbeScreenAsync($"detail-trailers-{width}-screen.png");

                ((IInvokeProvider)new ButtonAutomationPeer(more).GetPattern(PatternInterface.Invoke)).Invoke();
                await UntilAsync(() => Get<MenuFlyout?>(page, "_moreMenu") is { IsOpen: true });
                var moreMenu = Get<MenuFlyout>(page, "_moreMenu");
                await LayoutAsync(more);
                await UntilAsync(() => TrailerMenuVisible(moreMenu));
                RequirePosterMenu(inFrame: true, expectDetail: true);
                var popup = OpenMenuPopup();
                var entry = moreMenu.Items.OfType<MenuFlyoutItem>().SingleOrDefault(row => row.Text == "预告片")
                    ?? throw new InvalidOperationException($"{width}：更多菜单里没有预告片这一行");
                void CheckMore(string stage)
                {
                    var popups = OpenMenuPopups();
                    var sameMenu = ReferenceEquals(moreMenu, Get<MenuFlyout?>(page, "_moreMenu"));
                    // 原生弹层再次枚举可能返回新的托管包装，沿用拍屏守卫的公开对象相等判据。
                    var samePopup = popups.Length == 1 && popup.Equals(popups[0]);
                    var attached = moreMenu.Items.Contains(entry) && popup.Child is { } child && Descendants(child).Contains(entry);
                    var ready = PanelVisible(entry) && entry.IsEnabled;
                    Require(moreMenu.IsOpen && sameMenu && popup.IsOpen && samePopup && attached && ready,
                        $"{width}：{stage}更多菜单或预告入口异常，打开={moreMenu.IsOpen}/{popup.IsOpen}，同一菜单={sameMenu}，弹层数={popups.Length}，同一弹层={samePopup}，归属={attached}，可操作={ready}");
                    RequirePosterMenu(inFrame: true, expectDetail: true);
                }
                CheckMore("截图前");
                await SaveProbeScreenAsync($"detail-trailers-more-{width}-screen.png", popup);
                CheckMore("截图后");
                Require(TrailerMenuVisible(moreMenu) && ReferenceEquals(Get<MenuFlyout?>(page, "_moreMenu"), moreMenu)
                    && PanelVisible(entry), $"{width}：更多菜单取证时预告片入口已失效");
                RequirePosterMenu(inFrame: true, expectDetail: true);
                Require(AutomationProperties.GetAutomationId(entry) == "DetailTrailerMenuItem",
                    "预告片那一行缺少自动化句柄");
                new MenuFlyoutItemAutomationPeer(entry).Invoke();
                await UntilAsync(() => Get<MenuFlyout?>(page, "_trailerMenu") is { IsOpen: true } opened
                    && opened.Items.OfType<MenuFlyoutItem>().Count() == 2);
                var menu = Get<MenuFlyout>(page, "_trailerMenu");
                Require(menu.Items.OfType<MenuFlyoutItem>().All(row => !string.IsNullOrWhiteSpace(AutomationProperties.GetAutomationId(row))),
                    "预告选项缺少自动化句柄");
                Require(menu.Items.OfType<MenuFlyoutItem>().Any(row => row.Text.Contains("在 Momoka 播放", StringComparison.Ordinal))
                    && menu.Items.OfType<MenuFlyoutItem>().Any(row => row.Text.Contains("在浏览器打开", StringComparison.Ordinal)),
                    "预告目的地未标明");
                await SaveTrailerMenuAsync(menu, $"detail-trailers-menu-{width}-screen.png");
                await HideTrailerMenuAsync(menu);
            }
            var narrow = Get<Button>(page, "ColumnMoreButton");
            fail = true;
            await page.ShowTrailersAsync(narrow);
            var failed = Get<MenuFlyout>(page, "_trailerMenu");
            Require(failed.Items.OfType<MenuFlyoutItem>().Any(row => row.Text == "重新加载")
                && failed.Items.OfType<MenuFlyoutItem>().Any(row => row.Text.Contains("在浏览器打开", StringComparison.Ordinal)),
                "读取失败未保留远程链接和重试");
            await SaveTrailerMenuAsync(failed, "detail-trailers-failed-screen.png");
            fail = false;
            var retry = failed.Items.OfType<MenuFlyoutItem>().Single(row => row.Text == "重新加载");
            new MenuFlyoutItemAutomationPeer(retry).Invoke();
            await UntilAsync(() => Get<MenuFlyout?>(page, "_trailerMenu") is { IsOpen: true } reopened
                && !ReferenceEquals(reopened, failed) && reopened.Items.OfType<MenuFlyoutItem>().Count() == 2);
            var recovered = Get<MenuFlyout>(page, "_trailerMenu");
            Require(recovered.Items.OfType<MenuFlyoutItem>().Any(row => row.Text.Contains("在 Momoka 播放", StringComparison.Ordinal)),
                "重试没有重新读取本地预告");
            await UntilAsync(() => TrailerMenuVisible(recovered));
            RequireTrailerMenu(recovered);
            await HideTrailerMenuAsync(recovered);
            movie.LocalTrailerCount = 0;
            movie.RemoteTrailers = [];
            await page.ViewModel.ReloadAsync();
            await LayoutAsync(page);
            Require(page.ViewModel.TrailerVisibility == Visibility.Collapsed && page.ViewModel.TrailerButtonVisibility == Visibility.Collapsed,
                "没有资源时入口未隐藏");
            Require(!(await MoreRowsAsync(page, narrow)).Any(row => row.Text == "预告片"), "没有资源时更多菜单仍列着预告片");
            movie.RemoteTrailers = [new() { Url = "https://trailers.invalid/returned" }];
            await page.ViewModel.ReloadAsync();
            await LayoutAsync(page);
            Require(page.ViewModel.TrailerButtonVisibility == Visibility.Visible, "服务器重新提供资源后入口未恢复");
            Require((await MoreRowsAsync(page, narrow)).Any(row => row.Text == "预告片"), "服务器重新提供资源后更多菜单里没有入口");
            await page.ShowTrailersAsync(narrow);
            var stale = Get<MenuFlyout>(page, "_trailerMenu");
            await UntilAsync(() => TrailerMenuVisible(stale));
            page.Release();
            Require(!stale.IsOpen && page.ViewModel.TrailerVisibility == Visibility.Collapsed, "离页未关闭预告菜单");
            await UntilAsync(() => OpenMenuPopups().Length == 0);
            var rejected = false;
            try { RequireTrailerMenu(stale); }
            catch (InvalidOperationException) { rejected = true; }
            Require(rejected, "取证不应接受离页后已经消失的预告菜单");
        }
        finally
        {
            _window.TopMost = topMost;
            if (frame.Content is IShellContent content) content.Release();
            _root.Children.Remove(host);
        }
    }

    private bool TrailerMenuVisible(MenuFlyout menu) =>
        menu.IsOpen && OpenMenuPopups().Length == 1 && menu.Items.OfType<MenuFlyoutItem>().Any()
        && menu.Items.OfType<MenuFlyoutItem>().All(PanelVisible);

    private async Task SaveTrailerMenuAsync(MenuFlyout menu, string name)
    {
        await UntilAsync(() => TrailerMenuVisible(menu));
        await LayoutAsync(menu.Items[0]);
        RequireTrailerMenu(menu);
        await SaveProbeScreenAsync(name, OpenMenuPopup());
        RequireTrailerMenu(menu);
    }

    private void RequireTrailerMenu(MenuFlyout menu)
    {
        Require(TrailerMenuVisible(menu), "预告菜单在取证前后关闭或条目没有实际呈现");
        RequirePosterMenu(inFrame: true);
    }

    private async Task HideTrailerMenuAsync(MenuFlyout menu)
    {
        menu.Hide();
        await UntilAsync(() => !menu.IsOpen && OpenMenuPopups().Length == 0);
    }

    /// <summary>实际展开更多菜单并读取条目，等待轻关闭完成后再测下一种状态。</summary>
    private async Task<MenuFlyoutItem[]> MoreRowsAsync(DetailPage page, Button anchor)
    {
        ((IInvokeProvider)new ButtonAutomationPeer(anchor).GetPattern(PatternInterface.Invoke)).Invoke();
        await UntilAsync(() => Get<MenuFlyout?>(page, "_moreMenu") is { IsOpen: true });
        var menu = Get<MenuFlyout>(page, "_moreMenu");
        await LayoutAsync(anchor);
        var rows = menu.Items.OfType<MenuFlyoutItem>().ToArray();
        await HideTrailerMenuAsync(menu);
        return rows;
    }
}
