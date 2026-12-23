using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class SearchSitePreferenceTests
{
    internal static void Register()
    {
        Test("搜索站点摘要按当前语言显示，不翻译用户的站点名", () =>
        {
            var language = UiText.Language;
            try
            {
                using var sites = new MoviePilotSitePickerViewModel();
                UiText.Language = UiLanguages.English;
                Assert.Equal("Default sites", sites.Summary);
                sites.UseDefault = false;
                Assert.Equal("No sites", sites.Summary);
                sites.Sites.Add(new(new(1, "站点甲"), _ => { }) { Selected = true });
                Assert.Equal("站点甲", sites.Summary);
                sites.Sites.Add(new(new(2, "站点乙"), _ => { }) { Selected = true });
                Assert.Equal("2 sites", sites.Summary);
                UiText.Language = UiLanguages.Chinese;
                Assert.Equal("已选 2 个站点", sites.Summary);
            }
            finally { UiText.Language = language; }
        });
        Test("搜索站点：新页面自动恢复选项并在首次搜索前读取目录", () =>
        {
            using var fixture = new SiteFixture();
            var picker = fixture.Picker();
            ResourceFixture.Complete(picker.EnsureLoadedAsync());
            picker.UseDefault = false;
            picker.Sites.Single(site => site.Id == 2).Selected = true;
            Assert.Equal(2, fixture.Saves);
            fixture.Transport.Requests.Clear();
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            Assert.False(vm.SearchSites.UseDefault);
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.Equal(2, fixture.Transport.Requests.Count);
            Assert.True(fixture.Transport.Requests[0].Contains("/site/"));
            Assert.True(fixture.Transport.Requests[1].Contains("sites=2"));
            Assert.False(vm.Busy);
            Assert.True(vm.IsReady);
            Assert.Equal(2, fixture.Saves, "恢复目录不应写盘或取消发起搜索");
        });

        Test("搜索站点：使用默认站点省略sites且不强制读取目录", () =>
        {
            using var fixture = new SiteFixture();
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.Equal(1, fixture.Transport.Requests.Count);
            Assert.False(fixture.Transport.Requests[0].Contains("sites="));
        });

        Test("搜索站点：未配置服务Attach仍保留默认且不读取网络", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Settings.MoviePilot.Url = "";
            var picker = fixture.Picker();
            Assert.True(picker.UseDefault);
            Assert.Equal(0, fixture.Transport.Requests.Count);
            Assert.Equal(0, fixture.Saves);
        });

        Test("搜索站点：更改站点不清空关键词结果，下一次搜索才应用", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.SearchResults = "[" + Result("旧结果", "站点甲") + "," + Result("旧结果二", "站点乙") + "]";
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.Equal(2, vm.Versions.Count);

            vm.SearchSites.UseDefault = false;
            Assert.Equal(2, vm.Versions.Count);
            Assert.True(vm.NoticeOpen && vm.NoticeTitle == "搜索站点已更改" && vm.NoticeMessage?.Contains("重搜") == true,
                "取消勾选默认站点没有说明要重新搜索才生效");
            ResourceFixture.Complete(vm.SearchSites.EnsureLoadedAsync());
            vm.SearchSites.Sites[0].Selected = true;
            Assert.Equal(2, vm.Versions.Count);
            Assert.False(vm.ShowEmptyNotice);

            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.Equal(2, vm.Versions.Count);
            Assert.True(fixture.Transport.Requests.Last().Contains("sites=1", StringComparison.Ordinal));
            Assert.False(vm.Busy);
        });

        Test("搜索站点：离页取消在飞搜索后，重新进入仍可下载留下的卡片", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.SearchResults = "[" + Result("留下的资源", "站点甲") + "]";
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            var row = vm.Versions.Single();
            var chosen = 0;
            vm.UseDownloadPicker((_, _) => { chosen++; return Task.FromResult<MoviePilotDownloadSubmission?>(null); });

            vm.Cancel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(row.DownloadCommand.ExecuteAsync(null));
            Assert.Equal(1, chosen);
        });

        Test("搜索站点：默认与手动切换保留已勾选编号", () =>
        {
            using var fixture = new SiteFixture();
            var picker = fixture.Picker();
            ResourceFixture.Complete(picker.EnsureLoadedAsync());
            picker.UseDefault = false;
            picker.Sites[1].Selected = true;
            picker.UseDefault = true;
            var restored = fixture.Picker();
            Assert.True(restored.UseDefault);
            ResourceFixture.Complete(restored.EnsureLoadedAsync());
            Assert.True(restored.Sites[1].Selected);
            restored.UseDefault = false;
            Assert.Equal("2", restored.Selection!.QueryValue());
        });

        Test("搜索站点：清空持久化为显式空选择而非默认站点", () =>
        {
            using var fixture = new SiteFixture();
            var picker = fixture.Picker();
            ResourceFixture.Complete(picker.EnsureLoadedAsync());
            picker.SelectAllCommand.Execute(null);
            picker.ClearSelectionCommand.Execute(null);
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            fixture.Transport.Requests.Clear();
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.False(vm.SearchSites.UseDefault);
            Assert.False(vm.SearchSites.HasSelection);
            Assert.Equal(1, fixture.Transport.Requests.Count);
            Assert.True(vm.EmptyNotice.Contains("请先选择"));
            Assert.False(vm.Busy);
        });

        Test("搜索站点：分类搜索沿用设置里的默认站点", () =>
        {
            using var fixture = new SiteFixture();
            // 设置页写的是「不限类型」那一份（mediaType=null）；精确资源那一支按媒体类型读，
            // 自己没存过时要照它起步，而不是退回 MoviePilot 的默认站点。
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
            var vm = new MoviePilotResourceViewModel();
            vm.Attach(fixture.Service, ResourceFixture.Media, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync());
            Assert.True(fixture.Transport.Requests[0].Contains("/site/media/tv"));
            Assert.True(fixture.Transport.Requests[1].Contains("sites=2"));
            Assert.False(vm.Busy);

            // 同一类里单独改过之后以自己那份为准，设置页那份不再覆盖它。
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, "电视剧", false, [1]);
            fixture.Transport.Requests.Clear();
            var second = new MoviePilotResourceViewModel();
            second.Attach(fixture.Service, ResourceFixture.Media, new FixtureLauncher());
            ResourceFixture.Complete(second.SearchAsync());
            Assert.True(fixture.Transport.Requests[1].Contains("sites=1"));
        });

        Test("搜索站点：别处改了选择，已经挂着的选择器当场跟上", () =>
        {
            using var fixture = new SiteFixture();
            var settings = fixture.Picker();
            ResourceFixture.Complete(settings.EnsureLoadedAsync());
            var search = fixture.Picker();
            ResourceFixture.Complete(search.EnsureLoadedAsync());

            // 设置页那一颗改了 → 写同一份设置 → 搜索框那一颗不必重开就显示新选择。
            settings.UseDefault = false;
            settings.Sites.Single(site => site.Id == 2).Selected = true;
            Assert.False(search.UseDefault);
            Assert.True(search.Sites.Single(site => site.Id == 2).Selected);
            Assert.Equal("站点乙", search.Summary);
            Assert.Equal(2, fixture.Saves, "只该由设置页那一颗写盘");

            // 往回拨也一样：搜索框里改回默认站点，设置页那一颗跟着回到「默认站点」。
            search.UseDefault = true;
            Assert.True(settings.UseDefault);
            Assert.Equal("默认站点", settings.Summary);
            Assert.Equal(3, fixture.Saves);
        });

        Test("搜索站点：目录暂缺所选站点不扩大搜索并在恢复后重选", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
            fixture.Transport.Catalogue = "[{\"id\":1,\"name\":\"站点甲\",\"is_active\":true}]";
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.False(vm.SearchSites.HasSelection);
            Assert.Equal(1, fixture.Transport.Requests.Count);
            fixture.Transport.Catalogue = SiteTransport.FullCatalogue;
            ResourceFixture.Complete(vm.SearchSites.ReloadAsync());
            Assert.Equal("2", vm.SearchSites.Selection!.QueryValue());
            Assert.Equal(1, fixture.Saves, "目录消失或恢复不覆盖用户偏好");
        });

        Test("搜索站点：目录读取失败不降级全站搜索", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
            fixture.Transport.FailCatalogue = true;
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.True(vm.SearchSites.NoticeOpen);
            Assert.Equal(1, fixture.Transport.Requests.Count);
            Assert.False(vm.Busy);
        });

        Test("搜索站点：精确资源在首次搜索前恢复对应媒体目录", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, "电视剧", false, [2]);
            var vm = new MoviePilotResourceViewModel();
            vm.Attach(fixture.Service, ResourceFixture.Media, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync());
            Assert.True(fixture.Transport.Requests[0].Contains("/site/media/tv"));
            Assert.True(fixture.Transport.Requests[1].Contains("sites=2"));
            Assert.False(vm.Busy);
            Assert.True(vm.IsReady);
        });

        Test("搜索站点：换账号与服务隔离，密码轮换与重连保留", () =>
        {
            using var fixture = new SiteFixture();
            var originalStamp = fixture.Service.ConnectionStamp;
            fixture.Service.SaveSearchSitePreference(originalStamp, null, false, [2, 2, -1, 0]);
            fixture.Settings.MoviePilot.ProtectedPassword = "rotated-placeholder";
            fixture.Settings.MoviePilot.Enabled = false;
            fixture.Settings.MoviePilot.Enabled = true;
            Assert.False(fixture.Service.SearchSitePreference().UseDefault);
            Assert.Equal("2", string.Join(',', fixture.Service.SearchSitePreference().SiteIds));
            Assert.Throws<MoviePilotOperationBlockedException>(() => fixture.Service.SaveSearchSitePreference(originalStamp, null, true, []));
            fixture.Settings.MoviePilot.Username = "another-user";
            Assert.True(fixture.Service.SearchSitePreference().UseDefault);
            fixture.Settings.MoviePilot.Username = "anonymous-fixture";
            fixture.Settings.MoviePilot.Url = "http://192.0.2.20:3001";
            Assert.True(fixture.Service.SearchSitePreference().UseDefault);
            fixture.Settings.MoviePilot.Url = "HTTP://192.0.2.10:3001/api/v1/";
            Assert.False(fixture.Service.SearchSitePreference().UseDefault);
            var json = JsonSerializer.Serialize(fixture.Settings.MoviePilot.SearchSitePreferences);
            Assert.False(json.Contains("placeholder"));
            Assert.False(json.Contains(originalStamp));
            Assert.False(json.Contains("anonymous-fixture"));
        });

        Test("搜索站点：保存失败保留当前选择并显示失败原因", () =>
        {
            using var fixture = new SiteFixture();
            var picker = fixture.Picker();
            ResourceFixture.Complete(picker.EnsureLoadedAsync());
            fixture.FailSave = true;
            picker.UseDefault = false;
            picker.Sites[1].Selected = true;
            Assert.True(picker.NoticeOpen);
            Assert.True(picker.NoticeTitle!.Contains("未能保存"));
            Assert.Equal("2", picker.Selection!.QueryValue());
        });

        Test("资源搜索缓存：本次运行内同词复原、不同词不冒充、新搜索整份换掉", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.SearchResults = "[" + Result("缓存命中", "站点甲") + "]";
            var cache = new MoviePilotResourceSearchCache();
            var first = new MoviePilotVersionsViewModel();
            first.Attach(fixture.Service, new FixtureLauncher());
            first.UseCache(cache);
            ResourceFixture.Complete(first.SearchAsync("Target"));
            var requests = fixture.Transport.Requests.Count;
            Assert.Equal(1, first.Versions.Count);

            var restored = new MoviePilotVersionsViewModel();
            restored.Attach(fixture.Service, new FixtureLauncher());
            restored.UseCache(cache);
            Assert.True(restored.RestoreCached(" Target "));
            Assert.Equal("缓存命中", restored.Versions.Single().Title);
            Assert.Equal(requests, fixture.Transport.Requests.Count, "复原缓存不发请求");
            Assert.False(restored.ShowEmptyNotice);

            var other = new MoviePilotVersionsViewModel();
            other.Attach(fixture.Service, new FixtureLauncher());
            other.UseCache(cache);
            Assert.False(other.RestoreCached("Other"), "搜别的片不许拿上一部的结果顶上");
            Assert.Equal(0, other.Versions.Count);

            fixture.Transport.SearchResults = "[" + Result("新词结果", "站点乙") + "]";
            ResourceFixture.Complete(other.SearchAsync("Other"));
            Assert.False(restored.RestoreCached("Target"), "新搜索已把缓存整份换掉");
            Assert.True(other.RestoreCached("Other"));
        });

        Test("MoviePilot 字幕来源：片名找片后点一部读字幕，带身份可直接读", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.SearchResults = "[{\"title\":\"Target\",\"type\":\"电视剧\",\"media_source\":\"themoviedb\",\"media_id\":\"42\"}]";
            var vm = new MoviePilotSubtitleSearchViewModel();
            vm.Attach(fixture.Service);
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.Equal(1, vm.MediaResults.Count);
            Assert.Equal(Visibility.Visible, vm.MediaListVisibility);
            Assert.Equal("MoviePilot 字幕", vm.Heading);

            fixture.Transport.SearchResults = "[{\"title\":\"示例字幕\",\"site\":8,\"language\":\"简中\",\"enclosure\":\"https://fixture.invalid/signed\"}]";
            var media = vm.MediaResults.Single().Media;
            ResourceFixture.Complete(vm.LoadSubtitlesAsync(media, null));
            Assert.Equal(1, vm.Subtitles.Count);
            Assert.Equal(Visibility.Visible, vm.SubtitlesVisibility);
            Assert.Equal("Target · 字幕", vm.Heading);
            Assert.Equal("1 个字幕", vm.CountText);
            Assert.Contains("/api/v1/search/subtitle/media/42", fixture.Transport.Requests.Last());
        });

        Test("MoviePilot 字幕来源：找片失败、重试、选片、返回和离页按原顺序通知列表与计数", () =>
        {
            using var fixture = new SiteFixture();
            using var vm = new MoviePilotSubtitleSearchViewModel();
            vm.Attach(fixture.Service);
            const string selection = "Heading,MediaListVisibility,SubtitlesVisibility,BackVisibility,CountText";
            const string results = "MediaListVisibility,BackVisibility,CountText";
            var changes = new List<string>();
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is "Heading" or "MediaListVisibility" or "SubtitlesVisibility" or "BackVisibility" or "CountText")
                    changes.Add(args.PropertyName);
            };

            fixture.Transport.FailSearch = true;
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Check(selection + "," + results);
            Assert.True(vm.NoticeOpen);
            Assert.Equal(Visibility.Collapsed, vm.MediaListVisibility);
            Assert.False(fixture.Service.Available);
            ResourceFixture.Complete(vm.ReloadAsync());
            Check("");
            Assert.Equal(1, fixture.Transport.Requests.Count);

            fixture.Transport.FailSearch = false;
            ResourceFixture.Complete(fixture.Service.RefreshAvailabilityAsync());
            Assert.True(fixture.Service.Available);
            fixture.Transport.SearchResults = "[{\"title\":\"Target\",\"type\":\"电视剧\",\"media_source\":\"themoviedb\",\"media_id\":\"42\"}]";
            ResourceFixture.Complete(vm.ReloadAsync());
            Check(selection + "," + results);
            Assert.Equal("1 部影片", vm.CountText);
            Assert.Equal(fixture.Transport.Requests.First(), fixture.Transport.Requests.Last());
            fixture.Transport.SearchResults = "[]";
            vm.MediaResults.Single().OpenCommand.Execute(null);
            Check(selection + ",CountText");
            Assert.Equal(Visibility.Visible, vm.BackVisibility);
            Assert.Equal("Target · 字幕", vm.Heading);
            Assert.True(vm.ShowEmptyNotice);
            Assert.Contains("/api/v1/search/subtitle/media/42", fixture.Transport.Requests.Last());
            vm.BackToMediaListCommand.Execute(null);
            Check(selection);
            Assert.Equal(Visibility.Visible, vm.MediaListVisibility);
            Assert.Equal("1 部影片", vm.CountText);
            vm.Clear();
            Check(selection);
            Assert.Equal("", vm.CountText);
            ResourceFixture.Complete(vm.ReloadAsync());
            Check(selection);
            vm.Release();
            Check(selection);
            Assert.True(vm.IsReady && vm.ShowEmptyNotice);
            Assert.Equal(4, fixture.Transport.Requests.Count);

            void Check(string expected)
            {
                Assert.Equal(expected, string.Join(",", changes));
                changes.Clear();
            }
        });

        Test("MoviePilot 字幕来源：空词回到提示、不读网络", () =>
        {
            using var fixture = new SiteFixture();
            var vm = new MoviePilotSubtitleSearchViewModel();
            vm.Attach(fixture.Service);
            ResourceFixture.Complete(vm.SearchAsync(""));
            Assert.Equal(0, fixture.Transport.Requests.Count);
            Assert.True(vm.ShowEmptyNotice);
        });

        Test("搜索站点：真实设置文件重读后新服务恢复选择", () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "Momoka-SitePreferences-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                using (var fixture = new SiteFixture(directory: directory))
                    fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
                using var restored = new SiteFixture(directory: directory);
                var vm = new MoviePilotVersionsViewModel();
                vm.Attach(restored.Service, new FixtureLauncher());
                ResourceFixture.Complete(vm.SearchAsync("Target"));
                Assert.True(restored.Transport.Requests.Last().Contains("sites=2"));
                Assert.Equal(0, restored.Saves);
            }
            finally { Directory.Delete(directory, true); }
        });

        Test("搜索站点：挂起目录共享给新搜索，旧关键词不再发出请求", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
            fixture.Transport.PendingCatalogue = new();
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            var first = vm.SearchAsync("Old");
            var second = vm.SearchAsync("New");
            Assert.Equal(1, fixture.Transport.Requests.Count);
            fixture.Transport.PendingCatalogue.SetResult(SiteTransport.CatalogueResponse());
            CompletePending(Task.WhenAll(first, second));
            Assert.Equal(2, fixture.Transport.Requests.Count);
            Assert.True(fixture.Transport.Requests[1].Contains("keyword=New"));
            Assert.False(fixture.Transport.Requests.Any(path => path.Contains("keyword=Old")));
        });

        Test("搜索站点：离页取消挂起目录后不搜索，再进入可重新读取", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
            fixture.Transport.PendingCatalogue = new();
            var oldResponse = fixture.Transport.PendingCatalogue;
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            var oldSearch = vm.SearchAsync("Old");
            vm.Cancel();
            fixture.Transport.PendingCatalogue = null;
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("New"));
            oldResponse.SetResult(SiteTransport.CatalogueResponse());
            CompletePending(oldSearch);
            Assert.Equal(3, fixture.Transport.Requests.Count);
            Assert.True(fixture.Transport.Requests.Last().Contains("keyword=New"));
            Assert.False(fixture.Transport.Requests.Any(path => path.Contains("keyword=Old")));
            Assert.Equal("2", vm.SearchSites.Selection!.QueryValue());
        });
    }

    private static void CompletePending(Task task)
    {
        using var completion = new ManualResetEventSlim();
        _ = task.ContinueWith(_ => completion.Set(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        Assert.True(completion.Wait(TimeSpan.FromSeconds(5)), "挂起的匿名任务没有完成");
        ResourceFixture.Complete(task);
    }

    /// <summary>匿名资源行：只带标题、站点与体积，足够铺一张卡。</summary>
    internal static string Result(string title, string site) =>
        JsonSerializer.Serialize(new { torrent_info = new { title, site_name = site, size = 1024L } });
}

internal sealed class SiteFixture : IDisposable
{
    internal AppSettings Settings { get; }
    internal SiteTransport Transport { get; } = new();
    internal MoviePilotService Service { get; }
    internal int Saves { get; private set; }
    internal bool FailSave { get; set; }
    private readonly MoviePilotClient _client;

    internal SiteFixture(string? directory = null)
    {
        var protector = new SiteProtector();
        var store = directory is null ? null : new SettingsStore(new AppPaths(directory), protector);
        Settings = store is not null && File.Exists(store.Paths.SettingsFile) ? store.LoadStrict() : new();
        Settings.MoviePilot.Enabled = true;
        Settings.MoviePilot.Url = "http://192.0.2.10:3001";
        Settings.MoviePilot.Username = "anonymous-fixture";
        Settings.MoviePilot.ProtectedPassword = "placeholder-password";
        _client = new MoviePilotClient(Transport);
        Service = new(_client, new MoviePilotCredentials(protector), Settings, () =>
        {
            Saves++;
            if (FailSave) throw new IOException("fixture save failure");
            store?.Save(Settings);
        });
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var identity = typeof(MoviePilotService).GetMethod("CaptureIdentity", flags)!.Invoke(Service, null)!;
        var sessionType = typeof(MoviePilotService).GetNestedType("CachedSession", BindingFlags.NonPublic)!;
        var session = Activator.CreateInstance(sessionType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [identity, new MoviePilotSession(new Uri("http://192.0.2.10:3001/"), "anonymous-token", "anonymous-fixture", true)], null);
        typeof(MoviePilotService).GetField("_session", flags)!.SetValue(Service, session);
        typeof(MoviePilotService).GetField("_availableIdentity", flags)!.SetValue(Service, identity);
    }

    internal MoviePilotSitePickerViewModel Picker()
    {
        var vm = new MoviePilotSitePickerViewModel();
        vm.Attach(Service);
        return vm;
    }

    public void Dispose() { Service.Dispose(); _client.Dispose(); }

    private sealed class SiteProtector : ISecretProtector
    {
        public string Protect(string text) => throw new AssertionException("站点夹具不保护凭据");
        public string Unprotect(string text) => throw new AssertionException("站点夹具不解密或登录");
    }
}

internal sealed class SiteTransport : HttpMessageHandler
{
    internal const string FullCatalogue = "[{\"id\":1,\"name\":\"站点甲\",\"is_active\":true},{\"id\":2,\"name\":\"站点乙\",\"is_active\":true}]";
    internal List<string> Requests { get; } = [];
    internal string Catalogue { get; set; } = FullCatalogue;
    internal string SearchResults { get; set; } = "[]";
    internal bool FailCatalogue { get; set; }
    internal bool FailSearch { get; set; }
    internal TaskCompletionSource<HttpResponseMessage>? PendingCatalogue { get; set; }
    internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? StreamReply { get; set; }
    internal int StreamReads { get; private set; }

    internal static HttpResponseMessage CatalogueResponse() => new(HttpStatusCode.OK)
    { Content = new StringContent(FullCatalogue, Encoding.UTF8, "application/json") };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Method != HttpMethod.Get) throw new AssertionException("站点夹具拒绝登录或任何写请求");
        var uri = request.RequestUri!;
        if (uri.AbsolutePath.EndsWith("/stream", StringComparison.Ordinal))
        {
            StreamReads++;
            return StreamReply?.Invoke(request, cancellationToken) ?? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
        Requests.Add(uri.PathAndQuery);
        if (uri.AbsolutePath == "/api/v1/dashboard/system")
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("{}", Encoding.UTF8, "application/json") });
        var sites = uri.AbsolutePath.StartsWith("/api/v1/site/", StringComparison.Ordinal);
        if (!sites && !uri.AbsolutePath.StartsWith("/api/v1/search/", StringComparison.Ordinal)
            && !uri.AbsolutePath.Equals("/api/v1/media/search", StringComparison.Ordinal))
            throw new AssertionException("站点夹具拒绝未登记读取");
        if (sites && PendingCatalogue is { } pending) return pending.Task;
        if (!sites && FailSearch)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            { Content = new StringContent("{\"message\":\"服务器明确拒绝\"}", Encoding.UTF8, "application/json") });
        return Task.FromResult(new HttpResponseMessage(sites && FailCatalogue ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
        { Content = new StringContent(sites ? Catalogue : SearchResults, Encoding.UTF8, "application/json") });
    }
}
