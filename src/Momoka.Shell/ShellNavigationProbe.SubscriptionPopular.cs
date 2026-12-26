using System.Runtime.InteropServices.WindowsRuntime;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotPopularPosterAsync()
    {
        using var posters = new SearchPosterServer(await LibraryCoverFixtureAsync(1));
        using var server = new SubscriptionProbeServer { PopularPosterUrl = posters.Url };
        using var service = SubscriptionService(server).Service;
        Require(await service.RefreshAvailabilityAsync(), "热门订阅匿名连接失败");

        MoviePilotMedia? opened = null;
        var page = new MoviePilotSubscriptionsPage();
        using (MountProbePage(page))
        {
            page.Attach(new MoviePilotSubscriptionsRequest(service, HomeLayout.MoviePilotMovies, _ => { }, media => opened = media));
            await LayoutAsync(page);
            void SelectTab(string name) => ((IToggleProvider)new ToggleButtonAutomationPeer(Get<ToggleButton>(page, name))
                .GetPattern(PatternInterface.Toggle)).Toggle();
            SelectTab("PopularTabButton");
            var popular = Get<MoviePilotSubscriptionPopularView>(page, "Popular");
            await UntilAsync(() => popular.ViewModel.Items is [{ Poster.PixelWidth: > 0 }]);
            await LayoutAsync(popular);

            var slider = Get<Slider>(popular, "RatingSlider");
            var range = (IRangeValueProvider)new SliderAutomationPeer(slider).GetPattern(PatternInterface.RangeValue);
            var reads = server.PopularReads;
            foreach (var rating in new[] { 1, 4, 6, 5 }) range.SetValue(rating);
            Require(slider.Value == 5 && popular.ViewModel.MinRating == 0 && server.PopularReads == reads,
                "连续拖动评分滑块没有立即更新，或途中发送了查询");
            await UntilAsync(() => popular.ViewModel.MinRating == 5 && server.PopularReads > reads
                && popular.ViewModel.Items is [{ Poster.PixelWidth: > 0 }]);
            Require(server.PopularReads == reads + 1, "连续拖动触发多次查询");
            range.SetValue(7);
            SelectTab("HistoryTabButton");
            var history = Get<MoviePilotSubscriptionHistoryView>(page, "History");
            await UntilAsync(() => history.Visibility == Visibility.Visible);
            Require(popular.ViewModel.MinRating == 7 && popular.Visibility == Visibility.Collapsed,
                "立即切到历史后评分滑块丢失最后一次输入");
            if (HomeMotion.AnimationsEnabled)
                Require(HomeMotion.CurrentBoard(history) is not null, "历史页没有接到标签切换动画");
            await LayoutAsync(history);
            await UntilAsync(() => history.ViewModel.IsReady && !history.ViewModel.Busy);
            Require(!history.ViewModel.NoticeOpen && history.ViewModel.Items is [{ Id: 42 }]
                && Descendants(history).OfType<TextBlock>().Any(text => text.Text.Contains("星际远航", StringComparison.Ordinal)),
                "历史页没有显示对应的匿名记录：" + history.ViewModel.Notice);
            await Task.Delay(400);
            Require(history.Opacity == 1 && server.PopularReads == reads + 1, "历史没有落定或隐藏后发出评分查询");
            await SaveProbeScreenAsync("mp-history-after-rating-screen.png");
            SelectTab("PopularTabButton");
            await UntilAsync(() => popular.ViewModel.Items is [{ Poster.PixelWidth: > 0 }]);
            await LayoutAsync(popular);
            Require(range.Value == 7 && popular.ViewModel.MinRating == 7 && server.PopularReads == reads + 2,
                "热门返回后滑块、查询次数与最终筛选不一致");
            await UntilAsync(() => HomeMotion.CurrentBoard(popular) is null);

            var card = popular.ViewModel.Items.Single();
            var cover = Descendants(popular).OfType<Button>()
                .Single(button => button.Name == "OpenCard" && ReferenceEquals(button.Tag, card));
            Require(AutomationProperties.GetName(cover) == card.Title, "热门订阅封面缺少作品名");

            // 取整块视图的像素，覆盖海报上方的按钮模板；仅测图片是否解码会漏掉遮挡。
            Require(VisualStateManager.GoToState(cover, "Normal", false), "封面按钮缺少常态模板");
            var frame = new RenderTargetBitmap();
            await frame.RenderAsync(popular);
            var pixels = (await frame.GetPixelsAsync()).ToArray();
            var box = Bounds(cover, popular);
            var x = (int)((box.X + box.Width / 2) * frame.PixelWidth / popular.ActualWidth);
            var y = (int)((box.Y + box.Height / 2) * frame.PixelHeight / popular.ActualHeight);
            Require(x >= 0 && x < frame.PixelWidth && y >= 0 && y < frame.PixelHeight, "封面采样点超出热门订阅视图");
            var at = (y * frame.PixelWidth + x) * 4;
            Require(pixels[at + 2] - pixels[at + 1] > 75 && pixels[at + 2] - pixels[at] > 90,
                $"热门订阅封面常态被遮住，中心像素 BGRA 为 {pixels[at]}/{pixels[at + 1]}/{pixels[at + 2]}/{pixels[at + 3]}");
            await SaveProbeScreenAsync("mp-popular-poster-normal-screen.png");

            InvokeSubscriptionButton(cover);
            await UntilAsync(() => ReferenceEquals(opened, card.Media));
            range.SetValue(9);
            page.Release();
            await Task.Delay(400);
            Require(popular.ViewModel.MinRating == 7 && server.PopularReads == reads + 2, "离页后仍在应用上次评分");
            Require(server.Writes.Count == 0, "热门订阅封面打开详情产生了写入");
        }
    }
}
