namespace Momoka.Shell.Presentation;

internal static class MoviePilotCalendarLayout
{
    internal const int VisibleEventCount = 5;
    internal const double TextOnlyCardWidth = 62;
    internal const double HorizontalCardWidth = 120;

    internal static (bool Stacked, double PosterWidth, double Gap, double Padding) FitCard(double width)
    {
        width = double.IsFinite(width) ? Math.Max(0, width) : 0;
        var stacked = width < HorizontalCardWidth;
        var padding = stacked ? 2d : 4d;
        if (width < TextOnlyCardWidth) return (true, 0, 0, padding);
        // 窄卡优先为集号和时长保留空间。偶数宽度让 2:3 画框在 100% 缩放下落在整像素上。
        var poster = stacked ? Math.Clamp(2 * Math.Floor((width - TextOnlyCardWidth) / 2), 24, 32)
            : Math.Clamp(2 * Math.Round(width / 10), 32, 40);
        return (stacked, poster, width < 152 ? 4 : 8, padding);
    }

    // 一段「第 3-4 集」或三位数分钟数需要约 4.25 个说明文字宽度。计入边线和两侧内边距。
    internal static bool NeedsPosterRow(double width, double captionSize)
    {
        var card = FitCard(width);
        return card.Stacked && card.PosterWidth > 0
            && width - card.PosterWidth - card.Gap - (2 * card.Padding) - 2 < 4.25 * captionSize;
    }

    internal static int VisibleCount(int count, bool expanded) => expanded ? Math.Max(0, count) : Math.Clamp(count, 0, VisibleEventCount);
    internal static DateOnly Month(DateOnly date) => new(date.Year, date.Month, 1);

    /// <summary>
    /// 月历换过内容后整张淡入的起点位移。换了月份时横向：往后翻（含「今天」跳到更晚的月份）从右侧 8 DIP，
    /// 往前翻从左侧，跟着用户按的那只左右箭头；同一个月只换了来源或类型时从下方 6 DIP，与其它换标签同档。
    /// 屏上月历没有变化（已在本月再按「今天」、来源不可用、读取作废）返回 (0, 0)，不播。
    /// </summary>
    internal static (double Across, double Rise) RevealOffset(DateOnly before, DateOnly after, bool contentChanged)
    {
        var step = Month(after).CompareTo(Month(before));
        if (step != 0) return (step > 0 ? 8 : -8, 0);
        return (0, contentChanged ? 6 : 0);
    }

    internal static (DateOnly Start, DateOnly EndExclusive) Window(DateOnly month)
    {
        var first = Month(month);
        var start = first.AddDays(-(((int)first.DayOfWeek + 6) % 7));
        return (start, start.AddDays(42));
    }

    internal static IReadOnlyList<T> Filter<T>(IEnumerable<T> entries, int type, Func<T, string> mediaType) =>
        entries.Where(entry => type switch { 1 => mediaType(entry) == "电影", 2 => mediaType(entry) == "电视剧", _ => true }).ToArray();
}
