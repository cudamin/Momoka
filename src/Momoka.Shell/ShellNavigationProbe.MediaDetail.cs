using Momoka.Emby;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Services;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private static void RequireSubscriptionBodyLayout(MoviePilotSubscriptionPage page, bool side)
    {
        var hero = Get<StackPanel>(page, "HeroSection");
        var grid = Get<Grid>(page, "HeroGrid");
        var primary = Get<StackPanel>(page, "BodyPrimary");
        var overview = Get<StackPanel>(page, "HeroOverview");
        var body = Get<Grid>(page, "BodyRow");
        var flow = Get<StackPanel>(page, "BodyFlow");
        var season = Get<StackPanel>(page, "SeasonPanel");
        var facts = Get<FrameworkElement>(page, "HeroFacts");
        var content = Get<StackPanel>(page, "HeroContent");
        var actions = Get<WrapRow>(page, "DetailActions");
        var poster = Get<Border>(page, "DetailPoster");
        static double Top(FrameworkElement node, UIElement root) => node.TransformToVisual(root).TransformPoint(default).Y;
        Require(ReferenceEquals(primary.Parent, Get<Grid>(page, "HeroRow")) && ReferenceEquals(overview.Parent, primary)
            && hero.MinHeight <= 0.5,
            "头部结构不对，或头部仍由背景图撑高");
        // 2026-11-14 用户令「去掉订阅详情页的卡片」：海报、片名与操作直接压在剧照上，没有卡面与局部材质。
        Require(ReferenceEquals(grid.Parent, primary)
            && !Descendants(primary).OfType<SystemBackdropElement>().Any()
            && !Descendants(primary).OfType<Border>().Any(border => border.Name == "HeroSurface"),
            "头部仍垫着卡面或局部材质");
        var commands = Get<Grid>(page, "HeroCommands");
        var metrics = Get<ItemsControl>(page, "SummaryMetrics");
        var play = Get<Button>(page, "PlayMediaLibraryItem");
        var hint = Get<TextBlock>(page, "PlaybackHint");
        var cover = Bounds(poster, grid);
        var text = Bounds(content, grid);
        Require(cover.Width is >= 97 and <= 175 && Math.Abs(cover.Height - cover.Width * 1.5) < 1.1
            && Math.Abs(cover.Top) <= 1 && Math.Abs(cover.Left) <= 1
            && Math.Abs(text.Left - cover.Right - grid.ColumnSpacing) <= 1 && text.Right <= grid.ActualWidth + 1,
            $"海报比例、片名位置或宽度不对：{cover}，文字 {text}");
        var badge = Get<Border>(page, "LibraryBadge");
        var empty = Get<Border>(page, "EmptyLibraryBadge");
        if (badge.Visibility == Visibility.Visible)
            Require(Math.Abs(Bounds(badge, grid).Top - cover.Top) <= 1, "入库徽标没有对齐封面顶边");
        Require(play.Visibility != Visibility.Visible || empty.Visibility != Visibility.Visible, "播放键与未入库同时显示");
        if (metrics.Visibility == Visibility.Visible)
        {
            var box = Bounds(metrics, grid);
            var stacked = ReferenceEquals(metrics.Parent, grid);
            Require(box.Top >= text.Bottom + 10 && (stacked ? box.Top >= cover.Bottom - 1 && box.Left < 1
                    : Math.Abs(box.Left - text.Left) <= 1)
                && box.Right <= grid.ActualWidth + 1, $"统计与海报或片名重叠：{box}，{cover}，{text}");
        }
        RequireCompactHeading(page);
        Require(Math.Abs(Top(commands, page) - Top(grid, page) - grid.ActualHeight - primary.Spacing) <= 1
            && Math.Abs(commands.TransformToVisual(grid).TransformPoint(default).X) <= 1, "操作区没有与封面左边对齐或留出了空行");
        if (overview.Visibility == Visibility.Visible)
        {
            var previous = hint.Visibility == Visibility.Visible ? (FrameworkElement)hint : commands;
            Require(ReferenceEquals(overview.Parent, primary) && overview.VerticalAlignment == VerticalAlignment.Top
                && Math.Abs(Top(overview, page) - Top(previous, page) - previous.ActualHeight - primary.Spacing) <= 1
                && Math.Abs(overview.TransformToVisual(grid).TransformPoint(default).X) <= 1, "简介没有紧随操作排或未左对齐");
        }
        RequireActionBounds(page);
        var inline = !side && season.Visibility == Visibility.Visible;
        Require(ReferenceEquals(facts.Parent, inline ? (Panel)flow : body) && ReferenceEquals(flow.Parent, body),
            "单列剧集的资料应在季区与演员之间，其他版式应在正文网格中");
        Require(Top(body, page) - Top(hero, page) - hero.ActualHeight is >= 6 and <= 10,
            "正文没有紧接完整头部");
        Require(page.MediaViewModel.StoreWide || Get<Border>(page, "StoreTail").ActualHeight < 1,
            "无右侧预告时仍为画面保留空行");
        if (season.Visibility == Visibility.Visible)
        {
            Require(Top(season, page) >= Top(body, page) && Top(season, page) >= Top(flow, page) - 0.5,
                "季区没有落在正文左列");
            // 2026-11-28：两档都接官方卡片层（EgCardFillBrush，半透明 SolidColorBrush），高对比度仍是
            // 系统实色，A 同样大于 0。旧断言只认实色／亚克力，会把用户点名的透明卡面判红。
            Require(season.Background is SolidColorBrush { Color.A: > 0 } or AcrylicBrush { Opacity: 1 },
                "季区域没有保留主题卡片底或高对比度实色回退");
        }
        Require(side
            ? Grid.GetRow(facts) == 0 && Grid.GetColumn(facts) == 1
                && Math.Abs(facts.ActualWidth - 288) < 1
                && Math.Abs(Top(facts, page) - Top(flow, page)) <= 1
            : Grid.GetColumn(facts) == 0 && (season.Visibility == Visibility.Visible
                ? ReferenceEquals(flow.Children[1], facts)
                    && Math.Abs(Top(facts, page) - Top(season, page) - season.ActualHeight - flow.Spacing) <= 1
                : Grid.GetRow(facts) == 0 && Top(facts, page) + facts.ActualHeight <= Top(flow, page) + 1),
            side ? "资料卡没有并排在正文右列" : "单列时剧集应在资料前，电影资料应在相关货架前");
        Require(double.IsNaN(facts.Height) && !Descendants(facts).OfType<ScrollViewer>().Any(),
            "资料卡仍限制高度或裁掉完整字段");
        Require(side || Math.Abs(facts.ActualWidth - body.ActualWidth) < 1,
            $"堆叠资料卡未铺满正文，卡宽 {facts.ActualWidth:0.#}、正文 {body.ActualWidth:0.#}");
        foreach (var name in new[] { "MediaFacts", "SubscriptionFacts" })
        {
            var table = Get<ItemsRepeater>(page, name);
            var count = table.ItemsSourceView?.Count ?? 0;
            if (table.Visibility != Visibility.Visible || count == 0) continue;
            var columns = Math.Min(count, table.ActualWidth >= 840 ? 3 : table.ActualWidth >= 560 ? 2 : 1);
            var cells = Enumerable.Range(0, count).Select(i => Bounds(table.TryGetElement(i) as FrameworkElement
                ?? throw new InvalidOperationException($"{name} 缺少字段 {i}"), table)).ToArray();
            Require(cells.Count(cell => Math.Abs(cell.Top) < 1) == columns
                && cells.All(cell => cell.Width > 0 && cell.Height > 0 && cell.Left >= -1 && cell.Right <= table.ActualWidth + 1)
                && Math.Abs(cells[^1].Right - table.ActualWidth) < 1 && Math.Abs(cells[^1].Bottom - table.ActualHeight) < 1,
                $"{name} 未按实际宽度 {table.ActualWidth} 排成 {columns} 列或末行未填满");
        }
        var more = Get<Button>(page, "MoreActions");
        Require(more.Content is FontIcon { Glyph: "\uE712" } && more.IsTabStop && more.ActualWidth >= 44 && more.ActualHeight >= 44
            && ReferenceEquals(actions.Children.Last(), more), "更多按钮未以横三点排在操作末尾");
        var factsPosition = facts.TransformToVisual(page).TransformPoint(default);
        foreach (var button in Get<WrapRow>(page, "DetailActions").Children.OfType<Button>().Where(button => button.Visibility == Visibility.Visible))
        {
            var position = button.TransformToVisual(page).TransformPoint(default);
            Require(position.X >= 0 && position.X + button.ActualWidth <= page.ActualWidth + 1, "操作按钮超出窗口：" + button.Name);
            Require(position.X + button.ActualWidth <= factsPosition.X || position.Y + button.ActualHeight <= factsPosition.Y
                || position.Y >= factsPosition.Y + facts.ActualHeight, "资料卡盖住了操作按钮：" + button.Name);
        }
    }

    private static void RequireCompactHeading(MoviePilotSubscriptionPage page)
    {
        var header = Get<Grid>(page, "HeroGrid");
        var cover = Bounds(Get<Border>(page, "DetailPoster"), header);
        var info = Bounds(Get<StackPanel>(page, "HeroContent"), header);
        var metrics = Get<ItemsControl>(page, "SummaryMetrics");
        var height = info.Height;
        if (metrics.Visibility == Visibility.Visible)
        {
            var baseline = ReferenceEquals(metrics.Parent, header)
                ? cover.Height : Get<Grid>(page, "HeroInfo").RowDefinitions[0].MinHeight;
            height = Math.Max(baseline, height);
            height += metrics.Margin.Top + metrics.ActualHeight;
        }
        Require(Math.Abs(header.ActualHeight - Math.Max(cover.Height, height)) <= 2,
            $"海报、片名和订阅统计之间有多余空行或重叠：{header.ActualHeight} / {cover.Height} / {height}");
    }

    private static void RequireActionBounds(MoviePilotSubscriptionPage page)
    {
        var actions = Get<Grid>(page, "HeroCommands");
        var buttons = Descendants(actions).OfType<Button>().Where(button => button.Visibility == Visibility.Visible);
        var right = 0d;
        foreach (var button in buttons)
        {
            var box = Bounds(button, actions);
            Require(box.Left >= right - 1 && box.Right <= actions.ActualWidth + 1 && box.Top < 1
                && box.Width >= 43 && box.Height >= 43 && button.IsTabStop && button.IsHitTestVisible
                && !string.IsNullOrWhiteSpace(new ButtonAutomationPeer(button).GetName()),
                $"{page.ActualWidth} 宽的 {button.Name} 换行、重叠或不可操作：{box}，操作排 {actions.ActualWidth}×{actions.ActualHeight}");
            foreach (var text in Descendants(button).OfType<TextBlock>().Where(t => t.Visibility == Visibility.Visible && t.ActualWidth > 0))
            {
                var label = Bounds(text, button);
                Require(!text.IsTextTrimmed && label.Left >= -1 && label.Right <= box.Width + 1 && label.Top >= -1 && label.Bottom <= box.Height + 1,
                    $"{page.ActualWidth} 宽的 {button.Name} 文字截断或越界：{label} / {box}");
            }
            right = box.Right;
        }
        var bounds = Bounds(actions, page);
        Require(bounds.Left >= -1 && bounds.Right <= page.ActualWidth + 1 && bounds.Height is >= 43 and <= 45,
            $"操作排越出页宽或不是单行：{bounds} / {page.ActualWidth}");
    }

    private static void RequireSeasonHeadings(MoviePilotSubscriptionPage page)
    {
        var seasons = Get<MoviePilotMediaSeasonsView>(page, "MediaSeasons");
        var groups = Get<TextBlock>(seasons, "EpisodeGroupsHeading");
        Require(!Descendants(seasons).OfType<TextBlock>().Any(text => text is { Visibility: Visibility.Visible, Text: "季" or "季与剧集" }),
            "选季控件中重复显示了卡片标题");
        Require(groups.Visibility == page.MediaViewModel.GroupsVisibility
            && Get<ItemsRepeater>(seasons, "EpisodeGroups").Parent is StackPanel options && groups.Visibility == options.Visibility,
            "剧集组标题没有跟随组选项隐藏或恢复");
        if (groups.Visibility != Visibility.Visible) return;
        // 商店版式在卡片标题显示「季」，内部只有「选择剧集组」，不能为隐藏的旧标题保留左边距。
        var header = Get<Border>(page, "SeasonPanelHeader");
        var position = groups.TransformToVisual(seasons).TransformPoint(default);
        Require(groups is { Text: "选择剧集组", ActualHeight: > 0 } && header is { Visibility: Visibility.Visible, ActualHeight: > 0 }
            && Get<ShelfHead>(page, "SeasonHead").Title == "季与剧集" && Math.Abs(position.X) <= 1
            && Bounds(groups, page).Top >= Bounds(header, page).Bottom - 1,
            "季标题缺失、重复或与下方剧集组标题重叠，或剧集组标题未左对齐");
    }

    private async Task CheckCompanyWrappingAsync(MoviePilotSubscriptionPage page)
    {
        var fact = page.MediaViewModel.Facts.Single(value => value.Label == "制作公司");
        var facts = Get<Border>(page, "HeroFacts");
        var expected = fact.Value.ReplaceLineEndings(Localization.UiText.Translate("、"));
        Require(expected.Contains("InternationalAnimationProduction", StringComparison.Ordinal), "夹具缺少长公司名");
        var text = Descendants(facts).OfType<TextBlock>().Single(value => value.Text == expected);
        var wrappedHeight = text.ActualHeight;
        var wrapping = text.TextWrapping;
        try
        {
            text.TextWrapping = TextWrapping.NoWrap;
            await LayoutAsync(page);
            Require(wrappedHeight > text.ActualHeight + 8,
                $"长公司名称没有换行：值宽{text.ActualWidth:0.0}、换行高{wrappedHeight:0.0}、单行高{text.ActualHeight:0.0}");
        }
        finally
        {
            text.TextWrapping = wrapping;
            await LayoutAsync(page);
        }
        text.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        await LayoutAsync(page);
        var position = text.TransformToVisual(facts).TransformPoint(default);
        Require(position.X >= 0 && position.X + text.ActualWidth <= facts.ActualWidth - 10
            && position.Y + text.ActualHeight <= facts.ActualHeight - 6,
            "换行后的公司名称超出资料卡边界");
        await SaveProbeScreenAsync($"mp-company-wrap-{page.ActualWidth:0}-screen.png");
    }

    // 直接量正文里实际显示的剧照。宽窄往返、换主题和滚动时都不能多出一层整页背景。
    private static void RequireSubscriptionPicture(MoviePilotSubscriptionPage page)
    {
        var content = Get<Grid>(page, "DetailContent");
        var scroll = Get<ScrollViewer>(page, "DetailScroll");
        Require(content.Children.Where(child => child.Visibility == Visibility.Visible).SequenceEqual([scroll]),
            "订阅内容除滚动层以外还显示了独立背景");
        var photo = Get<Grid>(page, "StoreBackdrop");
        var canvas = Get<Grid>(page, "StoreScrollContent");
        Require(canvas.Children.Contains(photo) && photo.Visibility == Visibility.Visible
            && Math.Abs(photo.ActualHeight - page.MediaViewModel.StoreBackdropHeight) <= 1
            && Math.Abs(photo.ActualWidth - page.MediaViewModel.StoreBackdropWidth) <= 1,
            "商店剧照没有留在正文或实际尺寸与当前窗口不符");
        StoreDetailProbeEvidence.RequireMask(ReadStoreMask(page, "StoreBackdropMask"));
        StoreDetailProbeEvidence.RequireAmbientMask(ReadStoreMask(page, "StoreAmbientMask"));
        var acrylic = Get<Grid>(page, "StoreBackdropAcrylic");
        Require(acrylic.Visibility == (page.MediaViewModel.StoreWide ? Visibility.Collapsed : Visibility.Visible),
            "订阅剧照阅读遮罩与宽窄版式不符");
        var fill = Get<Border>(page, "StoreBackdropAcrylicFill");
        var color = ThemeHost.ToColor(ThemeHost.Current.Colors.Window);
        Require(fill.Background is AcrylicBrush { TintOpacity: 0.5, TintLuminosityOpacity: 0.65 } glass
            && glass.TintColor == glass.FallbackColor && glass.TintColor.A == byte.MaxValue,
            "商店剧照没有保留自己的染色和实色回退");
        var fade = (LinearGradientBrush)Get<Border>(page, "StoreBackdropAcrylicBottom").Background;
        var stops = fade.GradientStops;
        // 合成层会将小数位置存为单精度。颜色按通道逐字节核对，位置容忍一次浮点往返。
        double[] offsets = [0, 0.35, 0.7, 1];
        byte[] alpha = [0, 51, 178, 255];
        var samples = string.Join(", ", stops.Select(stop => $"{stop.Offset:R}={stop.Color}"));
        Require(stops.Count == offsets.Length && stops.Select((stop, i) =>
            Math.Abs(stop.Offset - offsets[i]) < 0.000001 && stop.Color.A == alpha[i]
            && stop.Color.R == color.R && stop.Color.G == color.G && stop.Color.B == color.B).All(correct => correct),
            $"订阅剧照下沿没有从透明接到窗口色 {color}，实际 {samples}");
    }

    private async Task CheckSubscriptionAppearanceAsync(MoviePilotSubscriptionPage page, UiSettings ui)
    {
        var original = (ui.BackdropColor, ui.BackdropTintOpacity, ui.BackdropTintLuminosityOpacity,
            ui.ControlBackgroundColor, ui.ControlBackgroundOpacity, ui.UseAcrylicControls,
            ui.ControlTintOpacity, ui.ControlTintLuminosityOpacity);
        try
        {
            ui.BackdropColor = "#123456";
            ui.BackdropTintOpacity = 37;
            ui.BackdropTintLuminosityOpacity = 61;
            ui.ControlBackgroundColor = "#345678";
            ui.ControlBackgroundOpacity = 27;
            ui.UseAcrylicControls = true;
            ui.ControlTintOpacity = 43;
            ui.ControlTintLuminosityOpacity = 59;
            ShellPrefs.ApplyAppearance(ui);
            await LayoutAsync(page);
            var contrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
            if (!contrast) RequireSubscriptionPicture(page);
            var buttons = Descendants(Get<Grid>(page, "HeroCommands")).OfType<Button>().ToArray();
            void CheckButtons()
            {
                if (!contrast)
                {
                    var play = Get<Button>(page, "PlayMediaLibraryItem");
                    var search = Get<Button>(page, "SearchSubscription");
                    var primary = buttons.Where(button => button == play || button == search && play.Visibility == Visibility.Collapsed);
                    var management = buttons.Except(primary);
                    RequireAccentSurface(primary);
                    RequireFixedSurface(management, restHidden: true);
                    Require(management.All(button => button.Background is AcrylicBrush { AlwaysUseFallback: true, Opacity: 0 })
                        && Get<Border>(page, "ManagementBar").Background is SolidColorBrush { Color.A: > 0 }
                        && play.Background is AcrylicBrush { AlwaysUseFallback: true, Opacity: 1 },
                        "管理动作应共用薄底，播放文字和图标应同在强调色按钮内");
                }
                foreach (var button in buttons)
                {
                    Require(!contrast || button.Resources["ButtonBackground"] is AcrylicBrush { AlwaysUseFallback: true, Opacity: 1 },
                        button.Name + " 高对比度下未回退实色");
                    Require(button.Foreground is SolidColorBrush, button.Name + " 没有独立的可访问前景画刷");
                }
            }
            CheckButtons();
            var buttonFill = Get<Button>(page, "MoreActions").Resources["ButtonBackground"];
            var storeFill = Get<Border>(page, "StoreBackdropAcrylicFill").Background;
            var scroll = Get<ScrollViewer>(page, "DetailScroll");
            var offset = scroll.VerticalOffset;
            scroll.ChangeView(null, 80, null, true);
            await LayoutAsync(page);
            Require(ReferenceEquals(storeFill, Get<Border>(page, "StoreBackdropAcrylicFill").Background),
                "滚动时重建了商店剧照遮罩");
            Require(ReferenceEquals(buttonFill, Get<Button>(page, "MoreActions").Resources["ButtonBackground"]),
                "滚动刷新前景时重建了按钮材质");
            scroll.ChangeView(null, offset, null, true);
            await LayoutAsync(page);
            ui.ControlBackgroundOpacity = 47;
            ShellPrefs.ApplyAppearance(ui);
            await LayoutAsync(page);
            CheckButtons();
            if (!contrast) RequireSubscriptionPicture(page);
            Require(ReferenceEquals(storeFill, Get<Border>(page, "StoreBackdropAcrylicFill").Background),
                "调按钮底色改变了商店剧照的亚克力");
        }
        finally
        {
            (ui.BackdropColor, ui.BackdropTintOpacity, ui.BackdropTintLuminosityOpacity,
                ui.ControlBackgroundColor, ui.ControlBackgroundOpacity, ui.UseAcrylicControls,
                ui.ControlTintOpacity, ui.ControlTintLuminosityOpacity) = original;
            ShellPrefs.ApplyAppearance(ui);
            await LayoutAsync(page);
        }
    }

    private async Task MoviePilotMediaBrowsingAsync()
    {
        using var server = new SubscriptionProbeServer { Poster = await FixtureImageAsync() };
        var (_, service) = SubscriptionService(server);
        var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries);
        using var fixture = CreateFixture();
        var page = new MoviePilotSubscriptionPage();
        var searched = new List<MoviePilotDetailSearch>();
        _root.Children.Add(page);
        page.Attach(new(service, subscription, Launcher: fixture.Launcher,
            OpenDetailSearch: search => searched.Add(search)));
        try
        {
            var vm = page.MediaViewModel;
            await UntilAsync(() => vm.IsReady && page.ViewModel.IsReady);
            Require(vm.Detail is not null && vm.Groups.Count == 3 && vm.Seasons.Count == 2, "媒体详情、剧集组或默认季没有载入：" + vm.NoticeMessage);
            Require(vm.Facts.Any(fact => fact.Value == "The Long Journey"), "没有展示真实媒体元数据");
            var groups = vm.Groups;
            var seasons = vm.Seasons;
            await vm.SelectGroupAsync(vm.Groups.Single(row => row.Group.Id == "grp-9"));
            Require(vm.Seasons.Single().Season.Number == 3 && ReferenceEquals(groups, vm.Groups) && ReferenceEquals(seasons, vm.Seasons), "切组没有保留实际季号或集合实例");
            vm.Seasons[0].Expanded = true;
            await UntilAsync(() => vm.Seasons[0].Episodes.Count == 4);
            Require(server.Writes.Count == 0, "浏览剧集组或展开季修改了订阅");
            foreach (var width in new[] { 1240, 760, 360 })
            {
                await LayoutAtWindowSizeAsync(page, width, 1000);
                Get<MoviePilotMediaSeasonsView>(page, "MediaSeasons").StartBringIntoView();
                await LayoutAsync(page);
                await SaveSettledFrameAsync(page, $"mp-media-seasons-{width}.png");
            }
            // 资源搜索改成跳到搜索页（2026-11-22）：集搜索先在详情页弹站点表，确认后把完整身份交给外壳。
            await UntilAsync(() => page.MediaViewModel.CanInteract);
            var currentSeason = vm.Seasons.Single();
            var episode = currentSeason.Episodes[0];
            // 组切换后旧折叠栏可能仍在回收树里，按当前行的命令找到真正可交互的按钮。
            await UntilAsync(() => Descendants(page).OfType<Button>().Any(button => button.Name == "SearchMediaEpisode"
                && button.IsEnabled && button.IsLoaded && ReferenceEquals(button.Command, episode.SearchCommand)));
            var search = Descendants(page).OfType<Button>().Single(button => button.Name == "SearchMediaEpisode"
                && button.IsEnabled && button.IsLoaded && ReferenceEquals(button.Command, episode.SearchCommand));
            var sitePicker = Get<MoviePilotSitePicker>(page, "SearchSitePicker");
            var catalogueReads = server.SiteCatalogueReads.Count;
            InvokeSubscriptionButton(search);
            await UntilAsync(() => sitePicker.CurrentDialog is not null);
            var siteDialog = sitePicker.CurrentDialog!;
            await UntilAsync(() => server.SiteCatalogueReads.Count > catalogueReads && siteDialog.ViewModel.Sites.Count > 0);
            Require(server.SiteCatalogueReads.Skip(catalogueReads).All(path => path == "/api/v1/site/"),
                "集搜索选站没有读取不限类型目录");
            await LayoutAsync((FrameworkElement)siteDialog.Content);
            Require(siteDialog.ViewModel.UseDefault && siteDialog.ViewModel.Selection is null
                && siteDialog.ViewModel.SelectedCount == 0 && Get<CheckBox>(siteDialog, "UseDefaultSites").IsChecked == true,
                "集搜索选站没有沿用本机默认站点");
            await UntilAsync(() => DialogDismiss.TemplatePart(siteDialog, "PrimaryButton") is Button
            { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 });
            await UntilAsync(() => siteDialog.IsPrimaryButtonEnabled);
            ClickDialogPrimary(siteDialog);
            await UntilAsync(() => searched.Count == 1);
            Require(searched[0].Media.Season == currentSeason.Season.Number && searched[0].Options.Episode == episode.Episode.Number,
                "集搜索没有把所点剧集组的季集交给搜索页");
            Require(searched[0].Sites is null && service.SearchSitePreference().UseDefault,
                "默认站点确认后应省略具体站点编号并保留本机默认模式");
            Require(server.Writes.Count == 0, "集搜索触发订阅或下载");
        }
        finally { RemoveProbePage(page, restoreWindow: true); }
    }

    private static void RequirePickerGroupsFit(MoviePilotSeasonPicker picker)
    {
        var rail = Get<ScrollViewer>(picker, "EpisodeGroupRail");
        var cards = Get<ItemsRepeater>(picker, "PickerEpisodeGroups");
        Require(picker.ViewModel.Groups.Count == 3 && rail.ScrollableWidth <= 1 && rail.HorizontalOffset <= 1
            && Get<Button>(picker, "PreviousEpisodeGroups").Visibility == Visibility.Collapsed
            && Get<Button>(picker, "NextEpisodeGroups").Visibility == Visibility.Collapsed,
            "三组全部放得下时仍有翻页键或横向偏移");
        for (var i = 0; i < picker.ViewModel.Groups.Count; i++)
            Require(PickerGroupVisible(picker, cards, rail, i), $"宽窗第 {i + 1} 个剧集组未完整显示");
    }

    private static bool PickerGroupVisible(MoviePilotSeasonPicker picker, ItemsRepeater cards, ScrollViewer rail, int index)
    {
        if (cards.TryGetElement(index) is not Button card || !PanelVisible(card)) return false;
        var bounds = Bounds(card, rail);
        if (bounds.Left < -1 || bounds.Right > rail.ViewportWidth + 1 || bounds.Top < -1 || bounds.Bottom > rail.ActualHeight + 1)
            return false;
        var row = picker.ViewModel.Groups[index];
        var labels = Descendants(card).OfType<TextBlock>().Where(PanelVisible).ToArray();
        var active = Descendants(card).OfType<Border>().Single(border => border.Name == "EpisodeGroupSelection");
        Require(ReferenceEquals(card.Command, row.SwitchCommand) && PanelVisible(active) == row.IsCurrent
            && labels.Any(label => label.Text == row.Label && !label.IsTextTrimmed)
            && labels.Any(label => label.Text == row.PickerSummary && !label.IsTextTrimmed),
            $"剧集组 {index + 1} 的名称、摘要、选中标记或命令与当前行不一致");
        return true;
    }

    private async Task CheckPickerGroupPagingAsync(MoviePilotSeasonPicker picker, string sample, bool narrow)
    {
        var rail = Get<ScrollViewer>(picker, "EpisodeGroupRail");
        var cards = Get<ItemsRepeater>(picker, "PickerEpisodeGroups");
        var previous = Get<Button>(picker, "PreviousEpisodeGroups");
        var next = Get<Button>(picker, "NextEpisodeGroups");
        var vm = picker.ViewModel;
        var current = vm.Groups.Single(row => row.IsCurrent);
        var draft = vm.Seasons.Select(row => (row.Selected, row.ModeIndex)).ToArray();
        await UntilAsync(() => PanelVisible(previous) && PanelVisible(next) && rail.ScrollableWidth > 1);
        RequirePanelIcon(previous);
        RequirePanelIcon(next);
        var first = (Button)cards.TryGetElement(0)!;
        var second = (Button)cards.TryGetElement(1)!;
        var pitch = Bounds(second, rail).Left - Bounds(first, rail).Left;
        var width = rail.ViewportWidth;
        var maximum = rail.ScrollableWidth;
        Require(pitch > first.ActualWidth && width >= first.ActualWidth && (narrow ? width < 2 * pitch : width >= 2 * pitch)
            && maximum > pitch && rail.HorizontalOffset < 1 && !previous.IsEnabled && next.IsEnabled,
            $"{sample} 首次显示未停在起点或样本没有覆盖窄宽窗口，宽 {width}、步长 {pitch}、可滚 {maximum}");
        var stops = new List<double> { 0 };
        for (var offset = pitch; offset < maximum - 1; offset += pitch) stops.Add(offset);
        stops.Add(maximum);
        var seen = new HashSet<int>();
        await CheckPositionAsync(0, "start");
        for (var i = 1; i < stops.Count; i++) await MoveAsync(next, i, "next");
        Require(seen.Count == vm.Groups.Count, $"{sample} 前进漏过完整卡片 {seen.Count}/{vm.Groups.Count}");
        seen.Clear();
        for (var i = stops.Count - 2; i >= 0; i--) await MoveAsync(previous, i, "previous");
        Require(seen.Contains(0) && seen.Contains(1), $"{sample} 回退时未完整展示首两组");

        async Task MoveAsync(Button button, int index, string direction)
        {
            var before = rail.HorizontalOffset;
            Require(button.IsEnabled && button.Focus(FocusState.Keyboard), $"{sample} 无法聚焦 {button.Name}");
            var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnChanged(object? sender, ScrollViewerViewChangedEventArgs args)
            {
                if (!args.IsIntermediate && Math.Abs(rail.HorizontalOffset - before) > 1) settled.TrySetResult();
            }
            rail.ViewChanged += OnChanged;
            try
            {
                InvokeSubscriptionButton(button);
                await settled.Task.WaitAsync(TimeSpan.FromSeconds(4));
            }
            finally { rail.ViewChanged -= OnChanged; }
            await LayoutAsync(rail);
            var focused = index == 0 ? next : index == stops.Count - 1 ? previous : button;
            Require(focused.FocusState != FocusState.Unfocused && focused.IsEnabled
                && (button == next ? rail.HorizontalOffset > before : rail.HorizontalOffset < before),
                $"{sample} {button.Name} 翻页方向错误或焦点未留在可用方向 {focused.Name}");
            await CheckPositionAsync(index, direction);
        }

        async Task CheckPositionAsync(int index, string direction)
        {
            var area = Bounds(rail, picker);
            var left = Bounds(previous, picker);
            var right = Bounds(next, picker);
            Require(PanelVisible(previous) && PanelVisible(next) && left.Right <= right.Left && Math.Max(left.Bottom, right.Bottom) <= area.Top
                && left.Left >= area.Left - 1 && right.Right <= area.Right + 1 && Math.Abs(rail.ViewportWidth - width) <= 1
                && previous.IsEnabled == (index > 0) && next.IsEnabled == (index < stops.Count - 1),
                $"{sample} {direction} {index} 翻页键覆盖组名、改变轨道宽度或未在首尾停用");
            Require(Math.Abs(rail.HorizontalOffset - stops[index]) <= 1
                && ReferenceEquals(vm.Groups.Single(group => group.IsCurrent), current) && vm.GroupId == current.Group.Id
                && vm.Seasons.Select(row => (row.Selected, row.ModeIndex)).SequenceEqual(draft),
                $"{sample} {direction} {index} 停错卡位或改变选择，期望 {stops[index]}，实际 {rail.HorizontalOffset}");
            var visible = Enumerable.Range(0, vm.Groups.Count).Where(i => PickerGroupVisible(picker, cards, rail, i)).ToArray();
            Require(visible.Contains(index == stops.Count - 1 ? vm.Groups.Count - 1 : index),
                $"{sample} {direction} {index} 目标剧集组未完整露出");
            seen.UnionWith(visible);
            await SaveProbeScreenAsync($"mp-season-groups-{sample}-{direction}-{index}.png", PopupContaining(picker));
        }
    }

    private async Task MoviePilotSeasonSelectionAsync()
    {
        using var server = new SubscriptionProbeServer { Poster = await FixtureImageAsync() };
        var (_, service) = SubscriptionService(server);
        var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries);
        var dialog = new MoviePilotSeasonPicker { XamlRoot = _root.XamlRoot };
        dialog.ViewModel.Attach(service, subscription.Media, picker: true);
        ResizeInspect(760, 1000);
        try
        {
            await dialog.ViewModel.ReloadAsync();
            var showing = dialog.ShowAsync();
            await LayoutAsync(dialog);
            RequirePickerGroupsFit(dialog);
            var pickerBody = Get<StackPanel>(dialog, "PickerBody");
            // ContentDialog 根会铺满弹层，真正画底色的那颗 Border 才是「弹窗本体」；宽度上限落在它身上。
            var surface = DialogDismiss.Surface(dialog) ?? throw new InvalidOperationException("弹窗模板里没有 BackgroundElement");
            // 2026-11-13 用户令「这个弹窗窗口缩小一点，紧凑一点」：本体 620 以内、正文封顶 540。
            Require(surface.ActualWidth <= 620 && pickerBody.ActualWidth <= 540,
                $"季选择弹窗没有收窄：本体 {surface.ActualWidth:0}、正文 {pickerBody.ActualWidth:0}");
            var list = Get<ItemsRepeater>(dialog, "SubscribeSeasons");
            var first = (FrameworkElement)list.GetOrCreateElement(0);
            var second = (FrameworkElement)list.GetOrCreateElement(1);
            Descendants(first).OfType<CommunityToolkit.WinUI.Controls.Segmented>().Single().SelectedIndex = 2;
            Descendants(second).OfType<ToggleSwitch>().Single().IsOn = true;
            // 模式区域显示并初始化后才是用户能够选择的状态，先等这一帧完成。
            await LayoutAsync(dialog);
            Descendants(second).OfType<CommunityToolkit.WinUI.Controls.Segmented>().Single().SelectedIndex = 1;
            await LayoutAsync(dialog);
            Require(dialog.ViewModel.Seasons[1].ModeIndex == 1, "第二季模式选择没有写回草稿");
            Require(dialog.PrimaryButtonText == "提交订阅" && dialog.IsPrimaryButtonEnabled, "选中季后提交按钮没有恢复");
            Require(dialog.ViewModel.Plan().Count == 2 && server.Writes.Count == 0, "季选择或模式草稿提前写入服务器");
            var modeControls = Descendants(dialog).OfType<CommunityToolkit.WinUI.Controls.Segmented>().ToArray();
            Require(modeControls.Length == 2 && modeControls.All(mode => mode.ActualWidth <= pickerBody.ActualWidth), "订阅方式超出季卡片宽度");
            var originalTheme = ThemeHost.Current.Id;
            try
            {
                foreach (var theme in Momoka.Theming.UiThemes.All)
                {
                    ThemeHost.Apply(theme.Id);
                    await LayoutAsync(dialog);
                    await SaveProbeScreenAsync($"mp-subscribe-season-picker-{theme.Id}-760.png", PopupContaining(dialog));
                }
            }
            finally { ThemeHost.Apply(originalTheme); }
            await SaveProbeScreenAsync("mp-subscribe-season-picker-760.png", PopupContaining(dialog));
            InvokeSubscriptionButton(Descendants(dialog).OfType<Button>().Single(button => button.Name == "PrimaryButton"));
            // 2026-11-13：点提交当场收窗，写入在窗外接着跑；检查台自己 ShowAsync 才能量真实控件，
            // 所以这里跟产品入口同一段收尾（CompleteAsync），再核对两次写请求。
            var closed = await showing;
            Require(closed == ContentDialogResult.Primary, "点提交没有直接收起季选择弹窗");
            var report = await dialog.CompleteAsync(closed);
            Require(report.Succeeded, "关窗之后的订阅写入没有成功：" + report.NoticeMessage);
            Require(server.Writes.Count == 2 && server.Items[4]["best_version_full"]!.GetValue<int>() == 1, "已有季没有改为全集洗版");
            var added = server.Items.Values.Single(item => item["id"]!.GetValue<int>() > 5);
            Require(added["season"]!.GetValue<int>() == 2 && added["best_version"]!.GetValue<int>() == 1 && added["best_version_full"]!.GetValue<int>() == 0, "新增季没有使用分集洗版");
            Require(server.WriteBodies[0].Count == 3, "模式变更覆盖了无关订阅字段");
            dialog.ViewModel.Cancel();
            var cancelled = new MoviePilotSeasonPicker { XamlRoot = _root.XamlRoot };
            cancelled.ViewModel.Attach(service, subscription.Media, picker: true);
            server.ManyPickerGroups = true;
            try { await cancelled.ViewModel.ReloadAsync(); }
            finally { server.ManyPickerGroups = false; }
            showing = cancelled.ShowAsync();
            await LayoutAsync(cancelled);
            cancelled.ViewModel.Seasons[0].Selected = false;
            await CheckPickerGroupPagingAsync(cancelled, "760", narrow: false);
            ResizeInspect(360, 900); await LayoutAsync(cancelled);
            var narrowBody = Get<StackPanel>(cancelled, "PickerBody");
            var narrowModes = Descendants(cancelled).OfType<CommunityToolkit.WinUI.Controls.Segmented>().ToArray();
            Require(narrowModes.All(mode => mode.ActualWidth <= narrowBody.ActualWidth), "窄窗订阅方式被裁切");
            // 控件自己的宽度够不代表里面三段没被裁：把三颗键的实际宽度加起来比按钮条（2026-11-13 修窄窗裁字）。
            foreach (var mode in narrowModes)
            {
                var items = Descendants(mode).OfType<CommunityToolkit.WinUI.Controls.SegmentedItem>().ToArray();
                if (items.Length == 0) continue;
                var needed = items.Sum(item => item.ActualWidth) + 2 * (items.Length - 1);
                Require(needed <= mode.ActualWidth + 1,
                    $"窄窗最后一种订阅方式被裁掉：三段共 {needed:0}、按钮条宽 {mode.ActualWidth:0}");
            }
            await SaveProbeScreenAsync("mp-subscribe-season-picker-360.png", PopupContaining(cancelled));
            await CheckPickerGroupPagingAsync(cancelled, "360", narrow: true);
            // 关闭按钮的文案会随产品改（2026-10-25 起是「取消」，之前是「关闭」），探针不钉文案：
            // 只按 ContentDialog 模板里的 CloseButton 名字定位，再与对话框自己的 CloseButtonText 核对一次，
            // 确认挑中的是这颗按钮而不是别处的同名控件。
            var close = Descendants(cancelled).OfType<Button>().Single(button => button.Name == "CloseButton" && Equals(button.Content, cancelled.CloseButtonText));
            InvokeSubscriptionButton(close);
            await showing;
            cancelled.ViewModel.Cancel();
            Require(server.Writes.Count == 2 && server.Items.ContainsKey(4), "关闭弹窗仍取消了订阅");
            var emptyMedia = subscription.Media with { MediaId = "9", Season = null };
            var empty = new MoviePilotSeasonPicker { XamlRoot = _root.XamlRoot };
            empty.ViewModel.Attach(service, emptyMedia, picker: true);
            await empty.ViewModel.ReloadAsync();
            ResizeInspect(760, 1000);
            showing = empty.ShowAsync();
            await LayoutAsync(empty);
            var emptyModeRows = Descendants(empty).OfType<CommunityToolkit.WinUI.Controls.Segmented>().ToArray();
            Require(emptyModeRows.Length == 2 && emptyModeRows.All(panel => panel.Visibility == Visibility.Collapsed), "未选季仍显示模式选择");
            Require(!empty.IsPrimaryButtonEnabled && empty.PrimaryButtonText == "请选择订阅季", "未选季时提交按钮没有禁用或没有改为「请选择订阅季」");
            await SaveProbeScreenAsync("mp-subscribe-season-picker-none-760.png", PopupContaining(empty));
            empty.Hide(); await showing; empty.ViewModel.Cancel();
            server.FailExists = true;
            var failed = new MoviePilotSeasonPicker { XamlRoot = _root.XamlRoot };
            failed.ViewModel.Attach(service, emptyMedia, picker: true);
            await failed.ViewModel.ReloadAsync();
            showing = failed.ShowAsync();
            await LayoutAsync(failed);
            var retry = Get<Button>(failed, "RetrySeasonStates");
            Require(retry.Visibility == Visibility.Visible, "入库状态失败没有重试入口");
            var failedList = Get<ItemsRepeater>(failed, "SubscribeSeasons");
            Descendants((FrameworkElement)failedList.GetOrCreateElement(0)).OfType<ToggleSwitch>().Single().IsOn = true;
            await LayoutAsync(failed);
            Require(!failed.ViewModel.CanSubmit, "入库状态未知且未显式选择模式时仍可提交");
            failed.ViewModel.Seasons[0].EpisodesMode = true;
            failed.ViewModel.Seasons[0].MarkModePicked();
            await LayoutAsync(failed);
            Require(failed.ViewModel.CanSubmit, "显式选择模式后仍不能提交");
            Require(failed.IsPrimaryButtonEnabled, "显式选择模式后提交按钮仍禁用");
            await SaveProbeScreenAsync("mp-subscribe-season-picker-failed-760.png", PopupContaining(failed));
            server.FailExists = false;
            InvokeSubscriptionButton(retry);
            await UntilAsync(() => failed.ViewModel.Seasons[0].Status != "入库状态未知");
            Require(failed.ViewModel.Seasons[0].Status == "部分入库 · 1 / 4 集", "重试没有恢复入库状态");
            Require(failed.ViewModel.SeasonStateRetryVisibility == Visibility.Collapsed, "重试成功后仍保留重试入口");
            failed.Hide(); await showing; failed.ViewModel.Cancel();
        }
        finally { dialog.Hide(); dialog.ViewModel.Cancel(); ResizeInspect(1420, 980); }
    }

    private async Task MoviePilotMediaReadRacesAsync()
    {
        using var server = new SubscriptionProbeServer();
        var (_, service) = SubscriptionService(server);
        var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries);
        var vm = new MoviePilotMediaViewModel();
        vm.Attach(service, subscription.Media);
        try
        {
            var exists = Pending<System.Net.Http.HttpResponseMessage>();
            server.PendingExists = exists;
            var loading = vm.ReloadAsync();
            await UntilAsync(() => vm.Seasons.Count == 2);
            var row = vm.Seasons[0];
            await vm.LoadEpisodesAsync(row);
            Require(row.Episodes[0].Exists is null, "入库统计未返回就显示了确定状态");
            exists.SetResult(Json(new { success = true, data = new Dictionary<string, int[]> { ["1"] = [1] } }));
            await loading;
            Require(row.Episodes[0].Exists == true && row.Episodes[1].Exists == false, "入库统计迟到没有更新已展开集");
            server.PendingExists = null;
            var group = Pending<System.Net.Http.HttpResponseMessage>();
            server.PendingGroup = group;
            var old = vm.SelectGroupAsync(vm.Groups.Single(item => item.Group.Id == "grp-9"));
            await vm.SelectGroupAsync(vm.Groups.Single(item => item.Group.Id == "grp-10"));
            group.SetResult(Json(new[] { new { season_number = 99, episode_count = 4 } }));
            await old;
            Require(vm.GroupId == "grp-10" && vm.Seasons.Single().Season.Number == 7, "旧剧集组迟到覆盖当前组");
            vm.Cancel();
            Require(vm.Seasons.Count == 0 && !vm.CanInteract && server.Writes.Count == 0, "离页后仍保留可操作的旧数据");
        }
        finally { vm.Cancel(); }
    }

    /// <summary>
    /// 订阅详情商店版式（2026-12-21 用户令「移除沉浸模式和相关代码」后只剩这一档）：
    /// 头部顶部渐隐背景与环境底、卡面与面板、主题切换、宽窄两档资料卡排布，以及长货架虚拟化后缩窗定位。
    /// </summary>
    private async Task MoviePilotSubscriptionShowcaseAsync()
    {
        using var server = new SubscriptionProbeServer { Poster = await FixtureImageAsync(), Related = true };
        var (settings, service) = SubscriptionService(server);
        using var settingsService = new SettingsService(null!, settings);
        var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries);
        var strips = new List<TitleStrip>();
        var page = new MoviePilotSubscriptionPage();
        _root.Children.Add(page);
        // 这一条自己把窗口形态摆干净：先还原（最大化时改尺寸会被忽略），再给一扇宽版式的窗口。
        if (_window!.IsMaximized) _window.ToggleMaximize();
        ResizeProbeClient(1240, 1000);
        page.Attach(new(service, subscription, Settings: settingsService, SetTitleStrip: strips.Add));
        var readings = new List<string>();
        var shelfReadings = new List<string>();
        try
        {
            var media = page.MediaViewModel;
            await UntilAsync(() => page.ViewModel.IsReady && media.IsReady && media.Backdrop is not null);
            await LayoutAsync(page);

            var sheet = Get<StackPanel>(page, "BodySheet");
            var hero = Get<StackPanel>(page, "HeroSection");
            var panel = Get<StackPanel>(page, "PeoplePanel");
            var facts = Get<Border>(page, "HeroFacts");
            var overview = Get<StackPanel>(page, "HeroOverview");
            var originalTagline = media.Tagline;
            foreach (var tagline in new[] { "", "  ", "简介上方的标语" })
            {
                media.Tagline = tagline;
                await LayoutAsync(page);
                Require(Get<TextBlock>(page, "MediaTagline").Visibility == (string.IsNullOrWhiteSpace(tagline) ? Visibility.Collapsed : Visibility.Visible),
                    "空标语仍占着简介上方的一行，或恢复后没有显示");
            }
            media.Tagline = originalTagline;
            await LayoutAsync(page);

            Require(media.WideLayout, "宽窗下订阅详情没有并排显示资料卡");
            RequireSubscriptionPicture(page);
            Require(Get<Grid>(page, "StoreBackdrop").Visibility == Visibility.Visible
                && Get<Grid>(page, "StoreBackdrop").Height is > 0 and <= 520,
                "MP 商店模式缺少顶部渐隐背景");
            Require(Get<StoreBackdropFade>(page, "_storeBackdropFade").IsActive,
                "MP 商店背景未启用透明渐隐");
            // 2026-11-14 同媒体详情页：剧照不再被染色，改在一层随剧照取色的环境底上渐隐。
            var ambient = Get<Grid>(page, "StoreAmbient");
            Require(ambient.Visibility == Visibility.Visible
                && Math.Abs(ambient.Height - Get<Grid>(page, "StoreBackdrop").Height) < 1,
                "MP 商店环境底没有跟随背景的高度与显隐");
            Require(Get<Border>(page, "StoreBackdropSides").Background is ImageBrush { ImageSource: WriteableBitmap },
                "MP 商店环境底没有按剧照生成柔和多色渐变");
            Require(Get<StoreBackdropFade>(page, "_storeAmbientFade").IsActive,
                "MP 商店环境底未启用透明渐隐");
            // 2026-11-14 订阅详情去掉头部卡面后没有 HeroMica 可查：整个头部子树都不许再挂局部材质。
            Require(!Descendants(Get<StackPanel>(page, "BodyPrimary")).OfType<SystemBackdropElement>().Any(),
                "商店顶部仍用局部 Mica 卡片覆盖背景");
            RequireSubscriptionBodyLayout(page, true);
            Require(sheet.Background is SolidColorBrush { Color.A: 0 }, "简洁模式的正文纸挡住了窗口画布");
            // 2026-11-12 同媒体详情页：这一页也不许再挂页面级的局部材质，底就是外壳那块画布。
            Require(!((Grid)page.Content).Children.OfType<SystemBackdropElement>().Any(),
                "简洁模式又给页面挂了局部材质");
            RequireStoreDetailCards(page, ["SeasonPanel", "PeoplePanel", "RecommendationsPanel", "SimilarPanel"]);
            await CheckSubscriptionAppearanceAsync(page, settings.Ui);
            Require(hero.MinHeight <= 0.5, "商店档的头部仍按背景图让开第一屏");
            RequireFixedSurface(Get<WrapRow>(page, "DetailActions").Children.OfType<Button>(), restHidden: true);
            Require(overview.VerticalAlignment == VerticalAlignment.Top, "简洁模式的简介没有顶对齐");
            Require(strips.Count > 0 && strips[^1] == TitleStrip.PagePainted, "简洁模式的标题栏没有回到页面字色");
            readings.Add($"商店 1240：纸面透明度 {(sheet.Background as SolidColorBrush)?.Color.A}、"
                + $"面板 {panel.Background?.Opacity ?? 0:0.##}、资料卡 {facts.ActualWidth:0}");
            foreach (var theme in Momoka.Theming.UiThemes.All)
            {
                ThemeHost.Apply(theme.Id);
                await LayoutAsync(page);
                Require(sheet.Background is SolidColorBrush { Color.A: 0 }, "换主题后正文挡住了窗口画布");
                await SaveProbeScreenAsync($"mp-subscription-mica-{theme.Id}-1240-screen.png");
            }
            await SaveProbeScreenAsync("mp-subscription-mode-plain-1240.png");
            foreach (var width in new[] { 600, 1024, 1240 })
            {
                ResizeProbeClient(width, 1000);
                await UntilAsync(() => Math.Abs(page.ActualWidth - width) <= 2);
                await LayoutAsync(page);
                RequireSubscriptionPicture(page);
                RequireSubscriptionBodyLayout(page, media.WideLayout);
                await SaveProbeScreenAsync($"mp-subscription-breakpoint-{width}-screen.png");
            }

            // ---- 商店档收窄成单列：资料卡在剧集下方铺满，仍然不铺整页背景 ----
            ResizeProbeClient(760, 1000);
            await UntilAsync(() => !media.WideLayout);
            await LayoutAsync(page);
            RequireSubscriptionPicture(page);
            Require(Get<Grid>(page, "StoreBackdrop").Visibility == Visibility.Visible,
                "MP 商店模式窄窗丢失顶部背景");
            RequireSubscriptionBodyLayout(page, false);
            foreach (var theme in Momoka.Theming.UiThemes.All)
            {
                ThemeHost.Apply(theme.Id);
                await LayoutAsync(page);
                Require(sheet.Background is SolidColorBrush { Color.A: 0 }, "窄窗换主题后正文挡住了窗口画布");
                RequireSubscriptionPicture(page);
                await SaveProbeScreenAsync($"mp-subscription-mica-{theme.Id}-760-screen.png");
            }
            await SaveProbeScreenAsync("mp-subscription-mode-plain-760.png");

            // ---- 拉宽：同一页、不重开，仍是商店档 ----
            ResizeProbeClient(1260, 1000);
            await UntilAsync(() => media.WideLayout);
            await LayoutAsync(page);
            RequireSubscriptionBodyLayout(page, true);
            RequireSubscriptionPicture(page);
            var edge = (LinearGradientBrush)Get<Border>(page, "StoreBackdropAcrylicBottom").Background;
            readings.Add("剧照下沿 " + string.Join(", ", edge.GradientStops.Select(stop => $"{stop.Offset:R}={stop.Color}")));
            Require(server.Writes.Count == 0, "订阅详情换主题或缩放触发写入");
            await SaveProbeScreenAsync("mp-subscription-mode-plain-wide.png");
            // 翻到长货架末尾再缩窗，第 0 项已虚拟化；翻页必须采用现存卡片的新尺寸。
            for (var index = media.Recommendations.Count; index < 20; index++)
                media.Recommendations.Add(new MoviePilotRelatedCard("推荐 " + index, "电影", () => { }));
            var strip = Get<ShelfStrip>(page, "MediaRecommendations");
            strip.StartBringIntoView();
            await LayoutAsync(page);
            var repeater = Descendants(strip).OfType<ItemsRepeater>().Single();
            var scroller = Descendants(strip).OfType<ScrollView>().Single();
            void RecordSubscriptionShelf(string stage)
            {
                var actualIndices = Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(repeater))
                    .Select(index => repeater.GetElementIndex((UIElement)VisualTreeHelper.GetChild(repeater, index)))
                    .Where(index => index >= 0).Order().ToArray();
                shelfReadings.Add($"{stage}: offset={strip.Offset:0.###}, requested={strip.Requested:0.###}, "
                    + $"pending={strip.PendingFocus}, scrollable={scroller.ScrollableWidth:0.###}, "
                    + $"extent={scroller.ExtentWidth:0.###}, viewport={scroller.ViewportWidth:0.###}, "
                    + $"cache={repeater.HorizontalCacheLength:0.###}, actualIndices={string.Join(',', actualIndices)}");
            }
            async Task SettleSubscriptionShelfAsync(string stage)
            {
                RecordSubscriptionShelf(stage + "开始");
                try
                {
                    await ProbeLayoutStability.WaitAsync(() =>
                    {
                        page.UpdateLayout();
                        return new(strip.PendingFocus < 0 && scroller.ViewportWidth > 0
                            && Math.Abs(strip.Offset - strip.Requested) <= 1,
                            [strip.Offset, strip.Requested, scroller.ScrollableWidth, scroller.ViewportWidth]);
                    }, () => Task.Delay(25), "订阅货架" + stage);
                }
                finally { RecordSubscriptionShelf(stage + "稳定结果"); }
            }
            strip.FocusOn(19);
            await SettleSubscriptionShelfAsync("宽窗末尾");
            try { await UntilAsync(() => repeater.TryGetElement(0) is null); }
            finally
            {
                RecordSubscriptionShelf("宽窗回收结果");
            }
            Require(repeater.TryGetElement(0) is null, "长货架夹具没有虚拟化首项，未覆盖末尾缩窗");
            ResizeProbeClient(760, 1000);
            await UntilAsync(() => !media.WideLayout);
            await LayoutAsync(page);
            strip.StartBringIntoView();
            await LayoutAsync(page);
            strip.FocusOn(13);
            await SettleSubscriptionShelfAsync("窄窗目标");
            var target = repeater.TryGetElement(13) as FrameworkElement;
            Require(target is not null, "缩窗后定位推荐卡片没有实现目标");
            target!.StartBringIntoView();
            try
            {
                await UntilAsync(() =>
                {
                    var position = target.TransformToVisual(scroller).TransformPoint(default);
                    return position.X >= -1 && position.X + target.ActualWidth <= scroller.ViewportWidth + 1;
                });
            }
            catch (TimeoutException) { }
            var finalPosition = target.TransformToVisual(scroller).TransformPoint(default);
            Require(finalPosition.X >= -1 && finalPosition.X + target.ActualWidth <= scroller.ViewportWidth + 1,
                $"长货架缩窗后仍用旧卡宽定位：目标 {finalPosition.X:0.0}..{finalPosition.X + target.ActualWidth:0.0}、视口 {scroller.ViewportWidth:0.0}");
            RecordSubscriptionShelf("窄窗目标完整可见");
        }
        finally
        {
            if (_window?.IsMaximized == true) _window.ToggleMaximize();
            page.Release();
            _root.Children.Remove(page);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "mp-subscription-mode.txt"), readings);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "subscription-shelf-observations.txt"), shelfReadings);
            ResizeInspect(1420, 980);
        }
    }

    private async Task MoviePilotSeasonPartialSubmitAsync()
    {
        using var server = new SubscriptionProbeServer { FailSubscriptionCreate = true };
        var (_, service) = SubscriptionService(server);
        var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries);
        var vm = new MoviePilotMediaViewModel();
        vm.Attach(service, subscription.Media, picker: true);
        try
        {
            await vm.ReloadAsync();
            vm.Seasons[0].ModeIndex = 2;
            vm.Seasons[1].Selected = true;
            var partial = await vm.SubmitAsync();
            Require(partial.Kind == MoviePilotSubscribeReportKind.Failed, "部分失败被当作整批成功");
            Require(server.Writes.Count == 2 && server.Items[4]["best_version_full"]!.GetValue<int>() == 1
                && vm.SubmitSummary.Contains("已提交", StringComparison.Ordinal) && vm.Submitted, "没有保留已经成功的季或锁住结果不明的季");
            Require(partial.NoticeMessage.Contains("结果不明", StringComparison.Ordinal), "部分失败的提示没有交代结果不明");
            Require((await vm.SubmitAsync()).Kind != MoviePilotSubscribeReportKind.Succeeded && server.Writes.Count == 2, "部分失败后重放了整批");
            vm.ReviewConfirmed = true;
            await vm.ReviewAsync();
            Require(vm.Seasons[0].ModeIndex == 2 && !vm.Seasons[1].Selected && !vm.Submitted, "核对后没有按服务器现状重新读取");
            using var owner = new CancellationTokenSource();
            vm.Attach(service, subscription.Media, picker: true, lifetimeToken: owner.Token);
            await vm.ReloadAsync();
            vm.Seasons[1].Selected = true;
            owner.Cancel();
            Require((await vm.SubmitAsync()).Kind == MoviePilotSubscribeReportKind.Cancelled && server.Writes.Count == 2, "所属页面已离开，旧季选择仍提交订阅");
        }
        finally { vm.Cancel(); }
    }

    private async Task MoviePilotMediaSubtitlesAsync()
    {
        using var server = new ResourceOptionsServer();
        using var fixture = CreateFixture(server);
        var service = ConfigureMoviePilot(fixture);
        var panel = new MoviePilotResourcePanel();
        _root.Children.Add(panel);
        try
        {
            panel.Open(service, new MoviePilotMedia { Title = "示例剧", MediaSource = "themoviedb", MediaId = "42", Type = "电视剧", Season = 1, ConnectionStamp = service.ConnectionStamp }, fixture.Launcher, new(Episode: 1, Subtitles: true));
            await panel.ViewModel.SearchAsync();
            Require(panel.ViewModel.Subtitles.Count == 1 && panel.ViewModel.Resources.Count == 0, "字幕没有进入独立的真实结果列表");
            panel.ViewModel.ChooseSubtitlePath = (_, _, _) => Task.FromResult<string?>(null);
            await panel.ViewModel.Subtitles[0].DownloadCommand.ExecuteAsync(null);
            Require(server.SubtitleDownloads.Count == 0, "取消字幕保存仍提交下载");
            panel.ViewModel.ChooseSubtitlePath = (_, _, _) => Task.FromResult<string?>("/subtitles");
            await panel.ViewModel.Subtitles[0].DownloadCommand.ExecuteAsync(null);
            Require(server.SubtitleDownloads.Count == 1 && server.SubtitleDownloads[0].GetProperty("save_path").GetString() == "/subtitles", "字幕下载没有提交实际保存路径");
            await LayoutAsync(panel);
            await SaveSettledFrameAsync(panel, "mp-media-subtitles.png");
            // 改站点只作废下一次搜索的范围：已经列出来的字幕和资源一起留在屏幕上，并说明要重新搜索（2026-10-29）。
            panel.ViewModel.SearchSites.UseDefault = false;
            Require(panel.ViewModel.Subtitles.Count == 1 && panel.ViewModel.NoticeOpen,
                "改站点后字幕被清空或没有提示下一次搜索才应用");
        }
        finally { panel.Release(); _root.Children.Remove(panel); }
    }
}
