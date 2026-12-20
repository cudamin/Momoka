using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Views;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>常态竖距，同 <c>DetailPage.HeroStackSpacing</c>。</summary>
    private const double HeroGapBase = 10;

    /// <summary>
    /// 沉浸档那一栏的竖距与操作块上边距读数，核对「不要均摊，向上收紧」。
    /// 内容是各行自己的高加它们自己的上下边距。
    /// </summary>
    private static string HeroGapReading(DetailPage page)
    {
        var stack = Get<StackPanel>(page, "HeroStack");
        var actions = Get<StackPanel>(page, "ColumnActions");
        var rows = VisibleRows(stack);
        var content = rows.Sum(row => row.ActualHeight + row.Margin.Top + row.Margin.Bottom);
        return $"行={rows.Length}、行距={stack.Spacing:0.##}、操作上边距={actions.Margin.Top:0.##}、内容={content:0.##}";
    }

    private static FrameworkElement[] VisibleRows(StackPanel stack) =>
        stack.Children.OfType<FrameworkElement>()
            .Where(child => child.Visibility == Visibility.Visible)
            .ToArray();

    private static void RequireHeroGaps(DetailPage page, StackPanel stack, StackPanel actions)
    {
        Require(Math.Abs(stack.Spacing - HeroGapBase) < 0.01,
            $"沉浸片名栏仍扩大常态行距：{stack.Spacing:0.##}（{HeroGapReading(page)}）");
        Require(Math.Abs(actions.Margin.Top) < 0.01,
            $"沉浸操作块上方仍有额外空位：{actions.Margin.Top:0.##}（{HeroGapReading(page)}）");
        var rows = VisibleRows(stack);
        var index = Array.IndexOf(rows, actions);
        if (index <= 0) return;
        var previous = rows[index - 1];
        var gap = Bounds(actions, page).Top - Bounds(previous, page).Bottom - previous.Margin.Bottom;
        Require(Math.Abs(gap - HeroGapBase) < 1.5,
            $"字幕/文件选项与操作键之间仍有额外空位：{gap:0.##}（{HeroGapReading(page)}）");
    }
}
