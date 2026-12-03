using System.Runtime.CompilerServices;
using System.Reflection;
using System.Net;
using System.Text;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ResourceFilterCacheTests
{
    [ModuleInitializer]
    internal static void Register()
    {
        Test("资源筛选缓存：离页重建恢复筛选、排序与零匹配，不发搜索请求", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.SearchResults = "[" + SearchSitePreferenceTests.Result("甲资源", "站点甲") + ","
                + SearchSitePreferenceTests.Result("乙资源", "站点乙") + "]";
            var cache = new MoviePilotResourceSearchCache();
            using (var first = Create(fixture, cache))
            {
                ResourceFixture.Complete(first.SearchAsync("Target"));
                first.Browser.SiteFacet.Choices.Single(choice => choice.Value == "站点乙").Selected = true;
                first.Browser.SortIndex = 2;
                first.Browser.SortDescending = false;
                first.Browser.Text = "没有匹配";
            }
            var requests = fixture.Transport.Requests.Count;
            using var restored = Create(fixture, cache);

            Assert.True(restored.RestoreCached(" Target "));
            Assert.Equal("站点乙", restored.Browser.SiteFacet.Selected.Single());
            Assert.Equal(2, restored.Browser.SortIndex);
            Assert.False(restored.Browser.SortDescending);
            Assert.Equal("没有匹配", restored.Browser.Text);
            Assert.Equal(0, restored.Versions.Count);
            Assert.True(restored.Browser.HasResults, "筛选为空不能丢掉原始结果");
            Assert.Equal(requests, fixture.Transport.Requests.Count);
            restored.Browser.Text = "";
            Assert.Equal("乙资源", restored.Versions.Single().Title);
            restored.Browser.ResetCommand.Execute(null);
            Assert.Equal(2, restored.Versions.Count);
        });

        Test("资源筛选缓存：网页缓存的空关键词结果重进仍保留条件与资源", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.SearchResults = """
                {"success":true,"data":{"params":{},"results":[
                  {"torrent_info":{"title":"网页缓存","site_name":"站点甲","size":1024}}]}}
                """;
            var cache = new MoviePilotResourceSearchCache();
            using (var first = Create(fixture, cache))
            {
                ResourceFixture.Complete(first.LoadCachedResultsAsync());
                first.Browser.SiteFacet.Choices.Single().Selected = true;
            }
            var requests = fixture.Transport.Requests.Count;
            using var restored = Create(fixture, cache);
            Assert.True(restored.RestoreCached(""));
            Assert.Equal("站点甲", restored.Browser.SiteFacet.Selected.Single());
            Assert.Equal("网页缓存", restored.Versions.Single().Title);
            ResourceFixture.Complete(restored.LoadCachedResultsAsync());
            Assert.Equal(requests, fixture.Transport.Requests.Count, "重进不可用服务端新缓存覆盖已有结果");
            Assert.False(restored.RestoreCached("另一个词"));
        });

        Test("资源筛选缓存：真正搜索新词清除旧条件，后续重进恢复新结果", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.SearchResults = "[" + SearchSitePreferenceTests.Result("旧结果", "站点甲") + "]";
            var cache = new MoviePilotResourceSearchCache();
            using var first = Create(fixture, cache);
            ResourceFixture.Complete(first.SearchAsync("Old"));
            first.Browser.SiteFacet.Choices.Single().Selected = true;
            first.Browser.Text = "旧筛选";
            fixture.Transport.SearchResults = "[" + SearchSitePreferenceTests.Result("新结果", "站点乙") + "]";
            ResourceFixture.Complete(first.SearchAsync("New"));
            using var restored = Create(fixture, cache);
            Assert.False(restored.RestoreCached("Old"));
            Assert.True(restored.RestoreCached("New"));
            Assert.Equal(0, restored.Browser.SiteFacet.Selected.Count);
            Assert.Equal("", restored.Browser.Text);
            Assert.Equal("新结果", restored.Versions.Single().Title);
        });

        Test("资源筛选缓存：换连接后旧页改站点和筛选不能把旧资源保存给新连接", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.SearchResults = "[" + SearchSitePreferenceTests.Result("连接甲资源", "站点甲") + "]";
            var cache = new MoviePilotResourceSearchCache();
            using var old = Create(fixture, cache);
            ResourceFixture.Complete(old.SearchAsync("Target"));
            var previousStamp = fixture.Service.ConnectionStamp;

            fixture.Settings.MoviePilot.Username = "another-anonymous-user";
            SeedSession(fixture);
            var currentStamp = fixture.Service.ConnectionStamp;
            Assert.False(previousStamp == currentStamp);
            old.SearchSites.ReloadPreference();
            ResourceFixture.Complete(old.SearchSites.EnsureLoadedAsync());
            old.SearchSites.UseDefault = false;
            old.SearchSites.Sites.Single(site => site.Id == 2).Selected = true;
            old.Browser.Text = "旧页筛选";

            Assert.Null(cache.Match(currentStamp, "Target"), "旧结果不能重新标成当前连接");
            Assert.NotNull(cache.Match(previousStamp, "Target"));
            using var current = Create(fixture, cache);
            Assert.False(current.RestoreCached("Target"));
        });

        Test("资源筛选缓存：旧页同词筛选和站点操作不覆盖新页已保存批次", () =>
        {
            using var fixture = new SiteFixture();
            var cache = new MoviePilotResourceSearchCache();
            using var first = Create(fixture, cache);
            fixture.Transport.SearchResults = "[" + SearchSitePreferenceTests.Result("旧批次", "站点甲") + "]";
            ResourceFixture.Complete(first.SearchAsync("Target"));
            using var second = Create(fixture, cache);
            fixture.Transport.SearchResults = "[" + SearchSitePreferenceTests.Result("新批次", "站点乙") + "]";
            ResourceFixture.Complete(second.SearchAsync("Target"));

            first.Browser.Text = "旧页条件";
            ResourceFixture.Complete(first.SearchSites.EnsureLoadedAsync());
            first.SearchSites.UseDefault = false;
            first.SearchSites.Sites.Single(site => site.Id == 2).Selected = true;

            using var restored = Create(fixture, cache);
            Assert.True(restored.RestoreCached("Target"));
            Assert.Equal("", restored.Browser.Text);
            Assert.Equal("新批次", restored.Versions.Single().Title);
        });

        Test("资源筛选缓存：旧页预读晚到不能覆盖另一页已完成的新搜索", () =>
        {
            var settings = new AppSettings();
            settings.MoviePilot.Enabled = true;
            settings.MoviePilot.Url = "http://192.0.2.10:3001";
            settings.MoviePilot.Username = "anonymous-cache-user";
            settings.MoviePilot.ProtectedPassword = "placeholder";
            using var transport = new CacheRaceTransport();
            using var client = new MoviePilotClient(transport);
            using var service = new MoviePilotService(client, new MoviePilotCredentials(new CacheProtector()), settings);
            SeedSession(service);
            var cache = new MoviePilotResourceSearchCache();
            using var first = new MoviePilotVersionsViewModel();
            first.Attach(service, new FixtureLauncher());
            first.UseCache(cache);
            var pending = first.LoadCachedResultsAsync();
            using var second = new MoviePilotVersionsViewModel();
            second.Attach(service, new FixtureLauncher());
            second.UseCache(cache);
            ResourceFixture.Complete(second.SearchAsync("New"));
            Assert.NotNull(cache.Match(service.ConnectionStamp, "New"));
            transport.Pending.SetResult(CacheRaceTransport.Reply("[" + SearchSitePreferenceTests.Result("网页旧缓存", "站点甲") + "]"));
            using var completion = new ManualResetEventSlim();
            _ = pending.ContinueWith(_ => completion.Set(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            Assert.True(completion.Wait(TimeSpan.FromSeconds(5)), "挂起的匿名预读未完成");
            ResourceFixture.Complete(pending);
            first.Browser.Text = "旧页条件";
            Assert.NotNull(cache.Match(service.ConnectionStamp, "New"));
            Assert.Null(cache.Match(service.ConnectionStamp, ""));
            using var restored = new MoviePilotVersionsViewModel();
            restored.Attach(service, new FixtureLauncher());
            restored.UseCache(cache);
            Assert.True(restored.RestoreCached("New"));
            Assert.Equal("新搜索", restored.Versions.Single().Title);
            Assert.Equal("", restored.Browser.Text);
        });
    }

    private static MoviePilotVersionsViewModel Create(SiteFixture fixture, MoviePilotResourceSearchCache cache)
    {
        var vm = new MoviePilotVersionsViewModel();
        vm.Attach(fixture.Service, new FixtureLauncher());
        vm.UseCache(cache);
        return vm;
    }

    private static void SeedSession(SiteFixture fixture)
        => SeedSession(fixture.Service);

    private static void SeedSession(MoviePilotService service)
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var identity = typeof(MoviePilotService).GetMethod("CaptureIdentity", flags)!.Invoke(service, null)!;
        var sessionType = typeof(MoviePilotService).GetNestedType("CachedSession", BindingFlags.NonPublic)!;
        var session = Activator.CreateInstance(sessionType, flags | BindingFlags.Public, null,
            [identity, new MoviePilotSession(new Uri("http://192.0.2.10:3001/"), "anonymous-replacement-token", "another-anonymous-user", true)], null);
        typeof(MoviePilotService).GetField("_session", flags)!.SetValue(service, session);
        typeof(MoviePilotService).GetField("_availableIdentity", flags)!.SetValue(service, identity);
    }

    private sealed class CacheProtector : ISecretProtector
    {
        public string Protect(string text) => throw new AssertionException("不保护凭据");
        public string Unprotect(string text) => throw new AssertionException("不登录或解密凭据");
    }

    private sealed class CacheRaceTransport : HttpMessageHandler
    {
        internal TaskCompletionSource<HttpResponseMessage> Pending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal static HttpResponseMessage Reply(string body) => new(HttpStatusCode.OK)
        { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/v1/search/last/context") return Pending.Task;
            if (path.EndsWith("/stream", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            Assert.Equal("/api/v1/search/title", path);
            return Task.FromResult(Reply("[" + SearchSitePreferenceTests.Result("新搜索", "站点乙") + "]"));
        }
    }
}
