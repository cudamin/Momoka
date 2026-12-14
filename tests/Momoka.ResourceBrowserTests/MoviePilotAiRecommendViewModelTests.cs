using System.Text.Json;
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

    private static string Idle() => "{\"success\":true,\"data\":{\"status\":\"idle\"}}";
    private static string Running() => "{\"success\":true,\"data\":{\"status\":\"running\"}}";
    private static string Error() => "{\"success\":false,\"message\":\"anonymous-recommend-error\",\"data\":{\"status\":\"error\"}}";
    private static string Completed(params int[] indices) => JsonSerializer.Serialize(new
    {
        success = true,
        data = new { status = "completed", results = indices }
    });
}
