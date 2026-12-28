using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Momoka.Diagnostics;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Windowing;

namespace Momoka.Shell.Views;

public sealed partial class PlayerPage
{
    private void SetPaused(bool paused)
    {
        if (PauseRequested is { } sink)
        {
            sink(paused);
            return;
        }

        _freezePauseWrite = ViewModel.SetFrozenPausedAsync(_resizeFreezeContext, paused);
    }

    private void BeginResizeFreeze()
    {
        if (_resizePaused) return;
        if (!ResizeFreeze.Freezes(ViewModel.Paused, _onStage, ViewModel.PictureInHostWindow)) return;

        _resizePaused = true;
        _resizePauseContext = ViewModel.CaptureInteraction();
        _resizeFreezeContext = ViewModel.CaptureFreeze();
        _freezePauseAccepted = PauseRequested is not null;
        _resizeFreeze = FreezeForResizeAsync();
    }

    private async Task FreezeForResizeAsync()
    {
        // 与抓帧那一趟同一笔账：暂停徽标不该冒出来（见 PlayerPage.Muted 与 HandoffPulseMuteMilliseconds）。
        _handoffMutedAt = Now;
        SetPaused(true);
        if (PauseRequested is null) _freezePauseAccepted = await _freezePauseWrite.ConfigureAwait(true);

        // 命令已确认，再等状态观察到暂停后抓帧；确认失败不取得恢复责任。
        // 上限只给 12 拍（约 190ms）：真等不到也照走，坏处不过是覆盖层上那帧还在动，
        // 不至于把用户松手那一下拖住。
        for (var step = 0; step < 12 && !ViewModel.Paused; step++)
            await Task.Delay(16);
    }

    /// <summary>
    /// 松手之后替用户放开（2026-11-08 起固定如此：设置里那一格已删，冻过的那一趟收尾就接着放）。
    /// <para>
    /// <b>先等我们那一下 <c>pause=yes</c> 落地再发放开</b>：两条命令要是次序倒了，净结果就是「停着」，
    /// 而此后没有任何人会再来放开它 —— 那正是这条路上唯一一个不可接受的坏法。等错方向不花钱：
    /// 那时它顶多多停几十毫秒，而这段本来就被覆盖层盖着。
    /// </para>
    /// <para>
    /// 放开之后还要等状态真的翻过来才报「收尾完了」，因为读它的人（探针、自检）要的是屏上的事实，
    /// 而 mpv 把 <c>pause</c> 报回来还隔着一次往返。
    /// </para>
    /// </summary>
    private async Task ReleaseResizeFreezeAsync()
    {
        if (!_resizePaused) return;
        var generation = _resizeGeneration;
        var context = _resizePauseContext;
        var window = _window;
        var freeze = _resizeFreeze;
        await freeze;
        if (!_resizePaused || generation != _resizeGeneration || _resizeLoop
            || !ReferenceEquals(freeze, _resizeFreeze)) return;
        if (!Attached || _window != window || window?.Handle == IntPtr.Zero || !_onStage
            || !(PauseRequested is not null ? ViewModel.IsCurrentInteraction(context) : ViewModel.IsCurrentFreeze(_resizeFreezeContext)))
        {
            _resizePaused = false;
            return;
        }
        // 放开只对「真的冻过、而且那一下暂停是我们发的」这一趟：`_resizePaused` 已在上面判过，
        // `_freezePauseAccepted` 是「暂停指令确实落地了」—— 没落地就没有可放开的东西。
        var resume = _freezePauseAccepted;
        _resizePaused = false;
        if (!resume) return;
        _handoffMutedAt = Now;
        SetPaused(false);
        if (PauseRequested is null) await _freezePauseWrite.ConfigureAwait(true);
        for (var step = 0; step < 12 && generation == _resizeGeneration
             && (PauseRequested is not null ? ViewModel.IsCurrentInteraction(context) : ViewModel.IsCurrentFreeze(_resizeFreezeContext)) && ViewModel.Paused; step++)
            await Task.Delay(16);
    }

    private bool CanHandlePlaybackShortcuts => Attached && _window is not null && Visibility == Visibility.Visible
        && !_inputSuspended && !DanmakuInputFocused && !_holds.HasFlag(ChromeHold.Menu) && !_chrome.PictureMenuOpen;

    internal void OnPreviewShortcut(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || !CanHandlePlaybackShortcuts)
        {
            _pendingModifierShortcut = null;
            return;
        }
        if (!ShortcutCommand(e.Key, out var wake, e.KeyStatus.IsExtendedKey, e.KeyStatus.WasKeyDown,
            respectFocusedControl: true, noticeOnly: !ReferenceEquals(sender, this))) return;

        // 在焦点控件的 KeyDown 前接手，避免同一键既移动滑条／按下按钮，又执行一次快捷键。
        e.Handled = true;
        WakeForShortcut(e.Key, wake);
    }

    internal void OnPreviewShortcutKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (!ReferenceEquals(sender, this) && !CanHandlePlaybackShortcuts) return;
        if (!ReleaseShortcutKey(e.Key, e.KeyStatus.IsExtendedKey, out var wake)) return;
        e.Handled = true;
        WakeForShortcut(e.Key, wake);
    }

    private bool ReleaseShortcutKey(VirtualKey key, bool extended, out bool wake)
    {
        wake = false;
        if (Attached) ViewModel.ReleaseSeekKey((int)key);
        // 已交给提示的按键，松开也不能点焦点按钮。
        var promptReleased = _promptKeys.Remove((key, extended));
        if (_pendingModifierShortcut is not { } pending || pending.Key != key || pending.Extended != extended)
            return promptReleased;

        _pendingModifierShortcut = null;
        if (!CanHandlePlaybackShortcuts || !ViewModel.IsCurrentInteraction(pending.Context)
            || ViewModel.CaptureFreeze().FileGeneration != pending.File
            || LookupShortcut(pending.Stroke) != pending.Action)
            return promptReleased;

        return ExecuteShortcut(pending.Action, key, repeated: false, out wake);
    }

    private void WakeForShortcut(VirtualKey key, bool wake, bool fallback = false)
    {
        if (wake && _cursorHidden) _woke = fallback ? $"按键 {key}（Win32 兜底）" : $"按键 {key}";
        if (wake && _chrome.WakeFully(Now)) Render();
    }

    private void OnPlaybackWindowFocusChanged(bool active)
    {
        if (!active) _pendingModifierShortcut = null;
    }

    private bool FocusedControlOwnsKey(KeyStroke stroke, string? action)
    {
        if (stroke.Ctrl || stroke.Alt || stroke.Shift) return false;

        // Tab 焦点保留按钮激活、音量和倍速的键盘调整；进度条与指针焦点继续走播放快捷键。
        var controlOwnsKey = FocusedElement switch
        {
            ButtonBase { FocusState: FocusState.Keyboard } => stroke.Key == "Space",
            Slider { FocusState: FocusState.Keyboard } slider when !ReferenceEquals(slider, SeekSlider)
                => stroke.Key is "Left" or "Right" or "Up" or "Down" or "Home" or "End",
            _ => false
        };
        return controlOwnsKey && (action is null || !ViewModel.ShortcutBindings.TryGetValue(action, out var value)
            || !ShortcutCatalog.TryParse(value, out var stored) || stored != stroke);
    }

    private void ExitFullscreenOrStop()
    {
        if (ViewModel.NativeWindowPlayback) ViewModel.ExitNativeFullscreenOrStop();
        else if (_window!.Fullscreen || FullscreenWanted == true) SetFullscreen(false);
        else ViewModel.Stop();
    }

    private readonly HashSet<(VirtualKey Key, bool Extended)> _promptKeys = [];
    private ModifierShortcut? _pendingModifierShortcut;
    private readonly record struct ModifierShortcut(VirtualKey Key, bool Extended, KeyStroke Stroke, string Action,
        PlayerViewModel.InteractionContext Context, long? File);

    private string? LookupShortcut(KeyStroke stroke) =>
        ShortcutCatalog.Lookup(ViewModel.ShortcutBindings, stroke, ViewModel.SkipOffered, NoticeShown);

    private bool ShortcutCommand(VirtualKey key, out bool wakeChrome, bool extended = false, bool repeated = false,
        bool respectFocusedControl = false, bool noticeOnly = false)
    {
        wakeChrome = false;
        if (_pendingModifierShortcut is { } pending)
        {
            if (pending.Key == key && pending.Extended == extended && repeated) return true;
            _pendingModifierShortcut = null;
        }

        if (_promptKeys.Contains((key, extended)))
        {
            if (repeated) return true;
            // 焦点转移可能漏掉 KeyUp；新的物理按下解除上一按的占用。
            _promptKeys.Remove((key, extended));
        }

        // 修饰键 KeyRoutedEventArgs 不带，从 Native 读。修饰键单独绑定时等到松开，
        // 好让 Ctrl+I 之类的组合键取消候选动作，组合键本身仍在按下时执行。
        if (KeyStrokeInterop.Token(key, extended) is not { } token) return false;
        var stroke = ShortcutKeyCatalog.Stroke(token, Native.CtrlHeld, Native.AltHeld, Native.ShiftHeld);
        var action = LookupShortcut(stroke);
        if (noticeOnly && action != ShortcutCatalog.DismissNotice) return false;
        if (token is "Control" or "LeftControl" or "RightControl" or "Menu" or "LeftMenu" or "RightMenu"
            or "ShiftKey" or "LeftShift" or "RightShift")
        {
            if (action is null) return false;
            if (!repeated) _pendingModifierShortcut = new(key, extended, stroke, action, ViewModel.CaptureInteraction(),
                ViewModel.CaptureFreeze().FileGeneration);
            return true;
        }

        var isPrompt = action is not null && ShortcutCatalog.IsPrompt(action);
        if (!isPrompt && respectFocusedControl && FocusedControlOwnsKey(stroke, action)) return false;
        if (!isPrompt && ViewModel.PictureInHostWindow && !stroke.Ctrl && !stroke.Alt && !stroke.Shift
            && (token is "Up" or "Down" or "PageUp" or "PageDown"))
        {
            var context = ViewModel.CaptureInteraction();
            var file = ViewModel.CaptureFreeze().FileGeneration;
            _statsKeyTail = StatsKeyAsync(_statsKeyTail, context, file, token is "Up" or "PageUp", action, key, repeated);
            return true;
        }
        if (action is null) return false;
        if (isPrompt) _promptKeys.Add((key, extended));
        return ExecuteShortcut(action, key, repeated, out wakeChrome);
    }

    private bool ExecuteShortcut(string action, VirtualKey key, bool repeated, out bool wakeChrome)
    {
        wakeChrome = false;
        if (repeated && action is "toggle-pause" or "toggle-fullscreen" or ShortcutCatalog.ExitPlayback or ShortcutCatalog.DismissNotice) return true;

        wakeChrome = WakesChrome(action);
        // 单击跳秒，按住半秒后 → 倍速、← 倍速倒放（不支持倒放时退回连续快退）。自动重复交给同一段长按判定。
        if (SeekHold.IsSeek(action))
        {
            ViewModel.NoteSeekKeyPress(action, (int)key, repeated);
            return true;
        }

        // 别的快捷键按下来时，先把还按着的方向键收尾：→ 的临时倍速要还原，← 的连续快退要停。
        ViewModel.CancelSeekHold();
        if (!ShortcutHandlers.TryGetValue(action, out var run)) return ViewModel.RunAdditionalShortcut(action);

        run();
        return true;
    }

    private Task _statsKeyTail = Task.CompletedTask;

    private async Task StatsKeyAsync(Task previous, PlayerViewModel.InteractionContext context, long? file, bool up,
        string? action, VirtualKey key, bool repeated)
    {
        try
        {
            await previous.ConfigureAwait(true);
            var handled = await ViewModel.ScrollStatsAsync(context, file, up).ConfigureAwait(true);
            if (handled != false || !CanHandlePlaybackShortcuts || !ViewModel.IsCurrentInteraction(context) || action is null) return;
            if (ExecuteShortcut(action, key, repeated, out var wake)) WakeForShortcut(key, wake);
        }
        catch (Exception error) { Log.Debug("播放器", $"统计按键未执行：{error.Message}"); }
    }

    bool IWin32KeySink.Handle(int virtualKey, bool extended, bool released)
    {
        var key = (VirtualKey)virtualKey;
        if (!released && key == VirtualKey.Escape && LeaveDanmakuEditor()) return true;
        if (!CanHandlePlaybackShortcuts)
        {
            _pendingModifierShortcut = null;
            return false;
        }
        bool wake;
        var handled = released
            ? ReleaseShortcutKey(key, extended, out wake)
            : ShortcutCommand(key, out wake, extended);
        if (handled) WakeForShortcut(key, wake, fallback: true);
        return handled;
    }
}
