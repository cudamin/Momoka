using System.Runtime.CompilerServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Momoka.Shell.Views;

/// <summary>
/// 音乐封面上的暗罩：指针停在封面上显示，移开收回；滚轮把内容从静止指针下方滚过时也按物理光标立即切换，
/// 不等待 WinUI 补发的进入／离开事件。媒体卡和订阅封面各自还有操作按钮与预览，这里只负责同一层遮罩。
/// </summary>
internal sealed class HoverMask : IDisposable
{
    internal const double ShadeOpacity = 0.78;
    private static readonly ConditionalWeakTable<FrameworkElement, HoverMask> Active = new();

    private readonly FrameworkElement _target;
    private readonly FrameworkElement _shade;
    private readonly HoverWatch _watch;
    private readonly PreviewScrollWatch _scrollWatch;
    private bool _live = true;
    private bool _hovered;

    private HoverMask(FrameworkElement target, FrameworkElement shade)
    {
        _target = target;
        _shade = shade;
        _watch = new HoverWatch(target, OnRevealed);
        _scrollWatch = new PreviewScrollWatch(shade, OnSurfaceScrolled);
        target.PointerEntered += OnPointerEntered;
        target.PointerExited += OnPointerExited;
        _scrollWatch.Watch();
    }

    internal bool Hovered => _hovered;
    internal double ShadeOpacityValue => _shade.Opacity;

    internal static HoverMask? Attach(FrameworkElement shade)
    {
        if (Active.TryGetValue(shade, out var existing)) return existing;
        if (VisualTreeHelper.GetParent(shade) is not FrameworkElement target) return null;
        var mask = new HoverMask(target, shade);
        Active.Add(shade, mask);
        return mask;
    }

    internal static void Detach(FrameworkElement shade)
    {
        if (!Active.TryGetValue(shade, out var mask)) return;
        Active.Remove(shade);
        mask.Dispose();
    }

    internal static bool TryGet(FrameworkElement shade, out HoverMask? mask) => Active.TryGetValue(shade, out mask);

    public void Dispose()
    {
        if (!_live) return;
        _live = false;
        _target.PointerEntered -= OnPointerEntered;
        _target.PointerExited -= OnPointerExited;
        _scrollWatch.Stop();
        _watch.Leave();
        _hovered = false;
        _shade.Opacity = 0;
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs args)
    {
        if (!_live || args.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        // 滚动时 WinUI 会按滞后的命中给静止指针补发进入／离开；闸门未放行时以物理光标为准。
        if (!HoverScrollSensor.AllowsPointer() && !HoverScrollSensor.TryReadPointerOver(_target, out _)) return;
        _watch.Enter();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs args)
    {
        if (!_live) return;
        var point = args.GetCurrentPoint(_target).Position;
        if (point.X >= 0 && point.Y >= 0 && point.X < _target.ActualWidth && point.Y < _target.ActualHeight) return;
        if (!HoverScrollSensor.AllowsPointer() && HoverScrollSensor.TryReadPointerOver(_target, out _)) return;
        _watch.Leave();
    }

    private void OnRevealed(bool up)
    {
        _hovered = up;
        _shade.Opacity = up ? ShadeOpacity : 0;
    }

    private void OnSurfaceScrolled()
    {
        if (!_live) return;
        HoverScrollSensor.Scrolled();
        if (HoverScrollSensor.TryReadPointerOver(_target, out _)) _watch.Enter();
        else _watch.Leave();
    }
}
