using System.Globalization;

namespace Momoka.Danmaku;

/// <summary>
/// danmu_api 的「首播日期」筛选。作品元数据只给 <c>startDate</c>，用户可填完整日期，
/// 也可以只填年份；筛选在本机完成，不传给上游。
/// </summary>
public readonly record struct DanmakuAirDate(int Year, int Month = 0, int Day = 0)
{
    public bool IsYearOnly => Month == 0;

    public bool IsValid => Year is >= 1900 and <= 2100
        && (Month == 0
            ? Day == 0
            : Month is >= 1 and <= 12 && Day >= 1 && Day <= DateTime.DaysInMonth(Year, Month));

    public static bool TryParse(string? text, out DanmakuAirDate value)
    {
        value = default;
        var raw = (text ?? "").Trim();
        if (raw.Length == 0) return false;
        var parts = raw.Split(['-', '/', '.'], StringSplitOptions.TrimEntries);
        if (parts.Length == 1)
        {
            if (parts[0].Length != 4
                || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var year))
                return false;
            value = new(year);
            return value.IsValid;
        }
        if (parts.Length == 3
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var parsedYear)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var month)
            && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var day))
        {
            value = new(parsedYear, month, day);
            return value.IsValid;
        }
        return false;
    }

    /// <summary>作品元数据的 <c>startDate</c> 可能带时间；只比较日期部分。</summary>
    public bool Matches(string? startDate)
    {
        if (startDate is not { Length: >= 4 }) return false;
        var text = startDate.Length >= 10 && startDate[4] is '-' or '/' ? startDate[..10] : startDate;
        var parts = text.Split(['-', '/', '.'], StringSplitOptions.TrimEntries);
        if (parts.Length < 1 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            || year != Year) return false;
        if (IsYearOnly) return true;
        return parts.Length >= 3
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var month)
            && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var day)
            && month == Month && day == Day;
    }

    public override string ToString() => IsYearOnly
        ? Year.ToString(CultureInfo.InvariantCulture)
        : $"{Year:0000}-{Month:00}-{Day:00}";
}
