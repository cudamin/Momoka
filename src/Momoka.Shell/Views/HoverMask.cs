using System.Runtime.CompilerServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Momoka.Shell.Views;

/// <summary>
/// 音乐封面上的暗罩：指针停在封面上显示，移开收回；滚轮把内容从静止指针下方滚过时也按物理光标立即切换，
/// 不等待 WinUI 补发的进入／离开事件。媒体卡和订阅封面各自还有放大与预览，这里只负责同一层遮罩。
/// 遮罩规则本身由无 UI 依赖的 <see cref="CoverHoverSession"/>（仅遮罩模式）驱动，本类只做 WinUI 事件转发与暗罩输出。
/// </summary>
internal sealed class HoverMask : IDisposable
{
    internal const double ShadeOpacity = 0.78;
    private static readonly ConditionalWeakTable<FrameworkElement, HoverMask> Active = new();

    private readonly FrameworkElement _target;
    private readonly FrameworkElement _shade;
    private readonly CoverHoverSession _session;
    private bool _live = true;
    private bool _hovered;

    private HoverMask(FrameworkElement target, FrameworkElement shade)
    {
        _target = target;
        _shade = shade;
        var host = new WinUiCoverHoverHost(
            target,
            cover: target,
            scrollAnchor: shade,
            applyHoverVisual: OnHoverVisual,
            isLive: () => _live,
            isAnotherPopupOpen: () => false,
            isPointerOverActionButton: () => false);
        _session = new CoverHoverSession(host, supportsPreview: false);
        host.Bind(_session);
        target.PointerEntered += OnPointerEntered;
        target.PointerExited += OnPointerExited;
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
        _session.Detach();
        _hovered = false;
        _shade.Opacity = 0;
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs args)
    {
        _session.OnPointerEntered(args.Pointer.PointerDeviceType == PointerDeviceType.Mouse);
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs args)
    {
        // 子元素冒泡出来的 PointerExited 但坐标仍在封面里：维持遮罩。
        var point = args.GetCurrentPoint(_target).Position;
        var inside = point.X >= 0 && point.Y >= 0 && point.X < _target.ActualWidth && point.Y < _target.ActualHeight;
        _session.OnPointerExited(inside);
    }

    private void OnHoverVisual(bool hovered, bool snapOverlay)
    {
        _hovered = hovered;
        _shade.Opacity = hovered ? ShadeOpacity : 0;
    }
}
