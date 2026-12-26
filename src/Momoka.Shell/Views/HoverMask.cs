using System.Runtime.CompilerServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Momoka.Shell.Views;

/// <summary>
/// 音乐封面与侧栏预览共用的暗罩。滚动列表按物理光标立即切换，固定预览同时控制独立的播放键。
/// </summary>
internal sealed class HoverMask : IDisposable
{
    internal const double ShadeOpacity = 0.78;
    private static readonly ConditionalWeakTable<FrameworkElement, HoverMask> Active = new();

    private readonly FrameworkElement _target;
    private readonly FrameworkElement _shade;
    private readonly CoverHoverSession _session;
    private readonly FrameworkElement? _play;
    private readonly Func<bool>? _isCurrent;
    private FeedbackMotion? _motion;
    private FeedbackMotion? _playMotion;
    private bool _live = true;

    private HoverMask(FrameworkElement target, FrameworkElement shade, FrameworkElement? play = null, Func<bool>? isCurrent = null)
    {
        _target = target;
        _shade = shade;
        _play = play;
        _isCurrent = isCurrent;
        if (isCurrent is not null) target.Unloaded += OnPreviewUnloaded;
        _session = new WinUiCoverHoverHost(target, supportsPreview: false, scrollAnchor: shade,
            applyHoverVisual: ApplyVisual, isLive: IsCurrent).Session;
        target.PointerEntered += OnPointerEntered;
        target.PointerExited += OnPointerExited;
    }

    internal static void AttachPreview(FrameworkElement target, FrameworkElement shade, FrameworkElement? play, Func<bool> isCurrent)
    {
        Detach(shade);
        Active.Add(shade, new HoverMask(target, shade, play, isCurrent));
    }

    private void OnPreviewUnloaded(object sender, RoutedEventArgs args) => Detach(_shade);

    internal bool Hovered => _session.Hovered;
    internal double ShadeOpacityValue => _shade.Opacity;

    internal static HoverMask? Attach(FrameworkElement shade)
    {
        var target = VisualTreeHelper.GetParent(shade) as FrameworkElement;
        if (Active.TryGetValue(shade, out var existing))
        {
            if (ReferenceEquals(existing._target, target) && existing._live)
            {
                existing._session.Attach();
                return existing;
            }
            Detach(shade);
        }
        if (target is null) return null;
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
        if (_isCurrent is not null) _target.Unloaded -= OnPreviewUnloaded;
        _session.Detach();
    }

    private bool IsCurrent() => _live && _target.XamlRoot is not null
        && (_isCurrent is null || (_target.IsLoaded && _isCurrent()));

    private void OnPointerEntered(object sender, PointerRoutedEventArgs args) =>
        _session.OnPointerEntered(args.Pointer.PointerDeviceType == PointerDeviceType.Mouse);

    private void OnPointerExited(object sender, PointerRoutedEventArgs args)
    {
        // 子元素冒泡出来的 PointerExited 但坐标仍在封面里：维持遮罩。
        var point = args.GetCurrentPoint(_target).Position;
        var inside = point.X >= 0 && point.Y >= 0 && point.X < _target.ActualWidth && point.Y < _target.ActualHeight;
        _session.OnPointerExited(inside);
    }

    private void ApplyVisual(bool up, bool snap)
    {
        if (_play is not null) _play.IsHitTestVisible = up;
        if (!_live || snap)
        {
            _motion?.Stop();
            _playMotion?.Stop();
            _shade.Opacity = up ? ShadeOpacity : 0;
            if (_play is not null) _play.Opacity = up ? 1 : 0;
            return;
        }
        var duration = up ? 150 : 110;
        (_motion ??= new FeedbackMotion(_shade)).FadeTo(up ? ShadeOpacity : 0, duration);
        if (_play is not null) (_playMotion ??= new FeedbackMotion(_play)).FadeTo(up ? 1 : 0, duration);
    }
}
