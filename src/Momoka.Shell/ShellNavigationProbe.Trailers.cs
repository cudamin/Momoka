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
        try
        {
            frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, movie));
            var page = (DetailPage)frame.Content;
            page.AttachWindow(_window!);
            await UntilAsync(() => page.IsReady && page.ViewModel.StillImage is not null);

            // 商店版式不应同时在更多里再列预告。仍检查旧菜单构造路径的资源失败、重试和释放。
            Require(page.FindName("ColumnTrailerButton") is null && page.FindName("CompactTrailerButton") is null,
                "操作排里还留着预告片那颗键");
            foreach (var width in new[] { 1280, 760 })
            {
                await ResizeResponsiveAsync(page, width, 900);
                await LayoutAsync(page);
                var more = Get<Button>(page, "ColumnMoreButton");
                Require(page.ViewModel.TrailerVisibility == Visibility.Visible
                    && page.ViewModel.TrailerButtonVisibility == Visibility.Collapsed && more.ActualWidth > 0,
                    $"{width}：预告资源状态、商店更多按钮或入口显隐错误");
                Require(!(await MoreRowsAsync(page, more)).Any(row => row.Text == "预告片"), $"{width}：商店更多菜单重复列出预告片");
                await SaveProbeScreenAsync($"detail-trailers-{width}-screen.png");

                // 这个兼容入口不属于当前商店操作排。显式调用只证明其错误处理和本地/远程资源分流。
                await page.ShowTrailersAsync(more);
                await UntilAsync(() => Get<MenuFlyout?>(page, "_trailerMenu") is { IsOpen: true } opened
                    && opened.Items.OfType<MenuFlyoutItem>().Count() == 2);
                var menu = Get<MenuFlyout>(page, "_trailerMenu");
                Require(menu.Items.OfType<MenuFlyoutItem>().All(row => !string.IsNullOrWhiteSpace(AutomationProperties.GetAutomationId(row))),
                    "预告选项缺少自动化句柄");
                Require(menu.Items.OfType<MenuFlyoutItem>().Any(row => row.Text.Contains("在 Momoka 播放", StringComparison.Ordinal))
                    && menu.Items.OfType<MenuFlyoutItem>().Any(row => row.Text.Contains("在浏览器打开", StringComparison.Ordinal)),
                    "预告目的地未标明");
                await SettleAsync();
                await SaveProbeScreenAsync($"detail-trailers-menu-{width}-screen.png", OpenMenuPopup());
                menu.Hide();
            }
            var narrow = Get<Button>(page, "ColumnMoreButton");
            fail = true;
            await page.ShowTrailersAsync(narrow);
            var failed = Get<MenuFlyout>(page, "_trailerMenu");
            Require(failed.Items.OfType<MenuFlyoutItem>().Any(row => row.Text == "重新加载")
                && failed.Items.OfType<MenuFlyoutItem>().Any(row => row.Text.Contains("在浏览器打开", StringComparison.Ordinal)),
                "读取失败未保留远程链接和重试");
            await SettleAsync();
            await SaveProbeScreenAsync("detail-trailers-failed-screen.png", OpenMenuPopup());
            fail = false;
            var retry = failed.Items.OfType<MenuFlyoutItem>().Single(row => row.Text == "重新加载");
            new MenuFlyoutItemAutomationPeer(retry).Invoke();
            await UntilAsync(() => Get<MenuFlyout?>(page, "_trailerMenu") is { IsOpen: true } reopened
                && !ReferenceEquals(reopened, failed) && reopened.Items.OfType<MenuFlyoutItem>().Count() == 2);
            var recovered = Get<MenuFlyout>(page, "_trailerMenu");
            Require(recovered.Items.OfType<MenuFlyoutItem>().Any(row => row.Text.Contains("在 Momoka 播放", StringComparison.Ordinal)),
                "重试没有重新读取本地预告");
            recovered.Hide();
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
            Require(page.ViewModel.TrailerVisibility == Visibility.Visible && page.ViewModel.TrailerButtonVisibility == Visibility.Collapsed,
                "重新提供资源后商店预告状态未恢复");
            Require(!(await MoreRowsAsync(page, narrow)).Any(row => row.Text == "预告片"), "资源恢复后更多菜单重复列出预告片");
            await page.ShowTrailersAsync(narrow);
            var stale = Get<MenuFlyout>(page, "_trailerMenu");
            page.Release();
            Require(!stale.IsOpen && page.ViewModel.TrailerVisibility == Visibility.Collapsed, "离页未关闭预告菜单");
            // A deliberately wrong expectation must fail through the same assertion helper.
            var rejected = false;
            try { Require(page.ViewModel.TrailerVisibility == Visibility.Visible, "负向对照：取消后不可显示"); }
            catch (InvalidOperationException) { rejected = true; }
            Require(rejected, "预告显隐断言没有拒绝反例");
        }
        finally
        {
            if (frame.Content is IShellContent content) content.Release();
            _root.Children.Remove(host);
        }

    }

    /// <summary>按一次商店版式的「更多」，把那张菜单里摊着的几行读回来；读完收起来，下一段断言仍能重开。</summary>
    private static async Task<MenuFlyoutItem[]> MoreRowsAsync(DetailPage page, Button anchor)
    {
        new ButtonAutomationPeer(anchor).Invoke();
        await UntilAsync(() => Get<MenuFlyout?>(page, "_moreMenu") is { IsOpen: true });
        var menu = Get<MenuFlyout>(page, "_moreMenu");
        var rows = menu.Items.OfType<MenuFlyoutItem>().ToArray();
        menu.Hide();
        await SettleAsync();
        return rows;
    }
}
