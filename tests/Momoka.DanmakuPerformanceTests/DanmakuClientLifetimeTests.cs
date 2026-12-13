using System.Net;
using System.Reflection;
using System.Text;
using Momoka.Configuration;
using Momoka.Danmaku;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class DanmakuClientLifetimeTests
{
    internal static void Register()
    {
        Test("PERF-05关闭反证：热缓存阻塞后取消/Dispose，退出前保留请求闸门，恢复不抛Disposed", () =>
            CacheDisposalWaitsAsync().GetAwaiter().GetResult());
        Test("PERF-05关闭反证：原样宿主旧加载与被替换加载都排空，取消不逸出异步UI方法", () =>
            SupersededLoadsDrainAsync().GetAwaiter().GetResult());
        Test("PERF-05关闭反证：排队搜索/发送一起取消，新入场拒绝且不增加HTTP", () =>
            AllQueuedWorkDrainsAsync().GetAwaiter().GetResult());
        foreach (var filtered in new[] { false, true })
            foreach (var cancelFirst in new[] { false, true })
                Test($"DM-006：两阶段搜索完整排空，筛选 {filtered}，调用者先取消 {cancelFirst}", () =>
                    MetadataSearchDrainsAsync(filtered, cancelFirst).GetAwaiter().GetResult());
    }

    private static async Task MetadataSearchDrainsAsync(bool filtered, bool cancelFirst)
    {
        var settings = new AppSettings
        {
            Danmaku = new()
            {
                Enabled = true,
                Source = DanmakuSourceMode.DanmuApi,
                DanmuApiBaseUrl = "https://danmu.fixture.invalid/"
            }
        };
        using var transport = new MetadataTransport();
        await using var client = new DandanPlayClient(settings,
            Path.Combine(Program.OutputRoot, "metadata-" + Guid.NewGuid().ToString("N")), transport);
        using var cancellation = new CancellationTokenSource();
        var search = client.SearchAsync("Anonymous show", "2", filtered ? 2 : null, filtered ? new DanmakuAirDate(2024) : null,
            DanmakuSource.DanmuApi, cancellation.Token);
        try
        {
            await transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            if (cancelFirst) cancellation.Cancel();
            var shutdown = client.ShutdownAsync();
            var repeated = client.ShutdownAsync();
            await CancelledAsync(client.SearchAsync("Another show", null, DanmakuSource.DanmuApi));
            await CancelledAsync(client.SearchByTmdbAsync(new(1, false), null));
            // ShutdownAsync 异步传播取消。让第二个请求先收到信号，再检查关闭仍在等待它退出。
            await transport.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(shutdown.IsCompleted, "元数据响应未退出时关闭必须等待");
            var requestsBeforeRelease = transport.Requests;
            transport.Release.TrySetResult();
            Exception? outcome = null;
            try { await search.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (Exception error) { outcome = error; }
            await shutdown.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(ReferenceEquals(shutdown, repeated), "重复关闭复用同一任务");
            Assert.True(outcome is OperationCanceledException, $"原搜索应以取消结束，实际 {outcome?.GetType().Name ?? "成功"}");
            Assert.Equal(2, requestsBeforeRelease, "关闭后拒绝新搜索，不发额外 HTTP");
            Assert.Equal(2, transport.Requests);
            await CancelledAsync(client.SearchAsync("Another show", null, DanmakuSource.DanmuApi));
        }
        finally
        {
            transport.Release.TrySetResult();
            // 失败反证也必须放开替身并收回搜索任务，原错误由上面的行为断言报告。
            try { await search.WaitAsync(TimeSpan.FromSeconds(3)); } catch (Exception) { }
            await client.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    private sealed class MetadataTransport : HttpMessageHandler
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource CancellationObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            if (request.RequestUri!.AbsolutePath.EndsWith("/search/anime", StringComparison.Ordinal))
            {
                using var registration = token.Register(() => CancellationObserved.TrySetResult());
                Entered.TrySetResult();
                await Release.Task.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return Json("""{"animes":[{"animeId":1,"startDate":"2024-01-01"}]}""");
            }
            return Json("""{"animes":[{"animeId":1,"animeTitle":"Anonymous show","episodes":[{"episodeId":10,"episodeTitle":"第2集"}]}]}""");
        }

        private static HttpResponseMessage Json(string value) => new(HttpStatusCode.OK)
        { Content = new StringContent(value, Encoding.UTF8, "application/json") };
    }

    private static async Task CacheDisposalWaitsAsync()
    {
        using var f = new DanmakuFixture(DanmakuFixture.Body(40000, 300));
        await f.WarmAsync();
        f.Transport.Forbid = true;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        f.CacheReadHook = () =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(6))) throw new AssertionException("未放开缓存文件读取边界");
        };
        var reading = f.Client.GetCommentsAsync(7, true, cancellation.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            cancellation.Cancel();
            f.Client.Dispose();
            var shutdown = f.Client.ShutdownAsync();
            Assert.False(shutdown.IsCompleted, "关闭不能释放仍由后台finally拥有的HTTP/semaphore");
            Assert.True(ReferenceEquals(shutdown, f.Client.ShutdownAsync()));
            var gate = (SemaphoreSlim)typeof(DandanPlayClient).GetField("_requests", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(f.Client)!;
            Assert.Equal(0, gate.CurrentCount, "在途读取仍持有未释放的实际请求闸门");
            release.Set();
            await CancelledAsync(reading);
            await shutdown.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(1, f.Transport.Requests, "热缓存关闭没有额外HTTP");
            await CancelledAsync(f.Client.GetCommentsAsync(7, true));
        }
        finally
        {
            release.Set();
            try { await reading; } catch (OperationCanceledException) { }
            await f.Client.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    private static async Task SupersededLoadsDrainAsync()
    {
        using var f = new DanmakuFixture(DanmakuFixture.Body(50));
        await f.WarmAsync();
        f.Transport.Forbid = true;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        f.CacheReadHook = () =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(6))) throw new AssertionException("旧宿主缓存读边界未放开");
        };
        using var model = new PlayerViewModel(f.Client, f.Settings);
        var old = model.LoadDanmakuAsync(new DandanPlayEpisode(7, "fixture", "old"));
        Task? next = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            next = model.LoadDanmakuAsync(new DandanPlayEpisode(7, "fixture", "next"));
            model.Dispose();
            f.Client.Dispose();
            var shutdown = f.Client.ShutdownAsync();
            Assert.False(shutdown.IsCompleted, "新任务取消不能让旧读取提前释放gate");
            release.Set();
            await Task.WhenAll(old, next).WaitAsync(TimeSpan.FromSeconds(3));
            await shutdown.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(0, model.Pushes);
            Assert.Equal(0, model.Applied.Count);
            Assert.Equal(1, f.Transport.Requests);
        }
        finally
        {
            release.Set();
            await old.WaitAsync(TimeSpan.FromSeconds(3));
            if (next is not null) await next.WaitAsync(TimeSpan.FromSeconds(3));
            await f.Client.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    private static async Task AllQueuedWorkDrainsAsync()
    {
        using var f = new DanmakuFixture(DanmakuFixture.Body(10));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Credentials.BeforeReturn = async _ => { entered.TrySetResult(); await release.Task; };
        var read = f.Client.GetCommentsAsync(7, true);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var search = f.Client.SearchAsync("fixture", null);
            var send = f.Client.SendCommentAsync(7, 1, "fixture", CancellationToken.None);
            var shutdown = f.Client.ShutdownAsync();
            Assert.False(shutdown.IsCompleted);
            await CancelledAsync(search);
            await CancelledAsync(send);
            release.TrySetResult();
            await CancelledAsync(read);
            await shutdown.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(0, f.Transport.Requests, "关停前queued/read未派发HTTP");
            await CancelledAsync(f.Client.SearchAsync("fixture", null));
            await CancelledAsync(f.Client.SendCommentAsync(7, 1, "fixture"));
            Assert.Equal(0, f.Transport.Requests);
        }
        finally
        {
            release.TrySetResult();
            try { await read; } catch (OperationCanceledException) { }
            await f.Client.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    private static async Task CancelledAsync(Task task)
    {
        try { await task.WaitAsync(TimeSpan.FromSeconds(3)); throw new AssertionException("应保留正常取消"); }
        catch (OperationCanceledException) { }
    }
}
