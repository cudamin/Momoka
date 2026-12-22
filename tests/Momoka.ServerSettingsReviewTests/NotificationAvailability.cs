using System.Reflection;
using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Services;
using Momoka.Shell.ViewModels;
using Momoka.Tests;

internal static class NotificationAvailability
{
    internal static async Task RunAsync()
    {
        const BindingFlags members = BindingFlags.NonPublic | BindingFlags.Instance;
        foreach (var kind in Enum.GetValues<MediaServerKind>())
            foreach (bool? administrator in new bool?[] { null, true, false })
                foreach (var sourceBound in new[] { false, true })
                {
                    var settings = new AppSettings();
                    using var handler = new RejectNetwork();
                    var protector = new ForbiddenSecrets();
                    using var session = new EmbySession(settings, new SettingsStore(new AppPaths(Path.Combine(AppContext.BaseDirectory, "forbidden|settings")), protector),
                        new CredentialVault(protector), new("fixture", "fixture", "fixture", "1"), handler);
                    using var http = new EmbyHttp(handler);
                    var connection = new EmbyConnection(new Uri("https://notification-availability.invalid/emby/"), "", "fixture", "fixture", "fixture",
                        new("fixture", "fixture", "fixture", "1"))
                    { ServerKind = kind, IsAdministrator = administrator };
                    var scope = new EmbySessionScope(session, new(new EmbyClient(http, connection), new ServerProfile { Id = "server" }, new AccountProfile { Id = "account" }));
                    ((Dictionary<string, EmbySessionScope>)typeof(EmbySession).GetField("_sources", members)!.GetValue(session)!).Add(scope.Key, scope);
                    typeof(EmbySession).GetField("_current", members)!.SetValue(session, sourceBound ? null : scope);
                    using var vm = new NotificationsViewModel();
                    using var service = new SettingsService(null!, settings);
                    vm.Attach(session, service, sourceBound ? scope.Key : null);
                    var allowed = kind == MediaServerKind.Emby && administrator != false;
                    Assert.Equal(allowed, vm.CanRun);
                    Assert.Equal(allowed, vm.IsCurrentSession);

                    // 「Emby 实时库通知」只在连上 Emby 服务器时显示；默认关闭，隐藏时不写设置。
                    var expectsEmby = kind == MediaServerKind.Emby;
                    Assert.Equal(expectsEmby, vm.IsEmbyServer);
                    Assert.Equal(expectsEmby ? Visibility.Visible : Visibility.Collapsed, vm.EmbyRealtimeVisibility);
                    Assert.False(vm.EmbyRealtimeNotifications, "开关初值必须与默认关闭一致");
                    var realtimeWrites = new List<bool>();
                    vm.RealtimeSettingChanged = ui => realtimeWrites.Add(ui.EmbyRealtimeNotifications);
                    vm.EmbyRealtimeNotifications = true;
                    if (expectsEmby)
                    {
                        Assert.True(settings.Ui.EmbyRealtimeNotifications, "Emby 下拨开必须写到界面偏好");
                        Assert.Equal("True", string.Join(',', realtimeWrites));
                        vm.EmbyRealtimeNotifications = true;
                        Assert.Equal(1, realtimeWrites.Count, "重复拨到同一档不得重复保存或通知");
                        vm.EmbyRealtimeNotifications = false;
                        Assert.False(settings.Ui.EmbyRealtimeNotifications);
                        Assert.Equal("True,False", string.Join(',', realtimeWrites));
                    }
                    else
                    {
                        Assert.False(settings.Ui.EmbyRealtimeNotifications, "非 Emby 服务器下隐藏开关不得写偏好");
                        Assert.Equal(0, realtimeWrites.Count);
                    }

                    if (!allowed)
                    {
                        await vm.ReloadAsync();
                        await vm.AddNotificationCommand.ExecuteAsync(null);
                        await vm.RefreshCommand.ExecuteAsync(null);
                        Assert.Equal(0, handler.Requests, "不支持类型或非管理员不能借通知命令发请求");
                    }
                }
        await RejectRevokedEditorAsync();
        await EmbyRealtimeSeedingAsync();
        Console.WriteLine("通知后端守卫：全部服务器类型、管理员状态、来源绑定及编辑中降权零请求通过。");
    }

    private static async Task EmbyRealtimeSeedingAsync()
    {
        const BindingFlags members = BindingFlags.NonPublic | BindingFlags.Instance;
        var settings = new AppSettings { Ui = { EmbyRealtimeNotifications = true } };
        using var handler = new RejectNetwork();
        var protector = new ForbiddenSecrets();
        using var session = new EmbySession(settings, new SettingsStore(new AppPaths(Path.Combine(AppContext.BaseDirectory, "forbidden|settings")), protector),
            new CredentialVault(protector), new("fixture", "fixture", "fixture", "1"), handler);
        using var http = new EmbyHttp(handler);
        var connection = new EmbyConnection(new Uri("https://emby-realtime.invalid/emby/"), "", "fixture", "fixture", "fixture",
            new("fixture", "fixture", "fixture", "1"))
        {
            ServerKind = MediaServerKind.Emby,
            IsAdministrator = true
        };
        var scope = new EmbySessionScope(session, new(new EmbyClient(http, connection), new ServerProfile { Id = "server" }, new AccountProfile { Id = "account" }));
        ((Dictionary<string, EmbySessionScope>)typeof(EmbySession).GetField("_sources", members)!.GetValue(session)!).Add(scope.Key, scope);
        typeof(EmbySession).GetField("_current", members)!.SetValue(session, scope);

        using var vm = new NotificationsViewModel();
        using var service = new SettingsService(null!, settings);
        var writes = new List<bool>();
        vm.RealtimeSettingChanged = ui => writes.Add(ui.EmbyRealtimeNotifications);
        vm.Attach(session, service, scope.Key);
        Assert.True(vm.EmbyRealtimeNotifications, "装载时必须从设置文档读回开启值");
        Assert.Equal(Visibility.Visible, vm.EmbyRealtimeVisibility);
        Assert.Equal(0, writes.Count, "装载回填不得被当成用户拨动");
        Assert.Equal(0, handler.Requests, "开关本身不得发任何网络请求");

        vm.EmbyRealtimeNotifications = false;
        Assert.False(settings.Ui.EmbyRealtimeNotifications);
        Assert.Equal("False", string.Join(',', writes));
        Assert.Equal(0, handler.Requests, "拨动开关不得发任何网络请求");

        // 断开或不是 Emby 来源时卡片收起，也不能从隐藏控件改写偏好。
        var other = connection with { ServerKind = MediaServerKind.Jellyfin };
        var otherScope = new EmbySessionScope(session, new(new EmbyClient(http, other), new ServerProfile { Id = "server-2" }, new AccountProfile { Id = "account-2" }));
        ((Dictionary<string, EmbySessionScope>)typeof(EmbySession).GetField("_sources", members)!.GetValue(session)!).Add(otherScope.Key, otherScope);
        vm.Attach(session, service, otherScope.Key);
        Assert.Equal(Visibility.Collapsed, vm.EmbyRealtimeVisibility);
        vm.EmbyRealtimeNotifications = true;
        Assert.False(settings.Ui.EmbyRealtimeNotifications, "Jellyfin 来源下隐藏开关不得改写偏好");
        Assert.Equal("False", string.Join(',', writes));
    }

    private static async Task RejectRevokedEditorAsync()
    {
        var settings = new AppSettings();
        using var handler = new EmptyReads();
        var protector = new ForbiddenSecrets();
        using var session = new EmbySession(settings, new SettingsStore(new AppPaths(Path.Combine(AppContext.BaseDirectory, "forbidden|settings")), protector),
            new CredentialVault(protector), new("fixture", "fixture", "fixture", "1"), handler);
        using var http = new EmbyHttp(handler);
        var connection = new EmbyConnection(new Uri("https://notification-availability.invalid/emby/"), "", "fixture", "fixture", "fixture",
            new("fixture", "fixture", "fixture", "1"))
        { IsAdministrator = true };
        var scope = new EmbySessionScope(session, new(new EmbyClient(http, connection), new ServerProfile { Id = "server" }, new AccountProfile { Id = "account" }));
        const BindingFlags members = BindingFlags.NonPublic | BindingFlags.Instance;
        ((Dictionary<string, EmbySessionScope>)typeof(EmbySession).GetField("_sources", members)!.GetValue(session)!).Add(scope.Key, scope);
        typeof(EmbySession).GetField("_current", members)!.SetValue(session, scope);
        using var vm = new NotificationsViewModel();
        using var service = new SettingsService(null!, settings);
        vm.Attach(session, service, scope.Key);
        var editorChecked = false;
        vm.ShowEditor = async context =>
        {
            session.ReplaceClient(scope, connection with { IsAdministrator = false });
            var requests = handler.Requests;
            Assert.False(vm.CanRun);
            Assert.False(vm.IsCurrentSession);
            await AssertCancelled(() => context.SaveAsync(context.Entry));
            await AssertCancelled(async () => { await context.TestAsync(context.Entry); });
            Assert.Equal(requests, handler.Requests, "降权后旧编辑器不得保存或测试");
            editorChecked = true;
        };
        var row = new NotificationRow(new UserNotificationInfo { Id = "fixture", NotifierKey = "fixture" }, "", vm);
        vm.Entries.Add(row);
        await vm.EditCommand.ExecuteAsync(row);
        Assert.True(editorChecked, "必须实际打开编辑上下文再降权");
        session.ReplaceClient(scope, connection);
        await vm.ReloadAsync();
        Assert.True(vm.CanRun, "权限恢复后可用性立即恢复");
    }

    private static async Task AssertCancelled(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("失效编辑器未拒绝操作");
    }

    private sealed class EmptyReads : HttpMessageHandler
    {
        internal int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.Host != "notification-availability.invalid" || request.Method != HttpMethod.Get)
                throw new InvalidOperationException("仅允许匿名内存读取");
            Requests++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("[]") });
        }
    }

    private sealed class RejectNetwork : HttpMessageHandler
    {
        internal int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            throw new InvalidOperationException("禁止真实请求");
        }
    }

    private sealed class ForbiddenSecrets : ISecretProtector
    {
        public string Protect(string plainText) => throw new InvalidOperationException("禁止凭据 IO");
        public string Unprotect(string cipherText) => throw new InvalidOperationException("禁止凭据 IO");
    }
}
