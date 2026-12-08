using System.Globalization;
using Momoka.Configuration;

namespace Momoka.Danmaku;

/// <summary>
/// <paramref name="AirDateIgnored"/>：首播日期把结果筛空了，这一份是不带日期重算的。
/// 自动填入的日期常是整部剧的首播（第 2 季不在这年），硬筛会让搜索看起来什么都没有。
/// </summary>
public sealed record DandanPlaySearchResult(IReadOnlyList<DandanPlayEpisode> Episodes, bool HasMore,
    bool AirDateIgnored = false)
{
    public static DandanPlaySearchResult Empty { get; } = new([], false);
}

public sealed record DanmakuComment(double Time, int Mode, int Color, string Text);
public sealed record DandanPlayEpisode(long EpisodeId, string AnimeTitle, string EpisodeTitle,
    long AnimeId = 0, int? Season = null, string? AirDate = null)
{
    public string Label => $"{AnimeTitle} · {EpisodeTitle}";
}

/// <summary>解析与屏蔽规则独立于字幕轨道；非法模式、控制字符和超长文本都不进入渲染器。</summary>
public static class DanmakuComments
{
    public const int MaximumCount = 40000;
    public const int MaximumTextLength = 300;

    public static DanmakuComment? Parse(string? parameters, string? text)
    {
        var parts = parameters?.Split(',');
        if (parts is not { Length: >= 3 }
            || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var time)
            || !double.IsFinite(time) || time is < 0 or > 86400
            || !int.TryParse(parts[1], out var mode) || mode is not (1 or 4 or 5)
            || !int.TryParse(parts[2], out var color) || color is < 0 or > 0xFFFFFF
            || string.IsNullOrWhiteSpace(text)) return null;

        var clean = new string(text.Where(character => !char.IsControl(character)).Take(MaximumTextLength).ToArray()).Trim();
        return clean.Length == 0 ? null : new(time, mode, color, clean);
    }

    /// <summary>把多个来源的弹幕合成一份，按时间排序并保留最终上限；跨源去重仍交给 Filter。</summary>
    public static IReadOnlyList<DanmakuComment> Combine(params IEnumerable<DanmakuComment>[] sources) =>
        sources.SelectMany(source => source).OrderBy(comment => comment.Time).Take(MaximumCount).ToArray();

    public static IReadOnlyList<DanmakuComment> Filter(IEnumerable<DanmakuComment> comments, DanmakuSettings settings) =>
        Filter(comments, DanmakuFilter.From(settings));

    /// <summary>用调用时拍下的快照过滤，后台线程扫描期间设置变化不会让结果半新半旧。</summary>
    public static IReadOnlyList<DanmakuComment> Filter(IEnumerable<DanmakuComment> comments, DanmakuFilter filter)
    {
        var words = filter.BlockedWords.Split(['\n', '\r', ',', '，'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var previous = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var result = new List<DanmakuComment>();
        foreach (var comment in comments.OrderBy(comment => comment.Time))
        {
            if (comment.Mode == 1 && !filter.Scroll || comment.Mode == 4 && !filter.Bottom
                || comment.Mode == 5 && !filter.Top || !filter.Color && comment.Color != 0xFFFFFF
                || words.Any(word => comment.Text.Contains(word, StringComparison.OrdinalIgnoreCase))) continue;
            if (filter.Deduplicate && previous.TryGetValue(comment.Text, out var last) && comment.Time - last < 10) continue;
            previous[comment.Text] = comment.Time;
            result.Add(comment);
            if (result.Count == MaximumCount) break;
        }
        return result;
    }
}

/// <summary>过滤设置的只读快照，供后台扫描使用；字符串本身不可变，布尔字段在拍摄后不再读取原设置。</summary>
public readonly record struct DanmakuFilter(bool Scroll, bool Top, bool Bottom, bool Color, bool Deduplicate,
    string BlockedWords)
{
    public static DanmakuFilter From(DanmakuSettings settings) =>
        new(settings.Scroll, settings.Top, settings.Bottom, settings.Color, settings.Deduplicate, settings.BlockedWords);
}
