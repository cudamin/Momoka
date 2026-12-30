using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Localization;

namespace Momoka.Shell.Views;

public sealed partial class LibraryPage
{
    /// <summary>宽屏下飞牛与 Plex 行内筛选面板的限宽；与居中工具栏同轴，窄窗回落为可用宽度。</summary>
    private const double InlineFilterPanelMaxWidth = 1040;

    private void ApplyAlphaResize()
    {
        // 页面要它显示（AlphaVisibility）与它自己因为窗口太矮整条收着是两回事：后者不该留空。
        var shown = ViewModel.AlphaVisibility == Visibility.Visible && Alpha.Drawn;
        var right = shown ? AlphaLaneLayout.Reserve : _storeInset ?? _lanePadding.Right;
        // 商店表格从滚动视口留白，让横向滚动经过的列始终留在字母栏左侧。
        var insetTable = _storeInset.HasValue && ViewModel.View == LibraryView.Table && !ViewModel.IsBrowseIndex;
        var wanted = new Thickness(_lanePadding.Left, _lanePadding.Top, insetTable ? 0 : right, _lanePadding.Bottom);
        var tableMargin = new Thickness(0, 0, insetTable ? right : 0, 0);
        if (!CardWall.Padding.Equals(wanted) || !TableScroll.Margin.Equals(tableMargin))
        {
            CardWall.Padding = wanted;
            TableScroll.Margin = tableMargin;
            RefreshWallMetrics();
        }
        ApplyAlphaAlignment();
    }

    private void ApplyAlphaAlignment()
    {
        var right = AlphaLaneLayout.RailRight(Alpha.Drawn && ViewModel.AlphaVisibility == Visibility.Visible, ViewModel.View,
            ViewModel.Section, TableScroll.ActualWidth - CardWall.Padding.Right, ViewModel.GridColumns, ViewModel.CellWidth, Alpha.RailRightInset);
        Alpha.Margin = new Thickness(0, _alphaMargin.Top, right, _alphaMargin.Bottom);
    }

    /// <summary>库详情与侧栏收藏的标题由外壳显示。分区、工具栏与搜索保留自己的版式。</summary>
    private void ApplyHeaderLayout()
    {
        if (_attaching) return;

        var width = HeaderLayout.ActualWidth;
        if (width <= 0) return;
        HeaderApplies++;

        var search = _request?.IsSearch == true;
        // 侧栏收藏是独立入口。IsFavoritesPage 指库内的收藏分区，仍需保留分区栏与原有行距。
        var globalFavorites = _request?.IsFavorites == true;
        var sectionLibrary = ViewModel.IsSectionLibrary;
        var folderDrillDown = ViewModel.IsFolderDrillDown;
        var detailLibrary = ViewModel.IsLibraryDetailPage;
        // 飞牛所有子页（库根、混合库、其他库与文件夹下钻）工具栏一律居中，不再按 2026-11-01 靠左上。
        var fnNas = ViewModel.UsesNativeLayout;
        // 飞牛库根与文件夹下钻页的页内标题都已收起（库名在标题栏，下钻页标题由面包屑承担），工具栏直接落第一行。
        var fnNasRoot = fnNas && !folderDrillDown && !search;
        // Jellyfin 的混合内容库根沿用网页端 list.html：没有分区签，工具条居中。文件夹下钻页标题仍由面包屑承担。
        var jellyfinList = ViewModel.UsesListLayoutPage;
        var contentPage = ViewModel.IsUpcomingPage || ViewModel.IsFavoritesPage;
        // 侧栏收藏与非分区库详情共用页头间距，标题收起后不留空行。
        var compactHeader = globalFavorites || (detailLibrary && !contentPage);
        // 截图整理仅保留 Emby/Jellyfin 继续观看的小标题与紧凑留白，其他页面沿用原版。
        var compactResume = !search && _request?.Row == HomeLayout.HomeRowTarget.Resume
            && ViewModel.SourceServerKind is MediaServerKind.Emby or MediaServerKind.Jellyfin;
        // 分区库（Emby／Jellyfin／飞牛）的头部有一批只在特定状态下出现的行：浏览分组、筛选条、状态条、
        // 搜索分类栏、飞牛的筛选面板。Grid 的 RowSpacing 连收起的行也照算，工具栏到封面因此空出 100 像素。
        // 这一档把这些间距改由元素自己的外边距表达：行收起就一个像素不占，显示时仍是原来的 12／16。
        // 文件夹下钻页同理：页内大标题收起，工具条是头部唯一的一行。Jellyfin list 页没有分区签，
        // 也不该被 Grid 里那两行空位撑出百来像素的空白，所以同样改由外边距控制。
        var headerByMargin = fnNasRoot || (sectionLibrary && !contentPage) || folderDrillDown || jellyfinList || compactResume || compactHeader;
        var contentGap = new Thickness(0, compactResume ? 28 : 20, 0, 0);
        var pageMargin = (Thickness)Application.Current.Resources["EgPageMargin"];
        // 顶部 32 DIP 供原生窗口按钮使用，再留 8 DIP；去掉搜索标题后内容仍整体上移。
        pageMargin = search ? new Thickness(pageMargin.Left, 40, pageMargin.Right, pageMargin.Bottom)
            : sectionLibrary || fnNasRoot || folderDrillDown || jellyfinList || compactHeader ? new Thickness(20) : pageMargin;
        var storeInset = StoreContentInset;
        PageRoot.Margin = storeInset is double inset ? new Thickness(inset, pageMargin.Top, inset, pageMargin.Bottom) : pageMargin;
        PageRoot.RowSpacing = search ? 0 : contentPage ? 4 : headerByMargin ? 0 : 20;
        HeaderGrid.RowSpacing = search || contentPage || headerByMargin ? 0 : 16;
        HeaderLayout.RowSpacing = search || headerByMargin ? 0 : sectionLibrary ? 12 : 20;
        ((Grid)UpcomingScroll.Parent).RowSpacing = search || contentPage || headerByMargin ? 0 : 16;
        // 结果滚动条伸到右沿，分类栏仍在页面中线。窄窗向两侧借用留白，保留全部分类。
        var compactCategories = width < 408;
        var bleed = compactCategories ? 24 : 0;
        SearchCategoriesScroll.Margin = search ? new Thickness(-bleed, 0, PageRoot.Margin.Right - bleed, 4) : new Thickness(0);
        // PageRoot 已经留出一部分顶距，分区栏只补齐到各库共用的页头位置。
        var headerMargin = (Thickness)Application.Current.Resources["EgLibraryHeaderMargin"];
        var toolbarGap = (double)Application.Current.Resources["EgLibraryToolbarGap"];
        LibrarySectionsSurface.Margin = headerByMargin ? new Thickness(0, Math.Max(0, headerMargin.Top - PageRoot.Margin.Top), 0, 0) : new Thickness(0);
        ToolbarSurface.Margin = headerByMargin ? new Thickness(0, toolbarGap, 0, 0) : new Thickness(0);
        LibraryBrowseGroup.Margin = headerByMargin ? new Thickness(0, 12, 0, 0) : new Thickness(0);
        LibraryFilterChips.Margin = headerByMargin ? new Thickness(0, 16, 0, 0) : new Thickness(0);
        // 飞牛与 Plex 的行内筛选面板也在头部那一列里，各有自己的 4 像素下边距；展开时补 16 上边距，
        // 收起时整行不占位置。
        FnNasFilterPanel.Margin = PlexFilterPanel.Margin = headerByMargin ? new Thickness(0, 16, 0, 4) : new Thickness(0, 0, 0, 4);
        // 搜索页没有标题和外卡；间距放在可见内容上，收起状态行不会留下空槽。
        var searchGap = search ? new Thickness(0, 8, 0, 0) : new Thickness(0);
        var contentMargin = headerByMargin ? contentGap : searchGap;
        // 与详情页一样，滚动视口一直铺到页面右沿；安全留白由滚动内容提供。
        EmbyContent.Margin = new Thickness(0, contentMargin.Top, -PageRoot.Margin.Right, contentMargin.Bottom);
        ApplyResultInsets(storeInset);
        ApplySearchPanelMargins(searchGap);
        LibraryNoticeBar.Margin = compactResume ? new Thickness(0, 12, 0, 0)
            : headerByMargin ? contentGap : searchGap;
        // 文件夹下钻页的面包屑已经写着「媒体库 > 文件夹名」，网页端 list.html 也把这一行放在顶栏里，
        // 页内不再重复一道大标题；搜索页标题收起，媒体库详情页的库名外借给外壳标题栏，页内标题行连同
        // 右侧空位整行收起。标题收起后下面的内容自然上移，不留下空槽。
        LibraryTitle.Visibility = search || folderDrillDown || detailLibrary || globalFavorites ? Visibility.Collapsed : Visibility.Visible;
        // 库页左上角标题一律是 Emby 媒体库那一档（2026-11-12 用户令：参考 emby 媒体库左上角标题的大小，
        // 统一其他库左上角标题的大小）。从前分类库、飞牛库根、Jellyfin list 与继续观看会落到分区库那一档
        // （36 → 20，2026-11-01 用户令），同一个库名在不同页面大小不一。档位只由 EgPageTitleStyle 决定，
        // 页面差异仍由下面的间距与对齐表达。
        LibraryTitle.Style = (Style)Application.Current.Resources["EgPageTitleStyle"];
        LibrarySectionsSurface.MaxWidth = width;
        LibrarySectionsSurface.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetRow(LibrarySectionsSurface, 1);
        Grid.SetColumn(LibrarySectionsSurface, 0);
        Grid.SetColumnSpan(LibrarySectionsSurface, 2);
        var centerToolbar = globalFavorites || fnNas || sectionLibrary || folderDrillDown || jellyfinList;
        ToolbarSurface.HorizontalAlignment = search ? HorizontalAlignment.Right
            : centerToolbar ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        Toolbar.CenterRows = centerToolbar;
        // 飞牛排序主键在药丸拆分后只占左半，右半留给独立可聚焦的方向按钮；非飞牛仍是整颗圆角药丸。
        SortButton.Padding = fnNas ? new Thickness(12, 0, 4, 0) : new Thickness(12, 0, 12, 0);
        SortButton.CornerRadius = fnNas ? new CornerRadius(16, 0, 0, 16)
            : (CornerRadius)Application.Current.Resources["EgSegmentedTrackCornerRadius"];
        Grid.SetRow(SearchSurface, search ? 0 : 1);
        Grid.SetRow(LibraryTitle, 0);
        Grid.SetColumnSpan(LibraryTitle, search ? 1 : 2);
        Grid.SetRow(ToolbarSurface, search || folderDrillDown ? 0 : fnNas ? 1 : sectionLibrary ? 2 : 1);
        LibraryTitle.MaxWidth = width;
        ToolbarSurface.MaxWidth = width;
        // 两块行内筛选面板与居中工具栏同轴：宽屏限宽 1040 居中，窄窗铺满可用宽度。
        FnNasFilterPanel.Width = PlexFilterPanel.Width = Math.Min(InlineFilterPanelMaxWidth, width);
        if (!search) return;

        var formWidth = Math.Min(900, width);
        SourceTabs.Visibility = ViewModel.MoviePilotTabsVisibility;
        // 资源与字幕两格都要站点入口：字幕接口同样按站点范围搜（2026-11-23 用户令「搜索字幕也要能选站点」）。
        SearchSitePicker.Visibility = SearchSource is 2 or 3 && SearchSourceAvailable ? Visibility.Visible : Visibility.Collapsed;
        SearchSitePicker.MaxWidth = formWidth < 520 ? 108 : 180;
        SearchSitePicker.SetCompact(SearchSitePicker.MaxWidth);
        var sites = SearchSitePicker.Visibility == Visibility.Visible ? SearchSitePicker.MaxWidth + 6 : 0;
        SearchInput.PlaceholderText = SearchHeaderText.Placeholder(SearchSource,
            ViewModel.ExtendedSearchCategoriesVisibility == Visibility.Visible, formWidth - sites);
        var padding = (Thickness)Application.Current.Resources["EgPageTabPadding"];
        var categoryPadding = compactCategories ? new Thickness(6, padding.Top, 6, padding.Bottom) : padding;
        foreach (var category in SearchCategories.Items) category.Padding = categoryPadding;
        SearchSurface.Margin = new Thickness(0, 8, 0, 0);
        SearchSurface.Width = formWidth;
        SearchSurface.MaxWidth = width;
        SearchEntry.Width = formWidth;
        // 间距放在可见来源栏上；第3行站点入口收起后不能留下 Grid 的额外行距。
        SearchForm.RowSpacing = 0;
        SourceTabs.Margin = SourceTabs.Visibility == Visibility.Visible
            ? new Thickness(0, 8, 0, 0) : new Thickness(0);
        SourceTabs.Width = Math.Min(600, formWidth);
        var visibleTabs = SourceTabs.Items.OfType<CommunityToolkit.WinUI.Controls.SegmentedItem>()
            .Where(item => item.Visibility == Visibility.Visible).ToArray();
        var tabWidth = Math.Max(0, (SourceTabs.Width - 14) / Math.Max(1, visibleTabs.Length));
        // 英文窄档把 AniBT 富余的宽度分给 Subscribe，保留全部五个命中区。
        var extra = UiText.Language == UiLanguages.English ? Math.Clamp(66 - tabWidth, 0, 12) : 0;
        var horizontalPadding = formWidth < 600 ? 2 : padding.Left;
        foreach (var item in visibleTabs)
        {
            var index = SourceTabs.Items.IndexOf(item);
            item.Width = item.MaxWidth = Math.Max(0, tabWidth + (index == 1 ? extra : index == 4 ? -extra : 0));
            item.Padding = new Thickness(horizontalPadding, padding.Top, horizontalPadding, padding.Bottom);
            if (item.Content is TextBlock label)
            {
                label.MaxWidth = Math.Max(0, item.MaxWidth - horizontalPadding * 2);
                label.Text = SearchHeaderText.Label(index, formWidth);
            }
        }
    }

    /// <summary>搜索页各段共用的内容边距；只拨已经建出来的面板。</summary>
    private void ApplySearchPanelMargins(Thickness margin)
    {
        margin = new Thickness(margin.Left, margin.Top, -PageRoot.Margin.Right, margin.Bottom);
        ResourceSearchHost.Margin = margin;
        if (_moviePilotPanel is { } moviePilot) moviePilot.Margin = margin;
        if (_moviePilotResources is { } resources) resources.Margin = margin;
        if (_moviePilotSubtitles is { } subtitles) subtitles.Margin = margin;
        if (_aniBtPanel is { } aniBt) aniBt.Margin = margin;
    }

    private double? StoreContentInset => _request?.IsSearch != true
        ? StorePageLayout.HorizontalInset(XamlRoot?.Size.Width ?? ActualWidth)
        : null;

    private void ApplyResultInsets(double? inset)
    {
        if (_storeInset == inset) return;
        _storeInset = inset;

        var right = inset ?? _lanePadding.Right;
        var groupsMargin = new Thickness(0, 0, right, UpcomingGroups.Margin.Bottom);
        RecommendedRows.Margin = FavoritesGroups.Margin = UpcomingGroups.Margin = groupsMargin;
        LibraryBatchSurface.Margin = new Thickness(0, 0, inset ?? 0, 0);
        UpcomingLoadingPanel.Margin = UpcomingRetryButton.Margin = LibraryBatchSurface.Margin;
        var emptyMargin = LibraryEmptyPanel.Margin;
        LibraryEmptyPanel.Margin = new Thickness(emptyMargin.Left, emptyMargin.Top,
            emptyMargin.Left + (inset ?? 0), emptyMargin.Bottom);
        ApplyAlphaResize();
        ResizeUpcomingGroups();
        ResizeFavoriteGroups();
    }

    private void ResizeUpcomingGroups() => ViewModel.ResizeUpcoming(UpcomingScroll.ActualWidth - UpcomingGroups.Margin.Right);

    private void ResizeFavoriteGroups() => ViewModel.ResizeFavorites(FavoritesScroll.ActualWidth - FavoritesGroups.Margin.Right);
}
