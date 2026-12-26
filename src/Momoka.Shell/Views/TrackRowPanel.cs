using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Momoka.Shell.Views;

/// <summary>并排显示原有音频和字幕行。可越过片名栏，止于窗口内沿。只在本次测量中分配空间，
/// 不把排版后的尺寸写回下一轮的约束，避免缩放和换片时反复重排。</summary>
public sealed class TrackRowPanel : Panel
{
    internal double LineWidth
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count != 2) return default;
        var audio = Children[0];
        var subtitle = Children[1];
        var width = LineWidth > 0 ? LineWidth : availableSize.Width;
        var room = new Size(width, double.PositiveInfinity);
        audio.Measure(room);
        subtitle.Measure(room);
        var both = audio.Visibility == Visibility.Visible && subtitle.Visibility == Visibility.Visible;
        var gap = both ? TrackRowWidths.Gap : 0;
        if (both && audio.DesiredSize.Width + gap + subtitle.DesiredSize.Width > width)
        {
            var (left, right) = TrackRowWidths.Fit(width, audio.DesiredSize.Width, subtitle.DesiredSize.Width);
            if (audio.DesiredSize.Width > left) audio.Measure(new Size(left, room.Height));
            if (subtitle.DesiredSize.Width > right) subtitle.Measure(new Size(right, room.Height));
        }
        return new Size(Math.Min(availableSize.Width, audio.DesiredSize.Width + gap + subtitle.DesiredSize.Width),
            Math.Max(audio.DesiredSize.Height, subtitle.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        foreach (var child in Children)
        {
            if (child.Visibility != Visibility.Visible) continue;
            child.Arrange(new Rect(x, 0, child.DesiredSize.Width, finalSize.Height));
            x += child.DesiredSize.Width + TrackRowWidths.Gap;
        }
        return finalSize;
    }
}
