using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.LocalMedia;
using Momoka.MoviePilot;
using Momoka.Shell.Platform;
using Momoka.Shell.Services;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task LocalLibrariesAsync()
    {
        using var server = new LocalLibrariesProbeServer { Image = await FixtureImageAsync(320, 480) };
        using var fixture = CreateFixture(server);
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/Items/Resume", StringComparison.Ordinal) || path.EndsWith("/Shows/NextUp", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = Array.Empty<EmbyItem>(), TotalRecordCount = 0 }));
            return Task.FromResult(FakeTransport.Standard(request));
        };
        await fixture.SelectAsync();
        await ConnectMoviePilotAsync(fixture);
        var root = Path.Combine(_options.Paths.Root, "multiple-local-libraries");
        var sourceA = Path.Combine(root, "movies");
        var sourceB = Path.Combine(root, "series");
        var sourceMixed = Path.Combine(root, "mixed");
        Directory.CreateDirectory(sourceA); Directory.CreateDirectory(sourceB); Directory.CreateDirectory(sourceMixed);
        await File.WriteAllTextAsync(Path.Combine(sourceA, "Example.2026.mkv"), "existing fake media");
        var dispatcher = new UiDispatcher(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()!);
        using var coordinator = new LocalLibraryCoordinator(fixture.SettingsService, PassthroughSecretProtector.Instance,
            fixture.Services.GetRequiredService<MoviePilotService>(), new AppPaths(root), dispatcher);
        var services = new LocalLibrariesProbeServices(fixture.Services, coordinator);
        fixture.Settings.LocalMedia.Provider = "moviepilot";
        // 用户桌面上关闭了沉浸模式：本机详情页必须走与其他媒体库相同的商店版式，不许自己铺全幅背景。
        fixture.Settings.Ui.EnableImmersive = false;
        await coordinator.SaveAsync(new() { Id = "movies", Name = "本地电影", SourceDirectory = sourceA, ContentType = LocalMediaLibraryType.Movies, MonitorEnabled = true });
        await coordinator.SaveAsync(new() { Id = "series", Name = "本地剧集", SourceDirectory = sourceB, ContentType = LocalMediaLibraryType.Series, MonitorEnabled = true });
        await coordinator.SaveAsync(new() { Id = "mixed", Name = "本地混合", SourceDirectory = sourceMixed, ContentType = LocalMediaLibraryType.Mixed });
        var shell = new ShellPage();
        shell.Attach(services);
        Field(shell, "_window", _window);
        _root.Children.Add(shell);
        var topMost = _window!.TopMost;
        _window.TopMost = true;
        try
        {
            await coordinator.StartAsync();
            // 写入发生在监控启动之后，必须由真实目录事件引发后续入库。
            await File.WriteAllTextAsync(Path.Combine(sourceB, "Example.S01E02.mkv"), "new fake episode");
            var libraryDeadline = Environment.TickCount64 + 15000;
            while (Environment.TickCount64 < libraryDeadline && !(coordinator.EntriesFor("movies").Any(entry => entry.IsInLibrary)
                && coordinator.EntriesFor("series").Any(entry => entry.IsInLibrary))) await Task.Delay(50);
            Require(coordinator.EntriesFor("movies").Any(entry => entry.IsInLibrary) && coordinator.EntriesFor("series").Any(entry => entry.IsInLibrary),
                "已有或新增文件未自动入库：" + coordinator.StatusFor("movies") + "；" + coordinator.StatusFor("series"));
            Require(coordinator.EntriesFor("movies").All(entry => entry.Complete) && coordinator.EntriesFor("series").All(entry => entry.Complete), "自动NFO/图片没有全部完成");
            await (Task)Call(shell, "EnterShellAsync")!;
            await UntilAsync(() => shell.Pages.Content is HomePage page && page.IsReady);
            var home = (HomePage)shell.Pages.Content;
            await UntilAsync(() => home.ViewModel.LibraryShelf?.Cards.Count(card => card.Item.Id.StartsWith("local-library:", StringComparison.Ordinal)) == 3);
            await File.WriteAllTextAsync(Path.Combine(sourceB, "Example.S01E03.mkv"), "another new episode while home is open");
            var updateDeadline = Environment.TickCount64 + 15000;
            while (Environment.TickCount64 < updateDeadline && coordinator.EntriesFor("series").Count(entry => entry.IsInLibrary) < 2) await Task.Delay(50);
            Require(coordinator.EntriesFor("series").Count(entry => entry.IsInLibrary) == 2, "首页打开后的新文件没有自动入库");
            // 本地媒体库卡与服务器媒体库卡同一种写法：只写库名，不额外加「本地 · N 项」第二行。
            await UntilAsync(() => home.ViewModel.LibraryShelf?.Cards.SingleOrDefault(card => card.Item.Id == "local-library:series")?.Subtitle == "");
            foreach (var width in new[] { 1280, 760 })
            {
                ResizeProbeClient(width, 860);
                await UntilAsync(() => { _root.UpdateLayout(); return Math.Abs(_root.ActualWidth - width) < 1; });
                await LayoutAsync(home);
                await UntilAsync(() => Descendants(home).OfType<PosterCard>().Any(card => card.Card?.Item.Id == "local-library:series"
                    && Get<TextBlock>(card, "SubLine").Text.Length == 0));
                await SaveProbeScreenAsync($"local-libraries-home-{width}-screen.png");
            }
            var localCard = home.ViewModel.LibraryShelf!.Cards.Single(card => card.Item.Id == "local-library:movies");
            home.ViewModel.Open(localCard);
            await UntilAsync(() => shell.Pages.Content is LocalLibraryPage);
            var moviesPage = (LocalLibraryPage)shell.Pages.Content;
            await UntilAsync(() => moviesPage.ViewModel.Groups.Count == 1);
            await LayoutAsync(moviesPage);
            Require(moviesPage.ViewModel.Groups.Single().IsMovie, "电影库的作品卡没有按本机条目出现");
            var movieTabs = Get<SelectorBar>(moviesPage, "LocalLibraryTabs");
            Require(movieTabs.Visibility == Visibility.Visible
                && movieTabs.Items.OfType<SelectorBarItem>().Select(item => item.Tag as string)
                    .SequenceEqual(["movies", "favorites", "genres"])
                && movieTabs.Items.OfType<SelectorBarItem>().Select(item => item.Text)
                    .SequenceEqual(["电影", "我的最爱", "类型"]),
                "电影库实页分类栏目或顺序不符合 Jellyfin 风格");
            Require(FrameworkElementAutomationPeer.CreatePeerForElement(movieTabs)?.GetName() == "本地媒体库分类",
                "分类栏没有可访问名称");
            SelectTab(movieTabs, "genres");
            await UntilAsync(() => moviesPage.ViewModel.BrowseMode == LocalLibraryBrowseMode.Genres
                && moviesPage.ViewModel.BrowseFacetOptions.Any(facet => facet.Value == "动作"));
            await LayoutAsync(moviesPage);
            Require(Get<ItemsRepeater>(moviesPage, "LocalLibraryFacets").Visibility == Visibility.Visible
                && moviesPage.ViewModel.ItemsVisibility == Visibility.Collapsed, "电影题材页没有切换到分类列表");
            var actionFacet = Descendants(moviesPage).OfType<Button>()
                .Single(button => button.Tag is LocalLibraryGenre { Value: "动作" });
            Require(FrameworkElementAutomationPeer.CreatePeerForElement(actionFacet)?.GetName() == "动作",
                "题材项没有可访问名称");
            await CheckLocalLibraryFacetScrollAsync(moviesPage, "local-libraries-many-genres-600-screen.png");
            actionFacet = Descendants(moviesPage).OfType<Button>()
                .Single(button => button.Tag is LocalLibraryGenre { Value: "动作" });
            Invoke(actionFacet);
            await UntilAsync(() => moviesPage.ViewModel.BrowseMode == LocalLibraryBrowseMode.GenreItems
                && moviesPage.ViewModel.Groups.Count == 1);
            await LayoutAsync(moviesPage);
            Require(moviesPage.ViewModel.SelectedBrowseFacet?.Value == "动作"
                && moviesPage.ViewModel.Groups.Single().IsMovie
                && Get<HyperlinkButton>(moviesPage, "LocalLibraryBrowseGroup").Visibility == Visibility.Visible,
                "电影题材下钻没有显示对应作品和返回入口");
            await SaveProbeScreenAsync("local-libraries-movies-genre-screen.png");
            Invoke(Get<HyperlinkButton>(moviesPage, "LocalLibraryBrowseGroup"));
            await UntilAsync(() => moviesPage.ViewModel.BrowseMode == LocalLibraryBrowseMode.Genres
                && Get<HyperlinkButton>(moviesPage, "LocalLibraryBrowseGroup").Visibility == Visibility.Collapsed);
            Require(moviesPage.ViewModel.Groups.Count == 0
                && Get<ItemsRepeater>(moviesPage, "LocalLibraryFacets").Visibility == Visibility.Visible,
                "从题材作品返回后没有恢复分类列表");
            SelectTab(movieTabs, "movies");
            await UntilAsync(() => moviesPage.ViewModel.SelectedBrowseTabKey == "movies"
                && moviesPage.ViewModel.Groups.Count == 1);
            Require(moviesPage.ViewModel.SelectedBrowseFacet is null, "返回全部电影时仍保留旧题材下钻");
            await moviesPage.ViewModel.ToggleFavoriteAsync(moviesPage.ViewModel.Groups.Single());
            Require(moviesPage.ViewModel.Groups.Single().Favorite, "电影卡片收藏没有即时更新本机索引");
            SelectTab(movieTabs, "favorites");
            await UntilAsync(() => moviesPage.ViewModel.SelectedBrowseTabKey == "favorites"
                && moviesPage.ViewModel.Groups.Count == 1);
            Require(moviesPage.ViewModel.Groups.Single().Favorite, "我的最爱分类没有显示刚收藏的电影");
            await moviesPage.ViewModel.ToggleFavoriteAsync(moviesPage.ViewModel.Groups.Single());
            Require(moviesPage.ViewModel.Groups.Count == 0 && moviesPage.ViewModel.Empty,
                "取消收藏后作品没有从我的最爱分类即时移除");
            SelectTab(movieTabs, "movies");
            await UntilAsync(() => moviesPage.ViewModel.SelectedBrowseTabKey == "movies"
                && moviesPage.ViewModel.Groups.Count == 1);
            await SaveProbeScreenAsync("local-libraries-movies-screen.png");
            shell.GoTo("local-library:series");
            await UntilAsync(() => shell.Pages.Content is LocalLibraryPage page && page.ViewModel.Groups.Count == 1);
            var seriesPage = (LocalLibraryPage)shell.Pages.Content;
            await LayoutAsync(seriesPage);
            var seriesGroup = seriesPage.ViewModel.Groups.Single();
            var seriesTabs = Get<SelectorBar>(seriesPage, "LocalLibraryTabs");
            Require(seriesTabs.Visibility == Visibility.Visible
                && seriesTabs.Items.OfType<SelectorBarItem>().Select(item => item.Tag as string)
                    .SequenceEqual(["shows", "genres", "studios", "episodes"])
                && seriesTabs.Items.OfType<SelectorBarItem>().Select(item => item.Text)
                    .SequenceEqual(["节目", "类型", "制片发行商", "剧集"]),
                "剧集库实页分类栏目或顺序不符合 Jellyfin 风格");
            Require(seriesGroup.IsSeries && seriesGroup.Entries.Count == 2, "剧集库没有把同一部作品聚成一张卡");
            SelectTab(seriesTabs, "genres");
            await UntilAsync(() => seriesPage.ViewModel.BrowseMode == LocalLibraryBrowseMode.Genres
                && seriesPage.ViewModel.BrowseFacetOptions.Any(facet => facet.Value == "剧情"));
            await LayoutAsync(seriesPage);
            var dramaFacet = Descendants(seriesPage).OfType<Button>()
                .Single(button => button.Tag is LocalLibraryGenre { Value: "剧情" });
            Invoke(dramaFacet);
            await UntilAsync(() => seriesPage.ViewModel.BrowseMode == LocalLibraryBrowseMode.GenreItems
                && seriesPage.ViewModel.Groups.Count == 1);
            Require(seriesPage.ViewModel.Groups.Single().Entries.Count == 2,
                "剧集题材筛选没有保留同一作品的全部分集");
            await SaveProbeScreenAsync("local-libraries-series-genre-screen.png");
            Invoke(Get<HyperlinkButton>(seriesPage, "LocalLibraryBrowseGroup"));
            await UntilAsync(() => seriesPage.ViewModel.BrowseMode == LocalLibraryBrowseMode.Genres
                && Get<HyperlinkButton>(seriesPage, "LocalLibraryBrowseGroup").Visibility == Visibility.Collapsed);
            SelectTab(seriesTabs, "studios");
            await UntilAsync(() => seriesPage.ViewModel.BrowseMode == LocalLibraryBrowseMode.Studios
                && seriesPage.ViewModel.BrowseFacetOptions.Any(facet => facet.Value == "示例电视台"));
            await CheckLocalLibraryFacetScrollAsync(seriesPage, "local-libraries-many-studios-600-screen.png");
            await LayoutAsync(seriesPage);
            var facetRepeater = Get<ItemsRepeater>(seriesPage, "LocalLibraryFacets");
            var studioIndex = Array.FindIndex(seriesPage.ViewModel.BrowseFacetOptions.ToArray(),
                facet => facet.Value == "示例电视台");
            Require(studioIndex >= 0, "制片方分类缺少示例电视台");
            // 匿名夹具的示例电视台排在末尾；返回后先真实滚到底，等虚拟化列表自然实现目标。
            var facetScroll = Get<ScrollViewer>(seriesPage, "LocalLibraryFacetScroll");
            facetScroll.ChangeView(null, facetScroll.ScrollableHeight, null, true);
            await UntilAsync(() => Math.Abs(facetScroll.VerticalOffset - facetScroll.ScrollableHeight) < 1);
            await LayoutAsync(seriesPage);
            await UntilAsync(() => facetRepeater.TryGetElement(studioIndex) is Button { IsLoaded: true });
            var studioFacet = (Button)facetRepeater.TryGetElement(studioIndex)!;
            var studioPosition = studioFacet.TransformToVisual(facetScroll).TransformPoint(default);
            Require(studioFacet.Tag is LocalLibraryGenre { Value: "示例电视台" }
                && studioFacet.IsLoaded && studioFacet.Visibility == Visibility.Visible
                && studioFacet.ActualWidth > 0 && studioFacet.ActualHeight > 0
                && studioPosition.Y >= -1 && studioPosition.Y + studioFacet.ActualHeight <= facetScroll.ViewportHeight + 1
                && AutomationProperties.GetName(studioFacet) == "示例电视台",
                "制片方分类没有生成唯一且可见的列表项按钮");
            Invoke(studioFacet!);
            await UntilAsync(() => seriesPage.ViewModel.BrowseMode == LocalLibraryBrowseMode.StudioItems
                && seriesPage.ViewModel.Groups.Count == 1);
            Require(seriesPage.ViewModel.Groups.Single().Entries.Count == 2
                && Get<HyperlinkButton>(seriesPage, "LocalLibraryBrowseGroup").Visibility == Visibility.Visible,
                "制片发行商下钻没有显示整部剧集和返回入口");
            await SaveProbeScreenAsync("local-libraries-series-studio-screen.png");
            Invoke(Get<HyperlinkButton>(seriesPage, "LocalLibraryBrowseGroup"));
            await UntilAsync(() => seriesPage.ViewModel.BrowseMode == LocalLibraryBrowseMode.Studios
                && Get<HyperlinkButton>(seriesPage, "LocalLibraryBrowseGroup").Visibility == Visibility.Collapsed);
            SelectTab(seriesTabs, "episodes");
            await UntilAsync(() => seriesPage.ViewModel.BrowseMode == LocalLibraryBrowseMode.Episodes
                && seriesPage.ViewModel.Groups.Count == 2);
            Require(seriesPage.ViewModel.Groups.All(group => group.IsEpisodeItem && group.Entries.Count == 1),
                "剧集分类没有切为逐集卡片");
            SelectTab(seriesTabs, "shows");
            await UntilAsync(() => seriesPage.ViewModel.SelectedBrowseTabKey == "shows"
                && seriesPage.ViewModel.Groups.Count == 1);
            await LayoutAsync(seriesPage);
            // 切分类会刷新/重建列表模型；后续卡片操作必须用当前可见列表中的对象，旧分类快照已不再归该页所有。
            seriesGroup = seriesPage.ViewModel.Groups.Single();
            var posterPath = seriesGroup.Entries.Select(LocalMediaEntryArtwork.PosterPath).FirstOrDefault(path => path.Length > 0) ?? "";
            var backdropPath = seriesGroup.Entries.Select(LocalMediaEntryArtwork.BackdropPath).FirstOrDefault(path => path.Length > 0) ?? "";
            Require(posterPath.Length > 0 && File.Exists(posterPath), "本机作品卡没有封面文件");
            Require(backdropPath.Length > 0 && File.Exists(backdropPath), "本机作品卡没有背景图文件");
            await UntilAsync(() => seriesGroup.Poster is not null, 200);
            Require(seriesGroup.Poster is not null, "本机作品卡封面文件存在，但模板没有完成真实解码");
            var coverButtons = Descendants(seriesPage).OfType<Button>().Count(button => button.Tag is LocalLibraryGroup);
            Require(coverButtons >= 3, "作品卡封面上没有已看、收藏、更多");
            await SaveProbeScreenAsync("local-libraries-series-screen.png");
            // 只用原生焦点与 UIA，不注入共享桌面的真实指针/按键，也不手工点亮操作层。
            var container = Descendants(seriesPage).OfType<ItemContainer>()
                .Single(item => ReferenceEquals(item.Tag, seriesGroup));
            if (container.FindName("GroupActions") is not StackPanel actions)
                throw new InvalidOperationException("真实作品卡 ItemContainer 找不到操作组（FindName）");
            if (container.FindName("GroupMore") is not Button more)
                throw new InvalidOperationException("真实作品卡 ItemContainer 找不到更多按钮（FindName）");
            Require(container.FindName("GroupHoverShade") is Border, "作品卡没有焦点操作遮罩");
            var hasGroupFocus = typeof(LocalLibraryPage).GetMethod("HasGroupFocus",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("本地库缺少当前 XamlRoot 的卡片焦点判定");
            bool CardFocused() => hasGroupFocus.Invoke(null, [container]) is true;
            string FocusStateText() => $"操作层={actions.Visibility}/{actions.Opacity}，更多={more.IsLoaded}/{more.IsEnabled}，卡内焦点={CardFocused()}，当前卡={seriesPage.ViewModel.Groups.Contains(seriesGroup)}，焦点={FocusManager.GetFocusedElement(container.XamlRoot)?.GetType().Name}";
            Require(container.Focus(FocusState.Keyboard), "作品卡不能接受键盘焦点");
            await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(container.XamlRoot), container)
                && CardFocused() && actions.Visibility == Visibility.Visible && actions.Opacity == 1);
            Require(more.Focus(FocusState.Keyboard), "更多按钮不能接受键盘焦点");
            await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(container.XamlRoot), more)
                && CardFocused() && actions.Visibility == Visibility.Visible);
            await LayoutAsync(seriesPage);
            await SaveProbeScreenAsync("local-libraries-series-actions-screen.png");
            var fileSnapshot = coordinator.EntriesFor("series").Select(entry => entry.Source.Path).Order(StringComparer.Ordinal).ToArray();
            foreach (var command in new[] { "移出媒体库", "删除本地文件" })
            {
                Require(more.Focus(FocusState.Keyboard), "打开菜单前更多按钮不能取得键盘焦点：" + command + "；" + FocusStateText());
                Invoke(more);
                await UntilAsync(() => MenuItems().Any(item => item.Text == "移出媒体库")
                    && MenuItems().Any(item => item.Text == "删除本地文件"));
                var action = MenuItems().Single(item => item.Text == command);
                Require(action.Focus(FocusState.Keyboard), "删除相关菜单项不能取得键盘焦点：" + command);
                Invoke(action);
                await UntilAsync(() => Dialogs().Any(dialog => dialog.Title?.ToString() == command));
                var confirm = Dialogs().Single(dialog => dialog.Title?.ToString() == command);
                Require(confirm.DefaultButton == ContentDialogButton.Close && confirm.CloseButtonText == "取消",
                    "删除相关确认必须默认取消");
                await LayoutAsync(confirm);
                Require(actions.Visibility == Visibility.Visible && actions.Opacity == 1,
                    "确认打开时卡片操作层被收起：" + command + "；" + FocusStateText());
                Invoke(Descendants(confirm).OfType<Button>().Single(button => button.Name == "CloseButton"));
                await UntilAsync(() => !Dialogs().Any() && !MenuItems().Any());
                // 不手工 Focus/点亮：必须由正式页面在异步确认取消之后恢复原生焦点。
                await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(container.XamlRoot), more)
                    && CardFocused() && actions.Visibility == Visibility.Visible && actions.Opacity == 1);
                Require(ReferenceEquals(FocusManager.GetFocusedElement(container.XamlRoot), more) && CardFocused(),
                    "取消确认没有恢复更多按钮焦点：" + command + "；" + FocusStateText());
                Require(coordinator.EntriesFor("series").Select(entry => entry.Source.Path).Order(StringComparer.Ordinal).SequenceEqual(fileSnapshot)
                    && fileSnapshot.All(File.Exists), "取消确认改变了本地索引或源文件：" + command);
            }
            var leaveCard = Get<AppBarButton>(seriesPage, "LocalLibraryRefresh");
            Require(leaveCard.Focus(FocusState.Keyboard), "离焦目标不能接受键盘焦点");
            await UntilAsync(() => !CardFocused() && actions.Visibility == Visibility.Collapsed && actions.Opacity == 0);
            await seriesPage.ViewModel.ToggleWatchedAsync(seriesGroup);
            var watchedEntries = coordinator.EntriesFor("series");
            Require(seriesGroup.Watched && watchedEntries.All(entry => entry.Watched),
                $"封面已看没有写入本机索引：卡片={seriesGroup.Watched}，索引={string.Join(", ", watchedEntries.Select(entry => $"{entry.Metadata.MediaType}/{entry.Metadata.MediaSource}/{entry.Metadata.MediaId}:{entry.Metadata.Season}/{entry.Metadata.Episode}={entry.Watched}"))}");
            await seriesPage.ViewModel.ToggleFavoriteAsync(seriesGroup);
            Require(seriesGroup.Favorite && coordinator.EntriesFor("series").All(entry => entry.Favorite), "封面收藏没有写入本机索引");
            await seriesPage.ViewModel.OpenAsync(seriesGroup);
            await UntilAsync(() => shell.Pages.Content is DetailPage detail && detail.ViewModel.IsLocal);
            var localDetail = (DetailPage)shell.Pages.Content;
            await UntilAsync(() => localDetail.ViewModel.PlayTarget is not null && localDetail.ViewModel.ShownEpisodes.Count == 2
                && localDetail.ViewModel.IsReady && !localDetail.ViewModel.Busy);
            ResizeProbeClient(1100, 860);
            await UntilAsync(() => { _root.UpdateLayout(); return Math.Abs(_root.ActualWidth - 1100) < 1; });
            await LayoutAsync(localDetail);
            await Task.Delay(400);
            await LayoutAsync(localDetail);
            Require(localDetail.ViewModel.Title == "示例剧集" && localDetail.ViewModel.PlayTarget!.IsLocal,
                "本地作品卡没有进入现有详情页，或播放目标不是本机条目");
            Require(localDetail.ViewModel.IsLocal && localDetail.ViewModel.FavoriteActionVisibility == Visibility.Visible,
                "本地详情页没有放开收藏");
            Require(localDetail.ViewModel.StoreMode && !localDetail.ViewModel.BackdropShown,
                "关闭沉浸后本机详情页仍按沉浸版式铺全幅背景");
            await UntilAsync(() => localDetail.ViewModel.StillImage is not null && localDetail.ViewModel.HeroImage is not null, 200);
            Require(localDetail.ViewModel.StillImage is not null, "本地详情封面没有显示海报");
            Require(localDetail.ViewModel.HeroImage is not null, "本地详情没有背景图");
            Require(localDetail.ViewModel.Watched && localDetail.ViewModel.Favorite, "封面已看与收藏没有带进详情页");
            await SaveProbeScreenAsync("local-libraries-detail-screen.png");
            shell.GoTo("local-library:mixed");
            await UntilAsync(() => shell.Pages.Content is LocalLibraryPage page && page.ViewModel.Title == "本地混合"
                && page.ViewModel.IsReady);
            var mixedPage = (LocalLibraryPage)shell.Pages.Content;
            await LayoutAsync(mixedPage);
            var mixedTabsHost = Get<SelectorBar>(mixedPage, "LocalLibraryTabs").Parent as FrameworkElement;
            Require(mixedPage.ViewModel.ContentType == LocalMediaLibraryType.Mixed
                && mixedPage.ViewModel.BrowseTabs.Count == 0
                && mixedTabsHost is { Visibility: Visibility.Collapsed },
                "混合内容库仍显示电影／剧集分类栏");
            await SaveProbeScreenAsync("local-libraries-mixed-screen.png");
            await coordinator.StopAsync();
            Require(server.Writes == 0, "自动本机整理向服务器提交了写操作");

            IEnumerable<MenuFlyoutItem> MenuItems() => VisualTreeHelper.GetOpenPopupsForXamlRoot(seriesPage.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>();
            IEnumerable<ContentDialog> Dialogs() => VisualTreeHelper.GetOpenPopupsForXamlRoot(seriesPage.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>();
        }
        finally
        {
            await coordinator.StopAsync();
            shell.Shutdown();
            _root.Children.Remove(shell);
            _window.TopMost = topMost;
        }
    }

    private async Task CheckLocalLibraryFacetScrollAsync(LocalLibraryPage page, string screenshot)
    {
        var last = page.ViewModel.BrowseFacetOptions.Last();
        Require(page.ViewModel.BrowseFacetOptions.Count() >= 48, "分类滚动夹具没有足够的分类");
        ResizeProbeClient(600, 860);
        await UntilAsync(() => { _root.UpdateLayout(); return Math.Abs(_root.ActualWidth - 600) < 1; });
        await LayoutAsync(page);
        var scroll = Get<ScrollViewer>(page, "LocalLibraryFacetScroll");
        Require(scroll.Visibility == Visibility.Visible && scroll.ViewportHeight > 0
            && scroll.ActualHeight < page.ActualHeight && scroll.ScrollableHeight > 200,
            "多分类没有受正文视口约束或没有产生可滚动内容");
        scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
        await UntilAsync(() => Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1);
        await LayoutAsync(page);
        var repeater = Get<ItemsRepeater>(page, "LocalLibraryFacets");
        var index = page.ViewModel.BrowseFacetOptions.Count() - 1;
        await UntilAsync(() => repeater.TryGetElement(index) is Button { IsLoaded: true });
        var button = (Button)repeater.TryGetElement(index)!;
        var position = button.TransformToVisual(scroll).TransformPoint(default);
        Require(ReferenceEquals(button.Tag, last) && button.ActualWidth > 0 && button.ActualHeight > 0
            && position.Y >= -1 && position.Y + button.ActualHeight <= scroll.ViewportHeight + 1,
            "窄窗滚动到底后最后一个分类没有完整进入真实视口");
        Require(button.Focus(FocusState.Keyboard), "最后一个分类不能取得键盘焦点");
        await SaveProbeScreenAsync(screenshot);
        Invoke(button);
        await UntilAsync(() => ReferenceEquals(page.ViewModel.SelectedBrowseFacet, last) && page.ViewModel.Groups.Count == 1);
        Require(scroll.Visibility == Visibility.Collapsed
            && Get<ItemsView>(page, "LocalLibraryGroups").Visibility == Visibility.Visible,
            "分类下钻后列表与海报墙没有互斥切换");
        Invoke(Get<HyperlinkButton>(page, "LocalLibraryBrowseGroup"));
        await UntilAsync(() => scroll.Visibility == Visibility.Visible && page.ViewModel.SelectedBrowseFacet is null);
        scroll.ChangeView(null, 0, null, true);
        await UntilAsync(() => scroll.VerticalOffset < 1);
        ResizeProbeClient(760, 860);
        await UntilAsync(() => { _root.UpdateLayout(); return Math.Abs(_root.ActualWidth - 760) < 1; });
        await LayoutAsync(page);
    }

    private static void SelectTab(SelectorBar tabs, string key)
    {
        var item = tabs.Items.OfType<SelectorBarItem>().Single(candidate => candidate.Tag as string == key);
        var peer = new SelectorBarItemAutomationPeer(item);
        Require(peer.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider, "分类项没有 UI Automation 选择模式：" + key);
        ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)).Select();
    }

    private static void Invoke(FrameworkElement control)
    {
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(control);
        Require(peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider, "控件没有 UI Automation 调用模式：" + control.Name);
        ((IInvokeProvider)peer!.GetPattern(PatternInterface.Invoke)).Invoke();
    }

    private sealed class LocalLibrariesProbeServices(IServiceProvider inner, LocalLibraryCoordinator coordinator) : IServiceProvider
    {
        public object? GetService(Type type) => type == typeof(LocalLibraryCoordinator) ? coordinator : inner.GetService(type);
    }
    private sealed class LocalLibrariesProbeServer : HttpMessageHandler
    {
        internal byte[] Image { get; init; } = [];
        internal int Writes { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("login/access-token", StringComparison.Ordinal)) return Task.FromResult(Json(new { access_token = "fixture-token" }));
            if (request.Method != HttpMethod.Get) { Writes++; throw new InvalidOperationException("禁止服务器媒体写入"); }
            var movieGenres = new[] { "动作", "剧情" }.Concat(Enumerable.Range(1, 48).Select(index => $"匿名类型{index:00}"))
                .Select(name => new { name }).ToArray();
            var studios = new[] { "示例电视台" }.Concat(Enumerable.Range(1, 48).Select(index => $"匿名电视台{index:00}"))
                .Select(name => new { name }).ToArray();
            var movie = new { title = "示例电影", year = "2026", type = "电影", media_source = "themoviedb", media_id = "42", tmdb_id = 42, poster_path = "https://artwork.invalid/poster.png", backdrop_path = "https://artwork.invalid/backdrop.png", genres = movieGenres, production_companies = new[] { new { name = "示例影业" } } };
            var series = new { title = "示例剧集", year = "2026", type = "电视剧", media_source = "themoviedb", media_id = "43", tmdb_id = 43, poster_path = "https://artwork.invalid/series.png", backdrop_path = "https://artwork.invalid/series-backdrop.png", genres = new[] { new { name = "剧情" }, new { name = "动画" } }, networks = studios };
            if (path.EndsWith("system/cache/image", StringComparison.Ordinal)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Image) });
            object? data = path switch
            {
                "/api/v1/dashboard/system" => new { version = "v3.0.8" },
                "/api/v1/media/42" => movie,
                "/api/v1/media/43" => series,
                "/api/v1/tmdb/43/1" => new[] { new { id = 432, season_number = 1, episode_number = 2, name = "第二集", overview = "匿名剧集简介", air_date = "2026-11-01" }, new { id = 433, season_number = 1, episode_number = 3, name = "第三集", overview = "匿名剧集简介", air_date = "2026-11-08" } },
                "/api/v1/subscribe/" => Array.Empty<object>(),
                "/api/v1/subscribe" => Array.Empty<object>(),
                "/api/v1/history/transfer/capabilities" => new { },
                _ => null
            };
            if (path.EndsWith("media/recognize", StringComparison.Ordinal)) data = request.RequestUri.Query.Contains("S01E", StringComparison.Ordinal)
                ? new { meta_info = new { begin_season = 1, begin_episode = request.RequestUri.Query.Contains("S01E03", StringComparison.Ordinal) ? 3 : 2 }, media_info = (object)series }
                : new { meta_info = new { }, media_info = (object)movie };
            return Task.FromResult(data is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json(data));
        }
    }
}
