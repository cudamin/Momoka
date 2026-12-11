using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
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
        _root.Children.Add(page);
        try
        {
            page.Attach(new MoviePilotSubscriptionsRequest(service, HomeLayout.MoviePilotMovies, _ => { }, media => opened = media));
            await LayoutAsync(page);
            var tab = Get<ToggleButton>(page, "PopularTabButton");
            Call(page, "OnTabClicked", tab, new RoutedEventArgs());
            var popular = Get<MoviePilotSubscriptionPopularView>(page, "Popular");
            await UntilAsync(() => popular.ViewModel.Items is [ { Poster.PixelWidth: > 0 } ]);
            await LayoutAsync(popular);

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
            Require(server.Writes.Count == 0, "热门订阅封面打开详情产生了写入");
        }
        finally
        {
            page.Release();
            _root.Children.Remove(page);
        }
    }
}
