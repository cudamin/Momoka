using System.Globalization;
using System.Text.Json;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

public sealed partial class PlayerViewModel
{
    private string? _nativeShortcutsSent;
    private Task _nativeShortcutTail = Task.CompletedTask;

    private DispatcherTimer? _nativeShortcutLayoutTimer;
    private long _nativeShortcutWindowGeneration;
    private IntPtr _nativeShortcutWindow;
    private IntPtr _nativeShortcutLayout;
    private bool _readingNativeShortcutWindow;

    private void WatchNativeShortcutLayout()
    {
        if (_nativeShortcutLayoutTimer is null)
        {
            _nativeShortcutLayoutTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _nativeShortcutLayoutTimer.Tick += (_, _) => _ = RefreshNativeShortcutLayoutAsync();
        }
        if (!_nativeShortcutLayoutTimer.IsEnabled) _nativeShortcutLayoutTimer.Start();
    }

    private async Task RefreshNativeShortcutLayoutAsync()
    {
        if (_lifetime.IsCancellationRequested || !HeadlessPlayback || !_playback.IsPlaying)
        {
            _nativeShortcutLayoutTimer?.Stop();
            _nativeShortcutWindow = IntPtr.Zero;
            _nativeShortcutLayout = IntPtr.Zero;
            return;
        }
        if (_readingNativeShortcutWindow) return;
        var generation = _playback.Generation;
        if (_nativeShortcutWindowGeneration != generation)
        {
            _nativeShortcutWindow = IntPtr.Zero;
            _nativeShortcutLayout = IntPtr.Zero;
        }
        var layout = NativeShortcutLayout.ForWindow(_nativeShortcutWindow);
        if (layout == IntPtr.Zero)
        {
            _readingNativeShortcutWindow = true;
            try
            {
                // mpv 270367e8af player/command.c window-id and w32_common.c VOCTRL_GET_WINDOW_ID
                // expose the native HWND. Its GUI thread can use a different layout from WinUI.
                var value = await _playback.GetTextAsync("window-id").ConfigureAwait(true);
                if (_lifetime.IsCancellationRequested || generation != _playback.Generation
                    || !HeadlessPlayback || !_playback.IsPlaying) return;
                if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var window) && window > 0)
                {
                    _nativeShortcutWindowGeneration = generation;
                    _nativeShortcutWindow = new IntPtr(window);
                    layout = NativeShortcutLayout.ForWindow(_nativeShortcutWindow);
                }
            }
            finally { _readingNativeShortcutWindow = false; }
        }
        if (layout != IntPtr.Zero && layout != _nativeShortcutLayout)
        {
            _nativeShortcutLayout = layout;
            await QueueNativeShortcutsAsync(force: false, retryOnFailure: true).ConfigureAwait(true);
        }
    }

    private void NativeShortcutsChanged()
    {
        _skips.SetShortcutBindings(ShortcutBindings);
        OnPropertyChanged(nameof(ShortcutBindings));
        _ = PushNativeShortcutsAsync();
    }
    partial void OnSkipOfferedChanged(bool value) => _ = PushNativeShortcutsAsync();

    private Task PushNativeShortcutsAsync(bool force = false) => QueueNativeShortcutsAsync(force, retryOnFailure: false);

    private Task QueueNativeShortcutsAsync(bool force, bool retryOnFailure)
    {
        if (!HeadlessPlayback || !_playback.IsPlaying) return Task.CompletedTask;
        WatchNativeShortcutLayout();
        var layout = _nativeShortcutWindowGeneration == _playback.Generation ? _nativeShortcutLayout : IntPtr.Zero;
        if (layout == IntPtr.Zero) layout = NativeShortcutLayout.Current;
        var json = JsonSerializer.Serialize(VideoWindowShortcuts.Bindings(ShortcutBindings, SkipOffered,
            layout == IntPtr.Zero ? null : stroke => NativeShortcutLayout.Character(stroke, layout)));
        var context = CaptureInteraction();
        var previous = _nativeShortcutTail;
        _nativeShortcutTail = SendAsync();
        return _nativeShortcutTail;

        async Task SendAsync()
        {
            await previous.ConfigureAwait(true);
            // 比较必须等上一份写完；显示后立即关闭时，不能因为缓存仍是隐藏态而漏掉最后的恢复。
            if (!force && json == _nativeShortcutsSent) return;
            // 布局变化只会触发一次。若下发暂时失败，在同一队列位置补发一次，避免旧映射排在新映射后面。
            var attempts = retryOnFailure ? 2 : 1;
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                if (!IsCurrentPlayback(context) || !HeadlessPlayback || !_playback.IsPlaying) return;
                if (!await _playback.CommandAsync("script-message", VideoWindowContract.Shortcuts, json).ConfigureAwait(true))
                    continue;
                if (IsCurrentPlayback(context)) _nativeShortcutsSent = json;
                return;
            }
        }
    }

    internal bool CanOpenSelectionMenu(string action) => action switch
    {
        "open-episode-menu" => EpisodeControlsVisible,
        "open-audio-menu" => Tracks.Any(track => track.IsAudio),
        "open-chapter-menu" => TimelineChapters.Chapters.Count > 0,
        "open-version-menu" => VersionControlsVisible && Versions.Count > 1,
        "open-danmaku-menu" => DanmakuAvailable,
        "open-queue-menu" => CanArrangeQueue && HasPendingQueue,
        _ => true
    };

    // 轮盘档位之外也列出常用小数倍和当前微调值。打开列表不改播放速度。
    internal double[] SpeedMenuChoices() => [.. SpeedChoices.Append(1.25).Append(1.5).Append(1.75)
        .Append(SpeedValue).Distinct().Order()];

    private void OpenNativeSpeedMenu()
    {
        var choices = SpeedMenuChoices();
        var snapshot = new VideoMenuSnapshot<double>(choices);
        _speedMenu = (snapshot, CaptureInteraction());
        _ = SendMenuAsync("speed", UiText.Translate("打开倍速选择"), choices.Select((speed, index) => new UoscMenuItem(
            speed.ToString("0.0#", CultureInfo.InvariantCulture) + "×",
            $"script-message {VideoWindowContract.MenuIndex} {snapshot.ValueAt(index)}", true, speed == SpeedValue)).ToArray());
    }

    private void RunNativeShortcut(string action)
    {
        if (!HeadlessPlayback || !_playback.CanControl || !CanOpenSelectionMenu(action)) return;
        CancelSeekHold();
        if (VideoWindowShortcuts.SelectionMenuBinding(action) is { } menu)
        {
            _ = _playback.CommandAsync("script-binding", menu);
            return;
        }
        switch (action)
        {
            case "open-shortcuts": OpenNativeShortcutGuide(); break;
            case "open-queue-menu": RequestQueueManagement(); break;
            case "open-speed-menu": OpenNativeSpeedMenu(); break;
            case ShortcutCatalog.ExitPlayback: ExitNativeFullscreenOrStop(); break;
            case ShortcutCatalog.DismissSkip: DismissSkip(); break;
            case ShortcutCatalog.TakeSkip when SkipOffered: TakeSkip(); break;
            case "toggle-pause": TogglePause(); break;
            case SeekHold.Backward: SeekBackward(); break;
            case SeekHold.Forward: SeekForward(); break;
            case "seek-backward-long": SeekBackwardLong(); break;
            case "seek-forward-long": SeekForwardLong(); break;
            case "volume-up": _ = AdjustNativeVolumeAsync("5"); break;
            case "volume-down": _ = AdjustNativeVolumeAsync("-5"); break;
            case "toggle-fullscreen": ToggleNativeFullscreen(); break;
            case "toggle-mute": _ = ToggleNativeMuteAsync(); break;
            case "previous-episode": PreviousEpisode(); break;
            case "next-episode": NextEpisode(); break;
            case "toggle-pin": _ = _playback.CommandAsync("cycle", "ontop"); break;
            case PlayerMenuCatalog.BackgroundClickShortcut: ToggleBlockInactiveClickPlayback(); break;
            case "chapter-previous": StepChapter(-1); break;
            case "chapter-next": StepChapter(1); break;
            case "speed-down": NudgeSpeed(-0.1); break;
            case "speed-up": NudgeSpeed(0.1); break;
            case "speed-reset": SetSpeed(1); break;
            case "subtitle-delay-decrease": NudgeDelay(true, -0.1); break;
            case "subtitle-delay-increase": NudgeDelay(true, 0.1); break;
            case "audio-delay-decrease": NudgeDelay(false, -0.1); break;
            case "audio-delay-increase": NudgeDelay(false, 0.1); break;
            default: RunAdditionalShortcut(action); break;
        }
    }

    private async Task AdjustNativeVolumeAsync(string delta)
    {
        var context = CaptureInteraction();
        if (!await _playback.CommandAsync("no-osd", "add", "volume", delta).ConfigureAwait(true)
            || !IsCurrentInteraction(context)) return;
        await _playback.CommandAsync("script-message", "flash-elements", "volume").ConfigureAwait(true);
    }

    private async Task ToggleNativeMuteAsync()
    {
        var context = CaptureInteraction();
        await _playback.SetPropertyAsync("mute", !Status.Muted).ConfigureAwait(true);
        if (!IsCurrentInteraction(context)) return;
        await _playback.CommandAsync("script-message", "flash-elements", "volume").ConfigureAwait(true);
    }

    private Dictionary<string, Action>? _additionalShortcutHandlers;

    private Dictionary<string, Action> AdditionalShortcutHandlers => _additionalShortcutHandlers ??= new(StringComparer.Ordinal)
    {
        ["show-playback-info"] = () => MediaInfoRequested?.Invoke(),
        ["toggle-danmaku"] = ToggleDanmaku,
        ["danmaku-delay-decrease"] = () => NudgeDanmakuDelay(-0.5),
        ["danmaku-delay-increase"] = () => NudgeDanmakuDelay(0.5),
        ["danmaku-delay-reset"] = () => NudgeDanmakuDelay(-_danmaku.Delay),
        ["subtitle-delay-reset"] = () => ResetDelay(subtitle: true),
        ["audio-delay-reset"] = () => ResetDelay(subtitle: false),
        ["speed-half"] = () => SetSpeed(0.5),
        ["speed-one-and-half"] = () => SetSpeed(1.5),
        ["speed-double"] = () => SetSpeed(2)
    };

    /// <summary>自检只检查处理器在不在，不执行动作，也不接触播放后端。</summary>
    internal bool HandlesAdditionalShortcut(string action) =>
        AdditionalShortcutHandlers.ContainsKey(action) || ChapterShortcuts.Contains(action) || AdditionalShortcuts.Plan(action) is not null;

    internal bool RunAdditionalShortcut(string action)
    {
        if (!_playback.CanControl) return false;
        if (ChapterShortcuts.Contains(action))
        {
            var row = PlayerMenuCatalog.Flatten(BuildCurrentMenu()).FirstOrDefault(node => node.HostAction == action);
            if (row is not null) _ = RunMenuNodeAsync(row);
            return true;
        }
        if (AdditionalShortcutHandlers.TryGetValue(action, out var run))
        {
            run();
            return true;
        }
        if (AdditionalShortcuts.Plan(action, _playback.ManagesHdr, _playback.HdrInfo?.Source == VideoRange.Sdr) is not { } plan)
            return false;
        // 在按键这一刻捕获身份；RunMenuNodeAsync 的队列会在每一条命令前复核，防止复位落到下一集。
        _ = RunMenuNodeAsync(plan);
        return true;
    }
}
