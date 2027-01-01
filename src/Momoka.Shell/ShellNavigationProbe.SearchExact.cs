using CommunityToolkit.WinUI.Controls;
using Momoka.Configuration;
using Momoka.Shell.Localization;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task ExactResourceAdaptiveAsync()
    {
        var language = UiText.Language;
        using var preference = new ProbeMotionScope();
        var topMost = _window!.TopMost;
        var log = Path.Combine(_options.Paths.LogDirectory, "search-exact-adaptive.txt");
        var failures = new List<string>();
        try
        {
            _window.TopMost = true;
            foreach (var locale in new[] { UiLanguages.Chinese, UiLanguages.English })
            {
                UiLanguage.Initialize(locale);
                var english = locale == UiLanguages.English;
                var server = FilterServer();
                server.MediaResults = [new
                {
                    title = "星光旅程：夏天有人来信吗？ · Letters Through the Milky Way", type = "电影",
                    media_source = "themoviedb", media_id = "194", tmdb_id = 194, year = "2026"
                }];
                server.PendingRecommendation = new(TaskCreationOptions.RunContinuationsAsynchronously);
                using var fixture = await CreateFixture(server).SelectDefaultAsync();
                await ConnectMoviePilotAsync(fixture);
                await WithProbeFrameAsync(async frame =>
                {
                    ThemeHost.Register(frame);
                    frame.Background = new SolidColorBrush(ThemeHost.ToColor(ThemeHost.Current.Colors.Window));
                    var page = NavigateLibrary(frame, LibraryRequest.Search(fixture.Services));
                    await LayoutAtClientSizeAsync(page, 600, 560);
                    Get<Segmented>(page, "SourceTabs").SelectedIndex = 1;
                    await LayoutAsync(page);
                    await page.SubmitSearchAsync("星光旅程");
                    var subscriptions = page.MoviePilotPanel!;
                    await UntilAsync(() => subscriptions.ViewModel.Results.Count == 1);
                    await LayoutAsync(subscriptions);
                    var panel = subscriptions.ResourceOverlay;
                    var header = Get<Grid>(page, "HeaderGrid");
                    var close = Get<Button>(panel, "CloseButton");
                    var search = Get<Button>(panel, "RetrySearch");
                    var request = Get<Button>(panel, "RequestRecommendation");
                    var toggle = Get<Button>(panel, "ToggleRecommended");
                    var picker = Get<MoviePilotSitePicker>(panel, "SearchSitePicker");
                    var browser = Get<MoviePilotResourceBrowser>(panel, "ResourceList");
                    var list = Get<ItemsView>(browser, "ResourceList");
                    var heading = Get<TextBlock>(panel, "MediaHeading");
                    Button Opener() => Descendants(subscriptions).OfType<Button>().Single(b => b.Name == "SearchResources" && b.ActualWidth > 0);
                    bool Hits(Button button)
                    {
                        var point = button.TransformToVisual(_root).TransformPoint(new(button.ActualWidth / 2, button.ActualHeight / 2));
                        return VisualTreeHelper.FindElementsInHostCoordinates(point, _root).Contains(button);
                    }
                    async Task ResizeForInspectionAsync(int width)
                    {
                        ResizeProbeClient(width, 560);
                        await UntilAsync(() => Math.Abs(page.ActualWidth - width) <= 0.5);
                        // 子项换行可能晚于页宽变化。排版时等待两帧，不按遮挡、命中或省略结果轮询。
                        var frameWait = WaitForDiagnosticsFrameAsync();
                        await Task.WhenAll(frameWait, LayoutAsync(page));
                        RequireIslandMatchesClient();
                    }

                    async Task InspectAsync(string state, int width)
                    {
                        await ResizeForInspectionAsync(width);
                        var id = $"{locale}-{state}-{width}";
                        var warning = Descendants(panel).OfType<TextBlock>().Single(t => t.Text == panel.ViewModel.RecommendationScopeWarning);
                        var text = Bounds(warning, page);
                        var results = Bounds(browser, page);
                        var viewport = list.ScrollView!.ViewportHeight;
                        var buttons = new[] { close, search, request, toggle }.Where(b => b.Visibility == Visibility.Visible).ToList();
                        var visible = buttons.All(b => Bounds(b, page).Left >= 0 && Bounds(b, page).Right <= page.ActualWidth + 1
                            && b.ActualHeight > 0 && (!b.IsEnabled || Hits(b)));
                        var fits = visible && heading.ActualWidth >= heading.FontSize * 3 && heading.Text == panel.ViewModel.Heading
                            && ToolTipService.GetToolTip(heading) as string == heading.Text && warning.Visibility == Visibility.Visible
                            && text.Width > 0 && text.Height > 0 && text.Right <= page.ActualWidth + 1 && !warning.IsTextTrimmed
                            && text.Bottom <= results.Top + 1 && (width < 600 || viewport >= MoviePilotResourceBrowserViewModel.CompactCardHeight)
                            && CheckFirstResourceHeading(list, browser.ViewModel.Rows[0]);
                        var labelEvidence = "";
                        if (state == "restored")
                        {
                            var sort = Get<TextBlock>(browser, "SortLabel");
                            var order = Get<DropDownButton>(browser, "SortOrder");
                            var filter = Get<Button>(browser, "FilterExpander");
                            var summary = ((StackPanel)filter.Content).Children.OfType<TextBlock>().Single();
                            var localized = sort.Text == (english ? "Default" : "默认排序") && !sort.IsTextTrimmed && sort.ActualWidth > 0
                                && AutomationProperties.GetName(order) == (english ? "Sort releases: Default, Descending" : "资源排序：默认排序，降序")
                                && summary.Text == (english ? "All filters" : "综合筛选") && !summary.IsTextTrimmed && summary.ActualWidth > 0
                                && AutomationProperties.GetName(filter) == summary.Text;
                            if (width == 1040)
                                localized &= ResourceCardLabels(FirstResourceCard(list)).Any(label =>
                                    label.Text.StartsWith(english ? "Published " : "发布于 ", StringComparison.Ordinal));
                            labelEvidence = $" localized={localized} sort={sort.Text} filters={summary.Text}";
                            if (!localized) failures.Add(id + "-labels");
                        }
                        var details = string.Join(" ", buttons.Select(b => $"{b.Name}={Bounds(b, page)}"));
                        var sample = $"{id} fits={fits} hits={visible} heading={Bounds(heading, page)} warning={text} viewport={viewport} {details} results={results}{labelEvidence}";
                        await SaveProbeScreenAsync($"search-exact-{id}-screen.png");
                        var afterText = Bounds(warning, page);
                        var afterResults = Bounds(browser, page);
                        var afterViewport = list.ScrollView!.ViewportHeight;
                        var stable = text.Equals(afterText) && results.Equals(afterResults) && viewport == afterViewport;
                        await File.AppendAllTextAsync(log, $"{sample} stable={stable} after={afterText}/{afterResults}/{afterViewport}\n");
                        if (!fits || !stable) failures.Add(id);
                    }

                    async Task CheckWrapAsync()
                    {
                        var bar = Get<Grid>(panel, "ResourceHeader");
                        var actions = Get<Grid>(panel, "ResourceActions");
                        var inset = page.ActualWidth - bar.ActualWidth;
                        var threshold = (int)Math.Ceiling(inset + close.ActualWidth + actions.ActualWidth + 2 * bar.ColumnSpacing + 5 * heading.FontSize);
                        var index = 0;
                        foreach (var width in new[] { threshold + 1, threshold, threshold - 1, threshold, threshold + 1 })
                        {
                            await ResizeForInspectionAsync(width);
                            var row = Grid.GetRow(actions);
                            var title = Bounds(heading, page);
                            var group = Bounds(actions, page);
                            var wrap = width < threshold;
                            var fits = row == (wrap ? 1 : 0) && title.Width >= 4 * heading.FontSize - 1
                                && (wrap ? title.Bottom < group.Top : title.Right <= group.Left)
                                && Math.Abs(group.Right - Bounds(bar, page).Right) <= 1 && Hits(search);
                            var id = $"{locale}-{index++}-{width}";
                            await File.AppendAllTextAsync(log, $"wrap={id} threshold={threshold} row={row} fits={fits} title={title} actions={group}\n");
                            await SaveProbeScreenAsync($"search-exact-wrap-{id}-screen.png");
                            if (!fits || row != Grid.GetRow(actions) || !group.Equals(Bounds(actions, page))) failures.Add(id);
                        }
                    }

                    Require(!page.BrowsingInputBlocked, "可见订阅列表错误拦截了搜索快捷键");
                    HomeMotion.ApplyPreference(true);
                    Press(Opener());
                    await UntilAsync(() => panel.Visibility == Visibility.Visible);
                    page.UpdateLayout();
                    Require(header.Visibility == Visibility.Collapsed && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), close),
                        "进入资源面板时仍显示搜索栏或焦点未落在返回键");
                    async Task CheckFocusBoundsAsync(string step)
                    {
                        // Desktop 的 TryMoveFocus 需要 SearchRoot，带 SearchRoot 的重载不支持 Next/Previous。
                        // 检查实际可聚焦的首尾控件，不把方向键当成 Tab。
                        var first = FocusManager.FindFirstFocusableElement(panel) as FrameworkElement;
                        var last = FocusManager.FindLastFocusableElement(panel) as FrameworkElement;
                        var pageFirst = FocusManager.FindFirstFocusableElement(page) as FrameworkElement;
                        var pageLast = FocusManager.FindLastFocusableElement(page) as FrameworkElement;
                        var inside = ReferenceEquals(first, close) && last is not null && !ReferenceEquals(last, first)
                            && ReferenceEquals(pageFirst, first) && ReferenceEquals(pageLast, last);
                        await File.AppendAllTextAsync(log, $"{locale} {step} inside={inside} panel={first?.Name}/{last?.Name} page={pageFirst?.Name}/{pageLast?.Name}\n");
                        if (!inside) failures.Add(locale + "-" + step);
                    }
                    Require(page.BrowsingInputBlocked && !page.FocusSearchInput(), "搜索快捷键穿透了精确资源面板");
                    await CheckFocusBoundsAsync("entered");
                    Press(close);
                    await UntilAsync(() => panel.Visibility == Visibility.Collapsed);
                    var blocked = !panel.IsEnabled && !search.IsEnabled && !close.IsEnabled;
                    await File.AppendAllTextAsync(log, $"{locale} quickExit={panel.Visibility} blocked={blocked}\n");
                    Require(blocked, "精确搜索返回途中还能操作旧面板");
                    Require(!page.BrowsingInputBlocked && page.FocusSearchInput(), "关闭精确资源后搜索框无法重新聚焦");
                    await LayoutAsync(page);
                    Require(header.Visibility == Visibility.Visible && Hits(Opener()) && !server.Paths.Any(p => p.Contains("/search/media/", StringComparison.Ordinal)),
                        "快速返回留下了遮罩、隐藏页头或自动提交了搜索");
                    HomeMotion.ApplyPreference(false);
                    Press(Opener());
                    await UntilAsync(() => panel.Visibility == Visibility.Visible && header.Visibility == Visibility.Collapsed);
                    await LayoutAsync(panel);
                    await File.AppendAllTextAsync(log, $"{locale} quick=ok motion={HomeMotion.AnimationsEnabled} close={close.Content} search={search.Content} id={AutomationProperties.GetAutomationId(panel)}\n");
                    Require(AutomationProperties.GetAutomationId(panel) == "ResourceOverlay" && panel.Opacity == 1 && Hits(close) && Hits(search)
                        && Equals(close.Content, english ? "Back" : "返回") && Equals(search.Content, english ? "Search releases" : "搜索资源"),
                        "关动画重进后标题栏语言、自动化标识或命中有误");
                    await CheckFocusBoundsAsync("settled");
                    Require(picker.Visibility == Visibility.Collapsed, "精确资源面板仍有独立选站入口");
                    Press(search);
                    await UntilAsync(() => picker.CurrentDialog is { IsLoaded: true, IsPrimaryButtonEnabled: true } dialog
                        && dialog.ViewModel.Sites.Count == 3);
                    var sites = picker.CurrentDialog!;
                    try
                    {
                        await LayoutAsync(sites);
                        var done = (Button)DialogDismiss.TemplatePart(sites, "PrimaryButton")!;
                        var count = Get<TextBlock>(sites, "SelectedSiteCount");
                        await SaveProbeScreenAsync($"search-exact-sites-{locale}-screen.png", PopupContaining(sites));
                        var selected = sites.ViewModel.SelectedCount;
                        Require(Equals(done.Content, english ? "Search" : "搜索") && done.ActualWidth > 0
                            && count.Text == (english ? $"{selected}/3 selected" : $"已选择 {selected}/3")
                            && !count.IsTextTrimmed && count.ActualWidth > 0, "站点弹窗的确认按钮或计数语言不符：" + locale);
                    }
                    finally
                    {
                        Press(Get<Button>(sites, "CloseSiteDialog"));
                        await UntilAsync(() => picker.CurrentDialog is null);
                    }
                    await LayoutAsync(panel);
                    Require(!server.Paths.Any(p => p.Contains("/search/media/", StringComparison.Ordinal)), "取消选站仍提交了搜索");
                    Press(search);
                    await UntilAsync(() => picker.CurrentDialog is { IsLoaded: true, IsPrimaryButtonEnabled: true } dialog
                        && dialog.ViewModel.Sites.Count == 3);
                    ClickDialogPrimary(picker.CurrentDialog!);
                    await UntilAsync(() => browser.ViewModel.Rows.Count == 20 && request.IsEnabled);
                    await InspectAsync("all", 600);
                    await CheckWrapAsync();
                    Press(request);
                    await UntilAsync(() => server.RecommendationStarted.Task.IsCompletedSuccessfully);
                    try
                    {
                        Require(!request.IsEnabled && panel.ViewModel.RecommendationIsBusy, "请求中仍可重复提交推荐");
                        await InspectAsync("busy", 600);
                    }
                    finally
                    {
                        server.PendingRecommendation.SetResult(Json(new { success = true, data = new { status = "completed", results = new[] { 0 } } }));
                    }
                    await UntilAsync(() => browser.ViewModel.Rows.Count == 1 && toggle.IsEnabled);
                    await InspectAsync("only", 600);
                    Press(toggle);
                    await UntilAsync(() => browser.ViewModel.Rows.Count == 20);
                    foreach (var width in new[] { 1040, 360, 393, 600 }) await InspectAsync("restored", width);
                    // 再次推荐尚未返回时关闭面板。模拟不响应取消的服务，在重新打开后才送达旧回执。
                    var late = server.PendingRecommendation = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    var started = server.RecommendationStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    try
                    {
                        Press(request);
                        await UntilAsync(() => started.Task.IsCompletedSuccessfully);
                        var token = await started.Task;
                        Require(panel.ViewModel.RecommendationIsBusy && token.CanBeCanceled && !token.IsCancellationRequested
                            && server.Paths.Count(p => p.EndsWith("/search/recommend", StringComparison.Ordinal)) == 4, "第二次推荐没有发出");
                        Press(close);
                        await UntilAsync(() => panel.Visibility == Visibility.Collapsed);
                        Require(token.IsCancellationRequested && !panel.ViewModel.RecommendationIsBusy,
                            "返回未取消推荐请求");
                        await LayoutAsync(page);
                        Require(header.Visibility == Visibility.Visible && Hits(Opener()), "关闭动画后返回仍有遮挡");
                        Press(Opener());
                        await UntilAsync(() => panel.Visibility == Visibility.Visible && panel.IsEnabled);
                    }
                    finally
                    {
                        late.SetResult(Json(new { success = true, data = new { status = "completed", results = new[] { 1 } } }));
                    }
                    await LayoutAsync(page);
                    await WaitForDiagnosticsFrameAsync();
                    Require(!panel.ViewModel.RecommendationIsBusy && browser.ViewModel.Rows.Count == 0
                        && !browser.ViewModel.HasRecommendations && Hits(search), "重开面板后收到上一轮推荐结果");
                    await File.AppendAllTextAsync(log, $"{locale} cancelled={(await started.Task).IsCancellationRequested} reopenedRows={browser.ViewModel.Rows.Count}\n");
                    Press(close);
                    await UntilAsync(() => panel.Visibility == Visibility.Collapsed);
                    await LayoutAsync(page);
                    Require(header.Visibility == Visibility.Visible && Hits(Opener()), "重开再返回后仍有遮挡");
                }, restoreWindow: true);
            }
        }
        finally
        {
            UiLanguage.Initialize(language);
            preference.Restore();
            _window.TopMost = topMost;
        }
        Require(failures.Count == 0, "标题、按钮、推荐警告或结果被挤占：" + string.Join("，", failures));
    }
}
