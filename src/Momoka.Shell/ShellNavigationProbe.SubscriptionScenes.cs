using System.Net;
using Momoka.Configuration;
using Momoka.Shell.Localization;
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

    // 客户区按物理像素调整，XAML 排版异步到达。只有窗口没有应用尺寸时重发一次，
    // 不能用重复调窗掩盖页面本身没有收敛的布局。
    private async Task ResizeDetailClientAsync(MoviePilotSubscriptionPage page, int width, int height)
    {
        var handle = _window!.Handle;
        ResizeProbeClient(width, height);
        for (var attempt = 0; attempt < 200; attempt++)
        {
            page.UpdateLayout();
            var scale = page.XamlRoot.RasterizationScale;
            Require(Interop.Native.GetClientRect(handle, out var client), "订阅详情探针无法读取窗口尺寸");
            var resized = client.Width == Math.Round(width * scale) && client.Height == Math.Round(height * scale);
            if (resized && Math.Abs(page.ActualWidth - width) < 0.5 && Math.Abs(page.ActualHeight - height) < 0.5) return;
            if (attempt == 40 && !resized) ResizeProbeClient(width, height);
            await Task.Delay(25);
        }
        var root = page.XamlRoot;
        var host = Interop.Native.GetClientRect(handle, out var rect) ? $"{rect.Width}x{rect.Height}" : "未知";
        throw new TimeoutException($"订阅详情请求 {width}x{height}，缩放 {root.RasterizationScale}，客户区 {host}，XAML {root.Size}，页面 {page.ActualWidth}x{page.ActualHeight}");
    }

    private async Task SubscriptionScenesAsync()
    {
        var restoreTheme = ThemeHost.Capture();
        var log = new List<string>();
        try
        {
            using var server = new SubscriptionProbeServer();
            await SetSubscriptionArtworkAsync(server);
            var (_, service) = SubscriptionService(server);
            var subscriptions = await service.SubscriptionsAsync(CancellationToken.None);
            var first = subscriptions.First(item => item.IsSeries);
            using var fixture = await CreateFixture().SelectDefaultAsync();
            var playable = new EmbyItem
            {
                Id = "episode",
                Type = EmbyItemType.Episode,
                ParentIndexNumber = 1,
                IndexNumber = 1,
                SeriesId = "show",
                Path = "/library/01.mkv"
            };
            var playedEpisodes = new List<MoviePilotPlaybackTarget>();
            fixture.Transport.Reply = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.Contains("/Episodes", StringComparison.Ordinal)
                ? Json(new { Items = new[] { playable } })
                : Json(new { Items = new[] { new EmbyItem { Id = "show", Type = EmbyItemType.Series, ProviderIds = new() { ["Tmdb"] = "4" } } } }));
            if (_window!.IsMaximized) _window.ToggleMaximize();
            var page = new MoviePilotSubscriptionPage();
            ThemeHost.Register(page);
            using (MountProbePage(page))
            {
                var vm = page.ViewModel;
                var searches = new List<MoviePilotDetailSearch>();
                page.Attach(new(service, first, fixture.Session.Capture(), target => { playedEpisodes.Add(target); return Task.CompletedTask; }, _ => { },
                    Settings: fixture.SettingsService, OpenDetailSearch: searches.Add));
                await UntilAsync(() => vm.IsReady && page.MediaViewModel.IsReady && page.MediaViewModel.Backdrop is not null
                    && page.MediaViewModel.Poster is not null && vm.PlayFirstCommand.CanExecute(null));
                Require(vm.Episodes.Count == 4 && vm.Episodes.Count(row => row.CanPlay) == 1
                    && vm.Episodes[1].Status == "已下载 · 待入库" && vm.Episodes[2].Status == "缺集", "匿名分集状态不符");
                foreach (var mode in new[] { UiThemes.ModeDark, UiThemes.ModeLight })
                {
                    ThemeHost.Apply(new UiSettings { Theme = UiThemes.DefaultId, AppearanceMode = mode, TransparencyEffects = true });
                    await UntilAsync(() => page.ActualTheme == (mode == UiThemes.ModeLight ? ElementTheme.Light : ElementTheme.Dark));
                    foreach (var width in new[] { 1440, 1240, 960, 760, 520, 360 })
                    {
                        await CaptureAsync(page, mode, width, width == 360 ? 740 : 820);
                        if (width == 1240) await CheckSubscriptionBrandAsync(page, mode);
                        var tint = Get<Border>(page, "NarrowReadingTint");
                        var material = Get<Grid>(page, "StoreBackdropAcrylic");
                        Require(tint.Background is SolidColorBrush brush && brush.Color == ThemeHost.ToColor(ThemeHost.Current.Colors.Window)
                            && (page.ActualTheme == ElementTheme.Dark ? tint.Opacity is > 0.25 and < 0.5 : tint.Opacity is > 0 and < 0.25)
                            && (width >= 960 ? material.Visibility == Visibility.Collapsed : material.Opacity > 0.7),
                            $"{mode}-{width} 窄窗阅读色未随主题切换，或宽窗仍在压暗剧照");
                    }
                }
                ThemeHost.Apply(UiThemes.Default);
                await CaptureAsync(page, "series", 1240, 820);
                var seasons = Get<MoviePilotMediaSeasonsView>(page, "MediaSeasons");
                var scroll = Get<ScrollViewer>(page, "DetailScroll");
                await CheckDetailMenusAsync(page, searches);
                var expander = Descendants(seasons).OfType<Expander>().Single(control => control.IsExpanded);
                var toggle = (IExpandCollapseProvider)FrameworkElementAutomationPeer.CreatePeerForElement(expander)
                    .GetPattern(PatternInterface.ExpandCollapse);
                toggle.Collapse();
                await UntilAsync(() => !expander.IsExpanded && vm.Episodes.Count == 4);
                await LayoutAsync(page);
                toggle.Expand();
                await UntilAsync(() => expander.IsExpanded);
                await UntilAsync(() => vm.Episodes.Take(3).All(row => row.Artwork is not null));
                await LayoutAsync(page);
                scroll.ChangeView(null, Bounds(seasons, (UIElement)scroll.Content).Top - 20, null, true);
                await LayoutAsync(page);
                await SaveProbeScreenAsync("scene-episodes-screen.png");
                var shade = Get<Grid>(page, "StoreShade");
                Require(scroll.VerticalOffset > 0 && Bounds(shade, page).Bottom >= page.ActualHeight - 1,
                    "展开季后，阅读遮罩的下沿进入了可见正文");
                await CheckDetailFiltersAsync(page, expander);
                await CaptureAsync(page, "expanded", 360, 740);
                await OpenStatisticsAsync(page, narrow: true);
                var rendered = Descendants(expander).OfType<TextBlock>().Where(text =>
                    text.Name is "EpisodeStatus" or "EpisodeAired" && text.IsLoaded && text.Visibility == Visibility.Visible).ToArray();
                Require(rendered.Any(text => text.Text == "已下载 · 待入库") && rendered.All(text =>
                    !text.IsTextTrimmed && Bounds(text, page).Right <= page.ActualWidth && text.ActualHeight <= 21),
                    "窄窗剧集状态或播出日期被截断、越界或意外折行");
                await SaveProbeScreenAsync("scene-episodes-narrow-screen.png");
                server.NoLibrary = true;
                await vm.ReloadAsync();
                Require(vm.LibraryBadge == "未入库" && vm.DetailMetrics.Select(metric => metric.Value).SequenceEqual(["2 / 4", "0", "1", "3"])
                    && vm.PlayFirstVisibility == Visibility.Collapsed && !vm.PlayFirstCommand.CanExecute(null)
                    && !vm.Episodes.Any(row => row.CanPlay) && vm.PlaybackHint.Length == 0, "零入库剧集仍可播放或误把下载当入库");
                await CaptureAsync(page, "zero", 1240, 820);
                await CaptureAsync(page, "zero", 360, 740);
                server.NoLibrary = false;
                await vm.ReloadAsync();
                Require(vm.PlayFirstCommand.CanExecute(null), "恢复入库后没有播放入口");
                server.ThirdInLibrary = true;
                playable.IndexNumber = 3;
                playable.Path = "/library/03.mkv";
                await vm.ReloadAsync();
                Require(vm.PlayFirstLabel == "播放第 3 集" && !vm.Episodes[0].CanPlay && vm.Episodes[2].CanPlay
                    && vm.PlaybackStatus == "本季已入库 2 集，当前账号可播 1 集", "首个已入库的集与首个可播的集混淆");
                await CaptureAsync(page, "third", 960, 740);
                InvokeSubscriptionButton(Get<Button>(page, "PlayMediaLibraryItem"));
                await UntilAsync(() => playedEpisodes.Count == 1);
                var owner = fixture.Session.Capture().UserStateOwner;
                var sent = playedEpisodes.Single();
                Require(sent.Item.IndexNumber == 3 && ReferenceEquals(sent.Item.Source?.UserStateOwner, owner)
                    && ReferenceEquals(sent.Parent?.Source?.UserStateOwner, owner) && sent.Episodes.Count > 0
                    && sent.Episodes.All(item => ReferenceEquals(item.Source?.UserStateOwner, owner)), "送播的剧集、父级或队列未保留匹配账号");
                server.ThirdInLibrary = false;
                playable.IndexNumber = 1;
                playable.Path = "/library/01.mkv";
                server.FailStatistics = true;
                await vm.ReloadAsync();
                Require(vm.Episodes.Count == 0 && vm.LibraryBadge.Length == 0 && !vm.PlayFirstCommand.CanExecute(null),
                    "统计失败后仍保留入库结论或匹配目标");
                await CaptureAsync(page, "failed", 960, 740);
                var inlineRetry = Descendants(expander).OfType<Button>().Single(button => button.Name == "RefreshSeasonFiles");
                var filters = Descendants(expander).OfType<StackPanel>().Single(panel => panel.Name == "SeasonFileControls");
                Require(filters.Visibility == Visibility.Collapsed && inlineRetry.Visibility == Visibility.Visible && inlineRetry.IsEnabled,
                    "文件统计失败仍出现空筛选，或缺失季内刷新入口");
                inlineRetry.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                await LayoutAsync(page);
                await SaveProbeScreenAsync("scene-failed-season-screen.png");
                server.FailStatistics = false;
                InvokeSubscriptionButton(inlineRetry);
                await UntilAsync(() => vm.IsReady && !vm.NoticeOpen && vm.PlayFirstCommand.CanExecute(null));
                Require(vm.Episodes.Count == 4 && filters.Visibility == Visibility.Visible && inlineRetry.Visibility == Visibility.Collapsed,
                    "季内刷新未恢复原筛选和播放匹配");
            }
            var movie = new MoviePilotSubscriptionPage();
            using (MountProbePage(movie))
            {
                movie.Attach(new(service, subscriptions.First(item => !item.IsSeries)));
                await UntilAsync(() => movie.MediaViewModel.Backdrop is not null && movie.ViewModel.IsReady && movie.MediaViewModel.IsReady);
                Require(movie.ViewModel.LibraryBadge == "已入库" && movie.ViewModel.PlayFirstVisibility == Visibility.Collapsed,
                    "电影无播放范围时误把入库当作可播");
                await CaptureAsync(movie, "movie", 1240, 820);
                var title = subscriptions.First(item => !item.IsSeries);
                var linked = new EmbyItem
                {
                    Id = "feature",
                    Name = "星际远航",
                    Type = EmbyItemType.Movie,
                    RunTimeTicks = TimeSpan.FromMinutes(132).Ticks,
                    Path = "/媒体库/电影/星际远航.mkv",
                    ProviderIds = new() { ["Tmdb"] = title.Media.MediaId! }
                };
                var played = new List<MoviePilotPlaybackTarget>();
                fixture.Transport.Reply = (_, _) => Task.FromResult(Json(new { Items = new[] { linked } }));
                movie.Attach(new(service, title, fixture.Session.Capture(), target => { played.Add(target); return Task.CompletedTask; }));
                var vm = movie.ViewModel;
                await UntilAsync(() => vm.IsReady && movie.MediaViewModel.IsReady && vm.PlayFirstCommand.CanExecute(null)
                    && movie.MediaViewModel.Backdrop is not null);
                foreach (var resume in new[] { false, true })
                {
                    if (resume)
                    {
                        linked.UserData = new() { PlaybackPositionTicks = TimeSpan.FromMinutes(17).Ticks };
                        await vm.ReloadAsync();
                    }
                    var label = resume ? "继续播放" : "播放";
                    Require(vm.PlayFirstLabel == label && vm.DetailMetrics.Count == 0 && vm.Episodes.Single().Episode.Number == 0,
                        $"电影不应出现集号或剧集统计：{vm.PlayFirstLabel}");
                    await CaptureAsync(movie, resume ? "resume" : "play", 1240, 820);
                    await CaptureAsync(movie, resume ? "resume" : "play", 360, 740);
                    Require(Get<TextBlock>(movie, "PlayLabel") is { Visibility: Visibility.Visible, IsTextTrimmed: false }
                        && Get<TextBlock>(movie, "SubscribeText") is { Text: "取消订阅", Visibility: Visibility.Visible, IsTextTrimmed: false },
                        "电影窄窗没有同时说清播放动作与取消订阅");
                    var count = played.Count;
                    InvokeSubscriptionButton(Get<Button>(movie, "PlayMediaLibraryItem"));
                    await UntilAsync(() => played.Count > count);
                    Require(played.Count == count + 1 && played[^1].Item.Id == "feature" && played[^1].Item.HasResumePosition == resume
                        && ReferenceEquals(played[^1].Item.Source?.UserStateOwner, fixture.Session.Capture().UserStateOwner)
                        && played[^1].Parent is null && played[^1].Episodes.Count == 0, "电影播放入口目标或续播状态不符");
                }
                linked.ProviderIds["Tmdb"] = "999";
                await vm.ReloadAsync();
                Require(vm.LibraryBadge == "已入库" && vm.PlayFirstVisibility == Visibility.Collapsed
                    && vm.PlaybackHint == "当前账号未匹配到可播放的内容。", "未匹配影片时仍显示播放或丢失入库状态");
                await CaptureAsync(movie, "unmatched", 760, 740);
                linked.ProviderIds["Tmdb"] = title.Media.MediaId!;
                server.NoLibrary = true;
                foreach (var pending in new[] { false, true })
                {
                    server.MovieDownloaded = pending;
                    await vm.ReloadAsync();
                    Require(vm.PlayFirstVisibility == Visibility.Collapsed && !vm.PlayFirstCommand.CanExecute(null)
                        && vm.LibraryBadge == (pending ? "已下载 · 待入库" : "未入库") && vm.PlaybackHint.Length == 0,
                        "电影未入库和已下载待入库未区分");
                    await CaptureAsync(movie, pending ? "movie-pending" : "movie-zero", 760, 740);
                }
                server.MovieDownloaded = server.NoLibrary = false;
                server.EmptyStatistics = true;
                await vm.ReloadAsync();
                await LayoutAsync(movie);
                Require(vm.LibraryBadge.Length == 0 && !vm.PlayFirstCommand.CanExecute(null)
                    && Get<TextBlock>(movie, "PlaybackHint") is { Visibility: Visibility.Visible, Text: "入库状态未知" },
                    "电影统计无零号记录时入库状态不明确");
                await CaptureAsync(movie, "movie-unknown", 520, 740);
                server.EmptyStatistics = false;
                server.FailStatistics = true;
                await vm.ReloadAsync();
                Require(vm.LibraryBadge.Length == 0 && vm.PlaybackHint.Length == 0 && !vm.PlayFirstCommand.CanExecute(null)
                    && vm.DetailMetrics.Count == 0, "电影统计失败时误报未入库或仍有播放入口");
                await CaptureAsync(movie, "movie-failed", 520, 740);
                server.FailStatistics = false;
                await RetryStatisticsAsync(movie);
                Require(vm.PlayFirstLabel == "继续播放" && played.Count == 2, "电影重试后没有恢复续播或自动起播");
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
                foreach (var width in new[] { 1240, 760, 360 })
                {
                    await CaptureAsync(discovery, "unsubscribed", width, 680);
                    var heading = Get<TextBlock>(discovery, "MediaTitle");
                    var cover = Bounds(Get<Border>(discovery, "DetailPoster"), discovery);
                    Require(width == 1240 ? !heading.IsTextTrimmed && Bounds(Get<StackPanel>(discovery, "HeroContent"), discovery).Bottom <= cover.Bottom + 1
                        : heading.ActualHeight <= heading.LineHeight * 2 + 1, $"{width} 宽长片名没有利用海报高度或挤走操作");
                }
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
            restoreTheme();
            ResizeInspect(1420, 980);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "subscription-scenes.txt"), log);
        }

        async Task RetryStatisticsAsync(MoviePilotSubscriptionPage target)
        {
            var retry = Get<Button>(target, "RetrySubscriptionFiles");
            Require(retry.IsLoaded && retry.IsEnabled && retry.Visibility == Visibility.Visible
                && retry.Content as string == "重试" && target.ViewModel.NoticeOpen, "统计失败没有显示重试入口");
            InvokeSubscriptionButton(retry);
            await UntilAsync(() => target.ViewModel.IsReady && !target.ViewModel.NoticeOpen
                && target.ViewModel.LibraryBadge.Length > 0 && retry.Visibility == Visibility.Collapsed);
        }

        async Task CaptureAsync(MoviePilotSubscriptionPage target, string name, int width, int height)
        {
            await ResizeDetailClientAsync(target, width, height);
            Get<ScrollViewer>(target, "DetailScroll").ChangeView(null, 0, null, true);
            await LayoutAsync(target);
            RequireActionBounds(target);
            RequireCompactHeading(target);
            var play = Get<Button>(target, "PlayMediaLibraryItem");
            var search = Get<Button>(target, "SearchSubscription");
            var primary = play.Visibility == Visibility.Visible ? play : search;
            Require(Math.Abs(Bounds(primary, target).Left - Bounds(Get<Border>(target, "DetailPoster"), target).Left) <= 1
                && primary.IsEnabled && Bounds(primary, target).Bottom <= target.ActualHeight
                && (play.Visibility == Visibility.Visible) == target.ViewModel.PlayFirstCommand.CanExecute(null),
                $"{name}-{width} 主操作未对齐、失效、越界或播放可见性不正确");
            if (!new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast) RequireAccentSurface([primary]);
            var actions = Bounds(Get<Grid>(target, "HeroCommands"), target);
            var season = Bounds(Get<StackPanel>(target, "SeasonPanel"), target);
            var cover = Bounds(Get<Border>(target, "DetailPoster"), target);
            var header = Bounds(Get<Grid>(target, "HeroGrid"), target);
            var info = Bounds(Get<StackPanel>(target, "HeroContent"), target);
            var metrics = Bounds(Get<ItemsControl>(target, "SummaryMetrics"), target);
            log.Add($"{name}-{width}x{height} {target.ActualTheme} scale={target.XamlRoot.RasterizationScale} actions={actions} season={season} cover={cover} header={header} info={info} metrics={metrics}");
            await SaveProbeScreenAsync($"scene-{name}-{width}-screen.png");
        }
    }

    private MenuFlyoutItem[] DetailMenuItems() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
        .Where(popup => popup.IsOpen && popup.Child is not null)
        .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>().Where(item => item.IsLoaded).ToArray();

    private async Task CaptureDetailMenuAsync(string file, MenuFlyoutItem item)
    {
        await LayoutAsync(item);
        var popups = PopupContaining(item);
        RequirePosterMenu(NativePanelContrast, inFrame: true, expectDetail: true);
        await SaveProbeScreenAsync(file, popups);
        Require(popups.Any(popup => popup.IsOpen) && DetailMenuItems().Contains(item), $"拍摄 {file} 时菜单已关闭或被替换");
    }

    private async Task CheckSubscriptionBrandAsync(MoviePilotSubscriptionPage page, string mode)
    {
        // 从真实按钮打开菜单。只改变这次打开的行状态，不执行文件统计或订阅操作。
        var anchor = Get<Button>(page, "MoreActions");
        InvokeSubscriptionButton(anchor);
        await UntilAsync(() => Get<MenuFlyout?>(page, "_activeActionMenu") is { IsOpen: true });
        var menu = Get<MenuFlyout>(page, "_activeActionMenu");
        var item = menu.Items.OfType<MenuFlyoutItem>().Single(row => row.Text == "文件统计");
        try
        {
            await LayoutAsync(item);
            var root = PanelPart<Grid>(item, "LayoutRoot");
            var common = VisualStateManager.GetVisualStateGroups(root).Single(group => group.Name == "CommonStates");
            var label = PanelPart<TextBlock>(root, "TextBlock");
            var icon = PanelPart<ContentPresenter>(root, "IconContent");
            var mark = PanelPart<Viewbox>(root, "MoviePilotBrandMark");
            var host = (ContentControl)mark.Child;
            var canvas = Descendants(host).OfType<Canvas>().Single();
            Require(item.IsEnabled && item.ActualTheme == page.ActualTheme && PanelVisible(icon) && PanelVisible(mark),
                $"{mode} 订阅详情菜单未沿用页面主题，或缺少动作图标和品牌标记");
            foreach (var state in new[] { "Normal", "PointerOver", "Pressed", "Disabled" })
            {
                if (state == "Disabled") item.IsEnabled = false;
                else Require(VisualStateManager.GoToState(item, state, false), "订阅详情菜单缺少状态 " + state);
                await LayoutAsync(item);
                // Canvas 里的自由路径按几何数据绘制，布局槽可以为零。应量映射到标记内的图形边界。
                var paths = canvas.Children.OfType<Microsoft.UI.Xaml.Shapes.Path>().ToArray();
                Require(PanelVisible(host) && PanelVisible(canvas) && host.Opacity > 0 && canvas.Opacity > 0 && mark.Opacity > 0,
                    $"{mode}/{state} 订阅菜单标记宿主不可见");
                foreach (var path in paths)
                {
                    var bounds = path.TransformToVisual(mark).TransformBounds(path.Data.Bounds);
                    Require(path.IsLoaded && path.Visibility == Visibility.Visible && path.Opacity > 0
                        && bounds.Width > 0 && bounds.Height > 0 && bounds.X >= 0 && bounds.Y >= 0
                        && bounds.Right <= mark.ActualWidth && bounds.Bottom <= mark.ActualHeight,
                        $"{mode}/{state} 订阅菜单标记路径 {bounds}，宿主 {mark.ActualWidth}×{mark.ActualHeight}");
                }
                var expected = BrushColor(PanelSdkBrush(item, "MenuFlyoutItemForeground" + (state == "Normal" ? "" : state)));
                Require(common.CurrentState?.Name == state && expected.A > 0 && BrushColor(label.Foreground) == expected
                    && BrushColor(icon.Foreground) == expected && BrushColor(item.Icon?.Foreground) == expected
                    && BrushColor(host.Foreground) == expected && paths.Length == 3 && paths.All(path => BrushColor(path.Fill) == expected),
                    $"{mode} 订阅详情菜单 {state}/{common.CurrentState?.Name} 应为 {expected}，正文 {BrushColor(label.Foreground)}，"
                    + $"图标 {BrushColor(icon.Foreground)}/{BrushColor(item.Icon?.Foreground)}，宿主 {BrushColor(host.Foreground)}，标记 {string.Join(",", paths.Select(path => BrushColor(path.Fill)))}");
            }
            await CaptureDetailMenuAsync($"scene-more-menu-{mode}-disabled-screen.png", item);
        }
        finally { menu.Hide(); }
        await UntilAsync(() => !menu.IsOpen && !DetailMenuItems().Contains(item));
    }

    private async Task CheckDetailMenusAsync(MoviePilotSubscriptionPage page, List<MoviePilotDetailSearch> searches)
    {
        var picker = Get<MoviePilotSitePicker>(page, "SearchSitePicker");
        var search = Get<Button>(page, "SearchSubscription");
        foreach (var (choice, confirm) in new[] { ("搜索字幕", false), ("按标题搜索", true), ("按 IMDb 搜索", true), ("搜索字幕", true) })
        {
            var before = searches.Count;
            InvokeSubscriptionButton(search);
            await UntilAsync(() => DetailMenuItems().Any(entry => entry.Text == choice));
            var items = DetailMenuItems();
            Require(items.Select(entry => entry.Text).SequenceEqual(["按标题搜索", "按 IMDb 搜索", "搜索字幕"]),
                "搜索菜单缺项或顺序变化");
            var selected = items.Single(entry => entry.Text == choice);
            if (search.ContentTemplate is not null) await RequireChevronAsync(search, true);
            if (!confirm) await CaptureDetailMenuAsync("scene-search-menu-screen.png", selected);
            RequireDetailMenuAnchor(search, open: true);
            new MenuFlyoutItemAutomationPeer(selected).Invoke();
            await UntilAsync(() => picker.CurrentDialog is { IsPrimaryButtonEnabled: true } dialog && dialog.ViewModel.Sites.Count > 0);
            var sites = picker.CurrentDialog!;
            await LayoutAsync((FrameworkElement)sites.Content);
            RequirePosterControls(sites, $"{PanelThemeTag}-detail-sites");
            if (confirm) ClickDialogPrimary(sites);
            else
            {
                await SaveProbeScreenAsync("scene-site-picker-screen.png", PopupContaining(sites));
                InvokeSubscriptionButton(Get<Button>(sites, "CloseSiteDialog"));
            }
            await UntilAsync(() => picker.CurrentDialog is null && DetailMenuItems().Length == 0);
            await LayoutAsync(page);
            RequireDetailMenuAnchor(search, open: false);
            Require(searches.Count == before + (confirm ? 1 : 0), choice + " 取消后仍跳转或确认回调不唯一");
            if (confirm)
                Require(searches[^1].Media.Season == 1 && searches[^1].Options.Subtitles == (choice == "搜索字幕")
                    && searches[^1].Options.Area == (choice == "按 IMDb 搜索" ? "imdbid" : "title")
                    && searches[^1].Sites is null, choice + " 没有保留搜索范围、季或默认站点");
        }
        await OpenStatisticsAsync(page, narrow: false);
    }

    private static void RequireDetailMenuAnchor(Button anchor, bool open)
    {
        if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast) return;
        var expected = open ? ControlBackgroundBrushes.FixedHover : 0;
        Require(anchor.Background is AcrylicBrush brush && Math.Abs(brush.Opacity - expected) < 0.001,
            $"{anchor.Name} 的当前入口反馈与菜单开合不一致，期望不透明度 {expected}");
    }

    private async Task OpenStatisticsAsync(MoviePilotSubscriptionPage page, bool narrow)
    {
        InvokeSubscriptionButton(Get<Button>(page, "MoreActions"));
        await UntilAsync(() => DetailMenuItems().Any(entry => entry.Text == "文件统计"));
        var menu = DetailMenuItems();
        Require(new[] { "暂停订阅", "重置订阅", "编辑", "搜索", "刷新", "取消订阅" }.All(text => menu.Count(item => item.Text == text) == 1),
            "更多菜单缺失或重复订阅管理入口");
        var statistics = menu.Single(item => item.Text == "文件统计");
        if (!narrow) await CaptureDetailMenuAsync("scene-more-menu-screen.png", statistics);
        RequireDetailMenuAnchor(Get<Button>(page, "MoreActions"), open: true);
        new MenuFlyoutItemAutomationPeer(statistics).Invoke();
        await UntilAsync(() => page.MediaViewModel.Seasons.Any(row => row.Expanded && row.Files is not null));
        await LayoutAsync(page);
        var scroll = Get<ScrollViewer>(page, "DetailScroll");
        var filter = Descendants(page).OfType<ComboBox>().Single(control => control.Name == "EpisodeFilter"
            && control.IsLoaded && control.ActualHeight > 0);
        await UntilAsync(() => scroll.VerticalOffset > 0 && Bounds(filter, page).Bottom < page.ActualHeight - 40);
        await LayoutAsync(page);
        await SaveProbeScreenAsync(narrow ? "scene-statistics-narrow-screen.png" : "scene-statistics-screen.png");
        RequireDetailMenuAnchor(Get<Button>(page, "MoreActions"), open: false);
        var season = Descendants(page).OfType<Expander>().Single(control => control.IsExpanded);
        var header = Bounds(season, scroll);
        var selector = Bounds(filter, scroll);
        Require(header.Top >= 36 && selector.Top > header.Top && selector.Bottom < scroll.ViewportHeight - 40,
            $"文件统计定位后季标题或筛选器被遮挡：窗口 {page.ActualWidth}，季 {header}，筛选 {selector}");
    }

    private async Task CheckDetailFiltersAsync(MoviePilotSubscriptionPage page, Expander expander)
    {
        var filter = Descendants(expander).OfType<ComboBox>().Single(control => control.Name == "EpisodeFilter");
        var vm = page.ViewModel;
        var summary = vm.DetailMetrics;
        foreach (var (index, numbers) in new (int, int[])[] { (1, [1]), (2, [2, 3, 4]), (3, [2]), (4, [3, 4]), (0, [1, 2, 3, 4]) })
        {
            filter.IsDropDownOpen = true;
            await UntilAsync(() => filter.ContainerFromIndex(index) is ComboBoxItem { IsLoaded: true });
            // SelectionItem 是数据项的自动化模式，视觉容器只负责展示。
            var peer = new ComboBoxItemDataAutomationPeer(filter.Items[index], new ComboBoxAutomationPeer(filter));
            var selection = peer.GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider
                ?? throw new InvalidOperationException($"第 {index} 个筛选项没有选择模式");
            selection.Select();
            filter.IsDropDownOpen = false;
            await UntilAsync(() => vm.FilterIndex == index);
            await LayoutAsync(page);
            Require(vm.Episodes.Select(row => row.Episode.Number).SequenceEqual(numbers)
                && ReferenceEquals(summary, vm.DetailMetrics) && vm.PlayFirstLabel == "播放第 1 集"
                && vm.PlaybackStatus == "本季已入库 1 集，当前账号可播 1 集"
                && vm.Episodes.All(row => row.CanPlay == (row.Episode.Number == 1)), $"筛选 {index} 改写了统计或播放目标");
            if (index == 3) await SaveProbeScreenAsync("scene-pending-screen.png");
        }
    }

    private async Task SubscriptionActionsAsync()
    {
        // 六个操作同时可见，检查播放匹配、极窄布局和预告菜单的迟到响应。
        var backdropGate = Pending<bool>();
        using var server = new SubscriptionProbeServer { Anime = true, ImageGate = backdropGate, ImageGateUrl = "backdrop-4.png" };
        await SetSubscriptionArtworkAsync(server);
        var (_, service) = SubscriptionService(server);
        var item = (await service.SubscriptionsAsync(CancellationToken.None)).First(subscription => subscription.IsSeries);
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var show = new EmbyItem
        {
            Id = "show",
            Type = EmbyItemType.Series,
            ProviderIds = new() { ["Tmdb"] = "4" },
            LocalTrailerCount = 1,
            RemoteTrailers = [new() { Name = "官方预告", Url = "https://trailers.invalid/watch" }]
        };
        var episode = new EmbyItem
        {
            Id = "linked",
            Type = EmbyItemType.Episode,
            ParentIndexNumber = 1,
            IndexNumber = 1,
            SeriesId = "show",
            Path = "/library/01.mkv",
            RunTimeTicks = TimeSpan.FromMinutes(24).Ticks,
            UserData = new() { PlaybackPositionTicks = TimeSpan.FromMinutes(5).Ticks }
        };
        var released = Pending<bool>();
        var cancelled = Pending<bool>();
        var hold = false;
        var fail = false;
        var reads = 0;
        fixture.Transport.Reply = async (request, token) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (!path.EndsWith("/LocalTrailers", StringComparison.Ordinal))
                return Json(new { Items = new[] { path.Contains("/Episodes", StringComparison.Ordinal) ? episode : show } });
            reads++;
            if (hold)
            {
                using var registration = token.Register(() => cancelled.TrySetResult(true));
                await released.Task;
            }
            return fail ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : Json(new[]
                {
                    new EmbyItem { Id = "blocked", Name = "无权播放", Type = EmbyItemType.Trailer, PlayAccess = "None" },
                    new EmbyItem { Id = "trailer", Name = "院线预告", Type = EmbyItemType.Trailer }
                });
        };
        var launcher = new AniBtRecordingLauncher();
        var played = new List<string>();
        var page = new MoviePilotSubscriptionPage();
        page.SetStorePreviewActive(false);
        ThemeHost.Register(page);
        var restoreTheme = ThemeHost.Capture();
        var language = UiText.Language;
        var log = new List<string>();
        var topMost = _window!.TopMost;
        using var mount = MountProbePage(page);
        try
        {
            page.Attach(new(service, item, fixture.Session.Capture(), _ => throw new InvalidOperationException("预告调用了正片播放"),
                Launcher: launcher, SearchAniBt: _ => { }, PlayTrailer: trailer => { played.Add(trailer.Id); return Task.CompletedTask; }));
            await UntilAsync(() => page.MediaViewModel.CanInteract && page.ViewModel.PlayFirstCommand.CanExecute(null)
                && page.MediaViewModel.TrailerButtonVisibility == Visibility.Visible && page.MediaViewModel.AniBtVisibility == Visibility.Visible);
            Require(page.ViewModel.PlayFirstLabel == "继续第 1 集", "剧集续播文案没有保留集号");
            var trailerButton = Get<Button>(page, "PlaySubscriptionTrailer");
            var commands = Get<Grid>(page, "HeroCommands");
            Require(Descendants(commands).OfType<Button>().Count(button => button.Visibility == Visibility.Visible) == 6, "未覆盖完整操作排");
            // 先固定同一宽度让剧照迟到，随后只改变宽度，分别验证两种布局变化。
            await ResizeDetailClientAsync(page, 922, 800);
            await UntilAsync(() => Volatile.Read(ref server.GatedPortraitRequestCount) > 0 && page.MediaViewModel.Poster is not null);
            await LayoutAsync(page);
            var sheet = Get<Grid>(page, "BodyRow");
            var prose = Get<TextBlock>(page, "HeroOverviewText");
            var beforeImage = (Top: Bounds(sheet, page).Top, Width: prose.MaxWidth);
            Require(page.MediaViewModel.Backdrop is null && beforeImage.Top > 0, "未覆盖剧照等待中的正文");
            await SaveProbeScreenAsync("scene-backdrop-waiting-screen.png");
            backdropGate.TrySetResult(true);
            await UntilAsync(() => page.MediaViewModel.Backdrop is not null && Get<Grid>(page, "StoreBackdrop").ActualHeight > 0);
            await LayoutAsync(page);
            var afterImage = (Top: Bounds(sheet, page).Top, Width: prose.MaxWidth);
            await SaveProbeScreenAsync("scene-backdrop-ready-screen.png");
            Require(Math.Abs(beforeImage.Top - afterImage.Top) <= 1 && Math.Abs(beforeImage.Width - afterImage.Width) <= 1,
                $"922 DIP 剧照迟到导致正文或简介跳动：{beforeImage} → {afterImage}");
            (int Width, double PictureHeight, double PictureLeft, double BodyTop, double ActionTop)? previous = null;
            async Task ResizeAsync(int width)
            {
                await ResizeDetailClientAsync(page, width, 800);
                RequireActionBounds(page);
                RequireCompactHeading(page);
                var overview = Get<TextBlock>(page, "HeroOverviewText");
                Require(page.MediaViewModel.OverviewTransition > 0 || overview.MaxWidth == 520,
                    $"窄窗简介宽度在 {width} 受内容高度反向影响：{overview.MaxWidth}");
                var cover = Bounds(Get<Border>(page, "DetailPoster"), page);
                var body = Bounds(Get<Grid>(page, "BodyRow"), page);
                var actions = Bounds(commands, page);
                Require(Math.Abs(cover.Left - body.Left) <= 1 && Math.Abs(actions.Left - body.Left) <= 1
                    && actions.Bottom < page.ActualHeight && actions.Right <= body.Right + 1,
                    $"调宽到 {width} 后操作、海报与正文未对齐：{actions} / {body} / {cover}");
                var picture = Bounds(Get<Grid>(page, "StoreBackdrop"), page);
                var metrics = Bounds(Get<ItemsControl>(page, "SummaryMetrics"), page);
                if (new Windows.UI.ViewManagement.UISettings().TextScaleFactor == 1)
                    Require(metrics.Height <= 46, $"{width} 宽时四项短统计不应折到第二行：{metrics}");
                log.Add($"{page.ActualWidth} {page.ActualTheme} {UiText.Language} actions={actions} cover={cover} body={body} picture={picture} overview={overview.MaxWidth} metrics={metrics}");
                if (previous is { } last && Math.Abs(width - last.Width) == 1 && width is >= 920 and <= 923)
                    Require(Math.Abs(last.PictureHeight - picture.Height) <= 3 && Math.Abs(last.PictureLeft - picture.Left) <= 4
                        && Math.Abs(last.BodyTop - body.Top) <= 3, $"{last.Width} → {width} 剧照或正文突变：{last} / {picture} / {body}");
                if (previous is { } compact && Math.Abs(width - compact.Width) == 1 && width is >= 520 and <= 530)
                    Require(Math.Abs(compact.ActionTop - actions.Top) <= 2 && Math.Abs(compact.BodyTop - body.Top) <= 2,
                        $"{compact.Width} → {width} 摘要换栏时操作排或正文跳动：{compact} / {actions} / {body}");
                previous = (width, picture.Height, picture.Left, body.Top, actions.Top);
            }
            foreach (var width in new[] { 1501, 1500, 1499, 1350, 1240, 1153, 1152, 1151, 1040, 960, 923, 922, 921, 920, 840, 760, 680, 601, 600, 599, 560, 536 }
                .Concat(Enumerable.Range(520, 11).Reverse())
                .Concat(Enumerable.Range(0, 39).Select(index => 512 - index * 4)))
            {
                await ResizeAsync(width);
                if (width is 922 or 921 or 840 or 524 or 520 or 360) await SaveProbeScreenAsync($"scene-controls-{width}-screen.png");
                if (width == 360)
                {
                    var play = Get<Button>(page, "PlayMediaLibraryItem");
                    var target = page.ViewModel.PlayFirstName;
                    Require(new ButtonAutomationPeer(play).GetName() == target && Equals(ToolTipService.GetToolTip(play), target)
                        && target.StartsWith("继续第 1 集", StringComparison.Ordinal)
                        && new ButtonAutomationPeer(trailerButton).GetName() == "预告片" && Equals(ToolTipService.GetToolTip(trailerButton), "预告片"),
                        "最窄窗正片或预告按钮丢失名称和提示");
                    Require(play.Focus(FocusState.Keyboard) && play.FocusState == FocusState.Keyboard, "无法用键盘聚焦正片按钮");
                    await LayoutAsync(page);
                    await SaveProbeScreenAsync("scene-controls-focus-screen.png");
                    if (new Windows.UI.ViewManagement.UISettings().TextScaleFactor == 1)
                        Require(Descendants(play).OfType<TextBlock>().Any(label => label.Visibility == Visibility.Visible
                            && label.ActualWidth > 0 && !label.IsTextTrimmed && label.Text.Contains('1')), "最窄窗正片按钮只剩三角形，缺少目标集号");
                }
            }
            foreach (var palette in UiThemes.All)
            {
                ThemeHost.Apply(palette);
                await LayoutAsync(page);
                await SaveProbeScreenAsync($"scene-controls-{palette.Id}-screen.png");
            }
            ThemeHost.Apply(new UiSettings { Theme = UiThemes.DefaultId, AppearanceMode = UiThemes.ModeSystem });
            await LayoutAsync(page);
            await SaveProbeScreenAsync($"scene-system-{page.ActualTheme}-screen.png");
            restoreTheme();
            UiText.Language = UiLanguages.English;
            await page.ViewModel.ReloadAsync();
            Require(page.ViewModel.PlayFirstLabel == "Resume episode 1" && page.ViewModel.FileRemainder == "Not in library 3"
                && page.ViewModel.Episodes[0].PlayName.StartsWith("Resume · Ep. 1", StringComparison.Ordinal)
                && page.ViewModel.Episodes[0].SearchName.StartsWith("Search resources · Ep. 1", StringComparison.Ordinal),
                "英文续播或未入库摘要没有使用动态资源");
            var commandsInEnglish = page.BuildMoreMenu().Items.OfType<MenuFlyoutItem>().Select(item => item.Text);
            Require(commandsInEnglish.SequenceEqual(["Pause subscription", "Reset subscription", "Edit", "Search",
                "File statistics", "Refresh", "Unsubscribe"]), "更多菜单未随语言切换：" + string.Join(" / ", commandsInEnglish));
            foreach (var width in new[] { 360, 386, 420, 480, 520, 600, 760, 921, 922, 921, 760, 921, 960, 1152, 1239, 1240 })
            {
                await ResizeAsync(width);
                if (width is 360 or 600 or 922) await SaveProbeScreenAsync($"scene-english-{width}-screen.png");
            }
            UiText.Language = language;
            await page.ViewModel.ReloadAsync();
            await LayoutAsync(page);
            await SaveProbeScreenAsync("scene-controls-wide-screen.png");

            async Task<MenuFlyoutItem> OptionAsync(string title)
            {
                await UntilAsync(() => DetailMenuItems().Any(entry => entry.Text.StartsWith(title, StringComparison.Ordinal)));
                return DetailMenuItems().Single(entry => entry.Text.StartsWith(title, StringComparison.Ordinal));
            }

            // 先稳定宿主层级，避免拍屏时才置顶导致 WinUI 收起已打开的菜单。
            _window.TopMost = true;
            await LayoutAsync(page);
            InvokeSubscriptionButton(trailerButton);
            var local = await OptionAsync("院线预告");
            Require(DetailMenuItems().Length == 2 && DetailMenuItems().Any(item => item.Text.StartsWith("官方预告", StringComparison.Ordinal))
                && DetailMenuItems().All(item => !item.Text.StartsWith("无权播放", StringComparison.Ordinal)),
                "本地预告权限或官方预告菜单不符");
            await CaptureDetailMenuAsync("scene-trailer-screen.png", local);
            RequireDetailMenuAnchor(trailerButton, open: true);
            // Popup 离树早于 FlyoutBase.Closed，入口反馈在后者恢复。
            var trailerClosed = false;
            Get<MenuFlyout>(page, "_trailerMenu").Closed += (_, _) => trailerClosed = true;
            new MenuFlyoutItemAutomationPeer(local).Invoke();
            await UntilAsync(() => trailerClosed && played.Count == 1 && DetailMenuItems().Length == 0);
            RequireDetailMenuAnchor(trailerButton, open: false);
            Require(played.Single() == "trailer" && launcher.Urls.Count == 0, "本地预告没有交给预告回调");
            fail = true;
            InvokeSubscriptionButton(trailerButton);
            var remote = await OptionAsync("官方预告");
            Require(DetailMenuItems().Any(entry => !entry.IsEnabled && entry.Text.Contains("失败", StringComparison.Ordinal)),
                "本地预告读取失败未提示或远程选项丢失");
            new MenuFlyoutItemAutomationPeer(remote).Invoke();
            await UntilAsync(() => launcher.Urls.Count == 1 && DetailMenuItems().Length == 0);
            Require(launcher.Urls.Single() == "https://trailers.invalid/watch", "预告链接没有交给匿名启动器");

            fail = false;
            hold = true;
            InvokeSubscriptionButton(trailerButton);
            await UntilAsync(() => reads == 3 && DetailMenuItems().Any(entry => !entry.IsEnabled));
            Get<MenuFlyout>(page, "_trailerMenu").Hide();
            await UntilAsync(() => cancelled.Task.IsCompleted && DetailMenuItems().Length == 0);
            hold = false;
            InvokeSubscriptionButton(trailerButton);
            var current = await OptionAsync("院线预告");
            released.TrySetResult(true);
            await LayoutAsync(page);
            Require(DetailMenuItems().Contains(current) && DetailMenuItems().Length == 2, "关闭前的迟到预告覆盖了重开菜单");
            page.Release();
            await UntilAsync(() => DetailMenuItems().Length == 0);
            new MenuFlyoutItemAutomationPeer(current).Invoke();
            await SettleAsync();
            Require(played.Count == 1 && launcher.Urls.Count == 1 && server.Writes.Count == 0,
                "离页后旧预告仍能执行，或查看详情触发写入");
        }
        finally
        {
            _window.TopMost = topMost;
            backdropGate.TrySetResult(true);
            released.TrySetResult(true);
            UiText.Language = language;
            restoreTheme();
            ResizeInspect(1420, 980);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "subscription-resize.txt"), log);
        }
    }
}
