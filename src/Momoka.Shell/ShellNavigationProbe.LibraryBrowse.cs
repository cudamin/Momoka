using System.Net;
using System.Reflection;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>2026-10-19 网页截图：电影库的影片、预告片、收藏共用这份十九条菜单。</summary>
    private const string MovieSortLabels =
        "IMDb 评分,分辨率,加入日期,发行日期,媒体容器,家长评分,导演,帧率,年份,影评人评分,播放日期,播放时长,播放次数,文件名,文件尺寸,标题,比特率,视频编解码器,随机";

    /// <summary>文件夹与混合内容「电影和节目」共用的二十五条菜单。</summary>
    private const string FolderSortLabels =
        "上次添加内容日期,专辑,专辑艺人,作曲家,分辨率,加入日期,发行日期,媒体容器,家长评分,导演,帧率,年份,影评人评分,播放日期,播放时长,播放次数,文件名,文件尺寸,标题,比特率,社区评分,编号,艺人,视频编解码器,随机";

    // 窗口可以在应用的默认主题之外独立切换深浅色。按控件的实际主题核对资源。
    private static ResourceDictionary TabPalette(FrameworkElement tab)
    {
        var palette = Application.Current.Resources.MergedDictionaries.Single(item =>
            item.Source?.ToString().EndsWith("Palette.xaml", StringComparison.OrdinalIgnoreCase) == true);
        var mode = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast ? "HighContrast" : tab.ActualTheme.ToString();
        return (ResourceDictionary)palette.ThemeDictionaries[mode];
    }

    private static void RequirePageTab(ToggleButton tab)
    {
        var fill = Descendants(tab).OfType<Border>().SingleOrDefault(element => element.Name == "TabFill");
        var label = Descendants(tab).OfType<ContentPresenter>().SingleOrDefault(element => element.Name == "TabLabel");
        Require(tab.IsChecked == true && tab.ActualHeight == 24 && tab.CornerRadius == new CornerRadius(12)
            && tab.FontSize == (double)Application.Current.Resources["EgCaptionFontSize"]
            && fill is { Opacity: 1 } && label is not null, $"{tab.Content} 页签选中后尺寸或底色层不正确");
        var palette = TabPalette(tab);
        // 弹窗的 VisualState 在浅色主题下按应用级（Dark）字典解析 ThemeResource，ThemeHost 会把深浅两份字典
        // 涂成同一套主题色；这里核对画到屏上的颜色等于该页签实际主题的选中色，不再要求是同一个画刷对象。
        var expectedFill = BrushColor((Brush?)palette["EgPageTabSelectedBackground"]);
        var expectedInk = BrushColor((Brush?)palette["EgPageTabSelectedForeground"]);
        var actualFill = BrushColor(fill!.Background);
        var actualInk = BrushColor(label!.Foreground);
        Require(actualFill == expectedFill && actualInk == expectedInk,
            $"{tab.Content} 页签未显示与搜索来源相同的柔光底与强调字：实际底 {actualFill}/字 {actualInk}，期望底 {expectedFill}/字 {expectedInk}（{tab.ActualTheme}）");
    }

    // 先把新页交回调用方，再等待加载。等待超时时 finally 也要释放刚导航到的页面。
    private static LibraryPage NavigateLibrary(Frame frame, LibraryRequest request)
    {
        frame.Navigate(typeof(LibraryPage), request);
        return (LibraryPage)frame.Content;
    }

    private async Task LibraryBrowseAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var oldTheme = ThemeHost.Current;
        var poster = await FixtureImageAsync();
        fixture.Transport.Reply = WithImages(_ => poster, (request, path) =>
        {
            // 电影推荐页照网页端 moviesuggestions.js 多问两条，两条都回裸数组 —— 落到下面那条
            // { Items, TotalRecordCount } 的通用答复上会解析失败。
            if (path.EndsWith("/Movies/Recommendations", StringComparison.Ordinal))
                return Json(new[]
                {
                    new
                    {
                        RecommendationType = "SimilarToRecentlyPlayed",
                        BaselineItemName = "离线媒体库内容",
                        Items = new[] { RecommendationMovie("library-sample-recommendation") }
                    }
                });
            if (path.EndsWith("/Items/Latest", StringComparison.Ordinal))
                return Json(new[] { RecommendationMovie("library-sample-latest") });
            // 用户网页端这两页都是 0 项（没装 Trailers 插件、没有收藏）。探针照空态跑，
            // 才能验电影库「预告片」「收藏」的工具栏、排序、筛选与设置，以及没有可播行时收起播放键。
            // 4.10.3.0 预告片签走 Users/{uid}/Items（无 ParentId，TrailersTab），必须先于下面
            // 「没有 ParentId 就交给默认答复」那一行，否则会被当成首页请求拿到一张假卡。
            if (Query(request, "IncludeItemTypes") == EmbyItemType.Trailer)
                return Json(new { Items = Array.Empty<EmbyItem>(), TotalRecordCount = 0 });
            if (Query(request, "ParentId") is null) return null;
            if (Query(request, "ParentId") == "library-playlists")
            {
                var lists = Enumerable.Range(1, 14).Select(i => new EmbyItem
                { Id = "list-" + i, Type = EmbyItemType.Playlist, Name = $"播放列表 {i:00}" }).ToArray();
                lists[0].ImageTags["Primary"] = "fixture";
                return Json(new { Items = lists, TotalRecordCount = lists.Length });
            }
            if (Query(request, "Filters")?.Contains("IsFavorite", StringComparison.Ordinal) == true)
                return Json(new { Items = Array.Empty<EmbyItem>(), TotalRecordCount = 0 });
            var index = path.EndsWith("/Genres", StringComparison.Ordinal) || path.EndsWith("/Studios", StringComparison.Ordinal);
            // 继续观看那一条没有 IncludeItemTypes（它就是 Resume）。条目类型跟着库走：电影库那一排装电影，
            // 电视剧库装单集 —— 与生产代码按 CollectionType 过滤的口径一致（ParentId 就是 library-<分类>）。
            var resume = path.EndsWith("/Items/Resume", StringComparison.Ordinal);
            var resumeType = Query(request, "ParentId") == "library-movies" ? EmbyItemType.Movie : EmbyItemType.Episode;
            var folders = Query(request, "Recursive") == "false";
            var type = index ? path.EndsWith("/Genres", StringComparison.Ordinal) ? "Genre" : "Studio"
                : resume ? resumeType
                : folders ? EmbyItemType.Folder
                : (Query(request, "IncludeItemTypes") ?? EmbyItemType.Movie).Split(',')[0];
            var sample = new EmbyItem { Id = "library-sample-" + type, Name = index ? "科幻与动画" : "离线媒体库内容", Type = type };
            // 索引页的两类图各挂各的那一格：类型的四格封面是 Primary，播出平台的台标是 Thumb
            // （本机 4.10.1.0 实测 23 个有图的台全在 Thumb 里）。两格都挂上就分不出卡片到底要的哪一格了。
            // 文件夹条目照真实服务器：ImageTags 空，封面标记只放在顶层 PrimaryImageTag。
            if (type == EmbyItemType.Studio) sample.ImageTags["Thumb"] = "fixture";
            else if (folders)
            {
                sample.Name = "离线文件夹";
                sample.IsFolder = true;
                sample.PrimaryImageTag = "fixture";
                // 文件夹的封面借自子条目：图片接口必须按这个 Id 去要，拿文件夹自己的 Id 会 404。
                sample.PrimaryImageItemId = "library-sample-folder-poster";
            }
            else sample.ImageTags["Primary"] = "fixture";
            if (type == EmbyItemType.Studio) sample.PrimaryImageAspectRatio = 16.0 / 9.0;
            // 推荐页三排卡片底下那两行字要真的能读出来：剧集写年份区间，单集写「SxxExx - 集名」。
            if (type == EmbyItemType.Series)
            {
                sample.ProductionYear = 2006;
                sample.Status = "Continuing";
                sample.UserData = new EmbyUserData { UnplayedItemCount = 3 };
            }
            else if (type == EmbyItemType.Episode)
            {
                sample.Name = "敏北";
                sample.SeriesName = "离线剧集";
                sample.ParentIndexNumber = 1;
                sample.IndexNumber = 7;
            }
            return Json(new { Items = new[] { sample }, TotalRecordCount = 1 });
        });
        // 电影推荐页那两条裸数组答复里的片子：有 Id、名字、类型与一张假封面，卡片就画得出来。
        // 两类答复各用一个 Id，好让「哪一排读了哪一条」在请求记录里分得清。
        static EmbyItem RecommendationMovie(string id)
        {
            var movie = new EmbyItem { Id = id, Name = "离线媒体库内容", Type = EmbyItemType.Movie };
            movie.ImageTags["Primary"] = "fixture";
            return movie;
        }
        var frame = AddProbeFrame();
        LibraryPage? page = null;
        try
        {
            page = NavigateLibrary(frame, fixture.LibraryRoot("播放列表", "library-playlists", "playlists"));
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
            Require(page.ViewModel.IsLibraryDetailPage && !page.ViewModel.IsSectionLibrary
                && Get<TextBlock>(page, "LibraryItemCount").Text == "共 14 项", "未进入无分区的播放列表库");
            foreach (var width in new[] { 1100, 360, 760 })
            {
                await LayoutAtClientSizeAsync(page, width, 800);
                // 等卡墙实际换列，避免窗口刚缩窄时截到上一帧的宽屏布局。
                await UntilAsync(() =>
                {
                    var cards = Descendants(page).OfType<PosterCard>().Where(p => p.ActualWidth > 0).ToArray();
                    return cards.Length >= page.ViewModel.GridColumns && cards.All(p => Left(p, page) + p.ActualWidth <= page.ActualWidth + 1);
                });
                await UntilAsync(() => Descendants(page).OfType<PosterCard>().Any(poster => poster.ActualWidth > 0
                    && poster.Card?.Item.Id == "list-1" && Get<Image>(poster, "Poster").Source is not null));
                await WaitForDiagnosticsFrameAsync();
                await SaveProbeScreenAsync($"library-playlists-{width}-screen.png");
                RequireCenteredToolbar(page, wrapped: width == 360);
                var posters = Descendants(page).OfType<PosterCard>()
                    .Where(poster => poster.ActualWidth > 0 && poster.Card?.Item.Type == EmbyItemType.Playlist).ToArray();
                Require(posters.All(poster => Get<ContentPresenter>(poster, "LibraryCoverHost").Content is null),
                    "播放列表库内的条目套用了首页库插画");
                Require(posters.Any(poster => poster.Card!.Item.Id != "list-1" && Get<Image>(poster, "Poster").Source is null
                    && Descendants(Get<Grid>(poster, "ArtContent")).OfType<FontIcon>()
                        .Any(icon => icon.Glyph == poster.Card.Glyph && icon.ActualHeight > 0)),
                    "无图播放列表条目未保留默认图标");
            }

            // 三套分类：电影库没有「合集」，混合内容库没有推荐／预告／收藏。电视剧库放最后，
            // 末尾那段「迟到响应与载入失败」用的就是它的「集」页。
            foreach (var collection in new[] { "movies", "mixed", "tvshows" })
            {
                var libraryId = "library-" + collection;
                var request = fixture.LibraryRoot("离线媒体库", libraryId, collection);
                page?.Release();
                page = NavigateLibrary(frame, request);
                await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
                Require(page.ViewModel.Cards.Count == 1, "媒体库首屏未载入");
                Require(page.ProbeActionInvokeGuard(), "动作按钮后的同卡调用没有被吞掉，点更多会顺带打开条目");
                var tabs = Get<WrapRow>(page, "LibrarySections");
                var labels = string.Join(',', tabs.Children.OfType<ToggleButton>().Select(tab => tab.Content));
                var expectedSections = collection switch
                {
                    "movies" => "影片,推荐,预告片,类型,收藏,文件夹",
                    "mixed" => "电影和节目,类型,文件夹",
                    _ => "节目,推荐,预告,收藏,类型,播出平台,集,文件夹"
                };
                Require(labels == expectedSections, $"分类顺序与网页不同（{collection}：{labels}）");
                Require(Get<Button>(page, "PlayAllButton").Visibility == (collection == "tvshows" ? Visibility.Collapsed : Visibility.Visible), $"{collection} 的播放工具栏不对");
                Require(Get<TextBlock>(page, "LibraryItemCount").Text == "共 1 项", "工具栏总数未更新");
                // 两张网页截图：电影库的「影片」开在加入日期降序，混合内容库开在标题升序；
                // 电视剧库的「节目」也是标题升序。每个库用不同的 ParentId，记忆键互不相干。
                if (collection == "movies")
                    Require(page.ViewModel.SortKey == EmbySortBy.DateAdded && page.ViewModel.SortDescending
                        && page.ViewModel.SortLabel == "加入日期",
                        $"电影库「影片」的默认排序不是加入日期降序（{page.ViewModel.SortLabel}）");
                else
                    Require(page.ViewModel.SortKey == EmbySortBy.Name && !page.ViewModel.SortDescending
                        && page.ViewModel.SortLabel == "标题",
                        $"{collection} 的默认排序不是标题升序（{page.ViewModel.SortLabel}）");
                foreach (var width in new[] { 1100, 760, 520, 360 })
                {
                    await LayoutAtClientSizeAsync(page, width, 800);
                    var title = Get<TextBlock>(page, "LibraryTitle");
                    Require(page.ViewModel.IsLibraryDetailPage && title.Visibility == Visibility.Collapsed
                        && title.Text == page.ViewModel.Heading,
                        $"媒体库详情页仍显示页内库名（{title.Text}：{title.Visibility}）");
                    var surface = Get<Border>(page, "LibrarySectionsSurface");
                    var box = surface.TransformToVisual(page).TransformBounds(new(0, 0, surface.ActualWidth, surface.ActualHeight));
                    var pageRoot = Get<Grid>(page, "PageRoot");
                    var rootTop = pageRoot.TransformToVisual(page)
                        .TransformBounds(new(0, 0, pageRoot.ActualWidth, pageRoot.ActualHeight)).Top;
                    Require(Math.Abs(box.Top - rootTop - 12) <= 1.5,
                        $"页内原库名与右侧空位没有整行收起（分类栏顶距 {box.Top - rootTop:0.#} DIP）");
                    Require(box.Left >= -1 && box.Right <= page.ActualWidth + 1, "分类栏被裁切");
                    Require(Math.Abs(box.Left + box.Width / 2 - page.ActualWidth / 2) <= 2, "分类栏没有居中");
                    RequireCenteredToolbar(page);
                    Require(surface.Padding == new Thickness(4) && surface.CornerRadius == new CornerRadius(16), "分类栏与搜索来源栏的间距或圆角不同");
                    RequirePageTab(tabs.Children.OfType<ToggleButton>().Single(tab => tab.IsChecked == true));
                    foreach (var line in tabs.Children.OfType<ToggleButton>().GroupBy(tab =>
                        Math.Round(tab.TransformToVisual(page).TransformPoint(new(0, 0)).Y)))
                    {
                        var bounds = line.Select(tab => tab.TransformToVisual(page).TransformBounds(new(0, 0, tab.ActualWidth, tab.ActualHeight))).ToArray();
                        Require(Math.Abs((bounds.Min(value => value.Left) + bounds.Max(value => value.Right)) / 2 - page.ActualWidth / 2) <= 2,
                            "分类栏换行之后该行没有居中");
                    }
                    foreach (var tab in tabs.Children.OfType<ToggleButton>())
                    {
                        var peer = new ToggleButtonAutomationPeer(tab);
                        Require(peer.GetAutomationId() == "LibrarySection" + tab.Tag && peer.GetName() == tab.Content.ToString(), "分类无法稳定定位或读出名称");
                    }
                    var toolbar = Get<Grid>(page, "ToolbarSurface");
                    var controls = toolbar.TransformToVisual(page).TransformBounds(new(0, 0, toolbar.ActualWidth, toolbar.ActualHeight));
                    Require(controls.Left >= -1 && controls.Right <= page.ActualWidth + 1 && controls.Top >= box.Bottom, "工具栏未在分类下方或被裁切");
                    Require(Math.Abs(controls.Left + controls.Width / 2 - page.ActualWidth / 2) <= 2, "工具栏没有居中");
                    // 2026-12-01 审查：「共 N 项」比同一行的按钮高出一截 —— WrapRow 从前把每个孩子按自己量出来的高
                    // 摆在行顶，读数写的 VerticalAlignment="Center" 没处生效。和同一行第一颗按钮比竖向中线。
                    var count = Get<TextBlock>(page, "LibraryItemCount");
                    if (count.Visibility == Visibility.Visible)
                    {
                        var countBox = count.TransformToVisual(page).TransformBounds(new(0, 0, count.ActualWidth, count.ActualHeight));
                        var neighbours = Get<WrapRow>(page, "Toolbar").Children.OfType<Button>()
                            .Where(button => button.Visibility == Visibility.Visible)
                            .Select(button => button.TransformToVisual(page).TransformBounds(new(0, 0, button.ActualWidth, button.ActualHeight)))
                            .Where(box => box.Top < countBox.Bottom && countBox.Top < box.Bottom)
                            .ToList();
                        Require(neighbours.Count > 0, $"工具栏读数那一行没有按钮（{collection}，{width}）");
                        var drift = countBox.Top + countBox.Height / 2 - (neighbours[0].Top + neighbours[0].Height / 2);
                        Require(Math.Abs(drift) <= 1, $"工具栏读数没有和同一行的按钮竖向居中，偏 {drift:0.#}（{collection}，{width}）");
                    }
                    // 2026-10-19 用户令「emby 库封面和上方组件的空挡太大了，缩短」：收起的选择栏、筛选条、
                    // 状态条与浏览分组从前仍按 RowSpacing 占位，工具栏到封面空出 100 像素。量活元素：
                    // 工具栏下沿到第一张封面之间的距离应当就是一档内容间距，而不是一串空行之和。
                    var posterTop = Descendants(Get<ItemsView>(page, "CardWall")).OfType<PosterCard>()
                        .Select(card => card.TransformToVisual(page).TransformPoint(new(0, 0)).Y)
                        .DefaultIfEmpty(double.NaN).Min();
                    var coverGap = posterTop - controls.Bottom;
                    Require(coverGap >= 8 && coverGap <= 24,
                        $"封面离上方工具栏的空白是 {coverGap:0} 像素，期望 20 像素左右（收起行仍在占间距？）");
                    await SaveReturnFrameAsync(page, $"library-{collection}-{width}.png");
                }
                await LayoutAtClientSizeAsync(page, 900, 700);
                foreach (var theme in UiThemes.All)
                {
                    ThemeHost.Apply(theme);
                    await LayoutAsync(page);
                    await SaveProbeScreenAsync($"library-{collection}-{theme.Id}-screen.png");
                }
                async Task SelectAsync(LibrarySection section)
                {
                    var tab = Get<WrapRow>(page, "LibrarySections").Children.OfType<ToggleButton>().Single(value => (LibrarySection)value.Tag == section);
                    ((IToggleProvider)new ToggleButtonAutomationPeer(tab).GetPattern(PatternInterface.Toggle)).Toggle();
                    await UntilAsync(() => page.ViewModel.Section == section && page.ViewModel.IsReady && !page.ViewModel.Busy);
                    Require(request.Section == section && Get<WrapRow>(page, "LibrarySections").Children.OfType<ToggleButton>().Count(value => value.IsChecked == true) == 1, "分类选择未保存或不是单选");
                }
                // 电影库的「预告片」与「收藏」在网页端是普通网格：有排序、筛选、设置，
                // 但空页时没有可播行，播放/随机播放收起。这三样与电影「影片」共用同一份菜单。
                async Task CheckMovieOptionPanelsAsync(string name, int filterRows, string filterLabels, int fieldRows)
                {
                    var entries = page.ViewModel.SortEntries().Select(entry => entry.Option.Label).ToArray();
                    Require(string.Join(',', entries) == MovieSortLabels,
                        $"这一页的排序菜单与电影「影片」不同：{string.Join(',', entries)}");
                    Require(Get<Button>(page, "SortButton").Visibility == Visibility.Visible
                        && Get<Button>(page, "FilterButton").Visibility == Visibility.Visible
                        && Get<Button>(page, "LibrarySettingsButton").Visibility == Visibility.Visible,
                        "这一页缺少排序、筛选或设置");
                    page.ShowFilterPanel();
                    await SettleAsync();
                    Require(page.FilterOverlay.Visibility == Visibility.Visible, "这一页的筛选面板没有打开");
                    Require(page.FilterPane.RowLabels.Count == filterRows
                        && string.Join(',', page.FilterPane.RowLabels) == filterLabels,
                        $"这一页的筛选面板与网页端不同：{string.Join(',', page.FilterPane.RowLabels)}");
                    await LayoutAsync(page);
                    await SaveProbeScreenAsync($"library-movies-{name}-filter-screen.png");
                    page.CloseFilterImmediately();
                    await SettleAsync();
                    var gear = Get<Button>(page, "LibrarySettingsButton");
                    var invoke = FrameworkElementAutomationPeer.CreatePeerForElement(gear)
                        ?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
                    Require(invoke is not null, "这一页的设置入口没有可调用的自动化入口");
                    invoke!.Invoke();
                    await SettleAsync();
                    Require(page.SettingsOverlay.Visibility == Visibility.Visible, "这一页的设置面板没有打开");
                    Require(page.SettingsPane.FieldRows.Children.Count == fieldRows,
                        $"这一页的设置字段数不对（{page.SettingsPane.FieldRows.Children.Count}，期望 {fieldRows}）");
                    var labels = page.SettingsPane.FieldRows.Children.OfType<Grid>()
                        .Select(row => row.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? "").ToArray();
                    Require(labels.Contains("IMDb 评分"), $"电影设置面板的评分行不对：{string.Join(',', labels)}");
                    await LayoutAsync(page);
                    await SaveProbeScreenAsync($"library-movies-{name}-settings-screen.png");
                    page.CloseSettingsImmediately();
                    await SettleAsync();
                }
                page.ViewModel.ChooseSort(EmbySortBy.Find(EmbySortBy.DateAdded)!);
                await UntilAsync(() => !page.ViewModel.Busy);
                page.ViewModel.Filters.Genres.Add("动画");
                page.ViewModel.ApplyFilters();
                await UntilAsync(() => !page.ViewModel.Busy);
                await LayoutAsync(page);
                Require(Get<Button>(page, "FilterButton").ActualWidth >= 52, "筛选数字徽标被窄按钮裁切");
                var activeChips = Get<WrapRow>(page, "LibraryFilterChips");
                Require(page.ViewModel.FilterCount > 0 && activeChips.Visibility == Visibility.Collapsed && activeChips.ActualHeight == 0
                    && page.ViewModel.FilterChips.Count == 0,
                    $"Emby 库生效筛选仍铺出标签行或占位（{activeChips.Visibility}，{activeChips.ActualHeight}，{page.ViewModel.FilterChips.Count}）");
                await SaveProbeScreenAsync($"library-{collection}-filter-badge-screen.png");
                await SelectAsync(LibrarySection.Genres);
                Require(Get<Button>(page, "FilterButton").Visibility == Visibility.Collapsed
                    && Get<WrapRow>(page, "LibraryFilterChips").Visibility == Visibility.Collapsed, "类型索引仍有筛选残留");
                await CheckIndexSectionAsync(page, request, fixture, "genres", EmbyItemType.Genre, collection);
                page.ViewModel.Open(page.ViewModel.Cards[0]);
                await UntilAsync(() => request.BrowseGroup is not null && page.ViewModel.IsReady && !page.ViewModel.Busy);
                // 4.10.3.0 下钻发 id（GenreIds=item.Id）；只有没有 id 的旧条目才退回名称键 Genres=。
                Require(Get<Button>(page, "FilterButton").Visibility == Visibility.Visible
                    && fixture.Transport.Requests.Last(value => value.Contains("ParentId", StringComparison.Ordinal))
                        .Contains("GenreIds=library-sample-Genre", StringComparison.Ordinal), "类型下钻没有真正发出作用域查询");
                // 下钻之后那一页装的是剧集，不是类型名：卡片要退回普通海报（方卡与「只有标题」的字段表都属于
                // 索引页）。字段表那一头问的是「这一页认不认那十四项」而不是「画了几项」—— 这一页生效的仍是
                // 用户勾过的字段，而索引页上刚默认只勾了标题。
                Require(page.ViewModel.IndexKind == LibraryIndexKind.None
                    && LibraryDisplayCatalog.FieldsFor(page.ViewModel.Section, LibraryView.Poster,
                        page.ViewModel.IndexKind, page.ViewModel.CollectionType).Count
                        == (collection == "tvshows" ? 14 : 22), "类型下钻之后还按索引页画");
                var drilledCard = page.ViewModel.Cards[0];
                Require(Math.Abs(drilledCard.PosterHeight - Math.Round(drilledCard.CardWidth * 1.5)) <= 1,
                    $"类型下钻之后的卡片不是 2:3 的海报（宽 {drilledCard.CardWidth}，高 {drilledCard.PosterHeight}）");
                await page.ViewModel.LeaveBrowseGroupAsync();
                await SelectAsync(LibrarySection.Items);
                Require(page.ViewModel.SortKey == EmbySortBy.DateAdded && page.ViewModel.Filters.Genres.Contains("动画"), "分类切回丢失原排序筛选");

                if (collection != "mixed")
                {
                    await SelectAsync(LibrarySection.Favorites);
                    Require(fixture.Transport.Requests.Last(value => value.Contains("ParentId", StringComparison.Ordinal))
                        .Contains("IsFavorite", StringComparison.Ordinal), "库内收藏未带固定条件");
                    if (collection == "tvshows")
                    {
                        // 电视剧收藏是两排货架，网页端没有工具栏；电影收藏是普通网格，要留着。
                        Require(Get<Grid>(page, "ToolbarSurface").Visibility == Visibility.Collapsed,
                            "电视剧收藏货架仍显示工具栏");
                    }
                    else
                    {
                        Require(Get<Grid>(page, "ToolbarSurface").Visibility == Visibility.Visible, "电影收藏页没有工具栏");
                        Require(page.ViewModel.SortLabel == "加入日期" && page.ViewModel.SortDescending,
                            $"电影收藏默认排序不是加入日期降序（{page.ViewModel.SortLabel}）");
                        Require(Get<Button>(page, "PlayAllButton").Visibility == Visibility.Collapsed,
                            "电影收藏空页仍显示播放");
                        await CheckMovieOptionPanelsAsync("favorites", 28,
                            "播放状态,收藏,重制,类型,家长评分,工作室,标签,年份,媒体容器,视频编解码器,视频类型,分辨率,3D,音频编解码器,音频布局,音频语言,字幕,字幕编解码器,字幕语言,预告片,附加篇,主题曲,主题视频,已锁定,概要,IMDb Id,Tvdb Id,MovieDb Id",
                            22);
                    }
                }

                if (collection == "movies")
                {
                    await SelectAsync(LibrarySection.Trailers);
                    Require(page.ViewModel.Cards.Count == 0, "预告片空页仍有卡片");
                    Require(Get<Grid>(page, "ToolbarSurface").Visibility == Visibility.Visible, "预告片页没有工具栏");
                    Require(Get<Button>(page, "PlayAllButton").Visibility == Visibility.Collapsed,
                        "预告片空页仍显示播放");
                    Require(page.ViewModel.SortLabel == "标题" && !page.ViewModel.SortDescending,
                        $"预告片默认排序不是标题升序（{page.ViewModel.SortLabel}）");
                    await CheckMovieOptionPanelsAsync("trailers", 23,
                        "播放状态,收藏,类型,家长评分,工作室,标签,年份,媒体容器,视频编解码器,视频类型,分辨率,3D,音频编解码器,音频布局,音频语言,字幕,字幕编解码器,字幕语言,已锁定,概要,IMDb Id,Tvdb Id,MovieDb Id", 22);
                }
                else if (collection == "tvshows")
                {
                    await SelectAsync(LibrarySection.Episodes);
                    Require(page.ViewModel.Cards[0].Item.Type == EmbyItemType.Episode, "集查询没有切换类型");
                    await SelectAsync(LibrarySection.Studios);
                    await CheckIndexSectionAsync(page, request, fixture, "studios", EmbyItemType.Studio, collection);
                    page.ViewModel.Open(page.ViewModel.Cards[0]);
                    await UntilAsync(() => request.BrowseGroup is not null && page.ViewModel.IsReady && !page.ViewModel.Busy);
                    Require(fixture.Transport.Requests.Last(value => value.Contains("ParentId", StringComparison.Ordinal))
                        .Contains("StudioIds=library-sample-Studio", StringComparison.Ordinal), "播出平台没有真正下钻");
                    await page.ViewModel.LeaveBrowseGroupAsync();
                    await UntilAsync(() => !page.ViewModel.Busy);
                }
                else
                {
                    // 混合内容库只有三个分区：推荐、预告、收藏、集与播出平台一个都不该冒出来。
                    Require(page.ViewModel.BrowseSections.All(entry => entry.Section is
                        LibrarySection.Items or LibrarySection.Genres or LibrarySection.Folders),
                        "混合内容库混进了别的库的分区");
                }

                if (collection != "mixed")
                {
                    await SelectAsync(LibrarySection.Recommended);
                    Require(Get<Button>(page, "SortButton").Visibility == Visibility.Collapsed
                        && Get<Button>(page, "FilterButton").Visibility == Visibility.Collapsed, "推荐还显示不生效的排序筛选");
                    // 推荐页：电视剧库是三排货架（继续观看／最新集／最近发布的剧集，2026-10-17 用户令），
                    // 电影库是「继续观看／最新影片」加服务器推荐的那几组（2026-11-01，照网页端 movie suggestions）。
                    if (collection == "tvshows")
                    {
                        Require(string.Join(',', page.ViewModel.RecommendedShelves.Select(shelf => shelf.Title)) == "继续观看,最新集,最近发布的剧集", "推荐页三排标题与网页不同");
                        Require(Get<ScrollViewer>(page, "RecommendedScroll").Visibility == Visibility.Visible
                            && Get<ItemsRepeater>(page, "RecommendedRows").Visibility == Visibility.Visible
                            && page.TableScroll.Visibility == Visibility.Collapsed, "推荐页没有把网格换成三排货架");
                        Require(page.ViewModel.RecommendedShelves.All(shelf => shelf.Cards.Count == 1), "推荐页有一排没载入");
                        Require(page.ViewModel.RecommendedShelves[0].Cards[0].Subtitle == "S01E07 - 敏北", "继续观看那一排的集号行不对");
                        Require(page.ViewModel.RecommendedShelves[1].Cards[0].Subtitle == "2006 - 现在"
                            && page.ViewModel.RecommendedShelves[1].Cards[0].UnplayedVisibility == Visibility.Visible, "最新集那一排的年份或未看角标不对");
                        Require(page.ViewModel.RecommendedShelves[2].Cards[0].Subtitle == "S01E07 - 敏北", "最近发布的剧集那一排的集号行不对");
                        Require(fixture.Transport.Requests.Any(value => value.Contains("Items/Resume", StringComparison.Ordinal)
                            && value.Contains($"ParentId={libraryId}", StringComparison.Ordinal)), "继续观看没有收在本库");
                        // 两帧：第一屏（继续观看 + 最新集）与滚到底（最近发布的剧集）。三排都在屏上，
                        // 靠这一对实图，不靠「集合里有三个元素」。
                        await LayoutAtClientSizeAsync(page, 1100, 800);
                        await SaveProbeScreenAsync("library-tvshows-recommended-screen.png");
                        Get<ScrollViewer>(page, "RecommendedScroll").ChangeView(null, double.MaxValue, null, disableAnimation: true);
                        await LayoutAsync(page);
                        await SaveProbeScreenAsync("library-tvshows-recommended-bottom-screen.png");
                        Get<ScrollViewer>(page, "RecommendedScroll").ChangeView(null, 0, null, disableAnimation: true);
                        await LayoutAtClientSizeAsync(page, 900, 700);
                    }
                    else
                    {
                        // 电影库照网页端 movie suggestions：两排固定货架（继续观看、最新影片）后面接服务器
                        // 按推荐理由给的那一组，牌子由 RecommendationType + 基准片名合成。
                        var movieTitles = string.Join(',', page.ViewModel.RecommendedShelves.Select(shelf => shelf.Title));
                        Require(movieTitles == "继续观看,最新影片,类似看过：离线媒体库内容",
                            $"电影库推荐页的货架与网页不同（{movieTitles}）");
                        Require(Get<ScrollViewer>(page, "RecommendedScroll").Visibility == Visibility.Visible
                            && Get<ItemsRepeater>(page, "RecommendedRows").Visibility == Visibility.Visible
                            && page.TableScroll.Visibility == Visibility.Collapsed, "电影库的推荐没有把网格换成货架");
                        Require(page.ViewModel.RecommendedShelves.All(shelf => shelf.Cards.Count == 1), "电影库推荐页有一排没载入");
                        Require(fixture.Transport.Requests.Any(value => value.Contains("Movies/Recommendations", StringComparison.Ordinal)
                            && value.Contains($"ParentId={libraryId}", StringComparison.Ordinal)), "服务器推荐没有收在本库");
                        Require(fixture.Transport.Requests.Any(value => value.Contains("/Items/Latest", StringComparison.Ordinal)
                            && value.Contains($"ParentId={libraryId}", StringComparison.Ordinal)), "最新影片没有收在本库");
                        await LayoutAtClientSizeAsync(page, 1100, 800);
                        await SaveProbeScreenAsync("library-movies-recommended-screen.png");
                        // 服务器推荐那几排在第二屏：滚到底再拍一张，三排都在屏上，靠实图看牌子与卡片。
                        Get<ScrollViewer>(page, "RecommendedScroll").ChangeView(null, double.MaxValue, null, disableAnimation: true);
                        await LayoutAsync(page);
                        await SaveProbeScreenAsync("library-movies-recommended-bottom-screen.png");
                        Get<ScrollViewer>(page, "RecommendedScroll").ChangeView(null, 0, null, disableAnimation: true);
                        await LayoutAtClientSizeAsync(page, 900, 700);
                    }
                }
                await SelectAsync(LibrarySection.Folders);
                await LayoutAsync(page);
                Require(fixture.Transport.Requests.Last(value => value.Contains("ParentId", StringComparison.Ordinal)).Contains("Recursive=false", StringComparison.Ordinal), "文件夹被拍平");
                Require(Get<Button>(page, "FilterButton").Visibility == Visibility.Collapsed, "文件夹页还有筛选键");
                // 网页端文件夹页保留播放与随机播放（BaseListController.supportsPlay 对默认预设为真），
                // 播放时递归取文件夹里的条目；Momoka 的两颗键据此显示。
                Require(Get<Button>(page, "PlayAllButton").Visibility == Visibility.Visible
                    && Get<Button>(page, "PlayRandomButton").Visibility == Visibility.Visible,
                    $"{collection} 的文件夹页没有按网页端保留播放/随机播放");
                var folderCard = Descendants(Get<ItemsView>(page, "CardWall")).OfType<PosterCard>()
                    .FirstOrDefault(card => card.Card?.Item.Id == "library-sample-Folder");
                Require(folderCard?.Card?.Item.PrimaryImageTag == "fixture",
                    $"文件夹卡没有读到顶层 PrimaryImageTag 封面（{folderCard?.Card?.Item.Type ?? "无卡"} / "
                    + $"{folderCard?.Card?.Item.PrimaryImageTag ?? "null"}）");
                await UntilAsync(() => fixture.Transport.Requests.Any(value =>
                    value.Contains("/Items/library-sample-folder-poster/Images/Primary", StringComparison.Ordinal)));
                var wall = Get<ItemsView>(page, "CardWall");
                var wallLeft = wall.TransformToVisual(page).TransformPoint(new(0, 0)).X;
                var wallCenter = wallLeft + wall.Padding.Left
                    + (wall.ActualWidth - wall.Padding.Left - wall.Padding.Right) / 2;
                var folderCenter = folderCard!.TransformToVisual(page).TransformPoint(new(0, 0)).X + folderCard.ActualWidth / 2;
                Require(Math.Abs(folderCenter - wallCenter) <= 2,
                    $"文件夹卡片没有居中（{folderCenter:0} / {wallCenter:0}）");
                Require(page.ViewModel.SortLabel == "文件名" && !page.ViewModel.SortDescending,
                    $"文件夹默认排序不是文件名升序（{page.ViewModel.SortLabel}）");
                var folderEntries = page.ViewModel.SortEntries().Select(entry => entry.Option.Label).ToArray();
                Require(string.Join(',', folderEntries) == FolderSortLabels,
                    $"文件夹排序菜单与网页端不同：{string.Join(',', folderEntries)}");
                var folderGear = Get<Button>(page, "LibrarySettingsButton");
                var folderInvoke = FrameworkElementAutomationPeer.CreatePeerForElement(folderGear)
                    ?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
                Require(folderInvoke is not null, "文件夹设置入口没有可调用的自动化入口");
                folderInvoke!.Invoke();
                await SettleAsync();
                Require(page.SettingsPane.FieldRows.Children.Count == 22,
                    $"文件夹设置字段数不对（{page.SettingsPane.FieldRows.Children.Count}）");
                var folderLabels = page.SettingsPane.FieldRows.Children.OfType<Grid>()
                    .Select(row => row.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? "").ToArray();
                Require(folderLabels.Contains("社区评分"), $"文件夹设置的评分行不对：{string.Join(',', folderLabels)}");
                await LayoutAsync(page);
                await SaveProbeScreenAsync($"library-{collection}-folders-settings-screen.png");
                page.CloseSettingsImmediately();
                await SettleAsync();
                if (collection == "mixed")
                {
                    // 只核对递归取数与调用一次假播放；不让探测器的「禁止播放」异常打断整趟。
                    fixture.Actions.CapturePlay = (_, _) => { };
                    var playAll = FrameworkElementAutomationPeer.CreatePeerForElement(Get<Button>(page, "PlayAllButton"))
                        ?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
                    Require(playAll is not null, "文件夹页播放按钮没有可调用的自动化入口");
                    playAll!.Invoke();
                    await UntilAsync(() => fixture.Actions.Plays == 1);
                    Require(fixture.Transport.Requests.Any(value =>
                        Uri.UnescapeDataString(value).Contains("Recursive=true", StringComparison.Ordinal)
                        && Uri.UnescapeDataString(value).Contains("IncludeItemTypes=Movie,Episode,Video", StringComparison.Ordinal)),
                        "文件夹播放没有递归取条目");
                }
                await SelectAsync(LibrarySection.Items);
                var sortLabels = page.BuildSortMenu();
                Require(page.SortList.Items.Count == sortLabels.Count && sortLabels.Count > 0, "排序菜单没有按条目填满");
                Require(string.Join(',', sortLabels) == string.Join(',', sortLabels.OrderBy(value => value, StringComparer.Ordinal)),
                    "排序菜单没有按字段名排序");
                var ticked = page.ViewModel.SortEntries().Where(entry => entry.IsChecked).ToList();
                Require(ticked.Count == 1 && ticked[0].Option.ValueOf(page.ViewModel.SortPreset) == page.ViewModel.SortKey,
                    "排序菜单里选中的不是当前那一项，或者不止一项");
                Require(ticked[0].ArrowVisibility == Visibility.Visible
                    && page.ViewModel.SortEntries().Where(entry => !entry.IsChecked).All(entry => entry.ArrowVisibility == Visibility.Collapsed),
                    "方向箭头没有只出现在选中那一行");
                if (collection == "tvshows")
                {
                    // 网页端「电视节目-节目」那一列：十三条，按字段名排。缺一条、多一条或换了顺序，
                    // 这一页就与截图不是同一个菜单。
                    Require(string.Join(',', sortLabels)
                        == "IMDb 评分,上次发布集日期,上次添加集日期,加入日期,发行日期,家长评分,导演,年份,影评人评分,播放日期,播放时长,标题,随机",
                        "电视剧库的排序菜单与网页端不同");
                }
                else if (collection == "movies")
                {
                    Require(string.Join(',', sortLabels) == MovieSortLabels,
                        $"电影库的排序菜单与网页端不同：{string.Join(',', sortLabels)}");
                }
                else
                {
                    // 混合内容库的「电影和节目」给的是文件夹那整份菜单（专辑、艺人、编号都在）。
                    Require(string.Join(',', sortLabels) == FolderSortLabels,
                        $"混合内容库的排序菜单与网页端不同：{string.Join(',', sortLabels)}");
                }
                await SaveProbeScreenAsync($"library-{collection}-sort-screen.png");

                // 筛选面板：网页端 modules/filtermenu 那一块。这里走用户点那颗筛选键的同一条路 ——
                // 打开面板、读它的行、改一处、看请求跟着变。
                page.CloseFilterImmediately();
                var filterButton = Get<Button>(page, "FilterButton");
                var openFilter = FrameworkElementAutomationPeer.CreatePeerForElement(filterButton)
                    ?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
                Require(openFilter is not null, "筛选键没有可调用的自动化入口");
                openFilter!.Invoke();
                await SettleAsync();
                Require(page.FilterOverlay.Visibility == Visibility.Visible, "筛选面板没有打开");
                Require(page.FilterPane.EveryTemplateResolves, "筛选面板有行没有可用的模板");
                await CheckLibraryPanelSizingAsync(page, page.FilterPane, $"library-{collection}-filter");

                var rows = page.FilterPane.RowLabels;
                if (collection == "tvshows")
                {
                    // 4.10.3.0 字段表（剧集预设）：视频行由 Series 的字段表裁掉，功能四条 / 元数据两条 / 缺少元数据三条不变；
                    // 家长评分与标签放开（baseitemcontroller.js getAvailableFields 的 Series 列有这两项）。
                    Require(string.Join(',', rows)
                        == "播放状态,收藏,重制,类型,家长评分,工作室,标签,年份,状态,预告片,附加篇,主题曲,主题视频,已锁定,概要,IMDb Id,Tvdb Id,MovieDb Id",
                        $"电视剧库的筛选面板与网页端不同：{string.Join(',', rows)}");
                }
                else if (collection == "mixed")
                {
                    // 4.10.3.0 混合内容页 getDisplayPreset() 返回 null：只推播放状态、收藏、类型、家长评分、
                    // 工作室、标签、年份、媒体容器、分辨率、3D（没有重制、功能四行与元数据行）。
                    Require(string.Join(',', rows)
                        == "播放状态,收藏,类型,家长评分,工作室,标签,年份,媒体容器,分辨率,3D",
                        $"混合内容库的筛选面板不对：{string.Join(',', rows)}");
                }
                else
                {
                    // 4.10.3.0 电影网页截图（对齐后的字段表）：标签放开、死行「画质」移除，媒体信息整组十一行 + 功能四行。
                    Require(string.Join(',', rows)
                        == "播放状态,收藏,重制,类型,家长评分,工作室,标签,年份,媒体容器,视频编解码器,视频类型,分辨率,3D,音频编解码器,音频布局,音频语言,字幕,字幕编解码器,字幕语言,预告片,附加篇,主题曲,主题视频,已锁定,概要,IMDb Id,Tvdb Id,MovieDb Id",
                        $"电影库的筛选面板不对：{string.Join(',', rows)}");
                }

                // 这一趟之前已经开着「类型：动画」，所以比的是「多了两条」，不是「等于两条」。
                var filterCountBefore = page.ViewModel.FilterCount;
                var playState = page.FilterPane.ViewModel.Rows.OfType<FilterSelectRow>().First(row => row.Label == "播放状态");
                // 网页端只在 Movie／Episode／Trailer／Audio／MusicVideo／Video 的 visibleSettings 里放 IsResumable；
                // 剧集（Series）与 4.10.3.0 混合内容页的 null 预设都没有断点（EmbyFilterBy.ChoicesFor 的 NotFor 含 Mixed）。
                Require(string.Join(',', playState.Choices)
                    == (collection == "movies" ? "全部,已播放,未播放,可继续播放" : "全部,已播放,未播放"),
                    $"播放状态的选项不对：{string.Join(',', playState.Choices)}");
                playState.SelectedIndex = 2;
                await UntilAsync(() => !page.ViewModel.Busy);
                Require(fixture.Transport.Requests.Last(value => value.Contains("ParentId", StringComparison.Ordinal))
                    .Contains("IsUnplayed", StringComparison.Ordinal), "播放状态没有真的发出去");

                var favorite = page.FilterPane.ViewModel.Rows.OfType<FilterSwitchRow>().First(row => row.Label == "收藏");
                favorite.IsOn = true;
                await UntilAsync(() => !page.ViewModel.Busy);
                Require(fixture.Transport.Requests.Last(value => value.Contains("ParentId", StringComparison.Ordinal))
                    .Contains("IsFavorite", StringComparison.Ordinal), "收藏开关没有真的发出去");
                Require(page.ViewModel.FilterCount == filterCountBefore + 2 && page.FilterPane.ViewModel.Rows.Count == rows.Count,
                    $"改了筛选之后徽标或面板行数不对（徽标 {filterCountBefore} → {page.ViewModel.FilterCount}，行 {page.FilterPane.ViewModel.Rows.Count}/{rows.Count}）");
                await SaveProbeScreenAsync($"library-{collection}-filter-screen.png");

                // 清空会整份重建，旧行对象不再代表屏上那一行 —— 所以读的是重建后的那一批。
                page.FilterPane.ViewModel.ClearCommand.Execute(null);
                await UntilAsync(() => !page.ViewModel.Busy);
                Require(page.ViewModel.Filters.IsBlank
                    && page.FilterPane.ViewModel.Rows.OfType<FilterSelectRow>().First(row => row.Label == "播放状态").SelectedIndex == 0
                    && !page.FilterPane.ViewModel.Rows.OfType<FilterSwitchRow>().First(row => row.Label == "收藏").IsOn,
                    "清空筛选之后控件没有回到全部");

                page.CloseFilterImmediately();
                await SettleAsync();
                Require(page.FilterOverlay.Visibility == Visibility.Collapsed, "筛选面板关不上");
                // 设置面板：网页端那颗齿轮里的四组东西。这里走的是用户点齿轮的同一条路 —— 打开面板、
                // 读面板上的控件、改一处、看请求与版面跟着变。网页端那颗 ⋯ 本身就是设置键，所以这一页
                // 只留一颗齿轮，不再有第二个「更多」。
                Require(page.GetType().GetField("LibraryMoreButton",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public) is null,
                    "工具栏上还留着与设置重复的「更多」按钮");
                var settingsButton = Get<Button>(page, "LibrarySettingsButton");
                Require(settingsButton.Visibility == Visibility.Visible, "媒体库页没有设置入口");
                var openSettings = FrameworkElementAutomationPeer.CreatePeerForElement(settingsButton)
                    ?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
                Require(openSettings is not null, "设置入口没有可调用的自动化入口");
                openSettings!.Invoke();
                await SettleAsync();
                Require(page.SettingsOverlay.Visibility == Visibility.Visible, "设置面板没有打开");
                await CheckLibraryPanelSizingAsync(page, page.SettingsPane, $"library-{collection}-settings");

                var pane = page.SettingsPane;
                var expectedFieldRows = collection == "tvshows" ? 14 : 22;
                Require(pane.ViewCombo.Items.Count == 7 && pane.SizeCombo.Items.Count == 8
                    && pane.FieldRows.Children.Count == expectedFieldRows,
                    $"设置面板的字段表不对（{pane.FieldRows.Children.Count} 行，期望 {expectedFieldRows}）");
                var fieldLabels = pane.FieldRows.Children.OfType<Grid>()
                    .Select(row => row.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? "").ToArray();
                Require(fieldLabels.Contains(collection == "mixed" ? "社区评分" : "IMDb 评分"),
                    $"设置面板的评分行不对：{string.Join(',', fieldLabels)}");
                Require(pane.SizeSection.Visibility == Visibility.Visible, "海报视图下没有图像大小这一行");
                // 分组到合集只有 Emby 的列表接口认；面板按服务器裁剪，Emby 下这一组照旧要在。
                Require(pane.GroupSection.Visibility == Visibility.Visible, "Emby 媒体库把「将项目分组到合集中」也收起来了");
                var before = page.ViewModel.Display;

                // 视图：换成列表，网格要变成一行一条，图像大小那一行同时收起（列表没有格子可缩放）。
                pane.SetView(LibraryView.List);
                await UntilAsync(() => page.ViewModel.View == LibraryView.List && !page.ViewModel.Busy);
                Require(Get<ItemsView>(page, "CardWall").Layout is StackLayout, "选了列表视图，网格没有换成一行一条");
                Require(pane.SizeSection.Visibility == Visibility.Collapsed, "列表视图还留着图像大小那一行");

                // 视图：换成表格，行模板换成表格，列头按勾上的字段生成。
                pane.SetView(LibraryView.Table);
                await UntilAsync(() => page.ViewModel.View == LibraryView.Table && !page.ViewModel.Busy);
                Require(page.TableHeader.Visibility == Visibility.Visible
                    && page.TableHeader.Children.Count == page.ViewModel.Fields.Count, "表格视图没有按字段生成列头");
                Require(page.ViewModel.Cards.Count > 0 && page.ViewModel.Cards[0].Cells.Count == page.ViewModel.Fields.Count,
                    "表格视图的行没有按字段分格");
                // 列头排序：可点列是一颗按钮（对齐 Emby datagrid.js column.sortBy）。点「标题」两次：
                // 第一次切到 Name/Ascending，第二次同列翻转成 Descending，请求跟着走。
                var titleHeader = page.TableHeader.Children.OfType<Button>()
                    .FirstOrDefault(button => AutomationProperties.GetName(button)?.Contains("标题", StringComparison.Ordinal) == true);
                Require(titleHeader is not null, "表格列头没有可点排序的标题按钮");
                var clickTitle = FrameworkElementAutomationPeer.CreatePeerForElement(titleHeader!)
                    ?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
                Require(clickTitle is not null, "表格列头按钮没有可调用的自动化入口");
                clickTitle!.Invoke();
                await UntilAsync(() => page.ViewModel.SortKey == EmbySortBy.Name && !page.ViewModel.SortDescending && !page.ViewModel.Busy);
                Require(fixture.Transport.Requests.Last(value => value.Contains("ParentId", StringComparison.Ordinal))
                    .Contains("SortBy=SortName", StringComparison.Ordinal), "点标题列头没有按标题排序");
                clickTitle.Invoke();
                await UntilAsync(() => page.ViewModel.SortKey == EmbySortBy.Name && page.ViewModel.SortDescending && !page.ViewModel.Busy);
                Require(fixture.Transport.Requests.Last(value => value.Contains("ParentId", StringComparison.Ordinal))
                    .Contains("SortOrder=Descending", StringComparison.Ordinal), "再点标题列头没有翻转方向");

                // 图像大小：回到海报，换到超大档，格子宽度要按档位变，而且卡片是按新宽度重造的。
                pane.SetView(LibraryView.Poster);
                await UntilAsync(() => page.ViewModel.View == LibraryView.Poster && !page.ViewModel.Busy);
                var defaultWidth = page.ViewModel.CellWidth;
                pane.SetCardSize(LibraryCardSize.ExtraLarge);
                await UntilAsync(() => page.ViewModel.CardSize == LibraryCardSize.ExtraLarge && !page.ViewModel.Busy);
                Require(page.ViewModel.CellWidth > defaultWidth
                    && Math.Abs(page.ViewModel.CardWidth - page.ViewModel.CellWidth) < 0.01,
                    $"图像大小换了档，格子宽度没跟着走（{defaultWidth:0} → {page.ViewModel.CellWidth:0}，"
                    + $"卡片 {page.ViewModel.CardWidth}，档位 {page.ViewModel.CardSize}，视图 {page.ViewModel.View}，"
                    + $"面板 {pane.Current.CardSize}）");

                // 显示字段：勾上「导演」，请求里要出现 People，卡片那一行要真的多出导演名。
                pane.SetField(LibraryField.Director, true);
                await UntilAsync(() => page.ViewModel.Fields.Contains(LibraryField.Director) && !page.ViewModel.Busy);
                Require(fixture.Transport.Requests.Last(value => value.Contains("ParentId", StringComparison.Ordinal))
                    .Contains("People", StringComparison.Ordinal), "勾了导演，请求里没有要 People");
                Require(pane.Current.Fields.Contains(LibraryField.Director), "勾了导演，面板上没有记下这一项");

                // 分组到合集：关掉它，请求里要明确发 false（网页端每次都发这一键）。
                pane.SetGroupIntoCollections(false);
                await UntilAsync(() => !page.ViewModel.GroupIntoCollections && !page.ViewModel.Busy);
                Require(fixture.Transport.Requests.Last(value => value.Contains("ParentId", StringComparison.Ordinal))
                    .Contains("GroupItemsIntoCollections=false", StringComparison.Ordinal), "关掉分组，请求里没有发 false");

                await SaveProbeScreenAsync($"library-{collection}-settings-screen.png");
                // 原样还回去，并且是「记住」的那一种：面板每改一处都会写进这个库的记忆，只用
                // remember:false 还回去，下一套库打开时拿到的仍是探针上一趟留下的「超大」。
                page.ViewModel.ApplyDisplay(before, remember: true);
                await UntilAsync(() => !page.ViewModel.Busy);

                // 点面板外面那片空位也要能关 —— 用户点的是遮罩本身（铺满整层那颗按钮），不是 ✕。
                var closeByOutside = FrameworkElementAutomationPeer.CreatePeerForElement(page.SettingsScrim)
                    ?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
                Require(closeByOutside is not null, "面板外面那片空位没有可点的自动化入口");
                closeByOutside!.Invoke();
                // 用户这条路是带淡出的：先等整层收干净再读，别把 140ms 的动画当成关不上。
                await UntilAsync(() => page.SettingsOverlay.Visibility == Visibility.Collapsed);
                Require(page.SettingsOverlay.Visibility == Visibility.Collapsed, "点面板外面没有关掉设置");
                Require(page.ViewModel.View == before.View && page.ViewModel.CardSize == before.CardSize
                    && page.ViewModel.Fields.SequenceEqual(before.Fields), "设置面板没有把原来的那一套还回去");

                // 表格视图的横向滚动需要比列总宽更窄的真实视口。前一段弹窗走查会停在1600宽，
                // ResizeClient 的请求返回不等于原生窗口和 XAML 已完成尺寸交接；先核本次900宽已生效，
                // 再切表格，不能把1560宽视口里的合法不溢出误报为不能横向滚动。
                ResizeProbeClient(900, 700);
                await UntilAsync(() => _window is not null && _root.XamlRoot is not null
                    && Math.Abs(_window.ClientSize.Width / _root.XamlRoot.RasterizationScale - 900) < 1
                    && Math.Abs(page.ActualWidth - 900) < 1);
                await LayoutAsync(page);
                // 画布按列宽变宽，列头与每行共用画布，多出部分由外层滚动器滚；原滚动断言不变。
                page.ViewModel.ApplyDisplay(new LibraryDisplay
                {
                    View = LibraryView.Table,
                    CardSize = page.ViewModel.CardSize,
                    GroupIntoCollections = page.ViewModel.GroupIntoCollections,
                    Fields =
                    [
                        LibraryField.Title, LibraryField.Genres, LibraryField.Overview,
                        LibraryField.Director, LibraryField.Tagline, LibraryField.Studios
                    ]
                });
                await UntilAsync(() => page.ViewModel.View == LibraryView.Table && !page.ViewModel.Busy);
                await LayoutAsync(page);
                var rowWidth = page.ViewModel.Cards[0].Cells.Sum(cell => cell.Width) + 24;
                Require(page.TableScroll.HorizontalScrollMode == ScrollMode.Enabled, "表格视图没有打开横向滚动");
                Require(page.TableCanvas.ActualWidth >= rowWidth - 2,
                    $"表格画布没有按列宽变宽（画布 {page.TableCanvas.ActualWidth:0}，各列之和 {rowWidth:0}）");
                Require(page.TableCanvas.ActualWidth > page.TableScroll.ActualWidth + 1,
                    $"表格画布没有比可见区域宽（画布 {page.TableCanvas.ActualWidth:0}，可见 {page.TableScroll.ActualWidth:0}）");
                await SaveProbeScreenAsync($"library-{collection}-table-wide-screen.png");
                page.TableScroll.ChangeView(160, null, null, disableAnimation: true);
                await SettleAsync();
                await LayoutAsync(page);
                Require(page.TableScroll.HorizontalOffset > 1,
                    $"表格没有真的横向滚起来（偏移 {page.TableScroll.HorizontalOffset:0}）");

                // 2026-12-21 沉浸模式退役：横向滚动的表格视口在唯一的商店版式下恒留左右 35 DIP。
                ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
                await LayoutAsync(page);
                var tableOrigin = page.TableScroll.TransformToVisual(page).TransformPoint(new(0, 0)).X;
                var tableRight = page.ActualWidth - tableOrigin - page.TableScroll.ActualWidth;
                Require(Math.Abs(tableOrigin - 35) <= 1 && Math.Abs(tableRight - 35) <= 1,
                    $"横向滚动的表格视口应该保持左右 35 DIP（实测 {tableOrigin:0.#}/{tableRight:0.#}）");
                page.TableScroll.ChangeView(page.TableScroll.ScrollableWidth, null, null, disableAnimation: true);
                await UntilAsync(() => page.TableScroll.HorizontalOffset >= page.TableScroll.ScrollableWidth - 1);

                // 换成海报（回到打开面板之前那一套），画布要交回页面宽度、横向滚动关掉 —— 卡片墙的格子
                // 按页面宽算，画布留着表格那一轮的宽度，格子就会按那个宽度铺。
                page.ViewModel.ApplyDisplay(before, remember: true);
                await UntilAsync(() => page.ViewModel.View == before.View && !page.ViewModel.Busy);
                await LayoutAsync(page);
                Require(page.TableScroll.HorizontalScrollMode == ScrollMode.Disabled
                    && double.IsNaN(page.TableCanvas.Width), "离开表格视图后画布还留着横向滚动那一套");
                Require(page.TableScroll.Margin.Right == 0, "离开表格视图后滚动视口还留着表格的右边距");

                // 文件夹页勾了「文件名」与「媒体容器」：前者从 Path 取、后者要 MediaSources，请求里就得真的
                // 带上它；别的页不该跟着多出这两段（那些页没有这两个开关，漏过去就是关不掉的字）。
                await SelectAsync(LibrarySection.Folders);
                var folders = page.ViewModel.Display;
                var folderRequests = fixture.Transport.Requests.Count;
                page.ViewModel.ApplyDisplay(new LibraryDisplay
                {
                    View = folders.View,
                    CardSize = folders.CardSize,
                    GroupIntoCollections = folders.GroupIntoCollections,
                    Fields = [.. folders.Fields, LibraryField.Filename, LibraryField.Container]
                });
                await UntilAsync(() => page.ViewModel.Fields.Contains(LibraryField.Filename) && !page.ViewModel.Busy);
                await SettleAsync();
                // 这一页每次重载都会先问一次总数（Limit=0，不带 Fields），所以看的是「这一轮有没有一条
                // 带了 MediaSources 的」，而不是最后一条。
                Require(fixture.Transport.Requests.Skip(folderRequests)
                    .Any(value => value.Contains("MediaSources", StringComparison.Ordinal)),
                    "勾了媒体容器，请求里没有要 MediaSources");

                var itemRequests = fixture.Transport.Requests.Count;
                await SelectAsync(LibrarySection.Items);
                await SettleAsync();
                Require(!page.ViewModel.Fields.Contains(LibraryField.Filename), "文件夹页的文件名漏到了节目页");
                Require(!fixture.Transport.Requests.Skip(itemRequests)
                    .Any(value => value.Contains("MediaSources", StringComparison.Ordinal)),
                    "节目页还在替文件夹页要 MediaSources");

                await SelectAsync(LibrarySection.Folders);
                page.ViewModel.ApplyDisplay(folders, remember: true);
                await UntilAsync(() => !page.ViewModel.Busy);
                if (collection == "tvshows")
                {
                    // 卡片视图与表格视图的可用字段分别核对。
                    await SelectAsync(LibrarySection.Episodes);
                    var gear = Get<Button>(page, "LibrarySettingsButton");
                    ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(gear)!
                        .GetPattern(PatternInterface.Invoke)!).Invoke();
                    await SettleAsync();
                    Require(page.SettingsPane.FieldRows.Children.Count == 21,
                        $"集页的字段表不是二十一项（{page.SettingsPane.FieldRows.Children.Count}）");
                    Require(page.ViewModel.View == LibraryView.Poster && !page.ViewModel.GroupIntoCollections
                        && page.ViewModel.Fields.SequenceEqual(new[] { LibraryField.Title }), "集页默认显示设置不匹配参考图");
                    Require(page.ViewModel.SortKey == LibrarySortCatalog.EpisodeOrder && page.ViewModel.SortLabel == "剧集", "集页默认排序不对");
                    Require(page.ViewModel.Cards[0].Title == "离线剧集" && page.ViewModel.Cards[0].Subtitle == "S01E07 - 敏北", "集页两行标题不对");
                    page.SettingsPane.SetField(LibraryField.Title, false);
                    await UntilAsync(() => !page.ViewModel.Busy);
                    Require(page.ViewModel.Cards[0].Title.Length == 0 && page.ViewModel.Cards[0].Subtitle.Length == 0,
                        "集页关闭标题后仍显示旧文案");
                    page.SettingsPane.SetField(LibraryField.Title, true);
                    await UntilAsync(() => !page.ViewModel.Busy);
                    page.SettingsPane.SetView(LibraryView.Table);
                    await UntilAsync(() => !page.ViewModel.Busy);
                    Require(page.SettingsPane.FieldRows.Children.Count == 23, "集页表格没有剧名和集号两列");
                    page.SettingsPane.SetView(LibraryView.Poster);
                    await UntilAsync(() => !page.ViewModel.Busy);
                    foreach (var width in new[] { 1100, 760, 360 })
                    {
                        await LayoutAtClientSizeAsync(page, width, 800);
                        await SaveProbeScreenAsync($"library-tvshows-episodes-settings-{width}-screen.png");
                    }
                    page.CloseSettingsImmediately();
                    foreach (var width in new[] { 1100, 760, 360 })
                    {
                        await LayoutAtClientSizeAsync(page, width, 800);
                        await SaveProbeScreenAsync($"library-tvshows-episodes-{width}-screen.png");
                    }

                    // 2026-10-18「封面随窗口大小变化，互相之间不要留太大的空隙」。同为三列时，扩窗
                    // 180 DIP 要让封面变大；到 1280 时 FitWall 增到四列，每张封面会重新缩窄并填满格子。
                    var at920 = await MeasureEpisodeGridAsync(page, 920, 3);
                    var at1100 = await MeasureEpisodeGridAsync(page, 1100, 3);
                    Require(at1100.Model > at920.Model + 20 && at1100.Card > at920.Card + 20,
                        $"三列时窗口从 920 宽到 1100 宽，封面只从 {at920.Card:0} 变成 {at1100.Card:0}（模型 {at1100.Model}）");
                    var at1280 = await MeasureEpisodeGridAsync(page, 1280, 4);
                    Require(at1280.Model < at1100.Model - 20 && at1280.Card < at1100.Card - 20,
                        $"三列换到四列后封面没有缩窄（{at1100.Card:0} → {at1280.Card:0}）");
                    await LayoutAtClientSizeAsync(page, 1100, 800);

                    page.ShowFilterPanel();
                    await LayoutAsync(page);
                    // 4.10.3.0 Episode 字段表同 Movie：家长评分 / 标签放开，视频行整组十一行（审计 1.20 / D3）。
                    Require(string.Join(',', page.FilterPane.RowLabels) ==
                        "播放状态,收藏,重制,类型,家长评分,工作室,标签,年份,媒体容器,视频编解码器,视频类型,分辨率,3D,音频编解码器,音频布局,音频语言,字幕,字幕编解码器,字幕语言,预告片,附加篇,主题曲,主题视频,已锁定,概要,IMDb Id,Tvdb Id,MovieDb Id", "集页筛选行不对");
                    await LayoutAtClientSizeAsync(page, 760, 900);
                    await SaveProbeScreenAsync("library-tvshows-episodes-filter-screen.png");
                    var filterScroll = Get<ScrollViewer>(page.FilterPane, "FilterScroll");
                    filterScroll.ChangeView(null, double.MaxValue, null, disableAnimation: true);
                    await LayoutAsync(page);
                    Require(filterScroll.VerticalOffset > 0, "集页筛选面板没有滚动到下半部");
                    await SaveProbeScreenAsync("library-tvshows-episodes-filter-bottom-screen.png");
                    page.CloseFilterImmediately();
                    page.ShowSortMenu();
                    await LayoutAsync(page);
                    await UntilAsync(() => OpenMenuPopups().Length > 0);
                    await LayoutAsync(page);
                    RequireMenuChrome("Emby 排序浮层");
                    await SaveProbeScreenAsync("library-tvshows-episodes-sort-screen.png", OpenMenuPopup());
                    Get<Flyout>(page, "SortMenu").Hide();
                    await SelectAsync(LibrarySection.Folders);
                    Require(page.ViewModel.SortLabel == "文件名" && page.ViewModel.Cards[0].FolderFrame, "文件夹默认排序或外框不对");
                    ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(gear)!
                        .GetPattern(PatternInterface.Invoke)!).Invoke();
                    await LayoutAsync(page);
                    Require(page.SettingsPane.FieldRows.Children.Count == 22, "文件夹设置字段不对");
                    await SaveProbeScreenAsync("library-tvshows-folders-settings-screen.png");
                    page.CloseSettingsImmediately();
                    foreach (var width in new[] { 1100, 760, 360 })
                    {
                        await LayoutAtClientSizeAsync(page, width, 800);
                        await SaveProbeScreenAsync($"library-tvshows-folders-{width}-screen.png");
                    }
                    await LayoutAtClientSizeAsync(page, 760, 900);
                    page.ShowSortMenu();
                    await LayoutAsync(page);
                    await SaveProbeScreenAsync("library-tvshows-folders-sort-screen.png", OpenMenuPopup());
                    Get<Flyout>(page, "SortMenu").Hide();
                    page.CloseSettingsImmediately();
                    await SettleAsync();
                    await SelectAsync(LibrarySection.Items);
                }
            }
            Require(fixture.Transport.Requests.All(value => value.StartsWith("GET ", StringComparison.Ordinal)), "媒体库浏览产生写请求");
            var pending = Pending<HttpResponseMessage>();
            fixture.Transport.Reply = (request, _) => Query(request, "IncludeItemTypes") == "Episode"
                ? pending.Task : Task.FromResult(FakeTransport.Standard(request));
            var old = page!.ViewModel.ChooseSectionAsync(LibrarySection.Episodes);
            Require(page.ViewModel.Cards.Count == 0, "切换分类仍显示上一类的旧列表");
            await page.ViewModel.ChooseSectionAsync(LibrarySection.Items);
            pending.SetResult(Json(new { Items = new[] { Episode("a") }, TotalRecordCount = 1 }));
            await old;
            Require(page.ViewModel.Section == LibrarySection.Items && page.ViewModel.Cards.All(card => card.Item.Type != EmbyItemType.Episode), "迟到的单集查询覆盖了节目列表");
            fixture.Transport.Reply = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            await page.ViewModel.ChooseSectionAsync(LibrarySection.Episodes);
            Require(page.ViewModel.Cards.Count == 0 && page.ViewModel.TotalLabel == "加载失败", "分类载入失败仍冒充旧列表或加载中");

            // 失败之后不走「退出去再进来」：提示条上那颗「重试」重发同一条查询（2026-11-01 审查 F4）。
            var retry = Get<Button>(page, "LibraryRetryButton");
            Require(retry.Visibility == Visibility.Visible, "载入失败没有显示「重试」");
            await LayoutAsync(page);
            await SaveProbeScreenAsync("library-load-failure-retry-screen.png");
            fixture.Transport.Reply = (request, _) => Task.FromResult(FakeTransport.Standard(request));
            var invokeRetry = FrameworkElementAutomationPeer.CreatePeerForElement(retry)
                ?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
            Require(invokeRetry is not null, "重试按钮没有可调用的自动化入口");
            invokeRetry!.Invoke();
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
            Require(page.ViewModel.Cards.Count > 0 && page.ViewModel.TotalLabel != "加载失败", "点了重试没有重新载入");
            Require(retry.Visibility == Visibility.Collapsed, "重试成功后「重试」还留在提示条上");
            await LayoutAsync(page);
            await SaveProbeScreenAsync("library-load-failure-retried-screen.png");

            // 文件夹下钻页（2026-11-01 用户令「统一界面」）：网页端 list.html 的头部与工具条。
            // 三种库从「文件夹」点进去都是这一页 —— 父类型 Folder、没有 CollectionType —— 所以单独开一页核对。
            // 文件夹里放一部剧：它自己不可播，播放全部必须按网页端递归取它下面的条目。
            fixture.Transport.Reply = WithImages(_ => poster, (request, _) =>
            {
                if (Query(request, "ParentId") != "folder-drill") return null;
                var recursive = Query(request, "Recursive") == "true";
                var item = recursive
                    ? new EmbyItem { Id = "folder-drill-movie", Name = "文件夹里的电影", Type = EmbyItemType.Movie }
                    : new EmbyItem { Id = "folder-drill-series", Name = "文件夹里的剧集", Type = EmbyItemType.Series, ProductionYear = 2020 };
                item.ImageTags["Primary"] = recursive ? "fixture-movie" : "fixture";
                return Json(new { Items = new[] { item }, TotalRecordCount = 1 });
            });
            page?.Release();
            page = NavigateLibrary(frame, fixture.LibraryFolder("离线文件夹", "folder-drill"));
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
            Require(page.ViewModel.IsFolderDrillDown, "父类型 Folder 的页面没有按文件夹下钻页处理");
            Require(Get<TextBlock>(page, "LibraryTitle").Visibility == Visibility.Collapsed,
                "文件夹下钻页仍显示页内大标题；网页端标题在顶栏里，页内不再重复");
            Require(Get<TextBlock>(page, "LibraryItemCount").Text == "共 1 项", "文件夹下钻页总数未更新");
            Require(page.ViewModel.SortKey == LibrarySortCatalog.Filename && page.ViewModel.SortLabel == "文件名"
                && !page.ViewModel.SortDescending,
                $"文件夹下钻页默认排序不是文件名升序（{page.ViewModel.SortLabel}）");
            Require(string.Join(',', page.ViewModel.SortEntries().Select(entry => entry.Option.Label)) == FolderSortLabels,
                "文件夹下钻页排序菜单与文件夹分区不同");
            await LayoutAsync(page);
            var folderToolbar = Get<Grid>(page, "ToolbarSurface");
            var folderToolbarBox = folderToolbar.TransformToVisual(page)
                .TransformBounds(new(0, 0, folderToolbar.ActualWidth, folderToolbar.ActualHeight));
            Require(Math.Abs(folderToolbarBox.Left + folderToolbarBox.Width / 2 - page.ActualWidth / 2) <= 2,
                "文件夹下钻页工具栏没有居中");
            Require(Get<Button>(page, "FilterButton").Visibility == Visibility.Visible,
                "文件夹下钻页没有筛选键（网页端 list.html 的 btnFilter）");
            Require(Get<Button>(page, "LibrarySettingsButton").Visibility == Visibility.Visible,
                "文件夹下钻页没有视图设置键（网页端 list.html 的 btnViewSettings）");
            Require(Get<Button>(page, "PlayAllButton").Visibility == Visibility.Visible
                && Get<Button>(page, "PlayRandomButton").Visibility == Visibility.Visible,
                "文件夹下钻页没有按网页端保留播放/随机播放");
            var folderSettings = FrameworkElementAutomationPeer.CreatePeerForElement(Get<Button>(page, "LibrarySettingsButton"))
                ?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
            Require(folderSettings is not null, "文件夹下钻页设置入口没有可调用的自动化入口");
            folderSettings!.Invoke();
            await SettleAsync();
            Require(Get<Grid>(page, "SettingsOverlay").Visibility == Visibility.Visible, "文件夹下钻页设置面板没有打开");
            page.CloseSettingsImmediately();
            await SettleAsync();
            fixture.Actions.CapturePlay = (_, _) => { };
            var playsBefore = fixture.Actions.Plays;
            var requestsBefore = fixture.Transport.Requests.Count;
            var folderPlay = FrameworkElementAutomationPeer.CreatePeerForElement(Get<Button>(page, "PlayAllButton"))
                ?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
            Require(folderPlay is not null, "文件夹下钻页播放键没有可调用的自动化入口");
            folderPlay!.Invoke();
            await UntilAsync(() => fixture.Actions.Plays == playsBefore + 1);
            Require(fixture.Transport.Requests.Skip(requestsBefore).Any(value =>
                Uri.UnescapeDataString(value).Contains("Recursive=true", StringComparison.Ordinal)
                && Uri.UnescapeDataString(value).Contains("IncludeItemTypes=Movie,Episode,Video", StringComparison.Ordinal)),
                "文件夹下钻页播放全部没有递归取条目");
            await LayoutAtClientSizeAsync(page, 1100, 800);
            await SaveProbeScreenAsync("library-folder-drilldown-1100-screen.png");
            await LayoutAtClientSizeAsync(page, 760, 900);
            await SaveProbeScreenAsync("library-folder-drilldown-760-screen.png");
        }
        finally
        {
            page?.Release();
            _root.Children.Remove(frame);
            ThemeHost.Apply(oldTheme);
            ResizeInspect(1420, 980);
        }
    }

    private async Task<(double Card, int Model)> MeasureEpisodeGridAsync(LibraryPage page, int width, int columns)
    {
        var root = Get<Grid>(page, "PageRoot");
        var wall = Get<ItemsView>(page, "CardWall");
        var layout = (UniformGridLayout)wall.Layout;
        var model = page.ViewModel;
        var target = LibraryCardMetrics.Width(LibraryView.Poster, LibraryCardSize.Default, LibrarySection.Episodes);
        var previousColumns = model.GridColumns;
        (double Card, int Model) sample = default;
        ResizeProbeClient(width, 800);
        // 夹具只有一张卡，列数读实际布局的绑定值。等窗口、模型与已实现的容器都到达这档尺寸再取样。
        try
        {
            await UntilAsync(() =>
            {
                page.UpdateLayout();
                var live = page.GridPaint();
                var fit = LibraryCardMetrics.FitWall(live.Viewport - wall.Padding.Right, target,
                    LibraryCardMetrics.ColumnSpacing, previousColumns);
                sample = (live.Card, model.CardWidth);
                return Math.Abs(page.ActualWidth - width) <= 1 && Math.Abs(live.Viewport + root.Margin.Left - width) <= 1
                    && fit.Columns == columns
                    && model.GridColumns == columns && layout.MaximumRowsOrColumns == columns
                    && model.CardWidth == fit.Cell && model.CellWidth == fit.Cell && layout.MinItemWidth == fit.Cell
                    && live.Cell > 0 && Math.Abs(live.Cell - fit.Cell) <= 1 && Math.Abs(live.Card - live.Cell) <= 1;
            });
        }
        catch (TimeoutException error)
        {
            var live = page.GridPaint();
            throw new InvalidOperationException($"集页 {width} 宽时未排成 {columns} 列并填满格子（页 {page.ActualWidth:0}、"
                + $"视口 {live.Viewport:0}、墙 {live.Wall:0}、右留白 {wall.Padding.Right:0}、卡片 {live.Card:0}、格子 {live.Cell:0}、"
                + $"模型 {model.GridColumns} 列 × {model.CellWidth:0}、版面 {layout.MaximumRowsOrColumns} 列 × {layout.MinItemWidth:0}）", error);
        }
        File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "episode-grid.txt"),
            $"{width} DIP: {columns} 列，模型 {sample.Model}，实卡 {sample.Card:0.##}，格宽 {page.GridPaint().Cell:0.##}\n");
        return sample;
    }

    private async Task LibraryDelayedScrollAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        const int total = 180;
        var starts = new List<int>();
        var allowAppend = Pending<bool>();
        fixture.Transport.Reply = async (request, token) =>
        {
            if (Query(request, "ParentId") != "delayed-page" || !request.RequestUri!.AbsolutePath.EndsWith("/Items", StringComparison.Ordinal))
                return FakeTransport.Standard(request);
            var start = int.Parse(Query(request, "StartIndex") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
            var limit = int.Parse(Query(request, "Limit") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
            if (limit > 0) starts.Add(start);
            if (start > 0) await allowAppend.Task.WaitAsync(token);
            return Json(new ItemsResult
            {
                TotalRecordCount = total,
                Items = Enumerable.Range(start, Math.Clamp(total - start, 0, limit)).Select(index => new EmbyItem
                {
                    Id = $"delayed-{index}",
                    Name = $"匿名影片 {index + 1}",
                    Type = EmbyItemType.Movie
                }).ToList()
            });
        };
        var frame = new Frame();
        ResizeProbeClient(760, 740);
        try
        {
            var request = fixture.LibraryRoot("延迟加载分页", "delayed-page", "movies", fixture.Session.Capture());
            Require(frame.Navigate(typeof(LibraryPage), request), "匿名分页库导航失败");
            var page = (LibraryPage)frame.Content;
            var wall = Get<ItemsView>(page, "CardWall");
            // 模拟先看其它分区，随后才显示网格。只收起外层，避免改写卡片墙本身的绑定。
            var canvas = page.TableCanvas;
            canvas.Visibility = Visibility.Collapsed;
            _root.Children.Add(frame);
            await UntilAsync(() => page.IsLoaded && page.IsReady && !page.ViewModel.Busy);
            Require(wall.ScrollView is null, "初始收起状态已创建滚动器，未覆盖迟到模板");
            var first = page.ViewModel.Cards.Count;
            Require(first is > 0 and < total && starts.SequenceEqual([0]), "应只读到首批卡片");
            canvas.Visibility = Visibility.Visible;
            await LayoutAsync(wall);
            await UntilAsync(() => wall.ScrollView is { ScrollableHeight: > 0 });
            var scroll = wall.ScrollView!;
            Require(ReferenceEquals(scroll, Get<ScrollView?>(page, "_scroll")), "卡片墙显示后未接入分页滚动器");
            await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
            await UntilAsync(() => starts.Count > 1);
            Require(starts.SequenceEqual([0, first]) && page.ViewModel.Busy, "同一批数据返回前重复请求或起点错误");
            allowAppend.SetResult(true);
            await UntilAsync(() => !page.ViewModel.Busy && page.ViewModel.Cards.Count > first);
            await LayoutAsync(page);
            Require(starts.Count(start => start == first) == 1 && page.ViewModel.Cards.Select((card, index) => card.Item.Id == $"delayed-{index}").All(match => match),
                $"下一批未连续追加，实际起点 {string.Join(',', starts)}");
            await SaveSettledFrameAsync(page, "library-delayed-scroll-render.png");
        }
        finally
        {
            allowAppend.TrySetCanceled();
            if (frame.Content is LibraryPage page) page.Release();
            _root.Children.Remove(frame);
            ResizeInspect(1420, 980);
        }
    }

    private async Task LibraryAlphaJumpAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var poster = await FixtureImageAsync();
        var frame = AddProbeFrame();
        LibraryPage? page = null;
        try
        {
            // 字母条写什么（2026-12-10 用户令「emby库的侧边筛选栏要和网页端一致」）：网页端那一列不是
            // A–Z，是服务器答的首字。假服务器照 `/Items/Prefixes` 的答复形状回十个中文首字，四格一组，
            // 页面要照这十个字画，而不是二十六格字母。
            var alphaPrefixes = new[] { "阿", "奥", "八", "痴", "非", "好", "红", "极", "记", "精" };
            var failNextRed = true;
            var alphaItems = alphaPrefixes
                .SelectMany(prefix => Enumerable.Range(0, 4).Select(index => new EmbyItem
                {
                    Id = $"alpha-{prefix}-{index}",
                    Name = prefix + "作品" + index,
                    SortName = prefix + "作品" + index,
                    Type = EmbyItemType.Movie,
                    ImageTags = new() { ["Primary"] = "fixture" }
                }))
                .ToList();
            var requests = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
            fixture.Transport.Reply = WithImages(path =>
            {
                var parts = Uri.UnescapeDataString(path).Split('/');
                if (parts is [.., "Items", var id, "Images", "Primary"])
                    requests.AddOrUpdate(id, 1, (_, count) => count + 1);
                return poster;
            }, (request, path) =>
            {
                if (path.EndsWith("/Items/Prefixes", StringComparison.Ordinal))
                    return Json(alphaPrefixes.Select(prefix => new { Name = prefix, Id = prefix }).ToArray());
                if (Query(request, "ParentId") != "library-alpha") return null;
                // Emby 网页端点一格是跳转（modules/tabbedview/listcontroller.js 的 trySelectValue）：
                // 先问「从这里往后还有多少条」—— NameStartsWithOrGreater + Limit=0，再算落点。假服务器
                // 必须照这个口径答，否则跳转永远落在 0。这里把 alphaPrefixes 的顺序当成服务器的排序口径
                // （真实 Emby 的前缀列与条目列表就用同一套排序）。
                var from = Query(request, "NameStartsWithOrGreater");
                // 第二次点击只漏掉范围计数的总数，覆盖成功后再失败的页面状态。
                if (from == "红" && failNextRed)
                {
                    failNextRed = false;
                    return Json(new { Items = Array.Empty<EmbyItem>() });
                }
                var fromIndex = from is null ? 0 : Array.IndexOf(alphaPrefixes, from);
                var total = from is null ? alphaItems.Count : (alphaPrefixes.Length - fromIndex) * 4;
                var start = int.Parse(Query(request, "StartIndex") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
                var limit = int.Parse(Query(request, "Limit") ?? "40", System.Globalization.CultureInfo.InvariantCulture);
                return Json(new
                {
                    Items = limit > 0 ? alphaItems.Skip(start).Take(limit).ToArray() : Array.Empty<EmbyItem>(),
                    TotalRecordCount = total
                });
            });
            page = NavigateLibrary(frame, fixture.LibraryRoot("离线中文库", "library-alpha", "movies"));
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
            var alphaViewModel = page.ViewModel;
            var nameEntry = alphaViewModel.SortEntries().Single(entry => entry.Option.Value == EmbySortBy.Name);
            alphaViewModel.ChooseSort(nameEntry.Option);
            await UntilAsync(() => !alphaViewModel.Busy);
            await LayoutAtClientSizeAsync(page, 1100, 1000);
            Require(page.AlphaShown, "中文库按名称排序、四十项，字母条却没有出现");
            var alphaBar = Get<AlphaBar>(page, "Alpha");
            await UntilAsync(() => alphaBar.LettersHeld.Count == alphaPrefixes.Length);
            var held = string.Join(',', alphaBar.LettersHeld);
            Require(held == string.Join(',', alphaPrefixes),
                $"字母条没有照服务器给的首字画（实际 {held}）");
            Require(alphaViewModel.AlphaLetters.Count == alphaPrefixes.Length,
                "视图模型没有把首字交给页面（仍是 A–Z）");
            var wall = Get<ItemsView>(page, "CardWall");
            var repeater = Descendants(wall).OfType<ItemsRepeater>().First();
            var scroll = Get<ScrollView>(page, "_scroll");
            var readings = new List<object>();
            var unresolved = new List<string>();

            // 仅旁观当前已实现的容器。记录截图当刻的状态，发现空图才复查，区分在途和持续灰格。
            async Task CheckPostersAsync(string stage)
            {
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    var missing = new List<string>();
                    var visible = 0;
                    for (var index = 0; index < alphaViewModel.Cards.Count; index++)
                    {
                        if (repeater.TryGetElement(index) is not ItemContainer container
                            || repeater.GetElementIndex(container) != index) continue;
                        var tile = Descendants(container).OfType<PosterCard>().SingleOrDefault();
                        if (tile is null) continue;
                        var box = Bounds(tile.ConnectedPosterSurface, scroll);
                        if (box.Bottom <= 0 || box.Top >= scroll.ViewportHeight || box.Right <= 0 || box.Left >= scroll.ViewportWidth) continue;
                        visible++;
                        var card = alphaViewModel.Cards[index];
                        var id = card.Item.Id;
                        var image = tile.ConnectedPoster;
                        var sameCard = ReferenceEquals(card, tile.Card);
                        var sameImage = card.Poster is { PixelWidth: > 0 } && ReferenceEquals(card.Poster, image.Source);
                        if (!sameCard || !sameImage || image.Opacity <= 0) missing.Add(id);
                        readings.Add(new
                        {
                            stage,
                            attempt,
                            index,
                            id,
                            requests = requests.GetValueOrDefault(id),
                            tile = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(tile),
                            tile.IsLoaded,
                            attached = tile.XamlRoot is not null,
                            sameCard,
                            held = Call(card, "HeldBy", tile),
                            wanted = Get<bool>(card, "_wanted"),
                            resize = Get<bool>(card, "_resizeWanted"),
                            deferred = Get<bool>(card, "_deferImageRefresh"),
                            card.ImagePending,
                            missing = Get<bool>(card, "_missing"),
                            failed = Get<DateTime>(card, "_failedAt") != default,
                            modelWidth = card.Poster?.PixelWidth,
                            sameImage,
                            image.Opacity,
                            tile.PosterArrivalRunning
                        });
                    }
                    await WritePerformanceEvidenceAsync("library-alpha-posters.json", readings);
                    Require(visible > 0, $"{stage} 首字栏没有可核对的可见海报");
                    if (missing.Count == 0) return;
                    if (attempt == 0) await Task.Delay(500);
                    else unresolved.Add($"{stage} {string.Join(',', missing)}");
                }
            }

            await SaveProbeScreenAsync("library-alpha-prefixes-1100-screen.png");
            await CheckPostersAsync("1100");
            await LayoutAtClientSizeAsync(page, 760, 900);
            alphaBar.UpdateLayout();
            Require(alphaBar.LettersHeld.Count == alphaPrefixes.Length, "窄窗下字母条的字表变了");
            await SaveProbeScreenAsync("library-alpha-prefixes-760-screen.png");
            await CheckPostersAsync("760");

            // 2026-12-11：Emby 网页端点一格是**跳转**，不是筛选（listcontroller.js 的 trySelectValue：
            // NameStartsWithOrGreater 数行后 scrollToIndex）。点「八」应只发 OrGreater 的计数、整库仍是
            // 四十项，并真的滚到「八」那一组；如果哪天又把它改成 NameStartsWith 筛选，这里会红。
            Button Letter(string letter) => Descendants(alphaBar).OfType<Button>().Single(button => Equals(button.Content, letter));
            void ClickLetter(string letter) => ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(Letter(letter))
                .GetPattern(PatternInterface.Invoke)).Invoke();

            var button = Letter("八");
            // WinUI 拒绝直接聚焦 IsTabStop=false 的按钮。先从栏外调用「八」，再从该停靠点进入；
            // 调用「阿」回到第一行，保留焦点，随后再测从头跳到「八」的完整请求和回弹。
            var sort = Get<Button>(page, "SortButton");
            Require(sort.Focus(FocusState.Keyboard), "首字栏外排序按钮无法聚焦");
            ClickLetter("八");
            await UntilAsync(() => alphaBar.CurrentLetter == "八" && button.IsTabStop);
            Require(button.Focus(FocusState.Keyboard), "选中首字成为停靠点后仍不能通过键盘聚焦");
            ClickLetter("阿");
            await UntilAsync(() => alphaBar.CurrentLetter == "阿" && scroll.VerticalOffset < 1 && !alphaViewModel.Busy);
            await LayoutAsync(page);
            var beforeClick = fixture.Transport.Requests.Count;
            var beforeBounds = Bounds(button, _root);
            var beforeFocus = FocusManager.GetFocusedElement(button.XamlRoot);
            var label = Descendants(button).OfType<TextBlock>().First();
            ClickLetter("八");
            if (HomeMotion.AnimationsEnabled)
            {
                await SampleLibraryMotionAsync("首字定位", label, () => label.RenderTransform
                    is ScaleTransform scale ? scale.ScaleX - 1 : 0);
                var pulse = GlyphPulse.CurrentBoard(label) ?? throw new InvalidOperationException("首字反馈提前结束");
                pulse.Pause();
                try
                {
                    pulse.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(GlyphPulse.HalfMilliseconds));
                    await WaitForDiagnosticsFrameAsync();
                    var peak = ((ScaleTransform)label.RenderTransform).ScaleX;
                    var after = Bounds(button, _root);
                    var focused = ReferenceEquals(beforeFocus, FocusManager.GetFocusedElement(button.XamlRoot));
                    File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "library-motion.txt"),
                        $"首字峰值 {peak:F4}  热区 {beforeBounds} → {after}  焦点不变={focused}\n");
                    Require(Math.Abs(peak - GlyphPulse.Peak) < .002 && ReferenceEquals(beforeFocus, button) && focused
                        && after.Equals(beforeBounds) && button.IsTabStop && alphaBar.CurrentLetter == "八", "首字反馈改变了命中区、焦点或选中状态");
                    await SaveProbeScreenAsync("library-alpha-peak-screen.png");
                }
                finally { pulse.Resume(); }
                await UntilAsync(() => GlyphPulse.CurrentBoard(label) is null);
                Require(((ScaleTransform)label.RenderTransform).ScaleX == 1, "首字文字没有落定");
            }
            await UntilAsync(() => fixture.Transport.Requests.Skip(beforeClick).Any(value =>
                    Uri.UnescapeDataString(value).Contains("NameStartsWithOrGreater=八", StringComparison.Ordinal))
                && !alphaViewModel.Busy);
            await LayoutAsync(page);
            // 虚拟分页只装入可见窗口，整库数量取本次列表的总数。
            Require(alphaViewModel.AlphaPrefix is null && alphaViewModel.TotalCount == alphaItems.Count,
                $"Emby 点一格筛掉了别的条目（{alphaViewModel.AlphaPrefix}／{alphaViewModel.TotalCount}）");
            Require(alphaViewModel.Cards.Count > 8 && alphaViewModel.Cards[8].Item.Name.StartsWith('八'),
                "Emby 的跳转落点没有落在「八」那一组");
            Require(!fixture.Transport.Requests.Skip(beforeClick).Any(value =>
                {
                    var query = Uri.UnescapeDataString(value);
                    return query.Contains("?NameStartsWith=", StringComparison.Ordinal)
                        || query.Contains("&NameStartsWith=", StringComparison.Ordinal);
                }),
                "Emby 字母条发了精准筛选的 NameStartsWith；网页端那一格只做 OrGreater 跳转");
            Require(scroll.VerticalOffset > 0, "Emby 点一格后没有滚动到目标行");
            Require(alphaBar.CurrentLetter == "八", $"Emby 点过的字母没有亮（{alphaBar.CurrentLetter}）");
            await SaveProbeScreenAsync("library-alpha-jump-760-screen.png");
            await CheckPostersAsync("八");

            // 允许上一组的末行露在顶部，但目标卡片必须完整落进实际视口。
            bool FirstRedVisible() => Descendants(Get<ItemsView>(page, "CardWall")).OfType<PosterCard>().Any(card =>
            {
                if (card.Card?.Item.Id != "alpha-红-0" || !card.IsLoaded || card.Visibility != Visibility.Visible
                    || card.ActualHeight <= 0 || card.ActualWidth <= 0) return false;
                var box = card.TransformToVisual(scroll).TransformBounds(new(0, 0, card.ActualWidth, card.ActualHeight));
                return box.Top >= -1 && box.Bottom <= scroll.ViewportHeight + 1
                    && box.Left >= -1 && box.Right <= scroll.ViewportWidth + 1;
            });

            Require(!FirstRedVisible(), "点「八」时目标「红作品0」已在视口，无法验证重试是否滚到目标");
            var offset = scroll.VerticalOffset;
            var cards = alphaViewModel.Cards.ToArray();
            var notice = Get<InfoBar>(page, "LibraryNoticeBar");
            Require(!notice.IsOpen, "首次跳转不应有错误提示");
            ClickLetter("红");
            await UntilAsync(() => notice.IsOpen);
            await LayoutAsync(page);
            Require(notice.Title == "字母跳转失败", $"计数缺字段时没有显示跳转失败（{notice.Title}）");
            Require(alphaBar.CurrentLetter == "八" && Math.Abs(scroll.VerticalOffset - offset) < 1,
                "计数缺字段时改变了字母高亮或滚动位置");
            Require(alphaViewModel.Cards.SequenceEqual(cards), "计数缺字段时替换了卡片");
            await SaveProbeScreenAsync("library-alpha-failure-760-screen.png");

            ClickLetter("红");
            await UntilAsync(() => !notice.IsOpen && alphaBar.CurrentLetter == "红" && scroll.VerticalOffset > offset);
            await LayoutAsync(page);
            Require(alphaViewModel.TotalCount == alphaItems.Count && alphaViewModel.AlphaPrefix is null,
                "重试后没有保留整库");
            Require(FirstRedVisible(), "重试后首张「红作品0」没有完整进入视口");
            await SaveProbeScreenAsync("library-alpha-retry-760-screen.png");
            await CheckPostersAsync("红");

            // 用同一排实际按钮改选，再在回弹中关闭动画。取消旧字后，焦点仍属于用户最后聚焦的按钮。
            using var preference = new ProbeMotionScope();
            try
            {
                ClickLetter("八");
                await UntilAsync(() => alphaBar.CurrentLetter == "八");
                var old = GlyphPulse.CurrentBoard(label);
                if (HomeMotion.AnimationsEnabled) Require(old is not null, "再次选中未产生首字反馈");
                old?.Pause();
                try
                {
                    ClickLetter("红");
                    await UntilAsync(() => alphaBar.CurrentLetter == "红");
                    Require(GlyphPulse.CurrentBoard(label) is null && label.RenderTransform is not ScaleTransform { ScaleX: not 1 },
                        "快速改选后前一格仍在回弹");
                }
                finally { if (GlyphPulse.CurrentBoard(label) is not null) old?.Resume(); }
                HomeMotion.ApplyPreference(false);
                ClickLetter("八");
                await UntilAsync(() => alphaBar.CurrentLetter == "八");
                Require(!Descendants(alphaBar).OfType<TextBlock>().Any(text => GlyphPulse.CurrentBoard(text) is not null)
                    && ReferenceEquals(button, FocusManager.GetFocusedElement(button.XamlRoot)) && button.IsTabStop,
                    "关闭动效后首字改选仍启动动画或失去键盘停靠点");

                // 用实际客户区高度裁到四格（4 × 18 + 栏杆边距 18，另留 8 DIP 给整像素舍入）。
                var shortHeight = (int)Math.Round(_root.ActualHeight - alphaBar.ActualHeight + 98);
                var edge = Letter("痴");
                void CheckAlphaFocus(int count, Button focused, Button tab, string selected)
                {
                    var buttons = Descendants(alphaBar).OfType<Button>().ToArray();
                    var active = FocusManager.GetFocusedElement(alphaBar.XamlRoot);
                    Require(alphaBar.Drawn && buttons.Select(item => item.Content).SequenceEqual(alphaPrefixes.Take(count))
                        && buttons.Count(item => item.IsTabStop) == 1 && buttons.Contains(tab) && tab.IsTabStop
                        && ReferenceEquals(active, focused) && alphaBar.CurrentLetter == selected
                        && buttons.All(item => ReferenceEquals(item.Style, alphaBar.Resources[
                            Equals(item.Content, selected) ? "EgAlphaCurrentStyle" : "EgAlphaButtonStyle"]))
                        && !Descendants(alphaBar).OfType<TextBlock>().Any(text => GlyphPulse.CurrentBoard(text) is not null),
                        $"首字栏缩放后停靠、焦点或选择错误，栏高 {alphaBar.ActualHeight:0.#}，实际 {buttons.Length}/{count} 格，"
                        + $"停靠 {string.Join(',', buttons.Where(item => item.IsTabStop).Select(item => item.Content))}，"
                        + $"焦点 {(active as Button)?.Content}，选中 {alphaBar.CurrentLetter}");
                }

                await LayoutAtClientSizeAsync(page, 760, shortHeight);
                CheckAlphaFocus(4, button, button, "八");
                await LayoutAtClientSizeAsync(page, 760, 900);
                CheckAlphaFocus(alphaPrefixes.Length, button, button, "八");

                Require(sort.Focus(FocusState.Keyboard), "首字栏外排序按钮无法聚焦");
                ClickLetter("红");
                await UntilAsync(() => alphaBar.CurrentLetter == "红" && !alphaViewModel.Busy);
                await LayoutAsync(page);
                var red = Letter("红");
                CheckAlphaFocus(alphaPrefixes.Length, sort, red, "红");
                Require(red.Focus(FocusState.Keyboard), "待裁掉的首字按钮无法聚焦");
                var beforeTrim = fixture.Transport.Requests.Count;
                await LayoutAtClientSizeAsync(page, 760, shortHeight);
                CheckAlphaFocus(4, edge, edge, "红");
                await SaveProbeScreenAsync("library-alpha-trim-screen.png");
                await LayoutAtClientSizeAsync(page, 760, 900);
                CheckAlphaFocus(alphaPrefixes.Length, edge, edge, "红");
                await SaveProbeScreenAsync("library-alpha-restored-screen.png");

                Require(sort.Focus(FocusState.Keyboard), "首字栏恢复后无法离开");
                await LayoutAtClientSizeAsync(page, 760, shortHeight);
                CheckAlphaFocus(4, sort, edge, "红");
                await LayoutAtClientSizeAsync(page, 760, 900);
                CheckAlphaFocus(alphaPrefixes.Length, sort, edge, "红");
                Require(!fixture.Transport.Requests.Skip(beforeTrim).Any(value =>
                    Uri.UnescapeDataString(value).Contains("NameStartsWithOrGreater=", StringComparison.Ordinal)),
                    "缩放窗口误触首字跳转");
            }
            finally { preference.Restore(); }
            Require(unresolved.Count == 0, $"首字栏可见海报持续缺图或错绑：{string.Join('；', unresolved)}");
        }
        finally
        {
            page?.Release();
            _root.Children.Remove(frame);
            ResizeInspect(1420, 980);
        }
    }

    /// <summary>
    /// 索引页（类型、播出平台）那一段：2026-10-18 用户令「复刻网页端电视节目的播出平台和类型两个分区」。
    /// <para>
    /// 两页从前是一块只有名字的圆角块 —— 没有图、写死 170×72、跟「图像大小」和窗口宽度都没关系。这一条
    /// 问的是改完之后那几件事：是否有真图、形状对不对（类型 1:1、播出平台 16:9）、名字是不是居中且只有一行、
    /// 设置面板是不是只剩「标题」并且收起了「分组」、以及 1100／760／360 三档下卡片没有被窗口裁掉。
    /// </para>
    /// <para>
    /// 假传输给每一条都挂了 <c>Primary</c> 标签（见 <see cref="LibraryBrowseAsync"/> 里那个 fixture），
    /// 类型与播出平台都取得到图，所以这里量得到「图真的画上去了」。
    /// </para>
    /// </summary>
    private async Task CheckIndexSectionAsync(LibraryPage page, LibraryRequest request, Fixture fixture,
        string name, string itemType, string collection)
    {
        var indexKind = itemType == EmbyItemType.Genre ? LibraryIndexKind.Genre : LibraryIndexKind.Studio;
        Require(page.ViewModel.IndexKind == indexKind, $"「{name}」这一页没有认出自己是索引页");

        // 卡片上只有图和一个居中的名字：没有第二行、没有角标、没有播放键。
        var card = page.ViewModel.Cards[0];
        Require(card.CardWidth == page.ViewModel.CellWidth,
            $"索引卡的宽度没有跟着格宽走（卡 {card.CardWidth}，格 {page.ViewModel.CellWidth}）");
        Require(card.Subtitle.Length == 0 && card.Title == card.Item.Name,
            $"索引卡底下不该有第二行字（标题「{card.Title}」、副标题「{card.Subtitle}」）");
        Require(card.PlayVisibility == Visibility.Collapsed && card.UserStateVisibility == Visibility.Collapsed,
            "索引卡上出现了播放键或已观看/收藏按钮");
        var expectedHeight = Math.Round(card.CardWidth * (indexKind == LibraryIndexKind.Genre ? 1 : 9.0 / 16.0));
        Require(Math.Abs(card.PosterHeight - expectedHeight) <= 1,
            $"索引卡的形状不对（{indexKind}：宽 {card.CardWidth}，高 {card.PosterHeight}，期望 {expectedHeight}）");
        Require(card.PosterStretch == (indexKind == LibraryIndexKind.Studio
                ? Microsoft.UI.Xaml.Media.Stretch.Uniform : Microsoft.UI.Xaml.Media.Stretch.UniformToFill),
            "台标没有留边（或者四格封面被留了边）");

        // 请求真的问到了图，而且问的是这一页该问的那一格：类型的四格封面是 Primary，播出平台的台标是
        // Thumb（假数据也照这个分：见 LibraryBrowseAsync 里那个 fixture，两类各只挂一格）。
        await UntilAsync(() => card.Poster is not null);
        Require(card.Poster is not null, $"「{name}」的索引卡没有取到图");
        var wantedImageType = indexKind == LibraryIndexKind.Genre ? "Primary" : "Thumb";
        Require(fixture.Transport.Requests.Any(value => value.Contains($"/Images/{wantedImageType}", StringComparison.Ordinal)),
            $"「{name}」的索引卡没有按 {wantedImageType} 取图");

        // 「显示字段」只剩标题，「分组」整组收起；视图与图像大小两行还在（索引页认这两样）。
        var gear = Get<Button>(page, "LibrarySettingsButton");
        ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(gear)!
            .GetPattern(PatternInterface.Invoke)!).Invoke();
        await SettleAsync();
        Require(page.SettingsPane.FieldRows.Children.Count == 1, $"索引页的字段表不止一项（{page.SettingsPane.FieldRows.Children.Count}）");
        Require(page.SettingsPane.GroupSection.Visibility == Visibility.Collapsed, "索引页还留着「将项目分组到合集中」");
        Require(page.SettingsPane.SizeSection.Visibility == Visibility.Visible, "索引页把「图像大小」也收起来了");

        // 图像大小换一档：索引卡要跟着变大（从前这两页完全不认这个设置）。
        var defaultWidth = page.ViewModel.CellWidth;
        page.SettingsPane.SetCardSize(LibraryCardSize.ExtraLarge);
        await UntilAsync(() => page.ViewModel.CardSize == LibraryCardSize.ExtraLarge && !page.ViewModel.Busy);
        Require(page.ViewModel.CellWidth > defaultWidth,
            $"索引页换了图像大小，格宽没变（{defaultWidth:0} → {page.ViewModel.CellWidth:0}）");
        page.SettingsPane.SetCardSize(LibraryCardSize.Default);
        await UntilAsync(() => !page.ViewModel.Busy);
        page.CloseSettingsImmediately();
        await SettleAsync();

        // 三档窗口：卡片不越界、列数随宽度变。
        foreach (var width in new[] { 1100, 760, 360 })
        {
            await LayoutAtClientSizeAsync(page, width, 800);
            await UntilAsync(() => !page.ViewModel.Busy);
            var paint = page.GridPaint();
            Require(paint.Card > 0 && paint.Card <= page.ActualWidth + 1,
                $"「{name}」在 {width} 宽的窗口里卡片被裁掉了（卡 {paint.Card:0}，页 {page.ActualWidth:0}）");
            Require(Math.Abs(paint.Card - paint.Cell) <= 1,
                $"「{name}」在 {width} 宽时卡片没填满格子（卡 {paint.Card:0}，格 {paint.Cell:0}）");
            // 名字居中量画出来的那一行字：装机默认向左，设置 → 界面 换成「居中」后这四行字整排换边。
            // 所以这里拿当前那一档当期望，既不写死居中，也不信卡片模型上的旧值。
            var expectedAlignment = Momoka.Infrastructure.CardCaption.LeftAligned
                ? TextAlignment.Left : TextAlignment.Center;
            var indexTitles = Descendants(Get<ItemsView>(page, "CardWall")).OfType<PosterCard>()
                .Select(poster => Get<TextBlock>(poster, "TitleLine"))
                .Where(text => text.Text.Length > 0).ToArray();
            Require(indexTitles.Length > 0 && indexTitles.All(text => text.TextAlignment == expectedAlignment),
                $"「{name}」索引卡的名字没有跟着「封面文字对齐」排（期望 {expectedAlignment}）");
            await SaveProbeScreenAsync($"library-{collection}-{name}-{width}-screen.png");
        }

        await LayoutAtClientSizeAsync(page, 900, 700);
        await UntilAsync(() => !page.ViewModel.Busy);
    }

    private async Task CheckLibraryPanelSizingAsync(LibraryPage page, FrameworkElement pane, string name)
    {
        // 面板打开时有一段淡入；尺寸与居中不受它影响，但截图会拍在半透明中间帧上。
        await UntilAsync(() => page.OverlayMotionSettled);
        double previousWidth = 0, previousHeight = 0;
        foreach (var size in new[] { (Width: 360, Height: 500), (Width: 760, Height: 640), (Width: 1100, Height: 900), (Width: 1600, Height: 1040) })
        {
            await LayoutAtClientSizeAsync(page, size.Width, size.Height);
            var box = pane.TransformToVisual(page).TransformBounds(new(0, 0, pane.ActualWidth, pane.ActualHeight));
            var root = Get<Grid>(page, "PageRoot");
            var expected = Momoka.Infrastructure.LibraryPanelSize.For(root.ActualWidth, root.ActualHeight);
            Require(Math.Abs(pane.ActualWidth - expected.Width) <= 2 && Math.Abs(pane.ActualHeight - expected.Height) <= 2,
                $"弹窗尺寸没有跟窗口走：{box}，期望 {expected}");
            Require(box.Left >= -1 && box.Top >= -1 && box.Right <= page.ActualWidth + 1 && box.Bottom <= page.ActualHeight + 1,
                $"弹窗被主窗口裁切：{box}");
            Require(Math.Abs(box.Left + box.Width / 2 - page.ActualWidth / 2) <= 2
                && Math.Abs(box.Top + box.Height / 2 - page.ActualHeight / 2) <= 2, "弹窗没有居中");
            Require(pane.ActualWidth > previousWidth && pane.ActualHeight > previousHeight, "窗口放大后弹窗没有扩大");
            previousWidth = pane.ActualWidth;
            previousHeight = pane.ActualHeight;
            var scroll = Descendants(pane).OfType<ScrollViewer>().First(value => value.ActualHeight > 0 && value.HorizontalScrollMode == ScrollMode.Disabled);
            scroll.ChangeView(null, double.MaxValue, null, disableAnimation: true);
            await LayoutAsync(page);
            Require(scroll.ScrollableHeight == 0 || scroll.VerticalOffset > 0, "弹窗正文不能滚到底");
            scroll.ChangeView(null, 0, null, disableAnimation: true);
            await LayoutAsync(page);
            await SaveProbeScreenAsync($"{name}-{size.Width}x{size.Height}-screen.png");
        }
        await LayoutAtClientSizeAsync(page, 900, 700);
    }
}
