using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Momoka.Shell.Views;

/// <summary>订阅资料与资源筛选按行排满，长字段只撑高所在行。表很短，完整测量以便外层页面滚动。</summary>
public sealed partial class SubscriptionFactsLayout : NonVirtualizingLayout
{
    private const double MinColumnWidth = 280;
    public double Spacing { get; set; }
    public bool Stretch { get; set; }

    protected override Size MeasureOverride(NonVirtualizingLayoutContext context, Size availableSize) =>
        LayoutRows(context, availableSize.Width, arrange: false);

    protected override Size ArrangeOverride(NonVirtualizingLayoutContext context, Size finalSize)
    {
        LayoutRows(context, finalSize.Width, arrange: true);
        return finalSize;
    }

    private Size LayoutRows(NonVirtualizingLayoutContext context, double width, bool arrange)
    {
        var children = context.Children;
        var columns = double.IsFinite(width) ? Math.Clamp((int)((width + Spacing) / (MinColumnWidth + Spacing)), 1, 3) : 1;
        var desiredWidth = 0.0;
        var y = 0.0;
        for (var start = 0; start < children.Count; start += columns)
        {
            // 末行只在实际项目之间平分，不给空格预留位置。
            var count = Math.Min(columns, children.Count - start);
            if (start > 0) y += Spacing;
            var cellWidth = (width - (count - 1) * Spacing) / count;
            var height = 0.0;
            for (var i = 0; i < count; i++)
            {
                var child = children[start + i];
                if (!arrange) child.Measure(new Size(cellWidth, double.PositiveInfinity));
                height = Math.Max(height, child.DesiredSize.Height);
                desiredWidth = Math.Max(desiredWidth, child.DesiredSize.Width * count + (count - 1) * Spacing);
            }
            if (arrange)
            {
                for (var i = 0; i < count; i++)
                    children[start + i].Arrange(new Rect(i * (cellWidth + Spacing), y, cellWidth, height));
            }
            y += height;
        }
        return new Size(Stretch && double.IsFinite(width) && children.Count > 0 ? width : desiredWidth, y);
    }
}
