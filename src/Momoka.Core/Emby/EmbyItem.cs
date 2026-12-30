using System.Text.Json.Serialization;
using Momoka.Infrastructure;
using Momoka.Media;
using Momoka.Playback;

namespace Momoka.Emby;

public static class EmbyItemType
{
    public const string Movie = "Movie";
    public const string Series = "Series";
    public const string Season = "Season";
    public const string Episode = "Episode";
    public const string Video = "Video";
    public const string MusicVideo = "MusicVideo";
    public const string Trailer = "Trailer";
    public const string Folder = "Folder";
    public const string CollectionFolder = "CollectionFolder";
    public const string BoxSet = "BoxSet";
    public const string Playlist = "Playlist";
    public const string Person = "Person";
    public const string Audio = "Audio";
    public const string MusicAlbum = "MusicAlbum";
    public const string MusicArtist = "MusicArtist";
    public const string Genre = "Genre";
    public const string Studio = "Studio";
    public const string Book = "Book";

    private static readonly HashSet<string> Playable =
        new(StringComparer.OrdinalIgnoreCase) { Movie, Episode, Video, MusicVideo, Trailer };

    /// <summary>
    /// Music is excluded from the existing video shelves/search; the music page handles audio,
    /// albums and artists with its own browse and playback contracts.
    /// </summary>
    private static readonly HashSet<string> Music =
        new(StringComparer.OrdinalIgnoreCase) { Audio, MusicAlbum, MusicArtist, MusicVideo };

    /// <summary>The <c>CollectionType</c> values Emby gives a music library.</summary>
    private static readonly HashSet<string> MusicCollections =
        new(StringComparer.OrdinalIgnoreCase) { "music", "musicvideos" };

    /// <summary>
    /// The types 已观看 and 收藏 are not a thing for. A 媒体库 is the shelf the items live on, not one of
    /// them, and a 演职人员 is a name — neither has a watched state to toggle, and the server's copy of
    /// them carries no user data to toggle it on.
    /// <para>
    /// 类型与播出平台同理（2026-10-18）：一个类型名、一家电视台都不是能看的条目。服务器那边也只是把一份
    /// 空 <c>UserData</c> 挂上去，按下去没有任何东西会改。索引卡上那两个按钮从前一直在，是从没人点开过。
    /// </para>
    /// </summary>
    private static readonly HashSet<string> Stateless =
        new(StringComparer.OrdinalIgnoreCase) { CollectionFolder, Person, Genre, Studio };

    public static bool IsPlayable(string? type) => type is not null && Playable.Contains(type);

    /// <summary>
    /// Whether 已观看 and 收藏 apply to this type. Unknown types say yes: a server sending something we
    /// have no name for is still sending an item, and hiding its controls would be a guess.
    /// </summary>
    public static bool TracksUserState(string? type) => type is null || !Stateless.Contains(type);

    /// <summary>Whether this type belongs outside the video-only shelves.</summary>
    public static bool IsMusic(string? type) => type is not null && Music.Contains(type);

    /// <summary>Whether a library's <c>CollectionType</c> makes it a music library.</summary>
    public static bool IsMusicLibrary(string? collectionType) =>
        collectionType is not null && MusicCollections.Contains(collectionType);

    public static string ToChinese(string? type) => type switch
    {
        Movie => "电影",
        Series => "剧集",
        Season => "季",
        Episode => "单集",
        Video => "视频",
        MusicVideo => "音乐视频",
        Trailer => "预告片",
        Folder => "文件夹",
        CollectionFolder => "媒体库",
        BoxSet => "合集",
        Playlist => "播放列表",
        Person => "演职人员",
        Audio => "音乐",
        MusicAlbum => "专辑",
        MusicArtist => "艺术家",
        Genre => "类型",
        Studio => "播出平台",
        null or "" => "",
        _ => type
    };
}

public sealed class EmbyUserData
{
    public long PlaybackPositionTicks { get; set; }

    public int PlayCount { get; set; }

    public bool Played { get; set; }

    public bool IsFavorite { get; set; }

    public double? PlayedPercentage { get; set; }

    public int? UnplayedItemCount { get; set; }

    public DateTimeOffset? LastPlayedDate { get; set; }
}

/// <summary>
/// One chapter marker, as sent with <c>Fields=Chapters</c>. The ones that carry an
/// <see cref="ImageTag"/> also have a still on the server, which is what the seek bar shows
/// when the pointer hovers over that part of the timeline.
/// </summary>
public sealed class ChapterInfo
{
    public long StartPositionTicks { get; set; }

    public string? Name { get; set; }

    /// <summary>Image cache tag; null when the server extracted no still for this chapter.</summary>
    public string? ImageTag { get; set; }

    /// <summary>
    /// Emby's own marker kind: <c>Chapter</c>, <c>IntroStart</c>, <c>IntroEnd</c> or
    /// <c>CreditsStart</c>. Plain chapters often omit it; the three non-chapter kinds are the intro and
    /// credit segments Emby detected, and they are what the 跳过 offer is built from.
    /// </summary>
    public string? MarkerType { get; set; }

    [JsonIgnore]
    public bool HasImage => !string.IsNullOrEmpty(ImageTag);

    [JsonIgnore]
    public double StartSeconds => TimeFormat.ToSeconds(StartPositionTicks);
}

/// <summary>Which end of the episode a server-detected skip range belongs to.</summary>
public enum ServerSkipMarkerKind
{
    /// <summary>A recap and the titles before the episode proper.</summary>
    Opening,

    /// <summary>The credit roll, and anything the release puts after it.</summary>
    Ending
}

/// <summary>
/// A stretch the server itself marked as skippable, with both ends already known.
/// <para>
/// Emby writes its detection into <see cref="EmbyItem.Chapters"/> as <c>IntroStart</c>/<c>IntroEnd</c>/
/// <c>CreditsStart</c> entries. Jellyfin (10.10+) and Plex answer with segments instead of chapters —
/// <c>MediaSegments</c> and <c>Marker</c> respectively — and those carry an end as well, so they are
/// kept in their own shape rather than being forced into a chapter list that has only a start.
/// </para>
/// </summary>
/// <param name="Kind">Opening or ending.</param>
/// <param name="StartSeconds">Where the section begins.</param>
/// <param name="EndSeconds">Where it ends; 0 when the server did not say.</param>
public readonly record struct ServerSkipMarker(
    ServerSkipMarkerKind Kind,
    double StartSeconds,
    double EndSeconds);

public sealed class MediaStream
{
    [JsonIgnore]
    public string? ProviderId { get; set; }

    /// <summary>Plex 的 Index 是服务器流 ID。容器里的 ff-index 另存，不能用 ID 代替。</summary>
    [JsonIgnore]
    internal int? PlexFileIndex { get; set; }

    public int Index { get; set; }

    /// <summary>"Video", "Audio", "Subtitle", "EmbeddedImage".</summary>
    public string Type { get; set; } = "";

    public string? Codec { get; set; }

    /// <summary>
    /// The encoder profile as the server spells it — "Main 10", "High", "dvhe.05.06". Shown in 媒体信息
    /// next to the codec, because "HEVC" alone does not say whether a file is 8-bit or 10-bit.
    /// <para>
    /// The sibling <c>Level</c> is deliberately not mapped: Emby sends it as an integer whose scale
    /// differs per codec (41 for H.264 L4.1, 150 for HEVC L5), so printing it would be guesswork.
    /// </para>
    /// </summary>
    public string? Profile { get; set; }

    public string? Language { get; set; }

    public string? Title { get; set; }

    public string? DisplayTitle { get; set; }

    public string? DisplayLanguage { get; set; }

    public string? ChannelLayout { get; set; }

    public int? Channels { get; set; }

    /// <summary>音轨采样率（Hz）：飞牛读 <c>audio_streams[].sample_rate</c>，Jellyfin 媒体信息读流字段；Emby 不展示。</summary>
    public int? SampleRate { get; set; }

    public int? Height { get; set; }

    public int? Width { get; set; }

    public int? BitRate { get; set; }

    /// <summary>Jellyfin 媒体信息弹窗的编码标签（如 <c>S_TEXT/UTF8</c>）；Emby 不请求也不展示。</summary>
    public string? CodecTag { get; set; }

    /// <summary>Jellyfin 媒体信息的编码等级（数值随编码而变，原样显示）。</summary>
    public int? Level { get; set; }

    public bool? IsAVC { get; set; }

    /// <summary>Jellyfin 媒体信息里可作为动态范围标题的来源，如 <c>Dolby Vision Profile 8.1</c>。</summary>
    public string? VideoDoViTitle { get; set; }

    public int? DvVersionMajor { get; set; }
    public int? DvVersionMinor { get; set; }
    public int? DvProfile { get; set; }
    public int? DvLevel { get; set; }
    public int? RpuPresentFlag { get; set; }
    public int? ElPresentFlag { get; set; }
    public int? BlPresentFlag { get; set; }
    public int? DvBlSignalCompatibilityId { get; set; }

    public string? ColorSpace { get; set; }
    public string? ColorTransfer { get; set; }
    public string? ColorPrimaries { get; set; }
    public string? PixelFormat { get; set; }

    public int? RefFrames { get; set; }

    /// <summary>视频旋转角度（度）；仅 Jellyfin 媒体信息弹窗显示。</summary>
    public int? Rotation { get; set; }

    public string? NalLengthSize { get; set; }

    /// <summary>Jellyfin 的参考帧率；Emby 用 <see cref="AverageFrameRate"/>／<see cref="RealFrameRate"/>。</summary>
    public double? ReferenceFrameRate { get; set; }

    /// <summary>Jellyfin 媒体信息里显示的「畸形」标记；Emby 不提供。</summary>
    public bool? IsAnamorphic { get; set; }

    /// <summary>Jellyfin 媒体信息里的隔行扫描；Emby 不提供。</summary>
    public bool? IsInterlaced { get; set; }

    /// <summary>
    /// 飞牛影视 <c>resolution_type</c> 那个档位字面量（<c>1080p</c> / <c>4k</c> …）。只有飞牛适配器填它
    /// （见 <c>FnNasMediaAdapter.AddStreams</c>）；Emby / Jellyfin / Plex 的流里没有这一项，保持 null。
    /// 播放进度上报的 <c>resolution</c> 就取这个值 —— 那是服务端自己认的档位名，比自己从 Height 推一个更准。
    /// </summary>
    [JsonIgnore]
    public string? ResolutionType { get; set; }

    /// <summary>Bits per colour component: 8 for an ordinary encode, 10 for HDR and most anime releases.</summary>
    public int? BitDepth { get; set; }

    /// <summary>Emby sends these as decimals such as 23.976023; either may be missing.</summary>
    public double? AverageFrameRate { get; set; }

    public double? RealFrameRate { get; set; }

    /// <summary>"SDR", "HDR", "DOVI", "HDR10", "HLG"… — Emby's own spelling varies by version.</summary>
    public string? VideoRange { get; set; }

    /// <summary>
    /// 细分档位（Jellyfin 与 Emby 4.8+）：<c>SDR</c> / <c>HDR10</c> / <c>HDR10Plus</c> / <c>HLG</c> /
    /// <c>DOVI</c> / <c>DOVIWithHDR10</c> / <c>DOVIWithHLG</c> / <c>DOVIWithSDR</c>。老服务器、Plex 与飞牛
    /// 不写这一项，由各适配器把自家的写法折进来（Plex 的 <c>videoDynamicRangeType</c>、飞牛的 <c>dv_profile</c>）。
    /// <para>
    /// 与 <see cref="VideoRange"/> 一起判「HDR / DV」两个角标：<c>DOVIWithHDR10</c> 这种既带 DV 又带
    /// HDR10 的片源只有细分档位说得清 —— 粗档位那边只写一个 <c>DOVI</c>。
    /// </para>
    /// </summary>
    public string? VideoRangeType { get; set; }

    /// <summary>
    /// Emby 4.10 自己的细分枚举：<c>Hdr10</c> / <c>Hdr10Plus</c> / <c>HyperLogGamma</c> /
    /// <c>DolbyVision</c>（规格里的 <c>ExtendedVideoTypes</c>）。它和 <see cref="VideoRangeType"/>
    /// 不是同一套字面量 —— 实测这台 4.10.1 服务器对一篇 Profile 5 的 DV 只发这一项，VideoRangeType 是空的。
    /// </summary>
    public string? ExtendedVideoType { get; set; }

    /// <summary>
    /// 杜比视界的配置档，Emby 4.10 的枚举原文：实测 Profile 5 写成 <c>DoviProfile50</c>，与可读说法
    /// <see cref="ExtendedVideoSubTypeDescription"/> 成对下发。老服务器、Jellyfin 与 Plex 不写这一项。
    /// </summary>
    public string? ExtendedVideoSubType { get; set; }

    /// <summary>The same profile in the server's own words — 实测为 <c>Profile 5.0</c>.</summary>
    public string? ExtendedVideoSubTypeDescription { get; set; }

    /// <summary>
    /// 杜比视界的档位说法：优先照抄服务器的可读版本（实测 <c>Profile 5.0</c>），缺了才退回枚举原文
    /// （<c>DoviProfile50</c>），两项都没有就是空串。不自己从枚举拼 "Profile 5.0" —— 档位编号的拼法由
    /// 服务器决定，抄错不如不写。
    /// </summary>
    [JsonIgnore]
    public string DolbyVisionProfile
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(ExtendedVideoSubTypeDescription))
                return ExtendedVideoSubTypeDescription!.Trim();
            return string.IsNullOrWhiteSpace(ExtendedVideoSubType) ? "" : ExtendedVideoSubType!.Trim();
        }
    }

    /// <summary>
    /// 媒体信息 HDR 一行整段要写的字：杜比视界的档位直接接在服务器的档位写法后面（用户令 2026-10-31
    /// 「直接加到 dv 后面」）—— 实测这集写成 <c>DolbyVision Profile 5.0</c>。不是 DV 的片源不拼档位，
    /// 免得服务器发错字段时把 SDR / HDR10 写成 DV。
    /// </summary>
    [JsonIgnore]
    public string HdrDisplay
    {
        get
        {
            var range = RangeDisplay;
            return IsDolbyVision && range.Length > 0 && DolbyVisionProfile is { Length: > 0 } profile
                ? $"{range} {profile}"
                : range;
        }
    }

    /// <summary>Display aspect ratio as text, e.g. "2.40:1" or "16:9"; often absent.</summary>
    public string? AspectRatio { get; set; }

    public bool IsDefault { get; set; }

    public bool IsForced { get; set; }

    public bool IsExternal { get; set; }

    public bool SupportsExternalStream { get; set; }

    public string? DeliveryUrl { get; set; }

    [JsonIgnore]
    public bool IsAudio => string.Equals(Type, "Audio", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsSubtitle => string.Equals(Type, "Subtitle", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsVideo => string.Equals(Type, "Video", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The frame rate to reason about, or 0 when the server reported none. Prefers the average, which
    /// is the honest number for a VFR file; the real rate on one of those is the peak, and treating a
    /// 24fps film as 60fps because a few frames were duplicated would switch display sync off.
    /// </summary>
    [JsonIgnore]
    public double FrameRate => AverageFrameRate ?? RealFrameRate ?? 0;

    /// <summary>
    /// True for any high-dynamic-range flavour. Matched as a substring because the field holds
    /// "HDR", "HDR10", "HDR10Plus", "DOVI" or "DolbyVision" depending on the Emby version and the
    /// file, and everything except a bare "SDR" wants tone mapping.
    /// <para>
    /// 三个字段都要看：Emby 4.10 把 Profile 5 的 DV 写成 <c>VideoRange="DolbyVision"</c>，
    /// Jellyfin 可能只把 DV 写在 <c>VideoRangeType</c>，Plex 的写法则落在细分字段里。只认粗档位会让
    /// 这种片源整条 HDR 管线按 SDR 走（设置页的「HDR 处理」也就下发不到目标空间）。
    /// </para>
    /// </summary>
    [JsonIgnore]
    public bool IsHdr =>
        IsDolbyVision ||
        Contains(RangeText, "HDR") ||
        Contains(RangeText, "HLG") ||
        Contains(RangeText, "HyperLogGamma");

    /// <summary>
    /// 服务器把这份视频标成杜比视界，无论它用哪套拼法：<c>DOVI</c>、<c>Dolby Vision</c>、
    /// Emby 4.10 的 <c>DolbyVision</c>、Plex 的独立记号 <c>DV</c>，或编码档位里的
    /// <c>dvhe.05.06</c> / <c>dvh1.08.07</c> / <c>dav1.10.08</c>。
    /// </summary>
    [JsonIgnore]
    public bool IsDolbyVision =>
        MentionsDolbyVision(RangeText) || IsDolbyVisionProfile(Profile);

    /// <summary>
    /// 媒体信息表 HDR 那一行要的服务器原文。优先挑提到杜比视界的那一项 —— 粗档位写 <c>HDR</c>、
    /// 细分档位才写 <c>DOVI…</c> 的服务器上，只读粗档位会把 DV 藏掉；SDR 与未知给空串，整行不画。
    /// </summary>
    [JsonIgnore]
    public string RangeDisplay
    {
        get
        {
            if (!IsHdr) return "";

            var candidates = new[] { VideoRange, VideoRangeType, ExtendedVideoType };
            foreach (var candidate in candidates)
                if (MentionsDolbyVision(candidate)) return candidate!.Trim();

            // 档位字段都没写 DV、只有编码档位前缀写着 dvhe…：那一位也是服务器原文，并且比粗档位更具体。
            if (IsDolbyVisionProfile(Profile)) return Profile!;

            foreach (var candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                if (string.Equals(candidate, "SDR", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(candidate, "None", StringComparison.OrdinalIgnoreCase)) continue;
                return candidate.Trim();
            }

            return Profile ?? "";
        }
    }

    /// <summary>
    /// 片源自带的动态范围角标：<c>HDR</c>、<c>DV</c>、<c>HDR/DV</c>；SDR 与未知一律空串（用户令 2026-10-25
    /// 「片源带 HDR/DV 时标题也要带上，放在视频编码后面，HDR/DV 都有的时候 HDR 在前 DV 在后」）。
    /// <para>
    /// HDR 这一格涵盖 <b>HDR10、HDR10+（HDR10Plus）、HLG</b> 三种（用户令 2026-10-25「包括 HDR10+、HDR10、
    /// HLG」）—— 它们都是 HDR 片源，屏上不必再把服务器那套枚举名逐字抄一遍。
    /// </para>
    /// <para>
    /// 与 <see cref="IsHdr"/> 不是一回事：那个是「要不要色调映射」的开关，DV 也算在里面；这一条只回答
    /// 「屏上写哪几个字」，所以 DV 单飞时只写 DV、不写 HDR（profile 5 那种 DV 底子是 SDR）。判据合三个
    /// 字段看 —— 粗档位、细分档位，以及编码档位里的 <c>dvhe.05.06</c> 这类 DV 专用前缀（见 <see cref="Profile"/>）。
    /// </para>
    /// </summary>
    [JsonIgnore]
    public string DynamicRangeLabel
    {
        get
        {
            var range = RangeText;
            var hdr = Contains(range, "HDR") || Contains(range, "HLG") || Contains(range, "HyperLogGamma");
            var dolbyVision = IsDolbyVision;

            return (hdr, dolbyVision) switch
            {
                (true, true) => "HDR/DV",
                (true, false) => "HDR",
                (false, true) => "DV",
                _ => ""
            };
        }
    }

    /// <summary>
    /// 分辨率档位：「1080p」「4K」… —— 宽高一起读，宽银幕裁切出来的 <c>1920×804</c> 不会掉成 720p
    /// （见 <see cref="MediaResolution.Describe"/>）。两维都没给是空串。
    /// </summary>
    [JsonIgnore]
    public string ResolutionLabel => MediaResolution.Describe(Width, Height);

    /// <summary>粗档位、细分档位与 Emby 4.10 的扩展枚举拼成一串，给上面的判据读；都缺就是空串。</summary>
    private string RangeText => string.Join(' ',
        new[] { VideoRange, VideoRangeType, ExtendedVideoType }.Where(value => !string.IsNullOrWhiteSpace(value)));

    private static bool MentionsDolbyVision(string? text) =>
        Contains(text, "DOVI") || Contains(text, "Dolby") || MediaCodec.Mentions(text, "DV");

    /// <summary>DV 的编码档位前缀：<c>dvhe.05.06</c>（HEVC）、<c>dvh1.08.07</c>、<c>dav1.10.08</c>（AV1）。</summary>
    private static bool IsDolbyVisionProfile(string? profile) => profile is { Length: >= 4 } &&
        (profile.StartsWith("dvhe", StringComparison.OrdinalIgnoreCase) ||
         profile.StartsWith("dvh1", StringComparison.OrdinalIgnoreCase) ||
         profile.StartsWith("dav1", StringComparison.OrdinalIgnoreCase));

    private static bool Contains(string? text, string token) =>
        text is { Length: > 0 } && text.Contains(token, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True for subtitle codecs Emby can hand over as a standalone text file. Image-based
    /// subtitles (PGS, VobSub) can only be selected inside the container.
    /// </summary>
    [JsonIgnore]
    public bool IsTextSubtitle => IsSubtitle && Codec is not null && Codec.ToLowerInvariant() is
        "srt" or "subrip" or "ass" or "ssa" or "webvtt" or "vtt" or "mov_text" or "text" or "microdvd" or "sami" or "smi";

    /// <summary>
    /// A label good enough for a track picker even when the server sends nothing useful.
    /// <para>
    /// 服务器给了可读的 <see cref="DisplayTitle"/> 就照抄（Emby 通常给的就是「简体中文 (SRT)」那种写法）。
    /// 自己拼的时候三处都要换成人话，因为飞牛的流只发机器读数：语言是 <c>chi</c>／<c>bul</c>、编码是
    /// <c>subrip</c>，照抄出来是「chi · 1 · SUBRIP」—— 2026-11-08 用户报的就是这个（「飞牛的字幕识别有
    /// 问题吧」）。语言码换成名字，标题里认得的词也换成名字（<c>Traditional</c> → 繁体），编码走
    /// <see cref="MediaCodec"/>（<c>subrip</c> → SRT）。标题要是只把语言又说了一遍（<c>bul</c> + 「Bulgarian」），
    /// 那一句就省掉，不写两遍同一件事。
    /// </para>
    /// </summary>
    public string ToDisplayLabel()
    {
        if (!string.IsNullOrWhiteSpace(DisplayTitle)) return Decorate(DisplayTitle!);

        var parts = new List<string>(4);
        var language = LanguageLabel();
        if (language.Length > 0) parts.Add(language);
        var title = TrackLanguagePriority.DescribeTitle(Title);
        if (title.Length > 0 && !title.Equals(language, StringComparison.OrdinalIgnoreCase)) parts.Add(title);
        var codec = MediaCodec.Describe(Codec);
        if (codec.Length > 0) parts.Add(codec);
        if (IsAudio && !string.IsNullOrWhiteSpace(ChannelLayout)) parts.Add(ChannelLayout!.Trim());
        if (parts.Count == 0) parts.Add($"轨道 {Index}");
        return Decorate(string.Join(" · ", parts));
    }

    /// <summary>
    /// 轨道的语言名。服务器的可读语言优先照抄 —— Emby 的 <see cref="DisplayLanguage"/> 已经是「Chinese」
    /// 「日语」这类名字；只有机器码时才换成名字，认不出来的码原样留着。
    /// </summary>
    private string LanguageLabel() =>
        !string.IsNullOrWhiteSpace(DisplayLanguage) ? DisplayLanguage!.Trim() : TrackLanguagePriority.Describe(Language);

    private string Decorate(string label)
    {
        if (IsForced) label += "（强制）";
        if (IsExternal) label += "（外挂）";
        return label;
    }
}

public sealed class MediaSource
{
    /// <summary>Provider-resolved original media URL. Authentication remains on the captured connection.</summary>
    [JsonIgnore]
    public Uri? DirectStreamUrl { get; set; }

    /// <summary>Ordered files of one Plex Media version; never separate version-picker entries.</summary>
    [JsonIgnore]
    public IReadOnlyList<PlaybackPart> MediaParts { get; set; } = [];

    public string Id { get; set; } = "";

    /// <summary>
    /// 这一版在服务器上<b>自己的条目号</b>。多版本电影在 Emby 里每一版都是独立条目，合并进主条目的
    /// 媒体源表时把它捎上 —— 版本的入库时间按它问（见 <see cref="ItemDetail.OrderVersionsNewestFirst"/>；
    /// 备选版本条目被服务器藏起来、批量列表问不到，只有带着这个号一条请求才认）。空表示服务器没给，
    /// 那一版不参与按时间排序。
    /// </summary>
    public string ItemId { get; set; } = "";

    public string? Name { get; set; }

    public string? Path { get; set; }

    /// <summary>飞牛 <c>stream/list</c> 文件行的入库／创建时间（<c>createTime</c>，秒级时间戳）。</summary>
    public DateTimeOffset? CreatedAt { get; set; }

    /// <summary>飞牛 <c>stream/list</c> 文件行的文件出生时间（<c>fileBirthTime</c>）；官方详情「更新时间」读它。</summary>
    public DateTimeOffset? UpdatedAt { get; set; }

    /// <summary>飞牛文件行所属文件夹 GUID（<c>parentFvGuid</c>），管理员「打开文件夹」要用。</summary>
    public string? ParentFolderGuid { get; set; }

    public string? Container { get; set; }

    /// <summary>Jellyfin 媒体源容器格式列表（<c>Formats</c>）；Emby 不发送。</summary>
    public List<string>? Formats { get; set; }

    /// <summary>Jellyfin 媒体源类型（如 <c>Default</c>、<c>Grouping</c>）。</summary>
    public string? Type { get; set; }

    /// <summary>Jellyfin 媒体源时间戳（视频流信息末尾那行）；没有就不显示。</summary>
    public string? Timestamp { get; set; }

    public long? Size { get; set; }

    public long? RunTimeTicks { get; set; }

    public int? Bitrate { get; set; }

    public bool SupportsDirectPlay { get; set; }

    public bool SupportsDirectStream { get; set; }

    public bool? SupportsTranscoding { get; set; }

    // Plex 选版本使用服务器的 Media 数组下标，不能按过滤、排序后的菜单位置推算。
    [JsonIgnore]
    public int? PlexMediaIndex { get; set; }

    public int? DefaultAudioStreamIndex { get; set; }

    public int? DefaultSubtitleStreamIndex { get; set; }

    public List<MediaStream> MediaStreams { get; set; } = [];

    [JsonIgnore]
    public IEnumerable<MediaStream> AudioStreams => MediaStreams.Where(stream => stream.IsAudio);

    [JsonIgnore]
    public IEnumerable<MediaStream> SubtitleStreams => MediaStreams.Where(stream => stream.IsSubtitle);

    [JsonIgnore]
    public MediaStream? PrimaryVideoStream => MediaStreams.FirstOrDefault(stream => stream.IsVideo);

    /// <summary>"1080p · HEVC · MKV · 8.4 GB" for the progress bar, the version menu and the 播放信息 overlay.</summary>
    /// <param name="includeSize">False when the media-source label already puts the file size before its name.</param>
    public string ToQualityLabel(bool includeSize = true)
    {
        var parts = new List<string>(4);
        var video = PrimaryVideoStream;
        if (video?.ResolutionLabel is { Length: > 0 } resolution) parts.Add(resolution);
        if (!string.IsNullOrWhiteSpace(video?.Codec)) parts.Add(video!.Codec!.ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(Container)) parts.Add(Container!.ToUpperInvariant());
        if (includeSize && TimeFormat.FileSize(Size) is { Length: > 0 } size) parts.Add(size);
        return string.Join("  ·  ", parts);
    }

    /// <summary>
    /// 「417.7 MB · 1080p · HEVC · HDR/DV · AAC · Studio GreenTea」—— 这一份文件的读数（文件大小、分辨率、
    /// 视频编码、动态范围、音频格式、组名），详情页那行「视频：…」与播放页左上角第二行共用这些字段（用户令
    /// 2026-10-09「这里显示的视频信息改为 文件大小 分辨率 视频编码 音频格式 组名，播放页面标题的也改成
    /// 一样的」；2026-10-25 起 HDR/DV 角标跟在视频编码后面，SDR 片源不多写一个字）。逐项为空即跳过，全空给
    /// 空串 —— 集成模式那一行空串＝副标题框收起。
    /// <para>
    /// 与 <see cref="ToQualityLabel"/> 分工不同，两条都要留着：那条是**画质**读数（分辨率·视频编码·容器·
    /// 大小），进度条中间、版本菜单右列、播放信息浮层问它；这条是**文件信息**读数，容器不写（详情页
    /// 「媒体信息」表里「格 式」那行已经说了），改带音频格式与制作组。
    /// </para>
    /// </summary>
    public string ToFileInfoLabel(bool compactSize = false, bool includeGroup = true)
    {
        var parts = new List<string>(6);
        var video = PrimaryVideoStream;

        if (TimeFormat.FileSize(Size, compact: compactSize) is { Length: > 0 } size) parts.Add(size);
        if (video?.ResolutionLabel is { Length: > 0 } resolution) parts.Add(resolution);
        if (video is not null && VideoCodecLabel(video) is { Length: > 0 } codec) parts.Add(codec);
        if (video?.DynamicRangeLabel is { Length: > 0 } range) parts.Add(range);
        if (PrimaryAudioCodec() is { Length: > 0 } audioCodec) parts.Add(audioCodec.ToUpperInvariant());
        if (includeGroup && ReleaseGroup.FromFileName(Path) is { Length: > 0 } group) parts.Add(group);

        return string.Join("  ·  ", parts);
    }

    /// <summary>
    /// 视频编码那一格：媒体源名字或文件名里写明 x264/x265 时用那个写法，认不出仍是服务器给的编码名。
    /// <para>
    /// MediaInfo 的 Writing library 服务器不会发（Emby、Jellyfin、Plex、飞牛影视的媒体流里都没有这一项），
    /// 客户端手上能核对的是媒体源名字与文件名。名字与编码对不上时以编码为准 —— 名字里的 x264 不该把一份
    /// HEVC 的片子写成 x264。
    /// </para>
    /// </summary>
    private string VideoCodecLabel(MediaStream video)
    {
        if (EncoderLibraryHint(video.Codec) is { } hint) return hint;

        var codec = video.Codec;
        return string.IsNullOrWhiteSpace(codec) ? "" : codec.ToUpperInvariant();
    }

    /// <summary>
    /// 名字里写明的编码库：x264 / x265（不认 H265 这种编码名，也不是 Writing library 的口径）。两个都写着
    /// 时按视频编码挑；编码缺失才由名字单独决定，别的编码（AV1 等）不拿名字去改它。
    /// </summary>
    private string? EncoderLibraryHint(string? codec)
    {
        var fileName = Path is { Length: > 0 } path ? System.IO.Path.GetFileName(path) : null;
        var x264 = MediaCodec.Mentions(Name, "x264") || MediaCodec.Mentions(fileName, "x264");
        var x265 = MediaCodec.Mentions(Name, "x265") || MediaCodec.Mentions(fileName, "x265");
        if (!x264 && !x265) return null;

        if (IsHevc(codec)) return x265 ? "x265" : null;
        if (IsH264(codec)) return x264 ? "x264" : null;
        if (!string.IsNullOrWhiteSpace(codec)) return null;
        return x264 ? "x264" : "x265";
    }

    private static bool IsH264(string? codec) =>
        string.Equals(codec, "h264", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(codec, "avc", StringComparison.OrdinalIgnoreCase);

    private static bool IsHevc(string? codec) =>
        string.Equals(codec, "hevc", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(codec, "h265", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 正在放这一版的主音轨编码：服务器点名的默认音轨优先（<see cref="DefaultAudioStreamIndex"/>），找不到就
    /// 退到第一条音轨。取编码而不是语言，是与「视频编码」对称、且不随「当前选了哪条轨」而变。
    /// </summary>
    private string? PrimaryAudioCodec()
    {
        var audio = DefaultAudioStreamIndex is { } index
            ? MediaStreams.FirstOrDefault(stream => stream.IsAudio && stream.Index == index)
            : null;
        audio ??= AudioStreams.FirstOrDefault();
        return audio?.Codec;
    }
}

/// <summary>
/// One credited person, as Emby sends it alongside a single item. The server leaves People out of
/// list responses, so this is only populated on an item fetched by id.
/// </summary>
public sealed class EmbyPerson
{
    /// <summary>Local Plex tag navigation; never an Emby person id or a cloud URL.</summary>
    [JsonIgnore]
    public PlexBrowseRelation? PlexRelation { get; set; }

    /// <summary>Plex may supply a readable credit without a navigable tag identity.</summary>
    [JsonIgnore]
    public bool DisplayWithoutIdentity { get; set; }

    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>The character an actor plays; empty for crew.</summary>
    public string? Role { get; set; }

    /// <summary>The kind of credit: "Actor", "GuestStar", "Director", "Writer", "Producer".</summary>
    public string? Type { get; set; }

    /// <summary>Image cache tag for the portrait; null when the server holds no photo.</summary>
    public string? PrimaryImageTag { get; set; }

    /// <summary>飞牛人员行上的 <c>trim_id</c>；有值时人物卡才给「刷新元数据」（官方 canRefreshMetadata）。</summary>
    public string? FnNasTrimId { get; set; }

    /// <summary>What a portrait card shows under the name: the character, else the credit.</summary>
    [JsonIgnore]
    public string Credit => Role is { Length: > 0 } role ? role.Trim() : CreditName(Type);

    /// <summary>
    /// 一种署名的中文说法。演职人员那一排、人物页的影视作品分组和沉浸模式的详情页导演行读的都是这一份 ——
    /// 三处各写一套的结果是同一个人在三处叫三个名字。
    /// </summary>
    public static string CreditName(string? type) => type switch
    {
        "Actor" => "演员",
        "GuestStar" => "客串",
        "Director" => "导演",
        "Writer" => "编剧",
        "Producer" => "制片",
        "Composer" => "配乐",
        null or "" => "",
        _ => type
    };
}

/// <summary>
/// A production company as Emby sends it. Only the name is kept: 「TBS」 is a segment of the detail
/// page's facts line, and this client has nowhere to browse a studio to. The server also sends an
/// <c>Id</c> here, but as a JSON <em>number</em> rather than the string it uses for item ids — reading
/// it into a <see cref="string"/> throws and takes the whole detail response down with it, so the
/// field is deliberately absent and left to be ignored.
/// </summary>
public sealed class EmbyStudio
{
    public string Name { get; set; } = "";
}

public sealed class EmbyNamedId
{
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
}

public sealed class EmbyItem
{
    /// <summary>运行期所属服务器账号；不进入服务器 JSON 或持久化设置。</summary>
    [JsonIgnore]
    public EmbySessionScope? Source { get; set; }

    /// <summary>Local confirmation revision when the producing request began; never sent to a server.</summary>
    [JsonIgnore]
    public long UserStateReadRevision { get; set; } = -1;

    /// <summary>来自飞牛 play/list 的可移除记录；普通条目与合成下一集不能继承此入口。</summary>
    [JsonIgnore]
    public bool IsFnNasResumeRecord { get; set; }
    /// <summary>条目授权所属的读取代次；旧CanEditItems不能跨同身份权限更新继续授权。</summary>
    [JsonIgnore]
    public long PermissionReadRevision { get; set; } = -1;

    /// <summary>区分不同服务器、不同账号上编号相同的条目。</summary>
    [JsonIgnore]
    public string IdentityKey => Source is { } source ? $"{source.Key}:{Id}" : Id;

    public string Id { get; set; } = "";

    /// <summary>Server playlist member identity; two occurrences of one media item have different values.</summary>
    public string? PlaylistItemId { get; set; }

    public string Name { get; set; } = "";

    /// <summary>
    /// 这一份是个存根：只有 id、名字、类型（顶多再加一张海报的标签），别的字段不是「空的」而是「没问过」。
    /// <para>
    /// 两处会造这种东西：<c>ItemDetail.TitleTarget</c>（集页上那行剧名点过去）和 <c>ItemDetail.Cast</c>（演职人员
    /// 那一排卡片）。它们手上只有父条目或者演员的 id 和名字，落到详情页之后由那一页按 id 重新问一遍。
    /// </para>
    /// <para>
    /// 详情页拿这一位决定要不要「先用手上这份画一屏」（<c>DetailViewModel.Preview</c>）：列表接口回来的条目带着
    /// 简介、类型和全部图片标签，先画一屏是白赚的；而拿一个存根先画，屏上就是先写一遍「暂无简介」再换成真的、
    /// 头图的位置先空一下再长出来 —— 那不是快，是闪。显式一位而不是「看看有没有简介」那类猜法：一部真的没写简介
    /// 的电影和一个存根，猜法分不出来。
    /// </para>
    /// </summary>
    [JsonIgnore]
    public bool IsStub { get; set; }

    public string? OriginalTitle { get; set; }

    public string? SortName { get; set; }

    public string Type { get; set; } = "";

    public string? ServerId { get; set; }

    /// <summary>
    /// 服务器上这个条目自己的文件路径（Emby 只在请求带 <c>Fields=Path</c> 时才发）。MoviePilot 的整理/转移要拿它
    /// 当「这是磁盘上的哪个文件」。多版本条目每一版各自的路径在 <see cref="MediaSource.Path"/> 上，这一份是条目级的那个。
    /// </summary>
    public string? Path { get; set; }

    public string? LocationType { get; set; }

    /// <summary>The server's size for this item's own file, not the sum of its alternate versions.</summary>
    public long? Size { get; set; }

    public string? Overview { get; set; }

    /// <summary>关联在此条目下的服务器内预告数量；缺失时不假定存在。</summary>
    public int? LocalTrailerCount { get; set; }

    /// <summary>Jellyfin 详情提供的特典数量；Emby 官方详情不以此数量决定读取。</summary>
    public int? SpecialFeatureCount { get; set; }

    /// <summary>服务器给附加内容的分类，例如 BehindTheScenes、Interview、DeletedScene。</summary>
    public string? ExtraType { get; set; }

    /// <summary>Jellyfin 条目的播放许可；明确 None 的附加项不提供播放操作。</summary>
    public string? PlayAccess { get; set; }

    /// <summary>服务器提供的预告网页地址。播放前由 <see cref="ItemTrailers.Remote"/> 筛选。</summary>
    public List<MediaTrailerUrl>? RemoteTrailers { get; set; }

    public int? ProductionYear { get; set; }

    public DateTimeOffset? PremiereDate { get; set; }

    /// <summary>
    /// When a show finished, which is what turns its facts line into 「2016 – 2018」 rather than a bare
    /// premiere year. Sent only for a series that has ended, and only when asked for by name: this
    /// server omits it — along with the studios, the rating and the premiere date itself — from any
    /// response whose <c>Fields</c> did not list it (see <see cref="EmbyFields.Detail"/>).
    /// </summary>
    public DateTimeOffset? EndDate { get; set; }

    /// <summary>剧集的播出状态：Continuing 或 Ended；缺失时不推测仍在连载。</summary>
    public string? Status { get; set; }

    public DateTimeOffset? DateCreated { get; set; }

    public long? RunTimeTicks { get; set; }

    public int? IndexNumber { get; set; }

    public int? IndexNumberEnd { get; set; }

    public int? ParentIndexNumber { get; set; }

    public bool IsFolder { get; set; }

    /// <summary>Emby 的逐项删除授权；批量删除同时核对当前账号策略。</summary>
    public bool? CanDelete { get; set; }

    /// <summary>条目自带的逐项下载授权（Emby <c>BaseItemDto.CanDownload</c>／Jellyfin 同名字段）；null 为服务器未答。</summary>
    public bool? CanDownload { get; set; }

    /// <summary>Emby 条目是否支持续播（<c>BaseItemDto.SupportsResume</c>）；null 为服务器未答。</summary>
    public bool? SupportsResume { get; set; }

    /// <summary>服务器返回的媒体种类，用于播放列表与 Emby 花絮入口适用性。</summary>
    public string? MediaType { get; set; }

    public string? CollectionType { get; set; }

    /// <summary>
    /// 封面实际所属的条目。文件夹的封面借自它下面第一个条目，图片接口要按这个 Id 取，拿文件夹自己的 Id
    /// 会 404（2026-11-01 实测）。普通条目这个字段为空，图片就是它自己。
    /// </summary>
    public string? PrimaryImageItemId { get; set; }

    /// <summary>
    /// 库根条目有哪几面墙（<c>movies</c>、<c>series</c>、<c>genres</c>、<c>folders</c>…）。
    /// Emby 的 <c>/Users/{id}/Views</c> 不返回它，只有按条目问库根时才带 —— 混合内容库没有
    /// <see cref="CollectionType"/>，正是靠这份表识别，见 <see cref="LibraryBrowse.IsMixedContent"/>。
    /// </summary>
    public List<string>? Subviews { get; set; }

    public string? SeriesId { get; set; }

    public string? SeriesName { get; set; }

    public string? SeasonId { get; set; }

    public string? SeasonName { get; set; }

    public string? ParentId { get; set; }

    public string? Album { get; set; }
    public string? AlbumId { get; set; }
    public List<string> Artists { get; set; } = [];
    public List<EmbyNamedId> ArtistItems { get; set; } = [];
    public List<EmbyNamedId> AlbumArtists { get; set; } = [];

    public int? ChildCount { get; set; }

    /// <summary>
    /// 整棵子树里的条目数，Emby／Jellyfin 的 <c>RecursiveItemCount</c>。飞牛的媒体库对象自己不带这个数，
    /// 由 <c>mediadb/sum</c> 按库补上 —— 主页库排的读数要用它，不能用货架装了多少张卡（上限 24）。
    /// </summary>
    public int? RecursiveItemCount { get; set; }

    /// <summary>
    /// 这部剧在库里有几集 —— <b>本地集数</b>，不是元数据说的总集数。只有飞牛的列表会带
    /// （<c>local_number_of_episodes</c>），Emby / Jellyfin / Plex 一律 null。
    /// <para>
    /// 和 <see cref="ChildCount"/> 不是一回事：飞牛的「几季」走 <c>local_number_of_seasons</c>（→ ChildCount），
    /// 集数是另一个字段。2026-10-25 在用户服务器上核过两条真实数据：《牧神记 年番1》元数据 105 集、库里 14 集；
    /// 《JOJO的奇妙冒险》本地两季共 3 集 —— 所以这个数是**整部剧跨季的本地合计**，不是某一季的。
    /// </para>
    /// <para>
    /// 卡片右上角那颗角标写的就是它（<see cref="LibraryCardText.EpisodeCount"/>）。飞牛不给「未看几集」，
    /// 于是同一个位置改说这部剧库里有多少集。
    /// </para>
    /// </summary>
    public int? LocalEpisodeCount { get; set; }

    public float? CommunityRating { get; set; }

    /// <summary>
    /// 影评人评分，0–100。Emby 里叫「影评指数」，装了 OMDb 那类插件时它就是烂番茄的新鲜度 —— 也是这个客户端能
    /// 拿到的<b>唯一一个真正独立于 <see cref="CommunityRating"/> 的数</b>（见 <see cref="ItemScore"/>）。
    /// <para>
    /// 和 <see cref="CommunityRating"/> 一样是 Fields 点名才发的，所以 <see cref="EmbyFields.Detail"/> 里带着它。
    /// 「编辑元数据」那条路读的是另一个接口（不带 Fields 的单条目接口，回的是完整报文），所以那一头一直读得到它，
    /// 这里从前读不到 —— 两条路各走各的，不矛盾。
    /// </para>
    /// </summary>
    public float? CriticRating { get; set; }

    /// <summary>
    /// 这个条目在服务器上对上了哪几家刮削源的 id —— <c>Tmdb</c> / <c>Imdb</c> / <c>Tvdb</c> / <c>Douban</c>。
    /// <para>
    /// <b>只有 id，没有分数。</b>服务器上豆瓣、TMDB、IMDb 三家的大众分都写进同一个
    /// <see cref="CommunityRating"/>，客户端换不出来，能说的只有「这个条目属于哪一家」。比对的人不止一个
    /// （MoviePilot 的入库匹配、多版本发现），所以比较由调用方显式做、不吃字典自己的比较器：**键的大小写不要指望
    /// 这个字典自己** —— <c>System.Text.Json</c> 会新建一个默认比较器的字典把这里整个换掉。
    /// </para>
    /// <para>
    /// 形状照 <see cref="ImageTags"/> 来（服务器的 schema 说这个字典的值全是字符串）。
    /// </para>
    /// </summary>
    public Dictionary<string, string> ProviderIds { get; set; } = [];

    /// <summary>
    /// 人物条目上的出生地，按服务器的顺序。Jellyfin 的 <c>Person</c> 把它放在
    /// <c>ProductionLocations</c> 里（TMDB 的 PlaceOfBirth 落到这里，见
    /// <c>TmdbPersonProvider</c>），Emby 的 <c>Person</c> 用同一个字段名。只有点名
    /// <c>Fields=ProductionLocations</c> 的人物详情请求会带回来；影视条目的这一项是空的。
    /// </summary>
    public List<string> ProductionLocations { get; set; } = [];

    public string? OfficialRating { get; set; }

    public double? PrimaryImageAspectRatio { get; set; }

    public List<string> Genres { get; set; } = [];

    /// <summary>
    /// 服务端原样给的题材取值。飞牛的 <c>item.genres</c> 是数字 ID（<c>[1,10,2,9]</c>），适配器把它们换成
    /// 中文名填进 <see cref="Genres"/>，原值留在这里给必须回传服务端的请求用 —— 飞牛的「更多类似」就是拿
    /// 首个题材 ID 当 <c>item/list</c> 的筛选条件（见 <c>FnNasMediaAdapter.GetSimilarAsync</c>）。Emby／
    /// Jellyfin／Plex 的题材本来就是名字，这一项不填。
    /// </summary>
    [JsonIgnore]
    public List<string> NativeGenres { get; set; } = [];

    /// <summary>Free-form server tags; some libraries carry 动画/动漫 here rather than in Genres.</summary>
    public List<string> Tags { get; set; } = [];

    /// <summary>
    /// Who made it, in the server's order. Emby lists every credited company, so a film can arrive with
    /// four of them; the facts line shows the first, which is the broadcaster or the lead studio.
    /// </summary>
    public List<EmbyStudio> Studios { get; set; } = [];

    public Dictionary<string, string> ImageTags { get; set; } = [];

    /// <summary>
    /// 飞牛卡的封面拼图。文件夹读 <c>poster_list</c>，官方按 1／2／3／4 张分别排版（最多四张）；
    /// 媒体库读 <c>posters</c>，官方库卡在 Multiple 封皮下取前三张并排。普通条目才用单张 <c>poster</c>；
    /// 没有这一格时卡片只剩一个字形占位。
    /// </summary>
    public List<string> PosterPaths { get; set; } = [];

    public List<string> BackdropImageTags { get; set; } = [];

    /// <summary>
    /// The show's logo, as the server hands it to an episode or a season. Emby fills these two on any item
    /// that has no logo of its own but whose parent does — which is the whole reason an episode page can
    /// show the show's name plate. Both or neither: the tag belongs to the other item's id.
    /// </summary>
    public string? ParentLogoItemId { get; set; }

    public string? ParentLogoImageTag { get; set; }

    /// <summary>
    /// The show's backdrop, as the server hands it to an episode or a season — the same inherited-image walk
    /// as <see cref="ParentLogoItemId"/>, for the one artwork an episode almost never has of its own. A
    /// backdrop is what the home page's banner stands on, and an episode without this one would drop to its
    /// own still: a frame out of the video where a picture made to be a background belongs.
    /// <para>
    /// A list rather than one tag, because that is how the server sends backdrops (see
    /// <see cref="BackdropImageTags"/>); the first is the one anything here asks for.
    /// </para>
    /// </summary>
    public string? ParentBackdropItemId { get; set; }

    public List<string> ParentBackdropImageTags { get; set; } = [];

    /// <summary>
    /// 这个剧的缩略图，服务器发给单集或季的那一份 —— 「集页面要用这个剧的背景图或缩略图」里的第二档，也是剧集
    /// 除了背景图之外唯一一张宽幅的画面。
    /// <para>
    /// 两套字段而不是一套，因为服务器就是发两套：<see cref="ParentThumbItemId"/> 是那趟继承图片的上溯 —— 它停在
    /// 手上有这张图的那一层，所以单集拿到的可能是季的；<see cref="SeriesThumbImageTag"/> 明说是这个剧的，和
    /// <see cref="SeriesId"/> 配成一对。先问后者（见 <see cref="ItemArtwork.Inherited"/>）：用户要的是「这个剧的」。
    /// </para>
    /// </summary>
    public string? ParentThumbItemId { get; set; }

    public string? ParentThumbImageTag { get; set; }

    public string? SeriesThumbImageTag { get; set; }

    public EmbyUserData? UserData { get; set; }

    /// <summary>Emby 条目级编辑授权，明确值优先于管理员策略；Jellyfin 合集按账号策略。</summary>
    public bool? CanEditItems { get; set; }

    public List<MediaSource> MediaSources { get; set; } = [];

    /// <summary>飞牛 item 的 ancestor_guid；用于精确匹配移出/恢复所属媒体库，不是父季或目录ID。</summary>
    public string? FnNasLibraryGuid { get; set; }

    /// <summary>
    /// 飞牛 <c>item/{guid}</c> 的 <c>trim_id</c>：刮削关联标识，官方网页端用它决定「管理版本」「解除匹配」
    /// 是否出现（<c>!!trimId</c>）。它不是 TMDB／IMDb 号，不能写进 <see cref="ProviderIds"/> 当外部 ID 用。
    /// </summary>
    public string? FnNasTrimId { get; set; }

    /// <summary>
    /// 飞牛「其他」库（<c>category=Others</c> → <c>homevideos</c>）里的条目：官方 <c>canRescrap</c>
    /// 排除该库，不摆「手动匹配影片」。
    /// </summary>
    public bool FnNasOtherLibrary { get; set; }

    /// <summary>
    /// 飞牛「其他」库的库卡或库根列表页条目：官方 <c>canDelete</c> 在这些位置不给删除
    /// （文件夹下钻 <c>depth&gt;1</c> 与详情页照常）。由适配器按查询上下文写入，不是服务端字段。
    /// </summary>
    public bool FnNasDeleteBlocked { get; set; }

    /// <summary>
    /// 列表响应自带的画质档位（飞牛 <c>media_stream.resolutions</c>，如 <c>1080p</c> / <c>4k</c>）。
    /// 别的后端不在列表里发这一项，所以为空；要完整流信息的地方仍读 <see cref="MediaSources"/>。
    /// </summary>
    public List<string> Resolutions { get; set; } = [];

    /// <summary>
    /// The tracks, flattened out of the media source. Browse and detail responses leave this empty —
    /// they carry <see cref="MediaSources"/> instead — but a session's NowPlayingItem is sent with
    /// the streams and no sources at all, which is how the 服务器 page names what is being decoded.
    /// </summary>
    public List<MediaStream> MediaStreams { get; set; } = [];

    /// <summary>Chapter markers, in timeline order; empty unless the request asked for them.</summary>
    public List<ChapterInfo> Chapters { get; set; } = [];

    /// <summary>
    /// 服务端自己认出的片头片尾，带两端，来自 Jellyfin 的媒体段或 Plex 的 marker。
    /// <para>
    /// Emby 的标记仍然写在 <see cref="Chapters"/> 里（<c>IntroStart</c>/<c>IntroEnd</c>/<c>CreditsStart</c>），
    /// 这一项对它为空；两者都为空时才轮到播放器按文件章节兜底，见 <c>SkipSectionPlanner</c>。
    /// 不参与 JSON：这是把别家协议折进这份模型的结果，服务器没有这个字段。
    /// </para>
    /// </summary>
    [JsonIgnore]
    public List<ServerSkipMarker> SkipMarkers { get; set; } = [];

    /// <summary>
    /// Cast and crew in the server's own billing order. Emby returns this with a single-item
    /// request and omits it from list responses, so it is empty on anything the browse queries
    /// produced — the detail page is the only place with enough of the item to show it.
    /// </summary>
    public List<EmbyPerson> People { get; set; } = [];

    [JsonIgnore]
    public string? PlexSectionId { get; set; }

    /// <summary>Native playlist media family; video lists must not open the shared music browser.</summary>
    [JsonIgnore]
    public string? PlexPlaylistType { get; set; }

    /// <summary>Plex playlist/container read-only flag when the server supplied it.</summary>
    [JsonIgnore]
    public bool? PlexReadOnly { get; set; }

    /// <summary>Plex smart container flag; smart playlists only support filter editing, never rename or reorder.</summary>
    [JsonIgnore]
    public bool? PlexSmart { get; set; }

    /// <summary>Plex metadata GUID kept for menu guards that depend on a real match.</summary>
    [JsonIgnore]
    public string? PlexGuid { get; set; }

    [JsonIgnore]
    public PlexBrowseRelation? PlexRelation { get; set; }

    /// <summary>Genres retain the tag id supplied by this library alongside their readable names.</summary>
    [JsonIgnore]
    public Dictionary<string, PlexBrowseRelation> PlexGenres { get; set; } = new(StringComparer.Ordinal);

    /// <summary>An unidentifiable credit is display content and cannot open a browse page.</summary>
    [JsonIgnore]
    public bool IsDisplayOnly { get; set; }

    /// <summary>
    /// 宣传语，服务器只在 <c>Fields=Taglines</c> 时才给。列表接口默认不带它 —— 媒体库设置里勾了
    /// 「宣传语」之后，<see cref="LibraryDisplayCatalog.RequestFields"/> 才会把它写进请求。
    /// </summary>
    public List<string> Taglines { get; set; } = [];

    [JsonIgnore]
    public bool IsPlayable => EmbyItemType.IsPlayable(Type);

    /// <summary>Whether 已观看 and 收藏 mean anything here; see <see cref="EmbyItemType.TracksUserState"/>.</summary>
    [JsonIgnore]
    public bool TracksUserState => EmbyItemType.TracksUserState(Type);

    [JsonIgnore]
    public string DisplayTypeName => EmbyItemType.ToChinese(Type);

    [JsonIgnore]
    public long ResumeTicks => UserData?.PlaybackPositionTicks ?? 0;

    [JsonIgnore]
    public bool IsWatched => UserData?.Played ?? false;

    [JsonIgnore]
    public bool HasResumePosition => ResumeTicks > 0 && ProgressFraction is > 0.001 and < 0.995;

    /// <summary>0..1 watched fraction, from the server's own percentage when it sends one.</summary>
    [JsonIgnore]
    public double ProgressFraction
    {
        get
        {
            if (UserData?.PlayedPercentage is { } percentage and > 0) return Math.Clamp(percentage / 100d, 0, 1);
            if (RunTimeTicks is null or <= 0 || ResumeTicks <= 0) return 0;
            return Math.Clamp(ResumeTicks / (double)RunTimeTicks.Value, 0, 1);
        }
    }

    /// <summary>"S01E02" when both numbers are known; download names and player titles keep this form.</summary>
    [JsonIgnore]
    public string EpisodeCode =>
        ParentIndexNumber is { } season && IndexNumber is { } episode ? $"S{season:00}E{episode:00}" : "";

    /// <summary>What a poster card shows under the title.</summary>
    [JsonIgnore]
    public string CardSubtitle
    {
        get
        {
            if (Type == EmbyItemType.Episode)
            {
                var code = EpisodeCode;
                return code.Length > 0 ? $"{code}  ·  {SeriesName}" : SeriesName ?? "";
            }

            if (Type == EmbyItemType.Series)
            {
                if (ProductionYear is not { } start || start <= 0) return "";
                return string.Equals(Status, "Continuing", StringComparison.OrdinalIgnoreCase)
                    ? $"{start} – 至今"
                    : ItemDetail.Years(this);
            }

            var parts = new List<string>(2);
            if (ProductionYear is { } year and > 0) parts.Add(year.ToString());
            if (DisplayTypeName.Length > 0 && Type != EmbyItemType.Movie) parts.Add(DisplayTypeName);
            return string.Join("  ·  ", parts);
        }
    }

    /// <summary>The episode/season aware title used in window titles and the now-playing bar.</summary>
    public string ToPlaybackTitle()
    {
        if (Type != EmbyItemType.Episode) return Name;
        var code = EpisodeCode;
        var prefix = string.IsNullOrWhiteSpace(SeriesName) ? "" : SeriesName + " ";
        return code.Length > 0 ? $"{prefix}{code} {Name}".Trim() : $"{prefix}{Name}".Trim();
    }

    /// <summary>
    /// 播放页左上角那一行主标题：单集＝「剧名 SxxExx 集名」（用现成的 <see cref="EpisodeCode"/>），其余留片名本身。
    /// <para>
    /// 2026-09-27 那版曾**不带剧名前缀**（当时的说法是「剧名让给第二行的文件信息」）；**2026-09-28 晚按用户令
    /// 「标题前面加上剧名」改回带前缀** —— 第二行如今是「文件大小 · 分辨率 · 视频编码 · 音频格式 · 组名」，剧名在那行里
    /// 本来就不出现，主标题于是把它接回来。写法直接复用 <see cref="ToPlaybackTitle"/>（同一条字符串），
    /// 两处不再各写一份、也不会再悄悄走偏；诊断 / 概览 / 下载命名用的仍是同一个方法。
    /// </para>
    /// <para>
    /// 两条管线共用它 —— 集成模式的标题条与独占模式的 <c>force-media-title</c>（<see cref="Playback.PlaybackPlanner"/>
    /// 与 <c>PlayerViewModel</c> 各喂一处）。
    /// </para>
    /// </summary>
    public string ToPlaybackHeadline() => ToPlaybackTitle();

    private string? _serverPrimaryImageTag;

    /// <summary>
    /// 封面缓存标记。普通条目放在 <see cref="ImageTags"/> 的 Primary 里，但文件夹条目服务器只发顶层
    /// <c>PrimaryImageTag</c>、把 ImageTags 留空（2026-11-01 在 4.10.1.0 上实测；混合内容库的
    /// 电视剧/电影文件夹因此一直没有封面）。setter 是给反序列化接这个顶层字段的，读的时候仍以词典为准。
    /// </summary>
    public string? PrimaryImageTag
    {
        get => ImageTags.TryGetValue("Primary", out var tag) ? tag : _serverPrimaryImageTag;
        set => _serverPrimaryImageTag = value;
    }

    public string? ThumbImageTag => ImageTags.TryGetValue("Thumb", out var tag) ? tag : null;

    public MediaSource? DefaultMediaSource => MediaSources.FirstOrDefault();
}
