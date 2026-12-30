using Momoka.Playback;

namespace Momoka.Tests.PinPressFixture;

// 只替代 WinUI 指针参数、控件矩形和原生窗口查询；按下分支每次构建从生产源码逐字提取。
internal sealed partial class PlayerPage
{
    private const string LogCategory = "匿名置顶按下";
    private readonly ChromeReveal _chrome = new();
    private readonly Window _window = new();
    private readonly PlayerViewModel ViewModel = new();
    private readonly object Root = new();
    private readonly HitBox PinButton = new(930, 4, 35, 35);
    private readonly HitBox SkipButton = new(20, 830, 100, 40);
    private bool Attached => true;
    private bool _inputSuspended => false;
    private bool _cursorHidden => _chrome.CursorHidden;
    private const long Now = 10_000;
    private long _foregroundSinceAt = Now - 1000;
    private bool _wasForeground = true;
    private bool _wakingTap;
    private bool _pictureDragged;
    private string? _woke;
    private (Pointer Pointer, NativePoint Grab, PlayerViewModel.InteractionContext Context)? _pictureDragPress;
    private (PictureClick Click, bool ActivatesWindow, PlayerViewModel.InteractionContext Context)? _pictureMousePress;
    private (PictureClick Click, PlayerViewModel.InteractionContext Context)? _activationPictureClick;
    internal ChromeState State => _chrome.State;
    internal Point PinCenter => new(947, 20);
    internal int RenderCount { get; private set; }
    internal bool PressHandled { get; private set; }

    internal void PrepareTitle(bool pinned)
    {
        _window.TopMost = pinned;
        PrepareAt(PinCenter);
    }

    internal void PrepareAt(Point point)
    {
        _chrome.Reset(Now - 1000);
        var part = Covers(SkipButton, point) ? ChromePart.Skip : point.Y < 60 ? ChromePart.Title : ChromePart.None;
        _chrome.Pointer(point.Y, 1000, part, -1, Now - 500);
    }

    internal void Press(Point point)
    {
        var args = new PointerRoutedEventArgs(point);
        OnPointerPressed(this, args);
        PressHandled = args.Handled;
        // 读取只被生产处理器维护的手势账本，避免把未使用字段警告藏进夹具。
        _ = (_pictureDragPress, _pictureMousePress, _pictureDragged, _window.TopMost);
    }

    internal void TickPastGrace() => _chrome.Tick(Now + ChromeReveal.GraceMilliseconds);
    private static bool Covers(HitBox box, Point point) => box.Contains(point);
    private bool TapOnPicture(Point point, object? source) => point.Y >= 60 && !Covers(SkipButton, point);
    private static bool BeginWindowDrag(Point point, Pointer pointer) => false;
    private void ResetActivationDoubleClick() => _activationPictureClick = null;
    private void Render() { _ = _woke; RenderCount++; }
}

internal readonly record struct Point(double X, double Y);
internal readonly record struct HitBox(double X, double Y, double Width, double Height)
{
    internal bool Contains(Point point) => point.X >= X && point.X < X + Width && point.Y >= Y && point.Y < Y + Height;
}
internal readonly record struct NativePoint(int X, int Y);
internal readonly record struct PictureClick(ulong TimestampMicroseconds, int X, int Y);
internal sealed class Window
{
    internal IntPtr Handle => new(1);
    internal bool PlaybackTitleBar => true;
    internal bool OccupiesScreen => false;
    internal bool TopMost { get; set; }
}
internal sealed class PlayerViewModel
{
    internal readonly record struct InteractionContext;
    internal bool BlockInactiveClickPlayback => true;
    internal InteractionContext CaptureInteraction() => new();
}
internal enum PointerDeviceType { Mouse }
internal enum PointerUpdateKind { LeftButtonPressed }
internal sealed class Pointer
{
    internal PointerDeviceType PointerDeviceType => PointerDeviceType.Mouse;
}
internal sealed class PointerProperties
{
    internal bool IsLeftButtonPressed => true;
    internal PointerUpdateKind PointerUpdateKind => PointerUpdateKind.LeftButtonPressed;
}
internal sealed class PointerPoint(Point point)
{
    internal Point Position => point;
    internal PointerProperties Properties { get; } = new();
    internal ulong Timestamp => 10_000_000;
}
internal sealed class PointerRoutedEventArgs(Point point)
{
    internal PointerPoint GetCurrentPoint(object root) => new(point);
    internal Pointer Pointer { get; } = new();
    internal object? OriginalSource => null;
    internal bool Handled { get; set; }
}
internal static class Native
{
    internal static IntPtr GetForegroundWindow() => new(1);
    internal static bool GetCursorPos(out NativePoint point) { point = new(500, 500); return true; }
}
