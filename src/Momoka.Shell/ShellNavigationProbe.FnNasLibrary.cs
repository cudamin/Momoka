using System.Net;
using System.Text.Json.Nodes;
using Momoka.Emby;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// 2026-10-19 用户令「把飞牛库的间距也缩短」：飞牛分区库同样有收起行按 RowSpacing 占位的问题，
    /// 工具栏到封面空出 100 像素。这里量收起与展开筛选面板两种状态，确保空档只剩一档内容间距。
    /// </summary>
    private async Task FnNasLibrarySpacingAsync()
    {
        using var fixture = CreateFixture();
        await ConfigureFnNasLibraryAsync(fixture,
            new { guid = "fn-library", name = "飞牛电影", category = "Movie" },
            new
            {
                guid = "fn-movie-1",
                title = "离线飞牛电影",
                type = "Movie",
                poster = "poster.jpg",
                vote_average = 8.1,
                media_stream = new { resolutions = new[] { "1080p" } }
            });

        var frame = AddProbeFrame();
        try
        {
            var page = NavigateLibrary(frame, fixture.LibraryRoot("飞牛电影", "fn-library", "movies"));
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
            Require(page.ViewModel.UsesNativeLayout, "探针没有落进飞牛媒体库页");
            Require(page.ViewModel.Cards.Count == 1, "飞牛媒体库首屏未载入");
            Require(Get<Border>(page, "LibrarySectionsSurface").Visibility == Visibility.Collapsed,
                "飞牛媒体库不该画分区签");

            await LayoutAtClientSizeAsync(page, 1280, 800);
            var toolbar = Get<Grid>(page, "ToolbarSurface");
            // 2026-12-24 重构：飞牛库根、混合库、其他库与文件夹下钻的工具栏统一居中。
            Require(toolbar.HorizontalAlignment == HorizontalAlignment.Center, "飞牛库工具条应居中");
            Require(Get<TextBlock>(page, "LibraryItemCount").Visibility == Visibility.Collapsed,
                "飞牛库工具条不该显示总数");
            Require(Get<Button>(page, "PlayAllButton").Visibility == Visibility.Collapsed
                && Get<Button>(page, "PlayRandomButton").Visibility == Visibility.Collapsed,
                "飞牛库工具条不该显示播放/随机播放");
            var visibleButtons = Get<WrapRow>(page, "Toolbar").Children
                .Where(child => child is FrameworkElement element && element.Visibility == Visibility.Visible).ToArray();
            Require(visibleButtons.Length == 3
                && ReferenceEquals(visibleButtons[0], Get<Button>(page, "FilterButton"))
                && ReferenceEquals(visibleButtons[1], Get<Grid>(page, "SortSurface"))
                && ReferenceEquals(visibleButtons[2], Get<Button>(page, "FnNasLayoutButton")),
                "飞牛库工具条应只剩筛选、排序（字段+方向拆分）、布局，且顺序一致");
            Require(Get<Button>(page, "FnNasSortDirectionButton").Visibility == Visibility.Visible,
                "飞牛排序药丸缺少独立方向按钮");
            var controls = toolbar.TransformToVisual(page).TransformBounds(new(0, 0, toolbar.ActualWidth, toolbar.ActualHeight));
            Require(Math.Abs(controls.Left + controls.Width / 2 - page.ActualWidth / 2) <= 2,
                $"飞牛库居中的工具条偏离页面中线 {controls.Left + controls.Width / 2 - page.ActualWidth / 2:0.#} 像素");
            var panel = Get<Border>(page, "FnNasFilterPanel");
            Require(panel.Visibility == Visibility.Collapsed, "筛选面板默认应收起");
            var closedGap = PosterTop(page) - controls.Bottom;
            Require(closedGap is >= 8 and <= 24,
                $"收起筛选时封面离工具栏 {closedGap:0} 像素，期望 20 像素左右");
            await SaveProbeScreenAsync("library-fnnas-spacing-closed-screen.png");

            var invoke = new ButtonAutomationPeer(Get<Button>(page, "FilterButton"));
            ((IInvokeProvider)invoke.GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => page.ViewModel.FnNasFilterOpen && !page.ViewModel.FnNasFilterLoading);
            await LayoutAsync(page);
            Require(panel.Visibility == Visibility.Visible, "筛选面板没有展开");
            var panelBox = panel.TransformToVisual(page).TransformBounds(new(0, 0, panel.ActualWidth, panel.ActualHeight));
            Require(Math.Abs(panelBox.Left + panelBox.Width / 2 - page.ActualWidth / 2) <= 2,
                $"宽屏筛选面板应与居中工具栏同轴，偏离 {panelBox.Left + panelBox.Width / 2 - page.ActualWidth / 2:0.#} 像素");
            Require(Math.Abs(panelBox.Width - 1040) <= 1,
                $"1280 宽窗筛选面板应限宽 1040 居中，实际 {panelBox.Width:0.#}");
            Require(Get<HyperlinkButton>(page, "FnNasFilterClear").Visibility == Visibility.Collapsed,
                "未选中任何筛选条件时不显示「清除筛选」");
            var panelGap = panelBox.Top - controls.Bottom;
            Require(panelGap is >= 12 and <= 20,
                $"筛选面板离工具栏 {panelGap:0} 像素，期望 16 像素左右");
            var openGap = PosterTop(page) - panelBox.Bottom;
            Require(openGap is >= 20 and <= 30,
                $"展开筛选后封面离面板 {openGap:0} 像素，期望 24 像素左右");
            await SaveProbeScreenAsync("library-fnnas-spacing-open-screen.png");
        }
        finally
        {
            try { (frame.Content as IShellContent)?.Release(); }
            finally
            {
                frame.Content = null;
                _root.Children.Remove(frame);
            }
        }
    }

    private static double PosterTop(LibraryPage page) =>
        Descendants(Get<ItemsView>(page, "CardWall")).OfType<PosterCard>()
            .Select(card => card.TransformToVisual(page).TransformPoint(new(0, 0)).Y)
            .DefaultIfEmpty(double.NaN).Min();

    private static HttpResponseMessage FnNasEnvelope(object data) => Json(new { code = 0, data });

    private static async Task ConfigureFnNasLibraryAsync(Fixture fixture, object library, params object[] list)
    {
        var poster = await FixtureImageAsync(400, 600);
        fixture.Transport.Reply = (request, _) => Task.FromResult(
            FnNasLibraryReply(request.RequestUri!.AbsolutePath, library, list, poster));
        await fixture.SelectAsync(host: "fn.invalid", kind: MediaServerKind.FnNas);
    }

    private static HttpResponseMessage FnNasLibraryReply(string path, object library, object[] list, byte[] poster)
    {
        if (FnNasIdentityReply(path, "离线飞牛") is { } identity) return identity;
        if (path.EndsWith("/api/v1/mediadb/list", StringComparison.Ordinal))
            return FnNasEnvelope(new[] { library });
        if (path.EndsWith("/api/v1/item/list", StringComparison.Ordinal))
            return FnNasEnvelope(new { list, total = list.Length });
        return FnNasLibraryAssetReply(path, poster);
    }

    private static HttpResponseMessage? FnNasIdentityReply(string path, string serverName)
    {
        // 产品探测先试 Emby 的公开信息；飞牛地址必须让这条落空，否则会被认成 Emby。
        if (path.EndsWith("/System/Info/Public", StringComparison.Ordinal))
            return new(HttpStatusCode.NotFound);
        if (path.EndsWith("/api/v1/sys/version", StringComparison.Ordinal))
            return FnNasEnvelope(new { version = "0.9.8", mediasrvVersion = "0.9.8" });
        if (path.EndsWith("/api/v1/sys/config", StringComparison.Ordinal))
            return FnNasEnvelope(new { server_guid = "fn-guid", server_name = serverName });
        if (path.EndsWith("/api/v1/user/info", StringComparison.Ordinal))
            return FnNasEnvelope(new { guid = "user", username = "user", is_admin = "1" });
        return null;
    }

    private static HttpResponseMessage FnNasLibraryAssetReply(string path, byte[] poster)
    {
        if (path.EndsWith("/api/v1/tag/list", StringComparison.Ordinal))
            return FnNasEnvelope(new { });
        if (path.EndsWith("/api/v1/tag/genres", StringComparison.Ordinal)
            || path.EndsWith("/api/v1/tag/iso3166", StringComparison.Ordinal))
            return FnNasEnvelope(Array.Empty<object>());
        if (path.Contains("/api/v1/sys/img/", StringComparison.Ordinal))
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(poster) };
        return new(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage FnNasFilteredItems(JsonObject body, params JsonObject[] items)
    {
        var types = body["tags"]?["type"]?.AsArray().Select(node => node!.GetValue<string>()).ToArray() ?? [];
        var list = types.Length == 0 ? items : items.Where(item => types.Contains(item["type"]!.GetValue<string>())).ToArray();
        return FnNasEnvelope(new { list, total = list.Length });
    }
}
