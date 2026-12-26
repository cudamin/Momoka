using Momoka.Diagnostics;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class StoreTrailerWebTests
{
    internal static void Register()
    {
        StoreTrailerScrollProbeTests.Register();
        Test("网页预告：嵌入走 www.youtube.com，登录 Cookie 才会随嵌入带上", () =>
        {
            var html = StoreTrailerDocument.Build("Abc_123-xyz");
            Assert.Contains("https://www.youtube.com/embed/Abc_123-xyz", html);
            Assert.DoesNotContain("youtube-nocookie.com", html);
        });
        Test("网页预告：共享配置的登录态只按 Google 会话 Cookie 名字判定", () =>
        {
            using var anonymous = new Fixture();
            Assert.False(anonymous.Preview.HasSession);
            using var signedIn = new Fixture(signedIn: true);
            Assert.True(signedIn.Preview.HasSession);
        });
        Test("网页字幕：生产消息解析保留两轨名称、选轨和通知", () =>
        {
            using var fixture = new Fixture();
            var changes = 0;
            fixture.Preview.CaptionsChanged += () => changes++;
            fixture.Core.RaiseMessage("captions:" + Captions("en"));
            Assert.Equal(1, changes);
            Assert.True(fixture.Preview.Captions.Select(track => (track.Language, track.Name))
                .SequenceEqual(new[] { ("zh", "匿名中文"), ("en", "Anonymous English") }));
            Assert.Equal("en", fixture.Preview.SelectedCaption);
        });
        Test("网页字幕：坏JSON和过大消息不覆盖已解析轨道", () =>
        {
            using var fixture = new Fixture();
            fixture.Core.RaiseMessage("captions:" + Captions("zh"));
            var changes = 0;
            fixture.Preview.CaptionsChanged += () => changes++;
            fixture.Core.RaiseMessage("captions:{");
            fixture.Core.RaiseMessage("captions:" + new string(' ', 16385));
            Assert.Equal(0, changes);
            Assert.Equal("zh", fixture.Preview.SelectedCaption);
            Assert.Equal(2, fixture.Preview.Captions.Count);
        });
        Test("网页字幕：空语言与重复轨拒绝，名称缺失回到语言码", () =>
        {
            using var fixture = new Fixture();
            fixture.Core.RaiseMessage("""captions:{"language":"","tracks":[null,{}, {"language":""},{"language":"zh"},{"language":"zh","name":"重复"},{"language":"en","name":"English"}]}""");
            Assert.Null(fixture.Preview.SelectedCaption);
            Assert.True(fixture.Preview.Captions.Select(track => (track.Language, track.Name))
                .SequenceEqual(new[] { ("zh", "zh"), ("en", "English") }));
        });
        Test("网页字幕：选择与关闭走生产WebMessage队列，回读才发轨道通知", () =>
        {
            using var fixture = new Fixture();
            fixture.Core.RaiseMessage("captions:" + Captions(""));
            var changes = 0;
            fixture.Preview.CaptionsChanged += () => changes++;
            fixture.Preview.SelectCaption("zh");
            Assert.Equal("caption:zh", fixture.Core.Commands[^1]);
            Assert.Equal(0, changes);
            fixture.Core.RaiseMessage("captions:" + Captions("zh"));
            Assert.Equal(1, changes);
            fixture.Preview.SelectCaption(null);
            Assert.Equal("caption:", fixture.Core.Commands[^1]);
            fixture.Core.RaiseMessage("captions:" + Captions(""));
            Assert.Null(fixture.Preview.SelectedCaption);
            Assert.Equal(2, changes);
        });
        Test("网页预告：生产播放通知按实际消息变化，重复状态不重复通知", () =>
        {
            using var fixture = new Fixture();
            var states = new List<bool>();
            fixture.Preview.PlaybackChanged += () => states.Add(fixture.Preview.IsPlaying);
            foreach (var message in new[] { "playing", "playing", "paused", "paused", "playing", "blocked" })
                fixture.Core.RaiseMessage(message);
            Assert.True(states.SequenceEqual(new[] { true, false, true, false }));
            Assert.False(fixture.Preview.IsPlaying);
        });
        Test("网页预告：记录导航失败原因，只报告一次", () =>
        {
            using var fixture = new Fixture(active: true);
            var log = new RingBufferLogSink();
            Log.UseSink(log);
            try
            {
                fixture.Core.FailNavigation();
                fixture.Core.FailNavigation();
                Assert.Throws<IOException>(() => fixture.Startup.GetAwaiter().GetResult());
                var failure = log.Snapshot().Single(entry => entry.Category == "预告" && entry.Level == LogLevel.Warn);
                Assert.Contains("CannotConnect", failure.Message);
                Assert.Null(failure.Detail);
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });
        Test("网页预告：就绪后发生导航失败也通知页面一次", () =>
        {
            var states = new List<bool>();
            using var fixture = new Fixture(state: states.Add);
            var log = new RingBufferLogSink();
            Log.UseSink(log);
            try
            {
                fixture.Core.FailNavigation();
                fixture.Core.RaiseMessage("error:150");
                fixture.Core.RaiseMessage("playing");
                Assert.True(states.SequenceEqual(new[] { false }));
                Assert.False(fixture.Preview.IsPlaying);
                Assert.Equal(1, log.Snapshot().Count(entry => entry.Category == "预告" && entry.Level == LogLevel.Warn));
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });
        Test("网页预告：记录 YouTube 错误码，忽略重复消息和网页原文", () =>
        {
            using var fixture = new Fixture(active: true, signedIn: true);
            var log = new RingBufferLogSink();
            Log.UseSink(log);
            try
            {
                fixture.Core.RaiseMessage("error:150");
                fixture.Core.RaiseMessage("error:fixture-private-trailer-value");
                Assert.Throws<IOException>(() => fixture.Startup.GetAwaiter().GetResult());
                var failure = log.Snapshot().Single(entry => entry.Category == "预告" && entry.Level == LogLevel.Warn);
                Assert.Contains("150", failure.Message);
                Assert.Contains("禁止嵌入", failure.Message);
                Assert.Contains("已登录", failure.Message);
                Assert.DoesNotContain("fixture-private-trailer-value", string.Join("\n", log.Snapshot()));
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });
        Test("网页预告：未知错误只记录固定原因", () =>
        {
            using var fixture = new Fixture(active: true);
            var log = new RingBufferLogSink();
            Log.UseSink(log);
            try
            {
                fixture.Core.RaiseMessage("error:fixture-private-trailer-value");
                Assert.Throws<IOException>(() => fixture.Startup.GetAwaiter().GetResult());
                var failure = log.Snapshot().Single(entry => entry.Category == "预告" && entry.Level == LogLevel.Warn);
                Assert.Contains("播放器返回未知错误", failure.Message);
                Assert.DoesNotContain("fixture-private-trailer-value", failure.ToString());
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });
        Test("网页预告：主动取消等待不会记为起播超时", () =>
        {
            using var fixture = new Fixture(active: true);
            var log = new RingBufferLogSink();
            Log.UseSink(log);
            try
            {
                fixture.Cancel.Cancel();
                Assert.Throws<OperationCanceledException>(() => fixture.Startup.GetAwaiter().GetResult());
                Assert.False(log.Snapshot().Any(entry => entry.Category == "预告"));
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });
        Test("网页预告：错误来源、取消和释放后消息不改变生产状态", () =>
        {
            using var fixture = new Fixture();
            fixture.Core.RaiseMessage("captions:" + Captions("zh"), "https://outside.invalid/index.html");
            fixture.Core.RaiseMessage("playing", "https://momoka/other.html");
            Assert.Equal(0, fixture.Preview.Captions.Count);
            Assert.False(fixture.Preview.IsPlaying);
            fixture.Cancel.Cancel();
            fixture.Core.RaiseMessage("captions:" + Captions("zh"));
            Assert.Equal(0, fixture.Preview.Captions.Count);
            fixture.Preview.Dispose();
            var commands = fixture.Core.Commands.Count;
            fixture.Core.RaiseMessage("playing");
            fixture.Preview.Send("caption:zh");
            Assert.False(fixture.Preview.IsPlaying);
            Assert.Equal(commands, fixture.Core.Commands.Count);
            Assert.True(fixture.Preview.Element.Closed);
        });
        Test("网页预告：生产控制队列和弹窗下载守卫保留", () =>
        {
            using var fixture = new Fixture();
            Assert.True(fixture.Core.Commands.SequenceEqual(new[] { "mute", "pause" }));
            fixture.Preview.SetActive(true);
            Assert.Equal("play", fixture.Core.Commands[^1]);
            fixture.Preview.SetActive(false);
            Assert.Equal("pause", fixture.Core.Commands[^1]);
            fixture.Preview.Mute(false);
            Assert.Equal("unmute", fixture.Core.Commands[^1]);
            Assert.False(fixture.Core.IsMuted);
            Assert.False(fixture.Core.TryOpenWindow());
            Assert.False(fixture.Core.TryDownload());
        });
        Test("网页字幕探针：实际解析通知、原生菜单和独立文本轨回读仍接线", () =>
        {
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.StoreTrailerWeb.cs");
            foreach (var required in new[] { "preview.CaptionsChanged +=", "preview.PlaybackChanged +=", "preview.SelectedCaption == language",
                "((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)).Toggle();", "await closed.Task.WaitAsync", "GetProperty(\"apiCaption\")",
                "v.addTextTrack('subtitles'", "o.events.onApiChange()", "o.events.onStateChange({data:2})", "probe-pause",
                "captionChanges > previousChanges", "blockedUnknownRequests={blocked}" }) Assert.Contains(required, probe);
        });
        Test("网页悬停探针：失焦、目标被遮挡或用户接管后不再移动与复原指针", () =>
        {
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.StoreTrailerWeb.cs");
            Assert.Contains("Native.GetForegroundWindow() == window.Handle", probe);
            Assert.Contains("Native.GetAncestor(under, Native.GaRoot) == window.Handle", probe);
            Assert.Contains("pid == (uint)Environment.ProcessId", probe);
            Assert.Contains("AtTarget(lastTarget ?? original)", probe);
            Assert.Contains("lastTarget is { } last && OwnsTarget(last) && AtTarget(last)", probe);
            Assert.DoesNotContain("Native.NudgeCursorState()", probe);
            Assert.Equal(1, probe.Split("Native.SetCursorPos(", StringSplitOptions.None).Length - 1);
            Assert.True(probe.IndexOf("lastTarget = at;", StringComparison.Ordinal) > probe.IndexOf("Require(Native.MovePointerTo(", StringComparison.Ordinal));
        });
        Test("网页字幕夹具：UTF-8响应明确声明编码，失败前保留匿名实际轨道", () =>
        {
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.StoreTrailerWeb.cs");
            Assert.Contains("Content-Type: application/javascript; charset=utf-8", probe);
            Assert.Contains("Content-Type: text/html; charset=utf-8", probe);
            Assert.Contains("<meta charset=\"utf-8\">", probe);
            Assert.True(probe.IndexOf("store-trailer-web-caption-reading.json", StringComparison.Ordinal)
                < probe.IndexOf("真实网页字幕消息未解析为固定两轨", StringComparison.Ordinal), "名称断言失败前没有写实际字幕读数");
            Assert.Contains("new[] { (\"zh\", \"匿名中文\"), (\"en\", \"Anonymous English\") }", probe);
        });
    }

    private static string Captions(string language) =>
        $$"""{"language":"{{language}}","tracks":[{"language":"zh","name":"匿名中文"},{"language":"en","name":"Anonymous English"}]}""";

    private static string Read(string relative)
    {
        for (var root = new DirectoryInfo(AppContext.BaseDirectory); root is not null; root = root.Parent)
            if (File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) return File.ReadAllText(Path.Combine(root.FullName, relative));
        throw new AssertionException("找不到本树测试源");
    }

    private sealed class Fixture : IDisposable
    {
        private readonly FixtureDirectory _temp = new(Path.Combine(AppContext.BaseDirectory, "trailer-web-boundary"));
        internal StoreYouTubePreview Preview { get; }
        internal CancellationTokenSource Cancel { get; } = new();
        internal Microsoft.Web.WebView2.Core.CoreWebView2 Core => Preview.Element.TestCore;
        internal Task Startup { get; }

        internal Fixture(bool signedIn = false, bool active = false, Action<bool>? state = null)
        {
            Preview = new(new Microsoft.Web.WebView2.Core.CoreWebView2Environment());
            if (signedIn) Preview.Element.TestCore.CookieManager.Cookies.Add(new() { Name = "__Secure-3PSID" });
            if (active) Preview.SetActive(true);
            Startup = Preview.StartAsync("Abc_123-xyz", _temp.FullName, Cancel.Token, state ?? (_ => { }), "匿名预览");
            if (active) Core.Navigated.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            else Startup.GetAwaiter().GetResult();
        }

        public void Dispose()
        {
            Preview.Dispose();
            Cancel.Dispose();
            _temp.Dispose();
        }
    }
}
