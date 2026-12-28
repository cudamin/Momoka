using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 实际 UIA 名称和悬停提示独立于屏上文字。含占位符的服务器片名必须原样保留。
    private async Task BrowseAccessibilityAsync()
    {
        const string title = "播放 {0} · Winter Lights";
        var savedLanguage = UiText.Language;
        var motion = HomeMotion.PreferenceLevel;
        var gpu = HomeMotion.GpuPreferenceEnabled;
        var topMost = _window!.TopMost;
        var logs = new List<string>();
        var failures = new List<string>();
        var image = await FixtureImageAsync(480, 720);
        var wide = await FixtureImageAsync(960, 540);
        var language = savedLanguage;
        try
        {
            if (!DualScreenProbe.IsSecondary) _window.TopMost = true;
            if (_window.IsMaximized) _window.ToggleMaximize();
            foreach (var locale in new[] { UiLanguages.Chinese, UiLanguages.English })
            {
                language = locale;
                UiLanguage.Initialize(locale);
                HomeMotion.ApplyPreference(UiAnimationLevel.Off, gpu);
                await BrowseAsync(locale == UiLanguages.English);
                await SidebarAsync(locale == UiLanguages.English);
                await SubscriptionAsync(locale == UiLanguages.English);
            }
            Require(failures.Count == 0, $"浏览页有 {failures.Count} 处异常，详见 browse-accessibility.txt。{failures.FirstOrDefault()}");
        }
        finally
        {
            UiLanguage.Initialize(savedLanguage);
            HomeMotion.ApplyPreference(motion, gpu);
            if (!DualScreenProbe.IsSecondary) _window.TopMost = topMost;
            ResizeInspect(1420, 980);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "browse-accessibility.txt"), logs.Concat(failures));
        }

        void Match(string key, string? value, string expected)
        {
            logs.Add($"{language} {key}={value}");
            if (value != expected) failures.Add($"{language} {key} 期望 {expected}，实测 {value}");
        }

        void CheckButton(string key, Button button, string expected, bool toolTip = false)
        {
            var peer = new ButtonAutomationPeer(button);
            Require(peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider, $"{key} 缺少按钮调用语义");
            Match(key, peer.GetName(), expected);
            if (toolTip) Match(key + "-tip", ToolTipService.GetToolTip(button)?.ToString(), expected);
        }

        async Task CaptureAsync(FrameworkElement root, string scene)
        {
            await LayoutAsync(root);
            if (DualScreenProbe.IsSecondary)
                await SaveSettledFrameAsync(root, $"browse-accessibility-{language}-{scene}-render.png");
            else await SaveProbeScreenAsync($"browse-accessibility-{language}-{scene}-screen.png");
        }

        async Task BrowseAsync(bool english)
        {
            using var fixture = await CreateFixture().SelectDefaultAsync();
            fixture.Settings.AggregateMode = false;
            var items = HomeMovies("access-", 5, title);
            items[1].RunTimeTicks = TimeSpan.FromMinutes(24).Ticks;
            items[1].UserData = new() { PlaybackPositionTicks = TimeSpan.FromMinutes(6).Ticks };
            fixture.Transport.Reply = WithImages(DetailImages(image, wide), (_, path) =>
                path.EndsWith("/Items", StringComparison.Ordinal) ? Json(new { Items = items, TotalRecordCount = items.Length }) : null,
                "浏览读屏验证拒绝写入");
            await WithProbeFrameAsync(async frame =>
            {
                await LayoutAtClientSizeAsync(frame, 1000, 720);
                var page = NavigateLibrary(frame, LibraryRequest.Search(fixture.Services));
                await UntilAsync(() => page.IsReady && !page.ViewModel.Busy);
                var query = Get<AutoSuggestBox>(page, "SearchInput");
                foreach (var width in new[] { 1000, 650 })
                {
                    await LayoutAtClientSizeAsync(page, width, 720);
                    var submit = Descendants(query).OfType<Button>().Single(button => button.Name == "QueryButton");
                    Require(submit.IsTabStop && AutomationProperties.GetAutomationId(submit) == "SearchSubmit"
                        && submit.ActualWidth >= 63, "搜索按钮未启用键盘或点击区不足");
                    CheckButton($"query-{width}", submit, english ? "Search" : "搜索", true);
                    await CaptureAsync(page, $"search-{width}");
                }
            });
            await WithProbeFrameAsync(async frame =>
            {
                await LayoutAtClientSizeAsync(frame, 1000, 720);
                var page = NavigateLibrary(frame, fixture.LibraryRoot(title, "access-lib", "movies"));
                await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
                page.ViewModel.ApplyDisplay(new LibraryDisplay
                {
                    View = LibraryView.Table,
                    CardSize = page.ViewModel.CardSize,
                    GroupIntoCollections = page.ViewModel.GroupIntoCollections,
                    Fields = [LibraryField.Title, LibraryField.ProductionYear, LibraryField.Tags]
                });
                await UntilAsync(() => page.TableHeader.Children.Count == 3 && !page.ViewModel.Busy);
                await LayoutAsync(page);
                var sort = (Button)page.TableHeader.Children[0];
                CheckButton("sort", sort, english ? "Sort by: Title" : "排序方式：标题", true);
                Match("sort-label", ((TextBlock)((StackPanel)sort.Content).Children[0]).Text, english ? "Title" : "标题");
                Match("year", ((TextBlock)((StackPanel)((Button)page.TableHeader.Children[1]).Content).Children[0]).Text,
                    english ? "Year" : "年份");
                Match("tags", ((TextBlock)page.TableHeader.Children[2]).Text, english ? "Tags" : "标签");
                var before = (page.ViewModel.SortKey, page.ViewModel.SortDescending);
                InvokeSubscriptionButton(sort);
                await UntilAsync(() => page.ViewModel.SortKey == EmbySortBy.Name && !page.ViewModel.Busy
                    && before != (page.ViewModel.SortKey, page.ViewModel.SortDescending));
                await CaptureAsync(page, "table");
            });

            var slides = items.Select(item => new BannerSlide(fixture.Session.Capture().Bind(item), fixture.Images)).ToArray();
            var banner = new HomeBanner();
            _root.Children.Add(banner);
            try
            {
                await LayoutAtClientSizeAsync(banner, 1280, 860);
                banner.ApplyLayout(CarouselLayout.Store);
                banner.ApplyDwell(HomeCarousel.MaxDwellSeconds);
                banner.Apply(slides);
                await UntilAsync(() => slides[0].Picture is not null && slides[1].Picture is not null, 300);
                await LayoutAsync(banner);
                var dots = Get<List<Button>>(banner, "_dots");
                Require(dots.Count == slides.Length, "轮播圆点与实际张数不同");
                for (var i = 0; i < 2; i++)
                {
                    if (i > 0)
                    {
                        InvokeSubscriptionButton(dots[i]);
                        await UntilAsync(() => ReferenceEquals(banner.Current, slides[i]));
                        await LayoutAsync(banner);
                    }
                    var position = english ? $"Slide {i + 1} of 5" : $"第 {i + 1} 张，共 5 张";
                    var label = i == 0 ? english ? "Play" : "播放" : english ? "Resume 6:00" : "继续播放 6:00";
                    CheckButton($"dot-{i}", dots[i], position);
                    Match($"banner-{i}", AutomationProperties.GetName(Get<Grid>(banner, "Root")), english
                        ? $"Home carousel, {position}, {slides[i].Title}" : $"主页轮播，{position}，{slides[i].Title}");
                    Match($"play-label-{i}", Get<TextBlock>(banner, "PlayText").Text, label);
                    CheckButton($"play-{i}", Get<Button>(banner, "PlayButton"), $"{label} {slides[i].Title}");
                    var rail = Get<Button>(banner, "RailBigCard");
                    var nextTitle = Get<TextBlock>(banner, "RailBigTitle").Text;
                    Require(rail.ActualWidth > 0 && !string.IsNullOrEmpty(nextTitle), "商店版轮播未显示推荐卡");
                    CheckButton($"rail-{i}", rail, english ? $"Open {nextTitle}" : $"打开 {nextTitle}");
                    await CaptureAsync(banner, $"banner-{i}");
                }
            }
            finally
            {
                banner.Apply([]);
                _root.Children.Remove(banner);
            }

            var episode = Episode("a");
            episode.Name = title;
            episode.Overview = "A quiet evening.";
            episode.ImageTags["Primary"] = "fixture";
            episode.BackdropImageTags.Add("fixture");
            episode.MediaSources = StoreDetailSources(StoreDetailStreams("English", "日本語"));
            fixture.Transport.Reply = DetailReplies([episode], DetailImages(image, wide), episode,
                getOnlyMessage: "详情读屏验证拒绝写入");
            await WithProbeFrameAsync(async frame =>
            {
                await LayoutAtClientSizeAsync(frame, 1240, 900);
                Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, episode)), "详情导航失败");
                var page = (DetailPage)frame.Content;
                page.AttachWindow(_window!);
                await UntilAsync(() => page.IsReady);
                foreach (var width in new[] { 1240, 760 })
                {
                    await LayoutAtClientSizeAsync(page, width, 900);
                    var compact = width == 760;
                    await UntilAsync(() => page.ViewModel.IsCompact == compact);
                    var play = Get<Button>(page, "ColumnPlayButton");
                    var playLabel = english ? "Play" : "播放";
                    Require(play.ActualWidth > 0 && play.IsEnabled && play.Visibility == Visibility.Visible, $"{width} 详情播放键未显示");
                    CheckButton($"{width}-detail-play", play, playLabel, true);
                    Match($"{width}-detail-play-label", ((StackPanel)play.Content).Children.OfType<TextBlock>().Single().Text, playLabel);
                    Match($"{width}-episode-heading", Get<ShelfHead>(page, "EpisodeHead").Title,
                        english ? "More from: 第 a 季" : "更多来自：第 a 季");
                    Match($"{width}-subtitles-off", page.ViewModel.SubtitleTracks[1].Text, english ? "No subtitles" : "不使用字幕");
                    foreach (var (name, expected) in new[]
                    {
                        ("SourcePicker", english ? "Media source" : "媒体源"),
                        ("AudioPicker", english ? "Audio" : "音频"),
                        ("SubtitlePicker", english ? "Subtitles" : "字幕")
                    })
                    {
                        var picker = Get<EgPicker>(page, compact ? name : "Column" + name);
                        Require(picker.ActualWidth > 0 && picker.Visibility == Visibility.Visible, $"{width} {name} 未显示");
                        if (name is "AudioPicker" or "SubtitlePicker")
                        {
                            var selected = picker.SelectedItem as TrackRow
                                ?? throw new InvalidOperationException($"{width} {name} 缺少当前轨道");
                            var sourceName = name == "AudioPicker" ? "English" : "简体中文";
                            Match($"{width}-{name}-auto", selected.Text, (english ? "Auto · " : "自动 · ") + sourceName);
                            Match($"{width}-{name}-short", selected.ShortText, sourceName);
                        }
                        var peer = new ComboBoxAutomationPeer(picker);
                        Match($"{width}-{name}", peer.GetName()?.TrimEnd(':', '：'), expected);
                        Require(peer.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider,
                            $"{name} 缺少原生展开语义");
                    }
                    await CaptureAsync(page, $"detail-{width}");
                }
            });
            Require(fixture.Actions.Plays == 0, "浏览读屏验证意外起播");
        }

        async Task SubscriptionAsync(bool english)
        {
            const string name = "播放 {0}\n搜索\n星河";
            using var server = new SubscriptionProbeServer { Poster = image, SeriesHistoryName = name };
            server.Items[4]["name"] = "搜索 {0}";
            server.Items[4]["quality"] = "Blu-?Ray";
            server.Items[4]["resolution"] = "";
            server.Items[4]["last_update"] = DateTimeOffset.UtcNow.AddDays(-348).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            using var service = SubscriptionService(server).Service;
            var subscription = (await service.SubscriptionsAsync(default)).Single(item => item.Id == 4);
            var card = new MoviePilotSubscriptionCard(subscription) { Poster = await PosterLoader.DecodeAsync(image, 144) };
            var wall = new MoviePilotSubscriptionWallCard { Card = card, HorizontalAlignment = HorizontalAlignment.Left };
            var history = new MoviePilotSubscriptionHistoryView();
            var host = new StackPanel { Margin = new Thickness(24), Spacing = 24, Children = { wall, history } };
            _root.Children.Add(host);
            try
            {
                history.Attach(service, "电视剧", true,
                    ConfirmDialog.ForLibrary(history, dialog => MoviePilotDialog.ShowAsync(dialog, service)));
                await history.ActivateAsync();
                var rows = Get<StackPanel>(history, "Rows");
                await UntilAsync(() => rows.Children.Count == 1 && !history.ViewModel.Busy);
                var fields = (StackPanel)((Border)rows.Children[0]).Child;
                var heading = name + " (2026) · " + (english ? "Season 0" : "第 0 季");
                Match("history-title", ((TextBlock)fields.Children[0]).Text, heading);
                Match("history-metadata", ((TextBlock)fields.Children[1]).Text,
                    english ? "TMDB · 42 · TV series · Season 0" : "TMDB · 42 · 电视剧 · 第 0 季");
                Match("history-count", Get<TextBlock>(history, "Count").Text, english ? "1 history record" : "共 1 条历史");
                foreach (var width in new[] { 1000, 480 })
                {
                    wall.Width = width == 480 ? 320 : 400;
                    await LayoutAtClientSizeAsync(host, width, 760);
                    Match("wall-title", Get<TextBlock>(wall, "CardTitle").Text, english ? "搜索 {0} · Season 1" : "搜索 {0} · 第 1 季");
                    Match("wall-year", Get<TextBlock>(wall, "CardYear").Text, "2026");
                    Match("wall-progress", Get<TextBlock>(wall, "CardProgress").Text, english ? "2 / 4 episodes" : "2 / 4 集");
                    Match("wall-updated", Get<TextBlock>(wall, "CardUpdated").Text, english ? "348 d ago" : "348天前");
                    CheckButton("wall-more", Get<Button>(wall, "CardMore"), english ? "Subscription management" : "订阅管理", true);
                    await CaptureAsync(host, $"subscriptions-{width}");
                }
                var state = Get<TextBlock>(wall, "CardState");
                var mark = Get<FontIcon>(wall, "SubmittedMark");
                var updated = Get<TextBlock>(wall, "CardUpdated");
                var instant = DateTimeOffset.UtcNow;
                var localTime = instant.AddMinutes(5).ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
                foreach (var (code, expected) in new[]
                {
                    ("searching", english ? "Searching" : "搜索中"),
                    ("waiting_site_budget", english ? "Retry " + localTime : localTime + " 再搜"),
                    ("completed", english ? "Added" : "已添加下载")
                })
                {
                    server.Items[4]["execution_status"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["state"] = code,
                        ["source"] = "manual",
                        ["submitted_count"] = code == "completed" ? 1 : 0,
                        ["updated_at"] = instant.ToString("O"),
                        ["next_run_at"] = instant.AddMinutes(5).ToString("O")
                    };
                    card.Update((await service.SubscriptionsAsync(default)).Single(item => item.Id == 4));
                    card.RefreshExecution(instant);
                    await LayoutAsync(host);
                    Match("wall-" + code, state.Text, expected);
                    Match("wall-" + code + "-tip", ToolTipService.GetToolTip(state)?.ToString(), expected);
                    var progress = Get<TextBlock>(wall, "CardProgress");
                    var statusLeft = Bounds(code == "completed" ? (FrameworkElement)mark : state, wall).X;
                    Require(PanelVisible(state) && !state.IsTextTrimmed && !PanelVisible(updated)
                        && PanelVisible(mark) == (code == "completed") && PanelVisible(progress) && !progress.IsTextTrimmed
                        && Bounds(progress, wall).Right <= statusLeft && Bounds(state, wall).Right <= wall.ActualWidth,
                        $"订阅墙窄卡 {code} 反馈被挤压、叠在进度上或时间未隐藏");
                    await CaptureAsync(host, "wall-" + code);
                }
                card.RefreshExecution(instant.AddSeconds(5));
                await LayoutAsync(host);
                Require(!PanelVisible(state) && !PanelVisible(mark) && PanelVisible(updated), "订阅完成 5 秒后未恢复时间");
                server.Items[4].Remove("execution_status");
                await CaptureAsync(host, "wall-restored");
                var delete = Descendants(rows).OfType<Button>().Single(button =>
                    AutomationProperties.GetAutomationId(button) == "SubscriptionHistoryDelete_777");
                CheckButton("history-delete", delete, english ? "Delete" : "删除");
                InvokeSubscriptionButton(delete);
                await UntilAsync(() => DialogsFor(_root.XamlRoot).Length == 1);
                var confirm = DialogsFor(_root.XamlRoot).Single();
                try
                {
                    await LayoutAsync(confirm);
                    Match("delete-title", confirm.Title as string, english ? "Delete history record" : "删除历史记录");
                    Match("delete-message", confirm.Content as string, english
                        ? $"Delete the completed/archived history for “{heading}”? This will not cancel the current subscription."
                        : $"确定删除“{heading}”的完成／归档历史记录吗？此操作不会取消当前订阅。");
                    Require(confirm.DefaultButton == ContentDialogButton.Close, "历史删除确认默认项必须为取消");
                    var cancel = Descendants(confirm).OfType<Button>().Single(button => button.Name == "CloseButton");
                    CheckButton("cancel-deletion", cancel, english ? "Cancel" : "取消");
                    if (!DualScreenProbe.IsSecondary)
                        await SaveProbeScreenAsync($"browse-accessibility-{language}-cancel-history-screen.png", PopupContaining(confirm));
                    InvokeSubscriptionButton(cancel);
                    await UntilAsync(() => !history.ViewModel.Busy && DialogsFor(_root.XamlRoot).Length == 0);
                    Require(history.ViewModel.Items.Single().Id == 777 && server.Writes.Count == 0, "取消后历史记录或请求发生变化");
                }
                finally { if (confirm.IsLoaded) confirm.Hide(); }
            }
            finally
            {
                history.Detach();
                _root.Children.Remove(host);
            }

            var page = new MoviePilotSubscriptionPage();
            _root.Children.Add(page);
            try
            {
                await LayoutAtClientSizeAsync(page, 1200, 900);
                page.Attach(new(service, subscription));
                await UntilAsync(() => page.ViewModel.IsReady && page.MediaViewModel.IsReady);
                var facts = Get<ItemsRepeater>(page, "SubscriptionFacts");
                await LayoutAsync(page);
                facts.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                await LayoutAsync(page);
                var words = Descendants(facts).OfType<TextBlock>().Where(text => text.ActualHeight > 0).Select(text => text.Text).ToArray();
                logs.Add($"{language} subscription-details={string.Join(" | ", words)}");
                foreach (var expected in english
                    ? new[] { "Status", "Active", "Progress", "2 / 4 episodes", "Last updated" }
                    : ["订阅状态", "订阅中", "订阅进度", "2 / 4 集", "上次更新"])
                    if (!words.Contains(expected)) failures.Add($"{language} 订阅详情缺少 {expected}");
                await CaptureAsync(page, "subscription-details");
                await CheckDetailAsync(page, english);
            }
            finally { RemoveProbePage(page); }

            await LayoutAtClientSizeAsync(_root, 1000, 900);
            var removes = 0;
            var showing = MoviePilotSubscriptionEditor.ShowAsync(_root, subscription, service,
                remove: () => { removes++; throw NoPosterWrite(); });
            ContentDialog? dialog = null;
            try
            {
                await UntilAsync(() => (dialog = DialogsFor(_root.XamlRoot).SingleOrDefault()) is not null || showing.IsCompleted);
                if (dialog?.Content is not MoviePilotSubscriptionEditor editor)
                    throw new InvalidOperationException("订阅编辑器未打开");
                await UntilAsync(() => !editor.ViewModel.Busy && editor.ViewModel.Paths.Count > 0);
                await LayoutAsync(editor);
                var header = (Grid)dialog.Title;
                var labels = ((StackPanel)header.Children[1]).Children;
                Match("editor-title", ((TextBlock)labels[0]).Text, english ? "Edit subscription" : "编辑订阅");
                Match("editor-subtitle", ((TextBlock)labels[1]).Text,
                    english ? "搜索 {0} (2026) · Season 1" : "搜索 {0} (2026) · 第 1 季");
                var close = (Button)header.Children[2];
                CheckButton("editor-dismiss", close, english ? "Close subscription editor" : "关闭编辑订阅");
                foreach (var (part, label) in new[]
                {
                    ("PrimaryButton", english ? "Save" : "保存"), ("SecondaryButton", english ? "Unsubscribe" : "取消订阅"),
                    ("CloseButton", english ? "Close" : "关闭")
                }) CheckButton(part, Descendants(dialog).OfType<Button>().Single(button => button.Name == part), label);
                var quality = (MoviePilotSubscriptionChoice)Get<ComboBox>(editor, "QualityInput").SelectedItem;
                Match("editor-quality", quality.Label, english ? "Blu-ray" : "蓝光");
                Match("editor-quality-value", editor.Read().Quality, "Blu-?Ray");
                Match("editor-sites", editor.ViewModel.SitesSummary, "站点八");
                Match("editor-path", Get<ComboBox>(editor, "SavePathInput").Text, "/媒体库/电视剧");
                foreach (var width in new[] { 1000, 520 })
                {
                    await LayoutAtWindowSizeAsync(editor, width, 900);
                    if (!DualScreenProbe.IsSecondary)
                        await SaveProbeScreenAsync($"browse-accessibility-{language}-subscription-editor-{width}-screen.png", PopupContaining(dialog));
                }
                InvokeSubscriptionButton(close);
                Require(await showing.WaitAsync(MoviePilotDialogTimeout) is null, "关闭编辑器意外提交修改");
            }
            finally { await CloseMoviePilotDialogAsync(dialog, showing); }
            logs.Add($"{language} subscription-writes={server.Writes.Count} removes={removes}");
            Require(removes == 0 && server.Writes.Count == 0, "订阅读屏验证意外写入");
        }

        async Task CheckDetailAsync(MoviePilotSubscriptionPage page, bool english)
        {
            var seasons = Get<MoviePilotMediaSeasonsView>(page, "MediaSeasons");
            var groups = Get<ItemsRepeater>(seasons, "EpisodeGroups");
            var list = Get<ItemsRepeater>(seasons, "MediaSeasonList");
            var media = Get<ItemsRepeater>(page, "MediaFacts");
            var summary = Get<ItemsRepeater>(page, "SubscriptionFacts");
            string[] groupTitles = [english ? "Default" : "默认", "Seasons", "Cours"];
            string[] counts = english ? ["2 seasons · 8 eps", "4 seasons · 110 eps", "4 seasons · 48 eps"] : ["2 季 · 8 集", "4 季 · 110 集", "4 季 · 48 集"];
            string[] labels = english
                ? ["Original title", "Status", "Release date", "Last aired", "Runtime", "Type", "Seasons", "Episodes", "Ratings", "Popularity",
                    "Original language", "Country", "Production companies", "Networks"]
                : ["原始标题", "状态", "上映日期", "最近播出", "片长", "类型", "季数", "集数", "评分人数", "热度", "原始语言", "出品国家", "制作公司", "播出平台"];
            string[] values = ["The Long Journey", "Returning Series", "2026-01-01", "2027-01-08", english ? "24 min/ep" : "24 分钟/集", "剧情",
                english ? "2 seasons" : "2 季", english ? "8 episodes" : "8 集", english ? "1,234 votes" : "1,234 人", "88.5", "ja", "日本",
                string.Join(english ? ", " : "、", new[] { "Passione", "KADOKAWA", "Docomo Anime Store", "AT-X", "D-techno", "Crunchyroll", "armabianca", "BS11", "Kansai Television" }),
                english ? "富士电视台, TOKYO MX" : "富士电视台、TOKYO MX"];
            foreach (var width in new[] { 1200, 480 })
            {
                await LayoutAtClientSizeAsync(page, width, 900);
                await UntilAsync(() => FactsArranged(media, page.MediaViewModel.Facts) && FactsArranged(summary, page.ViewModel.DetailSummaryFacts));
                await ShowAsync(seasons, $"season-list-{width}");
                await UntilAsync(() => groups.TryGetElement(2) is Button && list.TryGetElement(1) is Expander);
                Require(groups.ItemsSourceView.Count == 3 && list.ItemsSourceView.Count == 2, "剧集组或季数不符");
                for (var i = 0; i < groupTitles.Length; i++)
                {
                    var button = (Button)groups.TryGetElement(i);
                    var key = $"{width}-group-{i}";
                    var prefix = english ? (i == 0 ? "Current episode group · " : "Switch to episode group · ")
                        : (i == 0 ? "当前剧集组 · " : "切换到剧集组 · ");
                    CheckButton(key, button, prefix + groupTitles[i]);
                    Match(key + "-help", ToolTipService.GetToolTip(button)?.ToString(), english
                        ? (i == 0 ? "Viewing this episode group" : "View the seasons and episodes in this group. Subscriptions use the selected group.")
                        : (i == 0 ? "正在浏览这一组" : "查看这一剧集组的季和集；提交订阅时使用所选剧集组"));
                    var words = VisibleWords(button);
                    Check(key + "-label", words.Single(text => text.Name != "GroupCounts"), groupTitles[i], button);
                    Check(key + "-count", words.Single(text => text.Name == "GroupCounts"), counts[i], button);
                }
                for (var i = 0; i < 2; i++)
                {
                    var row = (Expander)list.TryGetElement(i);
                    var header = (Grid)row.Header;
                    var key = $"{width}-season-{i + 1}";
                    var title = english ? $"Season {i + 1}" : $"第 {i + 1} 季";
                    Match(key, AutomationProperties.GetName(row), title);
                    var words = VisibleWords(header.Children.OfType<StackPanel>().Single());
                    Require(words.Length == (i == 0 ? 4 : 3), $"{key} 季标题的名称、集数或状态不完整");
                    Check(key + "-title", words[0], title, header);
                    Check(key + "-count", words[1], english ? "4 episodes" : "4 集", header);
                    Check(key + "-state", words.Single(text => text.Name == "SeasonHeaderStatus"),
                        english ? (i == 0 ? "In library 1 / 4" : "Missing") : (i == 0 ? "已入库 1 / 4" : "缺失"), header);
                    if (i == 0) Check(key + "-remaining", words.Single(text => text.Name == "SeasonHeaderRemainder"),
                        english ? "Not in library 3" : "未入库 3", header);
                    CheckButton(key + "-subscribe", Descendants(header).OfType<Button>().Single(b => b.Name == "SubscribeMediaSeason"),
                        english ? (i == 0 ? "Subscribed · Standard" : "Not subscribed") : (i == 0 ? "已订阅 · 普通订阅" : "未订阅"), true);
                }
                await ShowAsync(media, $"media-facts-{width}");
                Require(media.ItemsSourceView.Count == labels.Length, "资料字段数量不符");
                for (var i = 0; i < labels.Length; i++)
                {
                    var row = (FrameworkElement)media.TryGetElement(i);
                    var words = VisibleWords(row);
                    Require(words.Length == 2, $"资料第 {i + 1} 行应同时显示标签和值");
                    Check($"{width}-label-{i}", words[0], labels[i], row);
                    Check($"{width}-value-{i}", words[1], values[i], row);
                    if (Bounds(words[0], row).Right > Bounds(words[1], row).Left + 0.5)
                        failures.Add($"{language} {width} 资料 {labels[i]} 的两列重叠");
                }
                await ShowAsync(summary, $"summary-{width}");
            }

            static TextBlock[] VisibleWords(FrameworkElement root) => Descendants(root).OfType<TextBlock>().Where(PanelVisible).ToArray();

            async Task ShowAsync(FrameworkElement element, string scene)
            {
                element.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.5 });
                await CaptureAsync(page, scene);
                var box = Bounds(element, page);
                logs.Add($"{language} {scene} bounds={box} viewport={page.ActualWidth}x{page.ActualHeight}");
                if (!PanelVisible(element) || box.Top < -0.5 || box.Bottom > page.ActualHeight + 0.5)
                    failures.Add($"{language} {scene} 未完整进入视口 {box}");
            }

            void Check(string key, TextBlock text, string expected, FrameworkElement cell)
            {
                Match(key, text.Text, expected);
                var box = Bounds(text, cell);
                logs.Add($"{language} {key} bounds={box} cell={cell.ActualWidth}x{cell.ActualHeight} trimmed={text.IsTextTrimmed}");
                if (text.IsTextTrimmed || box.Left < -0.5 || box.Top < -0.5 || box.Right > cell.ActualWidth + 0.5 || box.Bottom > cell.ActualHeight + 0.5)
                    failures.Add($"{language} {key} 可见文字不完整 {box} trimmed={text.IsTextTrimmed}");
            }
        }

        async Task SidebarAsync(bool english)
        {
            using var fixture = CreateFixture(new SubscriptionProbeServer { Poster = image });
            fixture.Settings.Ui.SidebarExpanded = false;
            var movies = Enumerable.Range(0, 3).Select(i => ProbeMovie("rail-access-" + i, $"{title} {i}", "poster")).ToArray();
            var libraries = new[] { ProbeLibrary("rail-access-lib", "搜索 {0}") };
            fixture.Transport.Reply = WithImages(_ => image, (_, path) =>
            {
                if (path.EndsWith("/Views", StringComparison.Ordinal)) return Json(new { Items = libraries, TotalRecordCount = 1 });
                if (path.EndsWith("/Items/Latest", StringComparison.Ordinal)) return Json(movies);
                if (path.EndsWith("/Items", StringComparison.Ordinal) || path.EndsWith("/Items/Resume", StringComparison.Ordinal))
                    return Json(new { Items = movies, TotalRecordCount = movies.Length });
                return null;
            }, "侧栏读屏验证拒绝写入");
            await fixture.SelectAsync();
            await ConnectMoviePilotAsync(fixture);
            var shell = new ShellPage();
            shell.Attach(fixture.Services);
            Field(shell, "_window", _window);
            _root.Children.Add(shell);
            try
            {
                HomeMotion.ApplyPreference(UiAnimationLevel.Off, gpu);
                await (Task)Call(shell, "EnterShellAsync")!;
                await UntilAsync(() => shell.ActiveContentReady && shell.LibraryViews.Count == 1);
                await LayoutAtClientSizeAsync(shell, 760, 720);
                var nav = Get<NavigationView>(shell, "Sidebar");
                var library = nav.MenuItems.OfType<NavigationViewItem>().Single(item =>
                    item.Tag as string == HomeLayout.LibraryKey(shell.LibraryViews.Single()));
                var subscription = Get<NavigationViewItem>(shell, "SidebarMoviePilotMovies");
                var panel = Get<Border>(shell, "LibraryPreviewPanel");
                var cells = Get<Grid>(shell, "LibraryPreviewCovers");
                foreach (var anchor in new[] { library, subscription })
                {
                    Require(anchor.Visibility == Visibility.Visible && !nav.IsPaneOpen, "侧栏预览入口不可见");
                    await (Task)Call(shell, "ShowLibraryPreviewAsync", anchor, (string)anchor.Tag!)!;
                    await UntilAsync(() => panel.Visibility == Visibility.Visible && cells.Children.Count == 3);
                    await LayoutAsync(panel);
                    var sub = anchor == subscription;
                    var key = sub ? "subscription" : "library";
                    Match($"panel-{key}", AutomationProperties.GetName(panel),
                        english ? $"Library preview: {anchor.Content}" : $"媒体库预览：{anchor.Content}");
                    var buttons = Descendants(cells).OfType<Button>().ToArray();
                    Require(buttons.Length == (sub ? 3 : 6), "侧栏详情或播放入口数量异常");
                    foreach (var button in buttons)
                    {
                        var id = AutomationProperties.GetAutomationId(button);
                        if (button.Tag is MoviePilotSubscription entry)
                            CheckButton(id, button, english ? $"Open subscription: {entry.Title}" : $"打开订阅：{entry.Title}");
                        else
                        {
                            var item = (EmbyItem)button.Tag!;
                            if (id.StartsWith("SidebarLibraryPreviewPlay_", StringComparison.Ordinal))
                                CheckButton(id, button, english ? $"Play: {item.Name}" : $"播放：{item.Name}", true);
                            else CheckButton(id, button, english ? $"View details for {item.Name}" : $"查看{item.Name}详情");
                        }
                    }
                    await UntilAsync(() => Descendants(cells).OfType<Image>().Any(picture => picture.Source is not null));
                    await CaptureAsync(shell, $"sidebar-{key}");
                    Call(shell, "HideLibraryPreview");
                    await UntilAsync(() => panel.Visibility == Visibility.Collapsed);
                }
                Require(fixture.Actions.Plays == 0 && fixture.Transport.Requests.All(r => r.StartsWith("GET ", StringComparison.Ordinal)),
                    "侧栏验证意外触发播放或写入");
            }
            finally
            {
                Call(shell, "HideLibraryPreview");
                Call(shell, "StopMoviePilotMonitoring");
                Call(shell, "ReleaseContent");
                shell.SignInRoot.Detach();
                Field(shell, "_window", null);
                _root.Children.Remove(shell);
                _window!.PlaybackTitleBar = false;
                _window.SetTitleBarHoles();
            }
        }
    }
}
