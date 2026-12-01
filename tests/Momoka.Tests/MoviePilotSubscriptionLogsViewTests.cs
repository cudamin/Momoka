using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using Momoka.Configuration;
using Momoka.MoviePilot;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MoviePilotSubscriptionLogsViewTests
{
    internal static void Register(Assembly shell)
    {
        Test("MoviePilot 日志 VM：关闭后取消实时读取且排队日志不回填", () =>
        {
            using var ui = new LogQueue();
            using var fixture = new Fixture(shell);
            var body = fixture.Transport.Queue("old queued log");
            var loading = fixture.InvokeTask("LoadAsync");
            var stream = fixture.StreamTask;
            Assert.True(body.ReadToken.CanBeCanceled);
            Assert.True(ui.Pending > 0, "保留尚未派发的连接和日志回调");
            fixture.Cancel();
            Assert.True(body.ReadToken.IsCancellationRequested);
            body.Release();
            ui.Finish(loading);
            ui.Finish(stream);
            Assert.Equal("", fixture.Get<string>("LogText"));
            Assert.False(fixture.Get<bool>("Busy"));
            Assert.False(fixture.Get<bool>("NoticeOpen"), "正常关闭不能显示读取失败");
            ui.Finish(fixture.InvokeTask("LoadAsync"));
            Assert.Equal(1, fixture.Transport.LogReads, "关闭后直接重载不能再次发送请求");
        });

        Test("MoviePilot 日志 VM：刷新旧流迟到结束不能清理新流状态", () =>
        {
            using var ui = new LogQueue();
            using var fixture = new Fixture(shell);
            var oldBody = fixture.Transport.Queue("old log");
            ui.Finish(fixture.InvokeTask("LoadAsync"));
            Assert.Contains("old log", fixture.Get<string>("LogText"));
            var oldStream = fixture.StreamTask;
            var refresh = fixture.InvokeTask("RefreshAsync");
            Assert.True(oldBody.ReadToken.IsCancellationRequested);

            var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var newBody = fixture.Transport.Queue("new log", response);
            var loading = fixture.InvokeTask("LoadAsync");
            Assert.True(fixture.Get<bool>("Busy"));
            var newStream = fixture.StreamTask;
            oldBody.Release();
            ui.Finish(oldStream);
            ui.Finish(refresh);
            Assert.True(fixture.Get<bool>("Busy"), "旧流 finally 不能结束新连接的加载状态");
            Assert.False(fixture.Get<bool>("IsReady"));
            Assert.True(ReferenceEquals(newStream, fixture.StreamTask), "旧流不能清掉新流归属");

            response.SetResult(LogTransport.Response(newBody));
            ui.Finish(loading);
            Assert.Contains("new log", fixture.Get<string>("LogText"));
            Assert.DoesNotContain("old log", fixture.Get<string>("LogText"));
            Assert.False(newStream.IsCompleted, "新流应继续接收日志");
            Assert.Equal(2, fixture.Transport.LogReads, "刷新等待期间不能重复启动第三条流");
            fixture.Cancel();
            newBody.Release();
            ui.Finish(newStream);
        });

        Test("MoviePilot 日志 VM：连接变化拒绝旧回调并随弹窗取消清空", () =>
        {
            using var ui = new LogQueue();
            using var fixture = new Fixture(shell);
            var body = fixture.Transport.Queue("old connection log");
            var loading = fixture.InvokeTask("LoadAsync");
            var stream = fixture.StreamTask;
            fixture.Settings.MoviePilot.Username = "another-anonymous-user";
            Assert.False(fixture.Get<bool>("OwnsCurrentConnection"));
            ui.Drain();
            Assert.Equal("", fixture.Get<string>("LogText"), "连接变化后已排队的旧日志不得进入显示模型");
            ui.Finish(fixture.InvokeTask("LoadAsync"));
            Assert.Equal(1, fixture.Transport.LogReads);
            fixture.Cancel(); // The dialog invalidates this VM when its owner or connection changes.
            Assert.True(body.ReadToken.IsCancellationRequested);
            body.Release();
            ui.Finish(loading);
            ui.Finish(stream);
            Assert.Equal("", fixture.Get<string>("LogText"));
            Assert.False(fixture.Get<bool>("NoticeOpen"));
        });
    }

    private sealed class Fixture : IDisposable
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly object _vm;
        internal AppSettings Settings { get; } = new();
        internal LogTransport Transport { get; } = new();
        private readonly MoviePilotService _service;

        internal Fixture(Assembly shell)
        {
            Settings.MoviePilot.Enabled = true;
            Settings.MoviePilot.Url = "https://fixture.invalid:3001";
            Settings.MoviePilot.Username = "fixture";
            var credentials = new MoviePilotCredentials(PassthroughSecretProtector.Instance);
            credentials.SetPassword(Settings.MoviePilot, "fixture-password");
            _service = new(new MoviePilotClient(Transport), credentials, Settings);
            var subscription = _service.SubscriptionsAsync(CancellationToken.None).GetAwaiter().GetResult().Single();
            _vm = Activator.CreateInstance(shell.GetType("Momoka.Shell.ViewModels.MoviePilotSubscriptionLogsViewModel", true)!)!;
            Invoke("Attach", _service, subscription, (Func<bool>)(() => true));
        }

        internal Task StreamTask => (Task)_vm.GetType().GetField("_streamTask", Members)!.GetValue(_vm)!;
        internal T Get<T>(string name) => (T)_vm.GetType().GetProperty(name, Members)!.GetValue(_vm)!;
        internal Task InvokeTask(string name) => (Task)Invoke(name)!;
        private object? Invoke(string name, params object?[] args)
        {
            try { return _vm.GetType().GetMethod(name, Members)!.Invoke(_vm, args); }
            catch (TargetInvocationException error) when (error.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                throw;
            }
        }
        internal void Cancel() => Invoke("Cancel");
        public void Dispose()
        {
            Invoke("Dispose");
            Transport.ReleaseAll();
            _service.Dispose();
            Transport.Dispose();
        }
    }

    private sealed class LogTransport : HttpMessageHandler
    {
        private readonly Queue<(GatedLog Body, TaskCompletionSource<HttpResponseMessage>? Response)> _pending = new();
        private readonly List<GatedLog> _bodies = [];
        internal int LogReads { get; private set; }
        internal GatedLog Queue(string text, TaskCompletionSource<HttpResponseMessage>? response = null)
        {
            var body = new GatedLog(text);
            _pending.Enqueue((body, response));
            _bodies.Add(body);
            return body;
        }
        internal void ReleaseAll() { foreach (var body in _bodies) body.Release(); }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/login/access-token", StringComparison.Ordinal))
                return Json("{\"access_token\":\"anonymous-log-vm-token\",\"super_user\":true,\"user_name\":\"fixture\"}");
            if (path.EndsWith("/subscribe/", StringComparison.Ordinal))
                return Json("[{\"id\":12,\"name\":\"匿名订阅\",\"type\":\"电视剧\",\"media_source\":\"themoviedb\",\"media_id\":\"42\",\"season\":1}]");
            if (path.EndsWith("/dashboard/system", StringComparison.Ordinal)) return Json("{}");
            Assert.True(path.EndsWith("/subscribe/12/logs", StringComparison.Ordinal), "只允许匿名日志路由");
            Assert.Equal(HttpMethod.Get, request.Method);
            LogReads++;
            var pending = _pending.Dequeue();
            return pending.Response?.Task ?? Task.FromResult(Response(pending.Body));
        }
        private static Task<HttpResponseMessage> Json(string text) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(text, Encoding.UTF8, "application/json") });
        internal static HttpResponseMessage Response(GatedLog body)
        {
            var content = new StreamContent(body);
            content.Headers.ContentType = new("text/event-stream");
            return new(HttpStatusCode.OK) { Content = content };
        }
    }

    private sealed class GatedLog(string text) : MemoryStream(Encoding.UTF8.GetBytes("data: " + text + "\n\n"))
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken ReadToken { get; private set; }
        internal void Release() => _release.TrySetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadToken = cancellationToken;
            if (Position < Length) return await base.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            await _release.Task.ConfigureAwait(false); // Let the old transport finish after a replacement request starts.
            return 0;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        protected override void Dispose(bool disposing) { if (disposing) Release(); base.Dispose(disposing); }
    }

    private sealed class LogQueue : SynchronizationContext, IDisposable
    {
        private readonly SynchronizationContext? _previous = Current;
        private readonly ConcurrentQueue<Action> _queue = new();
        internal LogQueue() => SetSynchronizationContext(this);
        internal int Pending => _queue.Count;
        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue(() => d(state));
        internal void Drain() { while (_queue.TryDequeue(out var callback)) callback(); }
        internal void Finish(Task task)
        {
            var timer = Stopwatch.StartNew();
            while (!task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(5)) { Drain(); Thread.Sleep(1); }
            Assert.True(task.IsCompleted, "日志生命周期任务未按预期完成");
            task.GetAwaiter().GetResult();
            Drain();
        }
        public void Dispose() => SetSynchronizationContext(_previous);
    }
}
