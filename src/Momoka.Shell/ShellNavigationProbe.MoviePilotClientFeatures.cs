using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Updates;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotTwoFactorAsync()
    {
        var transport = new ClientFeaturesServer { NeedsCode = true };
        using var fixture = await CreateFixture(transport).SelectDefaultAsync();
        fixture.Settings.MoviePilot.Enabled = true;
        fixture.Settings.MoviePilot.Url = "https://mfa.invalid:3001";
        fixture.Settings.MoviePilot.Username = "fixture";
        fixture.Settings.MoviePilot.ProtectedPassword = "fixture-password";
        var service = fixture.Services.GetRequiredService<MoviePilotService>();
        var paths = fixture.Services.GetRequiredService<AppPaths>();
        var fonts = new FontLibrary();
        Field(fonts, "_scan", Task.FromResult(FontCatalogue.Empty));
        var page = new SettingsPage();
        using var updates = new UpdateClient(new RejectNetwork());
        page.ViewModel.Attach(fixture.SettingsService, new ShaderStaging(fixture.Settings), fonts, paths,
            fixture.Launcher, fixture.Startup, new AudioDeviceCatalogue(() => null), () => Task.CompletedTask,
            _ => Task.CompletedTask, () => Task.CompletedTask, service, new MoviePilotCredentials(PassthroughSecretProtector.Instance),
            updates, fixture.Capabilities, fixture.Images);
        await page.ViewModel.ReloadAsync();
        _root.Children.Add(page);
        try
        {
            BeginSettingsFixtureVisit(page);
            page.WatchMoviePilot(service);
            page.SelectedCategory = "MoviePilot";
            await LayoutAtWindowSizeAsync(page, 1050, 850);
            var row = Get<SettingMoviePilotRow>(page.ViewModel, "_moviePilotRow");
            void Submit()
            {
                var button = Descendants(page).OfType<Button>().Single(item => item.Name == "MoviePilotTestConnection");
                ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            }
            Submit();
            await UntilAsync(() => !row.Testing && row.TwoFactorRequired);
            Require(transport.Logins == 1 && !service.Available, "首次挑战不应自动重试或激活连接");
            await LayoutAsync(page);
            var code = Descendants(page).OfType<PasswordBox>().Single(item => item.Name == "MoviePilotOneTimeCode");
            foreach (var width in new[] { 1050, 760 })
            {
                await LayoutAtWindowSizeAsync(page, width, 850);
                await SaveProbeScreenAsync($"mp-two-factor-{width}.png");
            }
            code.Password = "012345";
            page.SelectedCategory = "主页";
            Require(code.Password.Length == 0, "切换设置分类须清空未提交的验证码");
            page.SelectedCategory = "MoviePilot";
            await LayoutAsync(page);
            code = Descendants(page).OfType<PasswordBox>().Single(item => item.Name == "MoviePilotOneTimeCode");
            code.Password = "999999";
            Submit();
            await UntilAsync(() => !row.Testing && transport.Logins == 2);
            Require(!row.ResultOk && code.Password.Length == 0 && row.TwoFactorRequired, "错误验证码应清空并保留重试入口");
            code.Password = "012345";
            Submit();
            await UntilAsync(() => !row.Testing && row.ResultOk);
            Require(service.Available && code.Password.Length == 0 && !row.TwoFactorRequired, "验证成功应连接并清空验证码");
            var logins = transport.Logins;
            await service.MediaSourcesAsync(default);
            Require(transport.Logins == logins, "验证后的操作不应重新请求验证码");
            code.Password = "012345";
            row.Host = "changed.invalid";
            Require(code.Password.Length == 0 && !row.TwoFactorRequired && !service.Available, "修改地址须清除验证码与旧连接");
            row.TwoFactorRequired = true;
            code.Password = "012345";
            page.ReleaseHosted();
            Require(code.Password.Length == 0 && !row.Testing, "离开设置须清空验证码并取消请求");
        }
        finally { page.ReleaseHosted(); page.ViewModel.Dispose(); _root.Children.Remove(page); }
    }

    private async Task MoviePilotSubtitleMenuAsync()
    {
        var transport = new ClientFeaturesServer();
        using var fixture = await CreateFixture(transport).SelectDefaultAsync();
        fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = true;
        await ConnectMoviePilotAsync(fixture);
        var shell = new ShellPage();
        var services = new MoviePilotSubtitleProbeServices(fixture.Services, shell);
        shell.Attach(services);
        var movie = new EmbyItem
        {
            Id = "subtitle-movie",
            Name = "字幕示例",
            Type = EmbyItemType.Movie,
            ProviderIds = new() { ["Tmdb"] = "123" }
        };
        var earlier = new EmbyItem
        {
            Id = "subtitle-earlier",
            Name = "较早点击",
            Type = EmbyItemType.Movie,
            ProviderIds = new() { ["Tmdb"] = "124" }
        };
        var later = new EmbyItem
        {
            Id = "subtitle-later",
            Name = "最新点击",
            Type = EmbyItemType.Movie,
            ProviderIds = new() { ["Tmdb"] = "125" }
        };
        var parent = new EmbyItem { Id = "subtitle-series", Name = "同名作品", Type = EmbyItemType.Series };
        var episode = new EmbyItem
        {
            Id = "subtitle-episode",
            Name = "特别篇",
            Type = EmbyItemType.Episode,
            SeriesId = parent.Id,
            SeriesName = parent.Name,
            ParentIndexNumber = 0,
            IndexNumber = 2,
            ProviderIds = new() { ["Tmdb"] = "999" }
        };
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var item = new[] { movie, earlier, later, parent, episode }.FirstOrDefault(value => path.EndsWith("/" + value.Id, StringComparison.Ordinal));
            return Task.FromResult(item is not null ? Json(item) : FakeTransport.Standard(request));
        };
        var anchor = new Button
        {
            Content = "更多",
            Margin = new Thickness(100, 100, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        _root.Children.Add(shell);
        _root.Children.Add(anchor);
        MenuFlyout? menu = null;
        try
        {
            await LayoutAtWindowSizeAsync(shell, 1050, 850);
            await (Task)Call(shell, "EnterShellAsync")!;
            var card = new CardItem(movie, fixture.Images, 170);
            var page = await InvokeDetailSubtitleMenuAsync(movie);
            await UntilAsync(() => shell.SearchDialog is { IsOpen: true, Subtitles: { } subtitles }
                && subtitles.ViewModel.Subtitles.Count == 1);
            Require(transport.SubtitleReads == 1 && transport.SubtitlePath.Contains("/123?", StringComparison.Ordinal), "更多菜单未按作品身份搜索字幕");
            Require(ReferenceEquals(shell.Pages.Content, page) && transport.Downloads == 0,
                "搜索字幕改变了底层详情页或提交了下载");
            menu?.Hide();
            _root.Children.Remove(anchor);
            await LayoutAsync(shell.SearchDialog!);
            await SaveProbeScreenAsync("mp-subtitle-menu-search.png");
            var subtitleDialog = shell.SearchDialog!;
            var subtitleInput = Get<AutoSuggestBox>(subtitleDialog, "SubtitleSearchInput");
            var subtitlePicker = Get<MoviePilotSitePicker>(subtitleDialog, "SubtitleSitePicker");
            var subtitleQuery = Descendants(subtitleInput).OfType<Button>().Single(button => button.Name == "QueryButton");
            Require(subtitlePicker.Visibility == Visibility.Collapsed && subtitlePicker.CurrentDialog is null,
                "直接搜索字幕时仍出现站点入口或弹窗");
            var subtitleInputBox = Box(subtitleInput);
            var subtitleQueryBox = Box(subtitleQuery);
            Require(subtitleQueryBox.Width == 64 && subtitleQuery.IsTabStop && subtitleQueryBox.Right <= subtitleInputBox.Right + 0.5
                && subtitleQueryBox.Bottom <= subtitleInputBox.Bottom + 0.5,
                $"字幕搜索按钮尺寸或位置不对：query={subtitleQueryBox}, input={subtitleInputBox}");
            var subtitleClear = Descendants(subtitleInput).OfType<Button>().SingleOrDefault(button => button.Name == "DeleteButton")
                ?? throw new InvalidOperationException("字幕搜索框没有原生清空按钮");
            subtitleInput.Text = "第二部";
            await LayoutAsync(subtitleDialog);
            Require(subtitleClear.Visibility == Visibility.Visible, "字幕搜索框有字时清空按钮没有出现");
            ((IInvokeProvider)new ButtonAutomationPeer(subtitleClear).GetPattern(PatternInterface.Invoke)).Invoke();
            await LayoutAsync(subtitleDialog);
            Require(string.IsNullOrEmpty(subtitleInput.Text) && subtitleDialog.IsOpen
                && subtitlePicker.CurrentDialog is null && subtitlePicker.Visibility == Visibility.Collapsed,
                "清空字幕搜索框改变了弹层或选站状态");
            _root.Children.Add(anchor);

            await CloseSubtitleDialogAsync();
            Require(ReferenceEquals(shell.Pages.Content, page), "关闭字幕弹窗后底层页面改变");
            fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = false;
            await InvokeDetailSubtitleMenuAsync(movie, navigate: false);
            await RetrySubtitleSearchAsync(1);
            fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = true;
            await UntilAsync(() => shell.SearchDialog is { IsOpen: true, Subtitles: { } subtitles }
                && subtitles.ViewModel.Subtitles.SingleOrDefault()?.Title == "字幕示例.zh.srt");
            Require(transport.SubtitleReads == 2 && transport.Downloads == 0 && ReferenceEquals(shell.Pages.Content, page),
                "关闭后重开没有重新查询本作品，或改变了底页或下载状态");
            await CloseSubtitleDialogAsync();

            await InvokeSubtitleMenuAsync(new CardItem(earlier, fixture.Images, 170));
            var earlierToken = await transport.EarlierDetailEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Require(!earlierToken.IsCancellationRequested, "较早点击进入详情查询前已经被取消");
            Require(ReferenceEquals(shell.Pages.Content, page) && transport.SubtitleReads == 2
                && shell.SearchDialog?.IsOpen != true, "较早点击尚未得到详情就打开了字幕弹窗或改变底页");

            await InvokeSubtitleMenuAsync(new CardItem(later, fixture.Images, 170));
            await transport.LaterDetailEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Require(earlierToken.IsCancellationRequested, "最新点击未立即取消同页较早点击的详情请求");
            transport.ReleaseLaterDetail.TrySetResult(true);
            await UntilAsync(() => shell.SearchDialog is { IsOpen: true, Subtitles: { } subtitles }
                && subtitles.ViewModel.Subtitles.Any(row => row.Title == "subtitle-125.zh.srt"));
            var latestDialog = shell.SearchDialog!;
            var latestPanel = latestDialog.Subtitles;
            transport.ReleaseEarlierDetail.TrySetResult(true);
            await transport.EarlierDetailReturned.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await SettleAsync();
            Require(ReferenceEquals(shell.Pages.Content, page) && ReferenceEquals(shell.SearchDialog, latestDialog)
                && latestDialog.IsOpen && ReferenceEquals(latestDialog.Subtitles, latestPanel)
                && latestPanel.ViewModel.Subtitles.Select(row => row.Title).SequenceEqual(["subtitle-125.zh.srt"]),
                "较早点击的迟到响应覆盖了最新字幕弹窗、结果或底页");
            Require(transport.SubtitleReads == 3 && transport.SubtitlePath.Contains("/125?", StringComparison.Ordinal),
                "两次连续点击应只发起一次最新作品的字幕请求");
            Require(transport.Downloads == 0, "连续点击搜索字幕不应下载");

            await CloseSubtitleDialogAsync();
            fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = false;
            var candidatePage = await InvokeDetailSubtitleMenuAsync(episode);
            await RetrySubtitleSearchAsync(3);
            await UntilAsync(() => shell.SearchDialog is { IsOpen: true, Subtitles: { } subtitles }
                && subtitles.ViewModel.MediaResults.Count > 0);
            var panel = shell.SearchDialog!.Subtitles;
            Require(ReferenceEquals(shell.Pages.Content, candidatePage), "候选字幕弹窗改变了底层单集详情页");
            Require(panel.ViewModel.MediaResults.Select(row => row.Media.MediaId).SequenceEqual(["126"]),
                "按单集查找候选时不应显示同名电影");
            Require(transport.SubtitleReads == 3, "用户选定候选前不应查询字幕");
            await LayoutAsync(panel);
            var candidates = Get<ListView>(panel, "SubtitleMediaResults");
            await UntilAsync(() => Descendants(candidates).OfType<Button>().Any(button => button.Command is not null));
            var viewSubtitles = Descendants(candidates).OfType<Button>().First(button => button.Command is not null);
            ((IInvokeProvider)new ButtonAutomationPeer(viewSubtitles).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => panel.ViewModel.Subtitles.Any(row => row.Title == "subtitle-126.zh.srt"));
            Require(transport.SubtitleReads == 4 && transport.SubtitlePath.Contains("/126?", StringComparison.Ordinal)
                && transport.SubtitlePath.Contains("&season=0", StringComparison.Ordinal)
                && transport.SubtitlePath.Contains("&episode=2", StringComparison.Ordinal)
                && transport.Downloads == 0, "选剧后应按父剧候选和特别篇季集搜索，且不下载");

            Require(ReferenceEquals(shell.Pages.Content, candidatePage), "选定字幕候选后底层详情页改变");
            page = candidatePage;
            fixture.Settings.MoviePilot.Enabled = false;
            await UntilAsync(() => shell.SearchDialog?.IsOpen != true);
            var unavailable = ItemCommands.Build(fixture.Session, shell, page, card);
            Require(!unavailable.Items.OfType<MenuFlyoutItem>().Any(item => item.Tag is ItemCommand.MoviePilotSubtitles), "断开连接后仍有 MP 字幕菜单");
            ItemCommands.Run(ItemCommand.MoviePilotSubtitles, fixture.Session, shell, page, card);
            await SettleAsync();
            Require(transport.SubtitleReads == 4 && transport.Downloads == 0 && ReferenceEquals(shell.Pages.Content, page),
                "失效菜单命令仍请求字幕、提交下载或改变底页");
        }
        finally
        {
            transport.ReleaseEarlierDetail.TrySetResult(true);
            transport.ReleaseLaterDetail.TrySetResult(true);
            menu?.Hide();
            if (shell.SearchDialog is { IsOpen: true } opened)
            {
                InvokeSubscriptionButton(Get<Button>(opened, "SearchDialogClose"));
                await UntilAsync(() => !opened.IsOpen);
            }
            // This anonymous navigation shell never attaches a player or a native playback window.
            Call(shell, "ReleaseContent");
            Call(shell, "StopMoviePilotMonitoring");
            shell.SignInRoot.Detach();
            _root.Children.Remove(anchor);
            _root.Children.Remove(shell);
        }

        async Task InvokeSubtitleMenuAsync(CardItem selected)
        {
            menu?.Hide();
            var opened = ItemCommands.Build(fixture.Session, shell, anchor, selected);
            menu = opened;
            var entry = opened.Items.OfType<MenuFlyoutItem>().Single(item => item.Tag is ItemCommand.MoviePilotSubtitles);
            opened.ShowAt(anchor);
            await LayoutAsync(anchor);
            new MenuFlyoutItemAutomationPeer(entry).Invoke();
        }

        async Task CloseSubtitleDialogAsync()
        {
            var dialog = shell.SearchDialog ?? throw new InvalidOperationException("字幕搜索弹窗未创建");
            InvokeSubscriptionButton(Get<Button>(dialog, "SearchDialogClose"));
            await UntilAsync(() => !dialog.IsOpen);
            Require(transport.Downloads == 0, "关闭字幕弹窗提交了下载");
        }

        async Task RetrySubtitleSearchAsync(int previousReads)
        {
            var dialog = shell.SearchDialog ?? throw new InvalidOperationException("字幕搜索弹窗未创建");
            var picker = Get<MoviePilotSitePicker>(dialog, "SubtitleSitePicker");
            await UntilAsync(() => picker.CurrentDialog is { IsLoaded: true, IsPrimaryButtonEnabled: true });
            InvokeSubscriptionButton(Get<Button>(picker.CurrentDialog!, "CloseSiteDialog"));
            await UntilAsync(() => picker.CurrentDialog is null);
            await LayoutAsync(dialog);
            Require(dialog.IsOpen && transport.SubtitleReads == previousReads && dialog.Subtitles.ViewModel.MediaResults.Count == 0,
                "取消初次选站仍搜索了字幕或候选作品");
            var input = Get<AutoSuggestBox>(dialog, "SubtitleSearchInput");
            InvokeSubscriptionButton(Descendants(input).OfType<Button>().Single(button => button.Name == "QueryButton"));
            await UntilAsync(() => picker.CurrentDialog is { IsLoaded: true, IsPrimaryButtonEnabled: true });
            ClickDialogPrimary(picker.CurrentDialog!);
            await UntilAsync(() => picker.CurrentDialog is null);
        }

        async Task<DetailPage> InvokeDetailSubtitleMenuAsync(EmbyItem item, bool navigate = true)
        {
            menu?.Hide();
            if (navigate) shell.OpenDetail(DetailRequest.For(services, item));
            await UntilAsync(() => shell.Pages.Content is DetailPage { IsReady: true });
            var detail = (DetailPage)shell.Pages.Content;
            await LayoutAsync(detail);
            var more = Get<Button>(detail, "ColumnMoreButton");
            var peer = new ButtonAutomationPeer(more);
            more.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            await UntilAsync(() => PanelVisible(more) && more.IsEnabled && !peer.IsOffscreen());
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => Get<MenuFlyout?>(detail, "_moreMenu") is { IsOpen: true });
            // 等待真实菜单行完成加载再调用 UIA。展开动画未结束就 Hide，WinUI 可能会留下独立的菜单弹层。
            var active = menu = Get<MenuFlyout>(detail, "_moreMenu");
            try
            {
                await UntilAsync(() => active.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is ItemCommand.MoviePilotSubtitles && PanelVisible(row)));
                var entry = active.Items.OfType<MenuFlyoutItem>().Single(row => row.Tag is ItemCommand.MoviePilotSubtitles);
                await LayoutAsync(entry);
                Require(active.IsOpen && PanelVisible(entry), "字幕入口尚未呈现或已经失效");
                RequirePosterMenu();
                new MenuFlyoutItemAutomationPeer(entry).Invoke();
            }
            finally { active.Hide(); }
            await UntilAsync(() => !active.IsOpen && OpenMenuPopups().Length == 0);
            return detail;
        }
    }

    private sealed class MoviePilotSubtitleProbeServices(IServiceProvider services, ShellPage shell) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IShellActions) ? shell : services.GetService(serviceType);
    }

    private sealed class ClientFeaturesServer : HttpMessageHandler
    {
        public bool NeedsCode { get; set; }
        public int Logins { get; private set; }
        public int SubtitleReads { get; private set; }
        public int SubtitleResultCount { get; init; } = 1;
        public int PathReads { get; private set; }
        public int MutationAttempts { get; private set; }
        public int Downloads { get; private set; }
        public string SubtitlePath { get; private set; } = "";
        public TaskCompletionSource<CancellationToken> EarlierDetailEntered { get; } = Pending<CancellationToken>();
        public TaskCompletionSource<bool> EarlierDetailReturned { get; } = Pending<bool>();
        public TaskCompletionSource<bool> LaterDetailEntered { get; } = Pending<bool>();
        public TaskCompletionSource<bool> ReleaseEarlierDetail { get; } = Pending<bool>();
        public TaskCompletionSource<bool> ReleaseLaterDetail { get; } = Pending<bool>();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Require(uri.Host is "moviepilot.invalid" or "mfa.invalid", "MoviePilot 探针拒绝真实网络目标");
            var path = uri.AbsolutePath;
            if (request.Method == HttpMethod.Post && path.EndsWith("login/access-token", StringComparison.Ordinal))
            {
                Logins++;
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                if (!NeedsCode || body.Contains("otp_password=012345", StringComparison.Ordinal))
                    return Json(new { access_token = "fixture-session", super_user = true });
                var failure = Json(new { success = false });
                failure.StatusCode = HttpStatusCode.Unauthorized;
                if (!body.Contains("otp_password=", StringComparison.Ordinal)) failure.Headers.Add("X-MFA-Required", "true");
                return failure;
            }
            if (request.Method != HttpMethod.Get)
            {
                MutationAttempts++;
                if (path.Contains("/download/", StringComparison.Ordinal)) Downloads++;
                throw new InvalidOperationException("本轮匿名服务器禁止未声明写入");
            }
            if (path == "/api/v1/site/")
                return Json(new[] { new { id = 1, name = "匿名站", is_active = true }, new { id = 2, name = "备用站", is_active = true } });
            if (SubtitleResultCount > 1 && path.EndsWith("/download/paths", StringComparison.Ordinal))
            {
                PathReads++;
                return Json(new[] { new { save_path = "/offline/subtitles" }, new { save_path = "/offline/other" } });
            }
            if (path.Contains("/search/subtitle/", StringComparison.Ordinal))
            {
                if (path.EndsWith("/stream", StringComparison.Ordinal)) return new(HttpStatusCode.NotFound);
                SubtitleReads++;
                SubtitlePath = uri.PathAndQuery;
                var id = path[(path.LastIndexOf('/') + 1)..];
                if (SubtitleResultCount > 1)
                    return Json(Enumerable.Range(1, SubtitleResultCount).Select(index => new
                    {
                        title = $"同名作品 · 简体中文 {index:00}.srt",
                        site_name = "匿名站",
                        language = "简体中文",
                        description = $"字幕版本 {index:00} · 已校对时间轴",
                        site = "1",
                        enclosure = $"fixture-{id}-{index}"
                    }).ToArray());
                var title = id == "123" ? "字幕示例.zh.srt" : $"subtitle-{id}.zh.srt";
                return Json(new[] { new { title, site_name = "匿名站", language = "中文", site = "1", enclosure = "fixture-subtitle" } });
            }
            if (path.EndsWith("dashboard/system", StringComparison.Ordinal)) return Json(new { version = "fixture" });
            if (path.EndsWith("/media/123", StringComparison.Ordinal)) return Media("123", "字幕示例");
            if (path.EndsWith("/media/124", StringComparison.Ordinal))
            {
                EarlierDetailEntered.TrySetResult(cancellationToken);
                // Deliberately deliver a reply after the caller's token is canceled.
                await ReleaseEarlierDetail.Task.ConfigureAwait(false);
                var response = Media("124", "较早点击");
                EarlierDetailReturned.TrySetResult(true);
                return response;
            }
            if (path.EndsWith("/media/125", StringComparison.Ordinal))
            {
                LaterDetailEntered.TrySetResult(true);
                await ReleaseLaterDetail.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                return Media("125", "最新点击");
            }
            if (path.EndsWith("/media/search", StringComparison.Ordinal)) return Json(new[]
            {
                new { title = "同名作品", type = "电影", media_source = "themoviedb", media_id = "127" },
                new { title = "同名作品", type = "电视剧", media_source = "themoviedb", media_id = "126" }
            });
            if (path.EndsWith("/media/source", StringComparison.Ordinal)) return Json(new[] { new { name = "TMDB", value = "themoviedb", media_types = new[] { "电影", "电视剧" } } });
            return Json(Array.Empty<object>());
        }

        private static HttpResponseMessage Media(string id, string title) =>
            Json(new { title, type = "电影", media_source = "themoviedb", media_id = id });
    }
}
