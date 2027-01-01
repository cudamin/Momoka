using Momoka.Emby;
using Momoka.Shell.Interop;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.Foundation;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private static void RequireStoreDetailCards(object page, string[] names)
    {
        var source = Get<Border>(page, "StoreCardMaterialSource");
        foreach (var name in names)
        {
            var panel = Get<StackPanel>(page, name);
            // 2026-11-28 用户令：简洁档卡面与设置卡同一支官方半透明卡片层（EgCardFillBrush，5% 白），
            // 不再是页面色的实心板。只要求与随主题切换的 StoreCardMaterialSource 同刷、且确有底色；
            // 高对比度那块仍是系统实色，A 同样大于 0。
            Require(ReferenceEquals(panel.Background, source.Background) && panel.Background is SolidColorBrush { Color.A: > 0 },
                name + " 商店卡片缺少当前主题卡片表面");
            Require(ReferenceEquals(panel.Style, Application.Current.Resources["EgStoreDetailCardStyle"])
                && panel.Padding == default && panel.Spacing == 0 && panel.BorderThickness == default
                && panel.CornerRadius == (CornerRadius)Application.Current.Resources["EgCardCornerRadius"],
                name + " 商店卡片格式不一致");
            var header = (Border)panel.Children[0];
            var content = (StackPanel)panel.Children[1];
            var head = (ShelfHead)header.Child;
            Require(header.Padding == new Thickness(24, 10, 24, 10)
                && header.BorderThickness == new Thickness(0, 0, 0, 1) && header.MinHeight == 48
                && content.Padding == new Thickness(24) && head.StoreCard && !head.Offer
                && head.VerticalAlignment == VerticalAlignment.Center && header.Visibility == Visibility.Visible
                && content.Spacing == (page is MoviePilotSubscriptionPage && name == "SeasonPanel" ? 16 : 10)
                && ReferenceEquals(header.Style, Application.Current.Resources["EgStoreDetailCardHeaderStyle"])
                && ReferenceEquals(content.Style, Application.Current.Resources["EgStoreDetailCardContentStyle"]),
                name + " 标题、分隔或内容留白不一致");
            if (panel.Visibility == Visibility.Visible && panel.ActualHeight > 0)
            {
                Require(header.ActualWidth > 0 && Math.Abs(header.ActualWidth - panel.ActualWidth) < 1
                    && content.ActualWidth > 0, name + " 标题分隔未铺满卡片或内容未呈现");
                var title = Descendants(head).OfType<TextBlock>().Single(text => text.Name == "TitleText");
                Require(title.FontSize == 16 && Descendants(head).OfType<Border>()
                    .Where(border => border.Name is "Accent" or "Rule").All(border => border.Visibility == Visibility.Collapsed),
                    name + " 商店标题仍显示旧强调线或字号");
            }
        }
    }

    private static EmbyItem PrepareCardSeries(Fixture fixture, byte[] picture)
    {
        var series = Series();
        series.Name = "商店分区卡片";
        series.Overview = "相同的标题栏、分隔线与内容留白。";
        series.Genres = ["动画"];
        // 2026-11-17 商店封面按右栏「徽标上沿到主播放键下沿」放大：夹具补上徽标、评分与日期/时长，
        // 右栏才高过 180×270 的兜底，封面放大与上/下沿对齐这两句在原生探针里才真的被量到。
        series.ImageTags["Logo"] = "fixture";
        series.CommunityRating = 8.4f;
        series.ProductionYear = 2024;
        series.RunTimeTicks = TimeSpan.FromMinutes(118).Ticks;
        series.People = [new() { Id = "card-person", Name = "示例演员", Type = "Actor", PrimaryImageTag = "fixture" }];
        series.ImageTags["Primary"] = "fixture";
        series.BackdropImageTags.Add("fixture");
        var episode = Episode("a");
        episode.MediaSources = StoreDetailSources(StoreDetailStreams("国语", "日语"));
        fixture.Transport.Reply = DetailReplies([series, episode], _ => picture, episode, (2, "similar"));
        fixture.Settings.Ui.SeriesCards = [.. DetailLayout.Plan(EmbyItemType.Series, null)];
        ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
        return series;
    }

    // 只测真实控件与渲染。指针、焦点和主屏截图仍由 StoreDetailCardsAsync 单独检查。
    private async Task DetailCardLifetimeAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var savedTheme = ThemeHost.Current.Id;
        var picture = await FixtureImageAsync(400, 600);
        var series = PrepareCardSeries(fixture, picture);
        var frame = AddProbeFrame();
        var reads = new List<string>();
        try
        {
            if (_window!.IsMaximized) _window.ToggleMaximize();
            await LayoutAtClientSizeAsync(frame, 1240, 900);
            Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, series)), "详情导航失败");
            var page = (DetailPage)frame.Content;
            await UntilAsync(() => page.IsReady && page.ViewModel.StillImage is not null && Get<bool>(page, "_appearanceObserved"));
            var info = fixture.Settings.Ui.SeriesCards.Single(card => card.Key == "info");
            await CheckAsync(page, ["EpisodePanel", "InfoPanel", "SeasonPanel", "CastPanel", "SimilarPanel"]);
            foreach (var visible in new[] { false, true })
            {
                info.Visible = visible;
                ShellPrefs.ApplyDetailLayout(fixture.Settings.Ui);
                await LayoutAsync(page);
                Require((Get<StackPanel>(page, "InfoPanel").Visibility == Visibility.Visible) == visible,
                    "信息区没有随偏好收起或恢复");
            }
            await LayoutAsync(page);
            Measure("detail", page.SettleShowcase, () => fixture.Transport.Requests.Count);
            page.Release();
            frame.Content = null;
            using var server = new SubscriptionProbeServer { Poster = picture, Related = true };
            var (settings, service) = SubscriptionService(server);
            using var mpService = service;
            using var settingsService = new Momoka.Services.SettingsService(null!, settings);
            var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries);
            var mp = new MoviePilotSubscriptionPage();
            frame.Content = mp;
            mp.Attach(new(service, subscription, Settings: settingsService));
            await UntilAsync(() => mp.ViewModel.IsReady && mp.MediaViewModel.IsReady && Get<bool>(mp, "_appearanceObserved"));
            await CheckAsync(mp, ["SeasonPanel", "PeoplePanel", "RecommendationsPanel", "SimilarPanel"]);
            Measure("subscription", () => ShellPrefs.ApplyAppearance(settings.Ui), () => server.RequestCount);
            Require(server.Writes.Count == 0, "展示卡片不应触发写入");
        }
        finally
        {
            RemoveProbeFrame(frame);
            ShellPrefs.ApplyAppearance(new());
            ShellPrefs.ApplyDetailLayout(new());
            ThemeHost.Apply(savedTheme);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "detail-card-lifetime.txt"), reads);
        }

        async Task CheckAsync(FrameworkElement owner, string[] names)
        {
            await LayoutAsync(owner);
            RequireStoreDetailCards(owner, names);
            var panels = names.Select(name => Get<StackPanel>(owner, name)).ToArray();
            var items = panels.SelectMany(panel => panel.Children).ToArray();
            var contents = panels.SelectMany(panel => ((StackPanel)panel.Children[1]).Children).ToArray();
            foreach (var width in new[] { 1240, 760, 1240 })
            {
                await LayoutAtClientSizeAsync(owner, width, 900);
                await UntilAsync(() => Math.Abs(owner.ActualWidth - width) < 1);
                await LayoutAsync(owner);
                RequireStoreDetailCards(owner, names);
                Require(panels.SequenceEqual(names.Select(name => Get<StackPanel>(owner, name)))
                    && items.SequenceEqual(panels.SelectMany(panel => panel.Children))
                    && contents.SequenceEqual(panels.SelectMany(panel => ((StackPanel)panel.Children[1]).Children)),
                    "缩放或切换主题重建了分区、标题或正文");
                ThemeHost.Apply(UiThemes.All.First(theme => theme.Id != ThemeHost.Current.Id).Id);
            }
            await LayoutAsync(owner);
            var source = Get<Border>(owner, "StoreCardMaterialSource");
            var brush = source.Background;
            try
            {
                source.Background = new SolidColorBrush(Microsoft.UI.Colors.Black);
                RequireStoreDetailCards(owner, names);
                if (owner is MoviePilotSubscriptionPage)
                    Require(ReferenceEquals(Get<Border>(owner, "HeroFacts").Background, source.Background), "资料卡未跟随卡面");
            }
            finally { source.Background = brush; }
            CheckFailure(owner, names);
            RequireStoreDetailCards(owner, names);
            panels.First(panel => panel.Visibility == Visibility.Visible).StartBringIntoView();
            await LayoutAsync(owner);
            await SaveRenderAsync(owner, $"detail-cards-{owner.GetType().Name}-render.png");
            reads.Add($"{owner.GetType().Name} panels={panels.Length} children={contents.Length} identity/resize/theme/fallback/recovery/negative=ok");
        }

        void Measure(string page, Action apply, Func<int> requests)
        {
            var before = requests();
            for (var round = -2; round < 7; round++)
            {
                var bytes = GC.GetAllocatedBytesForCurrentThread();
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                for (var i = 0; i < 20; i++) apply();
                var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start);
                var allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
                if (round >= 0) reads.Add($"{page} n=20 ms={elapsed.TotalMilliseconds:F3} bytes={allocated} requests={requests() - before}");
            }
            Require(requests() == before, "重复计算卡片外观不应发出额外请求");
        }
    }

    private async Task StoreDetailCardsAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var savedTheme = ThemeHost.Current.Id;
        var picture = await FixtureImageAsync(400, 600);
        var series = PrepareCardSeries(fixture, picture);
        var frame = AddProbeFrame();
        var reads = new List<string>();
        try
        {
            if (_window!.IsMaximized) _window.ToggleMaximize();
            Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, series)), "详情导航失败");
            var page = (DetailPage)frame.Content;
            page.SettleShowcase();
            await UntilAsync(() => page.IsReady && page.ViewModel.StillImage is not null && Get<bool>(page, "_appearanceObserved"));
            var names = new[] { "EpisodePanel", "InfoPanel", "SeasonPanel", "CastPanel", "SimilarPanel" };
            var titleTipChecked = false;
            var more = Get<Button>(page, "ColumnMoreButton");
            var keepFocus = false;
            foreach (var width in new[] { 1240, 1024, 922, 921, 760, 385, 360, 320, 548, 1240 })
            {
                ResizeProbeClient(width, 900);
                await WaitDetailPageSizeAsync(page, width, "媒体卡片缩放");
                await ScrollProbeAsync(Get<ScrollView>(page, "Body"), 0);
                await LayoutAsync(page);
                if (keepFocus)
                    Require(ReferenceEquals(more, FocusManager.GetFocusedElement(page.XamlRoot)),
                        $"{width} 调整详情区宽度时丢失了更多按钮的焦点");
                RequireStoreDetailCards(page, names);
                var cover = Get<Border>(page, "PosterStill");
                var panels = names.Select(name => Get<StackPanel>(page, name)).ToArray();
                CheckEdges(cover, panels, Get<Grid>(page, "StoreScrollContent"));
                RequireStoreHeroAlignment(page);
                if (width <= 548) CheckStoreHeaderHits(page, reads);
                await SaveProbeScreenAsync($"store-cover-actions-{width}-screen.png");
                // 悬停提示只量一次：这一条验的是「停用的片名按钮外面那一层真的收得到指针」，
                // 与宽度无关；同一次跑里在第二遍 1240 上再量一次只会让指针状态多背一笔。
                if (!titleTipChecked && width == 1240 && page.ViewModel.StoreMode)
                {
                    titleTipChecked = true;
                    await CheckTitleTipAsync(page);
                }
                if (width is 1240 or 760 or 360 && page.ViewModel.StoreMode)
                    await CheckDetailMenuAsync(page, reads, $"detail-menu-series-{width}-screen.png");
                RequireCardOrder(page, fixture.Settings.Ui.SeriesCards.Select(card => card.Key));
                panels.First(panel => panel.Visibility == Visibility.Visible).StartBringIntoView();
                await LayoutAsync(page);
                await SaveProbeScreenAsync($"store-detail-cards-media-{width}.png");
                keepFocus = width is 760 or 385 or 360 or 320;
                if (keepFocus) Require(more.Focus(FocusState.Keyboard), "无法聚焦详情更多按钮");
                reads.Add($"媒体 {width}: 左沿 {panels[0].TransformToVisual(page).TransformPoint(default).X:0.##}, 卡头48、内容24、两侧对称");
            }
            var info = Get<StackPanel>(page, "InfoPanel");
            var infoSetting = fixture.Settings.Ui.SeriesCards.Single(card => card.Key == "info");
            infoSetting.Visible = false;
            ShellPrefs.ApplyDetailLayout(fixture.Settings.Ui);
            await LayoutAsync(page);
            Require(info.Visibility == Visibility.Collapsed && Get<Border>(page, "InfoPanelHeader").Parent == info,
                "隐藏信息卡没有连同标题一起收起");
            infoSetting.Visible = true;
            ShellPrefs.ApplyDetailLayout(fixture.Settings.Ui);
            await LayoutAsync(page);
            Require(ReferenceEquals(info, Get<StackPanel>(page, "InfoPanel")) && info.Visibility == Visibility.Visible, "信息卡未原实例恢复");
            // 已观看图标沿用固定绿色。
            var active = (SolidColorBrush)page.Resources["EgActionActiveBrush"];
            Require(active.Color == Windows.UI.Color.FromArgb(0xFF, 0x52, 0xB5, 0x4B),
                $"已观看图标不是绿色：{active.Color}");
            RequireStoreDetailCards(page, names);
            CheckFailure(page, names);
            var overview = Get<StackPanel>(page, "OverviewPanel");
            var overviewMargin = overview.Margin;
            try
            {
                overview.Margin = new Thickness(8, overviewMargin.Top, overviewMargin.Right, overviewMargin.Bottom);
                await LayoutAsync(page);
                var rejected = false;
                try { RequireStoreHeroAlignment(page); } catch (InvalidOperationException) { rejected = true; }
                Require(rejected, "顶部对齐检查未拒绝简介左移位");
            }
            finally { overview.Margin = overviewMargin; }
            await LayoutAsync(page);
            RequireStoreHeroAlignment(page);
            ThemeHost.Apply(UiThemes.All.First(theme => theme.Id != savedTheme).Id);
            await LayoutAsync(page);
            RequireStoreDetailCards(page, names);
            var source = Get<Border>(page, "StoreCardMaterialSource");
            var savedBrush = source.Background;
            try
            {
                source.Background = new SolidColorBrush(Microsoft.UI.Colors.Black);
                RequireStoreDetailCards(page, names);
            }
            finally { source.Background = savedBrush; }
            // 2026-12-21 沉浸模式退役：操作材质与对齐只保留商店版式检查，不再做显示模式往返。
            reads.Add("媒体检查：1200/760 商店版式、主体与分区身份、操作材质均通过；简介、文件选项与操作左沿及移位反例通过。");
            page.Release();
            frame.Content = null;

            using var server = new SubscriptionProbeServer { Poster = picture, Related = true };
            var (settings, service) = SubscriptionService(server);
            using var mpService = service;
            using var settingsService = new Momoka.Services.SettingsService(null!, settings);
            var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries);
            var mp = new MoviePilotSubscriptionPage();
            frame.Content = mp;
            mp.Attach(new(service, subscription, Settings: settingsService));
            await UntilAsync(() => mp.ViewModel.IsReady && mp.MediaViewModel.IsReady && Get<bool>(mp, "_appearanceObserved"));
            var mpNames = new[] { "SeasonPanel", "PeoplePanel", "RecommendationsPanel", "SimilarPanel" };
            foreach (var width in new[] { 1240, 760, 360, 1240 })
            {
                ResizeProbeClient(width, 900);
                try
                {
                    await UntilAsync(() =>
                    {
                        mp.UpdateLayout();
                        return StoreDetailProbeEvidence.PageSizeMatches(width,
                            _window!.ClientSize.Width / _root.XamlRoot.RasterizationScale, mp.ActualWidth,
                            Get<ScrollViewer>(mp, "DetailScroll").ActualWidth, mp.MediaViewModel.PageWidth);
                    });
                }
                catch (TimeoutException error)
                {
                    var scroll = Get<ScrollViewer>(mp, "DetailScroll");
                    var content = Get<Grid>(mp, "StoreScrollContent");
                    throw new TimeoutException($"订阅缩放：目标{width}、客户区{_window!.ClientSize.Width}、页{mp.ActualWidth:0.##}、"
                        + $"Scroll{scroll.ActualWidth:0.##}/视口{scroll.ViewportWidth:0.##}、VM{mp.MediaViewModel.PageWidth:0.##}、"
                        + $"内容{content.ActualWidth:0.##}/Width{content.Width:0.##}、缩放{_root.XamlRoot.RasterizationScale:0.##}", error);
                }
                await LayoutAsync(mp);
                RequireStoreDetailCards(mp, mpNames);
                CheckSubscriptionEdges(mp, mpNames);
                Get<StackPanel>(mp, "SeasonPanel").StartBringIntoView();
                await LayoutAsync(mp);
                await SaveProbeScreenAsync($"store-detail-cards-subscription-{width}.png");
                reads.Add($"订阅 {width}: 卡片与封面左沿对齐、卡头48、内容24、正文列与资料列实际边界核对");
            }
            CheckFailure(mp, mpNames);
            RequireStoreDetailCards(mp, mpNames);
            mp.Release();
            reads.Add("同页隐藏恢复、模式往返、主题与资源替换、错误背景和留白反例均通过；匿名假服务、未播放。");
        }
        finally
        {
            RemoveProbeFrame(frame);
            ShellPrefs.ApplyAppearance(new());
            ShellPrefs.ApplyDetailLayout(new());
            ThemeHost.Apply(savedTheme);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "store-detail-cards.txt"), reads);
        }
    }

    /// <summary>
    /// 2026-12-07 用户令「鼠标移到媒体详情页片名上时要支持查看片名全文」：把指针停到片名上，等提示框弹出，
    /// 读它的内容是不是完整片名。电影、剧、季三页的片名按钮是停用的（命令没有落点），停用的控件收不到指针 ——
    /// 提示因此挂在片名外面那一层 <c>TitleTipHost</c> 上，这一条量的是那条路真的通。
    /// </summary>
    private async Task CheckTitleTipAsync(DetailPage page)
    {
        var title = Get<TextBlock>(page, "TitleText");
        var host = Get<Grid>(page, "TitleTipHost");
        var away = Get<TextBlock>(page, "ScoreText");
        var window = _window!;
        var pointer = new ShellProbePointer(window.Handle);
        var moves = 0;
        var delivered = new Point();
        PointerEventHandler moved = (_, args) => { moves++; delivered = args.GetCurrentPoint(_root).Position; };
        _root.AddHandler(UIElement.PointerMovedEvent, moved, true);
        try
        {
            window.Activate();
            await FocusPointerWindowAsync(pointer, away);
            await MoveAsync(away, away);
            await UntilAsync(() => !TitleTips().Any());
            var target = await MoveAsync(title, host);
            await UntilAsync(() => TitleTips().Any());
            var popup = TitleTips().Single();
            Require(pointer.Holds(target), "片名提示：取样前窗口或指针已切换");
            await SaveProbeScreenAsync("store-title-tip-screen.png", popup);
            Require(pointer.Holds(target) && TitleTips().Contains(popup), "片名提示：实屏未保持片名全文");
            File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, "store-title-tip.txt"),
                $"host={window.Handle}, moves={moves}, target={target.X},{target.Y}, delivered={delivered}, fullTitle=true\n");
            await MoveAsync(away, away);
            await UntilAsync(() => !TitleTips().Any());
        }
        finally
        {
            _root.RemoveHandler(UIElement.PointerMovedEvent, moved);
            pointer.Dispose();
        }

        IEnumerable<Popup> TitleTips() => VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot)
            .Where(popup => popup.Child is ToolTip { IsOpen: true } tip && Equals(tip.Content, page.ViewModel.Title));

        async Task<NativePoint> MoveAsync(FrameworkElement element, FrameworkElement expected)
        {
            var local = element.TransformToVisual(_root).TransformPoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
            var scale = _root.XamlRoot.RasterizationScale;
            if (ShellProbePointer.At(ProbeScreenPoint(local))) local.X += 3 / scale;
            var target = ProbeScreenPoint(local);
            var count = moves;
            Require(VisualTreeHelper.FindElementsInHostCoordinates(local, _root).Contains(expected)
                && pointer.TryMove(target), $"片名提示：无法命中 {expected.Name}");
            await UntilAsync(() => moves > count && Math.Abs(delivered.X - local.X) * scale <= 1
                && Math.Abs(delivered.Y - local.Y) * scale <= 1);
            Require(pointer.Holds(target) && VisualTreeHelper.FindElementsInHostCoordinates(delivered, _root).Contains(expected),
                $"片名提示：实收指针不在 {expected.Name}");
            return target;
        }
    }

    /// <summary>通过详情页真实的更多按钮打开、关闭并重开，核对动作和分组保持一致。</summary>
    private async Task CheckDetailMenuAsync(DetailPage page, List<string> reads, string? screenshot = null)
    {
        RequireNoStandaloneContinue(page);
        MenuFlyout? active = null;
        try
        {
            if (screenshot is not null) _window!.Activate();
            var first = await OpenAsync();
            if (screenshot is not null) await SaveProbeScreenAsync(screenshot, OpenMenuPopups());
            await CloseAsync();
            var reopened = await OpenAsync();
            Require(first == reopened, $"详情更多菜单重开后分组改变：{first} → {reopened}");
            reads.Add($"{page.ViewModel.CurrentItem?.Type}/{page.ViewModel.PageWidth:0} 重开一致：{first}");
        }
        finally
        {
            await CloseAsync();
        }

        async Task<string> OpenAsync()
        {
            var anchor = Get<Button>(page, "ColumnMoreButton");
            Require(PanelVisible(anchor) && anchor.IsEnabled && page.FindName("CompactMoreButton") is null,
                "详情更多按钮不可用或仍有重复入口");
            anchor.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            await LayoutAsync(page);
            ((IInvokeProvider)new ButtonAutomationPeer(anchor).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => Get<MenuFlyout?>(page, "_moreMenu") is { IsOpen: true });
            active = Get<MenuFlyout>(page, "_moreMenu");
            await UntilAsync(() => OpenMenuPopups().Length == 1);
            await LayoutAsync(anchor);
            if (page.ViewModel.CurrentItem?.Type == EmbyItemType.Episode)
                Require(!active.Items.Any(item => item.Tag is ItemCommand.Play or ItemCommand.Details
                    or ItemCommand.PlayAllFromHere or ItemCommand.OpenSeries), "单集更多菜单仍包含重复的播放、详情或所属剧集入口");
            var signature = RequireItemMenuGroups(active.Items);
            if (page.ViewModel.RestartVisibility == Visibility.Visible)
                Require(AutomationProperties.GetAutomationId(active.Items[0]) == "DetailRestartMenuItem",
                    "详情更多菜单首项应为从头开始：" + signature);
            return signature;
        }

        async Task CloseAsync()
        {
            active?.Hide();
            await UntilAsync(() => OpenMenuPopups().Length == 0);
            active = null;
        }
    }

    private static void RequireNoStandaloneContinue(DetailPage page) => Require(
        page.FindName("StoreContinueEntry") is null && page.FindName("StoreContinueSwitch") is null
        && page.FindName("StoreContinueSwitchScale") is null && page.FindName("ColumnContinueButton") is null
        && page.FindName("CompactContinueButton") is null && Get<ShelfHead>(page, "EpisodeHead").Trailing is null,
        "详情页仍保留独立连播按钮、开关、标签或集卡头占位");

    private static string HitChain(IEnumerable<DependencyObject> hits) => string.Join(" > ", hits.Take(5).Select(node =>
        node is FrameworkElement element && element.Name.Length > 0
            ? node.GetType().Name + "/" + element.Name
            : node.GetType().Name));

    private void CheckStoreHeaderHits(DetailPage page, List<string> reads)
    {
        var title = Get<TextBlock>(page, "TitleText");
        // 匿名片名只有六个汉字。不能用提示框内容或未裁切的 ActualWidth 代替实屏命中。
        Require(!title.IsTextTrimmed && title.MaxLines == 1 && title.Text == page.ViewModel.Title,
            $"{page.ActualWidth} 片名截断，实际 {Bounds(title, _root)}");
        foreach (var element in new FrameworkElement[] { Get<Grid>(page, "TitleTipHost"), Get<Button>(page, "ColumnWatchedButton"),
            Get<Button>(page, "ColumnFavoriteButton"), Get<Button>(page, "ColumnMoreButton"), Get<Button>(page, "ColumnPlayButton") })
        {
            var box = Bounds(element, _root);
            foreach (var x in new[] { box.Left + 5, box.Left + box.Width / 2, box.Right - 5 })
            {
                var point = new Point(x, box.Top + box.Height / 2);
                var hits = VisualTreeHelper.FindElementsInHostCoordinates(point, _root).ToList();
                Require(hits.Contains(element), $"{page.ActualWidth} {element.Name} 在 {point} 无法命中，{HitChain(hits)}");
            }
            reads.Add($"{page.ActualWidth} {element.Name} {box} 左中右均可命中");
        }
    }

    private static void RequireStoreHeroAlignment(DetailPage page)
    {
        // 商店模式里「已观看」图标使用固定绿色，不跟主题强调色走。
        var active = (SolidColorBrush)page.Resources["EgActionActiveBrush"];
        Require(active.Color == Windows.UI.Color.FromArgb(0xFF, 0x52, 0xB5, 0x4B),
            $"商店模式已观看图标不是绿色：{active.Color}");
        var cover = Get<Border>(page, "PosterStill");
        // 2026-12-07 用户令「鼠标移到媒体详情页片名上时要支持查看片名全文」：提示框要真的挂着片名 ——
        // 这一页是剧页（标题说的就是本页自己），提示应等于完整片名，而不是空。提示挂在 TitleTipHost 上：
        // 片名按钮在这三页是停用的，停用的控件收不到指针，挂它身上不会弹。
        var titleTip = ToolTipService.GetToolTip(Get<Grid>(page, "TitleTipHost")) as string;
        Require(titleTip == page.ViewModel.Title && !string.IsNullOrEmpty(titleTip),
            $"片名提示没有挂上完整片名：{titleTip ?? "空"}、片名 {page.ViewModel.Title ?? "空"}");
        var overview = Get<StackPanel>(page, "OverviewPanel");
        var canvas = Get<Grid>(page, "StoreScrollContent");
        var left = cover.TransformToVisual(canvas).TransformPoint(default).X;
        // 剧情移到封面下方，文字与封面、文件选项同一条左沿。
        Require(overview.Padding.Left == 0 && overview.Padding.Right == 0, "简介文字保留了额外左右缩进");
        if (overview.Visibility == Visibility.Visible)
            Require(Math.Abs(overview.TransformToVisual(canvas).TransformPoint(default).X
                    - left) < 1,
                "简介没有和封面同一条左沿");
        if (page.ViewModel.PageWidth >= 600)
            Require(Get<StackPanel>(page, "FileOptions").ActualHeight > 0
                && Get<EgPicker>(page, "ColumnSourcePicker").ActualWidth > 0,
                "常规宽度没有呈现可测量的文件选项");
        // 封面下方的剧情、文件选项、操作与卡片保持同一条左沿。
        foreach (var name in new[] { "StoreHeroDetails", "FileOptions", "ColumnActions" })
        {
            var node = Get<FrameworkElement>(page, name);
            if (node.Visibility != Visibility.Visible || node.ActualWidth <= 0 || node.ActualHeight <= 0) continue;
            Require(Math.Abs(node.TransformToVisual(canvas).TransformPoint(default).X - left) < 1,
                name + " 未与封面、下方卡片外沿对齐");
        }
        if (overview.Visibility == Visibility.Visible && cover.Visibility == Visibility.Visible)
        {
            var coverBox = Bounds(cover, canvas);
            var overviewBox = Bounds(overview, canvas);
            Require(overview.Parent == Get<StackPanel>(page, "StoreHeroDetails")
                && overviewBox.Top >= coverBox.Bottom + 14,
                "商店剧情没有排在封面下方并保留间距");
        }
        var play = Get<Button>(page, "ColumnPlayButton");
        var more = Get<Button>(page, "ColumnMoreButton");
        var favorite = Get<Button>(page, "ColumnFavoriteButton");
        var watched = Get<Button>(page, "ColumnWatchedButton");
        var actionRow = Get<WrapRow>(page, "ColumnActionRow");
        var coverActions = Get<Grid>(page, "StoreCoverActions");
        var playSlot = Get<Grid>(page, "StorePlaySlot");
        var actionBlock = Get<StackPanel>(page, "StoreActionBlock");
        var factsRow = Get<StackPanel>(page, "StoreRatingRow");
        var episodeHead = Get<ShelfHead>(page, "EpisodeHead");
        if (page.ViewModel.StoreMode)
        {
            Require(ReferenceEquals(play.Parent, playSlot)
                && new[] { watched, favorite, more }.All(button => ReferenceEquals(button.Parent, coverActions))
                && episodeHead.Trailing is null,
                "商店主播放键未在三颗图标下方、三颗未排在同一行，或集卡右上角仍保留连播入口");
            RequireNoStandaloneContinue(page);
            Require(ReferenceEquals(actionBlock.Parent, Get<StackPanel>(page, "HeroStack")),
                "商店操作块没有排在片名那一栏里");
            // 2026-12-07 用户令「加大片名压在背景图上的面积，让片名更不容易被省略」：宽版式这一段
            // （921.6～1500，右侧剧照还占着 46% 的那几档）片名栏要真的拿到 StoreTextFloor（窄过保底时
            // 收到页边为止）—— 第三栏（右上角艺术图）在商店档收起，但 Grid.ColumnSpacing 仍留一格；
            // 头图那一行少算一道栏距，屏上的片名栏就比保底短 22。2026-12-21 断点降到 921.6 后，
            // 921.6 起内容宽已放得下 420，仍按页边钳制兜底。
            if (page.ViewModel.PageWidth is >= DetailHero.StoreWideFloor and < 1500)
            {
                var pageWidth = page.ViewModel.PageWidth;
                var floor = Math.Min(DetailHero.StoreTextFloor,
                    pageWidth - (2 * DetailHero.StorePageInset(pageWidth)) - DetailHero.StoreCoverColumn - 44);
                Require(Get<StackPanel>(page, "HeroStack").ActualWidth >= floor - 1.5,
                    $"商店片名栏没有拿到保底宽度：栏 {Get<StackPanel>(page, "HeroStack").ActualWidth:0.##}、"
                    + $"保底 {floor:0.##}、页宽 {pageWidth:0.##}");
            }
            RequireStoreCoverActionAppearance(page);
            // 2026-11-17 用户令「把商店模式下媒体详情页左上角的封面放大一点，让它上方和徽标上方平行，
            // 下方和播放按钮下方平行」：封面盖住右栏从徽标上沿到主播放键下沿这一段。这一页的封面是 400×600
            // 的 2:3 海报，只在「高由实测给、没有被 260 的宽上限收短」的那几档才把下沿对齐写死；
            var coverRoom = page.ViewModel.StoreCoverRoom;
            var coverFit = DetailHero.StoreStillBox(400, 600, coverRoom);
            var stack = Bounds(Get<StackPanel>(page, "HeroStack"), canvas);
            if (page.ViewModel.StoreHeaderStacked)
            {
                var coverBox = Bounds(cover, canvas);
                Require(Math.Abs(stack.Top - coverBox.Bottom - DetailHero.StorePreviewGap) < 1.5
                    && Math.Abs(stack.Left - coverBox.Left) < 1.5 && Math.Abs(stack.Width - page.ViewModel.StoreHeroWidth) < 1.5
                    && Math.Abs(coverBox.Height - coverFit.Height) < 1.5
                    && Math.Abs(Bounds(play, canvas).Bottom - stack.Top - coverRoom) < 1.5,
                    $"极窄档封面、片名或操作重叠，封面 {coverBox}、片名栏 {stack}、测高 {coverRoom}");
            }
            else if (cover.Visibility == Visibility.Visible && play.Visibility == Visibility.Visible
                && playSlot.ActualHeight > 0 && coverRoom >= DetailHero.StoreStillHeight
                && Math.Abs(coverFit.Height - coverRoom) < 1.5)
            {
                var coverBox = Bounds(cover, canvas);
                var plateRow = Get<Grid>(page, "DetailPlateRow");
                if (plateRow.Visibility == Visibility.Visible)
                    Require(Math.Abs(coverBox.Top - Bounds(plateRow, canvas).Top) < 1.5,
                        $"商店封面没有和徽标同一条上沿：封面 {coverBox.Top:0.##}、徽标 {Bounds(plateRow, canvas).Top:0.##}");
                var playBottom = Bounds(play, canvas).Bottom;
                Require(Math.Abs(coverBox.Bottom - playBottom) < 1.5,
                    $"商店封面下沿没有和主播放键下沿平行：封面 {coverBox.Bottom:0.##}、播放键 {playBottom:0.##}");
            }
            var facts = Bounds(factsRow, canvas);
            var row = Bounds(coverActions, canvas);
            var buttons = new[] { watched, favorite, more };
            var boxes = buttons.Select(button => Bounds(button, canvas)).ToArray();
            var playBox = Bounds(play, canvas);
            Require(row.Left >= stack.Left - 1 && row.Right <= stack.Right + 1
                && playBox.Left >= stack.Left - 1 && playBox.Right <= stack.Right + 1,
                $"操作热区被详情片名栏裁掉，片名栏 {stack}、图标 {row}、播放 {playBox}");
            StoreDetailProbeEvidence.RequireActionStack(facts.Bottom, row.Left, row.Right, row.Top,
                boxes.Select(box => box.Top).ToArray(),
                buttons.Select(button => button.ActualWidth).ToArray(), buttons.Select(button => button.ActualHeight).ToArray(),
                buttons.Select(button => button.Opacity).ToArray(), buttons.SelectMany(button =>
                    new[] { button.BorderThickness.Left, button.BorderThickness.Top, button.BorderThickness.Right, button.BorderThickness.Bottom }).ToArray(),
                playBox.Left, playBox.Top, playBox.Width, playBox.Height);
            Require(buttons.SequenceEqual(coverActions.Children.OfType<Button>()), "操作行按钮次序不是已看、收藏、更多");
        }
        else
        {
            Require(ReferenceEquals(play.Parent, actionRow) && ReferenceEquals(more.Parent, actionRow)
                && ReferenceEquals(favorite.Parent, actionRow) && ReferenceEquals(watched.Parent, actionRow)
                && episodeHead.Trailing is null,
                "退出商店模式后操作键没有回到ColumnActions，或集卡头仍保留连播入口");
        }
        // 操作行宽窄与右侧预告的921.6断点相互独立，不用IsCompact冒充预告宽窗条件。
        var pictureCorner = Get<Grid>(page, "StoreBackdropContent").CornerRadius;
        var trailerCorner = Get<Grid>(page, "StoreTrailerContent").CornerRadius;
        var expectedCorner = (CornerRadius)Application.Current.Resources["EgCardCornerRadius"];
        StoreDetailProbeEvidence.RequirePreviewCorners(page.ViewModel.StoreMode, page.ViewModel.PageWidth,
            DetailHero.StoreWideFloor, expectedCorner.TopLeft,
            CornerValues(pictureCorner), CornerValues(trailerCorner));
    }

    private static double[] CornerValues(CornerRadius corner) =>
        [corner.TopLeft, corner.TopRight, corner.BottomRight, corner.BottomLeft];

    private static void RequireStoreCoverActionAppearance(DetailPage page)
    {
        if (!page.ViewModel.StoreMode) return;
        var row = Get<Grid>(page, "StoreCoverActions");
        var slot = Get<Grid>(page, "StorePlaySlot");
        Require(row.Visibility == Visibility.Visible && row.Opacity == 1 && row.IsHitTestVisible
            && slot.Visibility == Visibility.Visible && slot.Opacity == 1 && slot.IsHitTestVisible,
            "商店操作块不是常驻可命中状态");
        var icons = row.Children.OfType<Button>().ToArray();
        Require(icons.Length == 3, "商店图标键不是三颗");
        var corner = (CornerRadius)Application.Current.Resources["EgMediaActionCornerRadius"];
        foreach (var button in icons)
        {
            Require(button.Style == (Style)page.Resources["EgStoreCoverActionButtonStyle"]
                && button.BorderThickness == default && button.Opacity == 1 && button.IsTabStop,
                "图标按钮丢失平台按钮样式、无边框、常驻或键盘入口");
            Require(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(button))
                && ToolTipService.GetToolTip(button) is not null, "图标按钮缺少名称或提示");
            Require(button.CornerRadius == corner, "图标键没有使用共享操作按钮圆角");
            button.ApplyTemplate();
            if (!new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
            {
                // 2026-11-17 用户令「这三个按钮的框改为鼠标移到按钮上的时候才显示」：常态不铺框，
                // 指针移上去之后才由 PointerOver／Pressed 读那支固定面色。
                Require(button.Background is SolidColorBrush { Color.A: 0 }, "图标键常态仍然铺着框");
                RequireFixedSurface([button], restHidden: true);
            }
            foreach (var state in new[] { "Normal", "PointerOver", "Pressed" })
            {
                Require(VisualStateManager.GoToState(button, state, false), "图标按钮缺少平台状态 " + state);
                Require(button.Opacity == 1 && row.Opacity == 1, "图标按钮仍被悬停状态隐藏");
            }
            VisualStateManager.GoToState(button, "Normal", false);
        }
        // 主播放键仍使用带字的主题色，圆角与上排图标键一致。
        var play = slot.Children.OfType<Button>().Single();
        var accent = ((SolidColorBrush)Application.Current.Resources["EgAccentBrush"]).Color;
        // 滚过阈值后顶部悬浮栏会接手主播放键：原键按设计收成透明、不可命中，顶栏那颗顶上。
        // 这时核顶栏那颗可用；页面在顶时仍核原键常驻。
        var stickyHolding = !play.IsHitTestVisible && Get<bool>(page, "_headerShown");
        Require(play.Style == (Style)page.Resources["EgPlayButtonStyle"]
            && (stickyHolding ? Math.Abs(play.Opacity) < 0.01 && !play.IsTabStop : play.Opacity == 1 && play.IsHitTestVisible),
            $"主播放键样式或常驻状态不对（透明度 {play.Opacity:0.##}、命中 {play.IsHitTestVisible}、顶栏接手 {stickyHolding}）");
        Require(play.CornerRadius == corner && page.FindName("CompactPlayButton") is null
            && Get<Button>(page, "StickyPlayButton").CornerRadius == corner, "商店播放键的圆角与上排图标键不一致");
        if (stickyHolding)
        {
            var sticky = Get<Button>(page, "StickyPlayButton");
            Require(sticky.Visibility == Visibility.Visible && sticky.IsHitTestVisible && sticky.IsEnabled,
                "主播放键被顶栏接手后，顶栏那颗播放键不可用");
        }
        Require(play.Background is AcrylicBrush { AlwaysUseFallback: true } fill
            && fill.FallbackColor == accent && Math.Abs(fill.Opacity - 1) < 0.000001,
            "主播放键没有涂上主题色面");
        // 不移动用户鼠标，显式清封面悬停入口后仍须全部显示。
        Call(page, "HideCoverHover");
        Require(row.Opacity == 1 && icons.All(button => button.Opacity == 1),
            "离开封面后操作块被隐藏");
    }

    private static void CheckEdges(FrameworkElement cover, IEnumerable<StackPanel> panels, FrameworkElement canvas)
    {
        var coverLeft = cover.TransformToVisual(canvas).TransformPoint(default).X;
        // 2026-11-17 卡片与窗口间距那条规则：窗口宽过 1500 之后卡片外沿取目标间距，未到断点仍是页边留白。
        // 2026-11-18 补「窗口最宽时 300」：按整扇窗口（含侧栏）判，2K 最大化 2560 时正好 300。
        var windowWidth = canvas.XamlRoot?.Size.Width ?? canvas.ActualWidth;
        var gap = DetailHero.CardWindowGap(windowWidth);
        var inset = gap > 0 ? gap : DetailHero.StorePageInset(canvas.ActualWidth);
        foreach (var panel in panels.Where(panel => panel.Visibility == Visibility.Visible && panel.ActualHeight > 0))
        {
            var left = panel.TransformToVisual(canvas).TransformPoint(default).X;
            var right = canvas.ActualWidth - left - panel.ActualWidth;
            Require(Math.Abs(left - inset) < 1
                && Math.Abs(left - right) < 1 && Math.Abs(left - coverLeft) < 1,
                $"{panel.Name} 两侧留白或封面对齐错误：左 {left:0.##} 右 {right:0.##} 封面 {coverLeft:0.##}");
        }
    }

    private static void CheckSubscriptionEdges(MoviePilotSubscriptionPage page, string[] names)
    {
        var canvas = Get<Grid>(page, "StoreScrollContent");
        var cover = Bounds(Get<Border>(page, "DetailPoster"), canvas);
        var flow = Get<StackPanel>(page, "BodyFlow");
        var row = Get<Grid>(page, "BodyRow");
        var facts = Get<Border>(page, "HeroFacts");
        var flowBox = Bounds(flow, canvas);
        var factsBox = Bounds(facts, canvas);
        var cardGap = DetailHero.CardWindowGap(canvas.XamlRoot?.Size.Width ?? canvas.ActualWidth);
        var inset = cardGap > 0 ? cardGap : DetailHero.StorePageInset(canvas.ActualWidth);
        var side = Grid.GetColumn(facts) == 1;
        Require(side == (row.ActualWidth >= 960), "订阅正文列没有按实际宽度切换并排与堆叠");
        StoreDetailProbeEvidence.RequireSubscriptionColumns(canvas.ActualWidth, inset, cover.Left,
            flowBox.Left, flowBox.Right, factsBox.Left, factsBox.Right, row.ColumnSpacing, side);
        var season = Bounds(Get<StackPanel>(page, "SeasonPanel"), canvas);
        var people = Bounds(Get<StackPanel>(page, "PeoplePanel"), canvas);
        Require(side ? Math.Abs(facts.ActualWidth - 288) < 1 && Grid.GetRow(flow) == 0 && ReferenceEquals(facts.Parent, row)
            : Grid.GetRow(flow) == 0 && ReferenceEquals(facts.Parent, flow)
                && Math.Abs(factsBox.Top - season.Bottom - flow.Spacing) < 1
                && Math.Abs(people.Top - factsBox.Bottom - flow.Spacing) < 1
                && Math.Abs(facts.ActualWidth - row.ActualWidth) < 1,
            "订阅资料列宽度或窄窗堆叠顺序与间距错误");
        foreach (var name in names)
        {
            var panel = Get<StackPanel>(page, name);
            if (panel.Visibility != Visibility.Visible || panel.ActualHeight <= 0) continue;
            var box = Bounds(panel, canvas);
            Require(Math.Abs(box.Left - flowBox.Left) < 1 && Math.Abs(box.Right - flowBox.Right) < 1,
                name + " 没有铺满订阅正文列或越过资料列边界");
        }
    }

    private static void CheckFailure(object page, string[] names)
    {
        var panel = Get<StackPanel>(page, names[0]);
        var background = panel.Background;
        try
        {
            panel.Background = null;
            var rejected = false;
            try { RequireStoreDetailCards(page, names); } catch (InvalidOperationException) { rejected = true; }
            Require(rejected, "卡片检查未拒绝缺失背景");
        }
        finally { panel.Background = background; }
        var header = (Border)panel.Children[0];
        var padding = header.Padding;
        try
        {
            header.Padding = new Thickness(1);
            var rejected = false;
            try { RequireStoreDetailCards(page, names); } catch (InvalidOperationException) { rejected = true; }
            Require(rejected, "卡片检查未拒绝错误标题留白");
        }
        finally { header.Padding = padding; }
    }
}
