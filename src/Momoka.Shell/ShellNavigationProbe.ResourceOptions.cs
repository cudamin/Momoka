using System.Text.Json;
using Microsoft.UI.Xaml.Documents;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.System;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotResourceOptionsAsync()
    {
        var server = new ResourceOptionsServer();
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        var service = ConfigureMoviePilot(fixture);
        var view = new MoviePilotVersionsView();
        var precise = new MoviePilotResourcePanel();
        _root.Children.Add(view);
        try
        {
            var launcher = new AniBtRecordingLauncher();
            view.Attach(service, launcher);
            await view.SearchAsync("测试资源");
            var browser = view.ViewModel.Browser;
            Require(browser.Rows.Count == 3 && browser.VisibleRows.Count == 4,
                "同发布跨站点没有折成一张卡，或筛选范围丢掉了组内来源");
            var first = browser.Rows[0];
            Require(first.More.Count == 1 && first.More[0].Resource.SiteName == "站点乙", "卡片没有列出同发布的其它站点");
            var list = Get<MoviePilotResourceBrowser>(view, "Browser");
            await LayoutAsync(view);
            var seasons = Get<MoviePilotResourceFacetPicker>(list, "SeasonFilter");
            Get<Flyout>(seasons, "ChoicesFlyout").ShowAt(Get<DropDownButton>(seasons, "OpenFacet"));
            await LayoutAsync(seasons);

            // 弹层里的选项要等 Flyout 真把内容建出来：ShowAt 之后立刻数，机器忙时一个 ToggleButton 都还没有，
            // Single 会抛「Sequence contains no matching element」。等到它出现，再按名字取那一颗。
            await UntilAsync(() => Descendants(Get<ItemsControl>(seasons, "FacetChoices")).OfType<ToggleButton>()
                .Any(box => AutomationProperties.GetName(box) == "季 · S02"));
            var chooseSeason = Descendants(Get<ItemsControl>(seasons, "FacetChoices")).OfType<ToggleButton>()
                .Single(box => AutomationProperties.GetName(box) == "季 · S02");
            ((IToggleProvider)new ToggleButtonAutomationPeer(chooseSeason).GetPattern(PatternInterface.Toggle)).Toggle();
            seasons.ClosePopup();
            var filterDialog = list.OpenAdvancedFilters();
            await LayoutAsync(filterDialog);
            await UntilAsync(() => Descendants(Get<ItemsControl>(filterDialog, "EpisodeFilter")).OfType<ToggleButton>()
                .Any(button => AutomationProperties.GetName(button) == "集 · E02"));
            var chooseEpisode = Descendants(Get<ItemsControl>(filterDialog, "EpisodeFilter")).OfType<ToggleButton>()
                .Single(button => AutomationProperties.GetName(button) == "集 · E02");
            ((IToggleProvider)new ToggleButtonAutomationPeer(chooseEpisode).GetPattern(PatternInterface.Toggle)).Toggle();
            filterDialog.Hide();
            Require(browser.Rows.Count == 1 && browser.Rows[0].Resource.Seasons.Contains(2), "季集控件未实际筛选结果");
            first.State = MoviePilotDownloadState.Uncertain;
            browser.ResetCommand.Execute(null);
            Require(ReferenceEquals(browser.Rows[0], first) && first.State == MoviePilotDownloadState.Uncertain,
                "清除筛选丢失原行或下载状态");
            // 截图里留一张「已加入下载」的卡：底栏状态字和整圈强调色都要在真实尺寸下看得见。
            first.State = MoviePilotDownloadState.Done;
            Require(Get<ItemsView>(list, "ResourceList").ItemsSource == browser.Rows, "资源列表没有使用卡片结果集合");
            foreach (var width in new[] { 1040, 720, 520 })
            {
                await LayoutAtWindowSizeAsync(view, width, 980);
                await Task.Delay(450);
                await SaveReturnFrameAsync(view, $"mp-resources-{width}.png");
                await SaveProbeScreenAsync($"mp-resources-screen-{width}.png");
            }
            await LayoutAtWindowSizeAsync(view, 720, 980);
            await Task.Delay(450);
            var filters = list.OpenAdvancedFilters();
            await LayoutAsync(filters);
            var filterInput = Get<TextBox>(filters, "FilterText");
            try
            {
                await LayoutAsync(filterInput);
                RequireSearchRadius(filterInput);
                await SaveProbeScreenAsync("mp-resources-search-radius-screen.png", PopupContaining(filters));
            }
            finally { filters.Hide(); }
            // 卡片本身就是下载入口（2026-10-29）：不许再画下载键，点击走的是真实的 ItemsView 调用路径。
            Require(Get<ItemsView>(list, "ResourceList").IsItemInvokedEnabled, "资源卡没有接到点击下载");
            Require(!Descendants(list).OfType<Button>().Any(button => button.Name == "DownloadResource"),
                "资源卡仍在画下载按钮");
            await SaveProbeScreenAsync("mp-resources-cards-screen.png");

            ItemContainer Card(MoviePilotResourceRow item) => Descendants(list).OfType<ItemContainer>().Single(container =>
                Descendants(container).OfType<Button>().Any(button => button.Name == "OpenTorrentPage" && ReferenceEquals(button.Tag, item)));

            var moreButton = Descendants(list).OfType<Button>().FirstOrDefault(button =>
                button.Name == "MoreSources" && button.Visibility == Microsoft.UI.Xaml.Visibility.Visible);
            Require(moreButton is { Visibility: Microsoft.UI.Xaml.Visibility.Visible } &&
                AutomationProperties.GetName(moreButton).Contains("其他来源", StringComparison.Ordinal), "折叠栏没有显示或没有读屏名称");
            // 截图用的已下载卡本来就不能再次下载，恢复为可下载状态才能检测按钮误触。
            first.State = MoviePilotDownloadState.Idle;
            Require(first.DownloadCommand.CanExecute(null), "更多来源所在卡片无法下载");
            list.CardActions.Begin(Descendants(moreButton!).OfType<TextBlock>().First());
            Press(moreButton!);
            await UntilAsync(() => list.MoreSourcesDialog is not null);
            var moreDialog = list.MoreSourcesDialog!;
            await LayoutAsync(moreDialog);
            Require(moreDialog.Rows.Count == 1 && ReferenceEquals(moreDialog.Rows[0], first.More[0]), "弹窗清单不是这一组的其余站点");
            var source = moreDialog.Rows[0];
            var sourcePage = Descendants(moreDialog).OfType<Button>().Single(b => b.Name == "OpenSourcePage");
            Require(source.DownloadCommand.CanExecute(null), "其他来源样本必须可下载");
            moreDialog.CardActions.Begin(sourcePage.Content);
            Press(sourcePage);
            await UntilAsync(() => launcher.Urls.Count > 0);
            Require(launcher.Urls.Single() == source.Resource.DetailsUri!.AbsoluteUri && !moreDialog.ChooseSource(source)
                && source.DownloadCommand.ExecutionTask is null && list.MoreSourcesDialog == moreDialog,
                "点其他来源的站点详情选中了下载行或打开了错误页面");
            await SaveProbeScreenAsync("mp-more-sources-screen.png", PopupContaining(moreDialog));
            moreDialog.Hide();
            await UntilAsync(() => list.MoreSourcesDialog is null);
            new ItemContainerAutomationPeer(Card(first)).Invoke();
            await LayoutAsync(list);
            Require(first.DownloadCommand.ExecutionTask is null, "更多来源按钮也触发了下载");

            // UIA 激活按钮不产生指针事件，显式从真实图标开始，重放延迟到达的整卡调用。
            var row = browser.Rows[1];
            var card = Card(row);
            var details = Descendants(card).OfType<Button>().Single(b => b.Name == "OpenTorrentPage");
            Require(row.DownloadCommand.CanExecute(null) && details.IsEnabled, "站点详情样本必须同时可打开且可下载");
            list.CardActions.Begin(details.Content);
            Press(details);
            await UntilAsync(() => launcher.Urls.Count >= 2);
            await Task.Delay(650);
            new ItemContainerAutomationPeer(card).Invoke();
            await LayoutAsync(list);
            Require(launcher.Urls.Count == 2 && launcher.Urls[1] == row.Resource.DetailsUri!.AbsoluteUri
                && row.DownloadCommand.ExecutionTask is null && server.Downloads.Count == 0
                && !DialogsFor(list.XamlRoot).OfType<MoviePilotDownloadDialog>().Any(), "站点详情触发下载确认或打开了错误页面");
            await SaveProbeScreenAsync("mp-site-details-screen.png");

            foreach (var key in new[] { VirtualKey.Enter, VirtualKey.Space, VirtualKey.GamepadA })
            {
                list.CardActions.BeginKey(key, details);
                Require(list.CardActions.Consume(row), $"详情按钮的 {key} 引发整卡下载");
            }
            foreach (var key in new[] { VirtualKey.Tab, VirtualKey.Right })
            {
                list.CardActions.Begin(details);
                list.CardActions.BeginKey(key, details);
                Require(!list.CardActions.Consume(row), $"{key} 离开按钮后误拦下一次选卡");
            }

            // 按钮操作没有补报时，下一次从卡片本身发起的调用依然有效。
            list.CardActions.Begin(details);
            list.CardActions.Begin(card);
            new ItemContainerAutomationPeer(card).Invoke();
            var dialog = await DownloadDialogAsync();
            var cancelled = row.DownloadCommand.ExecutionTask!;
            await SaveProbeScreenAsync("mp-card-confirm-screen.png", PopupContaining(dialog));
            Require(dialog.DefaultButton == ContentDialogButton.None, "下载对话框不能由普通回车触发默认提交");
            InvokeDialog(dialog, "CloseButton");
            await cancelled;
            Require(server.Downloads.Count == 0 && row.State == MoviePilotDownloadState.Idle, "取消下载仍提交或锁住行");

            // 点站点详情后重新打开来源列表，主动选择同一行应能正常确认和取消。
            var cancelDialog = list.OpenMoreSources(first)
                ?? throw new InvalidOperationException("取消整卡下载后无法重新打开其他来源");
            await LayoutAsync(cancelDialog);
            Require(cancelDialog.ChooseSource(source), "站点详情拦住了下一次独立选择来源");
            dialog = await DownloadDialogAsync();
            var cancelledSource = source.DownloadCommand.ExecutionTask!;
            await SaveProbeScreenAsync("mp-source-confirm-screen.png", PopupContaining(dialog));
            InvokeDialog(dialog, "CloseButton");
            await cancelledSource;
            Require(server.Downloads.Count == 0 && source.State == MoviePilotDownloadState.Idle
                && source.DownloadCommand.CanExecute(null) && launcher.Urls.Count == 2,
                "取消来源下载仍提交、重复打开站点或未恢复可下载状态");

            var submitDialog = list.OpenMoreSources(first);
            Require(submitDialog is not null, "折叠栏没有打开其他来源");
            await LayoutAsync(submitDialog!);
            var submitRow = submitDialog!.Rows[0];
            Require(submitDialog.ChooseSource(submitRow), "其他来源行没有开始下载确认");
            dialog = await DownloadDialogAsync();
            var submitted = submitRow.DownloadCommand.ExecutionTask!;
            await UntilAsync(() => !dialog.ViewModel.Busy);
            Require(dialog.ViewModel.CanSubmit && Get<StackPanel>(dialog, "DownloadAdvanced").Visibility == Microsoft.UI.Xaml.Visibility.Collapsed,
                "默认下载不应要求修改识别，高级选项应默认收起");
            server.FailSources = true;
            await dialog.ViewModel.ToggleAdvancedCommand.ExecuteAsync(null);
            Require(dialog.ViewModel.NoticeOpen, "数据源失败未显示恢复入口");
            server.FailSources = false;
            server.FailPaths = true;
            await dialog.ViewModel.RefreshCommand.ExecuteAsync(null);
            Require(dialog.ViewModel.NoticeOpen && dialog.ViewModel.NoticeTitle?.Contains("下载选项", StringComparison.Ordinal) == true,
                "刷新来源掩盖了下载目录加载失败");
            server.FailPaths = false;
            await dialog.ViewModel.RefreshCommand.ExecuteAsync(null);
            Require(dialog.ViewModel.Sources.Count == 2 && dialog.ViewModel.MediaId == "42" && dialog.ViewModel.CanSubmit,
                "刷新未重试数据源，改变原媒体身份或没有剔除音乐来源");
            Get<ComboBox>(dialog, "DownloadMediaSource").SelectedItem = dialog.ViewModel.Sources.Single(source => source.Id == "anilist");
            Require(dialog.ViewModel.MediaId.Length == 0 && !dialog.IsPrimaryButtonEnabled,
                "切换来源没有清空旧编号并等待核对");
            Get<TextBox>(dialog, "DownloadMediaId").Text = "999";
            await dialog.ViewModel.ResolveCommand.ExecuteAsync(null);
            Require(dialog.ViewModel.NoticeOpen && !dialog.IsPrimaryButtonEnabled, "错误媒体编号没有阻止下载");
            dialog.ViewModel.ResetIdentityCommand.Execute(null);
            Require(!dialog.ViewModel.NoticeOpen && dialog.ViewModel.CanSubmit && dialog.ViewModel.Options.Media is null &&
                dialog.ViewModel.Source?.Id == "themoviedb" && dialog.ViewModel.MediaId == "42", "恢复原识别未清除错误或仍携带覆盖身份");
            Get<ComboBox>(dialog, "DownloadMediaSource").SelectedItem = dialog.ViewModel.Sources.Single(source => source.Id == "anilist");
            Get<TextBox>(dialog, "DownloadMediaId").Text = "73";
            await dialog.ViewModel.ResolveCommand.ExecuteAsync(null);
            Require(dialog.ViewModel.CanSubmit && dialog.ViewModel.Options.Media?.Id == "73", "手填编号未核对为完整媒体");
            await dialog.ViewModel.ToggleAdvancedCommand.ExecuteAsync(null);
            Require(Get<StackPanel>(dialog, "DownloadAdvanced").Visibility == Microsoft.UI.Xaml.Visibility.Collapsed &&
                dialog.ViewModel.Options.Media?.Id == "73", "收起高级选项清空已核对身份");
            await dialog.ViewModel.ToggleAdvancedCommand.ExecuteAsync(null);
            dialog.ViewModel.ToggleSearchCommand.Execute(null);
            await LayoutAsync(dialog);
            RequireSearchRadius(Get<TextBox>(dialog, "DownloadSearchText"));
            Get<TextBox>(dialog, "DownloadSearchText").Text = "核对剧集";
            await dialog.ViewModel.SearchCommand.ExecuteAsync(null);
            Require(dialog.ViewModel.Matches.Count == 1, "按片名搜索没有限定来源和类型");
            await dialog.ViewModel.SelectMatchAsync(dialog.ViewModel.Matches[0]);
            Require(dialog.ViewModel.Options.Media?.Id == "74" && !dialog.ViewModel.SearchOpen && dialog.ViewModel.CanSubmit,
                "选择片名结果没有核对并回填编号");
            Get<ComboBox>(dialog, "DownloadClient").SelectedItem = "下载器乙";
            Get<ComboBox>(dialog, "DownloadPath").SelectedItem = "rclone:/media/动画";
            await LayoutAsync(dialog);
            Require(Get<ComboBox>(dialog, "DownloadPath").Text == "rclone:/media/动画", "选择保存路径未进入编辑框");
            await SaveProbeScreenAsync("mp-download-options-screen.png", PopupContaining(dialog));
            foreach (var width in new[] { 720, 420 })
            {
                await LayoutAtWindowSizeAsync(dialog, width, 900);
                await Task.Delay(250);
                Require(Get<ComboBox>(dialog, "DownloadClient").ActualWidth > 100 && Get<ComboBox>(dialog, "DownloadPath").ActualWidth > 100,
                    "窄窗压扁下载器或保存目录");
                RequireDownloadCounts(dialog);
                await SaveProbeScreenAsync($"mp-download-{width}-screen.png", PopupContaining(dialog));
            }
            ResizeInspect(720, 980);
            var restoreTheme = ThemeHost.Capture();
            try
            {
                foreach (var theme in Momoka.Theming.UiThemes.All)
                {
                    ThemeHost.Apply(theme.Id);
                    await LayoutAsync(dialog);
                    var primary = Descendants(dialog).OfType<Button>().Single(button => button.Name == "PrimaryButton");
                    var close = Descendants(dialog).OfType<Button>().Single(button => button.Name == "CloseButton");
                    Require(primary.Background is SolidColorBrush primaryBrush && close.Background is SolidColorBrush closeBrush &&
                        primaryBrush.Color != closeBrush.Color, "开始下载与取消使用了相同的强调底色");
                    await Task.Delay(160);
                    await SaveProbeScreenAsync($"mp-download-{theme.Id}-screen.png", PopupContaining(dialog));
                }
            }
            finally { restoreTheme(); }
            // 点「开始下载」后弹窗留住并转「正在添加下载」，等提交结果回来才关；转圈期间不许再提交、也关不掉。
            var sawSubmitting = false;
            dialog.ViewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MoviePilotDownloadViewModel.Submitting) && dialog.ViewModel.Submitting)
                    sawSubmitting = true;
            };
            server.PendingDownload = Pending<bool>();
            InvokeDialog(dialog, "PrimaryButton");
            await UntilAsync(() => sawSubmitting && server.Downloads.Count == 1);
            await LayoutAsync(dialog);
            Require(dialog.ViewModel.Submitting && !dialog.IsPrimaryButtonEnabled, "提交期间没有显示「正在添加下载」或仍可重复提交");
            await Task.Delay(200);
            await SaveProbeScreenAsync("mp-download-submitting-screen.png", PopupContaining(dialog));
            dialog.Hide();
            await Task.Delay(150);
            Require(VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot).SelectMany(popup => Descendants(popup.Child))
                .OfType<MoviePilotDownloadDialog>().Any(open => ReferenceEquals(open, dialog)), "提交期间弹窗被关掉了");
            server.PendingDownload.TrySetResult(true);
            await submitted;
            Require(!dialog.ViewModel.Submitting && server.Downloads.Count == 1 && submitRow.State == MoviePilotDownloadState.Done,
                "确认未提交到假下载器或提交结束没有收起转圈");
            var body = server.Downloads[0];
            Require(body.GetProperty("downloader").GetString() == "下载器乙" &&
                body.GetProperty("save_path").GetString() == "rclone:/media/动画" &&
                body.GetProperty("torrent_in").GetProperty("site_name").GetString() == "站点乙" &&
                body.GetProperty("media_in").GetProperty("media_source").GetString() == "anilist" &&
                body.GetProperty("media_in").GetProperty("media_id").GetString() == "74", "下载选项、核对媒体或跨站点资源传错");

            var custom = browser.Rows[2];
            Require(list.OpenDownload(custom), "卡片第三次点击没有开始下载确认");
            var customTask = custom.DownloadCommand.ExecutionTask!;
            dialog = await DownloadDialogAsync();
            await UntilAsync(() => !dialog.ViewModel.Busy);
            Get<ComboBox>(dialog, "DownloadPath").Text = "/downloads/custom path";
            InvokeDialog(dialog, "PrimaryButton");
            await customTask;
            Require(server.Downloads.Count == 2 && !server.Downloads[1].TryGetProperty("downloader", out _) &&
                server.Downloads[1].GetProperty("save_path").GetString() == "/downloads/custom path", "默认下载器或自定义路径未正确提交");

            server.PendingChoices = Pending<bool>();
            var pendingRow = browser.Rows[1];
            Require(list.OpenDownload(pendingRow), "卡片第四次点击没有开始下载确认");
            var pending = pendingRow.DownloadCommand.ExecutionTask!;
            dialog = await DownloadDialogAsync();
            Require(dialog.ViewModel.Busy && !dialog.IsPrimaryButtonEnabled, "加载选项时允许提前提交");
            view.Release();
            await pending;
            server.PendingChoices.TrySetResult(true);
            await Task.Delay(150);
            Require(server.Downloads.Count == 2 && dialog.ViewModel.Paths.Count == 0, "离页后仍提交下载或旧选项回填");
            _root.Children.Remove(view);
            precise.Margin = new Microsoft.UI.Xaml.Thickness(16, 40, 16, 16);
            _root.Children.Add(precise);
            var before = server.Searches;
            precise.Open(service, new MoviePilotMedia { Title = "测试剧集", Type = "电视剧", MediaSource = "themoviedb", MediaId = "42" }, fixture.Launcher);
            await LayoutAsync(precise);
            Require(server.Searches == before && precise.ViewModel.ShowEmptyNotice, "点击媒体搜索资源后未经选择立即搜索");
            await precise.ViewModel.SearchSites.EnsureLoadedAsync();
            precise.ViewModel.SearchSites.UseDefault = false;
            precise.ViewModel.SearchSites.Sites[1].Selected = true;
            await SaveProbeScreenAsync("mp-search-before-submit-screen.png");
            await precise.ViewModel.SearchAsync();
            Require(server.LastSearch.Contains("sites=2", StringComparison.Ordinal), "首次精确搜索未带入所选站点");
            Require(fixture.Actions.Plays == 0, "资源操作不应播放");
        }
        finally
        {
            view.Release();
            precise.Release();
            _root.Children.Remove(view);
            _root.Children.Remove(precise);
            ResizeInspect(1420, 980);
        }

        async Task<MoviePilotDownloadDialog> DownloadDialogAsync()
        {
            MoviePilotDownloadDialog? dialog = null;
            await UntilAsync(() => (dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<MoviePilotDownloadDialog>().FirstOrDefault()) is not null);
            await LayoutAsync(dialog!);
            return dialog!;
        }
        static void InvokeDialog(ContentDialog dialog, string name)
        {
            var button = Descendants(dialog).OfType<Button>().Single(button => button.Name == name);
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
        }
    }

    private static void RequireDownloadCounts(MoviePilotDownloadDialog dialog)
    {
        var heading = Get<TextBlock>(dialog, "TorrentHeading");
        Require(PanelVisible(heading) && heading.TextWrapping == TextWrapping.Wrap && heading.IsTextSelectionEnabled,
            "资源标题未呈现，或不能换行和选择");
        var runs = heading.Inlines.OfType<Run>().ToArray();
        foreach (var metric in new[] { dialog.ViewModel.SeedersText, dialog.ViewModel.PeersText })
        {
            var run = runs.Single(item => item.Text == metric);
            var first = run.ContentStart.GetCharacterRect(LogicalDirection.Forward);
            var last = run.ContentEnd.GetCharacterRect(LogicalDirection.Backward);
            Require(first.Height > 0 && last.Height > 0 && first.Top < last.Bottom && last.Top < first.Bottom,
                $"宽 {heading.ActualWidth} 时计数 {metric} 的箭头与数字分行或尚未排版 {first}/{last}");
        }
    }

    private sealed class ResourceOptionsServer : HttpMessageHandler
    {
        internal List<JsonElement> Downloads { get; } = [];
        internal List<JsonElement> SubtitleDownloads { get; } = [];
        internal int Searches { get; private set; }
        internal string LastSearch { get; private set; } = "";
        internal TaskCompletionSource<bool>? PendingChoices { get; set; }
        internal TaskCompletionSource<bool>? PendingDownload { get; set; }
        internal bool FailSources { get; set; }
        internal bool FailPaths { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Require(request.RequestUri!.Host == "moviepilot.invalid", "资源选项探针拒绝真实网络");
            var path = request.RequestUri.PathAndQuery;
            if (request.RequestUri.AbsolutePath.EndsWith("/stream", StringComparison.Ordinal))
                return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
            if (path.EndsWith("login/access-token", StringComparison.Ordinal)) return Json(new { access_token = "fixture" });
            if (request.Method == HttpMethod.Post && path.EndsWith("/download/subtitle", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                SubtitleDownloads.Add(body.RootElement.Clone());
                return Json(new { success = true, data = new { files = new[] { "/subtitles/episode.srt" } } });
            }
            if (request.Method == HttpMethod.Post && path.EndsWith("/download/", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Downloads.Add(body.RootElement.Clone());
                if (PendingDownload is { } held) await held.Task;
                return Json(new { success = true });
            }
            Require(request.Method == HttpMethod.Get, "未登记的资源写入请求");
            if (path.Contains("/download/", StringComparison.Ordinal) && PendingChoices is { } pending) await pending.Task;
            if (path.EndsWith("download/clients", StringComparison.Ordinal)) return Json(new[] { new { name = "下载器甲" }, new { name = "下载器乙" } });
            if (path.EndsWith("download/paths", StringComparison.Ordinal) && FailPaths)
                return new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest);
            if (path.EndsWith("download/paths", StringComparison.Ordinal)) return Json(new[] { new { save_path = "/downloads" }, new { save_path = "rclone:/media/动画" } });
            if (path.EndsWith("media/source", StringComparison.Ordinal) && FailSources)
                return new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest);
            if (path.EndsWith("media/source", StringComparison.Ordinal)) return Json(new[]
            {
                new { name = "TMDB", media_source = "themoviedb", media_types = new[] { "电影", "电视剧" } },
                new { name = "AniList", media_source = "anilist", media_types = new[] { "电影", "电视剧" } },
                new { name = "音乐", media_source = "musicbrainz", media_types = new[] { "音乐" } }
            });
            if (path.Contains("/media/search?", StringComparison.Ordinal)) return Json(new[]
            {
                new { title = "核对剧集", type = "电视剧", media_source = "anilist", media_id = "74" },
                new { title = "错来源", type = "电视剧", media_source = "themoviedb", media_id = "74" },
                new { title = "错类型", type = "电影", media_source = "anilist", media_id = "75" }
            });
            if (path.Contains("/media/73?", StringComparison.Ordinal) || path.Contains("/media/74?", StringComparison.Ordinal))
                return Json(new { title = "核对剧集", type = "电视剧", media_source = "anilist", media_id = path.Contains("/73?", StringComparison.Ordinal) ? "73" : "74" });
            if (path.Contains("/media/999?", StringComparison.Ordinal)) return Json(new { title = "错误结果", type = "电视剧", media_source = "anilist", media_id = "998" });
            if (path.Contains("/site/", StringComparison.Ordinal)) return Json(new[] { new { id = 1, name = "站点甲", is_active = true }, new { id = 2, name = "站点乙", is_active = true } });
            if (path.Contains("/search/subtitle/", StringComparison.Ordinal)) return Json(new[] { new { title = "第一集 简体中文字幕", site_name = "站点甲", language = "简中", site = 1,
                enclosure = "https://moviepilot.invalid/subtitle?signature=fixture", season_episode = "S01E01", description = "离线字幕夹具" } });
            if (path.Contains("/search/", StringComparison.Ordinal))
            {
                Searches++;
                LastSearch = path;
                return Json(new[] { Resource("测试剧集 S01E01 1080p WEB-DL-GROUP", "站点甲", 1, 1, 0),
                    Resource("测试剧集 S01E01 1080p WEB-DL-GROUP", "站点乙", 1, 1, 1),
                    Resource("测试剧集 S02E02 1080p WEB-DL-GROUP", "站点甲", 2, 2, 0),
                    Resource("测试剧集 S01E03 2160p WEB-DL-OTHER", "站点丙", 1, 3, 0.5) });
            }
            throw new InvalidOperationException("未登记的资源读取请求");
        }
        private static object Resource(string title, string site, int season, int episode, double factor) => new
        {
            torrent_info = new
            {
                title,
                site_name = site,
                size = 2147483648L,
                seeders = 12,
                peers = 5,
                description = "完整剧集 / 2026 1080p / 类型：剧情 / 简体中文字幕与原声音轨",
                downloadvolumefactor = factor,
                page_url = "https://site.invalid/" + site + "/" + episode
            },
            meta_info = new { begin_season = season, begin_episode = episode, resource_pix = "1080p" },
            media_info = new { title = "测试剧集", type = "电视剧", media_source = "themoviedb", media_id = "42" }
        };
    }
}
