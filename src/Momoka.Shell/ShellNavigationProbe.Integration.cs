using System.Collections.ObjectModel;
using System.Net;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{

    private async Task ShellIdentityAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var shell = AddProbeShell(fixture);
        var reply = Pending<bool>();
        var entered = Pending<bool>();
        async Task<HttpResponseMessage> LateLibraryAsync()
        {
            await reply.Task;
            return Json(new { Items = new[] { new EmbyItem { Id = "a-library", Name = "A 的库", Type = EmbyItemType.CollectionFolder } } });
        }
        try
        {
            await LayoutAsync(shell);
            fixture.Session.TakeRestoredViews();
            fixture.Transport.Reply = (request, _) =>
            {
                if (request.RequestUri!.Host == "a.invalid" && request.RequestUri.AbsolutePath.EndsWith("/Views", StringComparison.Ordinal))
                {
                    entered.TrySetResult(true);
                    return LateLibraryAsync();
                }
                if (request.RequestUri.AbsolutePath.EndsWith("/Views", StringComparison.Ordinal))
                    return Task.FromResult(Json(new { Items = new[] { new EmbyItem { Id = "b-library", Name = "B 的库", Type = EmbyItemType.CollectionFolder, CollectionType = "movies" } } }));
                return Task.FromResult(FakeTransport.Standard(request));
            };
            var enteringA = (Task)Call(shell, "EnterShellAsync")!;
            await entered.Task;
            await fixture.SelectAsync("b.invalid");
            var enteringB = (Task)Call(shell, "EnterShellAsync")!;
            reply.SetResult(true);
            await Task.WhenAll(enteringA, enteringB);
            await UntilAsync(() => shell.LibraryViews.Count == 2 && shell.CurrentTag == "home" && shell.ActiveContentReady);
            Require(shell.LibraryViews.Select(view => view.Id).Order().SequenceEqual(new[] { "a-library", "b-library" })
                && shell.LibraryViews.Select(view => view.Source?.Key).Distinct().Count() == 2
                && fixture.Session.Connection?.ApiBase.Host == "b.invalid",
                "并发加载未保留两台服务器媒体库，或迟到目录抢回了默认管理身份");
        }
        finally
        {
            reply.TrySetResult(true);
            RemoveProbeShell(shell);
        }
    }

    private async Task ShellSwitchRaceAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var original = fixture.Session.Capture();
        var shell = AddProbeShell(fixture);
        var reply = Pending<HttpResponseMessage>();
        var entered = Pending<bool>();
        ServerProfile Server(string host)
        {
            var server = new ServerProfile { Name = host, Url = $"https://{host}/media" };
            server.Accounts.Add(new AccountProfile
            {
                Username = "user",
                UserId = "user",
                ProtectedAccessToken = PassthroughSecretProtector.Instance.Protect("offline-fixture-token")
            });
            fixture.Settings.Servers.Add(server);
            return server;
        }
        try
        {
            await LayoutAsync(shell);
            var a = Server("old.invalid");
            var b = Server("new.invalid");
            fixture.Transport.Reply = (request, _) =>
            {
                if (request.RequestUri!.Host == "old.invalid" && request.RequestUri.AbsolutePath.EndsWith("/Views", StringComparison.Ordinal))
                {
                    entered.TrySetResult(true);
                    return reply.Task;
                }
                return Task.FromResult(FakeTransport.Standard(request));
            };
            var switchingA = shell.SwitchProfileAsync(a, a.Accounts[0]);
            await entered.Task;
            await shell.SwitchProfileAsync(b, b.Accounts[0]);
            reply.SetResult(Items(0, 0));
            await switchingA;
            Require(fixture.Session.Connection?.ApiBase.Host == "new.invalid" && !shell.SignInVisible && shell.CurrentTag == "home",
                "旧恢复失败或取消把新身份退回登录卡");
            Require(original.IsAvailable && fixture.Session.Sources.Count == 2
                && fixture.Session.Sources.All(source => source.Connection.ApiBase.Host != "old.invalid"),
                "取消的登录被迟到响应恢复，或切换登录时注销了原本在线的来源");
        }
        finally
        {
            reply.TrySetResult(Items(0, 0));
            RemoveProbeShell(shell);
        }
    }

    private async Task ShellDirectoryRetryAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        fixture.Session.TakeRestoredViews();
        var requests = 0;
        fixture.Transport.Reply = (request, _) =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/Views", StringComparison.Ordinal))
                return Task.FromResult(FakeTransport.Standard(request));
            requests++;
            return Task.FromResult(requests == 1 ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : Json(new { Items = new[] { new EmbyItem { Id = "retried", Name = "重试恢复的库", Type = EmbyItemType.CollectionFolder, CollectionType = "movies" } } }));
        };
        var shell = AddProbeShell(fixture);
        try
        {
            await LayoutAsync(shell);
            await (Task)Call(shell, "EnterShellAsync")!;
            Require(Get<bool>(shell, "_librariesFailed") && Get<Button>(shell, "HomeButton").IsEnabled,
                "目录失败后没有可重试入口");
            await (Task)Call(shell, "RetryLibrariesAsync")!;
            Require(requests == 2 && shell.LibraryViews.Single().Id == "retried" && !Get<bool>(shell, "_librariesFailed"),
                "目录重试未重新请求或更新首页快照");
        }
        finally
        {
            RemoveProbeShell(shell);
        }
    }

    private async Task DiagnosticsEmptyAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var paths = CreateProbePaths("diagnostics-empty");
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("日志空态探针禁止创建播放后端"),
            new PlaybackPlanner(fixture.Settings, new ShaderGroupResolver(fixture.Settings.Shaders),
                paths.ShaderCacheDirectory, paths.ScreenshotDirectory), allowPlayback: false);
        var sink = new RingBufferLogSink(1);
        using var vm = new DiagnosticsViewModel();
        // Follow the real wake/visit path, not a private Append signature or a forged live flag.
        vm.Attach(fixture.Actions, fixture.SettingsService, fixture.Session, fixture.Capabilities,
            playback, paths, fixture.Dispatcher, new DiagnosticsProbeClipboard(), fixture.Launcher, sink);
        await vm.ReloadAsync();
        vm.SelectedLevel = 3;
        sink.Write(new LogEntry(DateTimeOffset.Now, LogLevel.Error, "fixture", "old", null));
        await UntilAsync(() => vm.Rows.Count == 1 && !vm.ShowEmptyLogs);
        Require(vm.Rows.Count == 1 && !vm.ShowEmptyLogs, "错误日志没有进入筛选");
        sink.Write(new LogEntry(DateTimeOffset.Now, LogLevel.Info, "fixture", "new", null));
        await UntilAsync(() => vm.Rows.Count == 0 && vm.ShowEmptyLogs);
        Require(vm.Rows.Count == 0 && vm.ShowEmptyLogs, "最后一条匹配日志被淘汰后未显示空态");
        Require(!playback.IsPlaying && fixture.Actions.Plays == 0, "日志空态探针误触发播放");
    }
}
