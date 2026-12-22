using Momoka.Playback;

namespace Momoka.Mpv;

/// <summary>把已选定的轨道和语言写成 mpv 选项。起播保留未指定的默认值，同窗换片必须清掉上一片的选择。</summary>
internal static class MpvTrackOptions
{
    private static readonly KeyValuePair<string, string> SubtitlesOff = new("sid", "no");

    internal static IEnumerable<KeyValuePair<string, string>> ForFile(PlaybackRequest request, bool resetMissing)
    {
        if (request.AudioId is { } audio)
            yield return new("aid", audio.ToString(CultureInfo.InvariantCulture));
        else if (resetMissing)
            yield return new("aid", "auto");

        // 外挂加载失败可能让后续编号前移。先不选，加载后由 PlaybackService 按实际文件匹配。
        if (request.SubtitlesDisabled || request.SelectedExternalSubtitle is not null)
            yield return SubtitlesOff;
        else if (request.SubtitleId is { } subtitle)
            yield return new("sid", subtitle.ToString(CultureInfo.InvariantCulture));
        else if (resetMissing)
            yield return new("sid", "auto");

        if (resetMissing || !string.IsNullOrWhiteSpace(request.AudioLanguage))
            yield return new("alang", request.AudioLanguage ?? "");
        if (resetMissing || !string.IsNullOrWhiteSpace(request.SubtitleLanguage))
            yield return new(SubtitleMpvConfig.SlangOption, request.SubtitleLanguage ?? "");
    }

    // 普通参数或 UI 选项可能在选轨后写入 sid。只为选中的外挂追加保护，保留原始选项供换片签名使用。
    internal static IEnumerable<KeyValuePair<string, string>> ProtectExternalSelection(PlaybackRequest request,
        IReadOnlyList<KeyValuePair<string, string>> options) =>
        request.SelectedExternalSubtitle is null ? options : options.Append(SubtitlesOff);
}
