using Momoka.Emby;

namespace Momoka.Shell.Views;

/// <summary>
/// 媒体库字母条在卡片墙右缘的两条空档：栏照网页端浮在结果区右缘、不占列，滚动条仍留在最右边。
/// 2026-12-24 用户令「选择栏两边太宽了，特别是右边宽过头了，改成两边空位对齐」：两侧同宽
/// <see cref="Gap"/>（10 DIP），右侧不再跟随商店页 25／35 的页边距；栏显示时卡片墙让出整条
/// <see cref="Reserve"/>（左空档 + 栏宽 + 右空档 = 48），栏收起时回到商店页边距或滚动条车道。
/// 这两条空档的计算从 <c>LibraryPage</c> 分部里提出来，避免继续堆厚已冻结的 UI 类型族。
/// </summary>
internal static class AlphaLaneLayout
{
    /// <summary>栏杆宽度，与 AlphaBar.xaml 里字按钮的 Width 一致。</summary>
    public const double RailWidth = 28;

    /// <summary>两侧空档同宽的基础值：左边卡片墙到栏杆、右边栏杆到滚动条／窗口右沿。</summary>
    public const double Gap = 10;

    /// <summary>栏显示时卡片墙右缘让位的整条：左空档 10 + 栏宽 28 + 右空档 10 = 48。</summary>
    public const double Reserve = Gap + RailWidth + Gap;

    /// <summary>
    /// 字母条外边距的右值（不含栏杆自带的 <paramref name="railInset"/>）。网格列宽由
    /// <see cref="LibraryCardMetrics.FitWall"/> 向下取整，最右一列后面常留下一截不足一格的余量：
    /// 卡片从左排时这截余量全在右边，文件夹页整行居中时已经左右平分。把落在右边的余量对半分进左右两条空档
    /// （栏杆在让位带里右移 <c>rightSlack / 2</c>），两边就都等于 <c>10 + rightSlack / 2</c>，不再一窄一宽。
    /// 表格与列表没有格宽取整，余量按 0 算。
    /// </summary>
    public static double RailRight(bool shown, LibraryView view, LibrarySection section, double wall,
        int columns, double cell, double railInset)
    {
        var slack = 0d;
        if (shown && view is not (LibraryView.Table or LibraryView.List))
        {
            var used = columns * cell + (columns - 1) * LibraryCardMetrics.ColumnSpacing;
            slack = wall - used;
            if (columns <= 0 || cell <= 0 || !double.IsFinite(wall) || slack <= 0 || !double.IsFinite(slack))
                slack = 0;
            else if (section == LibrarySection.Folders)
                slack /= 2;
        }

        return Gap - railInset + slack / 2;
    }
}
