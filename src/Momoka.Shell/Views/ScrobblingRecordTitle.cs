using Momoka.Scrobbling;
using Momoka.Shell.Localization;

namespace Momoka.Shell.Views;

internal static class ScrobblingRecordTitle
{
    internal static string Format(ScrobblingRecord record)
    {
        if (record.EpisodeNumber is not { } number)
            return $"{record.Title} · {UiText.Translate("集数未知")}";
        return $"{record.Title} · {UiText.Format("第 {0} 集", number)}";
    }
}
