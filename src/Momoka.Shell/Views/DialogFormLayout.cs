using Microsoft.UI.Xaml;

namespace Momoka.Shell.Views;

internal static class DialogFormLayout
{
    // 先从视口扣除两侧安全距离，再按本张表的上限计算正文宽度。提示文字不参与定宽。
    internal static double BodyWidth(double viewport, double maximum)
    {
        var spacing = (double)Application.Current.Resources["EgSpaceL"];
        var padding = (Thickness)Application.Current.Resources["EgPanelPadding"];
        var stroke = (Thickness)Application.Current.Resources["EgCardBorderThickness"];
        var surface = Math.Min(maximum, viewport - 2 * spacing);
        return Math.Max(0, surface - padding.Left - padding.Right - stroke.Left - stroke.Right);
    }
}
