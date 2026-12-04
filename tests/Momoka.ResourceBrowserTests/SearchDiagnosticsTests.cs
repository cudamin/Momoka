using System.Net;
using System.Text;
using Microsoft.UI.Xaml;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class SearchDiagnosticsTests
{
    private const string Snapshot = """
        {"version":1,"search_id":"fixture","scope":"page","stage_counts":{"candidates":4,"retained":0},
         "searched_sites":[
           {"site_name":"测试站","attempted":true,"outcome":"success","raw_count":4,"error":"token=diagnostics-private"},
           {"site_name":"https://diagnostics-private.invalid","attempted":false,"outcome":"cooldown","raw_count":0}],
         "rejection_reasons":[{"code":"filter_rules","count":4},{"code":"token=diagnostics-private","count":1}],
         "warnings":[{"code":"rule_syntax_invalid","rule_group":"测试规则","rule_ids":["diagnostics-private"]}]}
        """;

    internal static void Register()
    {
        Test("资源搜索诊断：空结果仍能查看，完成事件以安全结构投影站点、排除和告警", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.StreamReply = (request, _) =>
            {
                Assert.Contains("manual_paging=true", request.RequestUri!.Query);
                return Task.FromResult(Stream(
                    "{\"type\":\"append\",\"diagnostics\":{\"discard\":true},\"items\":[]}",
                    Finish(Snapshot)));
            };
            using var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("安全夹具"));
            Assert.True(vm.ShowEmptyNotice);
            Assert.Equal(Visibility.Visible, vm.SearchDiagnostics.Visibility);
            Assert.True(vm.SearchDiagnostics.TryGet(out var diagnostics, out _));
            Assert.True(diagnostics.PageOnly);
            Assert.Equal(4, diagnostics.Candidates);
            Assert.Equal(0, diagnostics.Retained);
            Assert.Equal(new MoviePilotSearchDiagnosticSite("测试站", true, "success", 4), diagnostics.Sites[0]);
            Assert.Equal(new MoviePilotSearchDiagnosticSite("", false, "cooldown", 0), diagnostics.Sites[1]);
            Assert.Equal("filter_rules", diagnostics.Rejections[0].Code);
            Assert.Equal("", diagnostics.Rejections[1].Code);
            Assert.Equal(new MoviePilotSearchDiagnosticWarning("rule_syntax_invalid", "测试规则"), diagnostics.Warnings.Single());
            Assert.True(vm.SearchDiagnostics.HasRuleError);
            Assert.DoesNotContain("diagnostics-private", System.Text.Json.JsonSerializer.Serialize(diagnostics));
            Assert.Equal(0, fixture.Transport.Requests.Count);
        });

        Test("资源搜索诊断：精确搜索续页更新最近一页，失败后保留先前的诊断和重试机会", () =>
        {
            using var fixture = new SiteFixture();
            var calls = 0;
            fixture.Transport.StreamReply = (request, _) =>
            {
                var uri = request.RequestUri!;
                Assert.Equal("/api/v1/search/media/42/stream", uri.AbsolutePath);
                Assert.Contains("manual_paging=true", uri.Query);
                if (++calls == 1)
                    return Task.FromResult(Stream(Finish(Snapshot, ",\"sources\":[{\"source\":\"fixture-page\",\"page\":0,\"can_continue\":true}]")));
                Assert.Contains("page=1", uri.Query);
                Assert.Contains("source=fixture-page", uri.Query);
                return Task.FromResult(calls == 2 ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : Stream(Finish(Snapshot.Replace("\"candidates\":4", "\"candidates\":5", StringComparison.Ordinal))));
            };
            using var vm = new MoviePilotResourceViewModel();
            vm.Attach(fixture.Service, ResourceFixture.Media, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync());
            Assert.True(vm.CanLoadMoreResources);
            Assert.Equal(4, vm.SearchDiagnostics.Snapshot!.Candidates);
            ResourceFixture.Complete(vm.LoadMoreResourcesAsync());
            Assert.True(vm.NoticeOpen);
            Assert.True(vm.CanLoadMoreResources);
            Assert.Equal(4, vm.SearchDiagnostics.Snapshot!.Candidates);
            ResourceFixture.Complete(vm.LoadMoreResourcesAsync());
            Assert.False(vm.NoticeOpen);
            Assert.False(vm.CanLoadMoreResources);
            Assert.Equal(5, vm.SearchDiagnostics.Snapshot!.Candidates);
            Assert.Equal(3, calls);
        });

        Test("资源搜索诊断：缓存恢复配对的诊断，旧响应和未知诊断版本不会移植给新搜索", () =>
        {
            using var fixture = new SiteFixture();
            var cache = new MoviePilotResourceSearchCache();
            fixture.Transport.StreamReply = (_, _) => Task.FromResult(Stream(Finish(Snapshot)));
            using (var first = new MoviePilotVersionsViewModel())
            {
                first.Attach(fixture.Service, new FixtureLauncher());
                first.UseCache(cache);
                ResourceFixture.Complete(first.SearchAsync("已完成"));
            }
            using var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            vm.UseCache(cache);
            Assert.True(vm.RestoreCached("已完成"));
            Assert.Equal(4, vm.SearchDiagnostics.Snapshot!.Candidates);
            var pending = new TaskCompletionSource<HttpResponseMessage>();
            fixture.Transport.StreamReply = (_, _) => pending.Task;
            var old = vm.SearchAsync("挂起");
            Assert.Equal(Visibility.Collapsed, vm.SearchDiagnostics.Visibility);
            fixture.Transport.StreamReply = (_, _) => Task.FromResult(Stream(
                Finish(Snapshot.Replace("\"version\":1", "\"version\":99", StringComparison.Ordinal))));
            ResourceFixture.Complete(vm.SearchAsync("旧服务协议"));
            pending.SetResult(Stream(Finish(Snapshot)));
            ResourceFixture.Complete(old);
            Assert.Equal(Visibility.Collapsed, vm.SearchDiagnostics.Visibility);
            Assert.True(vm.ShowEmptyNotice);
            Assert.False(vm.NoticeOpen);
        });

        Test("资源搜索诊断：断开的上次搜索快照和普通接口回退都不会留下诊断", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.StreamReply = (_, _) => Task.FromResult(Stream(
                "{\"type\":\"replace\",\"items\":[],\"diagnostics\":" + Snapshot + "}"));
            using var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("未完成"));
            Assert.Equal(Visibility.Collapsed, vm.SearchDiagnostics.Visibility);
            Assert.True(vm.NoticeOpen);
            fixture.Transport.StreamReply = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            ResourceFixture.Complete(vm.SearchAsync("兼容"));
            Assert.Equal(Visibility.Collapsed, vm.SearchDiagnostics.Visibility);
            Assert.False(vm.NoticeOpen);
            Assert.Equal(1, fixture.Transport.Requests.Count);
        });
        Test("资源搜索诊断：切回同一来源恢复原诊断，换连接后不恢复", () =>
        {
            using var fixture = new SiteFixture();
            var calls = 0;
            fixture.Transport.StreamReply = (_, _) =>
            {
                calls++;
                return Task.FromResult(Stream(Finish(Snapshot)));
            };
            using var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("切换来源"));
            var original = vm.SearchDiagnostics.Snapshot;
            vm.Cancel();
            Assert.False(vm.SearchDiagnostics.TryGet(out _, out _));
            Assert.Equal(Visibility.Collapsed, vm.SearchDiagnostics.Visibility);
            vm.ResumeDiagnostics();
            Assert.True(vm.SearchDiagnostics.TryGet(out var resumed, out _));
            Assert.True(ReferenceEquals(original, resumed));
            Assert.Equal(1, calls);

            vm.Cancel();
            fixture.Settings.MoviePilot.Username = "replacement-fixture";
            vm.ResumeDiagnostics();
            Assert.Null(vm.SearchDiagnostics.Snapshot);
            Assert.Equal(Visibility.Collapsed, vm.SearchDiagnostics.Visibility);
        });
    }

    private static string Finish(string diagnostics, string extra = "") =>
        "{\"type\":\"done\",\"items\":[],\"total_items\":0,\"diagnostics\":" + diagnostics + extra + "}";

    private static HttpResponseMessage Stream(params string[] events) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(string.Concat(events.Select(item =>
            string.Join('\n', item.Split('\n').Select(line => "data: " + line)) + "\n\n")),
            Encoding.UTF8, "text/event-stream")
    };
}
