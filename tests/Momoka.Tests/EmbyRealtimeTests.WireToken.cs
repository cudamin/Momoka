using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// Emby 实时通道唯一的 URL 令牌例外：只允许 Emby WebSocket 握手线缆 URI 携带 api_key，
/// 并用唯一金丝雀令牌证明日志、异常、ToString、诊断文本、二跳端点与非 Emby 路径都不出现该令牌。
/// </summary>
internal static partial class EmbyRealtimeTests
{
    private const int WireMessageBudget = 1 << 20;

    private static void RegisterWireToken()
    {
        Test("实时令牌例外：Emby 握手成功仅授权首站收到 api_key，日志/ToString/诊断零金丝雀", () =>
            VerifyEmbyWireSuccessAsync().WaitAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult());
        foreach (var status in new[] { 401, 403, 500 })
        {
            var code = status;
            Test($"实时令牌例外：Emby {code} 握手失败仅首站收到 api_key，异常与重连日志零金丝雀", () =>
                VerifyEmbyRejectAsync(code).WaitAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult());
        }
        Test("实时令牌例外：Emby 连接拒绝的异常与重连日志零金丝雀", () =>
            VerifyEmbyRefusedAsync().WaitAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult());
        Test("实时令牌例外：Emby 握手超时的异常与重连日志零金丝雀", () =>
            VerifyEmbyTimeoutAsync().WaitAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult());
        foreach (var status in new[] { 301, 302, 303, 307, 308 })
        {
            foreach (var sameOrigin in new[] { false, true })
            {
                var code = status;
                var same = sameOrigin;
                Test($"实时令牌例外：Emby {code} {(same ? "同源" : "跨源")}重定向二跳零请求零金丝雀", () =>
                    VerifyEmbyRedirectCanaryAsync(code, same).WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult());
            }
        }
        Test("实时令牌例外：Emby 换令牌重连改用新 api_key，日志与诊断零新旧金丝雀", () =>
            VerifyEmbyTokenRotationAsync().WaitAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult());
        Test("实时令牌例外：Emby 超长帧断开异常无金丝雀，重连仍带 api_key 且日志零回显", () =>
            VerifyEmbyOversizedFrameAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult());
        Test("防扩散回归：Jellyfin/Plex/非 Emby 实时路径与 REST/地址工具绝不把令牌放进 URL", () =>
            VerifyNoUrlTokenSpread());
        Test("Emby 实时开关：默认关闭不建 Emby 连接，开启才带 api_key，Jellyfin/Plex 始终无 URL 令牌", () =>
            VerifyEmbyRealtimeGateAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult());
        Test("Emby 实时开关：默认关闭，缺键旧文件仍关，保存/备份/恢复默认按界面偏好往返", () =>
            VerifyEmbyRealtimeSettingRoundTrip());
    }

    private static async Task VerifyEmbyRealtimeGateAsync()
    {
        const string canary = "CANARY_EMBY_WS_SWITCH_5e91c3b7";
        const string jellyfinCanary = "CANARY_JELLYFIN_WS_SWITCH_71d2";
        const string plexCanary = "CANARY_PLEX_WS_SWITCH_93a4";
        using var emby = new RealtimeFixture(MediaServerKind.Emby, canary);
        using var jellyfin = new RealtimeFixture(MediaServerKind.Jellyfin, jellyfinCanary);
        using var plex = new RealtimeFixture(MediaServerKind.Plex, plexCanary);
        await emby.RestoreAsync();
        await jellyfin.RestoreAsync();
        await plex.RestoreAsync();
        var embySource = emby.Session.Capture();
        var jellyfinSource = jellyfin.Session.Capture();
        var plexSource = plex.Session.Capture();

        var sink = new RingBufferLogSink();
        Log.UseSink(sink);
        try
        {
            await using var watch = new EmbyRealtimeWatch();
            // 默认参数（false）等于设置关闭：Emby 连 TCP 都不建立；Jellyfin/Plex 照常连接且 URL 无令牌。
            watch.Attach([embySource, jellyfinSource, plexSource], _ => { });
            using (var acceptedJellyfin = await jellyfin.AcceptAsync())
                CheckHandshake(acceptedJellyfin, jellyfinSource.CurrentConnection, jellyfinCanary);
            using (var acceptedPlex = await plex.AcceptAsync())
                CheckHandshake(acceptedPlex, plexSource.CurrentConnection, plexCanary);
            await AssertNoEmbyConnectionAsync(emby.Listener);
            var offLog = LogText(sink);
            Assert.Contains("Emby 实时库通知未开启，跳过 Emby 来源", offLog);
            AssertNoCanary(offLog, canary, "关闭状态日志不含 Emby 令牌");

            // 只有显式 allowEmby=true（设置页打开开关）才创建 Emby 连接并挂载 api_key 查询参数。
            var changed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            watch.Attach([embySource], key => changed.TrySetResult(key), allowEmby: true);
            using var acceptedEmby = await emby.AcceptAsync();
            CheckHandshake(acceptedEmby, embySource.CurrentConnection, canary);
            Assert.Contains("api_key=" + Uri.EscapeDataString(canary), acceptedEmby.RequestLine);
            await acceptedEmby.Socket.SendAsync(
                Encoding.UTF8.GetBytes("{\"MessageType\":\"LibraryChanged\"}").AsMemory(),
                System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);
            Assert.Equal(embySource.Key, await changed.Task.WaitAsync(TimeSpan.FromSeconds(2)));
            AssertNoCanary(LogText(sink), canary, "开启状态日志不含 Emby 令牌");
        }
        finally { Log.UseSink(NullLogSink.Instance); }
    }

    private static async Task AssertNoEmbyConnectionAsync(TcpListener listener)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
        try
        {
            using var unexpected = await listener.AcceptTcpClientAsync(deadline.Token);
            throw new AssertionException("Emby 实时开关关闭时仍建立了 Emby 连接");
        }
        catch (OperationCanceledException) { }
    }

    private static void VerifyEmbyRealtimeSettingRoundTrip()
    {
        Assert.False(new AppSettings().Ui.EmbyRealtimeNotifications, "装机默认必须关闭");
        var directory = Directory.CreateTempSubdirectory("momoka-emby-realtime-switch").FullName;
        try
        {
            var paths = new AppPaths(directory);
            var protector = PassthroughSecretProtector.Instance;
            var store = new SettingsStore(paths, protector);
            File.WriteAllText(paths.SettingsFile,
                JsonSerializer.Serialize(new { SchemaVersion = AppSettings.CurrentSchemaVersion }));
            var missingKey = new SettingsStore(paths, protector).LoadStrict();
            Assert.False(missingKey.Ui.EmbyRealtimeNotifications, "缺键旧设置文件必须读成关闭");

            missingKey.Ui.EmbyRealtimeNotifications = true;
            store.Save(missingKey);
            var saved = new SettingsStore(paths, protector).LoadStrict();
            Assert.True(saved.Ui.EmbyRealtimeNotifications, "打开后必须能持久化");

            var backup = SettingsPreferences.ToBackupDocument(saved);
            Assert.True(backup.Ui.EmbyRealtimeNotifications, "备份必须带上界面偏好");
            SettingsPreferences.Apply(saved, new AppSettings());
            Assert.False(saved.Ui.EmbyRealtimeNotifications, "恢复默认必须回到关闭");

            var restored = new AppSettings();
            SettingsPreferences.Apply(restored, backup);
            Assert.True(restored.Ui.EmbyRealtimeNotifications, "恢复配置必须能读回开启");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void AssertNoCanary(string text, string canary, string message = "")
    {
        Assert.DoesNotContain(canary, text, message);
        Assert.DoesNotContain(Uri.EscapeDataString(canary), text, message);
    }

    private static string LogText(RingBufferLogSink sink) =>
        string.Join(Environment.NewLine, sink.Snapshot().Select(entry => entry.ToString()));

    private static async Task WaitForLogAsync(RingBufferLogSink sink, string fragment, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (sink.Snapshot().Any(entry => entry.Message.Contains(fragment, StringComparison.Ordinal))) return;
            await Task.Delay(20);
        }
        throw new AssertionException($"等待日志超时：{fragment}");
    }

    private static async Task VerifyEmbyWireSuccessAsync()
    {
        const string canary = "CANARY_EMBY_WS_SUCCESS_7f3a1c9e2b6d";
        using var fixture = new RealtimeFixture(MediaServerKind.Emby, canary);
        await fixture.RestoreAsync();
        var source = fixture.Session.Capture();
        var handshake = EmbyRealtimeProtocol.Handshake(source.CurrentConnection);
        AssertNoCanary(handshake.Url.AbsoluteUri, canary, "公开 URL");
        AssertNoCanary(handshake.Url.ToString(), canary, "公开 URL");
        Assert.DoesNotContain("api_key", handshake.Url.AbsoluteUri);
        AssertNoCanary(handshake.WireUrl.ToString(), canary, "线缆 URI ToString 必须脱敏");
        AssertNoCanary(handshake.ToString(), canary, "握手整体 ToString 必须脱敏");
        Assert.Contains("api_key=[redacted]", handshake.WireUrl.ToString());
        Assert.DoesNotContain("X-Emby-Token=", handshake.ToString());
        var target = handshake.WireUrl.ForConnectAsync();
        Assert.Contains("api_key=" + Uri.EscapeDataString(canary), target.AbsoluteUri);
        Assert.Contains("deviceId=", target.Query);

        var sink = new RingBufferLogSink();
        Log.UseSink(sink);
        try
        {
            var changed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var connection = new EmbyRealtimeConnection(source, key => changed.TrySetResult(key));
            connection.Start();
            using var accepted = await fixture.AcceptAsync();
            CheckHandshake(accepted, source.CurrentConnection, canary);
            Assert.Contains("api_key=" + Uri.EscapeDataString(canary), accepted.RequestLine);
            Assert.Equal(canary, accepted.Headers["X-Emby-Token"]);
            await accepted.Socket.SendAsync(Encoding.UTF8.GetBytes("{\"MessageType\":\"LibraryChanged\"}").AsMemory(),
                System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);
            Assert.Equal(source.Key, await changed.Task.WaitAsync(TimeSpan.FromSeconds(2)));
            connection.Cancel();
            await connection.DisposeAsync();
            var diagnosticText = LogText(sink);
            Assert.Contains("实时通道已连接", diagnosticText);
            Assert.Contains("收到库变更通知", diagnosticText);
            AssertNoCanary(diagnosticText, canary, "日志/诊断复制文本");
        }
        finally { Log.UseSink(NullLogSink.Instance); }
    }

    private static async Task VerifyEmbyRejectAsync(int status)
    {
        var canary = "CANARY_EMBY_WS_" + status + "_4c8e1f7a";
        using var fixture = new RealtimeFixture(MediaServerKind.Emby, canary);
        await fixture.RestoreAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        async Task<Exception> RunOnceAsync()
        {
            await using var connection = new EmbyRealtimeConnection(fixture.Session.Capture(), _ => { });
            var once = ListenOnce(connection, deadline.Token);
            using var request = await ReadRedirectRequestAsync(fixture.Listener, deadline.Token);
            Assert.Contains("api_key=" + Uri.EscapeDataString(canary), request.RequestLine);
            Assert.DoesNotContain("api_key", request.RequestLine.Replace("api_key=" + canary, "", StringComparison.Ordinal));
            await request.ReplyAsync(
                $"HTTP/1.1 {status} Fixture Reject\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", deadline.Token);
            try { await once.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (Exception error) { return error; }
            throw new AssertionException("握手拒绝必须抛出异常");
        }

        var failure = await RunOnceAsync();
        Assert.True(failure is System.Net.WebSockets.WebSocketException, failure.GetType().Name);
        Assert.Equal("实时握手失败（WebSocketException）", failure!.Message);
        AssertNoCanary(failure.ToString(), canary);
        Assert.DoesNotContain("api_key", failure.ToString());

        var sink = new RingBufferLogSink();
        Log.UseSink(sink);
        try
        {
            await using var connection = new EmbyRealtimeConnection(fixture.Session.Capture(), _ => { });
            connection.Start();
            using var request = await ReadRedirectRequestAsync(fixture.Listener, deadline.Token);
            Assert.Contains("api_key=" + Uri.EscapeDataString(canary), request.RequestLine);
            await request.ReplyAsync(
                $"HTTP/1.1 {status} Fixture Reject\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", deadline.Token);
            await WaitForLogAsync(sink, "实时通道断开（WebSocketException）");
            connection.Cancel();
            await connection.DisposeAsync();
            AssertNoCanary(LogText(sink), canary, "重连日志");
        }
        finally { Log.UseSink(NullLogSink.Instance); }
    }

    private static async Task VerifyEmbyRefusedAsync()
    {
        const string canary = "CANARY_EMBY_WS_REFUSED_91a7d4c2";
        using var fixture = new RealtimeFixture(MediaServerKind.Emby, canary);
        await fixture.RestoreAsync();
        fixture.Listener.Stop();

        await using (var connection = new EmbyRealtimeConnection(fixture.Session.Capture(), _ => { }))
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Exception? failure = null;
            try { await ListenOnce(connection, deadline.Token).WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (Exception error) { failure = error; }
            Assert.True(failure is System.Net.WebSockets.WebSocketException, "连接拒绝必须抛出脱敏 WebSocketException");
            Assert.Equal("实时握手失败（WebSocketException）", failure!.Message);
            AssertNoCanary(failure!.ToString(), canary);
        }

        var sink = new RingBufferLogSink();
        Log.UseSink(sink);
        try
        {
            await using var connection = new EmbyRealtimeConnection(fixture.Session.Capture(), _ => { });
            connection.Start();
            await WaitForLogAsync(sink, "实时通道断开（WebSocketException）");
            connection.Cancel();
            await connection.DisposeAsync();
            AssertNoCanary(LogText(sink), canary, "连接拒绝重连日志");
        }
        finally { Log.UseSink(NullLogSink.Instance); }
    }

    private static async Task VerifyEmbyTimeoutAsync()
    {
        const string canary = "CANARY_EMBY_WS_TIMEOUT_3b6e8d1f";
        using var fixture = new RealtimeFixture(MediaServerKind.Emby, canary);
        await fixture.RestoreAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await using (var connection = new EmbyRealtimeConnection(fixture.Session.Capture(), _ => { },
            TimeSpan.FromMilliseconds(300)))
        {
            var once = ListenOnce(connection, deadline.Token);
            using var request = await ReadRedirectRequestAsync(fixture.Listener, deadline.Token);
            Assert.Contains("api_key=" + Uri.EscapeDataString(canary), request.RequestLine);
            Exception? failure = null;
            try { await once.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (Exception error) { failure = error; }
            Assert.True(failure is System.Net.WebSockets.WebSocketException, "超时必须转换为脱敏 WebSocketException");
            Assert.Equal("实时握手超时", failure!.Message);
            AssertNoCanary(failure!.ToString(), canary);
        }

        var sink = new RingBufferLogSink();
        Log.UseSink(sink);
        try
        {
            await using var connection = new EmbyRealtimeConnection(fixture.Session.Capture(), _ => { },
                TimeSpan.FromMilliseconds(300));
            connection.Start();
            using var request = await ReadRedirectRequestAsync(fixture.Listener, deadline.Token);
            Assert.Contains("api_key=" + Uri.EscapeDataString(canary), request.RequestLine);
            await WaitForLogAsync(sink, "实时通道断开（WebSocketException）");
            connection.Cancel();
            await connection.DisposeAsync();
            AssertNoCanary(LogText(sink), canary, "超时重连日志");
        }
        finally { Log.UseSink(NullLogSink.Instance); }
    }

    private static async Task VerifyEmbyRedirectCanaryAsync(int status, bool sameOrigin)
    {
        var canary = $"CANARY_EMBY_WS_{status}_{(sameOrigin ? "SAME" : "CROSS")}_5e2a8c7d";
        using var fixture = new RealtimeFixture(MediaServerKind.Emby, canary);
        await fixture.RestoreAsync();
        using var target = new TcpListener(IPAddress.Loopback, 0);
        target.Start();
        var receiver = sameOrigin ? fixture.Listener : target;
        var port = ((IPEndPoint)receiver.LocalEndpoint).Port;
        var location = sameOrigin ? "/proxy/redirect-target" : $"http://127.0.0.1:{port}/redirect-target";
        var changes = 0;
        await using var connection = new EmbyRealtimeConnection(fixture.Session.Capture(), _ => changes++);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var once = ListenOnce(connection, deadline.Token);
        using var origin = await ReadRedirectRequestAsync(fixture.Listener, deadline.Token);
        Assert.Contains("api_key=" + Uri.EscapeDataString(canary), origin.RequestLine);
        Assert.Equal(canary, origin.Headers["X-Emby-Token"]);

        using var observationLife = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var observation = ObserveRedirectHopAsync(receiver, observationLife.Token, canary);
        await origin.ReplyAsync(
            $"HTTP/1.1 {status} Fixture Redirect\r\nLocation: {location}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
            deadline.Token);
        Exception? failure = null;
        try { await once.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (Exception error) { failure = error; }
        finally { observationLife.Cancel(); }
        var hop = await observation;
        Assert.True(failure is System.Net.WebSockets.WebSocketException, "重定向必须拒绝握手");
        AssertNoCanary(failure!.ToString(), canary, "重定向异常输出");
        Assert.Equal(0, hop.Requests, "二跳请求必须为零");
        Assert.Equal(0, hop.CanaryCount, "二跳请求行与请求头金丝雀计数必须为零");
        Assert.False(receiver.Pending());
        Assert.Equal(0, changes);
    }

    private static async Task VerifyEmbyTokenRotationAsync()
    {
        const string oldCanary = "CANARY_EMBY_WS_OLD_7d4f1a2c";
        const string newCanary = "CANARY_EMBY_WS_NEW_9b3e6c8d";
        using var fixture = new RealtimeFixture(MediaServerKind.Emby, oldCanary);
        await fixture.RestoreAsync();
        var source = fixture.Session.Capture();
        var sink = new RingBufferLogSink();
        Log.UseSink(sink);
        try
        {
            var changed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var connection = new EmbyRealtimeConnection(source, key => changed.TrySetResult(key));
            connection.Start();
            using var first = await fixture.AcceptAsync();
            CheckHandshake(first, source.CurrentConnection, oldCanary);
            Assert.Contains("api_key=" + Uri.EscapeDataString(oldCanary), first.RequestLine);
            AssertNoCanary(first.RequestLine, newCanary);

            fixture.Session.ApplyPasswordChange(source, "synthetic-new-password", newCanary);
            Assert.Equal(oldCanary, source.Connection.AccessToken, "旧快照不被改写");
            first.Socket.Abort();
            using var second = await fixture.AcceptAsync();
            CheckHandshake(second, source.CurrentConnection, newCanary);
            Assert.Contains("api_key=" + Uri.EscapeDataString(newCanary), second.RequestLine);
            AssertNoCanary(second.RequestLine, oldCanary, "重连不得继续使用旧令牌");
            await second.Socket.SendAsync(Encoding.UTF8.GetBytes("{\"MessageType\":\"LibraryChanged\"}").AsMemory(),
                System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);
            Assert.Equal(source.Key, await changed.Task.WaitAsync(TimeSpan.FromSeconds(2)));
            connection.Cancel();
            await connection.DisposeAsync();
            var logText = LogText(sink);
            AssertNoCanary(logText, oldCanary, "旧令牌日志");
            AssertNoCanary(logText, newCanary, "新令牌日志");
            Assert.DoesNotContain("api_key", logText, "日志不含查询参数形态");
        }
        finally { Log.UseSink(NullLogSink.Instance); }
    }

    private static async Task VerifyEmbyOversizedFrameAsync()
    {
        const string canary = "CANARY_EMBY_WS_OVERSIZE_2c7e9a4b";
        using var fixture = new RealtimeFixture(MediaServerKind.Emby, canary);
        await fixture.RestoreAsync();

        // 直接驱动一次真实接收，检查超长帧异常文本与堆栈不含金丝雀。
        await using (var connection = new EmbyRealtimeConnection(fixture.Session.Capture(), _ => { }))
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var once = ListenOnce(connection, deadline.Token);
            using var accepted = await fixture.AcceptAsync();
            CheckHandshake(accepted, fixture.Session.Capture().CurrentConnection, canary);
            await SendOversizedFrameAsync(accepted.Socket);
            Exception? failure = null;
            try { await once.WaitAsync(TimeSpan.FromSeconds(4)); }
            catch (Exception error) { failure = error; }
            Assert.True(failure is System.Net.WebSockets.WebSocketException, "超长帧必须中止连接");
            Assert.Equal("实时消息超过容量上限", failure!.Message);
            AssertNoCanary(failure!.ToString(), canary);
        }

        // 走生产重连循环：超长帧断开后仍用同一授权目的端重新握手并恢复正常通知。
        using var fixture2 = new RealtimeFixture(MediaServerKind.Emby, canary);
        await fixture2.RestoreAsync();
        var source = fixture2.Session.Capture();
        var sink = new RingBufferLogSink();
        Log.UseSink(sink);
        try
        {
            var notifications = 0;
            var changed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var connection = new EmbyRealtimeConnection(source, key =>
            {
                Interlocked.Increment(ref notifications);
                changed.TrySetResult(key);
            });
            connection.Start();
            using var first = await fixture2.AcceptAsync();
            CheckHandshake(first, source.CurrentConnection, canary);
            await SendOversizedFrameAsync(first.Socket);
            await WaitForLogAsync(sink, "实时通道断开（WebSocketException）");
            using var next = await fixture2.AcceptAsync();
            CheckHandshake(next, source.CurrentConnection, canary);
            await next.Socket.SendAsync(Encoding.UTF8.GetBytes("{\"MessageType\":\"LibraryChanged\"}").AsMemory(),
                System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);
            Assert.Equal(source.Key, await changed.Task.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.Equal(1, Volatile.Read(ref notifications));
            connection.Cancel();
            await connection.DisposeAsync();
            AssertNoCanary(LogText(sink), canary, "超长帧重连日志");
        }
        finally { Log.UseSink(NullLogSink.Instance); }
    }

    private static async Task SendOversizedFrameAsync(System.Net.WebSockets.WebSocket socket)
    {
        var chunk = new byte[16 * 1024];
        Array.Fill(chunk, (byte)' ');
        try
        {
            for (var sent = 0; sent < WireMessageBudget; sent += chunk.Length)
                await socket.SendAsync(chunk.AsMemory(), System.Net.WebSockets.WebSocketMessageType.Text, false, CancellationToken.None);
            await socket.SendAsync(new byte[] { (byte)' ' }.AsMemory(),
                System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);
        }
        catch (Exception error) when (error is System.Net.WebSockets.WebSocketException or IOException)
        {
            // 客户端在预算用尽时立即 Abort，服务端发送可能看到连接断开；验收在客户端异常与重连。
        }
    }

    private static void VerifyNoUrlTokenSpread()
    {
        const string canary = "CANARY_NON_EMBY_SPREAD_a8d3f1c7";
        var device = DeviceIdentity.Create("spread-device", "1");
        var apiBase = new Uri("https://user:password@spread.invalid/proxy/?api_key=old#ignored");
        var kinds = new[]
        {
            (MediaServerKind.Emby, true),
            (MediaServerKind.Jellyfin, false),
            (MediaServerKind.Plex, false)
        };
        foreach (var (kind, expectsWireToken) in kinds)
        {
            var publicUrl = EmbyRealtimeProtocol.Build(apiBase, device.DeviceId, kind);
            Assert.DoesNotContain(canary, publicUrl.AbsoluteUri);
            Assert.DoesNotContain("api_key", publicUrl.AbsoluteUri);
            Assert.DoesNotContain("old", publicUrl.Query);

            var connection = new EmbyConnection(apiBase, canary, "u", "u", "synthetic", device) { ServerKind = kind };
            var handshake = EmbyRealtimeProtocol.Handshake(connection);
            AssertNoCanary(handshake.Url.AbsoluteUri, canary, kind + " 公开 URL");
            AssertNoCanary(handshake.WireUrl.ToString(), canary, kind + " 线缆 URI ToString");
            AssertNoCanary(handshake.ToString(), canary, kind + " 握手整体 ToString");
            var wireTarget = handshake.WireUrl.ForConnectAsync();
            if (expectsWireToken)
            {
                Assert.Contains("api_key=" + Uri.EscapeDataString(canary), wireTarget.AbsoluteUri);
                Assert.Equal(1, wireTarget.AbsoluteUri.Split("api_key=").Length - 1);
                AssertNoCanary(handshake.Url.AbsoluteUri, canary, "Emby 公开 URL 仍不含令牌");
                Assert.Equal(canary, handshake.Headers.Single(h => h.Key == "X-Emby-Token").Value);
            }
            else
            {
                AssertNoCanary(wireTarget.AbsoluteUri, canary, kind + " 线缆 URI");
                Assert.DoesNotContain("api_key", wireTarget.AbsoluteUri, kind + " 线缆 URI 查询参数");
                Assert.Equal(handshake.Url.AbsoluteUri, wireTarget.AbsoluteUri, kind + " 线缆 URI 必须等于公开无令牌地址");
                AssertNoCanary(handshake.WireUrl.ToString(), canary, kind + " 线缆 URI ToString");
                if (kind == MediaServerKind.Jellyfin)
                {
                    Assert.DoesNotContain("X-Emby-Token", string.Join(',', handshake.Headers.Select(h => h.Key)));
                    Assert.Contains("Token=\"" + Uri.EscapeDataString(canary) + "\"", handshake.Headers.Single(h => h.Key == "Authorization").Value);
                }
                else
                {
                    Assert.Equal(canary, handshake.Headers.Single(h => h.Key == "X-Plex-Token").Value);
                    Assert.False(handshake.Headers.Any(h => h.Key == "Authorization"));
                    Assert.Equal("", wireTarget.Query);
                }
            }
        }

        foreach (var kind in new[] { MediaServerKind.FnNas, MediaServerKind.FnMusic })
        {
            Assert.False(EmbyRealtimeProtocol.Supports(kind));
            Assert.Throws<NotSupportedException>(() => EmbyRealtimeProtocol.Build(apiBase, device.DeviceId, kind));
            var connection = new EmbyConnection(apiBase, canary, "u", "u", "synthetic", device) { ServerKind = kind };
            Assert.Throws<NotSupportedException>(() => EmbyRealtimeProtocol.Handshake(connection));
        }

        // REST、图片、字幕与诊断脱敏工具继续不把令牌放进 URL。
        foreach (var url in new[]
        {
            EmbyUrl.Combine(apiBase, "Items/1"),
            EmbyUrl.Stream(apiBase, "1", "ms", "mkv"),
            EmbyUrl.Subtitle(apiBase, "1", "ms", 0, "srt"),
            EmbyUrl.Image(apiBase, "1", "Primary", "tag", 320),
            EmbyUrl.ChapterImage(apiBase, "1", 0, "tag", 320)
        })
        {
            AssertNoCanary(url.AbsoluteUri, canary);
            Assert.DoesNotContain("api_key", url.AbsoluteUri, "REST/图片 URL 仍不得携带 api_key");
        }
        var redacted = EmbyHttp.Redact(new Uri($"wss://spread.invalid/proxy/?deviceId=d&api_key={canary}"));
        AssertNoCanary(redacted, canary);
        Assert.DoesNotContain("api_key", redacted);
    }
}
