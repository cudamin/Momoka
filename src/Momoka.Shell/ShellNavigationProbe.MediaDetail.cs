using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Emby;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Services;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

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
        // 2026-11-17 用户令「去简介两个字，剧情说明 tmdb、imdb、下方的按钮移动到封面下方，向左对齐」：
        // 剧情说明与操作排是封面那一行下面的兄弟，左沿与封面同一条。
        if (overview.Visibility == Visibility.Visible)
        {
            Require(!content.Children.Contains(overview) && overview.VerticalAlignment == VerticalAlignment.Top
                && Top(overview, page) >= Top(grid, page) + grid.ActualHeight - 0.5
                && Math.Abs(overview.TransformToVisual(poster).TransformPoint(default).X) <= 1,
                "剧情说明没有挪到封面下方并与封面左对齐");
            Require(Math.Abs(Top(actions, page) - Top(overview, page) - overview.ActualHeight - 20) <= 1,
                "剧情说明与操作排之间应有 20 DIP 间距");
        }
        else
            Require(Math.Abs(Top(actions, page) - Top(grid, page) - grid.ActualHeight - primary.Spacing) <= 1,
                "空剧情留下了额外间距");
        Require(Math.Abs(actions.TransformToVisual(poster).TransformPoint(default).X) <= 1, "操作排没有与封面左对齐");
        Require(page.MediaViewModel.Plain
            ? Math.Abs(poster.ActualWidth - 140) < 1 && Math.Abs(poster.ActualHeight - 210) < 1
            : poster.ActualWidth >= 154 && poster.ActualHeight >= 220
                && Math.Abs(poster.ActualWidth / poster.ActualHeight - 0.7) < 0.001,
            "封面比例或当前模式尺寸不对");
        Require(Grid.GetRow(content) == (grid.ActualWidth < 440 ? 1 : 0), "片名没有根据可用宽度换行");
        if (grid.ActualWidth >= 580 && !page.MediaViewModel.Plain)
            Require(poster.ActualWidth > 210 && poster.ActualHeight > 300
                && content.TransformToVisual(poster).TransformPoint(default).X >= poster.ActualWidth + 18,
                "宽版封面未放大，或挤住了文字列");
        // 2026-11-14 用户令「评分卡片放到参考图片 发现更多 的那个位置」：评分与资料卡住正文右列，
        // 左列是季与三段货架；窄窗资料卡换到正文最上面，左列顺次下移。
        Require(ReferenceEquals(facts.Parent, body) && ReferenceEquals(flow.Parent, body),
            "资料卡与正文左列不在同一张网格里");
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
            : Grid.GetRow(facts) == 0 && Grid.GetColumn(facts) == 0
                && Top(facts, page) + facts.ActualHeight <= Top(flow, page) + 1,
            side ? "资料卡没有并排在正文右列" : "上下堆叠时资料卡没有排在正文最上面");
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
        var menuBox = Bounds(more, grid);
        var titleBox = Bounds(content, grid);
        Require(more.Content is PathIcon && more.IsTabStop && more.ActualWidth >= 40 && more.ActualHeight >= 40
            && Math.Abs(menuBox.Top) < 1 && Math.Abs(menuBox.Right - grid.ActualWidth) < 1
            && (titleBox.Right <= menuBox.Left || titleBox.Top >= menuBox.Bottom), "更多按钮没有独立留在头部右上角");
        var factsPosition = facts.TransformToVisual(page).TransformPoint(default);
        foreach (var button in Get<WrapRow>(page, "DetailActions").Children.OfType<Button>().Where(button => button.Visibility == Visibility.Visible))
        {
            var position = button.TransformToVisual(page).TransformPoint(default);
            Require(position.X >= 0 && position.X + button.ActualWidth <= page.ActualWidth + 1, "操作按钮超出窗口：" + button.Name);
            Require(position.X + button.ActualWidth <= factsPosition.X || position.Y + button.ActualHeight <= factsPosition.Y
                || position.Y >= factsPosition.Y + facts.ActualHeight, "资料卡盖住了操作按钮：" + button.Name);
        }
    }

    private static void RequireSeasonHeadings(MoviePilotSubscriptionPage page)
    {
        var seasons = Get<MoviePilotMediaSeasonsView>(page, "MediaSeasons");
        var heading = Get<TextBlock>(seasons, "SeasonsHeading");
        var groups = Get<TextBlock>(seasons, "EpisodeGroupsHeading");
        Require(groups.Visibility == page.MediaViewModel.GroupsVisibility, "剧集组标题没有跟随组选项隐藏或恢复");
        if (groups.Visibility != Visibility.Visible) return;
        var position = groups.TransformToVisual(heading).TransformPoint(default);
        Require(position.X >= heading.ActualWidth + 12
            && Math.Abs(position.Y + groups.ActualHeight / 2 - heading.ActualHeight / 2) < 1,
            "季与选择剧集组没有在同一行居中对齐");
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
            var scrim = Get<Border>(page, "DetailBackdropScrim");
            var contrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
            Require(contrast || scrim.Background is AcrylicBrush { AlwaysUseFallback: false, Opacity: 1 } glass
                && glass.TintColor.R == 0x12 && glass.TintColor.G == 0x34 && glass.TintColor.B == 0x56
                && Math.Abs(glass.TintOpacity - 0.37) < 0.000001
                && Math.Abs((glass.TintLuminosityOpacity ?? -1) - 0.61) < 0.000001,
                "MP 背景亚克力没有即时采用三项外观设置");
            var buttons = Get<WrapRow>(page, "DetailActions").Children.OfType<Button>().Append(Get<Button>(page, "MoreActions"));
            foreach (var button in buttons)
            {
                // 按钮固定走半透明叠层（2026-11-28 用户令）：只跟颜色与底色浓度，亚克力三项已退役。
                Require(button.Resources["ButtonBackground"] is AcrylicBrush { AlwaysUseFallback: true } fill
                    && (contrast || fill.FallbackColor.R == 0x34 && fill.FallbackColor.G == 0x56
                        && fill.FallbackColor.B == 0x78 && Math.Abs(fill.Opacity - 0.27) < 0.000001),
                    button.Name + " 没有按半透明叠层读取按钮颜色与浓度");
                Require(button.Foreground is SolidColorBrush, button.Name + " 没有独立的可访问前景画刷");
            }
            var buttonFill = Get<Button>(page, "MoreActions").Resources["ButtonBackground"];
            var backdropFill = scrim.Background;
            var scroll = Get<ScrollViewer>(page, "DetailScroll");
            var offset = scroll.VerticalOffset;
            scroll.ChangeView(null, 80, null, true);
            await LayoutAsync(page);
            Require(ReferenceEquals(buttonFill, Get<Button>(page, "MoreActions").Resources["ButtonBackground"])
                && ReferenceEquals(backdropFill, scrim.Background), "滚动刷新前景时重建或重置了按钮／背景材质");
            scroll.ChangeView(null, offset, null, true);
            await LayoutAsync(page);
            ui.ControlBackgroundOpacity = 47;
            ShellPrefs.ApplyAppearance(ui);
            await LayoutAsync(page);
            foreach (var button in buttons)
                Require(button.Resources["ButtonBackground"] is AcrylicBrush { AlwaysUseFallback: true } fill
                    && Math.Abs(fill.Opacity - (contrast ? 1 : 0.47)) < 0.000001,
                    button.Name + " 没有即时跟随半透明叠层的底色不透明度");
            Require(contrast || scrim.Background is AcrylicBrush, "调按钮底色改变了背景图亚克力");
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
                ResizeInspect(width, 1000);
                await LayoutAsync(page);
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
        finally { page.Release(); _root.Children.Remove(page); ResizeInspect(1420, 980); }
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
            await cancelled.ViewModel.ReloadAsync();
            showing = cancelled.ShowAsync();
            await LayoutAsync(cancelled);
            cancelled.ViewModel.Seasons[0].Selected = false;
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

    private async Task MoviePilotMediaBackgroundAsync()
    {
        using var server = new SubscriptionProbeServer { Poster = await FixtureImageAsync() };
        var (settings, service) = SubscriptionService(server);
        settings.Ui.EnableImmersive = true;
        using var settingsService = new SettingsService(null!, settings);
        var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries);
        var page = new MoviePilotSubscriptionPage();
        var originalTheme = ThemeHost.Current.Id;
        _root.Children.Add(page);
        page.Attach(new(service, subscription, Settings: settingsService));
        static Windows.Foundation.Rect Box(UIElement anchor, FrameworkElement element) => element
            .TransformToVisual(anchor)
            .TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
        try
        {
            // 纸面 + 图那一套只活在单列版式里（2026-11-09 起宽版式有图默认走沉浸档，图铺满视口、纸面让开）。
            // 900 宽的页面上内容区是 836，够不到资料卡并排的 960 —— 正是这一档。
            ResizeInspect(900, 1000);
            await UntilAsync(() => page.ViewModel.IsReady && page.MediaViewModel.IsReady && page.MediaViewModel.Backdrop is not null);
            await LayoutAsync(page);

            // 背景这一层照电影详情页那一套（用户令 2026-10-13「参考电影页面的背景图修改订阅页面的背景图」
            // 「下方组件背景也参考电影页面做下滑遮罩」）：图按页宽等比、顶对齐铺在页面顶部；罩子只盖住图那一屏；
            // 图下沿一道黑色渐变（下滑遮罩）；下方组件整段站在不透明的主题纸面上。
            // 这一条此前钉的是「图撑满整页、Height 是 NaN、没有圆角边框」—— 那个前提随本轮改动作废：图现在有定高
            // （DetailHero.PictureHeight），而「按页宽等比」和「盖住整页」本来就是两回事。保留的覆盖是三条读数：
            // 图的高与 Core 那支纯函数逐像素一致、罩子正好盖住图、纸面接在头部下沿上。
            var scroll = Get<ScrollViewer>(page, "DetailScroll");
            var image = Get<Border>(page, "DetailBackdropBand");
            var scrim = Get<Border>(page, "DetailBackdropScrim");
            var fade = Get<Border>(page, "DetailBackdropFade");
            var sheet = Get<StackPanel>(page, "BodySheet");
            var hero = Get<StackPanel>(page, "HeroSection");
            var expected = DetailHero.PictureHeight(scroll.ActualWidth, page.MediaViewModel.BackdropRatio,
                scroll.ActualHeight, page.MediaViewModel.HeroBandHeight);
            var imageBox = Box(page, image);
            var scrimBox = Box(page, scrim);
            var fadeBox = Box(page, fade);
            var sheetBox = Box(page, sheet);
            var heroBox = Box(page, hero);
            Require(Math.Abs(image.ActualWidth - page.ActualWidth) < 2
                && image.VerticalAlignment == VerticalAlignment.Top
                && image.CornerRadius.TopLeft == 0 && image.BorderThickness.Left == 0
                && Math.Abs(image.ActualHeight - expected) < 2
                && image.ActualHeight <= scroll.ActualHeight + 2,
                $"背景图没有按页宽等比铺在页面顶部：图 {image.ActualWidth:0}×{image.ActualHeight:0}、"
                + $"页面 {page.ActualWidth:0}×{page.ActualHeight:0}、该是 {expected:0}");
            Require(Math.Abs(scrimBox.Top - imageBox.Top) < 1.5 && Math.Abs(scrimBox.Height - imageBox.Height) < 1.5,
                $"罩子没有正好盖住图那一屏：罩子 {scrimBox.Top:0}–{scrimBox.Bottom:0}、图 {imageBox.Top:0}–{imageBox.Bottom:0}");
            // 2026-11-16 用户令「不要再是一条 64 像素黑带」：这条渐变与媒体详情页同一支 smoothstep，
            // 整张图从透明开始、最后 20% 收到主题窗口色（1 个透明起点 + 33 个 smoothstep 停点，共 34 个）。
            Require(fadeBox.Height > 0 && Math.Abs(fadeBox.Bottom - imageBox.Bottom) < 1.5
                && fade.Background is LinearGradientBrush { GradientStops.Count: 34 } curve
                && curve.GradientStops[0].Offset == 0 && curve.GradientStops[0].Color.A == 0
                && curve.GradientStops[^1].Offset == 1 && curve.GradientStops[^1].Color.A == 255
                && Math.Abs(curve.GradientStops[1].Offset - 0.8) < 0.001,
                $"图下沿那道下滑遮罩没钉在画面的下沿上，或不再是整图 smoothstep：渐变 {fadeBox.Top:0}–{fadeBox.Bottom:0}、"
                + $"图下沿 {imageBox.Bottom:0}、停点 {(fade.Background as LinearGradientBrush)?.GradientStops.Count}");
            Require(sheet.Background is SolidColorBrush { Color.A: 255 }
                && Math.Abs(sheet.ActualWidth - page.ActualWidth) < 2
                && Math.Abs(sheetBox.Top - heroBox.Bottom) < 1.5
                && Descendants(sheet).OfType<MoviePilotMediaSeasonsView>().Any(),
                $"下方组件没有站在不透明的纸面上：纸 {sheetBox.Top:0}–{sheetBox.Bottom:0}、头部下沿 {heroBox.Bottom:0}");

            var before = image.TransformToVisual(page).TransformPoint(default);
            foreach (var theme in Momoka.Theming.UiThemes.All)
            {
                ThemeHost.Apply(theme.Id); await LayoutAsync(page);
                await SaveSettledFrameAsync(page, $"mp-media-background-{theme.Id}.png");
            }
            var seasons = Get<MoviePilotMediaSeasonsView>(page, "MediaSeasons");
            seasons.StartBringIntoView();
            await LayoutAsync(page);
            RequireSeasonHeadings(page);
            var season = page.MediaViewModel.Seasons.Single(row => row.Files is not null);
            Require(page.MediaViewModel.Seasons.All(row => !row.Expanded), "季列表默认没有收起");
            Require(Descendants(seasons).OfType<Expander>().All(control => !control.IsExpanded), "真实季折叠栏默认展开");
            seasons.ShowSubscriptionFiles();
            await LayoutAsync(page);
            var expander = Descendants(seasons).OfType<Expander>().Single(control => control.IsExpanded);
            var header = Descendants(expander).OfType<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>()
                .Single(control => control.Name == "ExpanderHeader");
            var summary = Descendants((Grid)expander.Header).OfType<TextBlock>().Single(text => text.Text == page.ViewModel.FileSummary);
            var originalSummary = page.ViewModel.FileSummary;
            foreach (var status in new[] { "正在读取文件统计…", "文件统计读取失败", originalSummary })
            {
                page.ViewModel.FileSummary = status;
                await LayoutAsync(page);
                Require(summary.Text == status, "季标题没有同步统计的加载、失败或恢复状态");
                var heart = Descendants((Grid)expander.Header).OfType<Button>().Single(button => button.Name == "SubscribeMediaSeason");
                var summaryLeft = summary.TransformToVisual(heart).TransformPoint(default).X;
                Require(summaryLeft + summary.ActualWidth <= 0 && summary.ActualWidth > 0,
                    "季入库摘要没有完整排在爱心左侧");
                Require(!Descendants((Grid)expander.Header).OfType<TextBlock>().Any(text => text.Text.StartsWith("首播于", StringComparison.Ordinal)),
                    "详情季标题仍显示首播日期和季评分");
            }
            foreach (var theme in Momoka.Theming.UiThemes.All)
            {
                ThemeHost.Apply(theme.Id);
                foreach (var expanded in new[] { false, true })
                {
                    // 操作真实头部控件，验证模板到视图模型的双向绑定；不移动用户的鼠标。
                    header.IsChecked = expanded;
                    await LayoutAsync(page);
                    Require(expander.IsExpanded == expanded && season.Expanded == expanded, "季折叠状态未同步");
                    Require(summary.Text == originalSummary, "折叠切换丢失了入库摘要");
                    Require(Get<StackPanel>(page, "SeasonPanel").Background is SolidColorBrush { Color.A: > 0 }
                        or AcrylicBrush { Opacity: 1 },
                        "整个季区域的卡片底在沉浸模式被隐藏");
                    Require(header.Background is AcrylicBrush headerBrush
                        && headerBrush.TintColor == ThemeHost.ToColor(theme.Colors.SurfaceAlt)
                        && expander.Background is AcrylicBrush contentBrush
                        && contentBrush.TintColor == headerBrush.TintColor, "季标题与展开区域没有使用当前主题亚克力");
                    foreach (var group in Descendants(seasons).OfType<Button>().Where(button => button.Name == "SwitchEpisodeGroup"))
                        Require(group.Background is AcrylicBrush && group.Resources["ButtonBackgroundDisabled"] is AcrylicBrush,
                            "剧集组选中或未选中卡片缺少亚克力");
                    var offset = seasons.TransformToVisual((UIElement)scroll.Content).TransformPoint(default).Y;
                    scroll.ChangeView(null, offset - 16, null, true);
                    await LayoutAsync(page);
                    await SaveProbeScreenAsync($"mp-season-{theme.Id}-{(expanded ? "expanded" : "collapsed")}-screen.png");
                }
            }
            scroll.ChangeView(null, 300, null, true);
            await LayoutAsync(page);
            var after = image.TransformToVisual(page).TransformPoint(default);
            Require(before.Y == after.Y && before.X == after.X, "背景跟着正文滚走");
        }
        finally { page.Release(); _root.Children.Remove(page); ThemeHost.Apply(originalTheme); ResizeInspect(1420, 980); }
    }

    /// <summary>
    /// 订阅详情页的两种显示模式（2026-11-03 用户令「给 mp 订阅页面也增强大窗模式」；2026-11-09 用户令
    /// 「给 MP 订阅也新增沉浸模式还有简洁模式」）。
    /// <para>
    /// 宽版式、有图时：沉浸模式把正文纸面换成半透明洗色、面板的底与框淡到 0、头部不再撑第一屏、背景铺到
    /// 窗口下沿并抬到 0.96，图下沿的黑色渐变收起；设置里改成简洁模式后当场收起背景图、头部换成一张卡面
    /// （底色、内边距、简介不再压在卡底），纸面与面板回来。窗口收窄成单列后两种模式各看一遍：沉浸仍是
    /// 「图 + 纸面」，简洁仍然没有图。最后切回沉浸、拉宽，确认同一页不用重开就回到沉浸档。
    /// </para>
    /// <para>
    /// 从前那套「窗口铺开／图快被裁」的门槛与过渡动画随判据收进开关一起退役：翻面只有设置与宽窄两条来路，
    /// 两条都换整套版面，所以这里断言的是终值，不再数动画。
    /// </para>
    /// </summary>
    private async Task MoviePilotSubscriptionShowcaseAsync()
    {
        using var server = new SubscriptionProbeServer { Poster = await FixtureImageAsync(), Related = true };
        var (settings, service) = SubscriptionService(server);
        settings.Ui.EnableImmersive = true;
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
            var backdrop = Get<Grid>(page, "DetailBackdropRoot");
            var image = Get<Border>(page, "DetailBackdropBand");
            var fade = Get<Border>(page, "DetailBackdropFade");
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

            // 显式沉浸夹具：宽版式一成立就铺图，不必先把窗口最大化。
            Require(media.Immersive && media.Showcase && media.WideLayout,
                $"宽版式下没有进入沉浸档：开关 {media.Immersive}、宽版式 {media.WideLayout}、沉浸 {media.Showcase}");
            Require(backdrop.Visibility == Visibility.Visible, "沉浸档没有画背景图");
            Require(sheet.Background is SolidColorBrush { Color.A: 0 },
                "沉浸档正文仍有独立底色，上下背景出现分层");
            Require(panel.Background is AcrylicBrush { Opacity: 0 } or SolidColorBrush { Opacity: 0 },
                "沉浸档的正文面板底没有淡到 0");
            Require(fade.Visibility == Visibility.Collapsed, "沉浸档图下沿的黑色渐变没有收起");
            Require(!media.ShowShelfLines, "沉浸档的货架标题仍然画着横线");
            // 2026-11-14 用户令「去掉订阅详情页的卡片」：头部这一叠直接落在剧照上。
            Require(!Descendants(Get<StackPanel>(page, "BodyPrimary")).OfType<SystemBackdropElement>().Any(),
                "沉浸档的头部仍挂着局部材质卡面");
            RequireSubscriptionBodyLayout(page, true);
            Require(ReferenceEquals(facts.Parent, Get<Grid>(page, "BodyRow")), "资料卡没有留在正文右列完整展示");
            foreach (var width in new[] { 600, 1024, 1240 })
            {
                ResizeProbeClient(width, 1000);
                await UntilAsync(() => Math.Abs(page.ActualWidth - width) <= 2);
                await LayoutAsync(page);
                RequireSubscriptionBodyLayout(page, media.WideLayout);
                await SaveProbeScreenAsync($"mp-subscription-breakpoint-{width}-screen.png");
            }
            await CheckSubscriptionAppearanceAsync(page, settings.Ui);
            Require(hero.MinHeight <= 0.5, "沉浸档的头部仍在按背景图让开第一屏");
            Require(Math.Abs(image.Opacity - DetailHero.ShowcaseBackdropOpacity) < 0.001,
                $"沉浸档的背景不透明度不是 {DetailHero.ShowcaseBackdropOpacity}：{image.Opacity:0.###}");
            var expectedImage = DetailHero.ImmersivePictureHeight(media.Viewport, media.HeaderLift);
            Require(Math.Abs(image.ActualHeight - expectedImage) < 2,
                $"沉浸档的背景没有铺到窗口下沿：图 {image.ActualHeight:0}、该是 {expectedImage:0}");
            Require(Math.Abs(facts.ActualWidth - 288) < 1 && Math.Abs(Bounds(facts, sheet).Right - sheet.ActualWidth + sheet.Padding.Right) < 1,
                "沉浸档的资料卡没有并排在右端");
            readings.Add($"沉浸 1240：视口 {media.Viewport:0}、图 {image.ActualHeight:0}、头部 {hero.ActualHeight:0}、"
                + $"纸面透明度 {(sheet.Background as SolidColorBrush)?.Color.A}、面板 {panel.Background.Opacity:0.##}");
            await SaveProbeScreenAsync("mp-subscription-mode-immersive-1240.png");

            // ---- 设置里改成简洁模式：当场收图、头部换成渐隐背景 ----
            settings.Ui.EnableImmersive = false;
            ShellPrefs.ApplyAppearance(settings.Ui);
            await UntilAsync(() => media.Plain && !media.Showcase);
            await LayoutAsync(page);
            Require(backdrop.Visibility == Visibility.Collapsed, "简洁模式仍铺着背景图");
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
            Require(fade.Visibility == Visibility.Collapsed, "简洁模式没有图，图下沿的渐变却还画着");
            // 简洁模式的按钮同样是那支固定面色（2026-11-11 用户令），不读按钮颜色与浓度（亚克力参数已于 2026-11-28 退役）。
            RequireFixedSurface(Get<WrapRow>(page, "DetailActions").Children.OfType<Button>());
            Require(hero.MinHeight <= 0.5, "简洁模式仍按背景图让开第一屏");
            Require(overview.VerticalAlignment == VerticalAlignment.Top, "简洁模式的简介没有顶对齐");
            Require(strips.Count > 0 && strips[^1] == TitleStrip.PagePainted, "简洁模式的标题栏没有回到页面字色");
            readings.Add($"简洁 1240：纸面透明度 {(sheet.Background as SolidColorBrush)?.Color.A}、"
                + $"面板 {panel.Background?.Opacity ?? 0:0.##}、资料卡 {facts.ActualWidth:0}");
            foreach (var theme in Momoka.Theming.UiThemes.All)
            {
                ThemeHost.Apply(theme.Id);
                await LayoutAsync(page);
                Require(sheet.Background is SolidColorBrush { Color.A: 0 }, "换主题后正文挡住了窗口画布");
                await SaveProbeScreenAsync($"mp-subscription-mica-{theme.Id}-1240-screen.png");
            }
            await SaveProbeScreenAsync("mp-subscription-mode-plain-1240.png");

            // ---- 简洁模式收窄成单列：资料卡在正文上方铺满，仍然不铺图 ----
            ResizeProbeClient(760, 1000);
            await UntilAsync(() => !media.WideLayout);
            await LayoutAsync(page);
            Require(media.Plain && !media.Showcase && backdrop.Visibility == Visibility.Collapsed,
                "简洁模式窄窗又铺回了背景图");
            Require(Get<Grid>(page, "StoreBackdrop").Visibility == Visibility.Visible,
                "MP 商店模式窄窗丢失顶部背景");
            RequireSubscriptionBodyLayout(page, false);
            foreach (var theme in Momoka.Theming.UiThemes.All)
            {
                ThemeHost.Apply(theme.Id);
                await LayoutAsync(page);
                Require(sheet.Background is SolidColorBrush { Color.A: 0 }, "窄窗换主题后正文挡住了窗口画布");
                await SaveProbeScreenAsync($"mp-subscription-mica-{theme.Id}-760-screen.png");
            }
            await SaveProbeScreenAsync("mp-subscription-mode-plain-760.png");

            // ---- 窄窗切回沉浸：图回来，但仍是「图 + 纸面」（单列不参与沉浸档） ----
            settings.Ui.EnableImmersive = true;
            ShellPrefs.ApplyAppearance(settings.Ui);
            await UntilAsync(() => media.Immersive && !media.Showcase);
            await LayoutAsync(page);
            Require(backdrop.Visibility == Visibility.Visible, "窄窗沉浸模式没有背景图");
            Require(sheet.Background is SolidColorBrush { Color.A: 255 }, "窄窗沉浸模式的正文纸不是不透明");
            Require(overview.VerticalAlignment == VerticalAlignment.Top, "窄窗沉浸模式的简介没有顶对齐");
            RequireSubscriptionBodyLayout(page, false);
            Require(Get<Border>(page, "DetailBackdropScrim").Background is SolidColorBrush,
                "窄窗背景仍在使用亚克力而非实色阅读罩");
            // 切回沉浸模式：按钮固定走半透明叠层，跟底色浓度走（简洁模式那套固定玻璃不再生效）。
            if (!new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
                Require(Get<WrapRow>(page, "DetailActions").Children.OfType<Button>().First()
                    .Resources["ButtonBackground"] is AcrylicBrush { AlwaysUseFallback: true } restoredFill
                    && Math.Abs(restoredFill.Opacity - settings.Ui.ControlBackgroundOpacity / 100) < 0.000001,
                    "切回沉浸模式后按钮没有回到半透明叠层");
            Require(strips.Count > 0 && strips[^1] == TitleStrip.OnScrim, "有图的窄窗没有把标题栏换成浅墨");
            readings.Add($"沉浸 760：页宽 {media.PageWidth:0}、图 {image.ActualHeight:0}、头部下限 {hero.MinHeight:0}");
            await SaveProbeScreenAsync("mp-subscription-mode-immersive-760.png");

            // ---- 拉宽回沉浸档：同一页、不重开 ----
            ResizeProbeClient(1240, 1000);
            await UntilAsync(() => media.WideLayout && media.Showcase);
            await LayoutAsync(page);
            Require(sheet.Background is SolidColorBrush { Color.A: 0 }
                && (panel.Background is AcrylicBrush { Opacity: 0 } or SolidColorBrush { Opacity: 0 }),
                "拉宽回沉浸档后纸面或面板没有跟着翻");
            RequireSubscriptionBodyLayout(page, true);
            await SaveProbeScreenAsync("mp-subscription-mode-immersive-wide.png");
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
        fixture.Settings.MoviePilot.Enabled = true;
        fixture.Settings.MoviePilot.Url = "https://moviepilot.invalid:3001";
        fixture.Settings.MoviePilot.Username = "fixture";
        new Momoka.Configuration.MoviePilotCredentials(Momoka.Configuration.PassthroughSecretProtector.Instance).SetPassword(fixture.Settings.MoviePilot, "fixture");
        var service = (MoviePilotService)fixture.Services.GetService(typeof(MoviePilotService))!;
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
