using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace Momoka.Shell.Views;

/// <summary>先排好终态，再用同一条曲线移动裁切底边和后续分组。没有逐帧写入布局属性。</summary>
internal sealed class SettingsRowsLayout(Border surface, double from, double to) : IDisposable
{
    private readonly double _delta = from - to;
    private readonly List<(FrameworkElement Target, TransformGroup Group, TranslateTransform Drift)> _sections = [];
    private Canvas? _edge;
    private object? _margin;
    private double _radius;

    internal int MovedSections => _sections.Count;
    internal double VisibleHeight(double remaining) => to + _delta * remaining;

    internal void Attach(Storyboard board, int duration, FrameworkElement? viewport)
    {
        // 收起时保留原高度作为绘制空间，负下边距把父布局占位抵消到终值。展开时直接用终态。
        if (_delta > 0)
        {
            _margin = surface.ReadLocalValue(FrameworkElement.MarginProperty);
            var old = surface.Margin;
            surface.Height = from;
            surface.Margin = new Thickness(old.Left, old.Top, old.Right, old.Bottom - _delta);
        }
        if (VisualTreeHelper.GetParent(surface) is FrameworkElement { Name: "SettingsSection" } section)
        {
            PlaceEdge(board, duration, section);
            MoveFollowingSections(board, duration, section, viewport);
        }
        surface.Clip = MovingClip(surface.ActualWidth, to - _radius, Drift(board, duration));
    }

    // 弹出的删除副本不继承卡片剪裁。按各行相对坐标裁下缘，视口裁切仍由外层 Canvas 负责。
    internal void ClipCopy(Storyboard board, int duration, ContentPresenter copy, Rect bounds)
    {
        var inset = surface.Padding.Top + surface.BorderThickness.Top;
        var bottom = to - inset - Math.Max(_radius, surface.Padding.Bottom + surface.BorderThickness.Bottom);
        if (bounds.Bottom > bottom + Math.Min(0, _delta))
            copy.Clip = MovingClip(bounds.Width, bottom - bounds.Top, Drift(board, duration));
    }

    private RectangleGeometry MovingClip(double width, double bottom, TranslateTransform drift)
    {
        var extent = Math.Max(from, to);
        return new RectangleGeometry { Rect = new Rect(0, bottom - extent, width, extent), Transform = drift };
    }

    private TranslateTransform Drift(Storyboard board, int duration)
    {
        var drift = new TranslateTransform { Y = _delta };
        board.AddDouble(drift, "Y", _delta, 0, duration);
        return drift;
    }

    private void PlaceEdge(Storyboard board, int duration, FrameworkElement section)
    {
        var radius = Math.Max(surface.CornerRadius.BottomLeft, surface.CornerRadius.BottomRight);
        if (radius <= 0 || Math.Min(from, to) < 2 * radius) return;
        var count = VisualTreeHelper.GetChildrenCount(section);
        if (count == 0 || VisualTreeHelper.GetChild(section, count - 1) is not Canvas { Name: "SettingsCardEdge" } edge) return;
        // 只画被主裁切移除的最后一段，半透明卡片上下不叠色，主题描边随圆角一起移动。
        var cap = new Border
        {
            Width = surface.ActualWidth,
            Height = 2 * radius,
            Background = surface.Background,
            BorderBrush = surface.BorderBrush,
            BorderThickness = surface.BorderThickness,
            CornerRadius = surface.CornerRadius,
            IsHitTestVisible = false,
            IsTabStop = false,
            Clip = new RectangleGeometry { Rect = new Rect(0, radius, surface.ActualWidth, radius) },
            RenderTransform = Drift(board, duration)
        };
        AutomationProperties.SetAccessibilityView(cap, AccessibilityView.Raw);
        Canvas.SetTop(cap, -cap.Height);
        _edge = edge;
        _radius = radius;
        edge.Children.Add(cap);
    }

    private void MoveFollowingSections(Storyboard board, int duration, FrameworkElement section, FrameworkElement? viewport)
    {
        if (VisualTreeHelper.GetParent(section) is not FrameworkElement { Name: "SettingsSectionOffset" } offset
            || VisualTreeHelper.GetParent(offset) is not { } container
            || VisualTreeHelper.GetParent(container) is not { } stack) return;
        var following = false;
        var count = VisualTreeHelper.GetChildrenCount(stack);
        for (var index = 0; index < count; index++)
        {
            var sibling = VisualTreeHelper.GetChild(stack, index);
            if (!following)
            {
                following = ReferenceEquals(sibling, container);
                continue;
            }
            if (VisualTreeHelper.GetChildrenCount(sibling) == 0
                || VisualTreeHelper.GetChild(sibling, 0) is not FrameworkElement { Name: "SettingsSectionOffset", ActualHeight: > 0 } target)
                continue;
            if (viewport is not null)
            {
                var top = target.TransformToVisual(viewport).TransformPoint(new Point()).Y;
                if (top + Math.Min(0, _delta) >= viewport.ActualHeight || top + target.ActualHeight + Math.Max(0, _delta) <= 0)
                    continue;
            }
            // 同时收展多张卡片时，每一张只持有自己的增量。分组入场仍由内层 SettingsSection 独占。
            if (target.RenderTransform is not TransformGroup group)
            {
                group = new TransformGroup();
                target.RenderTransform = group;
            }
            var drift = Drift(board, duration);
            _sections.Add((target, group, drift));
            group.Children.Add(drift);
        }
    }

    public void Dispose()
    {
        foreach (var (target, group, drift) in _sections)
        {
            group.Children.Remove(drift);
            if (group.Children.Count == 0 && ReferenceEquals(group, target.RenderTransform))
                target.ClearValue(UIElement.RenderTransformProperty);
        }
        _sections.Clear();
        _edge?.Children.Clear();
        if (_margin is null) return;
        if (ReferenceEquals(_margin, DependencyProperty.UnsetValue)) surface.ClearValue(FrameworkElement.MarginProperty);
        else surface.SetValue(FrameworkElement.MarginProperty, _margin);
        _margin = null;
    }
}
