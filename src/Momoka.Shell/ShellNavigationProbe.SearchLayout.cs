using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.Foundation;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task SearchHeaderLayoutAsync()
    {
        using var fixture = await CreateFixture(new SearchProbeServer()).SelectDefaultAsync();
        await ConnectMoviePilotAsync(fixture);
        fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = true;
        var poster = await FixtureImageAsync();
        var sample = Series();
        sample.Name = "一念永恒";
        sample.ImageTags["Primary"] = "fixture";
        var movie = new EmbyItem
        {
            Id = "movie-offline",
            Name = "离线电影",
            Type = EmbyItemType.Movie,
            ImageTags = new() { ["Primary"] = "fixture" }
        };
        var episode = new EmbyItem
        {
            Id = "episode-offline-1",
            Name = "离线单集 1",
            Type = EmbyItemType.Episode,
            SeriesId = "show",
            SeriesName = "离线测试剧集",
            SeasonId = "season-1",
            ParentIndexNumber = 1,
            IndexNumber = 1,
            ImageTags = new() { ["Thumb"] = "fixture" }
        };
        var nextEpisode = new EmbyItem
        {
            Id = "episode-offline-2",
            Name = "离线单集 2",
            Type = EmbyItemType.Episode,
            SeriesId = "show",
            SeriesName = "离线测试剧集",
            SeasonId = "season-1",
            ParentIndexNumber = 1,
            IndexNumber = 2,
            ImageTags = new() { ["Thumb"] = "fixture" }
        };
        var results = new[] { sample, movie, episode, nextEpisode };
        fixture.Transport.Reply = WithImages(_ => poster, (request, _) => Query(request, "SearchTerm") is not null
            ? Json(new { Items = results, TotalRecordCount = results.Length }) : null);
        await WithProbeFrameAsync(async frame =>
        {
            ThemeHost.Register(frame);
            frame.Background = new SolidColorBrush(ThemeHost.ToColor(ThemeHost.Current.Colors.Window));
            var page = NavigateLibrary(frame, LibraryRequest.Search(fixture.Services));
            foreach (var width in new[] { 1040, 360 })
            {
                await LayoutAtClientSizeAsync(page, width, 800);
                Require(Math.Abs(_root.ActualWidth - width) < 2 && Math.Abs(_root.ActualHeight - 800) < 2,
                    $"搜索框布局未到达请求的客户区尺寸 {width}×800 DIP");
                RequireSearchTextCentered(page);
                await SaveProbeScreenAsync($"search-placeholder-centered-{width}-screen.png");
            }
            await page.ViewModel.SearchAsync("离线测试");
            await LayoutAsync(page);
            Require(page.ViewModel.SearchGroups.Select(group => group.Title).SequenceEqual(["节目", "影片", "单集"]),
                $"搜索结果分组标题不对：{string.Join('、', page.ViewModel.SearchGroups.Select(group => group.Title))}");
            Require(page.ViewModel.SearchGroups.Select(group => group.Cards.Count).SequenceEqual([1, 1, 2]),
                "搜索结果分组条数不对");
            foreach (var width in new[] { 1600, 1040, 760, 520, 360 })
            {
                var scale = _root.XamlRoot.RasterizationScale;
                await LayoutAtWindowSizeAsync(page, (int)(width * scale), (int)(800 * scale));
                Require(Interop.Native.GetWindowRect(_window!.Handle, out var outer)
                    && outer.Width == (int)(width * scale) && outer.Height == (int)(800 * scale),
                    $"搜索结果布局未到达请求的窗口像素尺寸，逻辑宽度 {width}");
                var header = Get<Grid>(page, "HeaderLayout");
                var search = Get<Border>(page, "SearchSurface");
                var box = Bounds(search, header);
                RequireSearchHeader(page);
                var pageBox = Bounds(search, page);
                await File.AppendAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "search-title-upshift.txt"),
                    $"width={width}; title={Get<TextBlock>(page, "LibraryTitle").Visibility}; row={Grid.GetRow(search)}; searchTop={pageBox.Top:F1}; searchBottom={pageBox.Bottom:F1}\n");
                if (width == 1040)
                {
                    var title = Get<TextBlock>(page, "LibraryTitle");
                    title.Visibility = Visibility.Visible;
                    var rejected = false;
                    try { RequireSearchHeader(page); }
                    catch (InvalidOperationException) { rejected = true; }
                    finally { title.Visibility = Visibility.Collapsed; }
                    Require(rejected, "搜索标题重新显示的反例未被检测");
                    await LayoutAsync(page);
                    RequireSearchHeader(page);
                    await RequireSearchGroupsAsync(page);
                }
                Require(Math.Abs(box.Left + box.Width / 2 - header.ActualWidth / 2) <= 1, "搜索未居中");
                Require(box.Left >= -1 && box.Right <= header.ActualWidth + 1, "搜索超出内容区");
                Require(Get<Grid>(page, "ToolbarSurface").Visibility == Visibility.Collapsed, "搜索页仍显示浏览工具栏");
                var categories = Get<SelectorBar>(page, "SearchCategories");
                var categoryScroll = Get<ScrollViewer>(page, "SearchCategoriesScroll");
                var categoryBox = Bounds(categoryScroll, page);
                Require(categoryBox.Left >= -1 && categoryBox.Right <= page.ActualWidth + 1, "搜索分类滚动区域超出窗口");
                var lastCategory = Get<SelectorBarItem>(page, "PlaylistsCategory");
                var categoryItems = Bounds(categories, page);
                Require(Math.Abs(categoryItems.Left + categoryItems.Width / 2 - page.ActualWidth / 2) <= 1,
                    $"{width} 搜索结果分类与搜索框中线不一致");
                Require(Bounds(lastCategory, categoryScroll).Right <= categoryScroll.ViewportWidth + 1,
                    $"{width} 播放列表要先横向滚动才能看到");
                lastCategory.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                await LayoutAsync(page);
                var lastBox = Bounds(lastCategory, categoryScroll);
                Require(lastBox.Left >= -1 && lastBox.Right <= categoryScroll.ViewportWidth + 1,
                    $"最右侧播放列表分类不可达：{lastBox.Right:F1}/{categoryScroll.ViewportWidth:F1}");
                categoryScroll.ChangeView(0, null, null, disableAnimation: true);
                var sources = Get<Segmented>(page, "SourceTabs");
                RequireSearchSourceLayout(page, 0);
                if (width == 1040)
                {
                    foreach (var index in new[] { 1, 2, 3, 4, 0 })
                    {
                        await SelectSearchSourceAsync(sources, index);
                        await LayoutAsync(page);
                        RequireSearchSourceLayout(page, index);
                        if (index == 1) await SaveProbeScreenAsync("search-sources-screen.png");
                    }
                    sources.Visibility = Visibility.Collapsed;
                    var rejected = false;
                    try { RequireSearchSourceLayout(page, 0); }
                    catch (InvalidOperationException) { rejected = true; }
                    finally { sources.Visibility = Visibility.Visible; }
                    Require(rejected, "来源分段栏消失的反例未被检测");
                    await LayoutAsync(page);
                    var probeItem = (SegmentedItem)sources.Items[0];
                    var radius = probeItem.CornerRadius;
                    probeItem.CornerRadius = new CornerRadius(0);
                    rejected = false;
                    try { RequireSegmentedTabs(sources, 0); }
                    catch (InvalidOperationException) { rejected = true; }
                    finally { probeItem.CornerRadius = radius; }
                    Require(rejected, "来源胶囊被改成方形的反例未被检测");
                }

                // 每个尺寸只聚焦和核对一次；宽帧另外覆盖全部存活主题。
                var focusInput = Get<AutoSuggestBox>(page, "SearchInput");
                var focusField = Descendants(focusInput).OfType<TextBox>().First();
                RequireSearchTextCentered(page);
                if (width == 1040)
                {
                    focusInput.VerticalContentAlignment = VerticalAlignment.Top;
                    await LayoutAsync(page);
                    var rejected = false;
                    try { RequireSearchTextCentered(page); }
                    catch (InvalidOperationException) { rejected = true; }
                    finally { focusInput.VerticalContentAlignment = VerticalAlignment.Center; }
                    Require(rejected, "搜索文字退回顶部的反例未被检测");
                    await LayoutAsync(page);
                    RequireSearchTextCentered(page);
                }
                Require(focusField.Focus(FocusState.Programmatic), "搜索框不能获得焦点");
                await LayoutAsync(page);
                var focusEdge = Descendants(focusField).OfType<Border>().Single(border => border.Name == "BorderElement");
                Require(Colour(focusEdge.Background) == Role("EgWindowBrush") && Colour(focusEdge.BorderBrush) == Role("EgBorderStrongBrush") && focusEdge.BorderThickness == new Thickness(1),
                    $"{width} 搜索框聚焦仍有主题色外圈或加粗底边");
                if (width == 1040)
                {
                    var restoreTheme = ThemeHost.Capture();
                    var background = frame.Background;
                    try
                    {
                        foreach (var theme in UiThemes.All)
                        {
                            ThemeHost.Apply(theme);
                            await CheckThemeAsync($"search-focus-neutral-{theme.Id}-screen.png");
                        }
                        // 跟随系统只覆盖当前的深浅状态。显式浅色也要验证选中底和小字号文字。
                        ThemeHost.Apply(new UiSettings { AppearanceMode = UiThemes.ModeLight, TransparencyEffects = ThemeHost.TransparencyEnabled });
                        await CheckThemeAsync("search-focus-neutral-light-screen.png");
                        Require(page.ActualTheme == ElementTheme.Light, "没有切到浅色主题");
                    }
                    finally { frame.Background = background; restoreTheme(); }

                    async Task CheckThemeAsync(string file)
                    {
                        frame.Background = new SolidColorBrush(ThemeHost.ToColor(ThemeHost.Current.Colors.Window));
                        await LayoutAsync(page);
                        Require(page.ActualTheme == (ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light), "搜索页未跟随当前深浅模式");
                        Require(Colour(focusEdge.Background) == Role("EgWindowBrush") && Colour(focusEdge.BorderBrush) == Role("EgBorderStrongBrush") && focusEdge.BorderThickness == new Thickness(1),
                            $"{file} 搜索框出现强调色边框");
                        RequireSearchSourceLayout(page, 0);
                        await SaveProbeScreenAsync(file);
                    }
                }
                await SaveReturnFrameAsync(page, $"search-layout-{width}.png");
                if (width is 1040 or 360)
                    await SaveProbeScreenAsync($"search-screen-{width}.png");
            }
            page.ViewModel.RememberSearch(sample);
            await page.ViewModel.SearchAsync("");
            await LayoutAsync(page);
            Require(Get<Grid>(page, "RecentSearchSection").Visibility == Visibility.Visible, "清空后未显示最近搜索");
            await SaveReturnFrameAsync(page, "search-recent.png");
            var clear = Get<Button>(page, "ClearRecentSearches");
            var remove = Descendants(Get<ListView>(page, "RecentSearchList")).OfType<Button>().First(button => button.Name == "RemoveRecentSearch");
            Require(Math.Abs(Bounds(clear, page).Right - Bounds(remove, page).Right) <= 1, "最近搜索的清除与行尾移除没有对齐");
            await SaveProbeScreenAsync("search-recent-screen-narrow.png");
            await LayoutAtWindowSizeAsync(page, 1040, 880);
            await SaveProbeScreenAsync("search-recent-screen-wide.png");
            await PersistentSearchHeaderAsync(page);
            Get<Segmented>(page, "SourceTabs").SelectedIndex = 1;
            await page.SearchTypingAsync("");
            var subscriptionPanel = page.MoviePilotPanel
                ?? throw new InvalidOperationException("订阅来源没有创建搜索面板");
            foreach (var width in new[] { 1040, 360 })
            {
                var scale = _root.XamlRoot.RasterizationScale;
                await LayoutAtWindowSizeAsync(page, (int)(width * scale), (int)(800 * scale));
                Require(subscriptionPanel.Visibility == Visibility.Visible, "订阅搜索面板未显示");
                Require(!Descendants(subscriptionPanel).OfType<ComboBox>().Any(picker => picker.Name == "SourceFilter"),
                    $"{width} 订阅搜索仍保留来源筛选");
                var heading = Get<Grid>(subscriptionPanel, "SearchContent").Children.OfType<StackPanel>()
                    .Single(panel => Grid.GetRow(panel) == 2);
                Require(Math.Abs(heading.ActualWidth - subscriptionPanel.ActualWidth) <= 1,
                    $"{width} 搜索标题仍给已删除的来源筛选留空列");
                await SaveReturnFrameAsync(page, $"search-subscription-no-source-{width}.png");
                await SaveProbeScreenAsync($"search-subscription-no-source-{width}-screen.png");
            }
            page.Release();
            fixture.Settings.MoviePilot.Enabled = false;
            page = NavigateLibrary(frame, LibraryRequest.Search(fixture.Services));
            await LayoutAsync(page);
            RequireSearchSourceLayout(page, 0, enabled: false);
            page.Release();
            frame.Navigate(typeof(LibraryPage), new LibraryRequest { Services = fixture.Services, Title = "离线媒体库", ParentId = "library" });
            page = (LibraryPage)frame.Content;
            await LayoutAsync(page);
            Require(Get<Border>(page, "SearchSurface").Visibility == Visibility.Collapsed
                && Get<Grid>(page, "ToolbarSurface").Visibility == Visibility.Visible, "普通媒体库工具栏被移除");
            Require(page.ViewModel.IsLibraryDetailPage
                && Get<TextBlock>(page, "LibraryTitle").Visibility == Visibility.Collapsed
                && Get<TextBlock>(page, "LibraryTitle").Text == page.ViewModel.Heading,
                "普通媒体库详情页仍重复显示页内标题（新规则交给标题栏）或搜索状态没有恢复");
        }, restoreWindow: true);

        async Task RequireSearchGroupsAsync(LibraryPage page)
        {
            var list = Get<ItemsRepeater>(page, "SearchGroupsList");
            var scroll = Get<ScrollViewer>(page, "SearchGroupsScroll");
            Require(scroll.Visibility == Visibility.Visible
                && Get<ScrollViewer>(page, "TableScroll").Visibility == Visibility.Collapsed,
                "搜索分组没有取代平铺卡片墙");
            await LayoutAsync(page);

            var topTexts = Descendants(list).OfType<TextBlock>()
                .Where(text => text.Visibility == Visibility.Visible).Select(text => text.Text).ToArray();
            Require(topTexts.Contains("节目") && topTexts.Contains("影片"),
                $"分组标题没有画出来：{string.Join('、', topTexts)}");
            var heading = Descendants(list).OfType<TextBlock>().First(text => text.Text == "节目");
            var poster = Descendants(list).OfType<PosterCard>().First(card => card.Card?.Item.Type == EmbyItemType.Series);
            var gap = Bounds(poster, page).Top - Bounds(heading, page).Bottom;
            Require(gap is >= 11 and <= 14, $"分组标题与海报间距 {gap:F1}，应为 12 DIP 加上布局取整");
            await SaveProbeScreenAsync("search-groups-1040-screen.png");

            var movie = Descendants(list).OfType<PosterCard>()
                .FirstOrDefault(card => card.Card?.Item.Type == EmbyItemType.Movie);
            Require(movie is not null, "影片分组没有实现卡片");
            var movieProbe = movie!.ProbeHover();
            Require(movieProbe.FrameBorderless, "非单集卡也画了框线");
            Require(movieProbe.ArtWidth / movieProbe.ArtHeight < 0.8, "影片封面不是竖版海报");

            scroll.UpdateLayout();
            scroll.ChangeView(null, scroll.ScrollableHeight, null, disableAnimation: true);
            await UntilAsync(() => scroll.VerticalOffset > 0 || scroll.ScrollableHeight <= 0);
            await LayoutAsync(page);
            Require(scroll.VerticalOffset > 0, "单集分组没有滚入视口");
            var scrollTop = Bounds(scroll, page).Top;
            var firstHeader = Descendants(list).OfType<TextBlock>()
                .First(text => text.Visibility == Visibility.Visible && text.Text == "节目");
            Require(Bounds(firstHeader, page).Top < scrollTop, "滚动后分组内容没有随滚动器上移");

            var episodes = Descendants(list).OfType<PosterCard>()
                .Where(card => card.Card?.Item.Type == EmbyItemType.Episode).ToArray();
            Require(episodes.Length > 0, "单集分组没有实现卡片");
            var episodeProbe = episodes[0].ProbeHover();
            Require(!episodeProbe.FrameBorderless && episodeProbe.FrameRest == Role("EgAccentBrush"),
                "单集卡没有使用强调色粗框");
            Require(Math.Abs(episodeProbe.ArtWidth / episodeProbe.ArtHeight - 16.0 / 9.0) <= 0.02,
                $"单集封面不是 16:9：{episodeProbe.ArtWidth:F0}×{episodeProbe.ArtHeight:F0}");
            // 静止的探针窗口里，滚动位置变了而 DWM 还停在上一帧；先渲染一帧返帧把合成逼上去，
            // 紧接着的真实屏幕帧才是这一屏该有的样子。
            await SaveReturnFrameAsync(page, "search-groups-episodes-1040-render.png");
            await SaveProbeScreenAsync("search-groups-episodes-1040-screen.png");

            scroll.ChangeView(null, 0, null, disableAnimation: true);
            await UntilAsync(() => scroll.VerticalOffset == 0);
            await LayoutAsync(page);
            await SaveReturnFrameAsync(page, "search-groups-top-restored-1040-render.png");
        }

        void RequireSearchHeader(LibraryPage page)
        {
            var search = Get<Border>(page, "SearchSurface");
            var box = Bounds(search, Get<Grid>(page, "HeaderLayout"));
            Require(Get<TextBlock>(page, "LibraryTitle").Visibility == Visibility.Collapsed,
                "搜索页左上标题仍可见");
            Require(search.Padding == new Thickness(0) && search.BorderThickness == new Thickness(0)
                && search.Background is null && search.BorderBrush is null, "搜索框仍套在长方形外卡中");
            Require(search.Margin.Top is 4 or 8 && Grid.GetRow(search) == 0
                && Math.Abs(box.Top - search.Margin.Top) <= 1,
                "搜索标题收起后仍占一行空白");
            Require(Get<Grid>(page, "PageRoot").Margin.Top == 40 && Bounds(search, page).Top >= 32,
                "搜索组件没有整体上移或侵入窗口按钮区域");
        }

        void RequireSearchTextCentered(LibraryPage page)
        {
            var input = Get<AutoSuggestBox>(page, "SearchInput");
            RequireSearchRadius(input);
            Require(input.MinHeight == 36 && input.MinWidth == 0 && input.ActualHeight >= 35,
                $"搜索输入未使用快捷键页的最小尺寸 {input.MinWidth} × {input.MinHeight}，实际高度 {input.ActualHeight}");
            var field = Descendants(input).OfType<TextBox>().Single();
            var content = Descendants(field).OfType<ScrollViewer>().Single(node => node.Name == "ContentElement");
            var placeholder = Descendants(field).OfType<ContentControl>()
                .Single(node => node.Name == "PlaceholderTextContentPresenter");
            Require(input.VerticalContentAlignment == VerticalAlignment.Center
                && field.VerticalContentAlignment == VerticalAlignment.Center
                && content.VerticalAlignment == VerticalAlignment.Center
                && placeholder.VerticalContentAlignment == VerticalAlignment.Center,
                "搜索输入与占位文字没有采用原生垂直居中");
            Require(field.Padding.Top == 0 && field.Padding.Bottom == 0,
                "搜索输入仍有上下内边距偏移");
            var contentBox = Bounds(content, field);
            Require(Math.Abs(contentBox.Top + contentBox.Height / 2 - field.ActualHeight / 2) <= 1,
                "搜索输入文字内容区域没有垂直居中");
        }

        static Rect Bounds(FrameworkElement element, UIElement relative)
        {
            var origin = element.TransformToVisual(relative).TransformPoint(default);
            return new Rect(origin, new Size(element.ActualWidth, element.ActualHeight));
        }

        // 角色表里那一支现在是什么色。ThemeHost 换主题改的是同一支画刷的 Color，所以每次现问。
        Windows.UI.Color Role(string key) =>
            Application.Current.Resources[key] is Microsoft.UI.Xaml.Media.SolidColorBrush brush
                ? brush.Color
                : default;

        static Windows.UI.Color Colour(Microsoft.UI.Xaml.Media.Brush? brush) =>
            brush is Microsoft.UI.Xaml.Media.SolidColorBrush solid ? solid.Color : default;
    }

    private static void RequireSearchSourceLayout(LibraryPage page, int selected, bool enabled = true)
    {
        var input = Get<AutoSuggestBox>(page, "SearchInput");
        var sources = Get<Segmented>(page, "SourceTabs");
        var field = Descendants(input).OfType<TextBox>().Single(box => box.Name == "TextBox");
        // ContentElement 覆盖整个输入框，文字只占扣除 TextBox 内边距后的范围。
        var viewport = Bounds(Descendants(field).OfType<ScrollViewer>().Single(node => node.Name == "ContentElement"), input);
        var editor = new Rect(viewport.Left + field.Padding.Left, viewport.Top,
            viewport.Width - field.Padding.Left - field.Padding.Right, viewport.Height);
        var submit = Bounds(Descendants(input).OfType<Button>().Single(button => button.Name == "QueryButton"), input);
        var surface = Get<Border>(page, "SearchSurface");
        Require(Math.Abs(input.ActualWidth - Math.Min(900, Get<Grid>(page, "HeaderLayout").ActualWidth)) <= 1
            && Get<MoviePilotSitePicker>(page, "SearchSitePicker").Visibility == Visibility.Collapsed,
            "页内搜索框宽度不正确或站点选择仍在搜索框内占位");
        Require(editor.Width >= 48 && editor.Right <= submit.Left + 1 && submit.Right <= input.ActualWidth + 1,
            $"输入与提交按钮重叠或输入区过窄，输入区域={editor}，提交区域={submit}");
        if (!enabled)
        {
            Require(sources.Visibility == Visibility.Collapsed && editor.Left <= 16 && sources.SelectedIndex == 0
                && Math.Abs(surface.ActualHeight - input.ActualHeight) <= 1,
                $"未启用 MoviePilot 时来源分段栏仍显示或占位，输入左缘={editor.Left:F1}，表单高度={surface.ActualHeight:F1}");
            return;
        }
        var box = Bounds(sources, input);
        Require(sources.Visibility == Visibility.Visible && sources.Items.Count == 5 && sources.SelectedIndex == selected
            && sources.IsEnabled && Math.Abs(box.Width - Math.Min(600, input.ActualWidth)) <= 1
            && Math.Abs(box.Left + box.Width / 2 - input.ActualWidth / 2) <= 1
            && Math.Abs(box.Top - input.ActualHeight - 8) <= 1 && box.Bottom <= surface.ActualHeight + 1,
            $"来源分段栏未在输入框下方居中或选择丢失，来源={sources.SelectedIndex}/{selected}，分段栏={box}，输入区域={editor}");
        RequireSegmentedTabs(sources, selected);
        foreach (var item in sources.Items.OfType<SegmentedItem>())
        {
            var itemBox = Bounds(item, sources);
            var label = (TextBlock)item.Content;
            Require(item.Visibility == Visibility.Visible && itemBox.Left >= -1 && itemBox.Right <= sources.ActualWidth + 1
                && label.TextWrapping == TextWrapping.NoWrap && !label.IsTextTrimmed,
                $"搜索来源被隐藏、越界或截断：{label.Text}，区域={itemBox}，分段栏宽度={sources.ActualWidth}");
        }
    }

    private static async Task SelectSearchSourceAsync(Segmented sources, int index)
    {
        var item = (SegmentedItem)sources.Items[index];
        var parent = FrameworkElementAutomationPeer.CreatePeerForElement(sources);
        Require(parent is CommunityToolkit.WinUI.Automation.Peers.SegmentedAutomationPeer
            && parent.GetPattern(PatternInterface.Selection) is ISelectionProvider { CanSelectMultiple: false },
            "搜索来源栏未提供 Toolkit 的单选辅助功能");
        var name = AutomationProperties.GetName(item);
        var peer = parent!.GetChildren()?.SingleOrDefault(child => child.GetName() == name);
        Require(peer is ListViewItemDataAutomationPeer, $"第 {index + 1} 个搜索来源没有数据项辅助功能");
        var selection = peer?.GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider
            ?? throw new InvalidOperationException($"第 {index + 1} 个搜索来源没有原生选择入口");
        Require(!string.IsNullOrWhiteSpace(peer!.GetName()), $"第 {index + 1} 个搜索来源缺少可读名称");
        selection.Select();
        await UntilAsync(() => sources.SelectedIndex == index && item.IsSelected && selection.IsSelected);
    }

    // 搜索、日历与 AniBT 需检查实际模板。只读资源键会漏掉 Toolkit 的默认选中色覆盖页面设置。
    private static void RequireSegmentedTabs(Segmented tabs, int selectedIndex)
    {
        var resources = TabPalette(tabs);
        Require(tabs.Orientation == Orientation.Horizontal && tabs.ItemsPanelRoot is StackPanel { Orientation: Orientation.Horizontal },
            $"{tabs.Name} 分段栏与选项面板必须同时横排，实际高度为 {tabs.ActualHeight}");
        Require(tabs.SelectedIndex == selectedIndex && tabs.ActualHeight == 32 && tabs.CornerRadius == new CornerRadius(16)
            && tabs.BorderThickness == new Thickness(0) && ReferenceEquals(tabs.Background, resources["CardBackgroundFillColorDefaultBrush"]),
            $"{tabs.Name} 的选择、轨道尺寸或卡片材质与分段栏样式不一致");
        var highContrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        for (var index = 0; index < tabs.Items.Count; index++)
        {
            var item = (SegmentedItem)tabs.Items[index];
            var shape = Descendants(item).OfType<Grid>().Single(node => node.Name == "PART_Root");
            Require(item.IsSelected == (index == selectedIndex) && item.ActualHeight == 24 && item.CornerRadius == new CornerRadius(12)
                && shape.CornerRadius == item.CornerRadius && item.FontSize == (double)Application.Current.Resources["EgCaptionFontSize"],
                $"{tabs.Name} 第 {index + 1} 项的选择、圆角或字号不正确");
            if (highContrast) continue;
            var highlighted = shape.Background is SolidColorBrush fill && fill.Color == ((SolidColorBrush)resources["EgAccentSoftBrush"]).Color;
            Require(highlighted == item.IsSelected, $"{tabs.Name} 第 {index + 1} 项的柔光底没有随选中项切换");
            if (!item.IsSelected) continue;
            var label = item.Content as TextBlock ?? Descendants(shape).OfType<TextBlock>().Single(text => Equals(text.Text, item.Content));
            Require(label.Foreground is SolidColorBrush foreground && foreground.Color == ((SolidColorBrush)resources["EgAccentHoverBrush"]).Color,
                $"{tabs.Name} 的选中文字没有使用分段栏的强调色");
        }
    }

    private async Task SearchInteractionAsync()
    {
        var mp = new SearchProbeServer();
        using var fixture = await CreateFixture(mp).SelectDefaultAsync();
        await ConfigureMoviePilot(fixture).RefreshAvailabilityAsync();
        fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = true;
        // 媒体库搜索同时搜订阅（2026-11-13）：订阅清单里有一条作品名带「新词」的电影，身份与下面第一张
        // 搜索结果（Tmdb 777）对得上 —— 因此它既该出现在「订阅」那一组，也该把第一张卡标成已订阅。
        mp.Subscriptions =
        [
            new { id = 77, name = "新词示例剧", year = "2026", type = "电影", media_source = "themoviedb", media_id = "777", state = "R" }
        ];
        fixture.Transport.Reply = (request, _) => request.RequestUri!.PathAndQuery.Contains("SearchTerm=", StringComparison.Ordinal)
            ? Task.FromResult(Json(new
            {
                Items = new[]
                {
                    new EmbyItem
                    {
                        Id = "search-a", Name = "搜索结果甲", Type = EmbyItemType.Movie,
                        ProviderIds = new() { ["Tmdb"] = "777" }
                    },
                    new EmbyItem { Id = "search-b", Name = "搜索结果乙", Type = EmbyItemType.Movie }
                },
                TotalRecordCount = 2
            }))
            : Task.FromResult(FakeTransport.Standard(request));
        await WithProbeFrameAsync(async frame =>
        {
            var page = NavigateLibrary(frame, LibraryRequest.Search(fixture.Services));
            await LayoutAsync(page);
            var old = page.SearchTypingAsync("旧词");
            var newest = page.SearchTypingAsync("新词");
            await Task.WhenAll(old, newest);
            Require(fixture.Transport.Requests.All(request => !request.Contains(Uri.EscapeDataString("旧词"), StringComparison.Ordinal)), "防抖仍发送旧词");
            Require(page.LoadedCount == 2 && page.ViewModel.SearchText == "新词",
                $"键入后没有结果：rows={page.LoadedCount}, text={page.ViewModel.SearchText}, source={Get<Segmented>(page, "SourceTabs").SelectedIndex}, busy={page.ViewModel.Busy}, notice={page.ViewModel.NoticeMessage}, requests={string.Join(';', fixture.Transport.Requests)}");

            // 同一趟媒体库搜索还该在结果里摆出订阅命中（只过滤本机订阅清单，不另发 MP 媒体搜索），
            // 身份对得上的结果卡同时带上已订阅标记。
            await UntilAsync(() => page.ViewModel.MatchingSubscriptions.Count == 1);
            Require(page.ViewModel.SubscriptionMatchesVisibility == Visibility.Visible,
                "媒体库搜索没有显示订阅命中");
            Require(!mp.Paths.Any(path => path.Contains("media/search", StringComparison.Ordinal)),
                "同时搜索订阅不应请求 MoviePilot 媒体搜索");
            Require(page.ViewModel.Cards.Count == 2
                && page.ViewModel.Cards[0].MoviePilotBadgeVisibility == Visibility.Visible
                && page.ViewModel.Cards[1].MoviePilotBadgeVisibility == Visibility.Collapsed,
                "已订阅标记没有按身份落到对应结果卡");
            await LayoutAsync(page);
            await UntilAsync(() => Descendants(page).OfType<MoviePilotSubscriptionPoster>()
                .Any(poster => poster.Card is { } card && page.ViewModel.MatchingSubscriptions.Contains(card)));
            await SaveProbeScreenAsync("search-subscription-matches-screen.png");

            Get<SelectorBar>(page, "SearchCategories").SelectedItem = Get<SelectorBarItem>(page, "SeriesCategory");
            await UntilAsync(() => !page.ViewModel.Busy);
            Require(fixture.Transport.Requests.Last().Contains("IncludeItemTypes=Series", StringComparison.Ordinal), "节目分类没有查询剧集");
            await page.SubmitSearchAsync("新词");
            page.ViewModel.Open(page.ViewModel.Cards[0]);
            await page.SubmitSearchAsync("");
            Require(page.ViewModel.RecentSearches.Count == 1 && page.ViewModel.RecentSearches[0].Entry.ItemId is not null,
                "选中结果未替换关键词历史");
            page.ViewModel.RecentSearches[0].RemoveCommand.Execute(null);
            Require(page.ViewModel.RecentSearches.Count == 0, "最近搜索不能逐条移除");
            var input = Get<AutoSuggestBox>(page, "SearchInput");
            input.Text = "订阅关键词";
            var tabs = Get<Segmented>(page, "SourceTabs");

            // 换来源只换面板，不替用户搜一次（2026-10-15 用户令「切换时不要自动触发搜索」）：切过去之后
            // 搜索请求数必须原封不动，搜不搜由回车或搜索图标决定。
            var quiet = Searches(mp.Paths);
            tabs.SelectedIndex = 1;
            await SettleAsync();
            Require(Searches(mp.Paths) == quiet, $"切到订阅来源时自动发出了搜索：{string.Join(';', mp.Paths)}");

            // 键入也一样归回车：随输入更新只属于「媒体库」这一个来源（2026-10-15 用户令）。订阅来源上键入只收起
            // 旧结果，一个搜索请求都不该发；占位文案得把这件事说出来，否则用户敲完字只会以为坏了。
            await page.SearchTypingAsync("订阅关键词");
            await SettleAsync();
            Require(Searches(mp.Paths) == quiet, $"订阅来源键入时自动发出了搜索：{string.Join(';', mp.Paths)}");
            Require(input.PlaceholderText.Contains("按回车", StringComparison.Ordinal),
                $"订阅来源的占位文案没有提示回车：{input.PlaceholderText}");
            // 占位文案只有框空着时才看得见：拍这一帧之前先把框清掉（程序改 Text 不走键入那条路），拍完放回去。
            input.Text = string.Empty;
            await SaveReturnFrameAsync(page, "search-subscription-idle.png");
            input.Text = "订阅关键词";

            await page.SubmitSearchAsync("订阅关键词");
            var subscriptionPanel = page.MoviePilotPanel
                ?? throw new InvalidOperationException("订阅来源没有创建搜索面板");
            await UntilAsync(() => subscriptionPanel.ViewModel.Results.Count == 1);
            Require(mp.Paths.Any(path => path.Contains("media/search?title=", StringComparison.Ordinal)), "订阅未走媒体搜索");
            Require(tabs.Visibility == Visibility.Visible, "提交搜索后来源分段栏消失");
            await LayoutAsync(subscriptionPanel);
            Require(!Descendants(subscriptionPanel).OfType<ComboBox>().Any(picker => picker.Name == "SourceFilter"),
                "MoviePilot 订阅搜索仍显示右侧来源筛选");
            Require(NewMediaSearches(mp.Paths, 0).All(path => !path.Contains("media_source=", StringComparison.Ordinal)),
                "MoviePilot 订阅搜索未使用服务器默认来源范围");
            await SettleAsync();
            quiet = Searches(mp.Paths);
            tabs.SelectedIndex = 2;
            await SettleAsync();
            Require(Searches(mp.Paths) == quiet, $"切到资源来源时自动发出了搜索：{string.Join(';', mp.Paths)}");
            await page.SubmitSearchAsync("订阅关键词");
            await UntilAsync(() => mp.Paths.Any(path => path.Contains("search/title?keyword=", StringComparison.Ordinal)));
            var resourcePanel = page.MoviePilotResources
                ?? throw new InvalidOperationException("资源来源没有创建搜索面板");
            await UntilAsync(() => !resourcePanel.ViewModel.Busy);
            Require(subscriptionPanel.Visibility == Visibility.Collapsed, "资源与订阅面板重叠");

            // 移除来源筛选后，切回订阅和重复提交仍由服务器决定搜索范围，不携带隐蔽的来源限制。
            var beforeReturnSearch = mp.Paths.Count;
            tabs.SelectedIndex = 1;
            await page.SubmitSearchAsync("订阅关键词");
            var returnedSearches = NewMediaSearches(mp.Paths, beforeReturnSearch);
            Require(returnedSearches.Count == 1 && !returnedSearches[0].Contains("media_source=", StringComparison.Ordinal),
                "切回订阅后仍携带已移除的来源筛选");
            var beforeRepeatSearch = mp.Paths.Count;
            await page.SubmitSearchAsync("订阅关键词");
            var repeatedSearches = NewMediaSearches(mp.Paths, beforeRepeatSearch);
            Require(repeatedSearches.Count == 1 && !repeatedSearches[0].Contains("media_source=", StringComparison.Ordinal),
                "重复提交订阅搜索改变了默认来源范围");
            tabs.SelectedIndex = 2;
            await UntilAsync(() => !resourcePanel.ViewModel.Busy);
            await page.SearchTypingAsync("新的资源词");
            var count = mp.Paths.Count;
            await page.SubmitSearchAsync("新的资源词");
            var resourceSearches = mp.Paths.Skip(count).Where(path => path.Contains("search/title?", StringComparison.Ordinal)).ToArray();
            Require(resourceSearches.Length == 1 && resourceSearches[0].Contains(Uri.EscapeDataString("新的资源词"), StringComparison.Ordinal),
                "资源没有显式提交新关键词；SSE能力探测不算重复搜索");
            Require(tabs.Visibility == Visibility.Visible && tabs.SelectedIndex == 2, "完成搜索后固定入口或 MP 资源选择丢失");
            // 用户重新编辑期间到达的旧结果不能再次收起来源栏。
            mp.PendingResource = Pending<HttpResponseMessage>();
            var delayedSearch = page.SubmitSearchAsync("等待资源");
            mp.PendingResource.TrySetResult(Json(Array.Empty<object>()));
            await delayedSearch;
            Require(tabs.Visibility == Visibility.Visible, "迟到结果收起了来源分段栏");
            mp.PendingResource = null;

            quiet = Searches(mp.Paths);
            tabs.SelectedIndex = 0;
            await SettleAsync();
            Require(Searches(mp.Paths) == quiet, $"切回媒体库时自动发出了搜索：{string.Join(';', mp.Paths)}");
            Require(Get<Grid>(page, "EmbyContent").Visibility == Visibility.Visible
                && Get<Grid>(page, "ToolbarSurface").Visibility == Visibility.Collapsed, "切回媒体库没有换回媒体库面板");
            await page.SubmitSearchAsync("新词");
            Require(page.LoadedCount == 2 && page.ViewModel.SearchText == "新词", "切回媒体库后显式搜索没有结果");
            var pending = page.SearchTypingAsync("离页词");
            page.Release();
            await pending;
            Require(!fixture.Transport.Requests.Any(path => path.Contains(Uri.EscapeDataString("离页词"), StringComparison.Ordinal)), "离页后仍发出防抖搜索");
        });
    }

    private async Task PersistentSearchHeaderAsync(LibraryPage page)
    {
        var tabs = Get<Segmented>(page, "SourceTabs");
        var input = Get<AutoSuggestBox>(page, "SearchInput");
        var search = Get<Border>(page, "SearchSurface");
        var submit = Descendants(input).OfType<Button>().Single(button => button.Name == "QueryButton");
        foreach (var width in new[] { 1040, 360 })
        {
            await LayoutAtClientSizeAsync(page, width, 880);
            await UntilAsync(() => Math.Abs(page.ActualWidth - width) <= 1 && Math.Abs(_root.ActualHeight - 880) <= 1);
            tabs.SelectedIndex = 2;
            await LayoutAsync(page);
            var resources = page.MoviePilotResources
                ?? throw new InvalidOperationException("MP 资源来源没有创建面板");
            Require(tabs.Visibility == Visibility.Visible, $"{width} 宽帧的来源分段栏未显示");
            var expanded = search.ActualHeight;
            await page.SubmitSearchAsync("离线资源布局");
            Require(tabs.Visibility == Visibility.Visible, "资源搜索结束后来源分段栏消失");
            Require(Get<MoviePilotSitePicker>(resources, "SearchSitePicker").Visibility == Visibility.Collapsed,
                "资源结果上方仍有重复站点入口");
            resources.ViewModel.Browser.SetResults(Enumerable.Range(1, 6).Select(index => new ViewModels.MoviePilotResourceRow(
                new MoviePilotResource
                {
                    Title = $"离线资源 S01E{index:00} 1080p WEB-DL",
                    SiteName = "站点甲",
                    Seeders = 12,
                    Size = 2147483648,
                    Resolution = "1080p",
                    Seasons = [1],
                    Episodes = [index],
                    TorrentInfo = System.Text.Json.JsonSerializer.SerializeToElement(new { title = "fixture" })
                }, _ => Task.CompletedTask, _ => { })));
            resources.ViewModel.ShowEmptyNotice = false;
            await LayoutAsync(page);
            Require(tabs.Visibility == Visibility.Visible && Math.Abs(search.ActualHeight - expanded) <= 1,
                $"{width} 搜索结束改变了来源分段栏高度：before={expanded}, after={search.ActualHeight}");
            Require(submit.ActualWidth == 64 && submit.IsTabStop, "搜索按钮未加宽或键盘无法定位");
            RequireSearchSourceLayout(page, 2);
            var browser = Get<MoviePilotResourceBrowser>(resources, "Browser");
            var list = Get<ItemsView>(browser, "ResourceList");
            var resourceBox = Box(browser);
            Require(resourceBox.Top - Box(search).Bottom <= 16, "资源结果与搜索栏之间仍有过大空白");
            Require(Math.Abs(page.ActualWidth - width) <= 1, $"资源搜索实际宽度 {page.ActualWidth}，预期 {width}");
            await SaveProbeScreenAsync($"search-persistent-resources-{width}-screen.png");
            if (width == 360)
            {
                var complete = Descendants(list).OfType<Grid>().Where(card => card.Name == "ResourceCard" && card.ActualHeight > 0
                    && Box(card).Top >= Box(list).Top - 1 && Box(card).Bottom <= Box(list).Bottom + 1).ToArray();
                Require(complete.Length >= 3, $"360×880 应至少显示三张完整短卡，实际 {complete.Length}");
                foreach (var card in complete)
                    Require(Descendants(card).OfType<TextBlock>().Count(label => label.Visibility == Visibility.Visible
                        && label.Text.StartsWith("离线资源 S01E", StringComparison.Ordinal)) == 1, "卡片重复显示相同发布名");
            }
            Require(list.Focus(FocusState.Programmatic),
                "资源列表无法接收恢复前的焦点");
            var field = Descendants(input).OfType<TextBox>().First();
            Require(field.Focus(FocusState.Keyboard), "搜索栏无法通过键盘重新聚焦");
            await LayoutAsync(page);
            Require(tabs.Visibility == Visibility.Visible && search.ActualHeight >= expanded - 1,
                "重新聚焦搜索栏改变了来源分段栏");
            await SaveProbeScreenAsync($"search-focused-resources-{width}-screen.png");
            foreach (var source in new[] { 0, 1, 3, 2 })
            {
                tabs.SelectedIndex = source;
                await LayoutAsync(page);
                RequireSearchSourceLayout(page, source);
            }
        }
        tabs.SelectedIndex = 0;

        Rect Box(FrameworkElement element)
        {
            var origin = element.TransformToVisual(page).TransformPoint(default);
            return new Rect(origin, new Size(element.ActualWidth, element.ActualHeight));
        }
    }

    /// <summary>
    /// 只数搜索请求。来源目录 <c>media/source</c> 与站点目录不是搜索：换来源照旧会拉它们，把它们算进来
    /// 就量不出「换来源不替用户搜一次」。
    /// </summary>
    private static int Searches(IReadOnlyList<string> paths) => paths.Count(path =>
        !path.Contains("/stream", StringComparison.Ordinal) && (path.Contains("media/search", StringComparison.Ordinal)
        || path.Contains("search/title", StringComparison.Ordinal)
        || path.Contains("search/media/", StringComparison.Ordinal)));

    /// <summary>
    /// 从 <paramref name="from"/> 之后新增的媒体搜索请求。一次提交在 <c>media/search</c> 后面还要发一条
    /// <c>subscribe/</c> 读订阅状态（结果拿去标注已订阅），所以一次提交的最后一条路径不是媒体搜索；
    /// 量「这次提交用没用用户选的来源」只能看这一条。
    /// </summary>
    private static List<string> NewMediaSearches(IReadOnlyList<string> paths, int from) =>
        paths.Skip(from).Where(path => path.Contains("media/search?", StringComparison.Ordinal)).ToList();

    private sealed class SearchProbeServer : HttpMessageHandler
    {
        internal bool Offline { get; set; }
        internal object[]? MediaResults { get; set; }
        internal object[]? ResourceResults { get; set; }
        /// <summary>媒体库搜索同时搜订阅（2026-11-13）：这一页读到的那份订阅清单。</summary>
        internal object[]? Subscriptions { get; set; }
        internal List<string> Paths { get; } = [];
        internal TaskCompletionSource<HttpResponseMessage>? PendingResource { get; set; }
        internal TaskCompletionSource<HttpResponseMessage>? PendingRecommendation { get; set; }
        internal TaskCompletionSource<CancellationToken> RecommendationStarted { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal static HttpResponseMessage Sources() => Json(new[]
        {
            new { name = "TMDB", media_source = "themoviedb", media_types = new[] { "电影", "电视剧" } },
            new { name = "豆瓣", media_source = "douban", media_types = new[] { "电影", "电视剧" } }
        });
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Require(request.RequestUri!.Host == "moviepilot.invalid", "搜索探针拒绝真实网络");
            var path = request.RequestUri.PathAndQuery;
            Paths.Add(path);
            if (request.RequestUri.AbsolutePath.EndsWith("/stream", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
            if (Offline) throw new HttpRequestException("offline fixture");
            if (path.EndsWith("login/access-token", StringComparison.Ordinal)) return Task.FromResult(Json(new { access_token = "fixture-token" }));
            if (path.EndsWith("dashboard/system", StringComparison.Ordinal)) return Task.FromResult(Json(new { version = "fixture" }));
            if (PendingRecommendation is { } recommendation && request.Method == HttpMethod.Post
                && request.RequestUri.AbsolutePath.EndsWith("/search/recommend", StringComparison.Ordinal))
            {
                // 仅精确资源匿名夹具允许此请求。每轮先查空闲，再挂起生成，直至完成或离页。
                if (Paths.Count(p => p == path) % 2 == 1)
                    return Task.FromResult(Json(new { success = true, data = new { status = "idle" } }));
                RecommendationStarted.TrySetResult(cancellationToken);
                return recommendation.Task;
            }
            Require(request.Method == HttpMethod.Get, "搜索不应提交写请求");
            if (path.Contains("download/clients", StringComparison.Ordinal)) return Task.FromResult(Json(new[]
            {
                new { name = "qBittorrent" },
                new { name = "Transmission" }
            }));
            if (path.Contains("download/paths", StringComparison.Ordinal)) return Task.FromResult(Json(new[]
            {
                new { save_path = "/downloads" },
                new { save_path = "/downloads/anime" }
            }));
            if (request.RequestUri.AbsolutePath.TrimEnd('/').EndsWith("/subscribe", StringComparison.Ordinal))
                return Task.FromResult(Json(Subscriptions ?? Array.Empty<object>()));
            if (path.Contains("/site/", StringComparison.Ordinal)) return Task.FromResult(Json(new[]
            {
                new { id = 1, name = "站点甲", is_active = true },
                new { id = 2, name = "站点乙", is_active = true },
                new { id = 3, name = "站点丙 · 用于检查较长站点名称的显示", is_active = true },
                new { id = 4, name = "已停用站点", is_active = false }
            }));
            if (path.Contains("media/source", StringComparison.Ordinal)) return Task.FromResult(Sources());
            // 进入「MP 资源」来源时页面会预读网页端上次搜索的缓存；离线夹具没有缓存，回空快照。
            if (path.Contains("search/last", StringComparison.Ordinal))
                return Task.FromResult(Json(new { success = true, data = new { @params = new { }, results = Array.Empty<object>() } }));
            if (path.Contains("media/search?", StringComparison.Ordinal) && MediaResults is { } results) return Task.FromResult(Json(results));
            if (path.Contains("media/search?", StringComparison.Ordinal)) return Task.FromResult(Json(new[]
            { new { title = "测试电影", type = "电影", media_source = "themoviedb", media_id = "123", tmdb_id = 123 } }));
            if (path.Contains("search/title?", StringComparison.Ordinal) || path.Contains("search/media/", StringComparison.Ordinal))
                return PendingResource?.Task ?? Task.FromResult(Json(ResourceResults ?? Array.Empty<object>()));
            // 外壳自己的可用性轮询也会打到这台夹具（进树那一刻就开始）：正常答掉，别让它变成夹具异常。
            // 以前弹层开在第二扇窗里，轮询不经过这里；弹层搬进主窗（2026-12-04）之后就成了必答项。
            if (path.EndsWith("user/current", StringComparison.Ordinal))
                return Task.FromResult(Json(new { is_active = true, is_superuser = false }));
            if (path.EndsWith("system/global/user", StringComparison.Ordinal))
                return Task.FromResult(Json(new { AI_AGENT_ENABLE = false }));
            // 其余路径一律 404：夹具里抛异常会被外壳的 async void 轮询接成宿主崩溃（0xC000027B），
            // 而产品面对 404 本来就有自己的失败处理。
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }
    }
}
