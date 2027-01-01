using System.Net;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task HomeMoviePilotLibraryAsync()
    {
        using var animations = new ProbeMotionScope();
        using var server = new SubscriptionProbeServer { Poster = await FixtureImageAsync() };
        foreach (var id in server.Items.Keys)
            server.ImageReplies["https://poster.invalid/" + id + ".png"] = await LibraryCoverFixtureAsync(id);
        using var fixture = CreateFixture(server);
        var artwork = await FixtureImageAsync(1280, 720);
        var unavailableReads = 0;
        var movie = new EmbyItem { Id = "home-movie", Name = "离线影片", Type = EmbyItemType.Movie, BackdropImageTags = ["backdrop"] };
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var playlistSource = request.RequestUri.Host == "b.invalid";
            if (path.EndsWith("/Views", StringComparison.Ordinal)) return Task.FromResult(Json(new
            {
                Items = new[] { playlistSource
                    ? ProbeLibrary("library", "播放列表", "", "unavailable")
                    : ProbeLibrary("library", "电影", "movies", "poster") }
            }));
            if (path.EndsWith("/Items/Resume", StringComparison.Ordinal) || path.EndsWith("/Shows/NextUp", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = Array.Empty<EmbyItem>() }));
            if (path.EndsWith("/Items/Latest", StringComparison.Ordinal))
                return Task.FromResult(Json(playlistSource ? Array.Empty<EmbyItem>() : new[] { movie }));
            if (playlistSource && path.Contains("/Images/", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref unavailableReads);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(artwork) });
            return Task.FromResult(FakeTransport.Standard(request));
        };
        // Login caches the directory; install the reply before either account is restored.
        await fixture.SelectAsync();
        await fixture.SelectAsync("b.invalid");
        fixture.Settings.Ui.AnimationsEnabled = false;
        fixture.Settings.Ui.ShowHomeBanner = true;
        fixture.Settings.Ui.HomeLibraryPlacement = HomeLibraryPlacement.BelowCarousel;
        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        Field(shell, "_window", _window);
        _root.Children.Add(shell);
        try
        {
            HomeMotion.ApplyPreference(false);
            await LayoutAtClientSizeAsync(shell, 1280, 900);
            await (Task)Call(shell, "EnterShellAsync")!;
            await UntilAsync(() => shell.ActiveContentReady);
            var home = (HomePage)shell.Pages.Content;
            Require(home.ViewModel.LibraryShelf?.Cards.All(card => !card.IsNavigation) != false, "未连接时显示了 MP 库卡");
            await ConnectMoviePilotAsync(fixture);
            // 主页媒体库仅保留两张分类导航卡；两张卡共用设置页的次序。
            await UntilAsync(() => home.ViewModel.LibraryShelf?.Cards.Count(card => card.IsNavigation) == 2);
            var ordinary = home.ViewModel.LibraryShelf!.Cards.Where(card => !card.IsNavigation).ToArray();
            Require(ordinary.Length == 2, "两来源媒体库夹具没有生效");
            var navigation = home.ViewModel.LibraryShelf.Cards.Where(card => card.IsNavigation).ToArray();
            Require(navigation.Length == 2
                && navigation.Any(card => card.Item.Id == HomeLayout.MoviePilotMovies
                    && card.Title == HomeLayout.FixedTitle(HomeLayout.MoviePilotMovies))
                && navigation.Any(card => card.Item.Id == HomeLayout.MoviePilotSeries
                    && card.Title == HomeLayout.FixedTitle(HomeLayout.MoviePilotSeries))
                && navigation.All(card => card.Item.Id != HomeLibraryLayout.SubscriptionLibraryKey)
                && navigation.All(card => card.Scope is null && card.Item.Source is null
                    && card.PlayVisibility == Visibility.Collapsed && card.MoreVisibility == Visibility.Collapsed),
                "主页订阅分类卡不是两张纯导航卡");
            var card = navigation.Single(item => item.Item.Id == HomeLayout.MoviePilotMovies);
            await card.EnsurePosterAsync(Task.CompletedTask);
            // 订阅图集要等订阅行与图片 fetcher 都就位才会挂上；那之前生成的卡没有 fetchPoster，
            // 行到位后货架会整张换掉它（见 HomeViewModel.MoviePilotLibrary）。这里等货架里那张卡
            // 真的有了封面（最多 8 秒），再核像素；一直不来仍报红，并把最后那张卡的现场一并带出。
            if (card.Poster is null)
                await UntilAsync(() => MovieCard().Poster is not null, attempts: 320);
            card = MovieCard();
            var fetchPoster = Get<Func<CancellationToken, Task<byte[]>>?>(card, "_fetchPoster");
            var failedAt = Get<DateTime>(card, "_failedAt");
            Require(card.Poster is not null,
                $"订阅入口没有合成封面（fetchPoster={(fetchPoster is null ? "空" : "有")}、failedAt={failedAt:O}）");
            await CheckLibraryCoverPixelsAsync(card.Poster!, 3);
            CardItem MovieCard() => home.ViewModel.LibraryShelf!.Cards
                .Single(item => item.IsNavigation && item.Item.Id == HomeLayout.MoviePilotMovies);
            await CheckLibraryCoverLoaderAsync(server);
            // 封面加载可能替换最早的占位卡，刷新和可见性检查使用当前这一对。
            navigation = home.ViewModel.LibraryShelf.Cards.Where(item => item.IsNavigation).ToArray();
            Require(navigation.Length == 2 && navigation.Contains(card), "订阅入口在核对封面后丢失");
            var cardRemovals = 0;
            home.ViewModel.LibraryShelf.Cards.CollectionChanged += (_, args) =>
            {
                if (args.OldItems is null) return;
                foreach (var old in args.OldItems)
                    if (navigation.Any(item => ReferenceEquals(item, old))) cardRemovals++;
            };
            await home.ViewModel.BackgroundRefreshAsync();
            Require(cardRemovals == 0, "刷新拆掉了 MP 库卡");
            var ui = fixture.Settings.Ui;
            foreach (var preset in new[] { HomeLibraryCoverPresets.Wall, HomeLibraryCoverPresets.FilmDrift, HomeLibraryCoverPresets.Stack })
            {
                ui.HomeLibraryCoverOverride = true;
                ui.HomeLibraryCoverPreset = preset;
                home.ViewModel.ApplyLibraryCovers(ui);
                await UntilAsync(() => navigation.All(entry => entry.HomeLibraryCoverPreset == preset
                    && entry.HomeLibraryCoverImages.Count == PosterCount(entry)));
                var strip = Descendants(home).OfType<ShelfStrip>()
                    .First(candidate => ReferenceEquals(candidate.ItemsSource, home.ViewModel.LibraryShelf!.Cards));
                await UntilAsync(() => ScrollReady(strip));
                strip.FocusOn(home.ViewModel.LibraryShelf!.Cards.Count - 1);
                await LayoutAsync(strip);
                await UntilAsync(() =>
                {
                    if (!ScrollReady(strip)) return false;
                    if (navigation.All(item => VisibleInStrip(strip, item))) return true;
                    strip.FocusOn(home.ViewModel.LibraryShelf!.Cards.Count - 1);
                    strip.UpdateLayout();
                    return false;
                });
                foreach (var entry in navigation)
                {
                    var holders = Descendants(home).OfType<PosterCard>().Where(poster => ReferenceEquals(poster.Card, entry)).ToArray();
                    Require(holders.Length > 0, "订阅封面没有实际容器：" + entry.Item.Id);
                    await UntilAsync(() => holders.All(poster => SubscriptionCoverReady(poster, preset)));
                    var pictures = entry.HomeLibraryCoverImages.ToArray();
                    var imageReads = server.ImageRequests.Count;
                    // 用真实控件的换卡路径复现回收：先让所有旧容器放手，再交还同一张导航卡。
                    foreach (var poster in holders) poster.Card = null;
                    try
                    {
                        Require(entry.HomeLibraryCoverImages.Count == 0, "订阅封面容器回收没有清除显示图片");
                    }
                    finally
                    {
                        foreach (var poster in holders) poster.Card = entry;
                    }
                    await UntilAsync(() => holders.All(poster => SubscriptionCoverReady(poster, preset)));
                    Require(entry.HomeLibraryCoverImages.SequenceEqual(pictures) && server.ImageRequests.Count == imageReads,
                        "订阅封面重入没有复用同组海报，或重复读取图片：" + preset + " " + entry.Item.Id);
                    File.AppendAllLines(Path.Combine(_options.Paths.LogDirectory, "home-subscription-covers.txt"),
                        [$"{preset} {entry.Item.Id}: posters={pictures.Length}, recycled=true, restored=true, extraImageReads=0"]);
                }
                await LayoutAsync(home);
                await SaveProbeScreenAsync("mp-library-cover-" + preset + "-screen.png");
                // 保持覆盖开启，从真实库卡进入再用标题栏返回。布局设置此时尚未切换，
                // 才会经过缓存主页的重新激活；返回后不能手动重设封面掩盖生命周期缺陷。
                foreach (var unavailable in preset == HomeLibraryCoverPresets.FilmDrift ? new[] { false, true } : new[] { false })
                    foreach (var libraryId in new[] { HomeLayout.MoviePilotMovies, HomeLayout.MoviePilotSeries })
                    {
                        var previousHome = home;
                        navigation = NavigationCards();
                        var previousCards = navigation.ToDictionary(item => item.Item.Id);
                        var previousPictures = navigation.ToDictionary(item => item.Item.Id, item => item.HomeLibraryCoverImages.ToArray());
                        Require(navigation.Length == 2 && navigation.All(item => previousPictures[item.Item.Id].Length == PosterCount(item)),
                            "订阅库导航前没有取齐覆盖封面");
                        var entry = navigation.Single(item => item.Item.Id == libraryId);
                        strip = Descendants(home).OfType<ShelfStrip>()
                            .First(candidate => ReferenceEquals(candidate.ItemsSource, home.ViewModel.LibraryShelf!.Cards));
                        await UntilAsync(() => ScrollReady(strip));
                        strip.FocusOn(home.ViewModel.LibraryShelf!.Cards.IndexOf(entry));
                        await LayoutAsync(strip);
                        await UntilAsync(() =>
                        {
                            if (!ScrollReady(strip)) return false;
                            if (VisibleInStrip(strip, entry)) return true;
                            strip.FocusOn(home.ViewModel.LibraryShelf!.Cards.IndexOf(entry));
                            strip.UpdateLayout();
                            return false;
                        });
                        var open = Descendants(strip).OfType<Button>().Single(button => button.Content is PosterCard poster
                            && ReferenceEquals(poster.Card, entry));
                        var openBounds = Bounds(open, strip);
                        Require(open.ActualWidth > 0 && openBounds.Left >= -1 && openBounds.Right <= strip.ActualWidth + 1,
                            "待打开的覆盖封面订阅卡没有完整进入视口：" + libraryId);
                        ((IInvokeProvider)new ButtonAutomationPeer(open).GetPattern(PatternInterface.Invoke)).Invoke();
                        await UntilAsync(() => shell.Pages.Content is MoviePilotSubscriptionsPage);
                        var subscriptions = (MoviePilotSubscriptionsPage)shell.Pages.Content;
                        await UntilAsync(() => subscriptions.ViewModel.IsReady && !subscriptions.ViewModel.Busy);
                        await LayoutAsync(subscriptions);
                        Require(shell.CurrentTag == libraryId
                            && Get<TextBlock>(shell, "AppTitleLabel").Text == HomeLayout.FixedTitle(libraryId),
                            "覆盖封面订阅卡没有进入对应分类：" + preset + " " + libraryId);
                        RequireSubscriptionDetail(subscriptions);
                        var series = libraryId == HomeLayout.MoviePilotSeries;
                        var wall = Get<MoviePilotSubscriptionPosterWallView>(subscriptions, "PosterWall");
                        Require(Descendants(wall).OfType<MoviePilotSubscriptionPoster>().Any(poster =>
                                poster.ActualWidth > 0 && poster.Card?.Subscription.IsSeries == series),
                            "订阅分类详情没有画出对应海报：" + libraryId);
                        var savedReplies = Enumerable.Range(1, 5).Select(id => "https://poster.invalid/" + id + ".png")
                            .ToDictionary(url => url, url => server.ImageReplies[url]);
                        var imageReads = server.ImageRequests.Count;
                        var suffix = (series ? "series" : "movies") + (unavailable ? "-unavailable" : "");
                        var restored = false;
                        try
                        {
                            // 详情已经就绪后才中断服务：返回必须复用主页已成功显示过的原图，
                            // 不能依赖这次重新下载成功，让网络正常的夹具掩盖离页时丢图。
                            if (unavailable)
                                foreach (var url in savedReplies.Keys) server.ImageReplies[url] = [];
                            var back = Get<Button>(shell, "BackButton");
                            Require(back.IsEnabled, "订阅库标题栏返回按钮不可用");
                            ((IInvokeProvider)new ButtonAutomationPeer(back).GetPattern(PatternInterface.Invoke)).Invoke();
                            await UntilAsync(() => shell.Pages.Content is HomePage returned && returned.IsReady);
                            home = (HomePage)shell.Pages.Content;
                            Require(ReferenceEquals(home, previousHome), "订阅库返回没有复用缓存主页");
                            await LayoutAsync(home);
                            await UntilAsync(() =>
                            {
                                // 返回过程可能先发布空 urls 占位卡；每次观察当前货架，不能一直等旧卡。
                                navigation = NavigationCards();
                                if (navigation.Length != 2) return false;
                                var currentStrip = Descendants(home).OfType<ShelfStrip>().FirstOrDefault(candidate =>
                                    ReferenceEquals(candidate.ItemsSource, home.ViewModel.LibraryShelf!.Cards));
                                if (currentStrip is null) return false;
                                strip = currentStrip;
                                if (!ScrollReady(strip)) return false;
                                if (!navigation.All(item => VisibleInStrip(strip, item)))
                                {
                                    strip.FocusOn(home.ViewModel.LibraryShelf!.Cards.Count - 1);
                                    strip.UpdateLayout();
                                    return false;
                                }
                                return navigation.All(item => Descendants(strip).OfType<PosterCard>()
                                    .Where(poster => ReferenceEquals(poster.Card, item))
                                    .All(poster => SubscriptionCoverReady(poster, preset)));
                            }, attempts: 320);
                            Require(!unavailable || navigation.All(item => item.HomeLibraryCoverImages.SequenceEqual(previousPictures[item.Item.Id])),
                                "图片服务不可用时返回没有保留原覆盖图片引用：" + libraryId);
                            card = MovieCard();
                            var title = Get<TextBlock>(shell, "AppTitleLabel");
                            Require(title.Text == "Momoka" && AutomationProperties.GetHeadingLevel(title) == AutomationHeadingLevel.None,
                                "覆盖开启时退出订阅库后标题栏没有恢复");
                            await SaveProbeScreenAsync($"mp-library-cover-{preset}-{suffix}-return-screen.png");
                            restored = true;
                        }
                        finally
                        {
                            try
                            {
                                navigation = NavigationCards();
                                File.AppendAllLines(Path.Combine(_options.Paths.LogDirectory, "home-subscription-covers.txt"),
                                    navigation.Select(item =>
                                    {
                                        var holders = Descendants(strip).OfType<PosterCard>()
                                            .Where(poster => ReferenceEquals(poster.Card, item)).ToArray();
                                        var hosts = holders.Select(poster => Get<ContentPresenter>(poster, "LibraryCoverHost")).ToArray();
                                        var images = hosts.SelectMany(host => Descendants(host).OfType<Image>()).ToArray();
                                        var scroller = Get<ScrollView>(strip, "Scroller");
                                        return $"{preset} {libraryId} -> {item.Item.Id}: imageServiceUnavailable={unavailable}, returned={restored},"
                                            + $" retainedCard={ReferenceEquals(item, previousCards[item.Item.Id])}, reusedImages={item.HomeLibraryCoverImages.SequenceEqual(previousPictures[item.Item.Id])},"
                                            + $" extraImageReads={server.ImageRequests.Count - imageReads},"
                                            + $" preset={item.HomeLibraryCoverPreset ?? "null"}, posters={item.HomeLibraryCoverImages.Count}, holders={holders.Length},"
                                            + $" hosts={string.Join(",", hosts.Select(host => host.Content?.GetType().Name ?? "null"))},"
                                            + $" sources={images.Length}, distinctSources={images.Select(image => image.Source).Distinct().Count()},"
                                            + $" sourcesMatch={images.All(image => image.Source is BitmapImage bitmap && item.HomeLibraryCoverImages.Contains(bitmap))},"
                                            + $" scroll={scroller.State}, width={scroller.ViewportWidth}, strip={strip.ActualWidth}, offset={scroller.HorizontalOffset},"
                                            + $" visible={VisibleInStrip(strip, item)}, ready={holders.All(poster => SubscriptionCoverReady(poster, preset))},"
                                            + $" hostOpacity={string.Join(",", hosts.Select(host => host.Opacity))}, imageOpacity={string.Join(",", images.Select(image => image.Opacity).Distinct())}";
                                    }));
                                if (!restored)
                                    await SaveProbeScreenAsync($"mp-library-cover-{preset}-{suffix}-return-failed-screen.png");
                            }
                            finally
                            {
                                foreach (var reply in savedReplies) server.ImageReplies[reply.Key] = reply.Value;
                            }
                        }
                    }
            }
            ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.FilmDrift;
            home.ViewModel.ApplyLibraryCovers(ui);
            await UntilAsync(() => navigation.All(entry => entry.HomeLibraryCoverPreset == HomeLibraryCoverPresets.FilmDrift
                && entry.HomeLibraryCoverImages.Count == PosterCount(entry)));
            foreach (var placement in new[] { HomeLibraryPlacement.BelowCarousel, HomeLibraryPlacement.OnCarousel })
                foreach (var width in new[] { 1280, 760 })
                {
                    fixture.Settings.Ui.HomeLibraryPlacement = placement;
                    ResizeProbeClient(width, 900);
                    Call(home, "UpdateLibraryOverlay");
                    await LayoutAsync(home);
                    var holder = placement == HomeLibraryPlacement.OnCarousel ? (FrameworkElement)Get<Border>(home, "LibraryOverlay") : home;
                    var strip = Descendants(holder).OfType<ShelfStrip>().First(strip => ReferenceEquals(strip.ItemsSource, home.ViewModel.LibraryShelf!.Cards));
                    var scroll = Get<ScrollView>(strip, "Scroller");
                    var initial = scroll.HorizontalOffset;
                    strip.FocusOn(home.ViewModel.LibraryShelf!.Cards.Count - 1);
                    await LayoutAsync(strip);
                    await UntilAsync(() => scroll.ViewportWidth > 0 && scroll.State == ScrollingInteractionState.Idle
                        && Math.Abs(scroll.HorizontalOffset - scroll.ScrollableWidth) < 1);
                    if (placement == HomeLibraryPlacement.OnCarousel)
                        Require(Math.Abs(scroll.ViewportWidth
                            - Math.Min(660, Get<HomeBanner>(home, "Banner").ActualWidth - holder.Margin.Left - holder.Margin.Right)) < 1,
                            "订阅入口所在的轮播媒体库没有收窄到三库宽度");
                    var movieIndex = home.ViewModel.LibraryShelf!.Cards.IndexOf(card);
                    Require(movieIndex >= 0, "刷新后找不到待打开的电影订阅卡");
                    // 窄窗不足以并排放下两卡时，先验末卡，再滚到电影卡。能同时容纳时仍查同一帧的两卡。
                    var fitsPair = scroll.ViewportWidth + 1 >= navigation.Sum(item => item.CardWidth) + strip.ItemSpacing;
                    foreach (var entry in navigation)
                    {
                        if (!fitsPair && ReferenceEquals(entry, card)) continue;
                        await CheckEntry(entry);
                    }
                    strip.FocusOn(movieIndex);
                    await LayoutAsync(strip);
                    await UntilAsync(() => scroll.State == ScrollingInteractionState.Idle
                        && (scroll.ScrollableWidth == 0 || Math.Abs(scroll.HorizontalOffset - strip.Requested) < 1));
                    await CheckEntry(card);

                    async Task CheckEntry(CardItem entry)
                    {
                        var poster = Descendants(strip).OfType<PosterCard>().Single(poster => ReferenceEquals(poster.Card, entry));
                        await UntilAsync(() => SubscriptionCoverReady(poster, HomeLibraryCoverPresets.FilmDrift));
                        var rect = Bounds(poster, strip);
                        var sample = $"{placement} {width} {entry.Item.Id} initial={initial:F1} offset={scroll.HorizontalOffset:F1}"
                            + $" max={scroll.ScrollableWidth:F1} width={strip.ActualWidth:F1} left={rect.Left:F1} right={rect.Right:F1}";
                        File.AppendAllLines(Path.Combine(_options.Paths.LogDirectory, "home-library-focus.txt"), [sample]);
                        Require(poster.ActualWidth > 0 && rect.Left >= -1 && rect.Right <= strip.ActualWidth + 1, $"MP 库卡被截断：{sample}");
                        var caption = Get<Border>(poster, "CaptionSurface");
                        Require(poster.OnScrim == (placement == HomeLibraryPlacement.OnCarousel)
                            && caption.Background is SolidColorBrush background
                            && background.Color.A == 0 && caption.Padding == new Thickness(0), "标题仍有实色底板或额外内边距");
                    }
                    await SaveProbeScreenAsync($"mp-library-{placement}-{width}-screen.png");
                }
            ui.HomeLibraryCoverOverride = false;
            home.ViewModel.ApplyLibraryCovers(ui);
            foreach (var entry in navigation) await entry.EnsurePosterAsync(Task.CompletedTask);
            await UntilAsync(() => navigation.All(entry => entry.HomeLibraryCoverPreset is null
                && entry.HomeLibraryCoverImages.Count == 0 && entry.Poster is not null));
            foreach (var entry in navigation) await CheckLibraryCoverPixelsAsync(entry.Poster!, PosterCount(entry));
            await LayoutAsync(home);
            await SaveProbeScreenAsync("mp-library-cover-disabled-screen.png");
            var overlay = Get<Border>(home, "LibraryOverlay");
            var button = Descendants(overlay).OfType<Button>().Single(button => button.Content is PosterCard poster && ReferenceEquals(poster.Card, card));
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => shell.Pages.Content is MoviePilotSubscriptionsPage);
            var page = (MoviePilotSubscriptionsPage)shell.Pages.Content;
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
            await LayoutAsync(page);
            Require(shell.CurrentTag == HomeLayout.MoviePilotMovies
                && Get<TextBlock>(shell, "AppTitleLabel").Text == HomeLayout.FixedTitle(HomeLayout.MoviePilotMovies),
                "首页电影订阅卡没有落到电影分类页");
            RequireSubscriptionDetail(page);
            var posterWall = Get<MoviePilotSubscriptionPosterWallView>(page, "PosterWall");
            Require(Descendants(posterWall).OfType<MoviePilotSubscriptionPoster>().Any(poster =>
                    poster.ActualWidth > 0 && poster.Card?.Subscription.IsSeries == false),
                "从首页打开「详情」后没有画出电影海报");
            await SaveProbeScreenAsync("mp-library-all-screen.png");
            Call(shell, "GoBack");
            await UntilAsync(() => shell.Pages.Content is HomePage returned && returned.IsReady);
            var appTitle = Get<TextBlock>(shell, "AppTitleLabel");
            Require(appTitle.Text == "Momoka" && AutomationProperties.GetHeadingLevel(appTitle) == AutomationHeadingLevel.None,
                "退出订阅库后标题栏没有恢复应用名或仍标为一级标题");
            home = (HomePage)shell.Pages.Content;
            await UntilAsync(() => home.ViewModel.LibraryShelf?.Cards.Count(card => card.IsNavigation) == 2);
            fixture.Settings.MoviePilot.Enabled = false;
            await UntilAsync(() => home.ViewModel.LibraryShelf?.Cards.All(card => !card.IsNavigation) != false);
            await LayoutAsync(home);
            await SaveProbeScreenAsync("mp-library-hidden-screen.png");
            Require((home.ViewModel.LibraryShelf?.Cards.Count ?? 0) == ordinary.Length, "关闭 MP 改变普通媒体库");
            home.ViewModel.Open(card);
            Require(ReferenceEquals(shell.Pages.Content, home), "失效卡仍打开 MP 页");
            server.Items.Clear();
            await ConnectMoviePilotAsync(fixture);
            await UntilAsync(() => home.ViewModel.LibraryShelf?.Cards.Count(card => card.IsNavigation) == 2);
            await LayoutAsync(home);
            await SaveProbeScreenAsync("mp-library-restored-screen.png");
            ui.HomeLibraryPlacement = HomeLibraryPlacement.BelowCarousel;
            ResizeProbeClient(1280, 900);
            Call(home, "UpdateLibraryOverlay");
            var emptyCards = home.ViewModel.LibraryShelf!.Cards.Where(item => item.IsSubscriptionLibrary
                || item.Item.Name == "播放列表").ToArray();
            Require(emptyCards.Length == 3, "应同时显示播放列表、电影和电视剧订阅入口");
            var highContrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
            var missingCovers = new List<string>();
            foreach (var preset in new[] { HomeLibraryCoverPresets.FilmDrift, HomeLibraryCoverPresets.Wall,
                HomeLibraryCoverPresets.Stack, HomeLibraryCoverPresets.Gradient, HomeLibraryCoverPresets.Aurora, null })
            {
                ui.HomeLibraryCoverOverride = preset is not null;
                if (preset is not null) ui.HomeLibraryCoverPreset = preset;
                home.ViewModel.ApplyLibraryCovers(ui);
                await LayoutAsync(home);
                var illustrated = !highContrast && (preset is null || HomeLibraryCoverPresets.RequiresArtwork(preset));
                if (illustrated) await SaveProbeScreenAsync($"mp-library-empty-covers-{preset ?? "original"}-screen.png");
                var posters = Descendants(Get<ItemsRepeater>(home, "ShelfRepeater")).OfType<PosterCard>().ToArray();
                var glyphs = new HashSet<string>();
                foreach (var entry in emptyCards)
                {
                    var poster = posters.Single(item => ReferenceEquals(item.Card, entry) && item.ActualWidth > 0);
                    var host = Get<ContentPresenter>(poster, "LibraryCoverHost");
                    Require(entry.HomeLibraryCoverImages.Count == 0 && entry.Poster is null, "空库不能保留旧海报");
                    var icon = Descendants(host).OfType<FontIcon>().FirstOrDefault(icon => icon.ActualWidth > 0 && icon.ActualHeight > 0);
                    if (illustrated && (icon is null || !glyphs.Add(icon.Glyph))) missingCovers.Add($"{preset ?? "原图"}·{entry.Title}");
                    if (illustrated && !entry.IsSubscriptionLibrary) Require(icon?.Glyph == "\uE8FD",
                        $"{preset ?? "原图"} 缺少播放列表插画，分类 {entry.Item.CollectionType}，图标 {icon?.Glyph}");
                    if (!illustrated) Require(icon is null, "纯文字、极光或高对比不应叠加分类封面");
                }
            }
            Require(unavailableReads > 0, "夹具没有实际触发播放列表图片失败");
            Require(missingCovers.Count == 0, $"缺少独立分类封面：{string.Join("、", missingCovers)}");
            home.ViewModel.Open(MovieCard());
            await UntilAsync(() => shell.Pages.Content is MoviePilotSubscriptionsPage);
            page = (MoviePilotSubscriptionsPage)shell.Pages.Content;
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
            await LayoutAsync(page);
            RequireSubscriptionDetail(page, empty: true);
            Require(Get<TextBlock>(page, "EmptyText").Text == UiText.Translate("暂无电影订阅")
                && Get<TextBlock>(page, "EmptyText").ActualWidth > 0 && Get<StackPanel>(page, "EmptyState").Children.Count == 1
                && Get<StackPanel>(page, "DetailError").Visibility == Visibility.Collapsed,
                "没有电影订阅时，「详情」应只显示空态文案");
            await SaveProbeScreenAsync("mp-library-empty-screen.png");
            fixture.Settings.MoviePilot.Enabled = false;
            await UntilAsync(() => shell.Pages.Content is HomePage ready && ready.IsReady);
            await LayoutAsync((HomePage)shell.Pages.Content);
            Require(shell.Pages.BackStack.All(entry => entry.SourcePageType != typeof(MoviePilotSubscriptionsPage))
                && shell.Pages.ForwardStack.All(entry => entry.SourcePageType != typeof(MoviePilotSubscriptionsPage)), "断线仍保留 MP 历史");
            Require(server.Writes.Count == 0, "导航产生了 MP 写入");

            static int PosterCount(CardItem entry) => entry.Item.Id == HomeLayout.MoviePilotMovies ? 3 : 2;

            CardItem[] NavigationCards() => home.ViewModel.LibraryShelf?.Cards.Where(item => item.IsNavigation).ToArray() ?? [];

            static bool ScrollReady(ShelfStrip strip)
            {
                var scroll = Get<ScrollView>(strip, "Scroller");
                return scroll.ViewportWidth > 0 && scroll.State == ScrollingInteractionState.Idle;
            }

            static bool VisibleInStrip(ShelfStrip strip, CardItem entry)
            {
                var holders = Descendants(strip).OfType<PosterCard>().Where(poster => ReferenceEquals(poster.Card, entry)).ToArray();
                return holders.Length > 0 && holders.All(poster =>
                {
                    var rect = Bounds(poster, strip);
                    return poster.ActualWidth > 0 && rect.Left >= -1 && rect.Right <= strip.ActualWidth + 1;
                });
            }

            static bool SubscriptionCoverReady(PosterCard poster, string preset)
            {
                if (poster.Card is not { } entry || entry.HomeLibraryCoverPreset != preset
                    || entry.HomeLibraryCoverImages.Count != PosterCount(entry)
                    || entry.HomeLibraryCoverImages.Distinct().Count() != PosterCount(entry)) return false;
                var host = Get<ContentPresenter>(poster, "LibraryCoverHost");
                if (host.Content is not Viewbox || host.Opacity != 1) return false;
                var images = Descendants(host).OfType<Image>().ToArray();
                var highContrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
                return highContrast ? images.Length == 0 : images.Length > 0
                    && images.All(image => image.Source is BitmapImage bitmap
                        && entry.HomeLibraryCoverImages.Contains(bitmap) && image.Opacity == 1)
                    && images.Select(image => image.Source).Distinct().Count() == PosterCount(entry);
            }
        }
        finally
        {
            Call(shell, "StopMoviePilotMonitoring");
            // 同侧栏探针：用完即弃的 shell 只需放开页面，清 Frame 返回栈会在导航未落地时
            // 被 WinUI 拒绝（0x800710DD），不该让清理异常盖掉本项的检查结果。
            if (shell.Pages.Content is IShellContent current) current.Release();
            shell.SignInRoot.Detach();
            Field(shell, "_window", null);
            _root.Children.Remove(shell);
            _window!.PlaybackTitleBar = false;
            _window.SetTitleBarHoles();
            animations.Restore();
            ResizeInspect(1420, 980);
        }
    }

    private static void RequireSubscriptionDetail(MoviePilotSubscriptionsPage page, bool empty = false)
    {
        Require(Get<ToggleButton>(page, "DetailTabButton").IsChecked == true
            && Get<ToggleButton>(page, "SubscriptionsTabButton").IsChecked == false
            && Get<ToggleButton>(page, "PopularTabButton").IsChecked == false
            && Get<ToggleButton>(page, "HistoryTabButton").IsChecked == false
            && Get<StackPanel>(page, "DetailPanel").Visibility == Visibility.Visible
            && Get<MoviePilotSubscriptionWallView>(page, "Wall").Visibility == Visibility.Collapsed
            && Get<MoviePilotSubscriptionPopularView>(page, "Popular").Visibility == Visibility.Collapsed
            && Get<MoviePilotSubscriptionHistoryView>(page, "History").Visibility == Visibility.Collapsed,
            "订阅库没有选中「详情」或仍显示其他标签内容");
        var emptyState = Get<StackPanel>(page, "EmptyState");
        Require(emptyState.Visibility == (empty ? Visibility.Visible : Visibility.Collapsed),
            "订阅库「详情」没有按读取结果显示空态");
    }

    private async Task CheckLibraryCoverLoaderAsync(SubscriptionProbeServer server)
    {
        var urls = Enumerable.Range(1, 3).Select(id => "https://poster.invalid/" + id + ".png").ToArray();
        var bytes = await MoviePilotLibraryCoverLoader.LoadAsync(urls,
            (url, _) => Task.FromResult(url == urls[1] ? Array.Empty<byte>() : server.ImageReplies[url]), CancellationToken.None);
        var picture = await PosterLoader.DecodeAsync(bytes, 208);
        Require(picture is { PixelWidth: 576, PixelHeight: 324 }, "部分缺图没有按固定封面尺寸合成");
        await CheckLibraryCoverPixelsAsync(picture!, 2);
        var recovered = await MoviePilotLibraryCoverLoader.LoadAsync(urls,
            (url, _) => url == urls[1] ? Task.FromException<byte[]>(new OperationCanceledException("单图超时"))
                : Task.FromResult(server.ImageReplies[url]), CancellationToken.None);
        await CheckLibraryCoverPixelsAsync((await PosterLoader.DecodeAsync(recovered, 208))!, 2);
        var failed = false;
        try { await MoviePilotLibraryCoverLoader.LoadAsync(urls, (_, _) => Task.FromResult(Array.Empty<byte>()), CancellationToken.None); }
        catch (IOException) { failed = true; }
        Require(failed, "全部缺图没有交还导航卡失败冷却");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var reads = 0;
        var rejected = false;
        try { await MoviePilotLibraryCoverLoader.LoadAsync(urls, (_, _) => { reads++; return Task.FromResult(server.Poster); }, cancelled.Token); }
        catch (OperationCanceledException) { rejected = true; }
        Require(rejected && reads == 0, "封面取消后仍发起读取");
    }

    private async Task CheckLibraryCoverPixelsAsync(ImageSource picture, int count)
    {
        var pixels = await ReadBackdropPixelsAsync(picture);
        var colors = new HashSet<int>();
        for (var index = 0; index < count; index++)
        {
            var x = (int)((index + 0.5) * pixels.Width / count);
            var y = pixels.Height / 2;
            var at = (y * pixels.Width + x) * 4;
            colors.Add(pixels.Pixels[at] | pixels.Pixels[at + 1] << 8 | pixels.Pixels[at + 2] << 16);
        }
        Require(colors.Count == count, "订阅封面没有呈现不同海报");
        var last = ((pixels.Height - 2) * pixels.Width + pixels.Width / 2) * 4;
        Require(pixels.Pixels[last] < 25 && pixels.Pixels[last + 1] < 25 && pixels.Pixels[last + 2] < 25,
            "订阅封面倒影没有渐淡到深底");
    }

    private static async Task<byte[]> LibraryCoverFixtureAsync(int index)
    {
        const int width = 200, height = 300;
        var colors = new[] { (B: 65, G: 90, R: 210), (B: 200, G: 145, R: 40), (B: 95, G: 185, R: 90), (B: 175, G: 75, R: 155), (B: 60, G: 160, R: 220) };
        var color = colors[(index - 1) % colors.Length];
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var at = (y * width + x) * 4;
                var shade = 0.65 + 0.35 * (height - y) / height;
                pixels[at] = (byte)(color.B * shade);
                pixels[at + 1] = (byte)(color.G * shade);
                pixels[at + 2] = (byte)(color.R * shade);
                pixels[at + 3] = 255;
            }
        return await EncodeFixturePngAsync(pixels, width, height);
    }
}
