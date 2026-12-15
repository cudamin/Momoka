using System.Net;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Services;
using Momoka.Shell.ViewModels;
using Momoka.Tests;

internal static class NotificationSaveRecovery
{
    internal static async Task RunAsync()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "notification-save-recovery", Guid.NewGuid().ToString("N"));
        var settings = new AppSettings();
        using var handler = new Capture();
        var protector = new ForbiddenSecrets();
        using var session = new EmbySession(settings, new SettingsStore(new AppPaths(root), protector), new CredentialVault(protector),
            new DeviceIdentity("fixture", "fixture", "fixture", "1"), handler);
        var http = (EmbyHttp)typeof(EmbySession).GetField("_http", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(session)!;
        var connection = new EmbyConnection(new Uri("https://notification-recovery.invalid/emby/"), "", "fixture", "fixture", "fixture", new("fixture", "fixture", "fixture", "1"));
        var scope = new EmbySessionScope(session, new(new EmbyClient(http, connection), new ServerProfile { Id = "server" }, new AccountProfile { Id = "account" }));
        var sources = (Dictionary<string, EmbySessionScope>)typeof(EmbySession).GetField("_sources", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(session)!;
        sources.Add(scope.Key, scope);
        typeof(EmbySession).GetField("_current", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(session, scope);
        using var service = new SettingsService(null!, settings);
        using var vm = new NotificationsViewModel();
        vm.Attach(session, service);
        vm.PickService = _ => Task.FromResult<NotificationServiceInfo?>(null);
        vm.ShowEditor = context =>
        {
            context.Entry.EventIds = handler.Posts.Count == 0 ? ["B"] : context.Entry.EventIds;
            context.Entry.FriendlyName = "renamed";
            return context.SaveAsync(context.Entry);
        };
        vm.Entries.Add(new(new UserNotificationInfo { Id = "notification", NotifierKey = "anonymous", EventIds = ["A"] }, "A", vm));
        await vm.EditCommand.ExecuteAsync(vm.Entries[0]);
        if (!vm.Entries[0].Info.EventIds.SequenceEqual(new[] { "B" })) throw new InvalidOperationException("R15-003 confirmed notification not retained after read-back failure");
        await vm.EditCommand.ExecuteAsync(vm.Entries[0]);
        if (handler.Posts.Count != 2 || handler.Posts.Any(post => !post.EventIds.SequenceEqual(new[] { "B" })))
            throw new InvalidOperationException("R15-003 second edit sent obsolete events");
        handler.AllowReads = true;
        await vm.ReloadAsync();
        if (!vm.Entries[0].Info.EventIds.SequenceEqual(new[] { "B" })) throw new InvalidOperationException("R15-003 successful read-back lost confirmation");
        handler.AllowReads = false;
        vm.ShowEditor = context => context.SaveAsync(context.Entry);
        await vm.AddNotificationCommand.ExecuteAsync(null);
        if (vm.CanAdd) throw new InvalidOperationException("R15-003 unrefreshed confirmed create permits duplicate create");
        var writes = handler.Posts.Count;
        await vm.AddNotificationCommand.ExecuteAsync(null);
        if (handler.Posts.Count != writes) throw new InvalidOperationException("R15-003 confirmed create was repeated");
        handler.AllowReads = true;
        await vm.ReloadAsync();
        if (!vm.CanAdd) throw new InvalidOperationException("R15-003 successful refresh does not restore create");
        Console.WriteLine("R15-003 actual Notifications VM two saves retain confirmed events after failed refresh.");

        var row = vm.Entries.Single();
        var old = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.UseConfirm((_, _, _) => old.Task);
        var abandoned = vm.DeleteCommand.ExecuteAsync(row);
        await vm.TestCommand.ExecuteAsync(row);
        Assert.True(vm.Busy && !vm.CanRun && handler.Posts.Count == writes, "等待确认时应挡住测试通知");
        settings.AggregateMode = true;
        var other = new EmbySessionScope(session, new(new EmbyClient(http, connection with { UserId = "other" }), scope.IdentityState.Server, new AccountProfile { Id = "other" }));
        sources.Add(other.Key, other);
        Assert.True(session.SelectSource(other) && !vm.IsCurrentSession, "切换默认账号后旧页面失效");
        vm.Attach(session, service, scope.Key);
        var current = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.UseConfirm((_, _, _) => current.Task);
        var pending = vm.DeleteCommand.ExecuteAsync(row);
        old.SetResult(true);
        await abandoned;
        Assert.True(vm.Busy && !vm.NoticeOpen, "旧确认不得结束新操作");
        current.SetResult(false);
        await pending;
        Assert.True(vm.CanRun && handler.Deletes.Count == 0, "过期确认和取消均不得删除");

        var notifiedWhileBusy = false;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.NoticeOpen) && vm.NoticeOpen) notifiedWhileBusy = vm.Busy;
        };
        vm.ShowEditor = _ => throw new InvalidOperationException("anonymous failure");
        await vm.EditCommand.ExecuteAsync(row);
        Assert.Equal("打开通知编辑器失败", vm.NoticeTitle);
        Assert.True(notifiedWhileBusy && vm.CanRun, "先报告错误再恢复命令");
        await vm.TestCommand.ExecuteAsync(row);
        Assert.Contains(row.DisplayName, vm.NoticeMessage);
        vm.UseConfirm((_, _, _) => Task.FromResult(true));
        await vm.DeleteCommand.ExecuteAsync(row);
        await vm.TestCommand.ExecuteAsync(row);
        Assert.Equal("/emby/Notifications/Services/Configured?Id=notification&UserId=fixture", handler.Deletes.Single(), "只删除指定账号的条目");
        Assert.True(vm.ShowEmpty && vm.CanRun, "删除后应刷新列表");
        vm.Entries.Add(row);
        session.SignOut(scope.IdentityState.Server, scope.IdentityState.Account);
        await vm.TestCommand.ExecuteAsync(row);
        Assert.False(vm.CanRun, "绑定的账号退出后不可操作");
        Assert.Equal(writes + 1, handler.Posts.Count, "仅当前列表中的条目可以发送测试");
        Console.WriteLine("通知命令通过忙碌互斥、切换账号、旧确认、取消、错误顺序、测试发送、原账号删除刷新和退出检查。");
    }
    private sealed class Capture : HttpMessageHandler
    {
        internal List<UserNotificationInfo> Posts { get; } = [];
        internal bool AllowReads { get; set; }
        internal List<string> Deletes { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.Host != "notification-recovery.invalid") throw new InvalidOperationException("only anonymous transport is allowed");
            if (request.Method == HttpMethod.Delete)
            {
                Deletes.Add(request.RequestUri.PathAndQuery);
                return new(HttpStatusCode.NoContent);
            }
            if (request.Method == HttpMethod.Post)
            {
                Posts.Add(JsonSerializer.Deserialize<UserNotificationInfo>(await request.Content!.ReadAsStringAsync(cancellationToken))!);
                return new(HttpStatusCode.NoContent) { Content = new StringContent("") };
            }
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.Contains("Notifications", StringComparison.OrdinalIgnoreCase))
            {
                var path = request.RequestUri.AbsolutePath;
                if (path.EndsWith("Services", StringComparison.Ordinal))
                    return new(HttpStatusCode.OK) { Content = new StringContent("[{\"Id\":\"anonymous\"}]", Encoding.UTF8, "application/json") };
                if (path.EndsWith("Defaults", StringComparison.Ordinal))
                    return new(HttpStatusCode.OK) { Content = new StringContent("{\"NotifierKey\":\"anonymous\",\"Enabled\":true}", Encoding.UTF8, "application/json") };
                if (AllowReads)
                    return new(HttpStatusCode.OK)
                    {
                        Content = new StringContent(Deletes.Count == 0 && path.EndsWith("Configured", StringComparison.Ordinal)
                        ? JsonSerializer.Serialize(Posts.Take(1)) : "[]", Encoding.UTF8, "application/json")
                    };
                return new(HttpStatusCode.InternalServerError) { Content = new StringContent("anonymous failure", Encoding.UTF8) };
            }
            return new(HttpStatusCode.OK) { Content = new StringContent("[]", Encoding.UTF8, "application/json") };
        }
    }
    private sealed class ForbiddenSecrets : ISecretProtector
    {
        public string Protect(string plainText) => throw new InvalidOperationException("no secret IO");
        public string Unprotect(string cipherText) => throw new InvalidOperationException("no secret IO");
    }
}
