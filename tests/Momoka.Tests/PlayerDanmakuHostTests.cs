using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Services;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class PlayerDanmakuHostTests
{
    internal static void Register()
    {
        Test("弹幕播放宿主：快照组合播放状态、窗口形态、文件代次与修订号", () =>
        {
            using var fixture = new Harness();
            fixture.Status = new PlayerStatus { Position = 150, Duration = 1200, Loaded = true };
            fixture.PictureInHostWindow = true;
            var snapshot = fixture.Host.Playback;
            Assert.True(snapshot.IsPlaying);
            Assert.True(snapshot.CanControl);
            Assert.True(snapshot.CanRender);
            Assert.True(snapshot.PictureInHostWindow);
            Assert.False(snapshot.HeadlessPlayback, "宿主窗口内的集成播放不按无头弹幕推送");
            Assert.False(snapshot.PlayingWithSvp);
            Assert.Equal(150d, snapshot.Position);
            Assert.Equal(1200d, snapshot.Duration);
            Assert.Equal(fixture.Playback.Generation, snapshot.Generation);
            Assert.Equal(fixture.Handle.FileGeneration, snapshot.ActiveFileGeneration);
            Assert.Equal(7L, snapshot.Revision);

            fixture.PictureInHostWindow = false;
            fixture.Status = new PlayerStatus { Position = 320, Duration = 1200, Loaded = true };
            fixture.Handle.FileGeneration = 3;
            var headless = fixture.Host.Playback;
            Assert.False(headless.PictureInHostWindow);
            Assert.True(headless.HeadlessPlayback);
            Assert.Equal(320d, headless.Position);
            Assert.Equal(3L, headless.ActiveFileGeneration);

            fixture.CanRender = false;
            Assert.False(fixture.Host.Playback.CanRender);
            Assert.False(fixture.Host.Playback.HeadlessPlayback, "无法渲染的播放后端不启用无头推送");

            fixture.CanRender = true;
            Assert.True(fixture.Host.IsCurrentPlayback(fixture.Host.Playback));
            var staleRevision = fixture.Host.Playback;
            fixture.Revision = 8;
            Assert.False(fixture.Host.IsCurrentPlayback(staleRevision), "修订号变化后旧快照失效");
            var fresh = fixture.Host.Playback;
            Assert.Equal(8L, fresh.Revision);
            Assert.True(fixture.Host.IsCurrentPlayback(fresh));
            Field(fixture.Playback, "_playbackGeneration", 9L);
            Assert.False(fixture.Host.IsCurrentPlayback(fresh), "播放代次变化后旧快照失效");
            Assert.Equal(9L, fixture.Host.Playback.Generation);
        });

        Test("弹幕播放宿主：视图模型关闭后旧快照即使代次与修订号相同也不再属于当前播放", () =>
        {
            using var fixture = new Harness();
            var snapshot = fixture.Host.Playback;
            Assert.True(fixture.Host.IsCurrentPlayback(snapshot));
            fixture.Alive = false;
            Assert.Equal(fixture.Playback.Generation, snapshot.Generation);
            Assert.Equal(7L, snapshot.Revision);
            Assert.False(fixture.Host.IsCurrentPlayback(snapshot), "视图模型已关闭时必须显式判活，不能靠修订号");
        });

        Test("弹幕修订号：上下文变化单调前进，回到旧上下文也必须取得新修订号", () =>
        {
            var tracker = new DanmakuRevisionTracker<(int Attempt, long Generation)>();
            var first = tracker.Next((1, 1));
            Assert.Equal(first, tracker.Next((1, 1)));
            var changed = tracker.Next((2, 1));
            Assert.True(changed > first);
            var returned = tracker.Next((1, 1));
            Assert.True(returned > changed, "上下文变回旧值后旧快照也不能重新生效");
            Assert.Equal(returned, tracker.Next((1, 1)));
        });

        Test("弹幕播放宿主：线协议命令经当前播放服务写入句柄，并遵守取消信号", () =>
        {
            using var fixture = new Harness();
            fixture.Handle.OnCommand = (arguments, _) =>
            {
                fixture.Commands.Add([.. arguments]);
                return Task.FromResult(true);
            };
            Assert.True(fixture.Host.DispatchAsync(new DanmakuCommand.Visibility(true)).GetAwaiter().GetResult());
            Assert.Equal(1, fixture.Commands.Count);
            Assert.True(new[] { "script-message", MpvDanmaku.Visibility, "yes" }.SequenceEqual(fixture.Commands[0]));

            var target = new DanmakuFileTarget(fixture.Playback.Generation, fixture.Handle.FileGeneration);
            Assert.True(fixture.Host.DispatchAsync(new DanmakuCommand.ShowText("当前文件提示", 1200, target))
                .GetAwaiter().GetResult());
            Assert.Equal(1, fixture.Handle.FileCommands.Count);
            Assert.True(new[] { "show-text", "当前文件提示", "1200" }.SequenceEqual(fixture.Commands[1]));

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var count = fixture.Commands.Count;
            Assert.False(fixture.Host.DispatchAsync(new DanmakuCommand.Visibility(true), cancelled.Token)
                .GetAwaiter().GetResult());
            Assert.Equal(count, fixture.Commands.Count);
            Assert.False(fixture.Host.CommandAsync(["show-text", "拒绝"], cancelled.Token).GetAwaiter().GetResult());
            Assert.Equal(count, fixture.Commands.Count);
            Assert.False(fixture.Host.CommandForActiveFileAsync(fixture.Playback.Generation, 0,
                ["show-text", "拒绝"], cancelled.Token).GetAwaiter().GetResult());
            Assert.Equal(count, fixture.Commands.Count);
        });

        Test("弹幕播放宿主：通知、偏好保存广播、字体目录与元数据回读", () =>
        {
            using var fixture = new Harness();
            fixture.Host.Notify(new DanmakuNotice(DanmakuNoticeLevel.Warning, "匿名弹幕失败提示"));
            Assert.Equal(1, fixture.Notices.Count);
            Assert.Equal(DanmakuNoticeLevel.Warning, fixture.Notices[0].Level);
            Assert.Equal("匿名弹幕失败提示", fixture.Notices[0].Message);

            fixture.Host.BroadcastPreferences();
            Assert.Equal(1, fixture.SettingsService.SaveCount);
            Assert.Equal(1, fixture.Broadcasts);

            Field(fixture.Fonts, "_scan", Task.FromResult(FontCatalogue.Empty));
            var catalogue = fixture.Host.GetFontsAsync().GetAwaiter().GetResult();
            Assert.Equal(0, catalogue.Families.Count);

            var unsourced = new EmbyItem { Id = "movie-1", Type = EmbyItemType.Movie };
            Assert.Null(fixture.Host.GetItemAsync(unsourced, "movie-1", "ProviderIds").GetAwaiter().GetResult());
            Assert.Equal(0, fixture.Http.TotalRequests);

            var anchor = new EmbyItem { Id = "series-anchor", Type = EmbyItemType.Series, Source = fixture.Scope };
            var series = fixture.Host.GetItemAsync(anchor, "series-1", "ProviderIds,ProductionYear,PremiereDate")
                .GetAwaiter().GetResult();
            Assert.NotNull(series);
            Assert.Equal("测试剧", series!.Name);
            Assert.Equal("209867", series.ProviderIds["Tmdb"]);
            Assert.Equal(1, fixture.Http.ItemRequests);
            Assert.Null(fixture.Host.GetItemAsync(anchor, "missing-item", "ProviderIds").GetAwaiter().GetResult());

            var seasons = fixture.Host.GetSeasonItemsAsync(anchor, "series-1").GetAwaiter().GetResult();
            Assert.Equal(1, seasons.Count);
            Assert.Equal("season-2", seasons[0].Id);
            Assert.Equal(1, fixture.Http.SeasonRequests);
            Assert.Equal(0, fixture.Host.GetSeasonItemsAsync(anchor, "missing-series").GetAwaiter().GetResult().Count);

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() =>
                fixture.Host.GetItemAsync(anchor, "series-1", "ProviderIds", cancelled.Token).GetAwaiter().GetResult());
            Assert.Throws<OperationCanceledException>(() =>
                fixture.Host.GetSeasonItemsAsync(anchor, "series-1", cancelled.Token).GetAwaiter().GetResult());
            Assert.Throws<OperationCanceledException>(() =>
                fixture.Host.GetFontsAsync(cancelled.Token).GetAwaiter().GetResult());
        });
    }

    private static void Field(object target, string name, object? value) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private sealed class Harness : IDisposable
    {
        public HostSettingsService SettingsService { get; } = new();
        public AppSettings Settings => SettingsService.Settings;
        public HostHttp Http { get; } = new();
        public FontLibrary Fonts { get; } = new();
        public PlaybackLifecycleTests.Handle Handle { get; } = new() { HasControlChannel = true, FileGeneration = 0 };
        public EmbySession Session { get; }
        public EmbySessionScope Scope { get; }
        public PlaybackService Playback { get; }
        public List<DanmakuNotice> Notices { get; } = [];
        public int Broadcasts { get; private set; }
        public PlayerStatus Status { get; set; } = new();
        public bool CanRender { get; set; } = true;
        public bool PictureInHostWindow { get; set; }
        public bool Alive { get; set; } = true;
        public long Revision { get; set; } = 7;
        public List<IReadOnlyList<string>> Commands { get; } = [];
        public PlayerDanmakuHost Host { get; }

        public Harness()
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "momoka-host-" + Guid.NewGuid().ToString("N")));
            var protector = new NoSecrets();
            Session = new EmbySession(Settings, new SettingsStore(paths, protector), new CredentialVault(protector),
                new DeviceIdentity("fixture", "fixture", "fixture", "0"), Http);
            var server = new ServerProfile { Id = "fixture-server", Name = "fixture", Url = "https://fixture.invalid" };
            var account = new AccountProfile { Id = "fixture-account", Username = "fixture" };
            var connection = new EmbyConnection(new Uri("https://fixture.invalid/emby/"), "placeholder-only",
                "fixture", "fixture", "fixture", new DeviceIdentity("fixture", "fixture", "fixture", "0"));
            var http = (EmbyHttp)typeof(EmbySession).GetField("_http", flags)!.GetValue(Session)!;
            Scope = new EmbySessionScope(Session,
                new EmbySessionScope.Identity(new EmbyClient(http, connection), server, account));
            var sources = (Dictionary<string, EmbySessionScope>)typeof(EmbySession).GetField("_sources", flags)!.GetValue(Session)!;
            sources.Add(Scope.Key, Scope);
            typeof(EmbySession).GetField("_current", flags)!.SetValue(Session, Scope);

            var shaders = new ShaderGroupResolver(Settings.Shaders);
            Playback = new PlaybackService(Session, Settings, () => throw new InvalidOperationException("测试禁止创建播放后端"),
                new PlaybackPlanner(Settings, shaders, paths.ShaderCacheDirectory, paths.ScreenshotDirectory), allowPlayback: false);
            Field(Playback, "_current", Handle);
            var request = new PlaybackRequest { MediaUrl = new Uri("file:///C:/offline/host-test.mp4"), Title = "宿主夹具" };
            var tracksType = typeof(PlaybackService).Assembly.GetType("Momoka.Playback.PlaybackTrackState")!;
            var tracks = Activator.CreateInstance(tracksType, flags, null, [new MediaSource(), request], null)!;
            var attemptType = typeof(PlaybackService).GetNestedType("PlayingAttempt", BindingFlags.NonPublic)!;
            var attempt = Activator.CreateInstance(attemptType, flags, null,
                [Handle, request, Playback.Generation, tracks, Session.Capture()], null)!;
            Field(Playback, "_active", attempt);

            Host = new PlayerDanmakuHost(Playback, SettingsService, Session, Fonts,
                notice => Notices.Add(notice), () => Broadcasts++, () => Status,
                () => CanRender, () => PictureInHostWindow, () => Revision, () => Alive);
        }

        public void Dispose() => Session.Dispose();
    }

    private sealed class NoSecrets : ISecretProtector
    {
        public string Protect(string plainText) => plainText;
        public string Unprotect(string cipherText) => cipherText;
    }

    private sealed class HostSettingsService : ISettingsService
    {
        public AppSettings Settings { get; } = new();
        public int SaveCount { get; private set; }
        public bool HasUnsavedChanges => false;
        public event EventHandler? SaveStateChanged { add { } remove { } }
        public bool TrySave() { SaveCount++; return true; }
        public void Save() => SaveCount++;
        public void ExportPreferences(string path) => throw new NotSupportedException();
        public AppSettings ReadBackup(string path) => throw new NotSupportedException();
        public ServerProfile ResolveServer(string url) => throw new NotSupportedException();
        public AccountProfile ResolveAccount(ServerProfile server, string username) => throw new NotSupportedException();
    }

    private sealed class HostHttp : HttpMessageHandler
    {
        public int ItemRequests { get; private set; }
        public int SeasonRequests { get; private set; }
        public int TotalRequests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TotalRequests++;
            var path = request.RequestUri!.AbsolutePath;
            var query = request.RequestUri.Query;
            if (path.Contains("missing", StringComparison.Ordinal) || query.Contains("missing-series", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (path.EndsWith("/Items/series-1", StringComparison.OrdinalIgnoreCase))
            {
                ItemRequests++;
                return Json(new EmbyItem
                {
                    Id = "series-1",
                    Name = "测试剧",
                    Type = EmbyItemType.Series,
                    ProductionYear = 2024,
                    PremiereDate = new DateTimeOffset(2024, 4, 7, 0, 0, 0, TimeSpan.Zero),
                    ProviderIds = { ["Tmdb"] = "209867" }
                });
            }
            if (path.EndsWith("/Items", StringComparison.OrdinalIgnoreCase))
            {
                SeasonRequests++;
                return Json(new ItemsResult
                {
                    Items =
                    [
                        new EmbyItem
                        {
                            Id = "season-2",
                            Name = "第二季",
                            Type = EmbyItemType.Season,
                            IndexNumber = 2,
                            PremiereDate = new DateTimeOffset(2025, 1, 2, 0, 0, 0, TimeSpan.Zero)
                        }
                    ]
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static Task<HttpResponseMessage> Json<T>(T value) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(value, EmbyHttp.Json), Encoding.UTF8, "application/json")
            });
    }
}
