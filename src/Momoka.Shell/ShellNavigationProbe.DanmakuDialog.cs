using System.Reflection;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task DanmakuStandalonePanelAsync()
    {
        using var fixture = CreateFixture();
        // 在播身份要带会话作用域（PlaybackService 的在播尝试按它上报）；先匿名选择夹具服务器。
        await fixture.SelectAsync();
        fixture.Settings.Mpv.Pipeline = VideoPipelineKind.Standalone;
        fixture.Settings.Danmaku.Enabled = true;
        fixture.Settings.Danmaku.AutoMatch = false;
        fixture.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
        fixture.Settings.Danmaku.Show = true;
        var paths = new AppPaths(Path.Combine(_options.Paths.Root, "danmaku-standalone-panel"));
        paths.EnsureCreated();
        using var client = new DandanPlayClient(fixture.Settings, Path.Combine(paths.Root, "cache"), new RejectNetwork(),
            credentials: new DanmakuProbeCredentials("offline-panel-app", "offline-panel-secret"));
        var shaders = new ShaderGroupResolver(fixture.Settings.Shaders);
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("独占弹幕面板探针禁止创建播放后端"),
            new PlaybackPlanner(fixture.Settings, shaders, paths.ShaderCacheDirectory, paths.ScreenshotDirectory), allowPlayback: false);
        var handle = new DanmakuPanelProbeHandle();
        Field(playback, "_current", handle);
        // 面板状态按文件代次发给当前在播句柄（CommandForActiveFileAsync）；夹具必须同时给出在播身份，
        // 否则服务层会按「已结束/未开始」拒绝，面板永远收不到第一条状态。构造不会启动后端或上报。
        var request = new PlaybackRequest { MediaUrl = new Uri("file:///C:/offline/not-played.mp4"), Title = "离线独占弹幕面板夹具" };
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var tracksType = typeof(PlaybackService).Assembly.GetType("Momoka.Playback.PlaybackTrackState")!;
        var tracks = Activator.CreateInstance(tracksType, flags, null, [new Momoka.Emby.MediaSource(), request], null)!;
        var attemptType = typeof(PlaybackService).GetNestedType("PlayingAttempt", BindingFlags.NonPublic)!;
        var attempt = Activator.CreateInstance(attemptType, flags, null,
            [handle, request, playback.Generation, tracks, fixture.Session.Capture()], null)!;
        Field(playback, "_active", attempt);
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images, shaders, fixture.Dispatcher, client);
        vm.Connect();
        var item = new EmbyItem
        {
            Type = EmbyItemType.Movie,
            Name = "匿名独占弹幕面板",
            ProviderIds = { ["Tmdb"] = "209867" }
        };
        Field(vm, "_nowPlaying", item);
        vm.ResetDanmaku(item);
        vm.DanmakuScriptReady(1L);
        var dialogRequests = 0;
        void Requested() => dialogRequests++;
        vm.DanmakuRequested += Requested;
        try
        {
            Notify(MpvDanmaku.Menu, "open");
            await UntilAsync(() => handle.PanelStates.Any(state => state.GetProperty("open").GetBoolean()));
            var opened = handle.PanelStates.Last(state => state.GetProperty("open").GetBoolean());
            var context = opened.GetProperty("context").GetString()!;
            Require(opened.GetProperty("available").GetBoolean() && opened.GetProperty("serial").GetInt64() == 1,
                "独占入口没有向视频 Lua 控件推送有效文件状态");
            Require(opened.GetProperty("defaults").GetProperty("tmdb").GetString() == "209867"
                && opened.GetProperty("defaults").GetProperty("isMovie").GetBoolean(), "独占 Lua 面板丢失电影匹配初值");
            Require(dialogRequests == 0, "独占入口仍请求宿主 ContentDialog");

            Notify(MpvDanmaku.Panel, JsonSerializer.Serialize(new { context, action = "set", key = "show", value = false }));
            await UntilAsync(() => !fixture.Settings.Danmaku.Show);
            await UntilAsync(() => handle.PanelStates.Any(state => state.GetProperty("context").GetString() == context
                && !state.GetProperty("preferences").GetProperty("show").GetBoolean()));

            Notify(MpvDanmaku.Panel, JsonSerializer.Serialize(new { context, action = "close" }));
            await UntilAsync(() => handle.PanelStates.Any(state => state.GetProperty("context").GetString() == context
                && !state.GetProperty("available").GetBoolean()));
            var stateCount = handle.PanelStates.Count;
            Notify(MpvDanmaku.Panel, JsonSerializer.Serialize(new { context, action = "set", key = "show", value = true }));
            await SettleAsync();
            Require(!fixture.Settings.Danmaku.Show && handle.PanelStates.Count == stateCount, "关闭后的旧 Lua 操作仍修改偏好或重开面板");

            Notify(MpvDanmaku.Menu, "open");
            await UntilAsync(() => handle.PanelStates.Any(state => state.GetProperty("open").GetBoolean()
                && state.GetProperty("context").GetString() != context));
            Require(dialogRequests == 0 && fixture.Actions.Plays == 0, "独占 Lua 消息路径意外打开宿主弹窗或请求播放");
            File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, "player-danmaku-panel.txt"),
                "匿名控制句柄；正式 OnVideoWindowMessage 弹幕入口→Lua 状态，设置回传修改隔离偏好，关闭后拒绝旧操作，重开分配新上下文。未创建解码器、真实服务器、HTTP、宿主 ContentDialog 或伪界面截图；本项不证明视频内像素和物理点击。Lua 菜单操作由 tools/test-uosc.py 的正式控件流程另验。\n");
        }
        finally
        {
            vm.DanmakuRequested -= Requested;
            await vm.ShutdownAsync();
        }

        void Notify(string key, string value) => Call(vm, "OnVideoWindowMessage",
            new PlaybackUpdate<(string, string)>(playback.Generation, (key, value)));
    }

    private sealed class DanmakuPanelProbeHandle : IPlaybackHandle, IPlayerControl
    {
        public List<JsonElement> PanelStates { get; } = [];
        public PlayerStatus Status { get; } = new();
        public bool HasControlChannel => true;
        public bool? PictureInHostWindow => false;
        public bool IsPaused => false;
        public event Action<bool>? PauseChanged { add { } remove { } }
        public event Action<PlayerStatus>? StatusChanged { add { } remove { } }
        public event Action<IReadOnlyList<MpvTrack>>? TracksChanged { add { } remove { } }
        public Task<double?> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult<double?>(100);
        public Task<PlaybackExit> WaitForExitAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("禁止播放");
        public Task StopAsync() => Task.CompletedTask;
        public Task ShowMessageAsync(string text) => Task.CompletedTask;
        public Task SetPropertyAsync(string name, object? value, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<MpvTrack>> GetTracksAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<MpvTrack>>([]);
        public Task<double?> GetNumberAsync(string name, CancellationToken cancellationToken) => Task.FromResult<double?>(null);
        public Task<string?> GetTextAsync(string name, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public Task<bool> CommandAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (arguments.Count == 3 && arguments[0] == "script-message" && arguments[1] == MpvDanmaku.PanelState)
            {
                using var document = JsonDocument.Parse(arguments[2]);
                PanelStates.Add(document.RootElement.Clone());
            }
            return Task.FromResult(true);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
