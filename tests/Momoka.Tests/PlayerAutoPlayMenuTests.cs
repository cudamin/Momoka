using System.Reflection;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Services;

namespace Momoka.Tests;

internal static partial class PlayerVolumeGestureTests
{
    internal static int RunAutoPlayMenu(string shellPath, string sourceRoot)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine("播放连播菜单：真实编译 VM 与正式 uosc JSON；匿名内存边界，无窗口、网络、凭据或播放");
        try
        {
            using var shell = new ShellFixture(shellPath, sourceRoot);
            PlayerConstructorBoundary.Register(shell.ViewModel, shell.Dispatcher);
            RegisterAutoPlayMenu(shell);
            return TestHarness.Run();
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void RegisterAutoPlayMenu(ShellFixture shell)
    {
        foreach (var enabled in new[] { false, true })
            Case($"电影右键菜单隐藏连播，原偏好为{enabled}也保留", async () =>
            {
                using var state = new AutoPlayMenuState(shell, enabled);
                state.ChangeItem(EmbyItemType.Movie);
                using var menu = await state.OpenMenuAsync();
                CheckRows(menu, visible: false, enabled);
                Assert.Equal(enabled, state.Settings.Settings.Playback.AutoPlayNextEpisode);
                Assert.Equal(0, state.Settings.SaveCalls, "隐藏菜单不能写偏好");
            });

        Case("电影处于显式多片队列时仍隐藏自动播放下一集", async () =>
        {
            using var state = new AutoPlayMenuState(shell, enabled: true);
            var movie = state.ChangeItem(EmbyItemType.Movie);
            shell.ViewModel.GetProperty("Episodes", Members)!.SetValue(state.ViewModel,
                new UserPlaybackQueue([movie, new EmbyItem { Id = "next-movie", Type = EmbyItemType.Movie }]));
            shell.ViewModel.GetProperty("EpisodeControlsVisible", Members)!.SetValue(state.ViewModel, true);
            Assert.True((bool)shell.ViewModel.GetProperty("HasAggregateQueue", Members)!.GetValue(state.ViewModel)!,
                "反例必须确实处于电影聚合队列");
            using var menu = await state.OpenMenuAsync();
            CheckRows(menu, visible: false, enabled: true);
        });

        Case("同窗单集到电影再到单集重开菜单时即时显隐且恢复原勾选", async () =>
        {
            using var state = new AutoPlayMenuState(shell, enabled: false);
            foreach (var type in new[] { EmbyItemType.Episode, EmbyItemType.Movie, EmbyItemType.Episode })
            {
                state.ChangeItem(type);
                using var menu = await state.OpenMenuAsync();
                CheckRows(menu, visible: type == EmbyItemType.Episode, enabled: false);
                Assert.False(state.Settings.Settings.Playback.AutoPlayNextEpisode);
            }
            Assert.Equal(0, state.Settings.SaveCalls);
        });

        Case("无条目和普通视频右键菜单均无剧集专属开关", async () =>
        {
            using var state = new AutoPlayMenuState(shell, enabled: true);
            using (var empty = await state.OpenMenuAsync()) CheckRows(empty, visible: false, enabled: true);
            state.ChangeItem(EmbyItemType.Video);
            using var video = await state.OpenMenuAsync();
            CheckRows(video, visible: false, enabled: true);
        });

        Case("单集宿主菜单点击保存连播偏好，切换到电影后迟到点击不修改或保存", async () =>
        {
            using var state = new AutoPlayMenuState(shell, enabled: false);
            state.ChangeItem(EmbyItemType.Episode);
            state.ToggleFromNativeMenu();
            Assert.True(state.Settings.Settings.Playback.AutoPlayNextEpisode);
            Assert.Equal(1, state.Settings.SaveCalls);
            Assert.Equal<bool?>(true, state.Settings.SavedPreference);
            using (var episode = await state.OpenMenuAsync()) CheckRows(episode, visible: true, enabled: true);
            state.ChangeItem(EmbyItemType.Movie);
            state.ToggleFromNativeMenu();
            Assert.True(state.Settings.Settings.Playback.AutoPlayNextEpisode, "电影不能接收上一部单集菜单的连播动作");
            Assert.Equal(1, state.Settings.SaveCalls, "不可用动作不能写设置");
            Assert.Equal<bool?>(true, state.Settings.SavedPreference);
            state.ChangeItem(EmbyItemType.Episode);
            using var restored = await state.OpenMenuAsync();
            CheckRows(restored, visible: true, enabled: true);
        });
    }

    private static void CheckRows(JsonDocument menu, bool visible, bool enabled)
    {
        var rows = menu.RootElement.GetProperty("items").EnumerateArray().ToArray();
        var auto = rows.Where(row => row.GetProperty("title").GetString() == "自动播放下一集").ToArray();
        Assert.Equal(visible ? 1 : 0, auto.Length, "自动播放下一集的可见状态必须取当前条目类型");
        var skip = Array.FindIndex(rows, row => row.GetProperty("title").GetString()!.StartsWith("跳过片头片尾：", StringComparison.Ordinal));
        var info = Array.FindIndex(rows, row => row.GetProperty("title").GetString() == "播放信息…");
        Assert.True(skip >= 0 && info == skip + (visible ? 2 : 1), "隐藏后要保留跳过和播放信息且不留下空菜单行");
        Assert.True(rows[info - 1].GetProperty("separator").GetBoolean(), "播放信息前的分组线不能随开关一起消失");
        if (visible)
        {
            Assert.Equal(enabled, auto[0].GetProperty("active").GetBoolean());
            Assert.Equal("script-message " + VideoWindowContract.AutoPlayNext + " toggle", auto[0].GetProperty("value").GetString());
        }
    }

    private sealed class AutoPlayMenuState : IDisposable
    {
        private readonly ShellFixture _shell;
        private readonly EmbySession _session;
        private readonly AnonymousDanmakuDependency _danmaku;
        private readonly AutoPlayMenuHandle _handle = new();
        internal object ViewModel { get; }
        internal AutoPlayMenuSettings Settings { get; } = new();
        private PlaybackService Service { get; }

        internal AutoPlayMenuState(ShellFixture shell, bool enabled)
        {
            _shell = shell;
            Settings.Settings.Playback.AutoPlayNextEpisode = enabled;
            var secrets = new NoSecrets();
            var paths = new AppPaths(Path.Combine(shell.Root, "work", "autoplay-menu", "no-settings|no-secrets"));
            _session = new EmbySession(Settings.Settings, new SettingsStore(paths, secrets), new CredentialVault(secrets),
                new DeviceIdentity("fixture", "fixture", "fixture", "0"), new NoNetwork());
            var shaders = new ShaderGroupResolver(Settings.Settings.Shaders);
            Service = new PlaybackService(_session, Settings.Settings, () => throw new AssertionException("禁止启动播放后端"),
                new PlaybackPlanner(Settings.Settings, shaders));
            SetField(Service, "_current", _handle);
            var dispatcher = DispatchProxy.Create(shell.Dispatcher, typeof(PlayerVolumeDispatcherProxy));
            ((PlayerVolumeDispatcherProxy)dispatcher).Queue = work => SynchronizationContext.Current!.Post(_ => work(), null);
            _danmaku = new AnonymousDanmakuDependency(Settings.Settings, shell.Root);
            ViewModel = shell.Create(Service, Settings, _session, null, shaders, dispatcher, _danmaku.Client);
        }

        internal EmbyItem ChangeItem(string type)
        {
            var item = new EmbyItem { Id = Guid.NewGuid().ToString("N"), Name = "匿名播放菜单", Type = type };
            SetField(ViewModel, "_nowPlaying", item);
            _shell.ViewModel.GetProperty("CurrentItem", Members)!.SetValue(ViewModel, item);
            return item;
        }

        internal async Task<JsonDocument> OpenMenuAsync()
        {
            var before = _handle.Menus.Count;
            await (Task)_shell.Invoke(ViewModel, "PushPictureMenuAsync")!;
            Assert.Equal(before + 1, _handle.Menus.Count, "正式菜单入口必须向匿名句柄发送一份菜单");
            return JsonDocument.Parse(_handle.Menus[^1]);
        }

        internal void ToggleFromNativeMenu() => _shell.Invoke(ViewModel, "OnVideoWindowMessage",
            new PlaybackUpdate<(string, string)>(Service.Generation, (VideoWindowContract.AutoPlayNext, "toggle")));

        public void Dispose()
        {
            SetField(Service, "_current", null);
            ((CancellationTokenSource)_shell.ViewModel.GetField("_lifetime", Members)!.GetValue(ViewModel)!).Cancel();
            _session.Dispose();
            _danmaku.Dispose();
        }
    }

    private sealed class AutoPlayMenuSettings : ISettingsService
    {
        public AppSettings Settings { get; } = new();
        internal int SaveCalls { get; private set; }
        internal bool? SavedPreference { get; private set; }
        public event EventHandler? SaveStateChanged { add { } remove { } }
        public bool HasUnsavedChanges => false;
        public bool TrySave() { Save(); return true; }
        public void Save() { SaveCalls++; SavedPreference = Settings.Playback.AutoPlayNextEpisode; }
        public ServerProfile ResolveServer(string url) => throw new AssertionException("禁止账号 IO");
        public AccountProfile ResolveAccount(ServerProfile server, string username) => throw new AssertionException("禁止账号 IO");
        public void ExportPreferences(string path) => throw new AssertionException("禁止设置 IO");
        public AppSettings ReadBackup(string path) => throw new AssertionException("禁止设置 IO");
    }

    private sealed class AutoPlayMenuHandle : IPlaybackHandle, IPlayerControl
    {
        internal List<string> Menus { get; } = [];
        public bool HasControlChannel => true;
        public bool? PictureInHostWindow => true;
        public bool IsPaused => false;
        public PlayerStatus Status => new() { Loaded = true };
        public event Action<bool>? PauseChanged { add { } remove { } }
        public event Action<PlayerStatus>? StatusChanged { add { } remove { } }
        public event Action<IReadOnlyList<MpvTrack>>? TracksChanged { add { } remove { } }
        public Task<bool> CommandAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            Assert.True(arguments.Count == 3 && arguments[0] == "script-message" && arguments[1] == "open-menu",
                "夹具只接受正式菜单 JSON，拒绝媒体与其它命令");
            Menus.Add(arguments[2]);
            return Task.FromResult(true);
        }
        public Task<string?> GetTextAsync(string name, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public Task<IReadOnlyList<MpvTrack>> GetTracksAsync(CancellationToken cancellationToken) => throw new AssertionException("禁止播放读数");
        public Task<double?> GetPositionAsync(CancellationToken cancellationToken) => throw new AssertionException("禁止播放读数");
        public Task<double?> GetNumberAsync(string name, CancellationToken cancellationToken) => throw new AssertionException("禁止播放读数");
        public Task SetPropertyAsync(string name, object? value, CancellationToken cancellationToken) => throw new AssertionException("禁止播放写入");
        public Task ShowMessageAsync(string text) => throw new AssertionException("禁止原生通知");
        public Task<PlaybackExit> WaitForExitAsync(CancellationToken cancellationToken) => throw new AssertionException("禁止真实播放");
        public Task StopAsync() => throw new AssertionException("禁止真实播放");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
