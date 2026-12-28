using Momoka.MoviePilot;
using Momoka.Shell.Localization;

namespace Momoka.Shell.Presentation;

/// <summary>只翻译订阅的类型与季号。片名、来源和编号按原文展示，墙卡年份单列。</summary>
internal static class MoviePilotSubscriptionText
{
    internal static string Title(MoviePilotSubscription item, bool includeYear = true)
    {
        var name = includeYear ? item.Media.Display : item.Media.Title;
        return item.IsSeries && item.Media.Season is { } season ? name + " · " + Season(season) : name;
    }

    internal static string Metadata(MoviePilotSubscription item)
    {
        var media = item.Media;
        var type = media.Type is "电影" or "电视剧" ? UiText.Translate(media.Type) : media.Type;
        return string.Join(" · ", new[] { media.SourceLabel, media.MediaId, type, media.Season is { } season ? Season(season) : "" }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    private static string Season(int season) => UiText.Format("第 {0} 季", season);
}
