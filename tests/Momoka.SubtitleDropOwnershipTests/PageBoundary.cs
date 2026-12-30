using System.ComponentModel;
using Microsoft.UI.Xaml;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Windowing;

namespace Momoka.Shell.Views;

// Attach/Detach/Shutdown and the drop handlers come verbatim from production.
// All neighboring rendering/event endpoints are inert; none calls App, native, IO or playback.
public sealed partial class PlayerPage
{
    private readonly InertLifetime _ticker = new();
    private readonly InertLifetime _videoTarget = new();
    private readonly SpeedMenuStub _speedMenu = new();
    internal int SpeedMenuHideCalls => _speedMenu.HideCalls;
    internal InertLifetime Bindings { get; } = new();
    internal bool StageActive => _onStage;
    internal string CursorWakeReason => _woke;
    internal void Drop(DragEventArgs args) => OnPictureDrop(this, args);
    internal void DragOver(DragEventArgs args) => OnPictureDragOver(this, args);
    private static ShaderSurface SurfaceFor(HostWindow window) => default;
    private Task ReturnToBrowseBeforeStopAsync() => Task.CompletedTask;
    private void EnterPlayer() => _onStage = true;
    private void LeavePlayer() => _onStage = false;
    private void StopPlayerMotion() { }
    private void CompletePlayerExit() { }
    private void StopSkipCountdown() { }
    private void CloseDanmakuPanel() { }
    private void StopWatchdog() { }
    private void ArrangeTransport() { }
    private void RenderDanmakuHeat() { }
    private void ShowCoverPlate() { }
    private void OnPlaybackStarted() { }
    private void OnChaptersChanged() { }
    private void OnStatusApplied(PlayerStatus status) { }
    private void OnPictureAspectChanged(double aspect) { }
    private void OnSourceAspectChanged(double aspect) { }
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args) { }
    private void RefreshPlaybackShortcutHints() { }
    private object? _pendingModifierShortcut { get; set; }
    private void OnPlaybackWindowFocusChanged(bool active) { }
    private void ResetActivationDoubleClick() { }
    private void OnSystemCursorChanged() { }
    private void OnGeometryChanged() { }
    private void OnClientRectTransition(NativeRect from, NativeRect to) { }
    private bool OnClientSizeChanging(NativeRect client) =>
        throw new Momoka.Tests.AssertionException("字幕拖拽专项禁止进入窗口缩放");
    private void OnClientSizeChanged(NativeRect client) { }
    private void OnInteractiveResizeChanged(bool active) { }
    private void CancelWindowChange() { }
    private void EndWindowDrag() { }
    private void DropTapHold() { }
    private void SetCursorHidden(bool hidden) => _cursorHidden = hidden;

    private sealed class SpeedMenuStub
    {
        internal int HideCalls { get; private set; }
        internal void Hide() => HideCalls++;
    }
}

public sealed class ShellPage;

internal sealed class InertLifetime : IDisposable
{
    public void Stop() { }
    public void Update() { }
    // 2026-12-08：生产页面在 Attach/Detach 时把宿主窗口交给视频目标读取显示刷新率，
    // 本专项只核对字幕拖放归属，窗口绑定在这里保持无副作用。
    public void BindDisplay(HostWindow? window) { }
    public void Dispose() { }
}
