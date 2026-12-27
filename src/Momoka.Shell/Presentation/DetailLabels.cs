using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Shell.Localization;

namespace Momoka.Shell.Presentation;

/// <summary>轮播与详情共用播放动作。只翻译应用生成的说明，片名、季名和实际轨道名按原文显示。</summary>
internal static class DetailLabels
{
    internal static string Play(EmbyItem? item) => item switch
    {
        { HasResumePosition: true } => UiText.Format("继续播放 {0}", TimeFormat.Clock(item.ResumeTicks)),
        { Type: EmbyItemType.Episode, EpisodeCode.Length: > 0 } => UiText.Format("播放 {0}", item.EpisodeCode),
        _ => UiText.Translate("播放")
    };

    internal static string EpisodeHeading(string? season) => season is { Length: > 0 }
        ? UiText.Format("更多来自：{0}", season) : UiText.Translate("更多单集");

    internal static TrackRow Track(TrackRow row)
    {
        if (UiText.Language != UiLanguages.English) return row;
        if (row.Stream is { } stream)
        {
            if (row.IsAvailable) return row;
            // 外挂状态已在说明里，只去掉 MediaStream 追加的那一处标记，保留原名中的同名后缀。
            var label = stream.ToDisplayLabel();
            const string external = "（外挂）";
            if (stream.IsExternal && label.EndsWith(external, StringComparison.Ordinal)) label = label[..^external.Length];
            var unavailable = UiText.Format("{0} · 无法加载此外挂轨道", label);
            return row with { Text = unavailable, ShortText = unavailable };
        }

        // 有匹配轨道时，短文本就是服务器提供的完整名称，即使命中“默认字幕”等词条也要保留。
        if (row.ShortText != row.Text) return row with { Text = UiText.Format("自动 · {0}", row.ShortText) };
        const string prefix = "自动 · ";
        string text;
        if (row.Text.StartsWith(prefix, StringComparison.Ordinal))
        {
            var target = row.Text[prefix.Length..];
            if (target is SubtitleMpvConfig.AnyTarget or SubtitleMpvConfig.DefaultTarget
                || TrackLanguagePriority.Catalogue.Any(entry => entry.Label == target)) target = UiText.Translate(target);
            text = UiText.Format("自动 · {0}", target);
        }
        else text = UiText.Translate(row.Text);
        return row with { Text = text, ShortText = text };
    }
}
