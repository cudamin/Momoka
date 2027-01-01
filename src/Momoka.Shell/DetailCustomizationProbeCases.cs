using Momoka.Emby;
using Momoka.Theming;

namespace Momoka.Shell;

// Probe workload only: each type keeps the original deadline; the common acceptance tail runs once.
internal static class DetailCustomizationProbeCases
{
    internal static readonly string[] Types = [EmbyItemType.Series, EmbyItemType.Episode, EmbyItemType.Movie];

    // 仅这组六项阅读字段。深色沿用压图文字色，高对比度由平台给色，两者均交回原探针。
    internal static ThemeColor? LightReading(UiTheme theme, bool highContrast, string field)
    {
        if (highContrast || theme.IsDark) return null;
        return field == "GenreLine" ? theme.Colors.Text.Mix(theme.Colors.Window, 0.14) : theme.Colors.Text;
    }

    internal static EmbyItem[] Select(IEnumerable<EmbyItem> items, string type)
    {
        if (!Types.Contains(type, StringComparer.Ordinal)) throw new InvalidOperationException("未知详情自定义探针类型");
        var selected = items.Where(item => item.Type == type).ToArray();
        if (selected.Length != 1) throw new InvalidOperationException("详情自定义探针缺少唯一类型样本");
        return selected;
    }

    internal static bool IncludesShared(string type) => type == EmbyItemType.Movie;

    internal static bool SamePicture(object? before, object? after, int readsBefore, int readsAfter,
        double heightBefore, double heightAfter) =>
        before is not null && ReferenceEquals(before, after) && readsBefore > 0 && readsBefore == readsAfter
        && heightBefore > 0 && heightAfter > 0 && Math.Abs(heightBefore - heightAfter) < 0.5;

    // 商店窄窗的操作按钮仍在封面旁。只有单集的布局标记会越过紧凑断点，旧框另验实际控件。
    internal static bool MatchesStoreLayout(string type, double width, bool compact, bool heroCardShown)
    {
        if (!double.IsFinite(width) || width <= 0 || type is not (EmbyItemType.Movie or EmbyItemType.Series
            or EmbyItemType.Season or EmbyItemType.Episode)) return false;
        var expectedCompact = type == EmbyItemType.Episode && width < DetailHero.CompactFloor;
        return compact == expectedCompact && heroCardShown == !expectedCompact;
    }

    internal static bool Ready(bool readingQueued, bool appearanceObserved, bool imageReady, IEnumerable<bool> matchingVisibleReadings)
    {
        var readings = matchingVisibleReadings.ToArray();
        return !readingQueued && appearanceObserved && imageReady && readings.Length > 0 && readings.All(value => value);
    }
}
