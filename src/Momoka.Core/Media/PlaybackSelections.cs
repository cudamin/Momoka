namespace Momoka.Media;

/// <summary>Opaque track GUIDs needed by play/record; contains no login credentials.</summary>
public sealed record FnNasPlaybackSelection(string VideoGuid, IReadOnlyDictionary<int, string> AudioGuids,
    IReadOnlyDictionary<int, string> SubtitleGuids, long DurationTicks)
{
    /// <summary>
    /// 官方前端关字幕 / 本来就没有字幕时发的字面量，<b>不是空串</b>（bundle 里
    /// <c>hiddenSubtitleStream = {guid: "_no_display_", hidden: true}</c>）。<c>subtitle_guid</c> 空着
    /// 在服务端只是被存进去，读回来分不清「没字幕」和「没报过」。
    /// </summary>
    public const string NoSubtitleGuid = "_no_display_";

    /// <summary>
    /// 默认音轨的 GUID：所选索引缺失、或该索引在映射里找不到时用它兜底，别让 <c>audio_guid</c> 空着
    /// （官方前端那一栏永远有值）。一条带 GUID 的音轨都没有时才是空串 —— 那时播放器也没有音轨可报。
    /// </summary>
    public string DefaultAudioGuid { get; init; } = "";

    /// <summary>实际播放的视频流的档位（飞牛 <c>resolution_type</c>，如 <c>1080p</c>）；取不到是空串。</summary>
    public string Resolution { get; init; } = "";

    /// <summary>实际播放的视频流的码率（飞牛 <c>bps</c>）；取不到是 0（官方原画档语义）。</summary>
    public int Bitrate { get; init; }
    public string? PlayLink { get; init; }

    public string AudioGuid(int? index) =>
        index is { } key && AudioGuids.TryGetValue(key, out var value) ? value : DefaultAudioGuid;

    public string SubtitleGuid(int? index) =>
        index is { } key && SubtitleGuids.TryGetValue(key, out var value) && value.Length > 0
            ? value
            : NoSubtitleGuid;
}

/// <summary>
/// The item metadata key and whole-version duration used by Plex timeline reports.
/// Part keys identify files to fetch; official clients report the item key and a global position.
/// Credentials remain in transport headers.
/// </summary>
public sealed record PlexPlaybackSelection(string RatingKey, string MetadataKey, long DurationTicks);
