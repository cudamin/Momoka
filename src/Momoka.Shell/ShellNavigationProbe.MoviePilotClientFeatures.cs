using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Platform;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Updates;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotTwoFactorAsync()
    {
        var transport = new ClientFeaturesServer { NeedsCode = true };
        using var fixture = CreateFixture(transport);
        await fixture.SelectAsync();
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
            ResizeInspect(1050, 850);
            await LayoutAsync(page);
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
                ResizeInspect(width, 850);
                await LayoutAsync(page);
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
        using var fixture = CreateFixture(transport);
        await fixture.SelectAsync();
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
            ResizeInspect(1050, 850);
            await LayoutAsync(shell);
            await (Task)Call(shell, "EnterShellAsync")!;
            var card = new CardItem(movie, fixture.Images, 170);
            await InvokeDetailSubtitleMenuAsync(movie);
            await UntilAsync(() => shell.Pages.Content is LibraryPage { MoviePilotSubtitles: not null });
            var page = (LibraryPage)shell.Pages.Content;
            await UntilAsync(() => page.MoviePilotSubtitles!.ViewModel.Subtitles.Count == 1);
            Require(transport.SubtitleReads == 1 && transport.SubtitlePath.Contains("/123?", StringComparison.Ordinal), "更多菜单未按作品身份搜索字幕");
            Require(transport.Downloads == 0, "搜索字幕不应下载");
            menu?.Hide();
            _root.Children.Remove(anchor);
            await LayoutAsync(page);
            await SaveProbeScreenAsync("mp-subtitle-menu-search.png");
            _root.Children.Add(anchor);

            await InvokeSubtitleMenuAsync(new CardItem(earlier, fixture.Images, 170));
            var earlierToken = await transport.EarlierDetailEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Require(!earlierToken.IsCancellationRequested, "较早点击进入详情查询前已经被取消");
            Require(ReferenceEquals(shell.Pages.Content, page) && transport.SubtitleReads == 1, "较早点击尚未得到详情就打开了字幕页");

            await InvokeSubtitleMenuAsync(new CardItem(later, fixture.Images, 170));
            await transport.LaterDetailEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Require(earlierToken.IsCancellationRequested, "最新点击未立即取消同页较早点击的详情请求");
            transport.ReleaseLaterDetail.TrySetResult(true);
            LibraryPage? laterPage = null;
            await UntilAsync(() => (laterPage = shell.Pages.Content as LibraryPage) is not null
                && laterPage.MoviePilotSubtitles?.ViewModel.Subtitles.Any(row => row.Title == "subtitle-125.zh.srt") == true);
            transport.ReleaseEarlierDetail.TrySetResult(true);
            await transport.EarlierDetailReturned.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await SettleAsync();
            Require(ReferenceEquals(shell.Pages.Content, laterPage)
                && laterPage!.MoviePilotSubtitles!.ViewModel.Subtitles.Select(row => row.Title).SequenceEqual(["subtitle-125.zh.srt"]),
                "较早点击的迟到响应覆盖了最新点击的字幕页或结果");
            Require(transport.SubtitleReads == 2 && transport.SubtitlePath.Contains("/125?", StringComparison.Ordinal),
                "两次连续点击应只发起一次最新作品的字幕请求");
            Require(transport.Downloads == 0, "连续点击搜索字幕不应下载");

            await InvokeDetailSubtitleMenuAsync(episode);
            LibraryPage? candidatePage = null;
            await UntilAsync(() => (candidatePage = shell.Pages.Content as LibraryPage) is not null
                && candidatePage.MoviePilotSubtitles?.ViewModel.MediaResults.Count > 0);
            var panel = candidatePage!.MoviePilotSubtitles!;
            Require(panel.ViewModel.MediaResults.Select(row => row.Media.MediaId).SequenceEqual(["126"]),
                "按单集查找候选时不应显示同名电影");
            Require(transport.SubtitleReads == 2, "用户选定候选前不应查询字幕");
            await LayoutAsync(panel);
            var candidates = Get<ListView>(panel, "SubtitleMediaResults");
            await UntilAsync(() => Descendants(candidates).OfType<Button>().Any(button => button.Command is not null));
            var viewSubtitles = Descendants(candidates).OfType<Button>().First(button => button.Command is not null);
            ((IInvokeProvider)new ButtonAutomationPeer(viewSubtitles).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => panel.ViewModel.Subtitles.Any(row => row.Title == "subtitle-126.zh.srt"));
            Require(transport.SubtitleReads == 3 && transport.SubtitlePath.Contains("/126?", StringComparison.Ordinal)
                && transport.SubtitlePath.Contains("&season=0", StringComparison.Ordinal)
                && transport.SubtitlePath.Contains("&episode=2", StringComparison.Ordinal)
                && transport.Downloads == 0, "选剧后应按父剧候选和特别篇季集搜索，且不下载");

            page = candidatePage!;
            fixture.Settings.MoviePilot.Enabled = false;
            var unavailable = ItemCommands.Build(fixture.Session, shell, page, card);
            Require(!unavailable.Items.OfType<MenuFlyoutItem>().Any(item => item.Tag is ItemCommand.MoviePilotSubtitles), "断开连接后仍有 MP 字幕菜单");
            ItemCommands.Run(ItemCommand.MoviePilotSubtitles, fixture.Session, shell, page, card);
            await SettleAsync();
            Require(transport.SubtitleReads == 3, "失效菜单命令仍请求字幕");
        }
        finally
        {
            transport.ReleaseEarlierDetail.TrySetResult(true);
            transport.ReleaseLaterDetail.TrySetResult(true);
            menu?.Hide();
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

        async Task InvokeDetailSubtitleMenuAsync(EmbyItem item)
        {
            menu?.Hide();
            shell.OpenDetail(DetailRequest.For(services, item));
            await UntilAsync(() => shell.Pages.Content is DetailPage { IsReady: true });
            var detail = (DetailPage)shell.Pages.Content;
            await LayoutAsync(detail);
            var column = Get<Button>(detail, "ColumnMoreButton");
            var more = new ButtonAutomationPeer(column).IsOffscreen()
                ? Descendants(detail).OfType<Button>().Single(button => AutomationProperties.GetAutomationId(button) == "CompactMoreButton")
                : column;
            ((IInvokeProvider)new ButtonAutomationPeer(more).GetPattern(PatternInterface.Invoke)).Invoke();
            MenuFlyoutItem? entry = null;
            await UntilAsync(() => (entry = VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutPresenter>()
                .SelectMany(presenter => presenter.Items).OfType<MenuFlyoutItem>()
                .FirstOrDefault(row => row.Tag is ItemCommand.MoviePilotSubtitles)) is not null);
            new MenuFlyoutItemAutomationPeer(entry!).Invoke();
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
                if (path.Contains("/download/", StringComparison.Ordinal)) Downloads++;
                throw new InvalidOperationException("本轮匿名服务器禁止未声明写入");
            }
            if (path.Contains("/search/subtitle/", StringComparison.Ordinal))
            {
                if (path.EndsWith("/stream", StringComparison.Ordinal)) return new(HttpStatusCode.NotFound);
                SubtitleReads++;
                SubtitlePath = uri.PathAndQuery;
                var id = path[(path.LastIndexOf('/') + 1)..];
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
