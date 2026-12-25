using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class SearchProgressTests
{
    internal static void Register()
    {
        foreach (var catalogue in new[] { false, true })
        {
            Test("精确搜索：断线只在界面线程通知推荐状态 catalogue=" + catalogue, () =>
            {
                using var context = new PumpContext();
                using var fixture = new SiteFixture();
                using var vm = new MoviePilotResourceViewModel();
                context.AttachPanel(vm, fixture.Service);
                vm.PrepareSearch();
                using var draft = vm.SearchSites.CreateDraft();
                var ui = Environment.CurrentManagedThreadId;
                var background = new ConcurrentQueue<string?>();
                var updates = 0;
                vm.PropertyChanged += (_, e) =>
                {
                    if (Environment.CurrentManagedThreadId != ui) background.Enqueue(e.PropertyName);
                    if (e.PropertyName == nameof(vm.RecommendationVisibility)) updates++;
                };
                var pending = HoldRequest(fixture, catalogue);
                var search = catalogue ? draft.ReloadAsync() : vm.SearchAsync();
                Assert.False(search.IsCompleted);
                FailRequest(pending, catalogue);
                context.Finish(search);
                Assert.False(fixture.Service.Available);
                Assert.True(catalogue ? draft.NoticeOpen : vm.NoticeOpen);
                Assert.Equal(0, background.Count);
                Assert.Equal(1, context.Dispatched, "后台断线必须由面板提供的队列派发一次");
                if (catalogue) Assert.Equal(1, updates, "断线只需刷新一轮宿主状态");
            });

            Test("关键词搜索：断线后复用同词面板，提示手动重试且保留成功结果 catalogue=" + catalogue, () =>
            {
                var language = UiText.Language;
                try
                {
                    UiText.Language = catalogue ? UiLanguages.English : UiLanguages.Chinese;
                    using var context = new PumpContext();
                    using var fixture = new SiteFixture();
                    if (catalogue) fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
                    using var vm = new MoviePilotVersionsViewModel();
                    var cache = new MoviePilotResourceSearchCache();
                    vm.Attach(fixture.Service, new FixtureLauncher());
                    vm.UseCache(cache);
                    // 与搜索页一样，连接变化先排队收起来源，恢复后复用原面板。
                    fixture.Service.AvailabilityChanged += (_, _) => context.Post(_ =>
                    {
                        if (!fixture.Service.Available) vm.Cancel();
                        else { vm.ResumeDiagnostics(); vm.SearchSites.ReloadPreference(); }
                    }, null);
                    var pending = HoldRequest(fixture, catalogue);
                    var search = vm.SearchAsync("Target");
                    Assert.False(search.IsCompleted);
                    FailRequest(pending, catalogue);
                    context.Finish(search);
                    Assert.False(fixture.Service.Available);
                    var before = fixture.Transport.Requests.Count;
                    context.Finish(fixture.Service.RefreshAvailabilityAsync());
                    Assert.True(fixture.Service.Available);
                    Assert.True(vm.IsReady && vm.ShowEmptyNotice && !vm.NoticeOpen && !vm.Busy);
                    Assert.Equal(catalogue ? "The previous search didn’t finish. Press Enter or click Search to try again."
                        : "上次搜索没有完成，按回车或点击搜索图标重新搜索", vm.EmptyNotice);
                    Assert.Equal(vm.EmptyNotice, cache.Match(fixture.Service.ConnectionStamp, "Target")?.EmptyNotice);
                    Assert.Equal(before + 1, fixture.Transport.Requests.Count, "重连只检查服务可用性");
                    fixture.Transport.PendingCatalogue = null;
                    fixture.Transport.FailSearch = false;
                    fixture.Transport.StreamReply = null;
                    fixture.Transport.SearchResults = "[" + SearchSitePreferenceTests.Result("重试", "站点乙") + "]";
                    context.Finish(vm.SearchAsync("Target"));
                    vm.Cancel();
                    vm.ResumeDiagnostics();
                    vm.SearchSites.ReloadPreference();
                    Assert.False(vm.ShowEmptyNotice || vm.NoticeOpen || vm.Busy);
                    Assert.Equal("重试", vm.Versions.Single().Title);
                }
                finally { UiText.Language = language; }
            });
        }
        foreach (var (term, hasResults) in new[] { ("Target", false), ("Target", true), ("Other", false) })
        {
            Test($"关键词搜索：取消时不借用别的页面的结果提示 {term} results={hasResults}", () =>
            {
                using var context = new PumpContext();
                using var fixture = new SiteFixture();
                var cache = new MoviePilotResourceSearchCache();
                using var first = new MoviePilotVersionsViewModel();
                first.Attach(fixture.Service, new FixtureLauncher());
                first.UseCache(cache);
                var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                fixture.Transport.StreamReply = (_, _) => pending.Task;
                var old = first.SearchAsync("Target");
                Assert.True(first.Busy && !old.IsCompleted);
                var interrupted = cache.Match(fixture.Service.ConnectionStamp, "Target")!.EmptyNotice;

                using var second = new MoviePilotVersionsViewModel();
                second.Attach(fixture.Service, new FixtureLauncher());
                second.UseCache(cache);
                fixture.Transport.StreamReply = null;
                fixture.Transport.SearchResults = hasResults ? "[" + SearchSitePreferenceTests.Result("新批次", "站点乙") + "]" : "[]";
                context.Finish(second.SearchAsync(term));
                Assert.True(!second.Busy && !second.NoticeOpen && second.IsReady);
                Assert.Equal(hasResults, second.Browser.HasResults);
                var saved = cache.Match(fixture.Service.ConnectionStamp, term);
                Assert.NotNull(saved);
                var before = (cache.Revision, fixture.Transport.StreamReads, fixture.Transport.Requests.Count);

                first.Cancel();
                pending.SetResult(Stream("{\"type\":\"done\",\"items\":[]}"));
                context.Finish(old);
                first.ResumeDiagnostics();
                first.SearchSites.ReloadPreference();
                Assert.True(first.IsReady && !first.Busy && !first.NoticeOpen && first.ShowEmptyNotice);
                Assert.Equal(interrupted, first.EmptyNotice);
                Assert.True(ReferenceEquals(saved, cache.Match(fixture.Service.ConnectionStamp, term)));
                Assert.Equal(before, (cache.Revision, fixture.Transport.StreamReads, fixture.Transport.Requests.Count));
            });
        }

        Test("精确搜索：断线通知排队后关闭再挂接相同服务，旧回调不能更新新面板", () =>
        {
            using var context = new PumpContext();
            using var fixture = new SiteFixture();
            using var vm = new MoviePilotResourceViewModel();
            context.AttachPanel(vm, fixture.Service);
            using var signalled = new ManualResetEventSlim();
            fixture.Service.AvailabilityChanged += (_, _) => signalled.Set();
            var updates = 0;
            vm.PropertyChanged += (_, _) => updates++;
            using var draft = vm.SearchSites.CreateDraft();
            var pending = HoldRequest(fixture, true);
            var search = draft.ReloadAsync();
            FailRequest(pending, true);
            Assert.True(signalled.Wait(TimeSpan.FromSeconds(5)), "未收到后台断线通知");
            Assert.Equal(0, updates, "队列尚未执行，不能在后台直接刷新绑定");
            Assert.Equal(1, context.Dispatched, "必须先排入旧面板的断线回调");
            vm.Cancel();
            context.AttachPanel(vm, fixture.Service);
            vm.PrepareSearch();
            updates = 0;
            context.Finish(search);
            Assert.Equal(1, context.Delivered, "旧通知尚未出队，无法验证重新挂接后的归属");
            Assert.Equal(0, updates);
        });
        foreach (var precise in new[] { false, true })
        {
            Test("进度流：实际关键词/精确搜索接最终快照 precise=" + precise, () =>
            {
                using var context = new PumpContext();
                using var fixture = new SiteFixture();
                fixture.Transport.StreamReply = (request, _) =>
                {
                    Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
                    Assert.DoesNotContain("anonymous-token", request.RequestUri!.AbsoluteUri);
                    Assert.Contains(precise ? "/search/media/42/stream?" : "/search/title/stream?", request.RequestUri.AbsoluteUri);
                    return Task.FromResult(Stream("{\"type\":\"progress\",\"value\":54,\"text\":\"已完成 9 / 15 个搜索来源\"}",
                        "{\"type\":\"append\",\"items\":[{\"torrent_info\":{\"title\":\"unverified\"}}]}",
                        "{\"type\":\"replace\",\"items\":[{\"torrent_info\":{\"title\":\"final\"}}]}",
                        "{\"type\":\"done\",\"total_items\":1}"));
                };
                if (precise)
                {
                    using var vm = new MoviePilotResourceViewModel();
                    vm.Attach(fixture.Service, ResourceFixture.Media, new FixtureLauncher());
                    context.Finish(vm.SearchAsync());
                    Assert.Equal("final", vm.Resources.Single().Title);
                    Assert.False(vm.SearchProgress.IsActive);
                }
                else
                {
                    using var vm = new MoviePilotVersionsViewModel();
                    vm.Attach(fixture.Service, new FixtureLauncher());
                    context.Finish(vm.SearchAsync("Target"));
                    Assert.Equal("final", vm.Versions.Single().Title);
                    Assert.False(vm.SearchProgress.IsActive);
                }
                Assert.Equal(1, fixture.Transport.StreamReads);
                Assert.Equal(0, fixture.Transport.Requests.Count);
            });
        }
        foreach (var events in new[]
        {
            new[] { "{\"type\":\"replace\",\"replace_batch\":true,\"batch_index\":0,\"batch_count\":2,\"total_items\":2,\"items\":[{}]}", "{\"type\":\"done\",\"items\":[]}" },
            new[] { "{\"type\":\"append\",\"items\":[{}]}" },
            new[] { "{\"type\":\"done\",\"items\":[{}],\"total_items\":2}" },
            new[] { "{\"type\":\"error\",\"message\":\"来源搜索失败\"}" },
            new[] { "not-json" }
        })
        {
            Test("进度流：不完整/错误不发布结果且不重搜 " + events[0], () =>
            {
                using var context = new PumpContext();
                using var fixture = new SiteFixture();
                fixture.Transport.StreamReply = (_, _) => Task.FromResult(Stream(events));
                using var vm = new MoviePilotVersionsViewModel();
                vm.Attach(fixture.Service, new FixtureLauncher());
                context.Finish(vm.SearchAsync("Target"));
                Assert.True(vm.NoticeOpen);
                Assert.Equal(0, vm.Versions.Count);
                Assert.False(vm.Busy);
                Assert.False(vm.SearchProgress.IsActive);
                Assert.Equal(0, fixture.Transport.Requests.Count, "断流不可悄悄重放搜索");
            });
        }
        Test("进度流：有序完整批次只提交最终数据", () =>
        {
            using var context = new PumpContext();
            using var fixture = new SiteFixture();
            fixture.Transport.StreamReply = (_, _) => Task.FromResult(Stream(
                "{\"type\":\"replace\",\"replace_batch\":true,\"batch_index\":0,\"batch_count\":2,\"total_items\":2,\"items\":[{\"torrent_info\":{\"title\":\"one\"}}]}",
                "{\"type\":\"append\",\"replace_batch\":true,\"batch_index\":1,\"batch_count\":2,\"total_items\":2,\"items\":[{\"torrent_info\":{\"title\":\"two\"}}]}",
                "{\"type\":\"done\",\"total_items\":2}"));
            using var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            context.Finish(vm.SearchAsync("Target"));
            Assert.Equal(2, vm.Versions.Count);
            Assert.False(vm.NoticeOpen);
        });
        foreach (var code in new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed, HttpStatusCode.NotImplemented })
        {
            Test("进度流：旧服务端明确不支持才退回普通搜索 " + code, () =>
            {
                using var context = new PumpContext();
                using var fixture = new SiteFixture();
                fixture.Transport.StreamReply = (_, _) => Task.FromResult(new HttpResponseMessage(code));
                using var vm = new MoviePilotVersionsViewModel();
                vm.Attach(fixture.Service, new FixtureLauncher());
                context.Finish(vm.SearchAsync("Target"));
                Assert.Equal(1, fixture.Transport.StreamReads);
                Assert.Equal(1, fixture.Transport.Requests.Count);
                Assert.False(vm.NoticeOpen);
            });
        }
        Test("进度：比例边界、排队旧回调、结束与新搜索隔离", () =>
        {
            using var context = new PumpContext();
            var vm = new MoviePilotSearchProgressViewModel();
            var first = vm.Start("标题：A", 2011, () => true);
            first.Report(new(53.2, "已完成 9 / 15 个搜索来源"));
            context.Drain();
            Assert.Equal(54d, vm.Value); Assert.Equal("54%", vm.PercentText); Assert.False(vm.IsIndeterminate);
            first.Report(new(90, "旧回调"));
            vm.Stop();
            var second = vm.Start("标题：B", null, () => true);
            context.Drain();
            Assert.Equal(0d, vm.Value); Assert.True(vm.IsIndeterminate); Assert.DoesNotContain("旧回调", vm.Status);
            second.Report(new(101, "边界")); context.Drain(); Assert.Equal(100d, vm.Value);
            second.Report(new(double.NaN, "未知")); context.Drain(); Assert.True(vm.IsIndeterminate);
            vm.Stop(); second.Report(new(44, "迟到")); context.Drain(); Assert.False(vm.IsActive);
        });
        Test("进度流：UTF8跨块、多行data和心跳不丢事件", () =>
        {
            using var context = new PumpContext();
            using var fixture = new SiteFixture();
            fixture.Transport.StreamReply = (_, _) =>
            {
                var bytes = Encoding.UTF8.GetBytes(": heartbeat\r\n\r\ndata: {\"type\":\"done\",\r\ndata: \"items\":[{\"torrent_info\":{\"title\":\"中文资源\"}}],\"total_items\":1}\r\n\r\n");
                var content = new StreamContent(new SplitStream(bytes));
                content.Headers.ContentType = new("text/event-stream");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            };
            using var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            context.Finish(vm.SearchAsync("中文资源"));
            Assert.Equal("中文资源", vm.Versions.Single().Title);
            Assert.False(vm.NoticeOpen);
        });
        foreach (var status in new[] { HttpStatusCode.Forbidden, HttpStatusCode.InternalServerError })
        {
            Test("进度流：权限或服务器错误不退回重搜 " + status, () =>
            {
                using var context = new PumpContext();
                using var fixture = new SiteFixture();
                fixture.Transport.StreamReply = (_, _) => Task.FromResult(new HttpResponseMessage(status)
                { Content = new StringContent("{\"message\":\"服务器明确拒绝\"}", Encoding.UTF8, "application/json") });
                using var vm = new MoviePilotVersionsViewModel();
                vm.Attach(fixture.Service, new FixtureLauncher());
                context.Finish(vm.SearchAsync("Target"));
                Assert.True(vm.NoticeOpen);
                Assert.Equal(1, fixture.Transport.StreamReads);
                Assert.Equal(0, fixture.Transport.Requests.Count);
            });
        }
        foreach (var cancel in new[] { "leave", "sites", "keyword" })
        {
            Test("进度：实际VM取消与迟到响应 " + cancel, () =>
            {
                using var context = new PumpContext();
                using var fixture = new SiteFixture();
                var pending = new TaskCompletionSource<HttpResponseMessage>();
                fixture.Transport.StreamReply = (_, _) => pending.Task;
                using var vm = new MoviePilotVersionsViewModel();
                vm.Attach(fixture.Service, new FixtureLauncher());
                var old = vm.SearchAsync("old");
                Assert.True(vm.SearchProgress.IsActive);
                if (cancel == "sites") vm.SearchSites.UseDefault = false;
                else if (cancel == "leave") vm.Cancel();
                else
                {
                    fixture.Transport.StreamReply = (_, _) => Task.FromResult(Stream("{\"type\":\"done\",\"items\":[]}"));
                    context.Finish(vm.SearchAsync("new"));
                }
                pending.SetResult(Stream("{\"type\":\"progress\",\"value\":75,\"text\":\"旧进度\"}", "{\"type\":\"done\",\"items\":[]}"));
                context.Finish(old);
                Assert.False(vm.SearchProgress.IsActive); Assert.False(vm.Busy);
                Assert.DoesNotContain("旧进度", vm.SearchProgress.Status);
            });
        }
    }

    private static TaskCompletionSource<HttpResponseMessage> HoldRequest(SiteFixture fixture, bool catalogue)
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (catalogue) fixture.Transport.PendingCatalogue = pending;
        else
        {
            fixture.Transport.StreamReply = (_, _) => pending.Task;
            fixture.Transport.FailSearch = true;
        }
        return pending;
    }

    private static void FailRequest(TaskCompletionSource<HttpResponseMessage> pending, bool catalogue) =>
        pending.SetResult(new(catalogue ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NotFound)
        { Content = new StringContent("{}") });

    private static HttpResponseMessage Stream(params string[] events) => new(HttpStatusCode.OK)
    { Content = new StringContent(string.Concat(events.Select(value => "data: " + value + "\n\n")), Encoding.UTF8, "text/event-stream") };

    private sealed class SplitStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 1)], cancellationToken);
    }

    private sealed class PumpContext : SynchronizationContext, IDisposable
    {
        private readonly SynchronizationContext? _previous = Current;
        private readonly ConcurrentQueue<Action> _queue = new();
        private readonly int _ui = Environment.CurrentManagedThreadId;
        private int _dispatched;
        internal int Dispatched => Volatile.Read(ref _dispatched);
        internal int Delivered { get; private set; }
        public PumpContext() => SetSynchronizationContext(this);
        internal void AttachPanel(MoviePilotResourceViewModel vm, MoviePilotService service)
        {
            // 控件有自己的队列。即使接线时线程没有环境上下文，后台通知也必须交回此队列。
            var previous = Current;
            SetSynchronizationContext(null);
            try { vm.Attach(service, ResourceFixture.Media, new FixtureLauncher(), dispatch: Run); }
            finally { SetSynchronizationContext(previous); }
        }
        private void Run(Action action)
        {
            if (Environment.CurrentManagedThreadId == _ui) { action(); return; }
            _queue.Enqueue(() => { Delivered++; action(); });
            Interlocked.Increment(ref _dispatched);
        }
        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue(() => d(state));
        internal void Drain() { while (_queue.TryDequeue(out var action)) action(); }
        internal void Finish(Task task)
        {
            var until = DateTime.UtcNow.AddSeconds(5);
            while (!task.IsCompleted && DateTime.UtcNow < until) { Drain(); Thread.Sleep(1); }
            Assert.True(task.IsCompleted, "搜索任务超时");
            Drain(); ResourceFixture.Complete(task);
        }
        public void Dispose() => SetSynchronizationContext(_previous);
    }
}
