using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Windows.Foundation;

namespace Momoka.Shell.Views;

// 只替代 WinUI 指针参数、控件矩形和原生窗口查询；按下分支直接编译生产分部 PlayerPage.Press.cs。
public sealed partial class PlayerPage
{
    private const string LogCategory = "匿名置顶按下";
    private readonly object Root = new();
    private readonly HitBox PinButton = new(930, 4, 35, 35);
    private readonly HitBox SkipButton = new(20, 830, 100, 40);
    private long _foregroundSinceAt = Now - 1000;
    private bool _wasForeground = true;
    private bool _wakingTap;
    private bool _pictureDragged;
    private (Pointer Pointer, NativePoint Grab, Momoka.Shell.ViewModels.PlayerViewModel.InteractionContext Context)? _pictureDragPress;
    private (PictureClick Click, bool ActivatesWindow, Momoka.Shell.ViewModels.PlayerViewModel.InteractionContext Context)? _pictureMousePress;
    private (PictureClick Click, Momoka.Shell.ViewModels.PlayerViewModel.InteractionContext Context)? _activationPictureClick;
    internal ChromeState State => _chrome.State;
    internal Point PinCenter => new(947, 20);
    internal int RenderCount { get; private set; }
    internal bool PressHandled { get; private set; }

    internal void PrepareTitle(bool pinned)
    {
        _window!.TopMost = pinned;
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
        _ = (_pictureDragPress, _pictureMousePress, _pictureDragged, _window!.TopMost);
    }

    internal void TickPastGrace() => _chrome.Tick(Now + ChromeReveal.GraceMilliseconds);
    private static bool Covers(HitBox box, Point point) => box.Contains(point);
    private bool TapOnPicture(Point point, object? source) => point.Y >= 60 && !Covers(SkipButton, point);
    private static bool BeginWindowDrag(Point point, Pointer pointer) => false;
    private void ResetActivationDoubleClick() => _activationPictureClick = null;
}

internal readonly record struct HitBox(double X, double Y, double Width, double Height)
{
    internal bool Contains(Point point) => point.X >= X && point.X < X + Width && point.Y >= Y && point.Y < Y + Height;
}
internal readonly record struct PictureClick(ulong TimestampMicroseconds, int X, int Y);
