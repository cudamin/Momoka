using System.Net;
using System.Runtime.InteropServices.WindowsRuntime;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task WaitDetailPageSizeAsync(DetailPage page, int width, string stage)
    {
        var body = Get<ScrollView>(page, "Body");
        for (var attempt = 0; attempt < 80; attempt++)
        {
            page.UpdateLayout();
            var clientWidth = _window!.ClientSize.Width / _root.XamlRoot.RasterizationScale;
            if (StoreDetailProbeEvidence.PageSizeMatches(width, clientWidth, page.ActualWidth, body.ActualWidth, page.ViewModel.PageWidth))
                return;
            await Task.Delay(25);
        }
        var content = Get<Grid>(page, "StoreScrollContent");
        throw new TimeoutException($"{stage}：目标{width}，客户区{_window!.ClientSize.Width}，页{page.ActualWidth:0.##}，"
            + $"Body{body.ActualWidth:0.##}/视口{body.ViewportWidth:0.##}，VM{page.ViewModel.PageWidth:0.##}，"
            + $"内容{content.ActualWidth:0.##}/Width{content.Width:0.##}，商店{page.ViewModel.StoreMode}，缩放{_root.XamlRoot.RasterizationScale:0.##}");
    }

    /// <summary>真实设置模板的排序、显隐、两阶段提交及重入；仅操作本次隔离夹具。</summary>
    private async Task DetailCustomizationSettingsAsync()
    {
        using var fixture = CreateFixture();
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        var paths = CreateProbePaths("detail-customization-settings");
        var page = CreateMotionSettingsPage(fixture, moviePilot, paths);
        using var motionPreference = new ProbeMotionScope();
        var readings = new List<string>();
        _root.Children.Add(page);
        try
        {
            BeginSettingsFixtureVisit(page);
            await page.ViewModel.ReloadAsync();
            Require(page.ViewModel.Sections.Where(section => section.Category == "关于")
                    .SelectMany(section => section.Rows).All(row => !row.Label.Contains("弹弹play", StringComparison.Ordinal)),
                "关于仍有弹弹play来源行");
            page.SelectedCategory = "界面";
            HomeMotion.ApplyPreference(true);
            foreach (var width in new[] { 1100, 760 })
            {
                await LayoutAtClientSizeAsync(page, width, 900);
                await WaitForSettingsSettledAsync(page);
                foreach (var (title, type, count) in new[]
                {
                    ("剧页面卡片", EmbyItemType.Series, 5),
                    // 集页 2026-11-09 起没有「更多类似」（用户令），设置页那一行只剩 集列表／其他信息／演职人员。
                    ("单集页面卡片", EmbyItemType.Episode, 3),
                    ("电影页面卡片", EmbyItemType.Movie, 3)
                })
                {
                    var section = page.ViewModel.Sections.Single(card => card.Title == title);
                    var row = section.Rows.OfType<SettingHomeLayoutRow>().Single();
                    var list = Descendants(page).OfType<ListView>()
                        .Single(control => ReferenceEquals(control.ItemsSource, row.Rows));
                    Require(row.EnableSpring && row.Rows.Count == count && list.CanDragItems && list.CanReorderItems
                        && list.AllowDrop && ReferenceEquals(list.Tag, row), title + " 未完整接入拖拽排序");
                    list.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.3 });
                    await LayoutAsync(list);
                    Require(list.ActualHeight >= row.ListHeight - 1 && list.ActualWidth > 0,
                        title + " 排序表没有展开完整行高");
                    var first = row.Rows[0];
                    var firstContainer = (ListViewItem)list.ContainerFromItem(first);
                    var down = Descendants(firstContainer).OfType<Button>().Single(button => button.IsEnabled);
                    ((IInvokeProvider)new ButtonAutomationPeer(down).GetPattern(PatternInterface.Invoke)).Invoke();
                    if (HomeMotion.AnimationsEnabled) await UntilAsync(() => page.HasPrioritySpring(list));
                    await UntilAsync(() => !page.HasPrioritySpring(list));
                    Require(row.Rows[1] == first && Stored(type).Select(card => card.Key)
                        .SequenceEqual(row.Rows.Select(card => card.Key)), title + " 箭头没有保存实际次序");
                    var check = Descendants((ListViewItem)list.ContainerFromItem(first)).OfType<CheckBox>().Single();
                    check.IsChecked = false;
                    await UntilAsync(() => !first.Visible);
                    Require(!Stored(type).Single(card => card.Key == first.Key).Visible, title + " 复选框没有保存隐藏");

                    var before = Stored(type).Select(card => (card.Key, card.Visible)).ToArray();
                    var motion = Get<Dictionary<ListView, SettingsPriorityMotion>>(page, "_priorityMotions")[list];
                    motion.BeginDrag();
                    var dragged = row.Rows[0];
                    row.Rows.RemoveAt(0);
                    Require(Stored(type).Select(card => (card.Key, card.Visible)).SequenceEqual(before),
                        title + " 拖拽中间把缺项快照写入设置");
                    row.Rows.Add(dragged);
                    motion.EndDrag();
                    await UntilAsync(() => !page.HasPrioritySpring(list));
                    Require(Stored(type).Select(card => (card.Key, card.Visible))
                        .SequenceEqual(row.Rows.Select(card => (card.Key, card.Visible))), title + " 拖拽完成未保存最终次序");
                    var restored = row.Rows.ToArray();
                    motion.BeginDrag();
                    row.Rows.RemoveAt(0);
                    motion.EndDrag();
                    Require(row.Rows.SequenceEqual(restored), title + " 中断拖拽没有还原完整集合");
                    motion.BeginDrag();
                    motion.EndDrag();
                    Require(row.Rows.SequenceEqual(restored), title + " 取消拖拽改变了顺序");
                    // 原生完成事件若漏发，下一次独立编辑也必须结束旧事务并写回。
                    row.BeginReorder();
                    first.Visible = true;
                    Require(Stored(type).Single(card => card.Key == first.Key).Visible,
                        title + " 拖拽完成事件漏发后勾选不能保存");
                    row.BeginReorder();
                    row.Rows[0].DownCommand.Execute(null);
                    Require(Stored(type).Select(card => card.Key).SequenceEqual(row.Rows.Select(card => card.Key)),
                        title + " 拖拽完成事件漏发后箭头不能保存");
                    // 列表的拖拽视觉是一层 Canvas Popup；事务结束后它不参与下面任何读数，先关掉，
                    // 免得下一张详情页截图把它算成未声明遮挡。
                    foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot).ToArray())
                        popup.IsOpen = false;

                    HomeMotion.ApplyPreference(false);
                    row.Rows[0].DownCommand.Execute(null);
                    await LayoutAsync(list);
                    Require(!page.HasPrioritySpring(list) && Stored(type).Select(card => card.Key)
                        .SequenceEqual(row.Rows.Select(card => card.Key)), title + " 关闭动画后无法保存换位");
                    Require(Descendants(list).OfType<FrameworkElement>().Where(element => element.Name == "CardOrderRoot")
                        .All(element => element.RenderTransform is TranslateTransform { Y: 0 }), title + " 关闭动画遗留位移");
                    first.Visible = true;
                    HomeMotion.ApplyPreference(true);
                    await LayoutAsync(list);
                    await SaveProbeScreenAsync($"settings-detail-cards-{type}-{width}.png");
                    readings.Add($"{title}/{width}：{string.Join(',', row.Rows.Select(card => card.Key))}，拖中完整、完成保存、取消恢复");
                }
            }

            // 「详情页内容」那张新卡（用户令 2026-11-09）：演职人员开关默认关，拨一下写回设置、再拨回来。
            var contentCard = page.ViewModel.Sections.Single(section => section.Title == "详情页内容");
            var castRow = contentCard.Rows.OfType<SettingToggleRow>().Single(row => row.Label == "隐藏没有封面的演职人员");
            var castHost = Descendants(page).OfType<ContentPresenter>().Single(item => ReferenceEquals(item.Content, castRow));
            castHost.StartBringIntoView();
            await LayoutAsync(castHost);
            var castToggle = Descendants(castHost).OfType<ToggleSwitch>().Single();
            Require(!castToggle.IsOn && !fixture.Settings.Ui.HideCastWithoutPortrait, "隐藏没有封面的演职人员不是默认关");
            castToggle.IsOn = true;
            await UntilAsync(() => fixture.Settings.Ui.HideCastWithoutPortrait);
            castToggle.IsOn = false;
            await UntilAsync(() => !fixture.Settings.Ui.HideCastWithoutPortrait);
            readings.Add("详情页内容：隐藏没有封面的演职人员默认关，开与关都写回设置");

            var tables = page.ViewModel.DetailCards.ToArray();
            page.ReleaseHosted();
            BeginSettingsFixtureVisit(page);
            page.SelectedCategory = "界面";
            await LayoutAsync(page);
            Require(tables.SequenceEqual(page.ViewModel.DetailCards), "缓存设置页重入重建卡片排序表");
            foreach (var (title, type) in new[] { ("剧页面卡片", EmbyItemType.Series), ("单集页面卡片", EmbyItemType.Episode), ("电影页面卡片", EmbyItemType.Movie) })
            {
                var row = page.ViewModel.Sections.Single(card => card.Title == title).Rows.OfType<SettingHomeLayoutRow>().Single();
                Require(Stored(type).Select(card => (card.Key, card.Visible))
                    .SequenceEqual(row.Rows.Select(card => (card.Key, card.Visible))), title + " 重入丢失偏好");
            }
            var appearance = page.ViewModel.Sections.Single(section => section.Title == "详情页外观");
            // 2026-12-21 用户令「移除沉浸模式和相关代码」：「详情页显示模式」选择行与只属于沉浸模式的
            // 按钮底色、背景亚克力参数行一并退役；商店版式成为唯一版式，「详情页外观」只剩「右上角显示」一行。
            Require(appearance.Rows.Count == 1 && appearance.Rows[0].Label == "右上角显示"
                && appearance.Rows[0] is SettingChoiceRow { Selected.Label: "背景图/预告" },
                "详情页外观没有只剩「右上角显示」这一行：" + string.Join('|', appearance.Rows.Select(row => row.Label)));
            Require(appearance.Rows.OfType<SettingChoiceRow>().All(row => row.Label != "详情页显示模式")
                && appearance.Rows.OfType<SettingSliderRow>().All(row => row.Label is not ("按钮与选择框底色不透明度（%）" or "背景染色不透明度（%）" or "背景明暗不透明度（%）")),
                "详情页显示模式或沉浸专属的按钮/背景参数行没有退役");
            var cornerRow = (SettingChoiceRow)appearance.Rows[0];
            cornerRow.Selected = cornerRow.Choices.Single(choice => choice.Label == "艺术图");
            await UntilAsync(() => fixture.Settings.Ui.StoreCornerArt);
            Require(appearance.Rows.Count == 1 && appearance.Rows[0] is SettingChoiceRow { Selected.Label: "艺术图" },
                "右上角显示选择艺术图没有写回设置");
            cornerRow = (SettingChoiceRow)appearance.Rows[0];
            cornerRow.Selected = cornerRow.Choices.Single(choice => choice.Label == "背景图/预告");
            await UntilAsync(() => !fixture.Settings.Ui.StoreCornerArt);
            // 截图取景对着卡头：只 bring 行的话卡片标题会被卷到视口上面，看不出这一行属于哪张卡。
            var appearanceTitle = Descendants(page).OfType<TextBlock>().First(item => item.Text == "详情页外观");
            appearanceTitle.StartBringIntoView();
            await LayoutAsync(appearanceTitle);
            await SaveProbeScreenAsync("settings-detail-appearance-screen.png");
            Require(fixture.Actions.Plays == 0, "设置自定义探针意外请求播放");

            IReadOnlyList<DetailCardSetting> Stored(string type) => type switch
            {
                EmbyItemType.Series => fixture.Settings.Ui.SeriesCards,
                EmbyItemType.Episode => fixture.Settings.Ui.EpisodeCards,
                _ => fixture.Settings.Ui.MovieCards
            };
        }
        finally
        {
            page.Release();
            _root.Children.Remove(page);
            motionPreference.Restore();
            ResizeInspect(1420, 980);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "detail-customization-settings.txt"), readings);
        }
    }

    /// <summary>三种详情页的实际卡片顺序、隐藏恢复、即时外观及大屏模式；媒体与图片全部是假传输。</summary>
    private async Task DetailCustomizationPagesAsync(string itemType)
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        if (_window!.IsMaximized) _window.ToggleMaximize();
        var image = await FixtureImageAsync(1600, 900);
        var series = SeriesWithInfo("custom-show", "卡片自定义剧集", ["剧情"], "离线工作室", 2);
        series.Overview = "用于核对卡片顺序、隐藏恢复与背景透明度的离线页面。";
        series.BackdropImageTags.Add("fixture");
        series.ImageTags["Primary"] = "fixture";
        var seasons = new[] { SeasonOf(series, "custom-s1", 1), SeasonOf(series, "custom-s2", 2) };
        var episodes = seasons.ToDictionary(season => season.Id, season => EpisodesOf(series, season));
        var episode = EpisodeDetail(episodes[seasons[0].Id][0]);
        episode.People = series.People;
        episode.BackdropImageTags.Add("fixture");
        episode.ImageTags["Primary"] = "fixture";
        var movie = new EmbyItem
        {
            Id = "custom-movie",
            Name = "卡片自定义电影",
            Type = EmbyItemType.Movie,
            Overview = series.Overview,
            People = series.People,
            MediaSources = episode.MediaSources,
            BackdropImageTags = ["fixture"],
            ImageTags = new() { ["Primary"] = "fixture" },
            Genres = ["剧情"],
            RunTimeTicks = TimeSpan.FromMinutes(90).Ticks
        };
        var known = new[] { series, movie, episode }.Concat(seasons)
            .Concat(episodes.Values.SelectMany(items => items).Where(item => item.Id != episode.Id).Select(EpisodeDetail))
            .ToDictionary(item => item.Id, StringComparer.Ordinal);
        var reads = 0;
        fixture.Transport.Reply = (request, _) =>
        {
            reads++;
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(image) });
            if (path.EndsWith("/Similar", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = new[] { movie }, TotalRecordCount = 1 }));
            var index = path.IndexOf("/Items/", StringComparison.Ordinal);
            if (index >= 0 && known.TryGetValue(path[(index + "/Items/".Length)..], out var item))
                return Task.FromResult(Json(item));
            if (path.Contains("/Shows/" + series.Id + "/", StringComparison.Ordinal))
                return Task.FromResult(SeriesPart(path, request.RequestUri!.Query, seasons, episodes));
            return Task.FromResult(FakeTransport.Standard(request));
        };
        var frame = new Frame();
        var readings = new List<string>();
        var savedTheme = ThemeHost.Current;
        using var motionPreference = new ProbeMotionScope();
        _root.Children.Add(frame);
        HomeMotion.ApplyPreference(false);
        try
        {
            foreach (var item in DetailCustomizationProbeCases.Select([series, episode, movie], itemType))
            {
                Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, item)), "自定义详情导航失败");
                var page = (DetailPage)frame.Content;
                page.AttachWindow(_window);
                await UntilAsync(() => page.IsReady && page.ViewModel.HeroImage is not null);
                await LayoutAsync(page);
                var readingNames = new[] { "ScoreText", "CriticScoreText", "HeroFacts", "Overview", "DetailVideoText", "GenreLine" };
                try
                {
                    await UntilAsync(() => DetailCustomizationProbeCases.Ready(Get<bool>(page, "_readingQueued"),
                        Get<bool>(page, "_appearanceObserved"), page.ViewModel.HeroImage is not null,
                        readingNames.Select(name => Get<TextBlock>(page, name))
                            .Where(node => node.Visibility == Visibility.Visible && node.ActualWidth > 0 && node.ActualHeight > 0)
                            .Select(node =>
                            {
                                var expected = CustomizationForeground(node);
                                return node.Foreground is SolidColorBrush brush && brush.Color == expected;
                            })));
                }
                catch (TimeoutException)
                {
                    File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "detail-reading-ready.txt"),
                        $"{itemType}: queued={Get<bool>(page, "_readingQueued")}, observed={Get<bool>(page, "_appearanceObserved")}, imageReady={page.ViewModel.HeroImage is not null}\n"
                        + string.Join("\n", readingNames.Select(name =>
                        {
                            var node = Get<TextBlock>(page, name);
                            return $"{name}: actual={(node.Foreground as SolidColorBrush)?.Color}, background={Call(page, "ReadingBackground", node)}, {node.ActualWidth:0.###}x{node.ActualHeight:0.###}";
                        })) + "\n");
                    throw;
                }
                foreach (var name in readingNames)
                {
                    var node = Get<TextBlock>(page, name);
                    if (node.Visibility != Visibility.Visible || node.ActualWidth <= 0 || node.ActualHeight <= 0) continue;
                    var expectedInk = CustomizationForeground(node);
                    Require(node.Foreground is SolidColorBrush text && text.Color == expectedInk,
                        name + $" 没有恢复默认文字颜色：实际{(node.Foreground as SolidColorBrush)?.Color}，预期{expectedInk}");
                }
                var sheet = Get<StackPanel>(page, "BodySheet");
                var originalPanels = sheet.Children.OfType<StackPanel>().ToArray();
                CheckDetailPanelMaterials(page, "初次呈现");
                var materialSource = Get<Border>(page, "StoreCardMaterialSource");
                var originalMaterial = materialSource.Background;
                try
                {
                    materialSource.Background = new SolidColorBrush(Microsoft.UI.Colors.White);
                    Require(materialSource.Background is SolidColorBrush { Color: var white } && white == Microsoft.UI.Colors.White,
                        "商店卡片材料源没有切换到实色");
                    RequireDetailPanelMaterials(page, "系统实色回退");
                }
                finally { materialSource.Background = originalMaterial; }
                RequireDetailPanelMaterials(page, "系统资源恢复");
                var expected = DetailLayout.For(fixture.Settings.Ui, item.Type).Reverse()
                    .Select(card => new DetailCardSetting { Key = card.Key, Visible = card.Visible }).ToList();
                // 信息卡置于中间，隐藏后用后继卡片的位置验证不占位，也覆盖电影页。
                var infoSetting = expected.Single(card => card.Key == "info");
                expected.Remove(infoSetting);
                expected.Insert(1, infoSetting);
                SetCards(item.Type, expected);
                ShellPrefs.ApplyDetailLayout(fixture.Settings.Ui);
                await LayoutAsync(page);
                RequireCardOrder(page, expected.Select(card => card.Key));
                Require(originalPanels.All(panel => sheet.Children.Contains(panel)), "排序重建了原有卡片实例");
                Require(sheet.Children[sheet.Children.Count - 1] == Get<UIElement>(page, "FooterBanner"), "卡片排序移动了尾图");

                // 「隐藏没有封面的演职人员」（用户令 2026-11-09）：夹具里一个带头像、一个没有。开着时那一排只剩
                // 有头像的那位，关掉后两个人回来 —— 当场生效，不用重进页面。
                var cast = page.ViewModel.CastShelf!;
                var castPanel = Get<StackPanel>(page, "CastPanel");
                Require(cast.Cards.Count == 2 && cast.Cards.Select(card => card.Item.Id).SequenceEqual(["person-1", "person-2"]),
                    $"{item.Type} 演职人员不是夹具里那两个人：{string.Join(',', cast.Cards.Select(card => card.Item.Id))}");
                fixture.Settings.Ui.HideCastWithoutPortrait = true;
                ShellPrefs.ApplyDetailCast(fixture.Settings.Ui);
                await UntilAsync(() => cast.Cards.Count == 1);
                Require(castPanel.Visibility == Visibility.Visible && castPanel.ActualHeight > 0,
                    $"{item.Type} 只剩一张有头像的脸时演职人员卡被收起");
                Require(cast.Cards[0].Item.Id == "person-1" && cast.Cards[0].Item.PrimaryImageTag == "fixture",
                    $"{item.Type} 隐藏没有封面时留下了没有头像的人：{cast.Cards[0].Item.Id}");
                fixture.Settings.Ui.HideCastWithoutPortrait = false;
                ShellPrefs.ApplyDetailCast(fixture.Settings.Ui);
                await UntilAsync(() => cast.Cards.Count == 2);
                Require(castPanel.Visibility == Visibility.Visible, $"{item.Type} 关掉隐藏后演职人员卡没有回来");

                foreach (var width in new[] { 1100, 760 })
                {
                    await ResizeResponsiveAsync(page, width, 820);
                    await WaitDetailPageSizeAsync(page, width, "自定义卡片缩放");
                    await LayoutAsync(page);
                    CheckDetailPanelMaterials(page, "自定义卡片缩放");
                    RequireCardOrder(page, expected.Select(card => card.Key));
                    var info = Get<StackPanel>(page, "InfoPanel");
                    Require(info.Visibility == Visibility.Visible && info.ActualHeight > 0, "信息卡未呈现夹具内容");
                    var infoIndex = sheet.Children.IndexOf(info);
                    var following = sheet.Children.Skip(infoIndex + 1).OfType<FrameworkElement>()
                        .FirstOrDefault(element => element.Visibility == Visibility.Visible);
                    var previousTop = following?.TransformToVisual(sheet).TransformPoint(default).Y;
                    var previousHeight = info.ActualHeight;
                    var before = expected.Select(card => card.Key).ToArray();
                    expected.Single(card => card.Key == "info").Visible = false;
                    ShellPrefs.ApplyDetailLayout(fixture.Settings.Ui);
                    await LayoutAsync(page);
                    Require(info.Visibility == Visibility.Collapsed, "信息卡未隐藏");
                    // Collapsed 的 ActualHeight 可能保留旧 RenderSize；量下一可见兄弟的真实位置，证明空位也收走了。
                    if (following is not null && previousTop is { } top)
                    {
                        var nextTop = following.TransformToVisual(sheet).TransformPoint(default).Y;
                        Require(nextTop <= top - previousHeight + 1, "隐藏信息卡后后续卡片没有上移");
                    }
                    RequireCardOrder(page, before);
                    await ScrollProbeAsync(Get<ScrollView>(page, "Body"), 0);
                    await SaveProbeScreenAsync($"detail-customization-{item.Type}-{width}-hidden.png");
                    expected.Single(card => card.Key == "info").Visible = true;
                    ShellPrefs.ApplyDetailLayout(fixture.Settings.Ui);
                    await LayoutAsync(page);
                    Require(info.Visibility == Visibility.Visible && info.ActualHeight > 0, "恢复信息卡未原位出现");
                    if (following is not null && previousTop is { } restoredTop)
                        Require(Math.Abs(following.TransformToVisual(sheet).TransformPoint(default).Y - restoredTop) < 1,
                            "恢复信息卡后后继卡片没有返回原位置");
                    RequireCardOrder(page, before);
                    var scroll = Get<ScrollView>(page, "Body");
                    var first = sheet.Children.OfType<FrameworkElement>().First(element => element.Visibility == Visibility.Visible);
                    var content = (UIElement)scroll.Content;
                    await ScrollProbeAsync(scroll, first.TransformToVisual(content).TransformPoint(default).Y);
                    await SaveProbeScreenAsync($"detail-customization-{item.Type}-{width}-restored.png");
                }
                await ResizeResponsiveAsync(page, 1100, 1120);
                await WaitDetailPageSizeAsync(page, 1100, "背景染色前");
                await ScrollProbeAsync(Get<ScrollView>(page, "Body"), 0);
                // 背景固定商店版式（2026-12-21 沉浸模式退役）：整页背景恒不出现，只核卡面与按钮材质。
                fixture.Settings.Ui.BackdropTintOpacity = 45;
                fixture.Settings.Ui.BackdropTintLuminosityOpacity = 45;
                ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
                await LayoutAsync(page);
                RequireCustomizationLayout(page, item);
                Require(page.ViewModel.StoreMode && !page.ViewModel.BackdropShown && page.ViewModel.HeroCardShown,
                    "宽窗详情没有停留在商店版式");
                RequireDetailPanelMaterials(page, "背景染色前");
                var masked = page.ViewModel.BackdropShown;
                await CheckSimpleControlMaterialAsync(page, fixture.Settings.Ui);
                ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
                await LayoutAsync(page);
                Require(page.ViewModel.StoreMode && !page.ViewModel.BackdropShown, "宽窗详情没有保持商店版式");
                var band = Get<Grid>(page, "HeroBand");
                var heroHeight = band.ActualHeight;
                // 0 档是「这块材料什么都不盖」，不是「把图收走」：画面照旧站在那儿。
                fixture.Settings.Ui.BackdropTintOpacity = 0;
                fixture.Settings.Ui.BackdropTintLuminosityOpacity = 0;
                ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
                await LayoutAsync(page);
                if (masked)
                {
                    RequireBackdropAcrylic(page, 0, 0);
                }
                Require(Math.Abs(band.ActualHeight - heroHeight) < 0.5, "改动染色参数改变了头图那一格的高");
                await SaveProbeScreenAsync($"detail-customization-{item.Type}-backdrop-clear.png");
                fixture.Settings.Ui.BackdropTintOpacity = 100;
                fixture.Settings.Ui.BackdropTintLuminosityOpacity = 100;
                ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
                await LayoutAsync(page);
                if (masked) RequireBackdropAcrylic(page, 1, 1);
                await SaveProbeScreenAsync($"detail-customization-{item.Type}-backdrop-solid.png");
                fixture.Settings.Ui.BackdropTintOpacity = 45;
                fixture.Settings.Ui.BackdropTintLuminosityOpacity = 45;
                ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
                await LayoutAsync(page);
                // 染色参数只重画材质，不重新请求图片：三条滑块来回拖也不该多走一次网络。
                Require(reads > 0 && page.ViewModel.HeroImage is not null, "染色参数改动丢了背景图");
                await ResizeResponsiveAsync(page, 1100, 1120);
                await WaitDetailPageSizeAsync(page, 1100, "切换主题前");
                ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
                foreach (var theme in UiThemes.All)
                {
                    ThemeHost.Apply(theme);
                    await LayoutAsync(page);
                    RequireCustomizationLayout(page, item);
                    // 目录里的 system 只是深色预览，操作系统可能实际要求浅色。逐项精确校色，并拒绝空读数。
                    var fields = readingNames.Select(name => Get<TextBlock>(page, name))
                        .Where(node => node.Visibility == Visibility.Visible).ToArray();
                    Require(fields.Any(PanelVisible), $"{item.Type}/{theme.Id} 切换主题后没有可见的阅读字段");
                    foreach (var node in fields)
                    {
                        var expectedInk = CustomizationForeground(node);
                        Require(node.Foreground is SolidColorBrush ink && ink.Color == expectedInk,
                            $"{item.Type}/{theme.Id}/{node.Name} 实际 {(node.Foreground as SolidColorBrush)?.Color}，预期 {expectedInk}");
                    }
                    readings.Add($"{item.Type}/{theme.Id}/{PanelThemeTag} " + string.Join(' ', fields.Where(PanelVisible)
                        .Select(node => $"{node.Name}={((SolidColorBrush)node.Foreground).Color}")));
                    await SaveProbeScreenAsync($"detail-customization-{item.Type}-{theme.Id}-screen.png");
                    if (item.Type == EmbyItemType.Movie)
                        await CheckDetailMenuAcrylicAsync(page, fixture, theme.Id);
                }
                await ResizeResponsiveAsync(page, 760, 820);
                await WaitDetailPageSizeAsync(page, 760, "窄窗自定义检查");
                await LayoutAsync(page);
                RequireCustomizationLayout(page, item);
                var compact = item.Type == EmbyItemType.Episode;
                Require(page.ViewModel.StoreMode && page.ViewModel.IsCompact == compact
                    && page.ViewModel.HeroCardShown == !compact && !page.ViewModel.BackdropShown,
                    "商店窄窗仅单集应切到紧凑排版，且不能出现整页背景图");
                RequireDetailActionMode(page);
                Require(Get<Border>(page, "BackdropFade").Visibility == Visibility.Collapsed,
                    "无整页背景图的窄窗仍画着背景图层");
                readings.Add($"{item.Type}：{string.Join(',', expected.Select(card => card.Key))}，隐藏恢复同实例，背景染色0/45/100，窄窗紧凑={compact} 无整页背景");
            }
            if (DetailCustomizationProbeCases.IncludesShared(itemType))
            {
                // 季页使用原有顺序；剧与单集的自定义不应连带改掉它。
                ResizeProbeClient(1100, 1120);
                Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, seasons[0])), "季页导航失败");
                var seasonPage = (DetailPage)frame.Content;
                await UntilAsync(() => seasonPage.IsReady);
                await ResizeResponsiveAsync(seasonPage, 1100, 1120);
                await WaitDetailPageSizeAsync(seasonPage, 1100, "季页自定义检查");
                RequireCardOrder(seasonPage, new[] { "episodes", "info", "seasons", "cast", "similar" });
                ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
                await LayoutAsync(seasonPage);
                RequireCustomizationLayout(seasonPage, seasons[0]);
                // 恢复默认与导入同样走通用通知，页面应当场重排，不需要再次导航。
                Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, series)), "重入剧页导航失败");
                var reopened = (DetailPage)frame.Content;
                await UntilAsync(() => reopened.IsReady);
                RequireCardOrder(reopened, fixture.Settings.Ui.SeriesCards.Select(card => card.Key));
                SettingsPreferences.Apply(fixture.Settings, new AppSettings());
                ShellPrefs.Apply(fixture.Settings.Ui);
                await LayoutAsync(reopened);
                RequireCardOrder(reopened, new[] { "episodes", "info", "seasons", "cast", "similar" });
                reopened.Release();
                _root.Children.Remove(frame);
                await CheckHomeAppearanceIsolationAsync(fixture, movie, () => reads);
            }
            Require(fixture.Actions.Plays == 0, "详情自定义探针意外请求播放");

            void SetCards(string type, List<DetailCardSetting> cards)
            {
                if (type == EmbyItemType.Series) fixture.Settings.Ui.SeriesCards = cards;
                else if (type == EmbyItemType.Episode) fixture.Settings.Ui.EpisodeCards = cards;
                else fixture.Settings.Ui.MovieCards = cards;
            }
        }
        finally
        {
            RemoveProbeFrame(frame);
            ThemeHost.Apply(savedTheme);
            motionPreference.Restore();
            ResizeInspect(1420, 980);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, $"detail-customization-pages-{itemType}.txt"), readings);
        }
    }

    private static Windows.UI.Color CustomizationForeground(TextBlock node) =>
        DetailCustomizationProbeCases.LightReading(ThemeHost.Current, NativePanelContrast, node.Name) is { } light
            ? ThemeHost.ToColor(light) : DefaultDetailForeground();

    private static void RequireCustomizationLayout(DetailPage page, EmbyItem expected)
    {
        var view = page.ViewModel;
        var stage = $"{expected.Type}/{page.ActualWidth:0.##}";
        Require(view.CurrentItem is { } current && current.Id == expected.Id && current.Type == expected.Type
            && view.StoreMode && !view.BackdropShown && view.HeroCardVisibility == Visibility.Collapsed
            && DetailCustomizationProbeCases.MatchesStoreLayout(expected.Type, page.ActualWidth, view.IsCompact, view.HeroCardShown),
            $"{stage} 详情主体或商店版式异常，页面 {view.ItemType}，紧凑 {view.IsCompact}，卡面布局 {view.HeroCardShown}");
        RequireSharedDetailContentLayer(page);
        RequireDetailBackdropFade(page);
        var more = Get<Button>(page, "ColumnMoreButton");
        Require(ReferenceEquals(more.Parent, Get<Grid>(page, "StoreCoverActions")) && PanelVisible(more)
            && more.IsEnabled && more.IsHitTestVisible && Get<StackPanel>(page, "CompactBlock").Visibility == Visibility.Collapsed,
            $"{stage} 封面旁的更多按钮不可用或重复显示了紧凑操作区");
    }

    // 2026-12-21 沉浸模式退役：详情正文面板只剩商店这一种表面（官方卡片层、随主题换色）。
    private static void RequireDetailPanelMaterials(DetailPage page, string stage)
    {
        var panels = Get<StackPanel>(page, "BodySheet").Children.OfType<StackPanel>().ToArray();
        var store = Get<Border>(page, "StoreCardMaterialSource").Background;
        foreach (var panel in panels)
        {
            Require(ReferenceEquals(panel.Background, store),
                $"{stage}/{page.ViewModel.ItemType}/{panel.Name} 背景归属不符："
                    + $"实际{panel.Background?.GetType().Name ?? "null"}、预期{store?.GetType().Name ?? "null"}");
        }
        // 2026-11-28 用户令：简洁档卡面与设置卡同一支官方半透明卡片层（EgCardFillBrush），
        // 不再要求 A=255 的实心板；高对比度仍是系统实色，A 同样大于 0。
        Require(store is SolidColorBrush { Color.A: > 0, Opacity: 1 }, "商店卡片没有当前主题卡片源");
        RequireStoreDetailCards(page, panels.Select(panel => panel.Name).ToArray());
    }

    private static void CheckDetailPanelMaterials(DetailPage page, string stage)
    {
        RequireDetailPanelMaterials(page, stage);
        var info = Get<StackPanel>(page, "InfoPanel");
        var original = info.Background;
        try
        {
            info.Background = original is null ? new SolidColorBrush(Microsoft.UI.Colors.White) : null;
            var rejected = false;
            try { RequireDetailPanelMaterials(page, stage + "错误背景反例"); }
            catch (InvalidOperationException) { rejected = true; }
            Require(rejected, "详情卡片材料检查没有拒绝错误信息卡背景");
        }
        finally { info.Background = original; }
        RequireDetailPanelMaterials(page, stage + "反例恢复");
    }

    private static void RequireEpisodeSubject(DetailPage page, EmbyItem episode)
    {
        var view = page.ViewModel;
        Require(view.CurrentItem?.Id == episode.Id && view.PlayTarget?.Id == episode.Id,
            "单集外观切换把详情主体或播放目标改成剧集");
        Require(view.Title == ItemDetail.Title(episode) && view.Subline == ItemDetail.Subline(episode),
            "单集沉浸丢失剧名、集号或本集标题");
        Require(view.TitleLink?.Id == episode.SeriesId && view.TitleLink?.Type == EmbyItemType.Series,
            "单集剧名导航不再指向所属剧");
        Require(view.Episodes.Count == 0 || view.Episodes.Any(item => item.Id == episode.Id),
            "单集清单丢失当前集");
        Require(Get<StackPanel>(page, "ColumnPickers").Visibility == view.ColumnPickersVisibility
            && Get<StackPanel>(page, "PickerPanel").Visibility == view.PickersVisibility,
            "单集切换后文件选项容器未恢复");
    }

    private static void RequireCardOrder(DetailPage page, IEnumerable<string> expected)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["EpisodePanel"] = "episodes",
            ["InfoPanel"] = "info",
            ["SeasonPanel"] = "seasons",
            ["CastPanel"] = "cast",
            ["SimilarPanel"] = "similar"
        };
        var wanted = expected.ToArray();
        var panels = Get<StackPanel>(page, "BodySheet").Children.OfType<FrameworkElement>()
            .Where(element => names.ContainsKey(element.Name)).ToArray();
        var order = panels.Select(element => names[element.Name]).Where(wanted.Contains).ToArray();
        Require(order.SequenceEqual(wanted), "实际卡片顺序与配置不同：" + string.Join(',', order));
        var visible = panels.Where(element => element.Visibility == Visibility.Visible && element.ActualHeight > 0).ToArray();
        for (var index = 1; index < visible.Length; index++)
        {
            var previous = visible[index - 1];
            var previousTop = previous.TransformToVisual(page).TransformPoint(default).Y;
            var currentTop = visible[index].TransformToVisual(page).TransformPoint(default).Y;
            Require(currentTop >= previousTop + previous.ActualHeight - 1, "重排后的卡片发生重叠");
        }
    }

    /// <summary>
    /// 背景那层亚克力的三项参数是不是照设置落到了画笔上 —— 探针比的是画笔自己的读数，不另算一遍公式。
    /// </summary>
    private static void RequireBackdropAcrylic(DetailPage page, double tintOpacity, double luminosityOpacity)
    {
        var fade = Get<Border>(page, "BackdropFade");
        var ink = ShellPrefs.AppearanceColor(true, page.ViewModel.AppearanceSettings);
        var tint = ThemeHost.ToColor(ink);
        tint.A = 255;
        Require(fade.Background is AcrylicBrush acrylic
            && fade.Visibility == Visibility.Visible
            && acrylic.TintColor == tint
            && acrylic.FallbackColor == tint
            && Math.Abs(acrylic.TintOpacity - tintOpacity) < 0.001
            && acrylic.TintLuminosityOpacity is { } luminosity
            && Math.Abs(luminosity - luminosityOpacity) < 0.001
            && acrylic.Opacity == 1
            && !acrylic.AlwaysUseFallback,
            $"背景亚克力三项参数不对：{fade.Background}、tint={tintOpacity:0.###}/{luminosityOpacity:0.###}、"
            + $"可见={fade.Visibility}");
    }

    private static Windows.UI.Color DefaultDetailForeground(string key = "EgOnScrimBrush") =>
        new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast
            ? new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Foreground)
            : ((SolidColorBrush)Application.Current.Resources[key]).Color;

    /// <summary>「已观看」那支固定的绿（#52B54B）；高对比度让给系统前景。</summary>
    private static Windows.UI.Color ActiveDetailInk() =>
        new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast
            ? new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Foreground)
            : Windows.UI.Color.FromArgb(0xFF, 0x52, 0xB5, 0x4B);

    /// <summary>
    /// 屏上实际阅读遮罩的 alpha；有图详情读取整块背景遮罩，无图时尾部读数为 0。
    /// </summary>
    private static byte ScrimAlphaOf(DetailPage page)
    {
        var fade = Get<Border>(page, "BackdropFade");
        if (fade.Visibility == Visibility.Visible && fade.Background is SolidColorBrush brush)
            return brush.Color.A;
        return Get<StackPanel>(page, "HeroTail").Background is SolidColorBrush tail ? tail.Color.A : (byte)0;
    }

    private async Task<(byte[] Pixels, int Width, int Height)> ReadBackdropPixelsAsync(ImageSource picture)
    {
        var image = new Image { Source = picture, Width = 640, Height = 360, Stretch = Stretch.Fill };
        _root.Children.Add(image);
        try
        {
            await LayoutAsync(image);
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(image, 640, 360);
            return ((await bitmap.GetPixelsAsync()).ToArray(), bitmap.PixelWidth, bitmap.PixelHeight);
        }
        finally { _root.Children.Remove(image); }
    }

    private static (double Variation, double Mean) PictureVariation(byte[] pixels, int width)
    {
        double variation = 0;
        double total = 0;
        var samples = 0;
        for (var at = 0; at + 7 < pixels.Length; at += 4)
        {
            if (at / 4 % width == width - 1) continue;
            for (var channel = 0; channel < 3; channel++)
            {
                total += pixels[at + channel];
                variation += Math.Abs(pixels[at + channel] - pixels[at + 4 + channel]);
                samples++;
            }
        }
        return (variation / samples, total / samples);
    }

    /// <summary>
    /// 商店模式（2026-11-11 用户令）：按钮与闭合选择框吃那一支固定面色，按钮材质那四项设置怎么改都不动它。
    /// 与 <see cref="CheckControlBackgroundOpacityAsync"/> 的沉浸档相对 —— 那一档量的是四条滑块落到画笔上，
    /// 这一档量的是「不读它们」。
    /// </summary>
    private async Task CheckSimpleControlMaterialAsync(DetailPage page, UiSettings ui)
    {
        if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast) return;
        var controls = Descendants(Get<StackPanel>(page, "ColumnActions")).OfType<Control>()
            .Concat(Descendants(Get<Grid>(page, "StoreCoverActions")).OfType<Control>())
            .Concat(Descendants(Get<Grid>(page, "StorePlaySlot")).OfType<Control>())
            .Where(control => control is Button or ToggleButton && control.Visibility == Visibility.Visible)
            .Concat(Descendants(page).OfType<EgPicker>().Where(picker => picker.Visibility == Visibility.Visible).Cast<Control>())
            .ToArray();
        // 用户新要求的三颗图标键与闭合选择框同底色同圆角，主播放键走主题色面；其余操作与闭合选择框保持原固定面色。
        var coverControls = controls.Where(page.IsStoreCoverAction).ToArray();
        var plays = controls.Where(control => !page.IsStoreCoverAction(control) && (control.Name is "ColumnPlayButton" or "CompactPlayButton")).ToArray();
        var fixedControls = controls.Except(plays).Except(coverControls).ToArray();
        Require(fixedControls.Length > 0, "商店模式夹具没有操作按钮或选择框");
        RequireFixedSurface(fixedControls);
        RequireAccentSurface(plays);
        RequireStoreCoverActionAppearance(page);
        var snapshot = (ui.UseAcrylicControls, ui.ControlTintOpacity, ui.ControlTintLuminosityOpacity,
            ui.ControlBackgroundOpacity, ui.ControlBackgroundColor);
        try
        {
            ui.UseAcrylicControls = false;
            ui.ControlBackgroundOpacity = 100;
            ui.ControlBackgroundColor = "#FF00FF";
            ShellPrefs.ApplyAppearance(ui);
            await LayoutAsync(page);
            RequireFixedSurface(fixedControls);
            RequireAccentSurface(plays);
            RequireStoreCoverActionAppearance(page);
            ui.UseAcrylicControls = true;
            ui.ControlTintOpacity = 88;
            ui.ControlTintLuminosityOpacity = 12;
            ui.ControlBackgroundColor = "#00FF00";
            ShellPrefs.ApplyAppearance(ui);
            await LayoutAsync(page);
            RequireFixedSurface(fixedControls);
            RequireAccentSurface(plays);
            RequireStoreCoverActionAppearance(page);
        }
        finally
        {
            (ui.UseAcrylicControls, ui.ControlTintOpacity, ui.ControlTintLuminosityOpacity,
                ui.ControlBackgroundOpacity, ui.ControlBackgroundColor) = snapshot;
            ShellPrefs.ApplyAppearance(ui);
            await LayoutAsync(page);
        }
    }

    /// <summary>
    /// 这组控件的四态底色是不是那支浅色固定面 —— 比画笔自己的读数：颜色取 <c>EgStoreControlBrush</c> 的白，
    /// 浓度取 <see cref="ControlBackgroundBrushes"/> 上那四个定值。
    /// <para>
    /// <paramref name="restHidden"/> 给商店档那三颗图标键用（2026-11-17 用户令「这三个按钮的框改为
    /// 鼠标移到按钮上的时候才显示」）：常态不画框，所以从 PointerOver 那一档开始比。
    /// </para>
    /// </summary>
    private static void RequireFixedSurface(IEnumerable<Control> controls, bool restHidden = false)
    {
        var surface = ((SolidColorBrush)Application.Current.Resources["EgStoreControlBrush"]).Color;
        var levels = new[]
        {
            ControlBackgroundBrushes.FixedRest, ControlBackgroundBrushes.FixedHover,
            ControlBackgroundBrushes.FixedPressed, ControlBackgroundBrushes.FixedDisabled
        };
        foreach (var control in controls)
        {
            var prefix = control is ComboBox ? "ComboBox" : control is ToggleButton ? "ToggleButton" : "Button";
            for (var index = restHidden ? 1 : 0; index < 4; index++)
            {
                var suffix = new[] { "", "PointerOver", "Pressed", "Disabled" }[index];
                Require(control.Resources[prefix + "Background" + suffix] is AcrylicBrush { AlwaysUseFallback: true } copy
                    && copy.FallbackColor == surface
                    && Math.Abs(copy.Opacity - levels[index]) < 0.000001,
                    $"{control.Name}/{suffix} 商店模式没有用固定面色："
                        + (control.Resources[prefix + "Background" + suffix] is AcrylicBrush actual
                            ? $"实际 {actual.FallbackColor}、{actual.Opacity:0.###}、回退 {actual.AlwaysUseFallback}"
                            : "不是亚克力画刷"));
            }
            if (control is ComboBox)
                Require(ReferenceEquals(control.Resources["ComboBoxBackground"], control.Resources["ComboBoxBackgroundFocused"])
                    && ReferenceEquals(control.Resources["ComboBoxBackground"], control.Resources["ComboBoxBackgroundUnfocused"]),
                    control.Name + " 商店模式的聚焦底色没有沿用固定面色");
        }
    }

    /// <summary>
    /// 商店模式主播放键的主题色面（2026-11-14 用户令「播放按钮改成主题色」）：四态取主题里已经定好的
    /// 强调、悬停、按下和弱化档，字和图标取实心强调键的对比色。按钮材质那四项设置改到哪儿都不动它。
    /// </summary>
    private static void RequireAccentSurface(IEnumerable<Control> controls)
    {
        var levels = new[] { "EgAccentBrush", "EgAccentHoverBrush", "EgAccentPressedBrush", "EgAccentMutedBrush" };
        var ink = ((SolidColorBrush)Application.Current.Resources["EgTextOnAccentBrush"]).Color;
        foreach (var control in controls)
        {
            for (var index = 0; index < 4; index++)
            {
                var suffix = new[] { "", "PointerOver", "Pressed", "Disabled" }[index];
                var expected = ((SolidColorBrush)Application.Current.Resources[levels[index]]).Color;
                Require(control.Resources["ButtonBackground" + suffix] is AcrylicBrush { AlwaysUseFallback: true } copy
                    && copy.FallbackColor == expected && Math.Abs(copy.Opacity - 1) < 0.000001,
                    $"{control.Name}/{suffix} 播放键没有用主题色："
                        + (control.Resources["ButtonBackground" + suffix] is AcrylicBrush actual
                            ? $"实际 {actual.FallbackColor}、{actual.Opacity:0.###}，该是 {expected}"
                            : "不是亚克力画刷"));
            }
            Require(control.Foreground is SolidColorBrush { Color: var foreground } && foreground == ink,
                control.Name + " 播放键的文字和图标没有用强调面对比色");
        }
    }

    private async Task CheckDetailMenuAcrylicAsync(DetailPage page, Fixture fixture, string theme, bool poster = false)
    {
        var enabled = fixture.Actions.MoviePilotEnabled;
        var lostForeground = false;
        bool HasForeground() => Interop.Native.GetForegroundWindow() == _window!.Handle;
        void WatchForeground(bool active) { if (!active) lostForeground = true; }
        try
        {
            TraceLibraryForeground("menu-before-activate");
            if (!HasForeground()) _window!.Activate();
            await UntilAsync(HasForeground, attempts: 120);
            _window!.FocusChanged += WatchForeground;
            TraceLibraryForeground("menu-after-activate");
            fixture.Actions.MoviePilotEnabled = true;
            var anchor = Get<Button>(page, "ColumnMoreButton");
            anchor.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            await UntilAsync(() => PanelVisible(anchor) && anchor.IsEnabled && !new ButtonAutomationPeer(anchor).IsOffscreen());
            // 菜单是 Flyout：前台被别的窗口抢走、或能力重排把它收起时，浮层会连同模板实例一起消失，
            // 这时再找子菜单只会等到超时（2026-11-17 实测五套主题里第三套被收起）。最多重开三次，
            // 真缺子菜单仍然报红，不把「没长出来」和「没有这一项」混成同一句。
            MenuFlyoutPresenter[] presenters = [];
            MenuFlyoutSubItem? submenu = null;
            for (var attempt = 0; attempt < 3 && submenu is null; attempt++)
            {
                if (Presenters().Length == 0)
                {
                    MetadataInvoke(anchor);
                    await LayoutAsync(page);
                }
                presenters = Presenters();
                if (presenters.Length != 1) continue;
                submenu = await WaitSubmenuAsync(presenters[0]);
                if (submenu is not null) break;
                foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot).ToArray()) popup.IsOpen = false;
                await Task.Delay(150);
            }
            presenters = Presenters();
            Require(presenters.Length == 1 && submenu is not null, "详情更多菜单被收起或没有子菜单");
            var active = Get<MenuFlyout>(page, "_moreMenu");
            await CaptureAsync(poster ? $"poster-{theme}-detail-menu.png" : $"detail-menu-acrylic-{theme}-screen.png", 1);
            // 菜单项是模板实例化出来的，弹层对象先到、子菜单项晚一拍；上面已经等到它真的进树。
            ((IExpandCollapseProvider)FrameworkElementAutomationPeer.CreatePeerForElement(submenu)
                .GetPattern(PatternInterface.ExpandCollapse)).Expand();
            await UntilAsync(() => submenu!.Items.OfType<MenuFlyoutItem>().Any(item =>
                item.Tag is ItemCommand.MoviePilotReorganize && PanelVisible(item)));
            await CaptureAsync(poster ? $"poster-{theme}-detail-submenu.png" : $"detail-submenu-acrylic-{theme}-screen.png", 2);

            async Task CaptureAsync(string name, int layers)
            {
                await UntilAsync(() => Presenters().Count(PanelVisible) == layers);
                await LayoutAsync(page);
                var opened = Presenters();
                CheckOpen();
                await SaveProbeScreenAsync(name, OpenMenuPopups());
                CheckOpen();

                // 记录实际连接或回退状态。透明的 XAML 层本身不能证明系统亚克力已生效。
                foreach (var presenter in opened)
                {
                    var material = (DetailMenuBackdrop)presenter.SystemBackdrop;
                    var bounds = presenter.TransformToVisual(_root).TransformBounds(new(0, 0, presenter.ActualWidth, presenter.ActualHeight));
                    File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "detail-menu-material.txt"),
                        $"{name} bounds={bounds} {material.MaterialState}\n");
                }

                void CheckOpen()
                {
                    Require(!lostForeground && HasForeground(), $"{name} 详情菜单采样失去主窗前台");
                    var current = Presenters();
                    Require(active.IsOpen && ReferenceEquals(active, Get<MenuFlyout?>(page, "_moreMenu"))
                        && current.Length == layers && opened.Length == layers && current.Contains(presenters[0])
                        && opened.All(menu => current.Contains(menu) && PanelVisible(menu)), $"{name} 拍屏期间详情菜单被收起或替换");
                    RequirePosterMenu(theme.StartsWith("hc-", StringComparison.Ordinal), inFrame: poster, expectDetail: true);
                }
            }
        }
        finally
        {
            _window!.FocusChanged -= WatchForeground;
            Get<MenuFlyout?>(page, "_moreMenu")?.Hide();
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot).ToArray()) popup.IsOpen = false;
            fixture.Actions.MoviePilotEnabled = enabled;
            TraceLibraryForeground("menu-restored");
            await UntilAsync(() => OpenMenuPopups().Length == 0);
        }

        async Task<MenuFlyoutSubItem?> WaitSubmenuAsync(MenuFlyoutPresenter presenter)
        {
            for (var attempt = 0; attempt < 160; attempt++)
            {
                var found = Descendants(presenter).OfType<MenuFlyoutSubItem>().FirstOrDefault(item =>
                    item.Tag is ItemCommand.MoviePilotReorganizeMenu && PanelVisible(item));
                if (found is not null) return found;
                await Task.Delay(25);
            }
            return null;
        }

        MenuFlyoutPresenter[] Presenters() => VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutPresenter>().ToArray();
    }

    private static void RequireDetailMenuMaterial(MenuFlyoutPresenter presenter)
    {
        Require(ReferenceEquals(presenter.Style, Application.Current.Resources["EgDetailMenuPresenterStyle"]),
            "详情菜单或子菜单丢失局部材质样式");
        var material = presenter.SystemBackdrop as DetailMenuBackdrop
            ?? throw new InvalidOperationException("详情菜单未使用轻透系统亚克力背景");
        Require(material.UsesCardColor, "菜单染色或回退色没有跟随当前卡片色：" + material.MaterialState);
        var solidColor = NativePanelContrast
            ? new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Background)
            : ThemeHost.ToColor(ThemeHost.Current.Colors.SurfaceAlt.WithAlpha(0xFF));
        bool CorrectSurface(bool solid) => presenter.Background is SolidColorBrush brush
            && (solid ? brush.Color == solidColor : brush.Color.A == 0);
        Require(CorrectSurface(material.NeedsSolidSurface), "详情菜单透明层或实色回退与材质目标不符：" + material.MaterialState);
        Require(!CorrectSurface(!material.NeedsSolidSurface), "详情菜单误接受了相反的材质状态");
    }

    private async Task CheckHomeAppearanceIsolationAsync(Fixture fixture, EmbyItem item, Func<int> requestCount)
    {
        fixture.Session.Capture().Bind(item);
        var banner = new HomeBanner();
        var ui = fixture.Settings.Ui;
        _root.Children.Add(banner);
        try
        {
            banner.Apply([new BannerSlide(item, fixture.Images)]);
            await UntilAsync(() => banner.FrontPicture is not null);
            await LayoutAsync(banner);
            var baselineReads = requestCount();
            var homePicture = banner.FrontPicture;
            // 「详情」键 2026-11-17 退役：首页不再跟控制底色浓度／亚克力走。详情那两项染色参数也不归首页管：
            // 改了它们，轮播的图与那三道遮罩都不该跟着动。
            ui.ControlBackgroundOpacity = 37;
            ui.UseAcrylicControls = true;
            ui.BackdropTintOpacity = 12;
            ui.BackdropTintLuminosityOpacity = 78;
            ShellPrefs.ApplyAppearance(ui);
            Require(ReferenceEquals(homePicture, banner.FrontPicture), "背景染色参数改动了首页轮播图片");
            foreach (var layer in new[] { Get<Grid>(banner, "LayerA"), Get<Grid>(banner, "LayerB") })
                Require(layer.Background is ImageBrush picture && Math.Abs(picture.Opacity - 1) < 0.001,
                    "主页原本不透明的背景图变淡，或改动了淡入淡出层");
            foreach (var theme in UiThemes.All)
            {
                ThemeHost.Apply(theme);
                await LayoutAsync(banner);
                await UntilAsync(() => Math.Abs(banner.FrontLayer.Opacity - 1) < 0.001);
                Require(Get<Border>(banner, "Top").Visibility == Visibility.Visible
                    && Get<Border>(banner, "Fade").Visibility == Visibility.Visible
                    && Get<Border>(banner, "RightShade").Visibility == Visibility.Visible,
                    "详情背景参数撤掉了主页轮播原遮罩");
                RequireHomeWithoutBottomFade(banner);
                await SaveProbeScreenAsync($"home-backdrop-tint-{theme.Id}-screen.png");
            }
            ui.BackdropTintOpacity = 55;
            ui.BackdropTintLuminosityOpacity = 55;
            ui.UseAcrylicControls = false;
            ShellPrefs.ApplyAppearance(ui);
            Require(Get<Border>(banner, "Fade").Visibility == Visibility.Visible, "主页切回后遮罩没有恢复");
            RequireHomeWithoutBottomFade(banner);
            Require(requestCount() == baselineReads, "主页外观切换重新请求了图片或媒体");
        }
        finally { _root.Children.Remove(banner); }
    }
}
