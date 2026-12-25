using static Momoka.Emby.EmbySortPreset;

namespace Momoka.Emby;

/// <summary>
/// One on/off entry in the filter panel — the thing a tick in the panel actually writes.
/// <para>
/// Every <see cref="Key"/> and <see cref="Value"/> here is transcribed from the server's own OpenAPI
/// document (<c>/emby/openapi.json</c>, which 4.10 serves without a token) or from the web client's
/// filter template, not from Jellyfin's documentation. That matters more than it sounds: Emby ignores a
/// query parameter it does not recognise, so a filter with a misspelled or borrowed key does not fail —
/// it silently returns the unfiltered library, which looks like a bug in the panel.
/// </para>
/// </summary>
public sealed record EmbyFilterOption
{
    /// <summary>
    /// Stable identity, used in the selection set and written to settings.json. Deliberately not the
    /// <see cref="Value"/>: two options can share a key with opposite values (高清 and 标清 are both
    /// <c>IsHD</c>), and a stored selection has to survive a relabelling.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>The query parameter name.</summary>
    public required string Key { get; init; }

    /// <summary>The value to send for that parameter.</summary>
    public required string Value { get; init; }

    /// <summary>
    /// Options this one turns off when it is turned on. 已播放 and 未播放 are not a contradiction the
    /// server rejects — it answers with nothing at all, which reads as an empty library.
    /// </summary>
    public IReadOnlyList<string> Excludes { get; init; } = [];
}

/// <summary>
/// One choice inside a <see cref="EmbyFilterField"/>: 全部, 是, 否, 已播放, 连载中 — the rows a select in
/// the panel offers.
/// </summary>
public sealed record FilterChoice
{
    /// <summary>What the select shows.</summary>
    public required string Label { get; init; }

    /// <summary>
    /// The option this choice turns on; null for 全部, which turns the whole field off.
    /// </summary>
    public string? OptionId { get; init; }

    /// <summary>
    /// What the toolbar's chip says once this choice is on. 是/否 read fine inside a labelled select and
    /// terribly on a chip, so a yes/no field says 有预告片 / 无预告片 there.
    /// </summary>
    public string? ChipLabel { get; init; }

    /// <summary>Presets this choice is hidden for; see <see cref="EmbyFilterField.ChoicesFor"/>.</summary>
    public IReadOnlyList<string> NotFor { get; init; } = [];
}

/// <summary>
/// One option a server-side list offers — <c>/Genres</c>、<c>/Studios</c>、<c>/Tags</c> 等返回的
/// <see cref="Id"/> 与 <see cref="Name"/>。<see cref="Id"/> 进查询（<c>GenreIds=id,id</c>），
/// <see cref="Name"/> 只作显示与旧版兼容；列表接口没有 id 的（家长评分 / 年份 / 媒体值）两者相同。
/// </summary>
public sealed record FilterValue(string Id, string Name)
{
    public static FilterValue Named(string name) => new(name, name);
}

/// <summary>How a field is drawn.</summary>
public enum FilterKind
{
    /// <summary>A dropdown of mutually exclusive choices — 播放状态, 预告片, 已锁定.</summary>
    Select,

    /// <summary>A switch — 收藏, 重制, and the three 缺少元数据 rows (where on means missing).</summary>
    Switch,

    /// <summary>A dropdown of checkboxes whose values come from the server — 类型, 家长评分, 工作室, 年份.</summary>
    Values,

    /// <summary>
    /// A short list of independent checkboxes inside one row — Jellyfin Web's 播放状态, 视频类型, 功能 and
    /// 剧集 groups. Unlike <see cref="Select"/> several choices can be on at once, and unlike
    /// <see cref="Values"/> the choices and their query values are fixed in the catalogue.
    /// </summary>
    Checks
}

/// <summary>
/// One row of the filter panel, in the shape Emby's own filter dialog draws it: a label with a control
/// under it, grouped into 功能 / 元数据 / 缺少元数据.
/// <para>
/// The structure and the order are transcribed from <c>modules/filtermenu/filtermenu.template.html</c>
/// and the per-type visibility rules from <c>getVisibleFilters</c> in
/// <c>modules/tabbedview/listcontroller.js</c> (both 4.10.1.0). That is what makes the 电视剧-节目 page's
/// panel read 播放状态 · 收藏 · 重制 · 类型 · 家长评分 · 工作室 · 年份 · 状态 / 功能 ×4 / 元数据 ×2 /
/// 缺少元数据 ×3 with no 媒体信息 group at all: a Series row has no streams of its own, so Emby offers
/// it none of the codec, container or subtitle rows.
/// </para>
/// </summary>
public sealed record EmbyFilterField
{
    /// <summary>Stable identity, used by the panel to tell one row from another.</summary>
    public required string Id { get; init; }

    /// <summary>Chinese label, matching Emby's own zh-CN wording.</summary>
    public required string Label { get; init; }

    public required FilterKind Kind { get; init; }

    /// <summary>
    /// The heading this row sits under — 功能, 元数据, 缺少元数据 — or null for the rows above every
    /// heading (播放状态 through 状态).
    /// </summary>
    public string? Group { get; init; }

    /// <summary>The rows a <see cref="FilterKind.Select"/> offers.</summary>
    public IReadOnlyList<FilterChoice> Choices { get; init; } = [];

    /// <summary>The <see cref="EmbyFilterList.Key"/> a <see cref="FilterKind.Values"/> row reads.</summary>
    public string? ListKey { get; init; }

    /// <summary>Presets this row is hidden for.</summary>
    public IReadOnlyList<string> NotFor { get; init; } = [];

    /// <summary>When non-empty, the only presets this row is offered for.</summary>
    public IReadOnlyList<string> OnlyFor { get; init; } = [];

    /// <summary>Lowest server version that understands this row's key, or null for all of them.</summary>
    public string? MinServerVersion { get; init; }

    /// <summary>
    /// Whether to offer this row at all. Both unknowns fail open, for the same reasons as
    /// <see cref="EmbySortOption.AppliesTo"/>: an unrecognised preset is a mixed folder or a search
    /// result, and an unknown version means the probe has not answered yet.
    /// </summary>
    public bool AppliesTo(string? preset, Version? serverVersion)
    {
        if (MinServerVersion is { } minimum
            && serverVersion is not null
            && Version.TryParse(minimum, out var required)
            && serverVersion < required)
            return false;

        if (preset is null) return OnlyFor.Count == 0 || OnlyFor.Contains(EmbySortPreset.Mixed);

        if (OnlyFor.Count > 0 && !OnlyFor.Contains(preset)) return false;

        return !NotFor.Contains(preset);
    }

    /// <summary>
    /// The choices to draw for a preset. Only 播放状态 varies: 可继续播放 asks for a resume position,
    /// and a series, a box set, an album or a photo has none of its own. A null preset is Emby's
    /// multi-type page (<c>getDisplayPreset()</c> returns null), which <c>getVisibleFilters</c> handles
    /// through the <c>case ""</c> branch — the same rows as <see cref="EmbySortPreset.Mixed"/>.
    /// </summary>
    public IReadOnlyList<FilterChoice> ChoicesFor(string? preset)
    {
        var key = preset ?? EmbySortPreset.Mixed;
        return [.. Choices.Where(choice => !choice.NotFor.Contains(key))];
    }

    internal static EmbyFilterField Values(string id, string label, string listKey,
        IReadOnlyList<string>? notFor = null) => new()
        {
            Id = id,
            Label = label,
            Kind = FilterKind.Values,
            ListKey = listKey,
            NotFor = notFor ?? []
        };
}

/// <summary>
/// A filter section whose choices come from the server rather than from this file: which genres,
/// studios, parental ratings, tags and years the rows on screen actually have.
/// <para>
/// <see cref="Key"/> doubles as the endpoint name — <c>/Genres</c>, <c>/Studios</c>,
/// <c>/OfficialRatings</c>, <c>/Tags</c> and <c>/Years</c> each take the whole of <c>/Items</c>'s query
/// and answer with the distinct values inside it, so one method fetches all five and the panel stays a
/// loop.
/// </para>
/// </summary>
public sealed record EmbyFilterList
{
    public required string Label { get; init; }

    public required string Key { get; init; }
}

/// <summary>
/// The filter catalogue. <see cref="Fields"/> is the panel, in order; <see cref="All"/> is every
/// option those fields can turn on, and is what a stored selection is read back against.
/// <para>媒体清单按需读取；缺失剧集与直播频道映射不属于此浏览目录。</para>
/// </summary>
public static class EmbyFilterBy
{
    /// <summary>Section headings, in the order they appear.</summary>
    public static class Groups
    {
        public const string Media = "媒体信息";
        public const string Features = "功能";
        public const string Metadata = "元数据";
        public const string Missing = "缺少元数据";
    }

    /// <summary>The query parameter names this file uses, so a typo is a compile error once rather than a silent no-op.</summary>
    public static class Keys
    {
        public const string Filters = "Filters";
        public const string Genres = "Genres";
        /// <summary>类型下钻与类型筛选的 id 形态（网页端 <c>GenreIds=id,id</c>），逗号分隔。</summary>
        public const string GenreIds = "GenreIds";
        public const string Tags = "Tags";
        /// <summary>标签筛选的 id 形态（<c>TagIds=id,id</c>），逗号分隔。</summary>
        public const string TagIds = "TagIds";
        public const string Years = "Years";
        public const string Studios = "Studios";
        /// <summary>工作室筛选与下钻的 id 形态（<c>StudioIds=id,id</c>），逗号分隔。</summary>
        public const string StudioIds = "StudioIds";
        public const string OfficialRatings = "OfficialRatings";
        public const string VideoTypes = "VideoTypes";
        public const string SeriesStatus = "SeriesStatus";
        public const string HasSubtitles = "HasSubtitles";
        public const string HasTrailer = "HasTrailer";
        public const string HasSpecialFeature = "HasSpecialFeature";
        public const string HasThemeSong = "HasThemeSong";
        public const string HasThemeVideo = "HasThemeVideo";
        public const string HasOverview = "HasOverview";
        public const string HasImdbId = "HasImdbId";
        public const string HasTvdbId = "HasTvdbId";
        public const string HasTmdbId = "HasTmdbId";
        public const string IsLocked = "IsLocked";
        public const string IsDuplicate = "IsDuplicate";
        public const string IsHD = "IsHD";
        public const string Is3D = "Is3D";
        public const string Is4K = "Is4K";
        public const string ParentIndexNumber = "ParentIndexNumber";
        public const string IsMissing = "IsMissing";
        public const string IsUnaired = "IsUnaired";
        public const string IsVirtualUnaired = "IsVirtualUnaired";
        public const string Containers = "Containers";
        public const string VideoCodecs = "VideoCodecs";
        public const string ExtendedVideoTypes = "ExtendedVideoTypes";
        public const string AudioCodecs = "AudioCodecs";
        public const string AudioLayouts = "AudioLayouts";
        public const string AudioLanguages = "AudioLanguages";
        public const string SubtitleCodecs = "SubtitleCodecs";
        public const string SubtitleLanguages = "SubtitleLanguages";
    }

    /// <summary>
    /// How several values for one key are joined, or null when the key takes exactly one.
    /// <para>
    /// Emby is not consistent about this and the difference is not cosmetic: a pipe sent where a comma
    /// belongs is read as part of the value, so <c>Genres=动画,科幻</c> looks for one genre literally
    /// named 「动画,科幻」 and finds nothing. The split below is quoted from the parameter descriptions in
    /// the server's own OpenAPI document — 「pipe delimeted」 for the ones that name things, 「comma
    /// delimeted」 for the ones that name enum members.
    /// </para>
    /// </summary>
    public static string? Delimiter(string key) => key switch
    {
        Keys.Genres or Keys.Tags or Keys.OfficialRatings or Keys.Studios => "|",
        Keys.GenreIds or Keys.TagIds or Keys.StudioIds => ",",
        Keys.Filters or Keys.Years or Keys.VideoTypes or Keys.SeriesStatus => ",",
        _ when MediaListKeys.Contains(key) => ",",
        _ => null
    };

    // ---------------------------------------------------------------- 选项目录

    /// <summary>
    /// Every option a field can turn on. Kept as a flat list because this is what
    /// <see cref="ItemFilters.Toggles"/> stores ids from and what <see cref="ItemFilters.Contributions"/>
    /// turns back into query parameters.
    /// </summary>
    public static readonly IReadOnlyList<EmbyFilterOption> All =
    [
        new() { Id = "played", Key = Keys.Filters, Value = "IsPlayed", Excludes = ["unplayed"] },
        new() { Id = "unplayed", Key = Keys.Filters, Value = "IsUnplayed", Excludes = ["played"] },
        new() { Id = "resumable", Key = Keys.Filters, Value = "IsResumable" },
        new() { Id = "favorite", Key = Keys.Filters, Value = "IsFavorite" },
        new() { Id = "duplicate", Key = Keys.IsDuplicate, Value = "true" },
        new() { Id = "hd", Key = Keys.IsHD, Value = "true", Excludes = ["sd"] },
        new() { Id = "sd", Key = Keys.IsHD, Value = "false", Excludes = ["hd"] },
        new() { Id = "3d", Key = Keys.Is3D, Value = "true" },
        new() { Id = "is4k", Key = Keys.Is4K, Value = "true" },
        new() { Id = "bluray", Key = Keys.VideoTypes, Value = "Bluray" },
        new() { Id = "dvd", Key = Keys.VideoTypes, Value = "Dvd" },
        new() { Id = "specialEpisode", Key = Keys.ParentIndexNumber, Value = "0" },
        new() { Id = "missingEpisode", Key = Keys.IsMissing, Value = "true" },
        new() { Id = "futureEpisode", Key = Keys.IsUnaired, Value = "true" },
        new() { Id = "subtitles", Key = Keys.HasSubtitles, Value = "true", Excludes = ["noSubtitles"] },
        new() { Id = "noSubtitles", Key = Keys.HasSubtitles, Value = "false", Excludes = ["subtitles"] },
        new() { Id = "trailer", Key = Keys.HasTrailer, Value = "true", Excludes = ["noTrailer"] },
        new() { Id = "noTrailer", Key = Keys.HasTrailer, Value = "false", Excludes = ["trailer"] },
        new() { Id = "special", Key = Keys.HasSpecialFeature, Value = "true", Excludes = ["noSpecial"] },
        new() { Id = "noSpecial", Key = Keys.HasSpecialFeature, Value = "false", Excludes = ["special"] },
        new() { Id = "themeSong", Key = Keys.HasThemeSong, Value = "true", Excludes = ["noThemeSong"] },
        new() { Id = "noThemeSong", Key = Keys.HasThemeSong, Value = "false", Excludes = ["themeSong"] },
        new() { Id = "themeVideo", Key = Keys.HasThemeVideo, Value = "true", Excludes = ["noThemeVideo"] },
        new() { Id = "noThemeVideo", Key = Keys.HasThemeVideo, Value = "false", Excludes = ["themeVideo"] },
        new() { Id = "locked", Key = Keys.IsLocked, Value = "true", Excludes = ["unlocked"] },
        new() { Id = "unlocked", Key = Keys.IsLocked, Value = "false", Excludes = ["locked"] },
        new() { Id = "overview", Key = Keys.HasOverview, Value = "true", Excludes = ["noOverview"] },
        new() { Id = "noOverview", Key = Keys.HasOverview, Value = "false", Excludes = ["overview"] },
        // 缺少元数据: the web client inverts these (`data-invert="true"`), so a switch that is ON sends
        // false. 缺少 IMDb Id on means HasImdbId=false, and that is what these ids say.
        new() { Id = "missingImdbId", Key = Keys.HasImdbId, Value = "false" },
        new() { Id = "missingTvdbId", Key = Keys.HasTvdbId, Value = "false" },
        new() { Id = "missingTmdbId", Key = Keys.HasTmdbId, Value = "false" },
        new() { Id = "continuing", Key = Keys.SeriesStatus, Value = "Continuing" },
        new() { Id = "ended", Key = Keys.SeriesStatus, Value = "Ended" },
        new() { Id = "unreleased", Key = Keys.SeriesStatus, Value = "Unreleased" },
        new() { Id = "resolution4k", Key = "MinWidth", Value = "3800" },
        new() { Id = "resolution1080", Key = "MinWidth", Value = "1800" },
        new() { Id = "resolution720", Key = "MinWidth", Value = "1200" },
        new() { Id = "resolutionSd", Key = "MaxWidth", Value = "1199" }
    ];

    // Presets that have no media streams of their own. Emby offers them none of the codec, container or
    // subtitle rows, and 媒体信息 therefore disappears whole — which is exactly what the 电视剧-节目
    // page's panel looks like.
    private static readonly string[] NoStreams = [Series, Season, BoxSet, Album, Song, Photo];

    // getVisibleFilters 的媒体行 case 表：Movie / Episode / Trailer / MusicVideo / Video。
    private static readonly string[] StreamPresets = [Movie, Episode, Trailer, MusicVideo, Video];

    // getVisibleFilters 的功能行（HasTrailer / HasSpecialFeature / HasThemeSong / HasThemeVideo）case 表。
    private static readonly string[] FeaturePresets =
        [Movie, Series, Season, Episode, BoxSet, MusicVideo, Video];

    // getVisibleFilters 的元数据行（HasOverview / IsLocked）case 表。
    private static readonly string[] MetadataPresets =
        [Movie, Series, Season, Episode, BoxSet, Trailer, Song, Album, MusicVideo, Video, Photo];

    // getAvailableFields 里 Container / Resolution / Video3DFormat 含空类型 ""（null 预设）那一行。
    private static readonly string[] MediaFieldWithNull = [Movie, Episode, Trailer, MusicVideo, Video, Mixed];

    private static FilterChoice Choice(string id, string label, string? chip = null) =>
        new() { OptionId = id, Label = label, ChipLabel = chip ?? label };

    private static EmbyFilterField Select(string id, string label, params FilterChoice[] choices) => new()
    {
        Id = id,
        Label = label,
        Kind = FilterKind.Select,
        Choices = [new() { Label = "全部" }, .. choices]
    };

    private static EmbyFilterField Switch(string id, string label, string? optionId = null, string? chip = null) => new()
    {
        Id = id,
        Label = label,
        Kind = FilterKind.Switch,
        Choices = [Choice(optionId ?? id, label, chip)]
    };

    private static EmbyFilterField MediaValues(string id, string label, string key, IReadOnlyList<string>? onlyFor = null) =>
        EmbyFilterField.Values(id, label, key) with
        {
            Group = Groups.Media,
            OnlyFor = onlyFor ?? StreamPresets
        };

    private static EmbyFilterField Presence(string id, string negativeId, string label, string group,
        IReadOnlyList<string>? onlyFor = null, IReadOnlyList<string>? notFor = null) =>
        Select(id, label, Choice(id, "有", "有" + label), Choice(negativeId, "无", "无" + label)) with
        {
            Group = group,
            OnlyFor = onlyFor ?? [],
            NotFor = notFor ?? []
        };

    private static EmbyFilterField LegacyMedia(string id, string label, string key, bool includeMixed = false) =>
        EmbyFilterField.Values(id, label, key) with
        {
            Group = Groups.Media,
            OnlyFor = includeMixed ? [Movie, Episode, Mixed] : [Movie, Episode]
        };

    private static readonly string[] LegacyFeaturePresets =
        [Movie, Series, Season, Episode, BoxSet, MusicVideo, Video, Mixed];

    private static readonly string[] LegacyMetadataPresets =
        [Movie, Series, Season, Episode, BoxSet, Trailer, Song, Album, MusicVideo, Video, Photo, Mixed];

    private static EmbyFilterField LegacyMissing(string id, string label, bool includeBoxSet = false) =>
        Switch(id, label, id + "Id", "缺少 " + label) with
        {
            Group = Groups.Missing,
            OnlyFor = [Movie, Series, Season, Episode, MusicVideo, Video, Trailer,
                .. includeBoxSet ? new[] { BoxSet } : Array.Empty<string>(), Mixed]
        };

    private static EmbyFilterField Missing(string id, string label, bool includeBoxSet = false) =>
        Switch(id, label, id + "Id", "缺少 " + label) with
        {
            Group = Groups.Missing,
            OnlyFor = [Movie, Series, Season, Episode, MusicVideo, Video, Trailer,
                .. includeBoxSet ? new[] { BoxSet } : Array.Empty<string>()]
        };

    /// <summary>
    /// Jellyfin / Plex / 飞牛 沿用这一份（行为不变）。Emby 用下面按 4.10.3.0
    /// <c>getVisibleFilters</c> + <c>getAvailableFields</c> 字段表对齐后的 <see cref="Fields"/>。
    /// </summary>
    internal static readonly IReadOnlyList<EmbyFilterField> LegacyFields =
    [
        Select("playstate", "播放状态",
            Choice("played", "已播放"),
            Choice("unplayed", "未播放"),
            // 续播点属于文件，即使有看了一半的单集，整部剧本身也没有续播点。
            Choice("resumable", "可继续播放") with { NotFor = [Series, BoxSet, Album, Photo] }),
        Switch("favorite", "收藏"),
        Switch("duplicate", "重制") with
        {
            MinServerVersion = "4.9.0.42",
            OnlyFor = [Movie, Series, Episode, Video]
        },
        // 预告片那一页网页端没有这一行（见用户 2026-10-19 的截图）。
        EmbyFilterField.Values("genre", "类型", Keys.Genres, [Trailer]),
        EmbyFilterField.Values("officialRating", "家长评分", Keys.OfficialRatings, [Episode, Trailer]),
        EmbyFilterField.Values("studio", "工作室", Keys.Studios, [Trailer]),
        // Emby's field map for a Series row has no tags to offer. The web panels in the 2026-10-19
        // screenshots also have no 标签 row on 电影 / 混合内容 / 预告片.
        EmbyFilterField.Values("tag", "标签", Keys.Tags, [Movie, Series, Season, Episode, Mixed, Trailer]),
        EmbyFilterField.Values("year", "年份", Keys.Years, [Trailer]),
        Select("seriesStatus", "状态", Choice("continuing", "连载中"), Choice("ended", "已完结")) with { OnlyFor = [Series] },

        // ------------------------------------------------------------ 媒体信息
        LegacyMedia("container", "媒体容器", Keys.Containers, includeMixed: true),
        LegacyMedia("videoCodec", "视频编解码器", Keys.VideoCodecs),
        LegacyMedia("videoType", "视频类型", Keys.ExtendedVideoTypes),
        Select("resolution", "分辨率",
            Choice("resolution4k", "4K"),
            Choice("resolution1080", "1080p"),
            Choice("resolution720", "720p"),
            Choice("resolutionSd", "SD")) with
        {
            Group = Groups.Media,
            OnlyFor = [Movie, Episode, Trailer, Mixed]
        },
        Select("quality", "画质", Choice("hd", "高清"), Choice("sd", "标清")) with
        {
            Group = Groups.Media,
            // 网页端电影、预告片与混合内容这三张筛选截图里都没有「画质」这一行。
            NotFor = [.. NoStreams, Episode, Movie, Trailer, Mixed]
        },
        Switch("threeD", "3D", "3d") with { Group = Groups.Media, NotFor = NoStreams },
        LegacyMedia("audioCodec", "音频编解码器", Keys.AudioCodecs),
        LegacyMedia("audioLayout", "音频布局", Keys.AudioLayouts),
        LegacyMedia("audioLanguage", "音频语言", Keys.AudioLanguages),
        Presence("subtitles", "noSubtitles", "字幕", Groups.Media, notFor: NoStreams),
        LegacyMedia("subtitleCodec", "字幕编解码器", Keys.SubtitleCodecs),
        LegacyMedia("subtitleLanguage", "字幕语言", Keys.SubtitleLanguages),

        // ------------------------------------------------------------ 功能
        Presence("trailer", "noTrailer", "预告片", Groups.Features, LegacyFeaturePresets),
        Presence("special", "noSpecial", "附加篇", Groups.Features, LegacyFeaturePresets),
        Presence("themeSong", "noThemeSong", "主题曲", Groups.Features, LegacyFeaturePresets),
        Presence("themeVideo", "noThemeVideo", "主题视频", Groups.Features, LegacyFeaturePresets),

        // ------------------------------------------------------------ 元数据
        Select("locked", "已锁定", Choice("locked", "是", "已锁定"), Choice("unlocked", "否", "未锁定")) with
        {
            Group = Groups.Metadata,
            OnlyFor = LegacyMetadataPresets
        },
        Presence("overview", "noOverview", "概要", Groups.Metadata, LegacyMetadataPresets),

        // ------------------------------------------------------------ 缺少元数据
        LegacyMissing("missingImdb", "IMDb Id", includeBoxSet: true),
        LegacyMissing("missingTvdb", "Tvdb Id"),
        LegacyMissing("missingTmdb", "MovieDb Id")
    ];

    /// <summary>
    /// Emby 4.10.3.0 的筛选面板，逐行按 <c>libcontroller.js</c> 的 <c>getVisibleFilters</c> 与
    /// <c>baseitemcontroller.js</c> 的 <c>getAvailableFields</c> 字段表对齐：
    /// <list type="bullet">
    /// <item>媒体行（编解码器、布局、字幕、视频类型）的 case 表是 Movie / Episode / Trailer / MusicVideo / Video；</item>
    /// <item>3D / 分辨率 / 容器三行在字段表里含空类型（null 预设，即混合内容页）；</item>
    /// <item>功能行与元数据行不含 Trailer 与 null 预设；</item>
    /// <item>类型 / 家长评分 / 工作室 / 标签 / 年份 不再按 2026-10-19 截图隐藏（那只是当时服务器列表为空）；
    /// BoxSet 的字段表没有 Genres / Studios / Tags，这三行对合集页隐藏；</item>
    /// <item>「画质」行在 4.10.3.0 的 filtermenu 里不存在，删掉死行；</item>
    /// <item>状态（SeriesStatus）在 4.10.3.0 的 filtermenu 模板里仍是单选（无 multiple），保持单选。</item>
    /// </list>
    /// </summary>
    public static readonly IReadOnlyList<EmbyFilterField> Fields =
    [
        Select("playstate", "播放状态",
            Choice("played", "已播放"),
            Choice("unplayed", "未播放"),
            // 续播点只对 ""、Movie、Episode、Trailer、Video、MusicVideo 开放（getVisibleFilters 的 case 表）。
            Choice("resumable", "可继续播放") with { NotFor = [Series, BoxSet, Album, Photo, Mixed] }),
        Switch("favorite", "收藏"),
        Switch("duplicate", "重制") with
        {
            MinServerVersion = "4.9.0.42",
            OnlyFor = [Movie, Series, Episode, Video]
        },
        EmbyFilterField.Values("genre", "类型", Keys.Genres) with { NotFor = [BoxSet] },
        EmbyFilterField.Values("officialRating", "家长评分", Keys.OfficialRatings),
        EmbyFilterField.Values("studio", "工作室", Keys.Studios) with { NotFor = [BoxSet] },
        EmbyFilterField.Values("tag", "标签", Keys.Tags) with { NotFor = [BoxSet] },
        EmbyFilterField.Values("year", "年份", Keys.Years),
        Select("seriesStatus", "状态", Choice("continuing", "连载中"), Choice("ended", "已完结")) with { OnlyFor = [Series] },

        // ------------------------------------------------------------ 媒体信息
        MediaValues("container", "媒体容器", Keys.Containers, MediaFieldWithNull),
        MediaValues("videoCodec", "视频编解码器", Keys.VideoCodecs),
        MediaValues("videoType", "视频类型", Keys.ExtendedVideoTypes),
        Select("resolution", "分辨率",
            Choice("resolution4k", "4K"),
            Choice("resolution1080", "1080p"),
            Choice("resolution720", "720p"),
            Choice("resolutionSd", "SD")) with
        {
            Group = Groups.Media,
            OnlyFor = MediaFieldWithNull
        },
        Switch("threeD", "3D", "3d") with
        {
            Group = Groups.Media,
            OnlyFor = MediaFieldWithNull
        },
        MediaValues("audioCodec", "音频编解码器", Keys.AudioCodecs),
        MediaValues("audioLayout", "音频布局", Keys.AudioLayouts),
        MediaValues("audioLanguage", "音频语言", Keys.AudioLanguages),
        Presence("subtitles", "noSubtitles", "字幕", Groups.Media, StreamPresets),
        MediaValues("subtitleCodec", "字幕编解码器", Keys.SubtitleCodecs),
        MediaValues("subtitleLanguage", "字幕语言", Keys.SubtitleLanguages),

        // ------------------------------------------------------------ 功能
        Presence("trailer", "noTrailer", "预告片", Groups.Features, FeaturePresets),
        Presence("special", "noSpecial", "附加篇", Groups.Features, FeaturePresets),
        Presence("themeSong", "noThemeSong", "主题曲", Groups.Features, FeaturePresets),
        Presence("themeVideo", "noThemeVideo", "主题视频", Groups.Features, FeaturePresets),

        // ------------------------------------------------------------ 元数据
        Select("locked", "已锁定", Choice("locked", "是", "已锁定"), Choice("unlocked", "否", "未锁定")) with
        {
            Group = Groups.Metadata,
            OnlyFor = MetadataPresets
        },
        Presence("overview", "noOverview", "概要", Groups.Metadata, MetadataPresets),

        // ------------------------------------------------------------ 缺少元数据
        Missing("missingImdb", "IMDb Id", includeBoxSet: true),
        Missing("missingTvdb", "Tvdb Id"),
        Missing("missingTmdb", "MovieDb Id")
    ];

    /// <summary>按面板顺序读取服务器清单，提示文字和参数名与对应的筛选行共用一份定义。</summary>
    public static readonly IReadOnlyList<EmbyFilterList> Lists =
    [
        .. Fields.Where(field => field.Kind == FilterKind.Values)
            .Select(field => new EmbyFilterList { Label = field.Label, Key = field.ListKey! }),
        // Jellyfin list 页用 GenreIds 发类型筛选；Emby 面板没有这一行，空列表时它也不产生任何参数。
        new EmbyFilterList { Label = "类型", Key = Keys.GenreIds }
    ];

    public static IReadOnlyList<string> MediaListKeys { get; } =
        [.. Fields.Where(field => field.Group == Groups.Media && field.Kind == FilterKind.Values)
            .Select(field => field.ListKey!)];

    /// <summary>The rows a grid should offer, in panel order.</summary>
    public static IReadOnlyList<EmbyFilterField> For(string? preset, Version? serverVersion = null,
        MediaServerKind serverKind = MediaServerKind.Emby)
    {
        var catalogue = serverKind == MediaServerKind.Emby ? Fields : LegacyFields;
        return [.. catalogue.Where(field => field.AppliesTo(preset, serverVersion)
            && (serverKind == MediaServerKind.Emby || field.ListKey is null || !MediaListKeys.Contains(field.ListKey))
            && (serverKind == MediaServerKind.Emby || field.Id != "resolution"))];
    }

    /// <summary>The catalogue entry for a stored id, or null if it is no longer offered.</summary>
    public static EmbyFilterOption? Find(string? id) =>
        id is null ? null : All.FirstOrDefault(option => option.Id == id);

    /// <summary>The field that owns a stored id, or null when the id is unknown to this build.</summary>
    public static EmbyFilterField? FieldOf(string? id) => id is null
        ? null
        : Fields.FirstOrDefault(field => field.Choices.Any(choice => choice.OptionId == id));

    /// <summary>
    /// The chip text for a stored id — 未播放, 有预告片, 缺少 IMDb Id — falling back to the id itself.
    /// </summary>
    public static string LabelOf(string? id) => LabelOf(id, Fields);

    /// <inheritdoc cref="LabelOf(string)"/>
    /// <param name="fields">The panel the id was ticked in; Jellyfin rows are not in <see cref="Fields"/>.</param>
    public static string LabelOf(string? id, IReadOnlyList<EmbyFilterField> fields)
    {
        if (id is null) return "";

        foreach (var field in fields)
            foreach (var choice in field.Choices)
                if (choice.OptionId == id)
                    return choice.ChipLabel ?? choice.Label;

        return id;
    }

    /// <summary>
    /// 当前生效的每一条筛选，一条一格 —— 工具栏底下那一行可以逐个点掉的筛选条。
    /// <para>
    /// 顺序和面板一致：先按字段表的顺序走一遍开关、下拉与复选框组，再走按值多选的表。
    /// 存的顺序是点的顺序，一行会跟着上次怎么点而重排，所以这里不读它。认不出来的开关 id 不出格，
    /// 和那个数字一致：那个数也不数它们，一格点不掉又说不出名字的筛选条比不出更糟。
    /// </para>
    /// </summary>
    public static IReadOnlyList<FilterChip> Chips(ItemFilters filters) => Chips(filters, Fields);

    /// <inheritdoc cref="Chips(ItemFilters)"/>
    /// <param name="fields">The panel in force. Jellyfin's rows and options differ from Emby's.</param>
    public static IReadOnlyList<FilterChip> Chips(ItemFilters filters, IReadOnlyList<EmbyFilterField> fields)
    {
        ArgumentNullException.ThrowIfNull(filters);
        ArgumentNullException.ThrowIfNull(fields);

        var chips = new List<FilterChip>(filters.Count);

        foreach (var field in fields)
        {
            foreach (var choice in field.Choices)
            {
                if (choice.OptionId is { } id && filters.Has(id))
                    chips.Add(new FilterChip { Label = choice.ChipLabel ?? choice.Label, Key = "", Value = id });
            }

            if (field.Kind != FilterKind.Values || field.ListKey is not { } listKey) continue;

            foreach (var value in filters.Values(listKey))
            {
                var shown = listKey == Keys.GenreIds ? filters.DisplayValue(listKey, value) : value;
                chips.Add(new FilterChip { Label = $"{field.Label}：{shown}", Key = listKey, Value = value });
            }
        }

        return chips;
    }
}

/// <summary>
/// 一格筛选条：屏上那句话，加上「点掉它」要动的那一处。见 <see cref="EmbyFilterBy.Chips"/>。
/// </summary>
public sealed record FilterChip
{
    /// <summary>屏上那句话：开关是它自己的标签（「未播放」），列表是「类型：动画」。</summary>
    public required string Label { get; init; }

    /// <summary>
    /// 空的时候这一格是个开关，<see cref="Value"/> 是它的 <see cref="EmbyFilterOption.Id"/>；否则是
    /// <see cref="EmbyFilterBy.Lists"/> 里那个 key，<see cref="Value"/> 是那张列表里的一个值。
    /// </summary>
    public required string Key { get; init; }

    /// <inheritdoc cref="Key"/>
    public required string Value { get; init; }

    /// <summary>把这一格从选择里去掉。改的是传进来那一份，和面板上打勾去勾走的是同一条路。</summary>
    public void Remove(ItemFilters filters)
    {
        ArgumentNullException.ThrowIfNull(filters);

        if (Key.Length == 0) filters.Toggles.Remove(Value);
        else filters.RemoveValue(Key, Value);
    }
}
