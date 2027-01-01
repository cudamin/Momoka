using System.Net;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task FnNasSessionPagesAsync()
    {
        using var fixture = CreateFixture();
        fixture.Transport.Reply = FnNasSettingsReply;
        await fixture.SelectAsync("fn.invalid", "fn-user", MediaServerKind.FnNas);
        var source = fixture.Session.Capture();
        await fixture.SelectAsync("b.invalid", "b");
        var frame = AddProbeFrame();
        var record = new List<string>();
        try
        {
            await LayoutAtClientSizeAsync(frame, 1100, 900);
            var before = fixture.Transport.Requests.Count;
            var wrong = new FnNasPageRequest(typeof(FnNasPasswordPage), fixture.Services, source.Key);
            Require(frame.Navigate(typeof(FnNasPreferencesPage), wrong), "错页反例未导航");
            var old = (FnNasSessionPage)frame.Content;
            await LayoutAsync(old);
            Require(old.NavigationRequest is null && !old.ViewModel.CanUse && fixture.Transport.Requests.Count == before,
                "错页请求不应获得来源或读取权限");
            record.Add("wrong-page rejected, requests=0");
            foreach (var (type, button, reads) in new[]
            {
                (typeof(FnNasPreferencesPage), "FnNasPreferencesSave", 2),
                (typeof(FnNasLibrariesPage), "FnNasLibrariesRefresh", 1),
                (typeof(FnNasUsersPage), "FnNasUsersRefresh", 3),
                (typeof(FnNasSettingsPage), "FnNasSettingsRefresh", 3),
                (typeof(FnNasTasksPage), "FnNasTasksRefresh", 2),
                (typeof(FnNasPasswordPage), "FnNasPasswordSave", 0),
                (typeof(FnNasPreferencesPage), "FnNasPreferencesSave", 2)
            })
            {
                before = fixture.Transport.Requests.Count;
                var request = new FnNasPageRequest(type, fixture.Services, source.Key);
                Require(frame.Navigate(type, request), type.Name + " 未能进入");
                var page = (FnNasSessionPage)frame.Content;
                await UntilAsync(() => page.IsLoaded && page.ViewModel.IsReady && !page.ViewModel.Busy);
                await LayoutAsync(page);
                var action = Get<Button>(page, button);
                Require(page.GetType() == type && ReferenceEquals(page.NavigationRequest, request)
                    && page.SourceKey == source.Key && page.IsCurrentSession && page.ViewModel.CanUse
                    && !page.ViewModel.NoticeOpen && !source.IsCurrent && !old.ViewModel.CanUse
                    && !old.ViewModel.RefreshCommand.CanExecute(null), type.Name + " 来源、权限或旧页清理异常");
                Require(action.IsLoaded && action.ActualWidth > 0 && action.ActualHeight > 0 && action.Command is not null
                    && action.IsEnabled == (page is not FnNasPasswordPage), button + " 命令、布局或可用性异常");
                if (page is FnNasTasksPage tasks)
                    Require(Get<ToggleSwitch>(tasks, "FnNasTasksEnabled") is { IsOn: true, IsEnabled: true }
                        && Get<ItemsControl>(tasks, "FnNasTaskList").Items.Count == 1, "任务开关或计划列表未显示");
                var count = fixture.Transport.Requests.Count - before;
                Require(count == reads, $"{type.Name} 读取次数 {count}，预期 {reads}");
                record.Add($"{type.Name} reads={count} button={button} enabled={action.IsEnabled}");
                await SaveRenderAsync(page, $"fnnas-native-{record.Count}-{type.Name}-render.png");
                old = page;
            }
            old.Release();
            old.Release();
            Require(!old.ViewModel.CanUse && !old.ViewModel.RefreshCommand.CanExecute(null), "重复释放后仍可读取");
        }
        finally
        {
            (frame.Content as IShellContent)?.Release();
            frame.Content = null;
            _root.Children.Remove(frame);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "fnnas-native-pages.txt"), record);
        }
    }

    /// <summary>真正进入 A 的定向原生页，默认仍为 B；所有读取与写入只走拒绝真实目标的假传输。</summary>
    private async Task FnNasExplicitSourceAsync()
    {
        using var fixture = CreateFixture();
        fixture.Transport.Reply = FnNasSettingsReply;
        await fixture.SelectAsync("fn.invalid", "fn-user", MediaServerKind.FnNas);
        var source = fixture.Session.Capture();
        var account = fixture.Settings.Servers.Single(server => server.Id == source.ServerProfileId)
            .Accounts.Single(account => account.Id == source.AccountProfileId);
        account.RememberPassword = false;
        await fixture.SelectAsync("b.invalid", "b");
        Require(!source.IsCurrent && source.IsAvailable, "未建立非默认飞牛来源");

        var frame = AddProbeFrame();
        try
        {
            frame.Navigate(typeof(FnNasPreferencesPage), new FnNasPageRequest(typeof(FnNasPreferencesPage), fixture.Services, source.Key));
            var page = (FnNasPreferencesPage)frame.Content;
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
            await LayoutAsync(page);
            Require(page.ViewModel.Loaded && page.ViewModel.CanSave && page.IsCurrentSession,
                "非默认来源的播放偏好没有真正读取");
            Require(page.ViewModel.SubtitleLanguage == "zh" && page.ViewModel.AudioLanguage == "ja",
                "播放偏好不是 A 的内容");
            page.ViewModel.SubtitleLanguage = "en";
            await page.ViewModel.SaveCommand.ExecuteAsync(null);
            Require(fixture.Transport.Requests.Count(request => request == "POST /media/v/api/v1/user/info") == 1,
                "非默认来源保存未执行");
            Require(fixture.Session.Account?.Username == "b", "定向保存改了默认账号");
            await SaveRenderAsync(page, "fnnas-explicit-source-preferences-render.png");
            await VerifyInputsAsync(page, "FnNasSubtitleLanguage", "FnNasAudioLanguage");

            // 用真实飞牛来源展开原生表单；目录显隐探针使用的是 Emby 假来源，不能拿空视觉树验证圆角。
            frame.Navigate(typeof(FnNasLibrariesPage), new FnNasPageRequest(typeof(FnNasLibrariesPage), fixture.Services, source.Key));
            var libraries = (FnNasLibrariesPage)frame.Content;
            await UntilAsync(() => libraries.ViewModel.CanUse);
            await libraries.ViewModel.NewLibraryCommand.ExecuteAsync(null);
            Require(libraries.ViewModel.Editing, "飞牛媒体库编辑表单未展开");
            await VerifyInputsAsync(libraries, "FnNasLibraryCategory", "FnNasLibraryName", "FnNasMinimumFileSize");

            frame.Navigate(typeof(FnNasUsersPage), new FnNasPageRequest(typeof(FnNasUsersPage), fixture.Services, source.Key));
            var users = (FnNasUsersPage)frame.Content;
            await UntilAsync(() => users.ViewModel.CanOpenDefaults);
            users.ViewModel.NewUserCommand.Execute(null);
            Require(users.ViewModel.Editing, "飞牛用户编辑表单未展开");
            await VerifyInputsAsync(users, "FnNasUserName", "FnNasUserPassword", "FnNasUserPermission");

            frame.Navigate(typeof(FnNasSettingsPage), new FnNasPageRequest(typeof(FnNasSettingsPage), fixture.Services, source.Key));
            var settings = (FnNasSettingsPage)frame.Content;
            await UntilAsync(() => settings.ViewModel.CanSave);
            await VerifyInputsAsync(settings, "FnNasServerName", "FnNasServerLanguage", "FnNasMetadataVolume", "FnNasPlaybackCacheVolume");

            frame.Navigate(typeof(FnNasPasswordPage), new FnNasPageRequest(typeof(FnNasPasswordPage), fixture.Services, source.Key));
            var passwordPage = (FnNasPasswordPage)frame.Content;
            await LayoutAsync(passwordPage);
            await VerifyInputsAsync(passwordPage, "FnNasPasswordNew", "FnNasPasswordConfirm");
            passwordPage.ViewModel.NewPassword = passwordPage.ViewModel.ConfirmPassword = "offline-new-password";
            var entered = Pending<bool>();
            var reply = Pending<HttpResponseMessage>();
            fixture.Transport.Reply = (request, ct) =>
            {
                if (!request.RequestUri!.AbsolutePath.EndsWith("/user/passwd", StringComparison.Ordinal))
                    return FnNasSettingsReply(request, ct);
                entered.TrySetResult(true);
                return reply.Task;
            };
            var saving = passwordPage.ViewModel.SaveCommand.ExecuteAsync(null);
            await entered.Task;
            passwordPage.Release();
            reply.SetResult(FnNasEnvelope("offline-new-token"));
            await saving;
            var vault = new CredentialVault(PassthroughSecretProtector.Instance);
            Require(vault.GetAccessToken(account) == "offline-new-token" && !account.RememberPassword,
                "离页使服务端确认的新令牌未保存，或擅自记住密码");
            Require(!passwordPage.ViewModel.NoticeOpen && passwordPage.ViewModel.NewPassword.Length == 0,
                "已离开的改密页被迟到成功重新填回");
            Require(fixture.Session.Account?.Username == "b", "改密确认改了默认账号");

            using var implicitSource = new FnNasPreferencesViewModel();
            fixture.Session.SelectSource(source);
            implicitSource.Attach(fixture.Session, "");
            await implicitSource.ReloadAsync();
            fixture.Session.SelectSource(fixture.Session.Sources.Single(scope => scope.AccountProfileId != source.AccountProfileId));
            var before = fixture.Transport.Requests.Count;
            await implicitSource.ReloadAsync();
            Require(!implicitSource.CanUse && fixture.Transport.Requests.Count == before,
                "未指定来源的旧页仍能操作非默认账号");
            fixture.Session.SignOut(fixture.Settings.Servers.Single(server => server.Id == source.ServerProfileId), account);
            Require(!passwordPage.IsCurrentSession, "已退出的定向来源仍显示可用");
        }
        finally { frame.Content = null; _root.Children.Remove(frame); }

        async Task VerifyInputsAsync(FrameworkElement nativePage, params string[] names)
        {
            foreach (var width in new[] { 1100, 760 })
            {
                await LayoutAtClientSizeAsync(nativePage, width, 900);
                foreach (var name in names)
                {
                    var control = Get<Control>(nativePage, name);
                    control.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                    await LayoutAsync(control);
                    Require(control.CornerRadius == new CornerRadius(10), $"{nativePage.GetType().Name}/{name} 未接设置圆角");
                    if (control is TextBox or PasswordBox or NumberBox)
                        Require(Descendants(control).OfType<Border>().Single(border => border.Name == "BorderElement")
                            .CornerRadius == new CornerRadius(10), $"{name} 真实输入模板仍是旧圆角");
                    if (control is ComboBox)
                        Require(Descendants(control).OfType<Border>().Single(border => border.Name == "Background")
                            .CornerRadius == new CornerRadius(10), $"{name} 真实选择框模板仍是旧圆角");
                }
                await SaveProbeScreenAsync($"settings-radius-{nativePage.GetType().Name}-{width}-screen.png");
            }
        }
    }

    private static Task<HttpResponseMessage> FnNasSettingsReply(HttpRequestMessage request, CancellationToken _)
    {
        Require(request.RequestUri!.Host.EndsWith(".invalid", StringComparison.Ordinal), "飞牛设置夹具拒绝真实目标");
        if (request.RequestUri.Host != "fn.invalid") return Task.FromResult(FakeTransport.Standard(request));
        var path = request.RequestUri.AbsolutePath;
        if (path.EndsWith("System/Info/Public", StringComparison.Ordinal))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        if (path.EndsWith("/sys/version", StringComparison.Ordinal))
            return Task.FromResult(FnNasEnvelope(new { version = "0.9.8", mediasrvVersion = "0.9.8" }));
        if (path.EndsWith("/sys/config", StringComparison.Ordinal))
            return Task.FromResult(FnNasEnvelope(new { server_guid = "fn-server", server_name = "fn.invalid", supported_languages = new[] { "zh", "ja", "en" } }));
        if (path.EndsWith("/user/info", StringComparison.Ordinal))
            return Task.FromResult(FnNasEnvelope(new { guid = "fn-user", username = "fn-user", is_admin = 1, lan = "zh", audio_lan = "ja" }));
        if (path.EndsWith("/mediadb/list", StringComparison.Ordinal))
            return Task.FromResult(FnNasEnvelope(Array.Empty<object>()));
        if (path.EndsWith("/mdb/list", StringComparison.Ordinal) || path.EndsWith("/manager/user/list", StringComparison.Ordinal))
            return Task.FromResult(FnNasEnvelope(Array.Empty<object>()));
        if (path.EndsWith("/manager/template/permission", StringComparison.Ordinal))
            return Task.FromResult(FnNasEnvelope(new { media_permission = 2 }));
        if (path.EndsWith("/server/info", StringComparison.Ordinal))
            return Task.FromResult(FnNasEnvelope(new
            {
                name = "离线飞牛",
                lan = "zh",
                file_monitor = 1,
                meta_dir_vol_index = "1",
                mediasrv_cache_vol_index = "1",
                supported_languages = new[] { "zh", "en" }
            }));
        if (path.EndsWith("/server/allVols", StringComparison.Ordinal))
            return Task.FromResult(FnNasEnvelope(new { vols = new[] { new { index = "1", state = 0 } } }));
        if (path.EndsWith("/search/indexStatus", StringComparison.Ordinal))
            return Task.FromResult(FnNasEnvelope(new { rebuilding = 0 }));
        if (path.EndsWith("/task/schedule/getSetting", StringComparison.Ordinal) && request.Method == HttpMethod.Post)
            return Task.FromResult(FnNasEnvelope(new { task_switch = 1 }));
        if (path.EndsWith("/task/schedule/list", StringComparison.Ordinal) && request.Method == HttpMethod.Get)
            return Task.FromResult(FnNasEnvelope(new[] { new { name = "scrap-item" } }));
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
