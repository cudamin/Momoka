using CommunityToolkit.WinUI.Controls;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private static async Task<(MoviePilotSiteDialog Dialog, Task<ContentDialogResult> Opening)> OpenSiteDialogAsync(
        MoviePilotSitePicker picker, string context)
    {
        picker.ViewModel.RefreshConnection();
        RequireSitePickerOpenable(picker, context);
        var opening = picker.OpenAsync();
        await UntilAsync(() => picker.CurrentDialog is not null || opening.IsFaulted);
        if (opening.IsFaulted)
            throw new InvalidOperationException($"{context} 站点弹窗创建失败", opening.Exception);
        if (picker.CurrentDialog is not { } dialog)
            throw new TimeoutException($"{context} 站点弹窗未出现");
        return (dialog, opening);
    }

    private static void RequireSitePickerOpenable(MoviePilotSitePicker picker, string context)
    {
        var service = Get<MoviePilotService?>(picker.ViewModel, "_service");
        var root = picker.XamlRoot is not null;
        var current = picker.ViewModel.IsCurrentConnection;
        if (!root || !current)
            throw new InvalidOperationException($"{context} 站点入口不可打开：root={root}，current={current}，"
                + $"stamp={Get<string>(picker.ViewModel, "_connectionStamp")}，available={service?.Available}，"
                + $"editing={Get<bool>(picker.ViewModel, "_editing")}，loaded={Get<bool>(picker.ViewModel, "_loaded")}");
    }

    private static void ClickDialogPrimary(ContentDialog dialog)
    {
        var primary = (Button)DialogDismiss.TemplatePart(dialog, "PrimaryButton")!;
        ((IInvokeProvider)new ButtonAutomationPeer(primary).GetPattern(PatternInterface.Invoke)).Invoke();
    }

    // 仅指定的匿名目录超时一次，保持 MP 在线，供同一入口原地重试。
    private sealed class SiteCatalogueRetryHandler(SearchProbeServer server) : DelegatingHandler(server)
    {
        internal string? TimeoutNextPath { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is { Host: "moviepilot.invalid", AbsolutePath: var path } && path == TimeoutNextPath
                && request.Method == HttpMethod.Get)
            {
                TimeoutNextPath = null;
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.RequestTimeout));
            }
            return base.SendAsync(request, cancellationToken);
        }
    }

    // 夹具的流式接口返回 404，随后回退到普通 GET。两次请求必须各自只带同一个完整站点编号。
    private static bool MatchesSiteSearch(string[] requests, string route, string site, string? keyword = null, string? season = null)
    {
        static bool SingleValue(string path, string key, string value) => path[(path.IndexOf('?') + 1)..].Split('&')
            .Where(part => part.StartsWith(key + "=", StringComparison.Ordinal))
            .SequenceEqual([key + "=" + Uri.EscapeDataString(value)]);

        return requests.Length == 2 && requests[0].StartsWith(route + "/stream?", StringComparison.Ordinal)
            && requests[1].StartsWith(route + "?", StringComparison.Ordinal)
            && requests.All(path => SingleValue(path, "sites", site) && (keyword is not null
                ? SingleValue(path, "keyword", keyword)
                : SingleValue(path, "media_source", "themoviedb") && SingleValue(path, "mtype", season is null ? "电影" : "电视剧")
                    && (season is null ? !path.Contains("season=", StringComparison.Ordinal) : SingleValue(path, "season", season))));
    }

    private static async Task<MoviePilotSiteDialog> OpenSearchConfirmationAsync(Button submit, MoviePilotSitePicker picker)
    {
        Require(PanelVisible(submit) && submit.IsEnabled && !PanelVisible(picker), "搜索按钮不可用或仍展示独立站点入口");
        Press(submit);
        await UntilAsync(() => picker.CurrentDialog is { IsLoaded: true, IsPrimaryButtonEnabled: true } current
            && current.ViewModel.Sites.Count == 3 && DialogDismiss.TemplatePart(current, "PrimaryButton") is Button { ActualHeight: > 0 });
        var dialog = picker.CurrentDialog!;
        await LayoutAsync(dialog);
        Require(dialog.PrimaryButtonText == UiText.Translate("搜索") && !PanelVisible(Get<Grid>(dialog, "SearchNowFooter")),
            "站点确认应只显示原生搜索主按钮");
        return dialog;
    }

    /// <summary>从订阅结果卡进入精确搜索，取消、确认、换站重新搜索，再换片直搜。</summary>
    private async Task ExactResourceSitesAsync()
    {
        const string keyword = "星光旅程";
        var server = new SearchProbeServer
        {
            MediaResults = [
                new { title = keyword, type = "电影", media_source = "themoviedb", media_id = "101", tmdb_id = 101 },
                new { title = "星光旅程 · 归途", type = "电影", media_source = "themoviedb", media_id = "102", tmdb_id = 102 },
                new { title = "星光旅程 · 番外", type = "电视剧", media_source = "themoviedb", media_id = "103", tmdb_id = 103, season = 2 }
            ],
            ResourceResults = [new { torrent_info = new
            {
                title = "星光旅程 2026 1080p WEB-DL H.264", site_name = "站点乙", seeders = 12, size = 2147483648
            } }]
        };
        var catalogue = new SiteCatalogueRetryHandler(server);
        using var fixture = await CreateFixture(catalogue).SelectDefaultAsync();
        var service = await ConnectMoviePilotAsync(fixture);
        var log = Path.Combine(_options.Paths.LogDirectory, "search-exact-sites.txt");
        string[] Searches() => server.Paths.Where(path => path.Contains("/search/media/", StringComparison.Ordinal)).ToArray();
        await WithProbeFrameAsync(async frame =>
        {
            ThemeHost.Register(frame);
            frame.Background = new SolidColorBrush(ThemeHost.ToColor(ThemeHost.Current.Colors.Window));
            var page = NavigateLibrary(frame, LibraryRequest.Search(fixture.Services));
            await LayoutAtClientSizeAsync(page, 720, 600);
            var input = Get<AutoSuggestBox>(page, "SearchInput");
            Get<Segmented>(page, "SourceTabs").SelectedIndex = 1;
            await LayoutAsync(page);
            input.Text = keyword;
            Press(Descendants(input).OfType<Button>().Single(b => b.Name == "QueryButton"));
            await UntilAsync(() => page.MoviePilotPanel?.ViewModel.Results.Count == 3);
            var subscriptions = page.MoviePilotPanel!;
            var movies = Get<ItemsView>(subscriptions, "Results");
            var header = Get<Grid>(page, "HeaderGrid");
            var panel = subscriptions.ResourceOverlay;
            var vm = panel.ViewModel;
            var picker = Get<MoviePilotSitePicker>(panel, "SearchSitePicker");
            var submitExact = Get<Button>(panel, "RetrySearch");
            var initial = "";
            var summary = UiText.Translate("已选 1 个站点");
            static bool Shows(FrameworkElement root, string text) => Descendants(root).OfType<TextBlock>().Any(t =>
                t.Text == text && t.Visibility == Visibility.Visible && t.ActualWidth > 0 && t.ActualHeight > 0 && !t.IsTextTrimmed);

            async Task EnterAsync(string id)
            {
                await LayoutAsync(subscriptions);
                var result = subscriptions.ViewModel.Results.Single(row => row.Media.MediaId == id);
                var open = Descendants(movies).OfType<Button>().Single(b => b.Name == "SearchResources" && b.ActualWidth > 0
                    && ReferenceEquals(b.Tag, result) && AutomationProperties.GetName(b) == result.SearchResourcesAutomationName);
                Press(open);
                await UntilAsync(() => panel.Visibility == Visibility.Visible && header.Visibility == Visibility.Collapsed);
                await LayoutAsync(panel);
                initial = vm.EmptyNotice;
                Require(Get<TextBlock>(panel, "MediaHeading").Text == result.Media.Display && vm.ShowEmptyNotice
                    && !string.IsNullOrWhiteSpace(initial) && Shows(panel, initial) && !PanelVisible(picker)
                    && !vm.NoticeOpen && !Descendants(panel).OfType<InfoBar>().Any(bar => bar.IsOpen)
                    && vm.Browser.Rows.Count == 0, "进入另一部影片时仍有旧提示、旧卡片或缺少初始说明");
            }

            static async Task SelectSiteAsync(MoviePilotSiteDialog dialog, bool replace)
            {
                await LayoutAsync(dialog);
                ToggleButton Row(int id) => Descendants(dialog).OfType<ToggleButton>().Single(button =>
                    button.Tag is MoviePilotSearchSiteRow site && site.Id == id && button.ActualWidth > 0);
                Require(Row(2).IsChecked == replace, "取消后草稿仍保留或再次打开时丢失已确认站点");
                Toggle(Row(2));
                if (replace) Toggle(Row(1));
                await UntilAsync(() => dialog.ViewModel.Selection?.Ids.SequenceEqual([replace ? 1 : 2]) == true);
            }

            async Task ChangeSiteAsync(bool cancel, bool replace = false)
            {
                var before = server.Paths.Count;
                var searches = Searches();
                var dialog = await OpenSearchConfirmationAsync(submitExact, picker);
                Require(server.Paths.Skip(before).Contains("/api/v1/site/media/movie") && Searches().SequenceEqual(searches),
                    "确认前已发起精确搜索或没有按电影读取站点目录");
                await SelectSiteAsync(dialog, replace);
                if (cancel) Press(Get<Button>(dialog, "CloseSiteDialog"));
                else
                {
                    if (!replace) await SaveProbeScreenAsync("search-exact-sites-dialog-screen.png", PopupContaining(dialog));
                    ClickDialogPrimary(dialog);
                }
                await UntilAsync(() => picker.CurrentDialog is null);
                await LayoutAsync(panel);
            }

            async Task RecordAsync(string step)
            {
                await SaveProbeScreenAsync($"search-exact-sites-{step}-screen.png");
                await File.AppendAllTextAsync(log, $"{step} heading={vm.Heading} sites={picker.ViewModel.Summary} searches={Searches().Length} "
                    + $"rows={vm.Browser.Rows.Count} empty={(vm.ShowEmptyNotice ? vm.EmptyNotice : "-")} notice={(vm.NoticeOpen ? vm.NoticeMessage : "-")}\n");
            }

            async Task ClosePanelAsync()
            {
                Press(Get<Button>(panel, "CloseButton"));
                await UntilAsync(() => panel.Visibility == Visibility.Collapsed && header.Visibility == Visibility.Visible);
            }

            async Task RetrySeriesAsync()
            {
                // 同类型换片沿用目录，换成已存偏好的电视剧才需重新核对站点编号。
                const string cataloguePath = "/api/v1/site/media/tv";
                const string title = "星光旅程 · 番外 S02E01 1080p";
                server.ResourceResults = [new { torrent_info = new { title, site_name = "站点乙", size = 2147483648 } }];
                service.SaveSearchSitePreference(service.ConnectionStamp, "电视剧", false, [2]);
                var before = Searches();
                await EnterAsync("103");
                var retry = Get<Button>(panel, "RetrySearch");
                Require(picker.ViewModel.Summary == summary && !server.Paths.Contains(cataloguePath) && Searches().SequenceEqual(before),
                    "进入剧集精确搜索时沿用了电影目录、丢失已选站点数量或提前检索");
                catalogue.TimeoutNextPath = cataloguePath;
                Press(retry);
                await UntilAsync(() => catalogue.TimeoutNextPath is null && !vm.Busy);
                await LayoutAsync(panel);
                Require(service.Available && retry.IsEnabled && picker.ViewModel.Summary == summary && vm.ShowEmptyNotice && !vm.NoticeOpen
                    && Shows(panel, UiText.Translate("读取搜索站点失败，点击“搜索资源”重试"))
                    && service.SearchSitePreference("电视剧").SiteIds.SequenceEqual([2]) && !server.Paths.Contains(cataloguePath)
                    && Searches().SequenceEqual(before) && vm.Browser.Rows.Count == 0,
                    "剧集站点目录超时后未保留原选择和重试提示，或擅自重试、提交搜索");
                await RecordAsync("failed");
                Press(retry);
                await UntilAsync(() => vm.Browser.Rows.Count == 1 && !vm.Busy);
                await LayoutAsync(panel);
                Require(server.Paths.Count(path => path == cataloguePath) == 1 && picker.ViewModel.Summary == "站点乙"
                    && MatchesSiteSearch(Searches().Skip(before.Length).ToArray(), "/api/v1/search/media/103", "2", season: "2")
                    && vm.Browser.Rows.Single() is { Title: title, SiteName: "站点乙" } row && Shows(panel, row.DisplayTitle)
                    && !vm.ShowEmptyNotice && !vm.NoticeOpen && !picker.ViewModel.NoticeOpen
                    && service.SearchSitePreference("电影").SiteIds.SequenceEqual([1]) && service.SearchSitePreference().UseDefault,
                    "重试未仅按站点乙搜索当前剧集、残留错误提示或覆盖其他类型的选择");
                await RecordAsync("retry");
                await ClosePanelAsync();
            }

            var topMost = _window!.TopMost;
            try
            {
                _window.TopMost = true;
                Require(!fixture.Settings.MoviePilot.DirectSearchWithDefaultSites, "新配置必须默认先确认站点");
                await EnterAsync("101");
                await ChangeSiteAsync(cancel: true);
                await RecordAsync("cancel");
                Require(service.SearchSitePreference("电影").UseDefault && picker.ViewModel.UseDefault
                    && Shows(panel, initial) && Searches().Length == 0, "取消站点草稿后提交了选择或搜索");
                await ChangeSiteAsync(cancel: false);
                await UntilAsync(() => vm.Browser.Rows.Count == 1 && !vm.Busy);
                await LayoutAsync(panel);
                Require(service.SearchSitePreference("电影").SiteIds.SequenceEqual([2]) && picker.ViewModel.Summary == "站点乙",
                    "确认搜索未保存电影站点乙");
                var row = vm.Browser.Rows.Single();
                var requests = Searches();
                Require(MatchesSiteSearch(requests, "/api/v1/search/media/101", "2") && Shows(panel, row.DisplayTitle),
                    "未按确认的站点搜索第一部影片");
                await RecordAsync("result");
                await ChangeSiteAsync(cancel: true, replace: true);
                Require(vm.Browser.Rows.Single() == row && Shows(panel, row.DisplayTitle) && Searches().SequenceEqual(requests)
                    && service.SearchSitePreference("电影").SiteIds.SequenceEqual([2]), "取消换站后旧结果、已选站点或请求数改变");
                var original = server.ResourceResults;
                server.ResourceResults = [new { torrent_info = new { title = "星光旅程 2026 720p", site_name = "站点甲", size = 1024 } }];
                await ChangeSiteAsync(cancel: false, replace: true);
                await UntilAsync(() => vm.Browser.Rows.SingleOrDefault()?.SiteName == "站点甲" && !vm.Busy);
                Require(service.SearchSitePreference("电影").SiteIds.SequenceEqual([1])
                    && MatchesSiteSearch(Searches().Skip(requests.Length).ToArray(), "/api/v1/search/media/101", "1"),
                    "确认换站后没有只按站点甲重搜当前影片");
                await RecordAsync("changed");
                requests = Searches();
                fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = true;
                await ClosePanelAsync();
                await EnterAsync("102");
                await RecordAsync("reopen");
                Require(picker.ViewModel.Summary == "站点甲" && Searches().SequenceEqual(requests) && service.SearchSitePreference().UseDefault
                    && fixture.Actions.Plays == 0, "换片时丢失电影站点、污染默认站点或触发额外操作");
                const string nextTitle = "星光旅程 · 归途 2026 1080p";
                server.ResourceResults = [new { torrent_info = new { title = nextTitle, site_name = "站点甲", size = 2147483648 } }];
                Press(Get<Button>(panel, "RetrySearch"));
                await UntilAsync(() => vm.Browser.Rows.Count == 1 && !vm.Busy);
                await LayoutAsync(panel);
                Require(picker.CurrentDialog is null && MatchesSiteSearch(Searches().Skip(requests.Length).ToArray(), "/api/v1/search/media/102", "1")
                    && vm.Browser.Rows.Single() is { Title: nextTitle, SiteName: "站点甲" } next && Shows(panel, next.DisplayTitle)
                    && !vm.NoticeOpen && !vm.ShowEmptyNotice, "换片搜索未限定为站点甲，或仍显示上一部电影的结果");
                await RecordAsync("reopen-result");
                await ClosePanelAsync();
                await RetrySeriesAsync();
                server.ResourceResults = original;

                // 同一页转到关键词搜索。模拟另一窗口改站后，此入口还没加载不限媒体类型的目录。
                Get<Segmented>(page, "SourceTabs").SelectedIndex = 2;
                await UntilAsync(() => page.MoviePilotResources is { Visibility: Visibility.Visible });
                var keywords = page.MoviePilotResources!;
                var sites = Get<MoviePilotSitePicker>(page, "SearchSitePicker");
                var submit = Descendants(input).OfType<Button>().Single(b => b.Name == "QueryButton");
                string[] KeywordSearches() => server.Paths.Where(p => p.Contains("/search/title", StringComparison.Ordinal)).ToArray();
                var changedPrompt = UiText.Translate("搜索站点已更改，按回车或点击搜索图标重新搜索");
                service.SaveSearchSitePreference(service.ConnectionStamp, null, false, [2]);
                await LayoutAsync(page);
                await SaveProbeScreenAsync("search-keyword-sites-pending-screen.png");
                Require(!PanelVisible(sites) && sites.ViewModel.Summary == summary && Shows(keywords, changedPrompt),
                    "关键词搜索的站点摘要与重搜提示不一致");
                catalogue.TimeoutNextPath = "/api/v1/site/";
                Press(submit);
                await UntilAsync(() => catalogue.TimeoutNextPath is null && !keywords.ViewModel.Busy);
                await LayoutAsync(page);
                await SaveProbeScreenAsync("search-keyword-sites-failed-screen.png");
                Require(!PanelVisible(sites) && sites.ViewModel.Summary == summary && Shows(keywords, UiText.Translate("读取搜索站点失败，按回车或点击搜索图标重试"))
                    && KeywordSearches().Length == 0, "目录失败后误发搜索或丢失重试提示");
                Press(submit);
                await UntilAsync(() => keywords.ViewModel.Versions.Count == 1 && !keywords.ViewModel.Busy);
                await LayoutAsync(page);
                await SaveProbeScreenAsync("search-keyword-sites-retry-screen.png");
                Require(sites.ViewModel.Summary == "站点乙" && !keywords.ViewModel.ShowEmptyNotice
                    && MatchesSiteSearch(KeywordSearches(), "/api/v1/search/title", "2", keyword)
                    && service.SearchSitePreference("电影").SiteIds.SequenceEqual([1]), "关键词重试未按已存站点搜索或覆盖电影站点");

                // 同词再次提交，在普通 GET 挂起后才返回 503，让页面先收起来源，再复用原面板。
                var before = KeywordSearches().Length;
                var pending = Pending<HttpResponseMessage>();
                server.PendingResource = pending;
                var unavailable = Get<StackPanel>(page, "SearchUnavailableSurface");
                try
                {
                    Press(submit);
                    await UntilAsync(() => keywords.ViewModel.Busy && KeywordSearches().Length >= before + 2);
                    server.Offline = true;
                    pending.SetResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
                    await UntilAsync(() => !service.Available && keywords.Visibility == Visibility.Collapsed
                        && unavailable.Visibility == Visibility.Visible && !keywords.ViewModel.Busy);
                    await LayoutAsync(unavailable);
                    Require(Shows(unavailable, UiText.Translate("MoviePilot 尚未连接")), "断线未显示连接说明");
                }
                finally
                {
                    pending.TrySetCanceled();
                    server.PendingResource = null;
                    server.Offline = false;
                }
                Require(await service.RefreshAvailabilityAsync(), "匿名 MoviePilot 未恢复连接");
                await UntilAsync(() => keywords.Visibility == Visibility.Visible && unavailable.Visibility == Visibility.Collapsed);
                await LayoutAsync(page);
                await SaveSettledFrameAsync(frame, "search-keyword-sites-reconnected.png");
                var prompt = UiText.Translate("上次搜索没有完成，按回车或点击搜索图标重新搜索");
                Require(ReferenceEquals(page.MoviePilotResources, keywords) && input.Text == keyword
                    && Get<Segmented>(page, "SourceTabs").SelectedIndex == 2 && sites.ViewModel.Summary == "站点乙"
                    && Shows(keywords, prompt) && !keywords.ViewModel.NoticeOpen && keywords.ViewModel.Versions.Count == 0
                    && MatchesSiteSearch(KeywordSearches().Skip(before).ToArray(), "/api/v1/search/title", "2", keyword),
                    "重连后同词面板空白、丢失站点、保留旧结果或自动重搜");
                await File.AppendAllTextAsync(log, $"reconnected keyword={keyword} sites={sites.ViewModel.Summary} searches={KeywordSearches().Length} empty={prompt}\n");
                before = KeywordSearches().Length;
                Press(submit);
                await UntilAsync(() => keywords.ViewModel.Versions.Count == 1 && !keywords.ViewModel.Busy);
                await LayoutAsync(keywords);
                await SaveProbeScreenAsync("search-keyword-sites-reconnected-retry-screen.png");
                var restored = keywords.ViewModel.Versions.Single();
                Require(MatchesSiteSearch(KeywordSearches().Skip(before).ToArray(), "/api/v1/search/title", "2", keyword)
                    && input.Text == keyword && sites.ViewModel.Summary == "站点乙" && restored.SiteName == "站点乙"
                    && !keywords.ViewModel.ShowEmptyNotice && !keywords.ViewModel.NoticeOpen && Shows(keywords, restored.DisplayTitle)
                    && fixture.Actions.Plays == 0, "重连后手动重试没有按原站点恢复卡片");
                await File.AppendAllTextAsync(log, $"reconnected-retry keyword={keyword} sites={sites.ViewModel.Summary} searches={KeywordSearches().Length} "
                    + $"rows={keywords.ViewModel.Versions.Count} title={restored.DisplayTitle}\n");

                // 改词时取消站点确认，随后从其他窗口换站。两步都不应以空结果覆盖上次实际提交的缓存。
                const string typed = "另一段旅程";
                var submitted = KeywordSearches();
                fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = false;
                var editor = Descendants(input).OfType<TextBox>().Single(box => box.Name == "TextBox");
                Require(editor.Focus(FocusState.Keyboard), "关键词搜索框不能接收焦点");
                editor.Text = typed;
                await UntilAsync(() => page.ViewModel.SearchText == typed && keywords.ViewModel.Versions.Count == 0);
                Require(KeywordSearches().SequenceEqual(submitted), "键入新词时意外发起搜索");
                try
                {
                    var dialog = await OpenSearchConfirmationAsync(submit, sites);
                    await SelectSiteAsync(dialog, replace: true);
                    Require(KeywordSearches().SequenceEqual(submitted), "选站但尚未确认就已发出关键词搜索");
                    await SaveProbeScreenAsync("search-keyword-sites-confirm-screen.png", PopupContaining(dialog));
                    Press(Get<Button>(dialog, "CloseSiteDialog"));
                    await UntilAsync(() => sites.CurrentDialog is null);
                }
                finally { sites.ClosePopup(); }
                await LayoutAsync(page);
                Require(service.SearchSitePreference().SiteIds.SequenceEqual([2]) && KeywordSearches().SequenceEqual(submitted),
                    "取消关键词搜索仍保存站点或发出请求");
                service.SaveSearchSitePreference(service.ConnectionStamp, null, false, [1]);
                await LayoutAsync(page);
                await SaveProbeScreenAsync("search-keyword-sites-typed-screen.png");
                Require(input.Text == typed && sites.ViewModel.Summary == "站点甲" && Shows(keywords, changedPrompt)
                    && service.SearchSitePreference().SiteIds.SequenceEqual([1]) && keywords.ViewModel.Versions.Count == 0
                    && KeywordSearches().SequenceEqual(submitted), "外部换站后未保留新关键词，或擅自发出请求");
                await File.AppendAllTextAsync(log, $"typed keyword={input.Text} sites={sites.ViewModel.Summary} searches={KeywordSearches().Length} rows={keywords.ViewModel.Versions.Count}\n");

                page.Release();
                var returned = NavigateLibrary(frame, LibraryRequest.Search(fixture.Services, keyword) with { SearchSource = 2 });
                await LayoutAsync(returned);
                var originalInput = Get<AutoSuggestBox>(returned, "SearchInput");
                var originalSites = Get<MoviePilotSitePicker>(returned, "SearchSitePicker");
                var originalResults = returned.MoviePilotResources ?? throw new InvalidOperationException("返回原关键词没有打开资源面板");
                await SaveProbeScreenAsync("search-keyword-sites-restored-screen.png");
                Require(originalInput.Text == keyword && !PanelVisible(originalSites) && originalSites.ViewModel.Summary == summary && originalResults.Visibility == Visibility.Visible
                    && originalResults.ViewModel.Versions.SingleOrDefault() is { SiteName: "站点乙" } cached && cached.Title == restored.Title
                    && Shows(originalResults, restored.DisplayTitle) && Descendants(originalResults).OfType<InfoBar>().Any(bar => bar.IsOpen
                        && bar.ActualHeight > 0 && bar.Title == UiText.Translate("搜索站点已更改") && !string.IsNullOrWhiteSpace(bar.Message))
                    && KeywordSearches().SequenceEqual(submitted), "返回原词没有同时恢复旧站点卡片和换站提示，或自动提交了搜索");
                await File.AppendAllTextAsync(log, $"restored keyword={originalInput.Text} sites={originalSites.ViewModel.Summary} searches={KeywordSearches().Length} "
                    + $"rows={originalResults.ViewModel.Versions.Count} title={originalResults.ViewModel.Versions.Single().DisplayTitle}\n");

                // 模拟另一窗口保存了其后停用的站点 4。此页首次读目录，不能回退到默认站点。
                service.SaveSearchSitePreference(service.ConnectionStamp, null, false, [4]);
                var reads = server.Paths.Count(path => path == "/api/v1/site/");
                var resubmit = Descendants(originalInput).OfType<Button>().Single(b => b.Name == "QueryButton");
                fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = true;
                Press(resubmit);
                await UntilAsync(() => server.Paths.Count(path => path == "/api/v1/site/") > reads && !originalResults.ViewModel.Busy);
                await LayoutAsync(returned);
                await SaveProbeScreenAsync("search-keyword-sites-unavailable-screen.png");
                Require(originalSites.ViewModel.Summary == UiText.Translate("未选择站点") && originalResults.ViewModel.ShowEmptyNotice
                    && Shows(originalResults, UiText.Translate("所选站点暂不可用，请重新选择或使用 MoviePilot 默认站点"))
                    && !originalResults.ViewModel.NoticeOpen && originalResults.ViewModel.Versions.Count == 0
                    && service.SearchSitePreference().SiteIds.SequenceEqual([4]) && KeywordSearches().SequenceEqual(submitted)
                    && fixture.Actions.Plays == 0, "所选站点停用后未说明原因，仍保留旧卡片或误发了默认搜索");
                await File.AppendAllTextAsync(log, $"unavailable keyword={originalInput.Text} sites={originalSites.ViewModel.Summary} searches={KeywordSearches().Length} "
                    + $"rows={originalResults.ViewModel.Versions.Count} empty={originalResults.ViewModel.EmptyNotice}\n");

                // 恢复已启用的选择。手动提交时只认弹窗确认的站点，不能重复提交或沿用先前停用的范围。
                fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = false;
                service.SaveSearchSitePreference(service.ConnectionStamp, null, false, [2]);
                var confirmation = await OpenSearchConfirmationAsync(resubmit, originalSites);
                await SelectSiteAsync(confirmation, replace: true);
                Require(KeywordSearches().SequenceEqual(submitted), "确认前提交了关键词搜索");
                ClickDialogPrimary(confirmation);
                await UntilAsync(() => originalSites.CurrentDialog is null && originalResults.ViewModel.Versions.Count == 1
                    && !originalResults.ViewModel.Busy);
                Require(MatchesSiteSearch(KeywordSearches().Skip(submitted.Length).ToArray(), "/api/v1/search/title", "1", keyword)
                    && service.SearchSitePreference().SiteIds.SequenceEqual([1]), "确认关键词搜索没有只按站点甲请求一次");

                // 字幕来源先确认站点，再按关键词找片。没有点选影片时不能请求字幕或下载。
                Get<Segmented>(returned, "SourceTabs").SelectedIndex = 3;
                await UntilAsync(() => returned.MoviePilotSubtitles is { Visibility: Visibility.Visible });
                var mediaBefore = server.Paths.Count;
                var subtitleSites = await OpenSearchConfirmationAsync(resubmit, originalSites);
                Require(subtitleSites.ViewModel.Selection?.Ids.SequenceEqual([1]) == true
                    && NewMediaSearches(server.Paths, mediaBefore).Count == 0, "确认前已搜字幕影片或没有继承资源搜索的站点");
                await SaveProbeScreenAsync("search-subtitle-sites-dialog-screen.png", PopupContaining(subtitleSites));
                ClickDialogPrimary(subtitleSites);
                await UntilAsync(() => originalSites.CurrentDialog is null && returned.MoviePilotSubtitles?.ViewModel.MediaResults.Count == 3);
                Require(NewMediaSearches(server.Paths, mediaBefore).Count == 1 && !server.Paths.Skip(mediaBefore)
                    .Any(path => path.Contains("/search/subtitle/", StringComparison.Ordinal)), "未选择影片时重复查询或提交了字幕搜索");
            }
            finally
            {
                picker.ClosePopup();
                _window.TopMost = topMost;
            }
        }, restoreWindow: true);
    }

    private async Task MoviePilotSearchSitesAsync()
    {
        var server = new SearchProbeServer();
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        var service = await ConnectMoviePilotAsync(fixture);
        var view = new MoviePilotVersionsView();
        var precise = new MoviePilotResourcePanel();
        _root.Children.Add(view);
        try
        {
            view.Attach(service, fixture.Launcher);
            await LayoutAsync(view);
            var input = Get<AutoSuggestBox>(view, "SearchInput");
            input.Text = "测试资源";
            var submit = Descendants(input).OfType<Button>().Single(button => button.Name == "QueryButton");
            var picker = Get<MoviePilotSitePicker>(view, "SearchSitePicker");
            string[] Searches() => server.Paths.Where(path => path.Contains("/search/title", StringComparison.Ordinal)).ToArray();
            var initial = await OpenSearchConfirmationAsync(submit, picker);
            Require(initial.ViewModel.UseDefault && initial.ViewModel.Selection is null && initial.ViewModel.SelectedCount == 0
                && Searches().Length == 0, "普通关键词窗口未等确认或没有沿用默认站点选择");
            server.ResourceResults = [new { torrent_info = new { title = "站点切换前的资源", site_name = "站点甲", size = 2147483648 } }];
            ClickDialogPrimary(initial);
            await UntilAsync(() => picker.CurrentDialog is null && view.ViewModel.Versions.Count == 1 && !view.ViewModel.Busy);
            var prior = Searches();
            Require(prior.Length == 2 && prior.All(path => !path.Contains("sites=", StringComparison.Ordinal)), "默认站点不应发送具体编号");
            var dialog = await OpenSearchConfirmationAsync(submit, picker);
            var draft = dialog.ViewModel;
            Require(view.ViewModel.Versions.Count == 1, "打开站点弹窗清空了已有结果");
            var rows = Descendants(dialog).OfType<ToggleButton>().Where(box => box.Tag is MoviePilotSearchSiteRow).ToArray();
            Require(rows.Length == 3, "站点网格未加载或包含已停用站点");
            // ItemsRepeater 复用元素后，视觉树顺序不保证等同于目录顺序。
            var first = rows.Single(button => button.Tag is MoviePilotSearchSiteRow { Id: 1 });
            var second = rows.Single(button => button.Tag is MoviePilotSearchSiteRow { Id: 2 });
            Toggle(first);
            Toggle(first);
            Require(view.ViewModel.Versions.Count == 1, "取消站点勾选清空了已有结果");
            Toggle(first);
            Toggle(second);
            await UntilAsync(() => draft.Selection?.Ids.SequenceEqual([1, 2]) == true);
            Require(dialog.IsPrimaryButtonEnabled && Searches().SequenceEqual(prior), "选好站点后确认按钮仍不可用或提前发出请求");
            await SaveProbeScreenAsync("search-sites-picker-screen.png", PopupContaining(dialog));
            await SaveReturnFrameAsync((FrameworkElement)dialog.Content, "search-sites-picker.png");
            ClickDialogPrimary(dialog);
            await UntilAsync(() => picker.CurrentDialog is null && Searches().Length > prior.Length && !view.ViewModel.Busy);
            var submitted = Searches().Skip(prior.Length).ToArray();
            Require(picker.ViewModel.Summary == UiText.Format("已选 {0} 个站点", 2), "确认后没有显示两个已选站点");
            Require(MatchesSiteSearch(submitted, "/api/v1/search/title", "1,2", "测试资源"),
                $"确认版本搜索没有只按两个勾选站点重新查询一次，匿名夹具请求为 {string.Join(" / ", submitted)}");
            view.ViewModel.SearchSites.ClearSelectionCommand.Execute(null);
            var count = server.Paths.Count;
            await view.SearchAsync("测试资源");
            Require(server.Paths.Count == count && view.ViewModel.ShowEmptyNotice, "清空站点后误发默认搜索");
            view.ViewModel.SearchSites.SelectAllCommand.Execute(null);
            await view.SearchAsync("测试资源");
            Require(Uri.UnescapeDataString(server.Paths.Last()).Contains("sites=1,2,3", StringComparison.Ordinal), "全选不应退回默认站点");
            var delayed = Pending<HttpResponseMessage>();
            server.PendingResource = delayed;
            var loading = view.SearchAsync("迟到资源");
            view.ViewModel.SearchSites.UseDefault = true;
            delayed.TrySetResult(Json(new[] { new { torrent_info = new { title = "旧结果" } } }));
            await loading;
            Require(view.ViewModel.Versions.Count == 0 && !view.ViewModel.Busy, "更改站点后旧结果复活");
            server.PendingResource = null;
            view.Release();
            _root.Children.Remove(view);
            _root.Children.Add(precise);
            precise.Open(service, new MoviePilotMedia { Title = "测试电影", Type = "电影", MediaSource = "themoviedb", MediaId = "42" }, fixture.Launcher);
            await LayoutAsync(precise);
            await precise.ViewModel.SearchSites.EnsureLoadedAsync();
            // 分类搜索会继承设置页那份默认站点（见 MoviePilotService.SearchSitePreference）：先清空继承来的勾，
            // 再只选一个，这条才量得到「精确资源仍按媒体类型读目录、按所选站点发请求」。
            precise.ViewModel.SearchSites.ClearSelectionCommand.Execute(null);
            precise.ViewModel.SearchSites.Sites.Single(site => site.Id == 2).Selected = true;
            await precise.ViewModel.SearchAsync();
            Require(server.Paths.Any(path => path.EndsWith("site/media/movie", StringComparison.Ordinal))
                && server.Paths.Last().Contains("search/media/42?", StringComparison.Ordinal)
                && server.Paths.Last().Contains("sites=2", StringComparison.Ordinal), "精确资源搜索没有使用按媒体类型读取的站点");
            await SaveReturnFrameAsync(precise, "search-sites-precise.png");
            precise.Release();
            Require(fixture.Actions.Plays == 0, "站点选择不应启动播放");
        }
        finally
        {
            view.Release();
            precise.Release();
            _root.Children.Remove(view);
            _root.Children.Remove(precise);
            // 弹层关闭后移除其拥有者会丢失前台；把焦点交回探针窗口，供后续真实截图验证。
            _window?.Activate();
        }
    }

    /// <summary>
    /// 订阅详情「按标题搜索」→ 搜索页：站点表留在详情页，确认后保存本机选择并把身份交给外壳；搜索页
    /// 按来源 2 自动检索，并与字幕共用刚确认的站点（用户报 2026-11-23「点了搜索跳到搜索页也没触发搜索」）。
    /// </summary>
    private async Task MoviePilotSearchJumpAsync()
    {
        var server = new SubscriptionProbeServer();
        server.Poster = await FixtureImageAsync();
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        var service = await ConnectMoviePilotAsync(fixture);
        var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries);
        fixture.Transport.Reply = (request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath.Contains("/Episodes", StringComparison.Ordinal)
                ? Json(new { Items = Array.Empty<EmbyItem>() })
                : Json(new { Items = new[] { new EmbyItem { Id = "linked-show", Type = EmbyItemType.Series } } }));
        var searches = new List<MoviePilotDetailSearch>();
        var page = new MoviePilotSubscriptionPage();
        var frame = new Frame();
        Exception? navigationFailure = null;
        frame.NavigationFailed += (_, args) => navigationFailure = args.Exception;
        _root.Children.Add(page);
        var picker = Get<MoviePilotSitePicker>(page, "SearchSitePicker");
        // 一屏到底的读数：超时时说出搜索页此刻的来源、待办请求、面板与站点状态，不靠再猜一轮。
        string State()
        {
            var live = frame.Content as LibraryPage;
            var resources = live is null ? null : Get<MoviePilotVersionsView?>(live, "_moviePilotResources");
            var subtitles = live is null ? null : Get<MoviePilotSubtitlePanel?>(live, "_moviePilotSubtitles");
            return "searchText=" + (live?.ViewModel.SearchText ?? "-")
                + "，source=" + (live is null ? "-" : Get<Segmented>(live, "SourceTabs").SelectedIndex.ToString())
                + "，pending=" + (live is null ? "-" : Get<object?>(live, "_pendingMoviePilotResourceSearch") + "/" + Get<object?>(live, "_pendingMoviePilotDetailSearch"))
                + "，资源面板=" + (resources is null ? "未建" : resources.ViewModel.Versions.Count + " 条/" + resources.ViewModel.EmptyNotice)
                + "，提示=" + (resources is null ? "-" : resources.ViewModel.NoticeTitle + "/" + resources.ViewModel.NoticeMessage)
                + "，站点=" + (resources is null ? "-" : resources.ViewModel.SearchSites.UseDefault
                    + "/" + resources.ViewModel.SearchSites.Sites.Count + "/" + resources.ViewModel.SearchSites.SelectedCount)
                + "，字幕面板=" + (subtitles is null ? "未建" : subtitles.ViewModel.Subtitles.Count + " 条")
                + "，请求=" + server.KeywordSearches.Count + "/" + server.SubtitleSearches.Count;
        }
        async Task ReadyAsync(Func<bool> ready, string context)
        {
            try { await UntilAsync(ready); }
            catch (TimeoutException) { throw new TimeoutException($"{context}未就绪（{State()}）"); }
        }
        // 排版等待带上下文：门外的 LayoutAsync 只报「未等到预期状态」，分不清是哪一页、也看不到实际尺寸。
        async Task LayoutProbeAsync(FrameworkElement element, string context)
        {
            try
            {
                // 跳页带过场，门里那 2 秒在满载的机器上会偏紧；这里放宽到 8 秒，只在这一条用例里用。
                await UntilAsync(() =>
                {
                    element.UpdateLayout();
                    return element.XamlRoot is not null && element.ActualWidth > 0 && element.ActualHeight > 0;
                }, attempts: 320);
                await Task.Delay(150);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException($"{context}未完成排版：{element.GetType().Name} {element.ActualWidth:0}×{element.ActualHeight:0}，"
                    + $"root={(element.XamlRoot is not null)}，frame={(frame.Content as FrameworkElement)?.GetType().Name ?? "null"}，"
                    + $"导航失败={(navigationFailure is null ? "无" : navigationFailure.GetType().Name + "：" + navigationFailure.Message)}");
            }
        }
        try
        {
            page.Attach(new(service, subscription,
                Settings: fixture.SettingsService,
                OpenDetailSearch: search => searches.Add(search)));
            await ReadyAsync(() => page.MediaViewModel.CanInteract, "订阅详情页");
            await LayoutProbeAsync(page, "订阅详情页");

            // 详情页点「按标题搜索」：初始沿用本机默认模式，勾一个站点后确认保存，并把身份交给外壳。
            var catalogueReads = server.SiteCatalogueReads.Count;
            var opening = (Task)Call(page, "SearchResourcesAsync", null, null, "title")!;
            await ReadyAsync(() => picker.CurrentDialog is not null, "资源站点表未弹出");
            var dialog = picker.CurrentDialog!;
            await ReadyAsync(() => server.SiteCatalogueReads.Count > catalogueReads && dialog.ViewModel.Sites.Count > 0,
                "资源站点目录未重新加载");
            Require(server.SiteCatalogueReads.Skip(catalogueReads).All(path => path == "/api/v1/site/"),
                "详情选站没有使用不限类型目录");
            Require(dialog.ViewModel.Sites.Count == 2, "站点目录没有返回两个启用站点");
            await LayoutProbeAsync((FrameworkElement)dialog.Content, "资源站点表正文");
            // 目录与 ItemsRepeater 实际生成当前草稿的行分别等待。
            await ReadyAsync(() => dialog.SiteGrid.TryGetElement(0) is ToggleButton first
                && ReferenceEquals(first.Tag, dialog.ViewModel.Sites[0]) && first.IsLoaded && first.ActualWidth > 0
                && dialog.SiteGrid.TryGetElement(1) is ToggleButton second
                && ReferenceEquals(second.Tag, dialog.ViewModel.Sites[1]) && second.IsLoaded && second.ActualWidth > 0,
                "资源站点行未完成排版");
            Require(dialog.ViewModel.UseDefault && dialog.ViewModel.Selection is null && dialog.ViewModel.SelectedCount == 0
                && Get<CheckBox>(dialog, "UseDefaultSites").IsChecked == true,
                "详情选站没有恢复本机默认站点模式");
            Require(!Descendants(dialog).OfType<Button>().Any(button => button.Name == "ReloadSites"),
                "站点表仍显示刷新按钮");
            var rows = Descendants(dialog).OfType<ToggleButton>().Where(box => box.Tag is MoviePilotSearchSiteRow).ToArray();
            Require(rows.Length == 2, "站点表没有列出两个启用站点：" + rows.Length);
            Toggle(rows.Single(button => button.Tag is MoviePilotSearchSiteRow { Id: 2 }));
            await ReadyAsync(() => dialog.ViewModel.Selection?.Ids.SequenceEqual([2]) == true, "站点 2 未勾上");
            await ReadyAsync(() => dialog.IsPrimaryButtonEnabled, "资源站点表确认键未亮");
            ClickDialogPrimary(dialog);
            await opening.WaitAsync(TimeSpan.FromSeconds(15));
            Require(searches.Count == 1 && searches[0].Media.Title == "漫长的旅途" && searches[0].Options.Area == "title",
                "详情页没有把精确检索交给外壳");
            Require(searches[0].Sites?.Ids.SequenceEqual([2]) == true && !service.SearchSitePreference().UseDefault
                && service.SearchSitePreference().SiteIds.SequenceEqual([2]),
                "详情页没有保存并传递不限类型站点选择");

            // 从「搜索资源」实际展开菜单，再选「搜索字幕」，沿用刚才确认的站点。
            var media = page.MediaViewModel.Detail!.Media;
            catalogueReads = server.SiteCatalogueReads.Count;
            var searchButton = Get<Button>(page, "SearchSubscription");
            var menu = searchButton.Flyout as MenuFlyout ?? throw new InvalidOperationException("搜索资源没有菜单");
            var subtitleItem = menu.Items.OfType<MenuFlyoutItem>().SingleOrDefault(row => row.Name == "SearchMediaSubtitles")
                ?? throw new InvalidOperationException("搜索资源菜单缺少搜索字幕");
            var window = _window ?? throw new InvalidOperationException("探针窗口尚未创建");
            var topMost = window.TopMost;
            try
            {
                // 开菜单前置顶，避免取屏时改变窗口层级盖住菜单。
                window.TopMost = true;
                searchButton.StartBringIntoView();
                await LayoutProbeAsync(searchButton, "搜索资源按钮");
                Require(searchButton.IsLoaded && searchButton.IsEnabled && searchButton.Visibility == Visibility.Visible, "搜索资源按钮不可用");
                InvokeSubscriptionButton(searchButton);
                await ReadyAsync(() => menu.IsOpen && subtitleItem is { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 },
                    "搜索资源菜单中的字幕入口");
                RequirePosterMenu(NativePanelContrast, inFrame: true, expectDetail: true);
                await SaveProbeScreenAsync("mp-subscription-search-menu-screen.png", PopupContaining(subtitleItem));
                Require(menu.IsOpen && subtitleItem.IsEnabled && subtitleItem.Visibility == Visibility.Visible, "搜索字幕菜单项不可用");
                new MenuFlyoutItemAutomationPeer(subtitleItem).Invoke();
                await ReadyAsync(() => picker.CurrentDialog is not null, "字幕站点表未弹出");
            }
            finally
            {
                if (menu.IsOpen) menu.Hide();
                window.TopMost = topMost;
            }
            var subtitleDialog = picker.CurrentDialog!;
            await ReadyAsync(() => server.SiteCatalogueReads.Count > catalogueReads && subtitleDialog.ViewModel.Sites.Count > 0,
                "字幕站点目录未重新加载");
            Require(server.SiteCatalogueReads.Skip(catalogueReads).All(path => path == "/api/v1/site/"),
                "字幕选站没有使用不限类型目录");
            await LayoutProbeAsync((FrameworkElement)subtitleDialog.Content, "字幕站点表正文");
            Require(!subtitleDialog.ViewModel.UseDefault && subtitleDialog.ViewModel.SelectedCount == 1
                && subtitleDialog.ViewModel.Selection?.Ids.SequenceEqual([2]) == true,
                "字幕选站没有继承刚保存的站点 2");
            await ReadyAsync(() => DialogDismiss.TemplatePart(subtitleDialog, "PrimaryButton") is Button
            { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 }, "字幕确认按钮未完成排版");
            await ReadyAsync(() => subtitleDialog.IsPrimaryButtonEnabled, "字幕站点表确认键未亮");
            ClickDialogPrimary(subtitleDialog);
            await ReadyAsync(() => searches.Count >= 2, "字幕选站确认后的搜索跳转");
            Require(searches.Count == 2 && searches[1].Options.Subtitles && searches[1].Media.MediaId == media.MediaId
                && searches[1].Media.MediaSource == media.MediaSource && searches[1].Media.Season == (media.Season ?? subscription.Media.Season)
                && searches[1].Sites?.Ids.SequenceEqual([2]) == true, "字幕没有带上影片身份与共用的本机站点选择");

            // 搜索页收到来源 2 与「立刻搜」：按完整影片身份重新检索，并带上刚选的站点。
            // 详情页这一半已经走完，先让出根面板：两页叠在一起量排版会把「谁没铺开」混成同一件事。
            _root.Children.Remove(page);
            _root.Children.Add(frame);
            var request = LibraryRequest.Search(fixture.Services, media.Title) with
            { SearchSource = 2, MoviePilotDetailSearch = searches[0] };
            frame.Navigate(typeof(LibraryPage), request);
            var library = (LibraryPage)frame.Content;
            await LayoutProbeAsync(library, "搜索页（资源来源）");
            await ReadyAsync(() => server.MediaSearches.Count > 0, "媒体资源请求未发出");
            var search = Uri.UnescapeDataString(server.MediaSearches[0]);
            Require(search.Contains("area=title", StringComparison.Ordinal) && search.Contains("media_source=themoviedb", StringComparison.Ordinal),
                "跳来后没有按影片身份和标题方式检索");
            Require(search.Contains("sites=2", StringComparison.Ordinal), "搜索页没有用详情页刚选的站点：" + search);
            var resources = Get<MoviePilotVersionsView>(library, "_moviePilotResources");
            await ReadyAsync(() => resources.ViewModel.Versions.Count > 0, "资源结果未铺出");
            Require(resources.Visibility == Visibility.Visible, "搜索页没有切到 MoviePilot 资源来源");

            // 来源 3：带影片身份跳来就直接读字幕，同样用刚选的站点（面板上一轮已经建过也要读）。
            frame.Navigate(typeof(LibraryPage), LibraryRequest.Search(fixture.Services, media.Title) with
            { SearchSource = 3, MoviePilotDetailSearch = searches[1] });
            library = (LibraryPage)frame.Content;
            await LayoutProbeAsync(library, "搜索页（字幕来源）");
            await ReadyAsync(() => server.SubtitleSearches.Count > 0, "字幕请求未发出");
            var subtitleSearch = Uri.UnescapeDataString(server.SubtitleSearches[0]);
            var subtitleParameters = subtitleSearch.Split(['?', '&']);
            Require(subtitleParameters[0].EndsWith($"/search/subtitle/media/{media.MediaId}", StringComparison.Ordinal)
                && subtitleParameters.Contains($"media_source={media.MediaSource}")
                && subtitleParameters.Contains($"season={searches[1].Media.Season}"),
                "字幕请求没有带上详情页影片身份与季号：" + subtitleSearch);
            Require(subtitleParameters.Contains("sites=2"), "字幕搜索没有带上详情页刚选的站点：" + subtitleSearch);
            var subtitles = Get<MoviePilotSubtitlePanel>(library, "_moviePilotSubtitles");
            await ReadyAsync(() => subtitles.ViewModel.Subtitles.Count > 0, "字幕结果未铺出");
            Require(subtitles.Visibility == Visibility.Visible, "搜索页没有切到 MoviePilot 字幕来源");
            var results = Get<ListView>(subtitles, "SubtitleResults");
            await ReadyAsync(() => results.ContainerFromIndex(0) is ListViewItem { IsLoaded: true, ActualHeight: > 0 }, "首条字幕结果");
            await SaveProbeScreenAsync("mp-subscription-subtitle-results-screen.png");
        }
        finally
        {
            _root.Children.Remove(frame);
            if (frame.Content is IShellContent content) content.Release();
            _root.Children.Remove(page);
            page.Release();
            // 弹层关闭后移除其拥有者会丢失前台；把焦点交回探针窗口，供后续用例的真实输入与弹层打开。
            _window?.Activate();
        }
    }
}
