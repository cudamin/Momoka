using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MoviePilotAiRecommendViewModelTests
{
    internal static void Register()
    {
        Test("AI 推荐：筛选后提交原始搜索索引并按原始索引映射结果", () =>
        {
            using var fixture = new ResourceFixture(includeSkippedResults: true);
            var vm = fixture.Create(null);
            ResourceFixture.Complete(vm.SearchAsync());
            Assert.Equal(2, vm.Resources.Count);
            Assert.Contains("其他客户端并发搜索可能造成推荐错配", vm.RecommendationScopeWarning);
            vm.Browser.SelectedEpisode = "E03";
            Assert.Equal(1, vm.Resources.Count);
            fixture.Transport.QueueRecommendationReplies(Idle(), Completed(2, 999));

            ResourceFixture.Complete(vm.RecommendAsync());

            var request = fixture.Transport.RecommendationRequests.Single(request => request.Body.Contains("filtered_indices", StringComparison.Ordinal));
            Assert.Equal("{\"filtered_indices\":[2]}", request.Body);
            Assert.Contains("Bearer anonymous-token", request.Authorization);
            Assert.True(vm.Browser.HasRecommendations);
            Assert.True(vm.Browser.RecommendedOnly);
            Assert.Equal(1, vm.Browser.UnmappedRecommendationCount);
            vm.Browser.SelectedEpisode = MoviePilotResourceBrowserViewModel.AllEpisodes;
            Assert.Equal("Target.S01E03.1080p", vm.Resources.Single().Title);
            vm.ToggleRecommendedOnly();
            Assert.Equal(2, vm.Resources.Count);
            Assert.False(vm.Browser.RecommendedOnly);
            Assert.Equal(0, fixture.Transport.Writes);
        });

        Test("AI 推荐：检测到 MoviePilot 全局任务运行时不启动或强制替换", () =>
        {
            using var fixture = new ResourceFixture();
            var vm = fixture.Create(null);
            ResourceFixture.Complete(vm.SearchAsync());
            fixture.Transport.QueueRecommendationReplies(Running());

            ResourceFixture.Complete(vm.RecommendAsync());

            Assert.Equal(1, fixture.Transport.RecommendationRequests.Count);
            Assert.Equal("{\"check_only\":true}", fixture.Transport.RecommendationRequests[0].Body);
            Assert.Contains("正在处理另一项 AI 推荐", vm.RecommendationMessage);
            Assert.False(vm.RecommendationIsBusy);
            Assert.Equal(0, fixture.Transport.Writes);
        });

        Test("AI 推荐：全局状态 idle 时才提交新的筛选任务", () =>
        {
            using var fixture = new ResourceFixture();
            var vm = fixture.Create(null);
            ResourceFixture.Complete(vm.SearchAsync());
            fixture.Transport.QueueRecommendationReplies(Idle(), Running(), Completed(1));
            var delays = 0;
            vm.RecommendationDelayAsync = (_, _) => { delays++; return Task.CompletedTask; };

            ResourceFixture.Complete(vm.RecommendAsync());

            Assert.Equal(3, fixture.Transport.RecommendationRequests.Count);
            Assert.Equal("{\"check_only\":true}", fixture.Transport.RecommendationRequests[0].Body);
            Assert.Equal("{\"filtered_indices\":[0,1]}", fixture.Transport.RecommendationRequests[1].Body);
            Assert.Equal("{\"check_only\":true}", fixture.Transport.RecommendationRequests[2].Body);
            Assert.Equal(1, delays);
            Assert.True(vm.Browser.HasRecommendations);
        });

        foreach (var invalidation in new[] { "filter", "search", "connection", "sites", "cancel" })
        {
            Test("AI 推荐：running 期间变更使迟到回执失效 " + invalidation, () =>
            {
                using var fixture = new ResourceFixture();
                var vm = fixture.Create(null);
                ResourceFixture.Complete(vm.SearchAsync());
                fixture.Transport.QueueRecommendationReplies(Idle(), Running(), Completed(0));
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                CancellationToken observedToken = default;
                vm.RecommendationDelayAsync = (_, token) =>
                {
                    observedToken = token;
                    entered.TrySetResult();
                    return release.Task; // Deliberately ignores cancellation so the late-completion guard is exercised.
                };

                var recommending = vm.RecommendAsync();
                entered.Task.GetAwaiter().GetResult();
                switch (invalidation)
                {
                    case "filter": vm.Browser.SelectedEpisode = "E05"; break;
                    case "search": ResourceFixture.Complete(vm.SearchAsync()); break;
                    case "connection": fixture.Settings.MoviePilot.Username = "another-anonymous-fixture"; break;
                    case "sites": vm.SearchSites.UseDefault = false; break;
                    case "cancel": vm.Cancel(); break;
                }
                Assert.True(observedToken.IsCancellationRequested, "使当前输入或连接失效时应取消推荐轮询");
                release.TrySetResult();
                recommending.GetAwaiter().GetResult();
                Assert.Equal(2, fixture.Transport.RecommendationRequests.Count);
                Assert.False(vm.Browser.HasRecommendations, "迟到的完成回执不能覆盖新输入或连接");
                if (invalidation == "search") Assert.Equal(2, fixture.Transport.Reads);
                if (invalidation == "sites") Assert.Equal(2, vm.Resources.Count, "换站点取消推荐时应保留本次结果");
                Assert.Equal(0, fixture.Transport.Writes);
                vm.Dispose();
            });
        }

        foreach (var queued in new[] { false, true })
        {
            Test("AI 推荐：返回重开并重新搜索后，旧" + (queued ? "界面回调" : "服务响应") + "不影响新推荐", () =>
            {
                var settings = new AppSettings();
                settings.MoviePilot.Enabled = true;
                settings.MoviePilot.Url = "https://moviepilot.invalid";
                settings.MoviePilot.Username = "anonymous-fixture";
                settings.MoviePilot.ProtectedPassword = "placeholder";
                var resources = new ResourceTransport(false, "", "exact");
                resources.QueueRecommendationReplies(Idle(), Completed(0), Idle(), Completed(1));
                using var transport = new DelayedRecommendations(resources);
                using var client = new MoviePilotClient(transport);
                using var service = new MoviePilotService(client, new MoviePilotCredentials(new FixtureProtector()), settings);
                ResourceFixture.Complete(service.RefreshAvailabilityAsync());
                Assert.True(service.Available);
                using var vm = new MoviePilotResourceViewModel();
                var launcher = new FixtureLauncher();
                void Open()
                {
                    vm.Attach(service, ResourceFixture.Media, launcher);
                    vm.PrepareSearch();
                    ResourceFixture.Complete(vm.SearchAsync());
                    Assert.Equal(2, vm.Resources.Count);
                }

                Open();
                var oldRows = vm.Resources.ToArray();
                var ui = new PendingCallback();
                var previous = SynchronizationContext.Current;
                Task old;
                try
                {
                    SynchronizationContext.SetSynchronizationContext(ui);
                    old = vm.RecommendAsync();
                }
                finally { SynchronizationContext.SetSynchronizationContext(previous); }
                var first = transport.Submissions.Single();
                // 服务成功但 UI 尚未处理的窗口也要覆盖，否则 Core 的取消检查会提前挡住旧结果。
                if (queued)
                {
                    first.Release.SetResult();
                    ui.Callback.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                }
                vm.Cancel();
                if (!queued) Assert.True(first.Token.IsCancellationRequested, "仍在途的旧推荐请求必须被取消");
                Open();
                var rows = vm.Resources.ToArray();
                Assert.False(rows.Intersect(oldRows).Any());
                var current = vm.RecommendAsync();
                Assert.Equal(2, transport.Submissions.Count);
                var second = transport.Submissions[1];
                try
                {
                    Assert.False(old.IsCompleted);
                    Assert.False(current.IsCompleted);
                    if (!queued) first.Release.SetResult();
                    ui.Callback.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult().Invoke();
                    ResourceFixture.Complete(old);
                    Assert.True(vm.RecommendationIsBusy, "旧推荐收尾不能提前解除新推荐的忙态");
                    Assert.False(vm.CanRequestRecommendation);
                    Assert.Equal("正在生成 AI 推荐…", vm.RecommendationMessage);
                    Assert.True(rows.SequenceEqual(vm.Resources), "旧索引仍然有效，不能套用到重开的同一组资源");
                    Assert.False(vm.Browser.HasRecommendations);
                    Assert.False(second.Token.IsCancellationRequested);
                }
                finally
                {
                    second.Release.SetResult();
                    current.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                }
                Assert.False(vm.RecommendationIsBusy);
                Assert.True(vm.CanRequestRecommendation);
                Assert.True(vm.Browser.RecommendedOnly);
                Assert.Equal("已显示 AI 推荐资源。", vm.RecommendationMessage);
                Assert.Equal("Target.S01E03.1080p", vm.Resources.Single().Title);
                Assert.Equal(2, resources.Reads);
                Assert.Equal(4, resources.RecommendationRequests.Count);
                Assert.Equal(0, resources.Writes);
            });
        }

        Test("AI 推荐：服务端终态后重试带 force 并替换推荐映射", () =>
        {
            using var fixture = new ResourceFixture();
            var vm = fixture.Create(null);
            ResourceFixture.Complete(vm.SearchAsync());
            fixture.Transport.QueueRecommendationReplies(Idle(), Completed(0), Idle(), Completed(1));

            ResourceFixture.Complete(vm.RecommendAsync());
            Assert.True(vm.Browser.RecommendedOnly);
            Assert.Equal("Target.S01E05.1080p", vm.Resources.Single().Title);
            ResourceFixture.Complete(vm.RecommendAsync());

            Assert.Equal(4, fixture.Transport.RecommendationRequests.Count);
            Assert.Equal("{\"check_only\":true}", fixture.Transport.RecommendationRequests[0].Body);
            Assert.Equal("{\"filtered_indices\":[0,1]}", fixture.Transport.RecommendationRequests[1].Body);
            Assert.Equal("{\"check_only\":true}", fixture.Transport.RecommendationRequests[2].Body);
            Assert.Equal("{\"filtered_indices\":[0,1],\"force\":true}", fixture.Transport.RecommendationRequests[3].Body);
            Assert.True(vm.Browser.RecommendedOnly);
            Assert.Equal("Target.S01E03.1080p", vm.Resources.Single().Title);
            Assert.Equal("重新 AI 推荐", vm.RecommendationActionText);
        });

        Test("AI 推荐：check_only 返回 error 后提交 force 重试", () =>
        {
            using var fixture = new ResourceFixture();
            var vm = fixture.Create(null);
            ResourceFixture.Complete(vm.SearchAsync());
            fixture.Transport.QueueRecommendationReplies(Error(), Completed(1));

            ResourceFixture.Complete(vm.RecommendAsync());

            Assert.Equal(2, fixture.Transport.RecommendationRequests.Count);
            Assert.Equal("{\"check_only\":true}", fixture.Transport.RecommendationRequests[0].Body);
            Assert.Equal("{\"filtered_indices\":[0,1],\"force\":true}", fixture.Transport.RecommendationRequests[1].Body);
            Assert.True(vm.Browser.HasRecommendations);
            Assert.True(vm.Browser.RecommendedOnly);
        });

        Test("AI 推荐：筛选变化时集合身份保持且不影响下载状态", () =>
        {
            using var fixture = new ResourceFixture();
            var vm = fixture.Create(null);
            ResourceFixture.Complete(vm.SearchAsync());
            fixture.Transport.QueueRecommendationReplies(Idle(), Completed(0));
            ResourceFixture.Complete(vm.RecommendAsync());
            var collection = vm.Resources;
            var recommended = vm.Resources.Single();
            recommended.State = MoviePilotDownloadState.Done;
            vm.ToggleRecommendedOnly();
            Assert.True(ReferenceEquals(collection, vm.Resources));
            Assert.Equal(MoviePilotDownloadState.Done, recommended.State);
            Assert.Equal(2, vm.Resources.Count);
        });
    }

    private sealed class PendingCallback : SynchronizationContext
    {
        private readonly TaskCompletionSource<Action> _callback = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<Action> Callback => _callback.Task;
        public override void Post(SendOrPostCallback d, object? state) => _callback.SetResult(() => d(state));
    }

    private sealed class FixtureProtector : ISecretProtector
    {
        public string Protect(string text) => throw new AssertionException("不写凭据");
        public string Unprotect(string text) => text == "placeholder" ? text : throw new AssertionException("只允许匿名占位符");
    }

    private sealed class DelayedRecommendations(ResourceTransport resources) : DelegatingHandler(resources)
    {
        internal List<(CancellationToken Token, TaskCompletionSource Release)> Submissions { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("moviepilot.invalid", request.RequestUri!.Host);
            var path = request.RequestUri.AbsolutePath;
            if (request.Method == HttpMethod.Post && path == "/api/v1/login/access-token")
                return new() { Content = new StringContent("{\"access_token\":\"fixture-token\"}", Encoding.UTF8, "application/json") };
            if (request.Method == HttpMethod.Get && path == "/api/v1/dashboard/system")
                return new() { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (path == "/api/v1/search/recommend" && resources.RecommendationRequests[^1].Body.Contains("filtered_indices", StringComparison.Ordinal))
            {
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Submissions.Add((cancellationToken, release));
                await release.Task.ConfigureAwait(false); // 模拟已经发出、取消也不能收回的响应。
            }
            return response;
        }
    }

    private static string Idle() => "{\"success\":true,\"data\":{\"status\":\"idle\"}}";
    private static string Running() => "{\"success\":true,\"data\":{\"status\":\"running\"}}";
    private static string Error() => "{\"success\":false,\"message\":\"anonymous-recommend-error\",\"data\":{\"status\":\"error\"}}";
    private static string Completed(params int[] indices) => JsonSerializer.Serialize(new
    {
        success = true,
        data = new { status = "completed", results = indices }
    });
}
