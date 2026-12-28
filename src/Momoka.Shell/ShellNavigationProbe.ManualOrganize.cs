using System.Net;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private static Button RequireLabeledSearch(AutoSuggestBox box)
    {
        RequireSearchRadius(box);
        var editor = Descendants(box).OfType<TextBox>().Single();
        var frame = Descendants(editor).OfType<Border>().Single(item => item.Name == "BorderElement");
        var submit = Descendants(editor).OfType<Button>().Single(item => item.Name == "QueryButton");
        Require(box.MinHeight == 36 && box.MinWidth == 0 && box.Header is string { Length: > 0 }
            && editor.HeaderTemplate == PanelToken<DataTemplate>("EgPanelFieldHeaderTemplate")
            && PanelVisible(frame) && frame.ActualHeight >= PanelRowHeight - 1 && PanelVisible(submit) && submit.IsEnabled,
            $"{box.Name} 表头、输入区、最小高度或提交键异常");
        return submit;
    }

    private async Task MoviePilotManualOrganizeAsync()
    {
        var server = new ManualOrganizeServer();
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        var service = ConfigureMoviePilot(fixture);
        var originalTheme = ThemeHost.Current;
        MoviePilotReorganizeDialog? dialog = null;
        Task<ContentDialogResult>? showing = null;
        await InspectMoviePilotDialogsAsync(InspectAsync, () => CloseMoviePilotDialogAsync(dialog, showing));

        async Task InspectAsync()
        {
            await ShowAsync();
            var type = Get<ComboBox>(dialog!, "TypeBox");
            var method = Get<ComboBox>(dialog!, "TransferTypeBox");
            var storage = Get<ComboBox>(dialog!, "TargetStorageBox");
            var path = Get<ComboBox>(dialog!, "TargetPathBox");
            var mediaId = Get<AutoSuggestBox>(dialog!, "MediaIdBox");
            // 打开时全部自动：不预选当前条目的类型、编号、季集，也不显示识别区。
            Require(type.SelectedIndex == 0, "打开时类型不是自动");
            Require(mediaId.Text.Length == 0, "媒体编号带了当前条目的值");
            Require(Get<TextBox>(dialog!, "SeasonBox").Text.Length == 0, "季号带了当前条目的值");
            Require(Get<TextBox>(dialog!, "EpisodeBox").Text.Length == 0, "集号带了当前条目的值");
            Require(Get<Grid>(dialog!, "IdentityGrid").Visibility == Visibility.Collapsed, "自动类型仍显示识别区");
            Require(path.Text.Length == 0, "自动匹配覆盖了未确认的目的路径");
            Require(method.SelectedIndex == 0, "自动方式变成了显式目录方式");
            Require(Get<IReadOnlyList<MoviePilotTransferHistory>>(dialog!, "_histories").Single().TransferPath == ManualOrganizeServer.Source, "后台未定位原源文件");
            Require(Get<StackPanel>(dialog!, "HistoryLookupPanel").Visibility == Visibility.Collapsed, "默认仍显示历史查找区");
            Require(Get<ToggleSwitch>(dialog!, "TypeFolderToggle").IsOn, "自动分类没有展示匹配目录的有效值");
            Require(Get<Border>(dialog!, "MatchedPathPanel").Visibility == Visibility.Visible, "缺少使用匹配路径入口");
            // 网页表单保持两列宽度；高度不足时滚正文，按钮仍固定。
            ResizeInspect(1040, 920);
            await LayoutAsync(dialog!);
            await Task.Delay(120);
            var formScroll = Get<ScrollViewer>(dialog!, "FormScroll");
            // ContentDialog 本身铺满遮罩；正文才是可见表面的宽度约束。
            var formBody = Get<Grid>(dialog!, "DialogBody");
            Require(formBody.ActualWidth is >= 600 and <= 672, $"整理正文没有保持网页宽度：{formBody.ActualWidth:0}");
            Require(Grid.GetColumn(Get<StackPanel>(dialog!, "TransferMethodField")) == 1 &&
                Grid.GetRow(Get<StackPanel>(dialog!, "TransferMethodField")) == 0, "目的存储与整理方式未并排");
            Require(Get<Grid>(dialog!, "RecognitionGrid").TransformToVisual(dialog).TransformPoint(default).Y >
                Get<StackPanel>(dialog!, "TargetPathPanel").TransformToVisual(dialog).TransformPoint(default).Y, "类型、数据源没有排在目的路径之后");
            var storageLabel = Get<TextBlock>(dialog!, "TargetStorageLabel");
            Require(storageLabel.TransformToVisual(formScroll).TransformPoint(default).Y >= 0, "首行目的存储标签被滚动区域裁切");
            await SaveProbeScreenAsync("mp-manual-default-screen.png", PopupContaining(dialog!));
            // 选媒体库目录：存储、整理方式、刮削与两个分类开关跟着目录配置走。
            path.Text = "/library";
            await SettleAsync();
            Require(storage.SelectedItem is MoviePilotStorage { Type: "local" }, "选目录没有带出目的存储");
            Require(method.SelectedIndex == 4, "选目录没有带出整理方式");
            Require(Get<ToggleSwitch>(dialog!, "TypeFolderToggle").IsOn, "选目录没有打开按类型分类");
            Require(!Get<ToggleSwitch>(dialog!, "CategoryFolderToggle").IsOn, "选目录没有按目录关闭按类别分类");
            Require(Get<ToggleSwitch>(dialog!, "ScrapeToggle").IsOn, "选目录没有带出刮削");
            Require(Get<Border>(dialog!, "MatchedPathPanel").Visibility == Visibility.Collapsed, "显式路径仍显示自动匹配");
            // 与上游一致：已手选的整理方式不被后来的路径覆盖；陌生路径退到本地复制。
            path.Text = "/custom/library";
            await SettleAsync();
            Require(method.SelectedIndex == 4, "后来的路径覆盖了已手选的整理方式");
            // 回到自动：显式值全部清空，交回后端匹配。
            path.Text = "";
            await UntilAsync(() => Get<Border>(dialog!, "MatchedPathPanel").Visibility == Visibility.Visible &&
                method.SelectedIndex == 0 && storage.SelectedIndex == 0);
            // 手选电视剧、TMDB 来源与编号后才有剧集组，取回两组供下拉。
            type.SelectedIndex = 2;
            await LayoutAsync(dialog!);
            RequireSearchRadius(mediaId);
            Get<ComboBox>(dialog!, "SourceBox").SelectedIndex = 1;
            mediaId.Text = "123";
            Call(dialog!, "QueueGroupLookup");
            await UntilAsync(() => Get<ComboBox>(dialog!, "EpisodeGroupBox").Items.Count == 2);
            await LayoutAsync(dialog!);
            await Task.Delay(120);
            Require(formScroll.ViewportHeight > 0, "表单滚动视口不可用");
            foreach (var (width, height) in new[] { (1040, 920), (720, 850), (520, 640) })
            {
                ResizeInspect(width, height);
                await LayoutAsync(dialog!);
                await Task.Delay(100);
                var body = Get<Grid>(dialog!, "DialogBody");
                var scroll = Get<ScrollViewer>(dialog!, "FormScroll");
                scroll.ChangeView(null, 0, null, disableAnimation: true);
                await Task.Delay(100);
                foreach (var action in new[] { "PreviewButton", "QueueButton", "ReorganizeButton", "DismissReorganize" })
                {
                    var button = Get<Button>(dialog!, action);
                    if (action == "DismissReorganize") RequirePanelClose(button);
                    else Require(button.ActualWidth >= 40 && button.ActualHeight >= PanelRowHeight, "操作按钮被压缩：" + action);
                    Require(AutomationProperties.GetAutomationId(button).Length > 0 || button.Name.Length > 0, "操作按钮无法定位：" + action);
                    var position = button.TransformToVisual(dialog!).TransformPoint(default);
                    Require(position.X >= 0 && position.Y >= 0 && position.X + button.ActualWidth <= dialog!.ActualWidth + 1 &&
                        position.Y + button.ActualHeight <= dialog.ActualHeight + 1, "操作按钮被裁切：" + action);
                }
                var episode = Get<TextBox>(dialog!, "EpisodeBox");
                Require(episode.ActualWidth >= 200, "窄窗季集输入被压扁");
                Require(body.ActualWidth <= dialog!.ActualWidth + 1 && scroll.HorizontalScrollMode == ScrollMode.Disabled,
                    "表单没有限制横向滚动");
                var footer = Get<Grid>(dialog!, "ActionsGrid");
                var before = footer.TransformToVisual(dialog!).TransformPoint(default).Y;
                scroll.ChangeView(null, scroll.ScrollableHeight, null, disableAnimation: true);
                await Task.Delay(130);
                Require(Math.Abs(before - footer.TransformToVisual(dialog!).TransformPoint(default).Y) < 1, "底部操作跟随正文滚动");
                await SaveProbeScreenAsync($"mp-manual-{width}-bottom-screen.png", PopupContaining(dialog!));
                scroll.ChangeView(null, 0, null, disableAnimation: true);
                await Task.Delay(130);
                await SaveProbeScreenAsync($"mp-manual-{width}-screen.png", PopupContaining(dialog!));
            }
            ResizeInspect(1040, 920);
            await LayoutAsync(dialog!);
            foreach (var theme in Momoka.Theming.UiThemes.All)
            {
                await ApplyMoviePilotPaletteAsync(dialog!, theme);
                RequirePosterControls(dialog!, $"mp-manual-{theme.Id}-screen.png");
                await SaveProbeScreenAsync($"mp-manual-{theme.Id}-screen.png", PopupContaining(dialog!));
            }
            await ApplyMoviePilotPaletteAsync(dialog!, originalTheme);
            Invoke("UseMatchedPathButton");
            await LayoutAsync(dialog!);
            Require(Get<ComboBox>(dialog!, "TargetPathBox").Text == "/library", "匹配路径按钮未应用路径");
            Require(Get<ComboBox>(dialog!, "TargetStorageBox").SelectedItem is MoviePilotStorage { Type: "local" }, "匹配路径遗漏存储");
            Require(Get<ComboBox>(dialog!, "TransferTypeBox").SelectedIndex == 4, "匹配路径遗漏软链接方式");
            Require(Get<ToggleSwitch>(dialog!, "ScrapeToggle").IsOn, "匹配路径遗漏刮削设置");
            Get<TextBox>(dialog!, "EpisodeFormatBox").Text = "第{ep}集";
            Get<TextBox>(dialog!, "EpisodeOffsetBox").Text = "-10";
            Get<TextBox>(dialog!, "PartBox").Text = "part2";
            Get<ToggleSwitch>(dialog!, "FromHistoryToggle").IsOn = true;
            Call(dialog!, "OnFromHistoryChanged", Get<ToggleSwitch>(dialog!, "FromHistoryToggle"), new RoutedEventArgs());
            Require(Get<Grid>(dialog!, "IdentityGrid").Visibility == Visibility.Collapsed, "复用历史没有收起手填识别区");
            Require(Get<StackPanel>(dialog!, "PartField").Visibility == Visibility.Collapsed, "复用历史仍允许手填分段");
            await LayoutAsync(dialog!);
            await SaveProbeScreenAsync("mp-manual-history-screen.png", PopupContaining(dialog!));
            Invoke("PreviewButton");
            await UntilAsync(() => server.Previews == 1 && !Get<ProgressRing>(dialog!, "PreviewRing").IsActive);
            Require(server.HistoryWithoutPart && server.Writes == 0, "复用历史预览混入手填分段或写入");
            Get<ToggleSwitch>(dialog!, "FromHistoryToggle").IsOn = false;
            Call(dialog!, "OnFromHistoryChanged", Get<ToggleSwitch>(dialog!, "FromHistoryToggle"), new RoutedEventArgs());
            Require(Get<StackPanel>(dialog!, "PartField").Visibility == Visibility.Visible &&
                Get<TextBox>(dialog!, "PartBox").Text == "part2" &&
                Get<TextBox>(dialog!, "EpisodeFormatBox").Text == "第{ep}集" &&
                Get<TextBox>(dialog!, "EpisodeOffsetBox").Text == "-10", "关闭复用历史丢失手填内容");
            Get<ComboBox>(dialog!, "EpisodeGroupBox").Text = "group-1";
            Invoke("PreviewButton");
            await UntilAsync(() => server.Previews == 2 && !Get<ProgressRing>(dialog!, "PreviewRing").IsActive);
            Require(!Get<Button>(dialog!, "ReorganizeButton").IsEnabled && !Get<Button>(dialog!, "QueueButton").IsEnabled,
                "未经明确确认即可提交");
            Require(Get<Border>(dialog!, "ConfirmationPanel").Visibility == Visibility.Visible, "完整预览没有同窗确认");
            Get<CheckBox>(dialog!, "ConfirmChanges").IsChecked = true;
            Require(Get<Button>(dialog!, "ReorganizeButton").IsEnabled, "核对确认后仍不能提交");
            await SaveProbeScreenAsync("mp-manual-preview-screen.png", PopupContaining(dialog!));
            Get<TextBox>(dialog!, "PartBox").Text = "part1";
            await UntilAsync(() => !Get<Button>(dialog!, "ReorganizeButton").IsEnabled && !Get<Button>(dialog!, "QueueButton").IsEnabled);
            Require(!Get<Button>(dialog!, "ReorganizeButton").IsEnabled && !Get<Button>(dialog!, "QueueButton").IsEnabled,
                "编辑表单未撤销旧预览确认");
            await CloseMoviePilotDialogAsync(dialog, showing);
            Require(server.Writes == 0, "取消窗口发送了写请求");
            await ShowAsync();
            Invoke("PreviewButton");
            await UntilAsync(() => server.Previews == 3 && !Get<ProgressRing>(dialog!, "PreviewRing").IsActive);
            Get<CheckBox>(dialog!, "ConfirmChanges").IsChecked = true;
            Invoke("QueueButton");
            await UntilAsync(() => server.Writes == 1 && !Get<ProgressRing>(dialog!, "PreviewRing").IsActive);
            Require(server.Background && Get<InfoBar>(dialog!, "Problem").Severity == InfoBarSeverity.Success,
                "入队没有提交到假服务器或缺回执");
            Require(!Get<Button>(dialog!, "QueueButton").IsEnabled && !Get<Button>(dialog!, "PreviewButton").IsEnabled,
                "已提交窗口重新开放了重复请求");
            Require(fixture.Actions.Plays == 0, "手动整理探针不应播放");
            await CloseMoviePilotDialogAsync(dialog, showing);
            server.EmptyHistory = true;
            await ShowAsync(expectHistoryProblem: true);
            Require(Get<StackPanel>(dialog!, "HistoryLookupPanel").Visibility == Visibility.Visible &&
                !Get<Button>(dialog!, "PreviewButton").IsEnabled, "缺少原记录时未展示直接重试入口");
            var historySearch = Get<AutoSuggestBox>(dialog!, "HistoryQuery");
            var historySubmit = RequireLabeledSearch(historySearch);
            var historyEditor = Descendants(historySearch).OfType<TextBox>().Single();
            Require(historyEditor.Focus(FocusState.Keyboard), "历史检索不能键盘聚焦");
            await LayoutAsync(dialog!);
            Require(ReferenceEquals(FocusManager.GetFocusedElement(historyEditor.XamlRoot), historyEditor), "历史检索没有保留焦点");
            await SaveProbeScreenAsync("mp-manual-history-missing-screen.png", PopupContaining(dialog!));
            server.EmptyHistory = false;
            new ButtonAutomationPeer(historySubmit).Invoke();
            await UntilAsync(() => Get<Button>(dialog!, "PreviewButton").IsEnabled &&
                Get<StackPanel>(dialog!, "HistoryLookupPanel").Visibility == Visibility.Collapsed);
            Require(!Get<InfoBar>(dialog!, "Problem").IsOpen && server.Writes == 1, "历史恢复后仍报错或额外提交整理");
            await SaveProbeScreenAsync("mp-manual-history-recovered-screen.png", PopupContaining(dialog!));
        }

        async Task ShowAsync(bool expectHistoryProblem = false)
        {
            dialog = new MoviePilotReorganizeDialog(service, new MoviePilotTransferContext("离线测试剧集", "电视剧", "123", 1, "01",
                [new("第一集", ManualOrganizeServer.Target)]))
            { XamlRoot = _root.XamlRoot };
            showing = dialog.ShowAsync().AsTask();
            await UntilAsync(() => showing.IsCompleted || !Get<bool>(dialog, "_busy") &&
                (Get<MoviePilotTransferOptions?>(dialog, "_options") is not null || Get<InfoBar>(dialog, "Problem").IsOpen));
            if (showing.IsCompleted)
            {
                await showing;
                throw new InvalidOperationException("手动整理表单在加载完成前已关闭");
            }
            Require(Get<InfoBar>(dialog, "Problem").IsOpen == expectHistoryProblem, Get<InfoBar>(dialog, "Problem").Message);
            await LayoutAsync(dialog);
        }
        void Invoke(string name)
        {
            var button = Get<Button>(dialog!, name);
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
        }
    }

    private sealed class ManualOrganizeServer : HttpMessageHandler
    {
        internal const string Source = "/downloads/Fixture.Series.S01E01.1080p.mkv";
        internal const string Target = "/library/Fixture/Season 01/Fixture.S01E01.mkv";
        internal bool HistoryWithoutPart { get; private set; }
        internal int Previews { get; private set; }
        internal int Writes { get; private set; }
        internal bool Background { get; private set; }
        internal bool EmptyHistory { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Require(request.RequestUri!.Host == "moviepilot.invalid", "手动整理探针拒绝真实网络");
            var path = request.RequestUri.AbsolutePath;
            if (path.EndsWith("login/access-token", StringComparison.Ordinal)) return Json(new { access_token = "fixture" }, envelope: false);
            if (path.EndsWith("storage/options", StringComparison.Ordinal)) return Json(new[] { new { name = "本地", type = "local" } });
            if (path.EndsWith("storage/directories", StringComparison.Ordinal)) return Json(new[] { new
            {
                library_storage = "local", library_path = "/library", transfer_type = "softlink", scraping = true,
                library_type_folder = true, library_category_folder = false
            } });
            if (path.EndsWith("media/source", StringComparison.Ordinal)) return Json(new[]
            {
                new { name = "TheMovieDb", media_source = "themoviedb", media_types = new[] { "电影", "电视剧" } },
                new { name = "豆瓣", media_source = "douban", media_types = new[] { "电影", "电视剧" } }
            });
            if (path.EndsWith("system/global/user", StringComparison.Ordinal)) return Json(new { RECOGNIZE_SOURCE = "douban" });
            if (path.EndsWith("history/transfer", StringComparison.Ordinal) && EmptyHistory) return Json(new { total = 0, list = Array.Empty<object>() });
            if (path.EndsWith("history/transfer", StringComparison.Ordinal)) return Json(new
            {
                total = 1,
                list = new[] { new
            {
                id = 1859, title = "离线测试剧集", type = "电视剧", status = true, mode = "softlink", media_source = "themoviedb",
                media_id = "123", seasons = "S01", episodes = "E01", date = "2026-10-28 10:00:00", src = Source, dest = Target,
                src_fileitem = new { storage = "local", type = "file", path = Source },
                dest_fileitem = new { storage = "local", type = "file", path = Target }
            } }
            });
            if (path.EndsWith("transfer/manual/target-path", StringComparison.Ordinal)) return Json(new
            { target_storage = "local", target_path = "/library", transfer_type = "softlink", scrape = true, library_type_folder = true, library_category_folder = false });
            if (path.Contains("media/groups/", StringComparison.Ordinal)) return Json(new[]
            { new { id = "group-1", name = "播出顺序", group_count = 1, episode_count = 12 } });
            if (path.EndsWith("storage/list", StringComparison.Ordinal)) return Json(new[] { new { storage = "local", type = "file", path = Source } });
            if (path.EndsWith("transfer/manual", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Require(body.RootElement.GetProperty("logid").GetInt64() == 1859, "手动整理未提交原记录编号");
                var preview = body.RootElement.GetProperty("preview").GetBoolean();
                if (preview && body.RootElement.GetProperty("from_history").GetBoolean())
                    HistoryWithoutPart = !body.RootElement.TryGetProperty("episode_part", out _);
                if (preview) Previews++; else { Writes++; Background = request.RequestUri.Query == "?background=true"; }
                return Json(new { items = new[] { new { source = Source, target = "/library/Fixture/Season 01/Fixture.S01E02.mkv", success = true, state = preview ? "preview" : "accepted" } } });
            }
            throw new InvalidOperationException("未登记的手动整理请求：" + path);
        }
        private static HttpResponseMessage Json(object data, bool envelope = true) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(envelope ? new { success = true, data } : data), Encoding.UTF8, "application/json") };
    }
}
