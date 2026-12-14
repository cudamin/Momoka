using System.Collections;
using System.Net;
using System.Reflection;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Playback;
using Momoka.Scrobbling;
using Momoka.Services;

namespace Momoka.Tests;

/// <summary>Actual settings models with memory settings: no window, network or credential IO.</summary>
internal static class SettingsScrobblingTests
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const string NotificationLabel = "打格子失败或跳过时发送系统通知";

    internal static void RegisterState(SettingsPageStateTests.ShellFixture fixture)
    {
        TestHarness.Test("打格子设置：默认一张站点卡归入 MoviePilot，仅显示总开关且建卡不写配置", () =>
        {
            using var state = new State(fixture);
            Assert.Equal(2, state.Sections.Length);
            Assert.Equal("Bangumi 打格子", fixture.Get<string>(state.Sections[0], "Title"));
            Assert.Equal("同步通知", fixture.Get<string>(state.Sections[1], "Title"));
            Assert.True(state.Sections.All(section => fixture.Get<string>(section, "Category") == "MoviePilot"));
            var rows = fixture.List(state.Sections[0], "Rows");
            Assert.Equal(1, rows.Count);
            Assert.Equal("SettingToggleRow", rows[0]!.GetType().Name);
            Assert.False(fixture.Get<bool>(rows[0]!, "IsOn"));
            var categories = fixture.List(state.Vm, "Categories").Cast<object>().Select(entry => fixture.Get<string>(entry, "Label")).ToArray();
            Assert.False(categories.Contains("打格子"));
            Assert.True(categories.Contains("MoviePilot"));
            var oldEntry = fixture.Invoke(state.Vm, "EntryFor", "打格子");
            Assert.NotNull(oldEntry);
            Assert.Equal("MoviePilot", fixture.Get<string>(oldEntry!, "Key"));
            fixture.Set(state.Vm, "SelectedCategory", "MoviePilot");
            Assert.False(fixture.Get<bool>(state.Row("MoviePilot 连接"), "Enabled"));
            Assert.Equal("Visible", fixture.Get<object>(state.Sections[0], "SectionVisibility").ToString());
            Assert.Equal("Collapsed", fixture.Get<object>(state.Sections[1], "SectionVisibility").ToString());
            Assert.Equal(0, fixture.List(state.Sections[1], "Rows").Count);
            Assert.Equal(0, state.Settings.TrySaveCalls);
        });
        TestHarness.Test("打格子设置：Bangumi 开启时显示通知开关，拨动即时保存且不断开当前连接", () =>
        {
            using var state = new State(fixture);
            using var bangumi = new BangumiClient();
            using var service = new ScrobblingService(state.Settings.Settings, PassthroughSecretProtector.Instance, bangumi);
            var checks = 0;
            fixture.Invoke(state.Vm, "UseScrobbling", service, (Func<Task>)(() => { checks++; return Task.CompletedTask; }));
            var bangumiToggle = state.Row("启用 Bangumi 打格子");
            Assert.False(state.ContainsRow(NotificationLabel));
            fixture.Set(bangumiToggle, "IsOn", true);
            var row = state.Row(NotificationLabel);
            Assert.False(fixture.Get<bool>(row, "IsOn"));
            fixture.Set(row, "IsOn", true);
            Assert.True(state.Settings.Settings.Scrobbling.NotifyOnFailure);
            Assert.Equal(2, state.Settings.TrySaveCalls);
            Assert.Equal(1, checks);
            Assert.Equal(ScrobblingConnectionState.Unchecked, service.BangumiConnection);

            fixture.Set(bangumiToggle, "IsOn", false);
            Assert.False(state.ContainsRow(NotificationLabel));
            fixture.Set(row, "IsOn", false);
            Assert.Equal(3, state.Settings.TrySaveCalls);
            Assert.True(state.Settings.Settings.Scrobbling.NotifyOnFailure);
            fixture.Set(bangumiToggle, "IsOn", true);
            Assert.True(fixture.Get<bool>(state.Row(NotificationLabel), "IsOn"));
            Assert.Equal(4, state.Settings.TrySaveCalls);
        });
        TestHarness.Test("打格子设置：开关原地收放，Bangumi 密钥草稿跨关闭和重新启用保留", () =>
        {
            using var state = new State(fixture);
            var cards = fixture.List(state.Vm, "Sections");
            var rows = fixture.List(state.Sections[0], "Rows");
            var toggle = rows[0]!;
            fixture.Set(toggle, "IsOn", true);
            var secret = state.Row("Bangumi Access Token");
            fixture.Set(secret, "Draft", "uncommitted-scrobbling-placeholder");
            fixture.Invoke(state.Vm, "RefreshScrobblingRows");
            Assert.True(ReferenceEquals(secret, state.Row("Bangumi Access Token")));
            fixture.Set(toggle, "IsOn", false);
            Assert.Equal(1, rows.Count);
            fixture.Command(secret, "CommitCommand").Execute(null);
            fixture.Command(secret, "ClearCommand").Execute(null);
            Assert.Equal("", state.Settings.Settings.Scrobbling.Bangumi.ProtectedAccessToken);
            fixture.Set(toggle, "IsOn", true);
            Assert.True(ReferenceEquals(secret, state.Row("Bangumi Access Token")));
            Assert.Equal("uncommitted-scrobbling-placeholder", fixture.Get<string>(secret, "Draft"));
            Assert.True(ReferenceEquals(cards, fixture.List(state.Vm, "Sections")));
            Assert.True(ReferenceEquals(rows, fixture.List(state.Sections[0], "Rows")));
            Assert.Equal(3, state.Settings.TrySaveCalls);
        });
        TestHarness.Test("打格子设置：自动匹配不显示手动关联入口或旧关联行", () =>
        {
            using var state = new State(fixture, bangumi: true);
            fixture.Invoke(state.Vm, "RefreshScrobblingRows");
            var rows = state.Rows();
            Assert.False(rows.Any(row => fixture.Get<string>(row, "Label") == "添加作品关联"));
            Assert.False(rows.Any(row => row.GetType().GetProperty("ActionLabel", Members) is { } property
                && property.GetValue(row) is string actionLabel && actionLabel is "添加关联" or "移除关联"));
        });
        TestHarness.Test("打格子设置：不显示媒体用户名，Bangumi 登录状态和重新验证始终可见", () =>
        {
            using var state = new State(fixture, bangumi: true);
            Assert.False(state.Rows().Any(row => fixture.Get<string>(row, "Label") == "媒体服务器用户名"));
            var row = state.Row("Bangumi 连接状态");
            Assert.Equal("尚未验证", fixture.Get<string>(row, "Value"));
            Assert.Equal("重新验证", fixture.Get<string>(row, "ActionLabel"));
        });
        TestHarness.Test("打格子设置：重新 Attach 后密钥行只写入新设置对象", () =>
        {
            using var state = new State(fixture, bangumi: true);
            var stale = state.Row("Bangumi Access Token");
            var old = state.Settings.Settings.Scrobbling.Bangumi;
            old.ProtectedAccessToken = "old-encrypted-placeholder";
            var next = new SettingsPageStateTests.FakeSettings();
            next.Settings.Scrobbling.Bangumi.Enabled = true;
            fixture.Attach(state.Vm, next, fixture.NewLauncher());
            state.Vm.GetType().GetField("_secretProtector", Members)!
                .SetValue(state.Vm, PassthroughSecretProtector.Instance);
            fixture.List(state.Vm, "Sections").Clear();
            foreach (var section in ((IEnumerable)fixture.Invoke(state.Vm, "ScrobblingSections")!).Cast<object>())
                fixture.List(state.Vm, "Sections").Add(section);
            var secret = state.Row("Bangumi Access Token");
            fixture.Set(secret, "Draft", "new-scrobbling-placeholder");
            fixture.Command(secret, "CommitCommand").Execute(null);
            Assert.Equal("old-encrypted-placeholder", old.ProtectedAccessToken);
            Assert.Equal("new-scrobbling-placeholder", next.Settings.Scrobbling.Bangumi.ProtectedAccessToken);
            fixture.Command(stale, "ClearCommand").Execute(null);
            Assert.Equal("new-scrobbling-placeholder", next.Settings.Scrobbling.Bangumi.ProtectedAccessToken);
        });
        TestHarness.Test("打格子设置：令牌保存、验证和重开后保留密文，空白保存不覆盖，手动清除才移除", () =>
        {
            var directory = Directory.CreateTempSubdirectory("momoka-bangumi-token-");
            try
            {
                const string marker = "anonymous-bangumi-entry-test";
                var paths = new Infrastructure.AppPaths(directory.FullName);
                var store = new SettingsStore(paths, PassthroughSecretProtector.Instance);
                using var settings = new SettingsService(store, store.Load());
                settings.Settings.Scrobbling.Bangumi.Enabled = true;
                using var vm = (IDisposable)fixture.NewViewModel();
                fixture.Attach(vm, settings, fixture.NewLauncher());
                object SecretRow() => ((IEnumerable)fixture.Invoke(vm, "ScrobblingSections")!).Cast<object>()
                    .SelectMany(card => fixture.List(card, "Rows").Cast<object>())
                    .Single(row => fixture.Get<string>(row, "Label") == "Bangumi Access Token");
                var secret = SecretRow();
                fixture.Set(secret, "Draft", marker);
                fixture.Command(secret, "CommitCommand").Execute(null);
                var ciphertext = settings.Settings.Scrobbling.Bangumi.ProtectedAccessToken;
                Assert.True(ciphertext.Length > 0 && ciphertext != marker);
                Assert.DoesNotContain(marker, File.ReadAllText(paths.SettingsFile));
                Assert.Equal("", fixture.Get<string>(secret, "Draft"));
                Assert.Equal("••••••••", fixture.Get<string>(secret, "DisplayPlaceholder"));
                fixture.Set(secret, "Draft", " ");
                fixture.Command(secret, "CommitCommand").Execute(null);
                using var reloaded = new SettingsService(store, store.Load());
                Assert.Equal(ciphertext, reloaded.Settings.Scrobbling.Bangumi.ProtectedAccessToken);
                fixture.Attach(vm, reloaded, fixture.NewLauncher());
                secret = SecretRow();
                Assert.Equal("", fixture.Get<string>(secret, "Draft"));
                Assert.Equal("••••••••", fixture.Get<string>(secret, "DisplayPlaceholder"));
                var transport = new StubTransport().Fail("https://api.bgm.tv/v0/me", HttpStatusCode.Unauthorized);
                using var http = new HttpClient(transport);
                using var api = new BangumiClient(http);
                var protector = (ISecretProtector)vm.GetType().GetField("_secretProtector", Members)!.GetValue(vm)!;
                Assert.Equal(marker, protector.Unprotect(ciphertext));
                using var service = new ScrobblingService(reloaded.Settings, protector, api);
                service.CheckConnectionsAsync(CancellationToken.None).GetAwaiter().GetResult();
                Assert.Equal(1, transport.Total);
                Assert.Equal(ScrobblingConnectionState.SignedOut, service.BangumiConnection);
                Assert.Equal(ciphertext, reloaded.Settings.Scrobbling.Bangumi.ProtectedAccessToken);
                fixture.Command(secret, "ClearCommand").Execute(null);
                Assert.Equal("", store.Load().Scrobbling.Bangumi.ProtectedAccessToken);
                Assert.True(fixture.Get<string>(secret, "DisplayPlaceholder") != "••••••••");
            }
            finally { directory.Delete(recursive: true); }
        });
        TestHarness.Test("打格子设置：磁盘保存失败时继续用原令牌，保留替换草稿供重试", () =>
        {
            using var state = new State(fixture, bangumi: true);
            var config = state.Settings.Settings.Scrobbling.Bangumi;
            config.ProtectedAccessToken = "previous-placeholder";
            state.Vm.GetType().GetField("_secretProtector", Members)!.SetValue(state.Vm, PassthroughSecretProtector.Instance);
            var secret = state.Row("Bangumi Access Token");
            state.Settings.NextSaveSucceeds = false;
            fixture.Command(secret, "ClearCommand").Execute(null);
            Assert.Equal("previous-placeholder", config.ProtectedAccessToken);
            fixture.Set(secret, "Draft", "replacement-placeholder");
            fixture.Command(secret, "CommitCommand").Execute(null);
            Assert.Equal("previous-placeholder", config.ProtectedAccessToken);
            Assert.Equal("replacement-placeholder", fixture.Get<string>(secret, "Draft"));
            state.Settings.NextSaveSucceeds = true;
            fixture.Command(secret, "CommitCommand").Execute(null);
            Assert.Equal("replacement-placeholder", config.ProtectedAccessToken);
            Assert.Equal("", fixture.Get<string>(secret, "Draft"));
        });
        TestHarness.Test("打格子设置：连接状态显示真实检查结果，重验和保存密钥触发自动检查", () =>
        {
            using var state = new State(fixture, bangumi: true);
            using var bangumi = new BangumiClient();
            using var service = new ScrobblingService(state.Settings.Settings, PassthroughSecretProtector.Instance, bangumi);
            var checks = 0;
            fixture.Invoke(state.Vm, "UseScrobbling", service, (Func<Task>)(() => { checks++; return Task.CompletedTask; }));
            service.CheckConnectionsAsync(CancellationToken.None).GetAwaiter().GetResult();
            fixture.Invoke(state.Vm, "RefreshScrobblingRows");
            Assert.Equal("未配置密钥", fixture.Get<string>(state.Row("Bangumi 连接状态"), "Value"));
            fixture.Command(state.Row("Bangumi 连接状态"), "RunCommand").Execute(null);
            Assert.Equal(1, checks);
            state.Vm.GetType().GetField("_secretProtector", Members)!.SetValue(state.Vm, PassthroughSecretProtector.Instance);
            var secret = state.Row("Bangumi Access Token");
            fixture.Set(secret, "Draft", "synthetic-check-placeholder");
            fixture.Command(secret, "CommitCommand").Execute(null);
            Assert.Equal(2, checks);
        });
        TestHarness.Test("打格子设置：站点卡的查看记录按钮带出记录", () =>
        {
            using var state = new State(fixture, bangumi: true);
            using var bangumi = new BangumiClient();
            using var service = new ScrobblingService(state.Settings.Settings, PassthroughSecretProtector.Instance, bangumi);
            var viewed = 0;
            fixture.Invoke(state.Vm, "UseScrobbling", service, (Func<Task>)(() => Task.CompletedTask));
            fixture.Invoke(state.Vm, "UseScrobblingRecords", (Action)(() => viewed++));
            fixture.Invoke(state.Vm, "RefreshScrobblingRows");
            var label = "Bangumi 同步记录";
            Assert.Equal("查看记录", fixture.Get<string>(state.Row(label), "ActionLabel"));
            Assert.Contains(label, fixture.Get<string>(state.Row(label), "ActionAutomationName"));
            fixture.Command(state.Row(label), "RunCommand").Execute(null);
            Assert.Equal(1, viewed);
        });
        TestHarness.Test("打格子设置：显示本站最近结果，关闭 MoviePilot 和站点后仍可查看已有记录", () =>
        {
            using var state = new State(fixture, bangumi: true);
            fixture.Set(state.Row("MoviePilot 连接"), "Enabled", true);
            fixture.Set(state.Vm, "SelectedCategory", "MoviePilot");
            using var playback = new PlaybackLifecycleTests.Fixture();
            playback.Transport.Reply = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            var transport = new StubTransport();
            using var http = new HttpClient(transport);
            using var bangumi = new BangumiClient(http);
            using var service = new ScrobblingService(state.Settings.Settings, PassthroughSecretProtector.Instance, bangumi);
            var viewed = 0;
            fixture.Invoke(state.Vm, "UseScrobbling", service, (Func<Task>)(() => Task.CompletedTask));
            fixture.Invoke(state.Vm, "UseScrobblingRecords", (Action)(() => viewed++));

            var scope = playback.Session.Capture();
            var episode = PlaybackLifecycleTests.Ticket("episode");
            episode.Item.Type = EmbyItemType.Episode;
            episode.Item.IndexNumber = 1;
            episode.Item.ParentIndexNumber = 1;
            episode.Item.SeriesId = "series";
            scope.Bind(episode.Item);
            var request = new PlaybackRequest
            {
                Title = "匿名剧集",
                MediaUrl = new Uri("https://media.invalid/episode"),
                ItemId = episode.Item.Id,
                RunTimeTicks = TimeSpan.TicksPerSecond * 100
            };
            Assert.Null(service.CreateAttempt(episode, scope, request));
            state.Settings.Settings.Scrobbling.Bangumi.ProtectedAccessToken = "synthetic-bangumi-placeholder";
            service.ConfigurationChanged();
            var attempt = service.CreateAttempt(episode, scope, request);
            Assert.NotNull(attempt);
            attempt!.FinishAsync(90, true).GetAwaiter().GetResult();
            Assert.Equal(0, transport.Total);
            Assert.Equal(ScrobblingRecordOutcome.Failed, service.GetRecords().Single().Outcome);
            fixture.Invoke(state.Vm, "RefreshScrobblingRows");

            var record = state.Row("Bangumi 同步记录");
            Assert.Equal("自动匹配读取媒体库信息失败，已跳过同步", fixture.Get<string>(record, "Value"));
            fixture.Set(state.Row("MoviePilot 连接"), "Enabled", false);
            Assert.False(state.Settings.Settings.MoviePilot.Enabled);
            Assert.Equal("MoviePilot", fixture.Get<string>(state.Vm, "SelectedCategory"));
            Assert.Equal("Visible", fixture.Get<object>(state.Sections[0], "SectionVisibility").ToString());
            Assert.True(state.ContainsRow("Bangumi 连接状态"));
            fixture.Set(state.Row("启用 Bangumi 打格子"), "IsOn", false);
            Assert.True(ReferenceEquals(record, state.Row("Bangumi 同步记录")));
            Assert.False(state.ContainsRow("Bangumi 连接状态"));
            fixture.Command(record, "RunCommand").Execute(null);
            fixture.Invoke(state.Vm, "Cancel");
            fixture.Command(record, "RunCommand").Execute(null);
            Assert.Equal(1, viewed);
        });
        TestHarness.Test("打格子设置：验证中拒绝复点，完成后恢复手动验证", () =>
        {
            using var state = new State(fixture, bangumi: true);
            using var bangumi = new BangumiClient();
            using var service = new ScrobblingService(state.Settings.Settings, PassthroughSecretProtector.Instance, bangumi);
            var checks = 0;
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Invoke(state.Vm, "UseScrobbling", service, (Func<Task>)(() => { checks++; return pending.Task; }));
            var status = state.Row("Bangumi 连接状态");
            var command = fixture.Command(status, "RunCommand");
            var first = (Task)fixture.Invoke(state.Vm, "CheckScrobblingConnectionsAsync", true)!;
            Assert.False(first.IsCompleted);
            Assert.Contains("当前操作完成后可重新验证。", fixture.Get<string>(status, "Note"));
            command.Execute(null);
            Assert.Equal(1, checks);
            pending.SetResult();
            first.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Assert.DoesNotContain("当前操作完成后可重新验证。", fixture.Get<string>(status, "Note"));
            command.Execute(null);
            Assert.Equal(2, checks);
        });
    }

    internal static void RegisterSearch(SettingsPageStateTests.ShellFixture fixture)
    {
        TestHarness.Test("打格子搜索：中英文命中站点启用开关，跳到 MoviePilot", () =>
        {
            using var state = new State(fixture);
            const string Bangumi = "启用 Bangumi 打格子";
            var language = LanguageOf(state);
            var original = language.GetValue(null);
            try
            {
                language.SetValue(null, UiLanguages.Chinese);
                fixture.Set(state.Vm, "SettingsSearchQuery", "打格子");
                var chinese = state.Results().Single(result => fixture.Get<string>(result, "Label") == Bangumi);
                Assert.False(state.Results().Any(result => fixture.Get<string>(result, "Label") == "打格子"));
                Assert.Equal("MoviePilot", fixture.Get<string>(chinese, "CategoryKey"));
                language.SetValue(null, UiLanguages.English);
                fixture.Set(state.Vm, "SettingsSearchQuery", "Scrobbling");
                var english = state.Results().Single(result => fixture.Get<string>(result, "Label") == Bangumi);
                Assert.Equal("Enable Bangumi scrobbling", fixture.Get<string>(english, "DisplayLabel"));
                Assert.Equal("MoviePilot / Bangumi scrobbling", fixture.Get<string>(english, "DisplayLocation"));
                Assert.Equal("MoviePilot", fixture.Get<string>(english, "CategoryKey"));
                Assert.True((bool)fixture.Invoke(state.Vm, "SelectSettingsSearchResult", english)!);
                Assert.Equal("MoviePilot", fixture.Get<string>(state.Vm, "SelectedCategory"));
            }
            finally { language.SetValue(null, original); }
        });
        TestHarness.Test("打格子搜索：中英文命中通知开关，停用站点后撤销旧结果", () =>
        {
            using var state = new State(fixture, bangumi: true);
            var language = LanguageOf(state);
            var original = language.GetValue(null);
            try
            {
                language.SetValue(null, UiLanguages.Chinese);
                fixture.Set(state.Vm, "SettingsSearchQuery", NotificationLabel);
                Assert.Equal(NotificationLabel, fixture.Get<string>(state.Results().Single(), "DisplayLabel"));
                language.SetValue(null, UiLanguages.English);
                fixture.Set(state.Vm, "SettingsSearchQuery", "Windows notification");
                var result = state.Results().Single(entry => fixture.Get<string>(entry, "Label") == NotificationLabel);
                Assert.Equal("Show a Windows notification when scrobbling fails or is skipped", fixture.Get<string>(result, "DisplayLabel"));
                Assert.True((bool)fixture.Invoke(state.Vm, "SelectSettingsSearchResult", result)!);
                Assert.Equal("MoviePilot", fixture.Get<string>(state.Vm, "SelectedCategory"));
                fixture.Set(state.Row("启用 Bangumi 打格子"), "IsOn", false);
                Assert.False(state.Results().Any(entry => fixture.Get<string>(entry, "Label") == NotificationLabel));
                Assert.False((bool)fixture.Invoke(state.Vm, "SelectSettingsSearchResult", result)!);
                fixture.Set(state.Row("启用 Bangumi 打格子"), "IsOn", true);
                Assert.True(state.Results().Any(entry => fixture.Get<string>(entry, "Label") == NotificationLabel));
            }
            finally { language.SetValue(null, original); }
        });
        TestHarness.Test("打格子搜索：凭据草稿不索引，开关收起撤销旧密钥建议", () =>
        {
            using var state = new State(fixture, bangumi: true);
            state.Settings.Settings.Scrobbling.Bangumi.ProtectedAccessToken = "private-scrobbling-ciphertext";
            var secret = state.Row("Bangumi Access Token");
            fixture.Set(secret, "Draft", "private-scrobbling-draft");
            foreach (var text in new[] { "private-scrobbling-ciphertext", "private-scrobbling-draft" })
            {
                fixture.Set(state.Vm, "SettingsSearchQuery", text);
                Assert.Equal(0, state.Results().Count());
            }
            fixture.Set(state.Vm, "SettingsSearchQuery", "Bangumi Access Token");
            var suggestion = state.Results().Single(result => ReferenceEquals(secret, fixture.Get<object>(result, "Row")));
            fixture.Set(state.Row("启用 Bangumi 打格子"), "IsOn", false);
            Assert.Equal(0, state.Results().Count());
            Assert.False((bool)fixture.Invoke(state.Vm, "SelectSettingsSearchResult", suggestion)!);
            fixture.Set(state.Row("启用 Bangumi 打格子"), "IsOn", true);
            Assert.True(state.Results().Any(result => ReferenceEquals(secret, fixture.Get<object>(result, "Row"))));
            Assert.Equal("private-scrobbling-draft", fixture.Get<string>(secret, "Draft"));
        });
    }

    private static PropertyInfo LanguageOf(State state) => state.Vm.GetType().Assembly
        .GetType("Momoka.Shell.Localization.UiText", true)!.GetProperty("Language", BindingFlags.Static | BindingFlags.Public)!;

    private sealed class State : IDisposable
    {
        private readonly SettingsPageStateTests.ShellFixture _fixture;
        internal object Vm { get; }
        internal SettingsPageStateTests.FakeSettings Settings { get; } = new();
        internal object[] Sections { get; }
        internal State(SettingsPageStateTests.ShellFixture fixture, bool bangumi = false)
        {
            _fixture = fixture;
            Settings.Settings.Scrobbling.Bangumi.Enabled = bangumi;
            Vm = fixture.NewViewModel();
            fixture.Attach(Vm, Settings, fixture.NewLauncher());
            fixture.List(Vm, "Sections").Add(fixture.Invoke(Vm, "MoviePilotCard")!);
            Sections = ((IEnumerable)fixture.Invoke(Vm, "ScrobblingSections")!).Cast<object>().ToArray();
            foreach (var section in Sections) fixture.List(Vm, "Sections").Add(section);
        }
        internal object Row(string label) => _fixture.List(Vm, "Sections").Cast<object>()
            .SelectMany(section => _fixture.List(section, "Rows").Cast<object>())
            .Single(row => _fixture.Get<string>(row, "Label") == label);
        internal object[] Rows() => _fixture.List(Vm, "Sections").Cast<object>()
            .SelectMany(section => _fixture.List(section, "Rows").Cast<object>())
            .ToArray();
        internal bool ContainsRow(string label) => Rows().Any(row => _fixture.Get<string>(row, "Label") == label);
        internal IEnumerable<object> Results() => _fixture.List(Vm, "SettingsSearchResults").Cast<object>();
        public void Dispose() => ((IDisposable)Vm).Dispose();
    }
}
