using Momoka.Scrobbling;
using Momoka.Shell.Localization;

namespace Momoka.Shell.Views;

internal static class ScrobblingRecordTitle
{
    internal static string Format(ScrobblingRecord record)
    {
        if (record.Provider == ScrobblingProvider.Douban
            && record.Outcome is not (ScrobblingRecordOutcome.Skipped or ScrobblingRecordOutcome.Failed))
            return record.Title;
        if (record.EpisodeNumber is not { } number)
            return record.Provider == ScrobblingProvider.Bangumi ? $"{record.Title} · {UiText.Translate("集数未知")}" : record.Title;

        var label = record.Provider == ScrobblingProvider.Douban && record.SeasonNumber is { } season
            ? UiText.Format("第 {0} 季 第 {1} 集", season, number) : UiText.Format("第 {0} 集", number);
        return $"{record.Title} · {label}";
    }
}
