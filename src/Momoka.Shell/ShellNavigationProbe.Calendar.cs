using System.Diagnostics;
using System.Globalization;
using System.Net;
using CommunityToolkit.WinUI.Controls;
using Momoka.Configuration;
using Momoka.Shell.Localization;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.UI.ViewManagement;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotCalendarAsync()
    {
        var originalTheme = ThemeHost.Current;
        using var originalAnimations = new ProbeMotionScope();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var month = MoviePilotCalendarLayout.Month(today);
        var first = MoviePilotCalendarLayout.Window(month).Start;
        using var moviePilot = new CalendarMoviePilotProbeServer(month, await FixtureImageAsync(96, 144));
        using var aniBt = new CalendarAniBtProbeServer(today);
        using var fixture = CreateFixture(moviePilot, aniBt);
        fixture.Settings.Ui.AnimationsEnabled = false;
        await fixture.SelectAsync();
        await ConnectMoviePilotAsync(fixture);
        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        Field(shell, "_window", _window);
        _root.Children.Add(shell);
        var navigationCompleted = false;
        try
        {
            HomeMotion.ApplyPreference(false);
            await LayoutAtClientSizeAsync(shell, 1240, 760);
            await (Task)Call(shell, "EnterShellAsync")!;
            await UntilAsync(() => shell.ActiveContentReady);
            var sidebar = Get<NavigationView>(shell, "Sidebar");
            sidebar.IsPaneOpen = true;
            await LayoutAsync(shell);
            var entry = Get<NavigationViewItem>(shell, "SidebarMoviePilotCalendar");
            Require(entry.Visibility == Visibility.Visible, "匿名来源均可用时侧栏没有日历");
            SelectSidebarItem(entry);
            await UntilAsync(() => shell.Pages.Content is MoviePilotCalendarPage && moviePilot.InitialRead.Task.IsCompleted);
            navigationCompleted = true;
            var page = (MoviePilotCalendarPage)shell.Pages.Content;
            await LayoutAsync(page);
            var appTitle = Get<TextBlock>(shell, "AppTitleLabel");
            Require(appTitle.Visibility == Visibility.Visible && appTitle.Text == entry.Content as string
                && appTitle.ActualWidth > 0 && !appTitle.IsTextTrimmed, "日历入口没有同步左上角标题");
            var scroll = Get<ScrollViewer>(page, "CalendarScroll");
            var grid = Get<Grid>(page, "MonthGrid");
            var title = Get<TextBlock>(page, "MonthTitle");
            var notice = Get<InfoBar>(page, "CalendarNotice");
            var crowdedDate = month;
            Require(page.ViewModel.Busy && !notice.IsOpen && !CalendarCards(grid).Any(), "日历在首次响应前未处于独立的加载状态");
            RequireCalendarGrid(grid, scroll, first);
            await SaveProbeScreenAsync("calendar-loading-screen.png");

            var watch = Stopwatch.StartNew();
            moviePilot.InitialReply.TrySetResult(true);
            await UntilAsync(() => moviePilot.StatisticsRead.Task.IsCompleted);
            await UntilAsync(() => CalendarCards(grid).Count() == 6);
            var firstContentMs = watch.ElapsedMilliseconds;
            await UntilAsync(() => moviePilot.PosterReads == 1);
            Require(page.ViewModel.Busy && !moviePilot.StatisticsReply.Task.IsCompleted &&
                !moviePilot.PosterReply.Task.IsCompleted,
                "首屏安排没有独立于分集统计和封面发布");
            moviePilot.StatisticsReply.TrySetResult(true);
            await UntilAsync(() => !page.ViewModel.Busy && !notice.IsOpen);
            await LayoutAsync(page);
            var firstDay = CalendarDay(grid, first);
            var crowdedDay = CalendarDay(grid, crowdedDate);
            Require(CalendarCards(crowdedDay).Count() == 5, "拥挤日期没有先保留五条安排");
            var establishedTitle = title.Text;
            Require(!string.IsNullOrWhiteSpace(establishedTitle) &&
                AutomationProperties.GetHeadingLevel(title) == AutomationHeadingLevel.Level1,
                "月份标题没有显示或未标为一级标题");
            var seriesCard = CalendarCards(crowdedDay).Single(card =>
                Get<TextBlock>(card, "EventTitle").Text == "01 · 匿名剧集");
            var posterImage = Get<Image>(seriesCard, "PosterImage");
            await CheckDelayedArtworkAsync(posterImage, () => moviePilot.PosterReply.TrySetResult(true), page, "calendar-disabled");
            Require(posterImage.Opacity == 1 && posterImage.Source is not null, "日历异步剧照未完整落定");
            var peerName = FrameworkElementAutomationPeer.CreatePeerForElement(seriesCard)?.GetName();
            Require(peerName?.Contains("匿名剧集", StringComparison.Ordinal) == true,
                "日历卡片没有实际读屏名称");
            var library = Get<TextBlock>(seriesCard, "LibraryText");
            Require(library.Visibility == Visibility.Visible &&
                library.Text.StartsWith(UiText.Translate("已入库"), StringComparison.Ordinal) &&
                library.Text.Contains("1/1", StringComparison.Ordinal),
                "首屏后的分集统计没有回填实际卡片");
            Require(moviePilot.StatisticsReads == 1 && moviePilot.PosterReads == 1,
                "同订阅或同地址被重复读取");

            var moreId = "MoviePilotCalendarMore" + crowdedDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            var more = Descendants(crowdedDay).OfType<Button>()
                .Single(button => AutomationProperties.GetAutomationId(button) == moreId);
            var moreLabel = FrameworkElementAutomationPeer.CreatePeerForElement(more)?.GetName();
            Require(!string.IsNullOrWhiteSpace(moreLabel), "展开按钮缺少可读名称");
            var expansionReads = new List<string>();
            var expansionStage = "聚焦前";
            var scrollIntermediate = false;
            void RecordExpansion(string action)
            {
                var box = Bounds(more, scroll);
                expansionReads.Add($"{expansionStage}/{action}: offset={scroll.VerticalOffset:0.###}, "
                    + $"extent={scroll.ExtentHeight:0.###}, viewport={scroll.ViewportHeight:0.###}, "
                    + $"button={box.Top:0.###}..{box.Bottom:0.###}, focus={more.FocusState}, "
                    + $"sameFirst={ReferenceEquals(firstDay, CalendarDay(grid, first))}, "
                    + $"sameCrowded={ReferenceEquals(crowdedDay, CalendarDay(grid, crowdedDate))}, "
                    + $"cards={CalendarCards(crowdedDay).Count()}, intermediate={scrollIntermediate}");
            }
            void OnExpansionViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
            {
                scrollIntermediate = args.IsIntermediate;
                RecordExpansion("ViewChanged");
            }
            async Task SettleCalendarExpansionAsync(string stage)
            {
                expansionStage = stage;
                await ProbeLayoutStability.WaitAsync(() =>
                {
                    page.UpdateLayout();
                    var box = Bounds(more, scroll);
                    return new(page.XamlRoot is not null && scroll.ViewportHeight > 0 && !scrollIntermediate,
                        [scroll.VerticalOffset, scroll.ExtentHeight, scroll.ViewportHeight,
                            grid.ActualHeight, box.Top, box.Height]);
                }, () => Task.Delay(25), "日历" + stage);
                RecordExpansion("已稳定");
            }
            scroll.ViewChanged += OnExpansionViewChanged;
            try
            {
                RecordExpansion("开始");
                Require(more.Focus(FocusState.Keyboard), "超过五条时不能使用键盘定位展开按钮");
                more.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                await LayoutAsync(page);
                await SettleCalendarExpansionAsync("展开前");
                var offset = scroll.VerticalOffset;
                expansionStage = "展开调用";
                InvokeCalendarButton(more);
                await UntilAsync(() => CalendarCards(crowdedDay).Count() == 6);
                await LayoutAsync(page);
                await SettleCalendarExpansionAsync("展开后");
                Require(Math.Abs(scroll.VerticalOffset - offset) < 2 && ReferenceEquals(firstDay, CalendarDay(grid, first)),
                    $"展开日期时重建空日格或跳动滚动位置：offset={offset:0.###}->{scroll.VerticalOffset:0.###}, "
                        + $"sameFirst={ReferenceEquals(firstDay, CalendarDay(grid, first))}, "
                        + $"sameCrowded={ReferenceEquals(crowdedDay, CalendarDay(grid, crowdedDate))}");
                Require(FrameworkElementAutomationPeer.CreatePeerForElement(more)?.GetName() != moreLabel,
                    "展开后可访问名称没有变为收起");
                Require(ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), more), "原格展开后丢失键盘焦点");
                expansionStage = "收起调用";
                InvokeCalendarButton(more);
                await UntilAsync(() => CalendarCards(crowdedDay).Count() == 5);
                await LayoutAsync(page);
                await SettleCalendarExpansionAsync("收起后");
                await CheckExtraCardsAsync(page, crowdedDay, more, scroll);
            }
            finally
            {
                scroll.ViewChanged -= OnExpansionViewChanged;
                await File.WriteAllLinesAsync(Path.Combine(_options.Paths.LogDirectory,
                    "calendar-expansion-observations.txt"), expansionReads);
            }
            await ScrollProbeAsync(scroll, 0);
            // 2026-12-11 用户令：去掉日期上的圆形背景，改为对应日期背景变色。
            var markedDay = CalendarDay(grid, today);
            var markedText = Descendants(markedDay).OfType<TextBlock>()
                .Single(text => AutomationProperties.GetHeadingLevel(text) == AutomationHeadingLevel.Level2);
            var highContrast = new AccessibilitySettings().HighContrast;
            Require(markedText.Parent is Border badge && badge.Background is null && badge.CornerRadius == new CornerRadius(0),
                "今天日期仍套着圆形徽标");
            // 设置卡同一层底色：透明效果开启时是深色 5%／浅色 70% 白，关掉时落回同主题的次面实色。
            var cardVeil = ThemeHost.TransparencyEnabled
                ? (ThemeHost.Current.IsDark
                    ? Windows.UI.Color.FromArgb(0x0D, 255, 255, 255)
                    : Windows.UI.Color.FromArgb(0xB3, 255, 255, 255))
                : ThemeHost.ToColor(ThemeHost.Current.Colors.SurfaceAlt);
            Require(grid.Children.OfType<Border>().Count(day => day.Background is not null) == 1
                && markedDay.Background is SolidColorBrush mark
                && (highContrast || mark.Color == cardVeil),
                "今天没有改用设置卡底色标记");
            Require(markedText.Foreground is SolidColorBrush ink
                && (highContrast || ink.Color == ThemeHost.ToColor(ThemeHost.Current.Colors.AccentHover)),
                "今天日期文字没有换成强调色");
            var markerFrame = markedText.Parent as Border;
            await File.WriteAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "calendar-today-marker.txt"),
                $"主题={ThemeHost.Current.Id}；今天格底色={(markedDay.Background as SolidColorBrush)?.Color.ToString() ?? "无"}；"
                + $"期望设置卡底={cardVeil}；透明效果={(ThemeHost.TransparencyEnabled ? "开" : "关")}；"
                + $"日期文字={(markedText.Foreground as SolidColorBrush)?.Color.ToString() ?? "无"}；"
                + $"角色强调字={ThemeHost.ToColor(ThemeHost.Current.Colors.AccentHover)}；"
                + $"日期底框={((markerFrame?.Background is null) ? "无" : "有")}；圆角={markerFrame?.CornerRadius}\n");

            // 并排侧栏下卡片最窄。低于 641 DIP 后侧栏叠在页面上，月份网格反而重新变宽。
            var next = Get<Button>(page, "NextMonth");
            var sources = Get<Segmented>(page, "CalendarSources");
            var filters = Get<Segmented>(page, "MediaType");
            var seriesOption = Get<SegmentedItem>(page, "SeriesMedia");
            var aniBtOption = Get<SegmentedItem>(page, "AniBtCalendarSource");
            foreach (var width in new[] { 1240, 760, 700, 600, 440, 1240 })
            {
                var height = width <= 600 ? 560 : 760;
                await LayoutAtClientSizeAsync(page, width, height);
                Require(Math.Abs(_root.ActualWidth - width) < 2 && Math.Abs(_root.ActualHeight - height) < 2,
                    $"日历客户区未到达 {width}×{height} DIP，实际 {_root.ActualWidth:0.#}×{_root.ActualHeight:0.#}");
                if (width <= 600)
                    Require(sidebar.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftMinimal && Math.Abs(page.ActualWidth - width) < 2,
                        $"{width} DIP 窗口未进入覆盖抽屉布局，侧栏 {sidebar.PaneDisplayMode}，日历宽 {page.ActualWidth:0.#}");
                RequireCalendarGrid(grid, scroll, first);
                RequireCalendarControlFits(page, title);
                RequireCalendarControlFits(page, next);
                RequireCalendarControlFits(page, sources);
                RequireCalendarControlFits(page, filters);
                RequireSegmentedTabs(sources, 0);
                RequireSegmentedTabs(filters, 0);
                Require(Get<TextBlock>(seriesCard, "EventTitle").ActualWidth > 0 &&
                    ReferenceEquals(seriesCard, CalendarCards(crowdedDay).First()), "缩放没有保留实际卡片或标题被挤没");
                var compact = seriesCard.ActualWidth < MoviePilotCalendarLayout.TextOnlyCardWidth;
                var expectedVisibility = compact ? Visibility.Collapsed : Visibility.Visible;
                var posterVisibility = Get<Border>(seriesCard, "PosterFrame").Visibility;
                Require((width is 700 or 440 ? compact : width == 760 || !compact)
                    && posterVisibility == expectedVisibility && library.Visibility == expectedVisibility
                    && AutomationProperties.GetName(seriesCard).Contains("1/1", StringComparison.Ordinal),
                    $"{width} DIP 窗口，卡宽 {seriesCard.ActualWidth:0.0}，海报 {posterVisibility}，入库 {library.Visibility}：极窄布局或完整可访问名称错误");
                if (width != 1240) await SaveProbeScreenAsync($"calendar-{width}-screen.png");
            }

            // 小窗会自动收起侧栏，600 DIP 的客户区有时比 760 DIP 留给月历的空间更宽。
            // 单独限制页面宽度，让同一张卡实际跨过纯文字断点，再确认恢复。
            page.MaxWidth = 380;
            await LayoutAsync(page);
            RequireCalendarGrid(grid, scroll, first);
            Require(seriesCard.ActualWidth < MoviePilotCalendarLayout.TextOnlyCardWidth
                && Get<Border>(seriesCard, "PosterFrame").Visibility == Visibility.Collapsed
                && library.Visibility == Visibility.Collapsed && AutomationProperties.GetName(seriesCard).Contains("1/1", StringComparison.Ordinal),
                "极窄日期格没有给片名让出宽度或丢失入库读数");
            page.ClearValue(FrameworkElement.MaxWidthProperty);
            await LayoutAsync(page);
            Require(Get<Border>(seriesCard, "PosterFrame").Visibility == Visibility.Visible && library.Visibility == Visibility.Visible,
                "放宽日期格后未恢复海报和入库读数");

            foreach (var theme in UiThemes.All)
            {
                ThemeHost.Apply(theme);
                await LayoutAsync(page);
                RequireCalendarGrid(grid, scroll, first);
                var actualTheme = ThemeHost.Current;
                RequireSegmentedTabs(sources, 0);
                RequireSegmentedTabs(filters, 0);
                if (!new AccessibilitySettings().HighContrast)
                    Require(title.Foreground is SolidColorBrush color && color.Color == ThemeHost.ToColor(actualTheme.Colors.Text),
                        $"日历月份的文字未跟随 {actualTheme.Id} 主题");
                await SaveProbeScreenAsync($"calendar-theme-{actualTheme.Id}-screen.png");
            }
            var menu = (MenuFlyout)page.ContextFlyout;
            async Task InvokeMenuAsync(string name, bool capture = false)
            {
                var item = menu.Items.OfType<MenuFlyoutItem>().Single(entry => entry.Name == name);
                var topMost = _window!.TopMost;
                try
                {
                    _window.TopMost = true;
                    menu.ShowAt(scroll, new Windows.Foundation.Point(140, 160));
                    await UntilAsync(() => item.IsLoaded && item.IsEnabled && item.ActualWidth > 0);
                    if (capture)
                    {
                        var popup = OpenMenuPopup();
                        await SaveProbeScreenAsync("calendar-refresh-menu-screen.png", popup);
                        Require(item.IsLoaded && menu.IsOpen && popup.IsOpen, "日历菜单在截图前已关闭");
                    }
                    new MenuFlyoutItemAutomationPeer(item).Invoke();
                }
                finally
                {
                    menu.Hide();
                    _window.TopMost = topMost;
                }
                await UntilAsync(() => !menu.IsOpen && !item.IsLoaded);
            }
            await InvokeMenuAsync("CurrentMonth");
            var todayCell = CalendarDay(grid, today);
            await UntilAsync(() =>
            {
                var box = Bounds(todayCell, scroll);
                return box.Top < scroll.ViewportHeight && box.Bottom > 0;
            });
            Require(moviePilot.CalendarReads == 1 && AutomationProperties.GetName(todayCell)
                .Contains(today.ToString("D", CultureInfo.GetCultureInfo(UiText.Language)), StringComparison.Ordinal),
                "同月回到今天重新请求了日历，或当天缺少完整日期");
            await SaveProbeScreenAsync("calendar-today-screen.png");
            await ScrollProbeAsync(scroll, 0);
            Require(FrameworkElementAutomationPeer.CreatePeerForElement(next)?.GetName() is { Length: > 0 }
                && next.Focus(FocusState.Keyboard) && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), next),
                "翻月按钮没有辅助功能名称或键盘焦点");
            await SaveProbeScreenAsync("calendar-keyboard-focus-screen.png");

            SelectCalendarOption(filters, seriesOption);
            await UntilAsync(() => ReferenceEquals(filters.SelectedItem, seriesOption) && CalendarCards(grid).Count() == 1);
            Require(moviePilot.CalendarReads == 1, "电影/剧集筛选重新读取了日历");
            await LayoutAsync(page);
            RequireSegmentedTabs(filters, 2);
            await SaveProbeScreenAsync("calendar-series-screen.png");
            SelectCalendarOption(filters, Get<SegmentedItem>(page, "AllMedia"));
            await UntilAsync(() => CalendarCards(grid).Count() == 6);
            SelectCalendarOption(sources, aniBtOption);
            await UntilAsync(() => ReferenceEquals(sources.SelectedItem, aniBtOption) && !page.ViewModel.Busy && CalendarCards(grid).Count() == 1);
            Require(Get<TextBlock>(CalendarCards(grid).Single(), "EventTitle").Text == "匿名 AniBT 首播" && aniBt.Reads > 0,
                "切换 AniBT 后未展示真实来源的匿名数据");
            await LayoutAsync(page);
            RequireSegmentedTabs(sources, 1);
            RequireSegmentedTabs(filters, 0);
            await SaveProbeScreenAsync("calendar-anibt-screen.png");
            var mpOption = Get<SegmentedItem>(page, "MoviePilotCalendarSource");
            HomeMotion.ApplyPreference(true);
            foreach (var mode in new[] { "still", "interrupt", "moving" })
            {
                if (mode != "still")
                {
                    SelectCalendarOption(sources, aniBtOption);
                    await UntilAsync(() => ReferenceEquals(sources.SelectedItem, aniBtOption) && !page.ViewModel.Busy && CalendarCards(grid).Count() == 1);
                }
                var reads = moviePilot.PosterReads;
                var reply = moviePilot.HoldPosters();
                SelectCalendarOption(sources, mpOption);
                await UntilAsync(() => ReferenceEquals(sources.SelectedItem, mpOption) && !page.ViewModel.Busy
                    && CalendarCards(grid).Count() == 6 && moviePilot.PosterReads > reads && HomeMotion.CurrentBoard(grid) is null);
                await ScrollProbeAsync(scroll, 0);
                await LayoutAsync(page);
                await Task.Delay((int)HoverScrollGate.ScrollSnapWindowMs + 40);
                var target = CalendarCards(CalendarDay(grid, crowdedDate)).Single(card =>
                    Get<TextBlock>(card, "EventTitle").Text == "01 · 匿名剧集");
                var image = Get<Image>(target, "PosterImage");
                if (mode == "still")
                    await CheckDelayedArtworkAsync(image, () => reply.TrySetResult(true), page, "calendar-still");
                else
                    await CheckCalendarScrollAsync(image, scroll, reply, mode == "interrupt");
                Require(moviePilot.PosterReads == reads + 1, "同一地址的日历图片没有合并请求");
            }
            HomeMotion.ApplyPreference(false);

            // 跨两个月查旧结果不能回填。旧响应在新空月布局完成之后才送回，故意不遵从取消。
            InvokeCalendarButton(next);
            await UntilAsync(() => moviePilot.StaleRead.Task.IsCompleted && page.ViewModel.Busy);
            InvokeCalendarButton(next);
            await UntilAsync(() => !page.ViewModel.Busy && page.ViewModel.Month == month.AddMonths(2));
            Require(CalendarCards(grid).Count() == 0 && !notice.IsOpen &&
                Get<TextBlock>(page, "MonthSummary").Text == UiText.Translate("本月暂无符合条件的播出安排。"),
                "空月没有清晰的独立空态");
            moviePilot.StaleReply.TrySetResult(true);
            await moviePilot.StaleReturned.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await LayoutAsync(page);
            Require(page.ViewModel.Month == month.AddMonths(2) && !notice.IsOpen && !CalendarCards(grid).Any(), "迟到结果覆盖了后选月份");
            await SaveProbeScreenAsync("calendar-empty-screen.png");

            // 403 的匿名正文有哨兵，验证页内不泄出响应内容；随后从实际 InfoBar 重试。
            moviePilot.ForbidNext();
            InvokeCalendarButton(Get<Button>(page, "PreviousMonth"));
            await UntilAsync(() => notice.IsOpen);
            var retry = Get<Button>(page, "RetryCalendar");
            Require(!page.ViewModel.Busy && notice.Severity == InfoBarSeverity.Error &&
                ReferenceEquals(notice.ActionButton, retry) && retry.Visibility == Visibility.Visible &&
                !notice.Message.Contains(CalendarMoviePilotProbeServer.SensitiveBody, StringComparison.Ordinal), "失败提示缺少恢复入口、仍在加载或包含原始响应");
            await SaveProbeScreenAsync("calendar-retry-screen.png");
            var requestsBeforeRetry = moviePilot.CalendarReads;
            InvokeCalendarButton(retry);
            await UntilAsync(() => !page.ViewModel.Busy && !notice.IsOpen && CalendarCards(grid).Any());
            Require(moviePilot.CalendarReads == requestsBeforeRetry + 1, "就地重试没有发出一趟新的读取");
            await InvokeMenuAsync("CurrentMonth");
            await UntilAsync(() => page.ViewModel.Month == month && !page.ViewModel.Busy && CalendarCards(grid).Count() == 6);
            Require(title.Text == establishedTitle, "返回今天未恢复原月份");
            await LayoutAsync(page);
            await moviePilot.PrepareDensityAsync();
            var requestsBeforeRefresh = moviePilot.CalendarReads;
            var refresh = menu.Items.OfType<MenuFlyoutItem>().Single(item => item.Name == "RefreshCalendar");
            Require(!page.KeyboardAccelerators.Any(key => key.IsEnabled && key.Key == Windows.System.VirtualKey.F5)
                && refresh.IsEnabled && refresh.KeyboardAcceleratorTextOverride == "F5", "日历刷新提示未更新或仍重复注册 F5");
            await InvokeMenuAsync("RefreshCalendar", capture: true);
            await UntilAsync(() => moviePilot.CalendarReads == requestsBeforeRefresh + 1 && !page.ViewModel.Busy && !notice.IsOpen);

            await MeasureCalendarAsync(page, grid, scroll, first);
            Require(appTitle.Text == entry.Content as string, "切源、翻月、刷新后日历标题栏丢失");

            var scale = page.XamlRoot.RasterizationScale;
            InvokeCalendarButton(Get<Button>(shell, "BackButton"));
            await UntilAsync(() => shell.CurrentTag == "home" && shell.ActiveContentReady);
            await LayoutAsync(shell);
            Require(appTitle.Text == "Momoka", "离开日历返回主页后未恢复标题栏应用名");
            await SaveProbeScreenAsync("calendar-back-home-screen.png");

            await File.WriteAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "calendar-observations.txt"),
                $"匿名内存 HTTP；从释放日期响应到实际事件卡出现={firstContentMs}ms（统计及海报尚未放行）；DPI={scale:0.00}\n"
                + $"月份请求={moviePilot.CalendarReads}；统计请求={moviePilot.StatisticsReads}；海报请求={moviePilot.PosterReads}；AniBT 请求={aniBt.Reads}\n");
        }
        finally
        {
            moviePilot.InitialReply.TrySetResult(true);
            moviePilot.StaleReply.TrySetResult(true);
            moviePilot.StatisticsReply.TrySetResult(true);
            moviePilot.PosterReply.TrySetResult(true);
            Call(shell, "StopMoviePilotMonitoring");
            if (navigationCompleted) Call(shell, "ReleaseContent");
            else if (shell.Pages.Content is IShellContent content) content.Release();
            shell.SignInRoot.Detach();
            _root.Children.Remove(shell);
            ThemeHost.Apply(originalTheme);
            originalAnimations.Restore();
        }
    }

    private async Task CheckExtraCardsAsync(MoviePilotCalendarPage page, Border day, Button more, ScrollViewer scroll)
    {
        using var preferences = new ProbeMotionScope();
        var extras = ((StackPanel)more.Parent).Children.OfType<StackPanel>().Single(panel => panel.Visibility == Visibility.Collapsed);
        var preview = CalendarCards(day).ToArray();
        Require(preview.Length == 5 && extras.Children.Count == 0, "日历对照未从折叠态开始");
        await ScrollProbeAsync(scroll, scroll.VerticalOffset + Bounds(more, scroll).Top - 70);
        var top = Bounds(more, scroll).Top;
        var label = AutomationProperties.GetName(more);
        Require(top >= 0 && more.FocusState != FocusState.Unfocused, "日历展开键未在视口内取得焦点");
        await SaveProbeScreenAsync("calendar-extra-before-screen.png");
        foreach (var level in new[] { UiAnimationLevel.Off, UiAnimationLevel.Reduced, UiAnimationLevel.Full })
        {
            HomeMotion.ApplyPreference(level, HomeMotion.GpuPreferenceEnabled);
            await CheckLocalRevealAsync("calendar-extra-" + level, extras, page, 160, -4,
                () => InvokeCalendarButton(more), () => extras.Children.Count == 1, () =>
                {
                    Require(ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), more)
                        && Math.Abs(Bounds(more, scroll).Top - top) < 2 && AutomationProperties.GetName(more) != label,
                        "展开键失焦、移位或没有切换收起读法");
                    Require(extras.Visibility == Visibility.Visible && extras.ActualHeight > 0
                        && Bounds(extras, scroll).Bottom <= scroll.ViewportHeight + 1
                        && CalendarCards(day).Take(5).SequenceEqual(preview) && CalendarCards(day).Count() == 6,
                        "新增安排未在视口内显示，或替换了前五张卡");
                });
            InvokeCalendarButton(more);
            await UntilAsync(() => extras.Visibility == Visibility.Collapsed);
            await LayoutAsync(page);
            Require(HomeMotion.CurrentBoard(extras) is null && extras.Children.Count == 0
                && CalendarCards(day).SequenceEqual(preview) && AutomationProperties.GetName(more) == label
                && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), more), "收起后安排、按钮或焦点错误");
        }
        await CheckLocalReversalAsync("calendar-extra", extras, () => InvokeCalendarButton(more),
            () => extras.Children.Count == 1, () => extras.Children.Count == 0, hideOnReverse: true);
        Require(CalendarCards(day).SequenceEqual(preview) && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), more),
            "快速收起重开后原来的卡片或焦点丢失");
    }

    private async Task CheckCalendarScrollAsync(Image image, ScrollViewer scroll, TaskCompletionSource<bool> reply, bool interrupt)
    {
        var slot = (FrameworkElement)VisualTreeHelper.GetParent(image);
        var before = Bounds(slot, scroll);
        var provider = FrameworkElementAutomationPeer.CreatePeerForElement(scroll)?.GetPattern(PatternInterface.Scroll) as IScrollProvider;
        Require(provider is { VerticallyScrollable: true } && scroll.ScrollableHeight > 24 && scroll.VerticalOffset < 1
            && image.IsLoaded && image.Source is null && before.Top > 24 && before.Bottom <= scroll.ViewportHeight,
            $"日历海报尚未处于可滚动的初始位置，offset={scroll.VerticalOffset} extent={scroll.ScrollableHeight} bounds={before}");

        var enabled = HomeMotion.AnimationsEnabled;
        var name = interrupt ? "interrupt" : "moving";
        var lastScroll = -1L;
        var arrival = -1L;
        var sawBoard = false;
        void HoldFrame(object? sender, object args)
        {
            if (ArtworkArrival.CurrentBoard(image) is not { } board) return;
            sawBoard = true;
            board.Pause();
        }
        void Scrolled(object? sender, ScrollViewerViewChangedEventArgs args)
        {
            if (scroll.VerticalOffset < 1 || (!interrupt && arrival >= 0)) return;
            lastScroll = Environment.TickCount64;
            if (!interrupt) reply.TrySetResult(true);
        }
        var token = image.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) => arrival = Environment.TickCount64);
        scroll.ViewChanged += Scrolled;
        CompositionTarget.Rendering += HoldFrame;
        try
        {
            if (interrupt)
            {
                reply.TrySetResult(true);
                await UntilAsync(() => image.Source is not null);
                if (enabled)
                {
                    var board = ArtworkArrival.CurrentBoard(image) ?? throw new InvalidOperationException("日历图片没有开始淡入");
                    board.Pause();
                    board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ImageArrivalFade.DurationMs * .3));
                    await WaitForDiagnosticsFrameAsync();
                    Require(image.Opacity is > .1 and < .99, $"日历滚动前没有中间帧 {image.Opacity}");
                    await SaveProbeScreenAsync("calendar-interrupt-before-screen.png");
                }
            }
            provider!.SetScrollPercent(ScrollPatternIdentifiers.NoScroll, 100 * 20 / scroll.ScrollableHeight);
            await UntilAsync(() => lastScroll >= 0 && image.Source is not null && Math.Abs(scroll.VerticalOffset - 20) <= 1);
            await WaitForDiagnosticsFrameAsync();
            var after = Bounds(slot, scroll);
            File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "calendar-artwork-motion.txt"),
                $"{name} enabled={enabled} sawBoard={sawBoard} opacity={image.Opacity:F4} offset={scroll.VerticalOffset:F2} "
                + $"arrivalAfterScrollMs={arrival - lastScroll} before={before} after={after}{Environment.NewLine}");
            Require(arrival >= 0 && (interrupt ? arrival <= lastScroll : arrival >= lastScroll
                && arrival - lastScroll <= HoverScrollGate.ScrollSnapWindowMs && !sawBoard), "海报到达和日历滚动顺序不符或出现额外淡入");
            Require(ArtworkArrival.CurrentBoard(image) is null && image.Opacity == 1
                && Math.Abs(before.Top - after.Top - scroll.VerticalOffset) <= 1 && before.Height == after.Height,
                "滚动后日历海报未立即落定或改变了布局");
            await SaveProbeScreenAsync($"calendar-{name}-after-screen.png");
        }
        finally
        {
            image.UnregisterPropertyChangedCallback(Image.SourceProperty, token);
            scroll.ViewChanged -= Scrolled;
            CompositionTarget.Rendering -= HoldFrame;
            ArtworkArrival.CurrentBoard(image)?.Resume();
        }
        await ScrollProbeAsync(scroll, 0);
    }

    private async Task MeasureCalendarAsync(MoviePilotCalendarPage page, Grid grid, ScrollViewer scroll, DateOnly first)
    {
        var rows = Enumerable.Range(0, 6).Select(index => CalendarDay(grid, first.AddDays(index * 7))).ToArray();
        var cards = CalendarCards(grid).ToArray();
        Require(cards.Length == 21 && CalendarCards(CalendarDay(grid, first.AddDays(10))).Count() == 5,
            "刷新后未显示密度样本的 21 张预览卡，或拥挤日未保留五项");
        var states = cards.Select(card => Get<TextBlock>(card, "LibraryText").Text).ToArray();
        foreach (var state in new[] { "已入库", "部分入库", "未入库" })
            Require(states.Any(text => text.StartsWith(UiText.Translate(state), StringComparison.Ordinal)), "密度样本缺少状态：" + state);

        // 仅计入布局框完整落在可见区域内的标题。省略号、完整卡、海报和原先收起的字段分开记录。
        bool Fits(FrameworkElement element)
        {
            var box = Bounds(element, scroll);
            return element.Visibility == Visibility.Visible && box.Width > 0 && box.Height > 0 && box.Top >= -0.5
                && box.Bottom <= scroll.ViewportHeight + 0.5 && box.Left >= -0.5 && box.Right <= scroll.ViewportWidth + 0.5;
        }

        ThemeHost.Apply(UiThemes.Default);
        foreach (var width in new[] { 1600, 1240, 760, 600 })
            await CaptureAsync(width, width == 1600 ? 900 : width == 600 ? 560 : 760, width.ToString(CultureInfo.InvariantCulture));
        ThemeHost.Apply(new Momoka.Configuration.UiSettings { AppearanceMode = UiThemes.ModeLight });
        await CaptureAsync(1240, 760, "light");
        ThemeHost.Apply(new Momoka.Configuration.UiSettings { Appearance = new() { Shared = new() { FontSize = 20 } } });
        await CaptureAsync(760, 760, "large-text");

        ThemeHost.Apply(new Momoka.Configuration.UiSettings { AppearanceMode = UiThemes.ModeDark });
        await CaptureAsync(1240, 760, "dark");
        ThemeHost.Apply(new Momoka.Configuration.UiSettings { AppearanceMode = UiThemes.ModeSystem });
        await CaptureAsync(1240, 760, "system");
        ThemeHost.Apply(new Momoka.Configuration.UiSettings { Appearance = new() { Shared = new() { Accent = "#A48EEA" } } });
        await CaptureAsync(1240, 760, "custom");

        async Task CaptureAsync(int width, int height, string name)
        {
            await LayoutAtClientSizeAsync(page, width, height);
            // 回到今天、缩放窗口都会触发滚动定位，先等它落定，再独立量首屏。
            Task SettleAsync() => ProbeLayoutStability.WaitAsync(() =>
            {
                page.UpdateLayout();
                return new(scroll.ViewportHeight > 0,
                    [scroll.VerticalOffset, scroll.ViewportHeight, scroll.ExtentHeight, grid.ActualWidth, grid.ActualHeight, rows[1].ActualHeight]);
            }, () => Task.Delay(25), "日历密度 " + name);
            await SettleAsync();
            await ScrollProbeAsync(scroll, 0);
            await SettleAsync();
            RequireCalendarGrid(grid, scroll, first);
            RequireCalendarControlFits(page, Get<TextBlock>(page, "MonthTitle"));
            RequireCalendarControlFits(page, Get<Segmented>(page, "CalendarSources"));
            RequireCalendarControlFits(page, Get<Segmented>(page, "MediaType"));
            RequireCalendarControlFits(page, Get<Button>(page, "NextMonth"));
            Require(Get<StackPanel>(page, "MonthActions").Children.Count == 2, "月份操作区应只保留左右翻月");
            var prefix = "calendar-density-" + name;
            await SaveProbeScreenAsync(prefix + "-screen.png");
            Require(scroll.VerticalOffset < 1, $"{name} 首屏偏移 {scroll.VerticalOffset:0.##} DIP");
            var titles = cards.Select(card => Get<TextBlock>(card, "EventTitle")).ToArray();
            var visible = titles.Where(Fits).ToArray();
            var posters = cards.Select(card => Get<Border>(card, "PosterFrame")).Where(Fits).ToArray();
            var shown = cards.Count(card => Fits(Get<Border>(card, "PosterFrame")) && Get<Image>(card, "PosterImage").Source is not null);
            var metadata = cards.SelectMany(card => new[] { "EpisodeText", "LibraryText", "UpdatedText", "RuntimeText" }
                .Select(field => Get<TextBlock>(card, field))).Where(label => label.Text.Length > 0).ToArray();
            var displayed = metadata.Where(label => label.Visibility == Visibility.Visible).ToArray();
            var lines = new List<string>
            {
                $"client={_root.ActualWidth:0.#}x{_root.ActualHeight:0.#} page={page.ActualWidth:0.#}x{page.ActualHeight:0.#} scale={page.XamlRoot.RasterizationScale:0.00} dark={ThemeHost.Current.IsDark} highContrast={new AccessibilitySettings().HighContrast}",
                $"titleFont={titles[0].FontSize:0.##} cardWidth={cards[0].ActualWidth:0.##} viewport={scroll.ViewportHeight:0.#} weeks={rows.Count(Fits)} heights={string.Join(",", rows.Select(row => row.ActualHeight))}",
                $"titles={visible.Length} untrimmed={visible.Count(text => !text.IsTextTrimmed)} fullCards={cards.Count(Fits)} posters={shown}/{posters.Length}",
                $"allTrimmed={titles.Count(text => text.IsTextTrimmed)}/{titles.Length} metadataTrimmed={displayed.Count(text => text.IsTextTrimmed)}/{displayed.Length} metadataHidden={metadata.Length - displayed.Length}"
            };
            foreach (var card in cards)
            {
                var title = Get<TextBlock>(card, "EventTitle");
                var poster = Get<Border>(card, "PosterFrame");
                var box = Bounds(card, scroll);
                lines.Add($"{title.Text} y={box.Top:0.#}..{box.Bottom:0.#} h={box.Height:0.#} title={title.ActualWidth:0.#}x{title.ActualHeight:0.#} visible={Fits(title)} trimmed={title.IsTextTrimmed} poster={poster.ActualWidth:0.#}x{poster.ActualHeight:0.#}");
            }
            await File.WriteAllLinesAsync(Path.Combine(_options.Paths.LogDirectory, prefix + ".txt"), lines);
            Require(visible.Length > 0 && titles.All(t => t.ActualWidth > 0 && t.ActualHeight > 0), "日历标题没有有效布局：" + name);
            Require(posters.Length == 0 || shown > 0, "日历没有实际解码的可见海报：" + name);
            Require(metadata.Length == 59 && displayed.Length == metadata.Length && displayed.All(text => !text.IsTextTrimmed),
                "密度样本的集数、入库、时长或更新信息缺失或被截断：" + name);
            if (new Windows.UI.ViewManagement.UISettings().TextScaleFactor == 1)
            {
                var times = cards.Select(card => Get<TextBlock>(card, "RuntimeText")).Where(text => text.Text.Length > 0);
                Require(times.All(text => text.ActualHeight < 2 * text.FontSize), "分钟数被拆成两行：" + name);
                if (width >= 1240) Require(titles.All(title => !title.IsTextTrimmed), "宽窗片名仍被截断：" + name);
            }
            if (name == "1600")
            {
                foreach (var fallback in new[] { "青空", "归途" })
                {
                    var card = cards.Single(item => Get<TextBlock>(item, "EventTitle").Text == fallback);
                    Require(Fits(Get<Border>(card, "PosterFrame")) && Get<Image>(card, "PosterImage").Source is null
                        && Get<FontIcon>(card, "PosterPlaceholder").Visibility == Visibility.Visible,
                        "无地址或图片请求失败时没有保留占位：" + fallback);
                }
                Require(shown == posters.Length - 2, "除无图和 404 外仍有海报未完成加载");
            }
            if (name == "large-text") Require(titles[0].FontSize >= 20, "日历片名没有跟随基础字号放大");
            if (name == "light" && !new AccessibilitySettings().HighContrast)
                Require(!ThemeHost.Current.IsDark, "浅色样本未切换到浅色主题");
        }
    }

    private static void InvokeCalendarButton(Button button)
    {
        var peer = new ButtonAutomationPeer(button);
        Require(peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider && !string.IsNullOrWhiteSpace(peer.GetName()),
            "日历按钮缺少名称或 Invoke：" + button.Name);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
    }

    private static void SelectCalendarOption(Segmented group, SegmentedItem item)
    {
        var groupPeer = FrameworkElementAutomationPeer.CreatePeerForElement(group);
        var directPeer = FrameworkElementAutomationPeer.CreatePeerForElement(item);
        var name = AutomationProperties.GetName(item);
        if (string.IsNullOrWhiteSpace(name)) name = directPeer?.GetName();
        var peer = groupPeer?.GetChildren()?.SingleOrDefault(child => child.GetName() == name) ?? directPeer;
        Require(peer?.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider && !string.IsNullOrWhiteSpace(peer.GetName()),
            "日历选项缺少名称或 SelectionItem：" + item.Name);
        ((ISelectionItemProvider)peer!.GetPattern(PatternInterface.SelectionItem)).Select();
    }

    private static Border CalendarDay(Grid grid, DateOnly date)
    {
        var id = "CalendarDay" + date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        return grid.Children.OfType<Border>().Single(day => AutomationProperties.GetAutomationId(day) == id);
    }

    private static IEnumerable<MoviePilotCalendarEventCard> CalendarCards(DependencyObject root) =>
        Descendants(root).OfType<MoviePilotCalendarEventCard>();

    private static void RequireCalendarGrid(Grid grid, ScrollViewer scroll, DateOnly first)
    {
        Require(grid.ColumnDefinitions.Count == 7 && grid.RowDefinitions.Count == 7 &&
            scroll.HorizontalScrollMode == ScrollMode.Disabled && scroll.ScrollableWidth < 1,
            "日历未按六周七列排布，或产生了横向滚动");
        for (var offset = 0; offset < 42; offset++)
        {
            var day = CalendarDay(grid, first.AddDays(offset));
            Require(Grid.GetColumn(day) == offset % 7 && Grid.GetRow(day) == 1 + offset / 7 &&
                day.ActualWidth > 0 && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(day)),
                "实际日期位置、宽度或可访问日期名称不正确");
        }
    }

    private static void RequireCalendarControlFits(FrameworkElement page, FrameworkElement control)
    {
        var box = Bounds(control, page);
        Require(box.Left >= -1 && box.Right <= page.ActualWidth + 1 && box.Width > 0 && box.Height > 0,
            $"宽度 {page.ActualWidth:0} DIP 的日历控件被裁切：{control.Name}，{box}");
    }

    private sealed class CalendarMoviePilotProbeServer(DateOnly month, byte[] poster) : HttpMessageHandler
    {
        // 最后一轮原生刷新才切到密度样本，保留首屏单图去重、延迟统计、收展及过期请求的独立断言。
        private sealed record Schedule(int Day, string Name, string Image, int Runtime, int InLibrary = 0, params int[] Episodes)
        {
            internal object Subscription(int id) => new
            {
                id,
                name = Name,
                type = Episodes.Length == 0 ? "电影" : "电视剧",
                season = 1,
                total_episode = 12,
                last_update = DateTimeOffset.Now.AddHours(-3).ToString("O", CultureInfo.InvariantCulture),
                poster = Image.Length == 0 ? "" : "https://calendar-fixture.invalid/" + Image
            };
        }

        private static readonly Schedule[] ScheduleItems =
        [
            new(1, "夜航日志", "mp-orbit-poster.jpg", 48, 7, 7),
            new(2, "穿过风暴之后的最后一班列车", "mp-poster.jpg", 116),
            new(2, "海岸线", "mp-still-1.jpg", 24, 3, 3, 4),
            new(4, "离岛 Island 9", "mp-still-2.jpg", 42, 0, 8),
            new(5, "镜中来客", "mp-journey.jpg", 93),
            new(6, "远山的回声", "mp-still-3.jpg", 24, 4, 4),
            new(6, "青空", "", 102),
            new(7, "微光计划", "mp-orbit.jpg", 112),
            new(9, "北纬三十六度", "mp-poster.jpg", 24, 5, 5),
            new(10, "潮汐", "mp-still-3.jpg", 100),
            new(10, "山间信号", "mp-journey.jpg", 0),
            new(10, "城市轨道交通指南 · Central Station", "mp-orbit-poster.jpg", 47, 4, 4, 5),
            new(10, "落雨时分", "mp-still-2.jpg", 45, 2, 3),
            new(10, "Glass House", "mp-still-1.jpg", 128),
            new(10, "荒原之外", "mp-poster.jpg", 96),
            new(11, "归途", "missing.jpg", 108),
            new(13, "深蓝之下", "mp-orbit.jpg", 25, 9, 9),
            new(13, "枫叶与雪", "mp-journey.jpg", 44, 8, 10),
            new(15, "塔楼", "mp-poster.jpg", 124),
            new(18, "晴日书店", "mp-still-3.jpg", 49, 11, 11),
            new(23, "沿河而行", "mp-journey.jpg", 127),
            new(26, "档案室 204", "mp-orbit-poster.jpg", 46, 0, 12)
        ];

        private readonly Dictionary<string, byte[]> _images = new(StringComparer.Ordinal);

        internal async Task PrepareDensityAsync()
        {
            foreach (var name in ScheduleItems.Select(item => item.Image).Distinct())
                if (name is not ("" or "missing.jpg"))
                    _images.Add("https://calendar-fixture.invalid/" + name, await File.ReadAllBytesAsync(ResolveProbeAsset(name)));
        }

        private static HttpResponseMessage ScheduleResponse(DateOnly first)
        {
            var items = ScheduleItems.Select((item, index) => new
            {
                date = first.AddDays(item.Day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                subscribe = item.Subscription(index + 100),
                runtime = item.Runtime,
                episodes = item.Episodes.Select(number => new { episode_number = number })
            }).ToArray();
            return Json(new { total = items.Length, items });
        }

        internal const string SensitiveBody = "calendar-fixture-hidden-response";
        private int _calendarReads;
        private int _statisticsReads;
        private int _posterReads;
        private int _forbidNext;
        internal int CalendarReads => Volatile.Read(ref _calendarReads);
        internal int StatisticsReads => Volatile.Read(ref _statisticsReads);
        internal int PosterReads => Volatile.Read(ref _posterReads);
        internal TaskCompletionSource<bool> InitialRead { get; } = Pending<bool>();
        internal TaskCompletionSource<bool> InitialReply { get; } = Pending<bool>();
        internal TaskCompletionSource<bool> StatisticsRead { get; } = Pending<bool>();
        internal TaskCompletionSource<bool> StatisticsReply { get; } = Pending<bool>();
        internal TaskCompletionSource<bool> PosterReply { get; private set; } = Pending<bool>();
        internal TaskCompletionSource<bool> HoldPosters() => PosterReply = Pending<bool>();
        internal TaskCompletionSource<bool> StaleRead { get; } = Pending<bool>();
        internal TaskCompletionSource<bool> StaleReply { get; } = Pending<bool>();
        internal TaskCompletionSource<bool> StaleReturned { get; } = Pending<bool>();
        internal void ForbidNext() => Interlocked.Exchange(ref _forbidNext, 1);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri;
            Require(uri is { Scheme: "https", Host: "moviepilot.invalid", Port: 3001 }, "日历探针拒绝 MoviePilot 非匿名目的地");
            var path = uri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path == "/api/v1/login/access-token")
                return Json(new { access_token = "calendar-fixture-session", super_user = false });
            Require(request.Method == HttpMethod.Get, "日历探针拒绝服务器写入");
            switch (path)
            {
                case "/api/v1/dashboard/system":
                    return Json(new { version = "fixture" });
                case "/api/v1/user/current":
                    return Json(new { is_active = true, is_superuser = false });
                case "/api/v1/subscribe/":
                    return Json(Array.Empty<object>());
                case "/api/v1/subscribe/calendar":
                    return await ReadCalendarAsync(request, cancellationToken);
                case "/api/v1/subscribe/files/1":
                    Interlocked.Increment(ref _statisticsReads);
                    StatisticsRead.TrySetResult(true);
                    await StatisticsReply.Task.WaitAsync(cancellationToken);
                    return Json(new
                    {
                        subscribe = new { id = 1, name = "01 · 匿名剧集", type = "电视剧", season = 1, total_episode = 1 },
                        episodes = new Dictionary<string, object> { ["1"] = new { library = new[] { new { file_path = "/fixture/anonymous.mkv" } } } }
                    });
                case "/api/v1/system/cache/image":
                    Interlocked.Increment(ref _posterReads);
                    await PosterReply.Task.WaitAsync(cancellationToken);
                    if (Query(request, "url") is { } image && image != "https://calendar-fixture.invalid/shared-poster.jpg")
                        return _images.TryGetValue(image, out var data)
                            ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) }
                            : new(HttpStatusCode.NotFound);
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(poster) };
                case var files when files.StartsWith("/api/v1/subscribe/files/", StringComparison.Ordinal)
                    && int.TryParse(files.Split('/')[^1], CultureInfo.InvariantCulture, out var id)
                    && id >= 100 && id - 100 < ScheduleItems.Length:
                    Interlocked.Increment(ref _statisticsReads);
                    var item = ScheduleItems[id - 100];
                    return Json(new
                    {
                        subscribe = item.Subscription(id),
                        episodes = Enumerable.Range(1, item.InLibrary).ToDictionary(
                            n => n.ToString(CultureInfo.InvariantCulture), _ => new { library = new[] { new { file_path = "/fixture/episode.mkv" } } })
                    });
                default:
                    return new(HttpStatusCode.NotFound);
            }
        }

        private async Task<HttpResponseMessage> ReadCalendarAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref _calendarReads);
            var start = DateOnly.ParseExact(Query(request, "start")!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var end = DateOnly.ParseExact(Query(request, "end")!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            Require(end.DayNumber - start.DayNumber == 42 && Query(request, "page") == "1",
                "真实页面没有读取一个完整六周窗口");
            if (Interlocked.Exchange(ref _forbidNext, 0) == 1)
                return new(HttpStatusCode.Forbidden) { Content = new StringContent(SensitiveBody) };

            var (currentWindow, _) = MoviePilotCalendarLayout.Window(month);
            var (nextWindow, _) = MoviePilotCalendarLayout.Window(month.AddMonths(1));
            if (start == currentWindow && InitialRead.TrySetResult(true))
                await InitialReply.Task.WaitAsync(token);
            if (start == nextWindow && StaleRead.TrySetResult(true))
            {
                // A remote response can arrive after view cancellation; unblock it only after the next month is visible.
                await StaleReply.Task;
                StaleReturned.TrySetResult(true);
            }

            if (start == currentWindow)
            {
                if (_images.Count != 0) return ScheduleResponse(start);
                var items = Enumerable.Range(1, 6).Select(id => new
                {
                    date = month.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    subscribe = new
                    {
                        id,
                        name = id == 1 ? "01 · 匿名剧集" : $"{id:00} · 匿名长标题电影",
                        type = id == 1 ? "电视剧" : "电影",
                        season = 1,
                        poster = "https://calendar-fixture.invalid/shared-poster.jpg",
                        total_episode = 1
                    },
                    episodes = id == 1 ? new[] { new { episode_number = 1, name = "第一集" } } : [],
                    runtime = id == 1 ? 45 : 110
                }).Cast<object>().Append(Movie(month.AddDays(7), 7, "下周匿名电影")).ToArray();
                return Json(new { total = items.Length, items });
            }

            if (start == nextWindow)
                return Json(new { total = 1, items = new[] { Movie(month.AddMonths(1), 8, "上次请求的匿名电影") } });
            return Json(new { total = 0, items = Array.Empty<object>() });
        }

        private static object Movie(DateOnly date, int id, string name) => new
        {
            date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            subscribe = new { id, name, type = "电影", poster = "https://calendar-fixture.invalid/shared-poster.jpg" },
            episodes = Array.Empty<object>(),
            runtime = 102
        };
    }

    private sealed class CalendarAniBtProbeServer(DateOnly today) : HttpMessageHandler
    {
        private int _reads;
        internal int Reads => Volatile.Read(ref _reads);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var endpoint = request.RequestUri is { Scheme: "https", Host: "anibt.net", AbsolutePath: "/api/seasons/anime" };
            Require(request.Method == HttpMethod.Get && endpoint, "日历探针拒绝 AniBT 未登记的目标或动作");
            Require(request.Headers.Authorization is null, "匿名 AniBT 日历被附加了凭据");
            Interlocked.Increment(ref _reads);
            return Task.FromResult(Json(new
            {
                ok = true,
                data = new
                {
                    scope = new { kind = "season" },
                    truncated = false,
                    byWeekday = new[] { new { animes = new[]
                    {
                        new
                        {
                            animeId = "calendar-fixture-anime", title = new { primary = "匿名 AniBT 首播" }, kind = "TV",
                            premierePrecision = "day", premiereDate = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        }
                    } } }
                }
            }));
        }
    }
}
