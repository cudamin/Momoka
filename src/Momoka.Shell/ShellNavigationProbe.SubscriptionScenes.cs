using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 只在匿名传输边界提供不同宽高比的海报、剧照和分集图。产品图片解码、取色、匹配和权限照常运行。
    private static async Task SetSubscriptionArtworkAsync(SubscriptionProbeServer server)
    {
        server.SeriesOverview = "时隔七年，夏音回到海边的小城。最后一班列车驶过跨海大桥时，一封没有署名的信，带她重新走上那条未完的旅途。";
        server.SeriesCompanies = ["海岸映画", "灯塔工作室"];
        foreach (var (url, name) in new[]
        {
            ("4", "poster"), ("backdrop-4", "journey"), ("1", "orbit-poster"), ("backdrop-1", "orbit"),
            ("episode-1", "still-1"), ("episode-2", "still-2"), ("episode-3", "still-3")
        })
            server.ImageReplies[$"https://poster.invalid/{url}.png"] = await File.ReadAllBytesAsync(ResolveProbeAsset($"mp-{name}.jpg"));
    }

    private async Task SubscriptionScenesAsync()
    {
        var initial = ThemeHost.Current;
        var transparency = ThemeHost.TransparencyEnabled;
        var log = new List<string>();
        try
        {
            using var server = new SubscriptionProbeServer();
            await SetSubscriptionArtworkAsync(server);
            var (_, service) = SubscriptionService(server);
            var subscriptions = await service.SubscriptionsAsync(CancellationToken.None);
            var first = subscriptions.First(item => item.IsSeries);
            using var fixture = await CreateFixture().SelectDefaultAsync();
            fixture.Transport.Reply = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.Contains("/Episodes", StringComparison.Ordinal)
                ? Json(new { Items = new[] { new EmbyItem { Id = "episode", Type = EmbyItemType.Episode, ParentIndexNumber = 1,
                    IndexNumber = 1, SeriesId = "show", Path = "/library/01.mkv" } } })
                : Json(new { Items = new[] { new EmbyItem { Id = "show", Type = EmbyItemType.Series, ProviderIds = new() { ["Tmdb"] = "4" } } } }));
            if (_window!.IsMaximized) _window.ToggleMaximize();
            var page = new MoviePilotSubscriptionPage();
            ThemeHost.Register(page);
            using (MountProbePage(page))
            {
                var vm = page.ViewModel;
                page.Attach(new(service, first, fixture.Session.Capture(), _ => Task.CompletedTask, _ => { }, Settings: fixture.SettingsService));
                await UntilAsync(() => vm.IsReady && page.MediaViewModel.IsReady && page.MediaViewModel.Backdrop is not null
                    && page.MediaViewModel.Poster is not null && vm.PlayFirstCommand.CanExecute(null));
                Require(vm.Episodes.Count == 4 && vm.Episodes.Count(row => row.CanPlay) == 1
                    && vm.Episodes[1].Status == "已下载 · 待入库" && vm.Episodes[2].Status == "缺集", "匿名分集状态不符");
                foreach (var mode in new[] { UiThemes.ModeDark, UiThemes.ModeLight })
                {
                    ThemeHost.Apply(new UiSettings { Theme = UiThemes.DefaultId, AppearanceMode = mode, TransparencyEffects = true });
                    await UntilAsync(() => page.ActualTheme == (mode == UiThemes.ModeLight ? ElementTheme.Light : ElementTheme.Dark));
                    foreach (var width in new[] { 1440, 1240, 960, 760, 520, 360 })
                        await CaptureAsync(page, mode, width, width == 360 ? 740 : 820);
                }
                ThemeHost.Apply(UiThemes.Default);
                await CaptureAsync(page, "series", 1240, 820);
                var seasons = Get<MoviePilotMediaSeasonsView>(page, "MediaSeasons");
                var scroll = Get<ScrollViewer>(page, "DetailScroll");
                seasons.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                await LayoutAsync(page);
                seasons.ShowSubscriptionFiles();
                await UntilAsync(() => vm.Episodes.Take(3).All(row => row.Artwork is not null));
                await LayoutAsync(page);
                scroll.ChangeView(null, Bounds(seasons, (UIElement)scroll.Content).Top - 20, null, true);
                await LayoutAsync(page);
                await SaveProbeScreenAsync("scene-episodes-screen.png");
                server.FailStatistics = true;
                await vm.ReloadAsync();
                Require(vm.Episodes.Count == 0 && vm.LibraryBadge.Length == 0 && !vm.PlayFirstCommand.CanExecute(null),
                    "统计失败后仍保留入库结论或匹配目标");
                await CaptureAsync(page, "failed", 960, 740);
                server.FailStatistics = false;
                await vm.ReloadAsync();
                Require(vm.PlayFirstCommand.CanExecute(null) && vm.Episodes.Count == 4, "统计恢复没有重新匹配");
            }
            var movie = new MoviePilotSubscriptionPage();
            using (MountProbePage(movie))
            {
                movie.Attach(new(service, subscriptions.First(item => !item.IsSeries)));
                await UntilAsync(() => movie.MediaViewModel.Backdrop is not null && movie.ViewModel.IsReady && movie.MediaViewModel.IsReady);
                Require(movie.ViewModel.LibraryBadge == "已入库" && movie.ViewModel.PlayFirstVisibility == Visibility.Collapsed,
                    "电影无播放范围时误把入库当作可播");
                await CaptureAsync(movie, "movie", 1240, 820);
            }
            server.Items.Remove(4);
            server.SeriesTitle = "漫长的旅途：写给未来的第七封信与消失在地平线上的最后一班跨海列车";
            var discovery = new MoviePilotSubscriptionPage();
            using (MountProbePage(discovery))
            {
                discovery.Attach(new(service, null, Media: first.Media));
                await UntilAsync(() => discovery.MediaViewModel.IsReady && discovery.MediaViewModel.Backdrop is not null);
                Require(discovery.ViewModel.DetailSummaryVisibility == Visibility.Collapsed && discovery.MediaViewModel.SubscriptionSeasonCount == 0,
                    "未订阅媒体详情误报订阅摘要");
                foreach (var width in new[] { 1240, 760, 360 }) await CaptureAsync(discovery, "unsubscribed", width, 680);
            }
            using var blank = new SubscriptionProbeServer();
            var (_, noArt) = SubscriptionService(blank);
            var plain = new MoviePilotSubscriptionPage();
            using (MountProbePage(plain))
            {
                plain.Attach(new(noArt, (await noArt.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries)));
                await UntilAsync(() => plain.MediaViewModel.IsReady && plain.ViewModel.IsReady && !plain.MediaViewModel.PosterPending);
                await CaptureAsync(plain, "no-art", 760, 740);
                Require(plain.MediaViewModel.Backdrop is null && plain.MediaViewModel.Poster is null, "缺图场景带入了旧图");
            }
            Require(server.Writes.Count == 0 && blank.Writes.Count == 0, "查看详情向匿名服务提交了写入");
        }
        finally
        {
            ThemeHost.Apply(initial, transparency);
            ResizeInspect(1420, 980);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "subscription-scenes.txt"), log);
        }

        async Task CaptureAsync(MoviePilotSubscriptionPage target, string name, int width, int height)
        {
            ResizeProbeClient(width, height);
            await UntilAsync(() => Math.Abs(target.ActualWidth - width) < 2 && Math.Abs(target.ActualHeight - height) < 2);
            Get<ScrollViewer>(target, "DetailScroll").ChangeView(null, 0, null, true);
            await LayoutAsync(target);
            var actions = Bounds(Get<WrapRow>(target, "DetailActions"), target);
            var season = Bounds(Get<StackPanel>(target, "SeasonPanel"), target);
            var cover = Bounds(Get<Border>(target, "DetailPoster"), target);
            log.Add($"{name}-{width}x{height} {target.ActualTheme} scale={target.XamlRoot.RasterizationScale} actions={actions} season={season} cover={cover}");
            await SaveProbeScreenAsync($"scene-{name}-{width}-screen.png");
        }
    }
}
