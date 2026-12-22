using System.Runtime.CompilerServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Momoka.Shell.Views;

/// <summary>音乐封面只显示滚动同步暗罩，不计时、不打开预览。</summary>
internal sealed class HoverMask : IDisposable
{
    internal const double ShadeOpacity = 0.78;
    private static readonly ConditionalWeakTable<FrameworkElement, HoverMask> Active = new();

    private readonly FrameworkElement _target;
    private readonly CoverHoverSession _session;

    private HoverMask(FrameworkElement target, FrameworkElement shade)
    {
        _target = target;
        var host = new WinUiCoverHoverHost(target, supportsPreview: false, scrollAnchor: shade,
            applyHoverVisual: (hovered, _) => shade.Opacity = hovered ? ShadeOpacity : 0);
        _session = host.Session;
        target.PointerEntered += OnPointerEntered;
        target.PointerExited += OnPointerExited;
    }

    internal bool Hovered => _session.Hovered;

    internal static void Attach(FrameworkElement shade)
    {
        if (Active.TryGetValue(shade, out _) || VisualTreeHelper.GetParent(shade) is not FrameworkElement target) return;
        Active.Add(shade, new HoverMask(target, shade));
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
        _target.PointerEntered -= OnPointerEntered;
        _target.PointerExited -= OnPointerExited;
        _session.Detach();
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs args) =>
        _session.OnPointerEntered(args.Pointer.PointerDeviceType == PointerDeviceType.Mouse);

    private void OnPointerExited(object sender, PointerRoutedEventArgs args)
    {
        // 子元素冒泡出来的 PointerExited 但坐标仍在封面里：维持遮罩。
        var point = args.GetCurrentPoint(_target).Position;
        var inside = point.X >= 0 && point.Y >= 0 && point.X < _target.ActualWidth && point.Y < _target.ActualHeight;
        _session.OnPointerExited(inside);
    }
}
