using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Interop;

namespace Momoka.Shell.Views;

/// <summary>
/// <see cref="ICoverHoverHost"/> 的生产 WinUI 适配器：把 Win32 物理光标读取与元素边界命中、
/// 祖先 ScrollViewer / ScrollView 监听、10Hz 离窗兜底观察、一次性静止计时器与预览收起宽限计时器，
/// 以及浮层门控查询收进一处，供媒体封面卡、订阅封面卡与音乐封面遮罩按自身选项复用。
/// </summary>
internal sealed class WinUiCoverHoverHost : ICoverHoverHost
{
    private readonly FrameworkElement _root;
    private readonly FrameworkElement _cover;
    private readonly PreviewScrollWatch _scrollWatch;
    private readonly Action<bool, bool>? _applyHoverVisual;
    private readonly Action? _requestOpenPreview;
    private readonly Action<bool>? _requestClosePreview;
    private readonly Func<bool>? _canOpenPreview;
    private readonly Func<bool>? _isLive;
    private readonly Func<bool>? _isAnotherPopupOpen;
    private readonly Func<bool>? _isPointerOverActionButton;
    private DispatcherQueueTimer? _dwellTimer;
    private DispatcherQueueTimer? _closeGraceTimer;
    private bool _leavingWatch;

    internal WinUiCoverHoverHost(
        FrameworkElement root, bool supportsPreview,
        FrameworkElement? cover = null,
        FrameworkElement? scrollAnchor = null,
        Action<bool, bool>? applyHoverVisual = null,
        Action? requestOpenPreview = null,
        Action<bool>? requestClosePreview = null,
        Func<bool>? canOpenPreview = null,
        Func<bool>? isLive = null,
        Func<bool>? isAnotherPopupOpen = null,
        Func<bool>? isPointerOverActionButton = null,
        HoverScrollGate? scrollGate = null)
    {
        _root = root;
        _cover = cover ?? root;
        _applyHoverVisual = applyHoverVisual;
        _requestOpenPreview = requestOpenPreview;
        _requestClosePreview = requestClosePreview;
        _canOpenPreview = canOpenPreview;
        _isLive = isLive;
        _isAnotherPopupOpen = isAnotherPopupOpen;
        _isPointerOverActionButton = isPointerOverActionButton;
        _scrollWatch = new PreviewScrollWatch(scrollAnchor ?? root, OnSurfaceScrolled);
        Watch = new HoverWatch(root, OnWatchRevealed);
        Session = new CoverHoverSession(this, supportsPreview, scrollGate);
    }

    internal CoverHoverSession Session { get; }
    internal HoverWatch Watch { get; }

    // 只检查已经创建且可见的操作层，按物理坐标逐颗命中，不触发 x:Load。
    internal static bool IsOverVisibleAction(FrameworkElement? layer, params ReadOnlySpan<Button?> buttons)
    {
        if (layer is not { Visibility: Visibility.Visible }) return false;
        foreach (var button in buttons)
            if (button is { Visibility: Visibility.Visible } && PhysicalCursorHit.TryReadOver(button, out _)) return true;
        return false;
    }

    public long Now => Environment.TickCount64;

    public bool IsLive => _isLive?.Invoke() ?? _root.XamlRoot is not null;

    public bool CanOpenPreview => _canOpenPreview?.Invoke() ?? false;

    public bool IsAnotherPopupOpen => _isAnotherPopupOpen?.Invoke() ?? false;

    public bool TryReadCursor(out (int X, int Y) position)
    {
        position = default;
        if (!Native.GetCursorPos(out var cursor)) return false;
        position = (cursor.X, cursor.Y);
        return true;
    }

    public bool TryReadOverRoot(out (int X, int Y) position) => PhysicalCursorHit.TryReadOver(_root, out position);

    public bool TryReadOverCover(out (int X, int Y) position) => PhysicalCursorHit.TryReadOver(_cover, out position);

    public bool IsPointerOverActionButton() => _isPointerOverActionButton?.Invoke() ?? false;

    public void StartDwellTimer(long delayMs) =>
        Restart(_dwellTimer ??= CreateTimer(Session.OnDwellTimerElapsed), delayMs);
    public void StopDwellTimer() => _dwellTimer?.Stop();
    public void StartCloseGraceTimer(long delayMs) =>
        Restart(_closeGraceTimer ??= CreateTimer(Session.OnCloseGraceTimerElapsed), delayMs);
    public void StopCloseGraceTimer() => _closeGraceTimer?.Stop();

    public void EnterWatch() => Watch.Enter();

    public void LeaveWatch()
    {
        // 会话自己收起时不再把 HoverWatch 的 reveal(false) 回调重新灌进 OnWatchLeave。
        _leavingWatch = true;
        try { Watch.Leave(); } finally { _leavingWatch = false; }
    }

    public void WatchScroll() => _scrollWatch.Watch();

    public void StopScroll() => _scrollWatch.Stop();

    public void ApplyHoverVisual(bool hovered, bool snapOverlay) => _applyHoverVisual?.Invoke(hovered, snapOverlay);

    public void RequestOpenPreview() => _requestOpenPreview?.Invoke();

    public void RequestClosePreview(bool immediately) => _requestClosePreview?.Invoke(immediately);

    private void OnSurfaceScrolled() => Session.OnSurfaceScrolled();

    private void OnWatchRevealed(bool up)
    {
        if (up) Session.OnWatchEnter();
        else if (!_leavingWatch) Session.OnWatchLeave();
    }

    private static void Restart(DispatcherQueueTimer? timer, long delayMs)
    {
        if (timer is null) return;
        timer.Stop();
        timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, delayMs));
        timer.Start();
    }

    private static DispatcherQueueTimer? CreateTimer(Action tick)
    {
        var timer = DispatcherQueue.GetForCurrentThread()?.CreateTimer();
        if (timer is null) return null;
        timer.IsRepeating = false;
        timer.Tick += (_, _) => tick();
        return timer;
    }
}
