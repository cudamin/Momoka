using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;

namespace Momoka.Playback;

/// <summary>
/// Assembles a <see cref="PlaybackRequest"/> from a ticket, the settings and the live
/// connection. Kept free of process and socket handling so the whole decision — URL, headers,
/// track ids, shader group, resume position — can be asserted in a unit test.
/// </summary>
/// <param name="shaderCacheDirectory">
/// Where mpv may cache compiled shaders; null omits the option, which is what a test wants.
/// </param>
/// <param name="screenshotDirectory">
/// Where 截图 land when 设置 → 播放行为的「截图保存目录」is empty; null omits the whole screenshot option block,
/// which is what a test wants. Without it the files would go beside the executable without the user being told —
/// which is why the screenshot rows were left out of the player menu for so long. A configured value is
/// resolved on top of this by <see cref="Infrastructure.AppPaths.ResolveScreenshotDirectory"/>; see
/// <see cref="ScreenshotDirectory"/>.
/// </param>
/// <param name="fontsDirectory">
/// Where the bundled 字幕字体 live, handed to mpv as <c>sub-fonts-dir</c>; null omits it, which is what
/// a test wants. This is the one piece of 「字体打包进程序里」 that reaches the player: without it a
/// family the machine has not installed is a name mpv cannot resolve.
/// </param>
public sealed class PlaybackPlanner(
    AppSettings settings,
    ShaderGroupResolver shaders,
    string? shaderCacheDirectory = null,
    string? screenshotDirectory = null,
    string? fontsDirectory = null)
{
    private const string Category = "playback";

    /// <summary>Default track choices for the picker, before the user overrides them.</summary>
    public AutoTracks SuggestTracks(MediaSource source) => TrackSelection.Resolve(settings.Playback, source);

    /// <summary>
    /// Where 截图 will land, or null when nobody said. <b>Set first, constructor second</b>: the value is
    /// <see cref="Infrastructure.AppPaths.ResolveScreenshotDirectory"/>'s — 设置 → 播放行为的「截图保存目录」
    /// when it holds one, the constructor's 装机落点 when it does not — asked afresh on every plan, so a
    /// directory changed in the settings page is what the next playback is told, with no rewiring.
    /// <para>
    /// Exposed for one reason: the self-check compares it against the same rule on the container-built
    /// planner. Forgetting to wire the constructor up in <c>ShellServices</c> compiles, plays, and shows
    /// nothing wrong — the screenshots just go and sit next to the executable, which is the exact defect that
    /// kept this feature out of the client for months.
    /// </para>
    /// </summary>
    public string? ScreenshotDirectory =>
        AppPaths.ResolveScreenshotDirectory(settings.Mpv.ScreenshotDirectory, screenshotDirectory);

    /// <param name="audioDevice">
    /// 服务层核对过的音频输出设备（<see cref="AudioDeviceCatalogue.UsableDevice"/>）：null＝不核对，按设置
    /// 原样发（外部 mpv 后端与旧调用）；非 null —— 含空串 —— 覆盖设置里的值。设备已不在线时传空串，
    /// 即跟随系统默认：设置页承诺的回退（2026-09-30），内核自己不做。
    /// </param>
    public PlaybackRequest Plan(PlaybackTicket ticket, EmbyConnection connection, string? audioDevice = null,
        HdrDisplay? display = null)
    {
        if (ticket.AudioOnly) return PlanAudio(ticket, connection, audioDevice);
        var item = ticket.Item;
        var source = ticket.Source;
        var mediaParts = connection.IsPlex ? Momoka.Plex.PlexPlaybackSelectionPaths.MediaParts(connection.ApiBase, source) : [];
        var map = MpvTrackMap.Build(source);

        var externalSubtitles = map.ExternalSubtitleIndexes
            .Select(index => source.MediaStreams.First(stream => stream.Index == index))
            .Select(stream => connection.IsFnNas
                ? Momoka.FnNas.FnNasPlaybackSelectionPaths.SubtitleUrl(connection.ApiBase, stream)
                : connection.IsPlex
                ? Momoka.Plex.PlexPlaybackSelectionPaths.SubtitleUrl(connection.ApiBase, stream)
                : EmbyUrl.Subtitle(connection.ApiBase, item.Id, source.Id, stream.Index, stream.Codec))
            .ToList();

        var resolver = ticket.ShaderSettings is { } shaderSettings ? new ShaderGroupResolver(shaderSettings) : shaders;
        var decision = resolver.Resolve(item, source, ticket.Parent, (ticket.OutputWidth, ticket.OutputHeight));
        var subtitleConfig = SubtitleMpvConfig.From(settings.Playback);
        var tracks = ResolveTracks(ticket, source, subtitleConfig);
        var externalSelection = tracks.SubtitlesDisabled ? -1 : map.ExternalSubtitleIndexes.IndexOf(tracks.SubtitleIndex ?? -1);
        var chainOptions = decision.Group?.ToMpvOptions(ShaderGroupCatalog.ShaderRoot) ?? [];

        // 国漫判定（用户令 2026-09-26「新增国漫播放进度自定义百分比标记已看」）：在计划层做掉、结论随票走，
        // 服务层只拿阈值 —— 它手上没有条目元数据。起播日志里说一声，回看「这部怎么按国漫算的」时有处可查。
        var donghua = DonghuaRule.Matches(item, ticket.Parent);
        if (donghua) Log.Info(Category, $"《{item.Name}》命中国漫（类型：动画，发行公司带腾讯/哔哩哔哩/优酷/爱奇艺），标记已看走单独阈值");

        // Hoisted out of the initializer below because what mpv is told to call the film and what the
        // screenshot template expands are one string now: force-media-title is what %{media-title}
        // resolves first (MpvBaseline.ScreenshotTemplate), so the OSD headline and the file name of a
        // shot are the same text by construction.
        // 2026-09-27 用户令「电视剧左上角标题要用 SxxExx 集名……集成模式和独占模式显示的要一致」：mpv 左上角
        // 那行就是 force-media-title，喂的是 headline（单集＝「剧名 SxxExx 集名」，电影＝片名）。**2026-09-28
        // 晚按用户令「标题前面加上剧名」把剧名接回主标题**（09-27 那版曾不带前缀）。组名仍不缀在标题上 ——
        // 它在第二行的文件信息里（PlaybackTitles.Subline，由 PlayerViewModel 经 momoka-subline 推给 uosc）；
        // 进度条中间那条画质读数尾部的组名（PlayingSourceLabel）照旧不动。
        // 集成模式左上角标题条走 item.ToPlaybackHeadline() 那条路、不经过这里，两处同源、两模式显示一致。
        var title = item.ToPlaybackHeadline();
        // 飞牛适配器已将服务端条目时长补进源；剩余的 item 时长可能只是另一默认版本的展示值。
        var runTimeTicks = source.RunTimeTicks ?? (connection.IsFnNas ? 0 : item.RunTimeTicks ?? 0);
        var profile = ticket.QualityChange?.Target is { } quality
            ? new SourceProfile(quality.Width, quality.Height, 8, source.PrimaryVideoStream?.FrameRate ?? 0, false)
            : DescribeSource(source);
        var hdr = CaptureHdr();
        var range = profile is null ? VideoRange.Pending : profile.Value.IsHdr ? VideoRange.Hdr : VideoRange.Sdr;

        var request = new PlaybackRequest
        {
            MediaUrl = connection.IsFnNas ? Momoka.FnNas.FnNasPlaybackSelectionPaths.MediaUrl(connection, source)
                : connection.IsPlex ? Momoka.Plex.PlexPlaybackSelectionPaths.MediaUrl(connection.ApiBase, source)
                : EmbyUrl.Stream(connection.ApiBase, item.Id, source.Id, source.Container),
            MediaParts = mediaParts,
            FnNasSelection = connection.IsFnNas
                ? Momoka.FnNas.FnNasPlaybackSelectionPaths.FromSource(source, runTimeTicks) : null,
            PlexSelection = connection.IsPlex
                ? Momoka.Plex.PlexPlaybackSelectionPaths.FromSource(item.Id, connection.ApiBase, source,
                    runTimeTicks) : null,
            Title = title,
            SvpEnabled = MpvSvp.IsEnabled(settings.Mpv),
            SvpVapourSynthPath = settings.Mpv.SvpVapourSynthPath ?? "",
            HttpHeaders = BuildHeaders(connection),
            FnNasSubtitleAuthorization = connection.IsFnNas ? new(connection.ApiBase) : null,
            StartSeconds = TimeFormat.ToSeconds(ticket.ExactStart ? Math.Max(0, ticket.StartTicks) : ResumeFrom(ticket.StartTicks)),
            AudioId = map.AudioId(tracks.AudioIndex),
            SubtitleId = externalSelection >= 0 ? null : map.SubtitleId(tracks.SubtitleIndex),
            SelectedExternalSubtitle = externalSelection >= 0 ? externalSubtitles[externalSelection] : null,
            SubtitleLoad = connection.IsFnNas && externalSelection >= 0 ? new(externalSubtitles[externalSelection]) : null,
            SubtitlesDisabled = tracks.SubtitlesDisabled,
            ExternalSubtitles = externalSubtitles,
            SubtitleLanguage = subtitleConfig.LanguageList,
            AudioLanguage = TrackLanguagePriority.FromTokens(settings.Playback.AudioLanguages),
            ShaderProfile = decision.Group?.Name,
            ShaderDecision = decision,
            ShaderReason = decision.Reason,
            ShaderOptionCount = chainOptions.Count,
            Hdr = hdr,
            PlayerOptions = BuildPlayerOptions(profile, decision, chainOptions, ticket.DisplayRefreshHz,
                NetworkBuffer.For(settings.Buffer, connection.ApiBase), audioDevice,
                hdr is null ? null : HdrOutput.Decide(hdr, range, display ?? new()), subtitleConfig),
            RunTimeTicks = runTimeTicks,
            ItemId = item.Id,
            IsDonghua = donghua,
            MediaSourceId = source.Id,
            AudioStreamIndex = tracks.AudioIndex,
            SubtitleStreamIndex = tracks.SubtitlesDisabled ? null : tracks.SubtitleIndex
        };

        WarnAboutUnavailableTracks(tracks, map);
        return request;
    }

    /// <summary>
    /// 本地文件：不经过 Emby／Plex 等服务器，直接把文件路径交给 mpv。画面、音频与字幕外观仍按设置页
    /// 的选项构造；没有服务器来源信息，所以不套用需要片源元数据的帧同步与裁切规则。
    /// </summary>
    public PlaybackRequest PlanLocal(LocalPlaybackTicket ticket, string? audioDevice = null)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        var hdr = CaptureHdr();
        var subtitleConfig = SubtitleMpvConfig.From(settings.Playback);
        var options = new List<KeyValuePair<string, string>>(48);
        options.AddRange(MpvBaseline.Build(
            MpvBaseline.ScreenshotOptions.From(settings.Mpv),
            shaderCacheDirectory, ScreenshotDirectory, fontsDirectory));
        options.AddRange(MpvOutputOptions.Build(
            settings.Video, settings.Audio, settings.Playback, null, false, ticket.DisplayRefreshHz, audioDevice,
            MpvSvp.IsEnabled(settings.Mpv), settings.Mpv.Backend == MpvBackendKind.BuiltInLibMpv || settings.Video.Renderer != "gpu",
            hdrOutput: hdr is null ? null : HdrOutput.Decide(hdr, VideoRange.Pending, new())));
        options.AddRange(subtitleConfig.Options);
        return new PlaybackRequest
        {
            Hdr = hdr,
            MediaUrl = new Uri(ticket.Path, UriKind.Absolute),
            Title = ticket.Title,
            PlayerOptions = options,
            SubtitleLanguage = subtitleConfig.LanguageList,
            // 本地文件没有轨道元数据：从不显示直接关闭；仅强制模式因 mpv 无法阻止匹配 slang 的普通字幕，
            // 与服务器缺元数据（R-057）一致保守关闭。
            SubtitlesDisabled = settings.Playback.SubtitleMode is SubtitleMode.Off or SubtitleMode.ForcedOnly,
            RunTimeTicks = ticket.Item.RunTimeTicks ?? 0,
            ItemId = ticket.Item.Id,
            MediaSourceId = "local"
        };
    }

    private HdrPreferences? CaptureHdr() => settings.Mpv.Backend == MpvBackendKind.BuiltInLibMpv
        && !(MpvCustomConfig.IsAvailable(settings.Mpv) && settings.Mpv.CustomConfigEnabled)
        ? HdrPreferences.Capture(settings.Video) : null;

    private PlaybackRequest PlanAudio(PlaybackTicket ticket, EmbyConnection connection, string? audioDevice)
    {
        var source = ticket.Source;
        var address = source.DirectStreamUrl;
        if (address is not null && (!address.IsAbsoluteUri || address.Scheme is not ("http" or "https")
            || address.UserInfo.Length != 0 || address.Fragment.Length != 0
            || address.Scheme != connection.ApiBase.Scheme || address.Host != connection.ApiBase.Host
            || address.Port != connection.ApiBase.Port || HasCredentialQuery(address)))
            throw new InvalidOperationException("音乐媒体地址必须是同源且不含凭据的 HTTP(S) 原始文件");
        if (connection.IsPlex) address = Momoka.Plex.PlexPlaybackSelectionPaths.MediaUrl(connection.ApiBase, source);
        address ??= EmbyUrl.Stream(connection.ApiBase, ticket.Item.Id, source.Id, source.Container, audioOnly: true);
        var duration = source.RunTimeTicks ?? ticket.Item.RunTimeTicks ?? 0;
        var map = MpvTrackMap.Build(source);
        return new PlaybackRequest
        {
            AudioOnly = true,
            MediaUrl = address,
            MediaParts = connection.IsPlex ? Momoka.Plex.PlexPlaybackSelectionPaths.MediaParts(connection.ApiBase, source) : [],
            PlexSelection = connection.IsPlex
                ? Momoka.Plex.PlexPlaybackSelectionPaths.FromSource(ticket.Item.Id, connection.ApiBase, source, duration) : null,
            Title = ticket.Item.Name,
            HttpHeaders = BuildHeaders(connection),
            StartSeconds = TimeFormat.ToSeconds(Math.Max(0, ticket.StartTicks)),
            AudioId = map.AudioId(ticket.AudioStreamIndex),
            AudioStreamIndex = ticket.AudioStreamIndex,
            SubtitlesDisabled = true,
            PlayerOptions = MpvOutputOptions.BuildAudio(
                settings.Audio, audioDevice, AudioSettings.MusicVolumeMaximum),
            RunTimeTicks = duration,
            ItemId = ticket.Item.Id,
            MediaSourceId = source.Id
        };
    }

    private static bool HasCredentialQuery(Uri address) => address.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(pair => Uri.UnescapeDataString(pair.Split('=', 2)[0]))
        .Any(key => key.Equals("api_key", StringComparison.OrdinalIgnoreCase)
            || key.Equals("token", StringComparison.OrdinalIgnoreCase)
            || key.Equals("access_token", StringComparison.OrdinalIgnoreCase)
            || key.Equals("X-Emby-Token", StringComparison.OrdinalIgnoreCase)
            || key.Equals("X-Plex-Token", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Everything mpv is configured with, in the order the last-value-wins rule needs: the client's
    /// own floor first, then the 画质预设 and the settings page, then the shader chain. The chain comes
    /// last because its scalers are the point of it — a chain tuned around <c>ewa_lanczossharp</c> would be
    /// doing something else entirely if 视频输出 could overwrite that afterwards.
    /// <para>
    /// <see cref="ShaderDecision.Animated"/> is handed on rather than recomputed: 去色带 = 「在动画中开启」
    /// has to agree with what the shader rules decided the item was, or one video could be 动画 for the
    /// shader chain and live action for the deband setting.
    /// </para>
    /// <para>
    /// <paramref name="buffer"/> 是按服务器地址选好的那一组网络缓冲（<see cref="NetworkBuffer.For(BufferSettings, Uri)"/>）。
    /// 在这里传进去而不是让 <see cref="MpvOutputOptions"/> 自己读设置：选哪一组取决于这次连的是哪台服务器，
    /// 只有计划层手上有地址。
    /// </para>
    /// </summary>
    private IReadOnlyList<KeyValuePair<string, string>> BuildPlayerOptions(
        SourceProfile? source,
        ShaderDecision decision,
        IReadOnlyList<KeyValuePair<string, string>> chainOptions,
        double displayRefreshHz,
        NetworkBuffer buffer,
        string? audioDevice,
        HdrOutput? hdrOutput,
        SubtitleMpvConfig subtitleConfig)
    {
        var options = new List<KeyValuePair<string, string>>(48);
        // 截图画质那组从设置解析（夹取与格式归一在 MpvBaseline.ScreenshotOptions.From）：起播这一路与
        // 设置页的实时推送（PlaybackService.ApplyScreenshotOptionsAsync）消费同一份选项表，两处同源。
        options.AddRange(MpvBaseline.Build(
            MpvBaseline.ScreenshotOptions.From(settings.Mpv),
            shaderCacheDirectory, ScreenshotDirectory, fontsDirectory));
        options.AddRange(MpvOutputOptions.Build(
            settings.Video, settings.Audio, settings.Playback, source, decision.Animated, displayRefreshHz, audioDevice,
            MpvSvp.IsEnabled(settings.Mpv), settings.Mpv.Backend == MpvBackendKind.BuiltInLibMpv || settings.Video.Renderer != "gpu",
            buffer, hdrOutput));
        options.AddRange(subtitleConfig.Options);
        options.AddRange(chainOptions);

        // 「设置里开着的东西这次没生效」 has to be visible somewhere other than the settings page, which is not open
        // while a film plays. Same shape as the shader-tier line below: the rule is Core's, the sentence comes back
        // with the decision (MpvOutputOptions.ResolveSync), and this only writes it down. Said only when the user
        // actually asked for something — an override that changes nothing is not news.
        var (_, _, standDown) = MpvOutputOptions.ResolveSync(settings.Video, source, displayRefreshHz);
        var asked = settings.Video.Interpolation
            || (settings.Video.VideoSync ?? "").StartsWith("display", StringComparison.OrdinalIgnoreCase);
        if (standDown is not null && asked) Log.Info(Category, $"帧同步：{standDown}");

        // 任务书 5.6: 视频渲染 / 图形接口 / 硬件解码 are part of the same scheme as the chains, and the way they
        // are part of it is that a chain says what it needs and this says whether the settings meet it. Logged
        // rather than enforced — those three are the user's to set, and a chain rewriting 视频渲染 behind their
        // back is 「界面在骗人」 from the other end.
        // 内置播放器的渲染后端永远归管线契约；图形接口只有集成管线归契约（LibMpvPipelinePolicy），
        // 独占管线 2026-10-11 起跟随设置页「图形接口」（默认 vulkan）。检查按真正会跑的值问——
        // 集成按钉死的值问（设置页对它不提供这一项），独占按设置存值问（那是用户改得到的地方，
        // 提醒说「换成 vulkan」是真能照做的）；hwdec 两条后端都从设置来，照旧。
        var builtIn = settings.Mpv.Backend == MpvBackendKind.BuiltInLibMpv;
        var integrated = builtIn && settings.Mpv.Pipeline == VideoPipelineKind.Integrated;
        if (decision.HasGroup)
        {
            foreach (var problem in MpvRenderCheck.Problems(
                builtIn ? LibMpvPipelinePolicy.ForcedRenderer : settings.Video.Renderer,
                integrated ? LibMpvPipelinePolicy.ForcedApi : settings.Video.GpuApi,
                settings.Video.HardwareDecoding, decision.Group, pipelineOwned: integrated))
            {
                Log.Warn(Category, $"着色器档位的运行条件：{problem}");
            }
        }

        return options;
    }

    /// <summary>
    /// What the client knows about the video, for the rules that depend on it. Null when the source
    /// carries no video stream at all — music, or a file Emby has not probed — where every one of
    /// those rules should stay out of the way.
    /// </summary>
    private static SourceProfile? DescribeSource(MediaSource source)
    {
        if (source.PrimaryVideoStream is not { } video) return null;

        return new SourceProfile(
            video.Width ?? 0,
            video.Height ?? 0,
            video.BitDepth ?? 0,
            video.FrameRate,
            video.IsHdr);
    }

    /// <summary>
    /// What the ticket asked for, with anything it left open filled in from the settings. Resolving
    /// the automatic choice here rather than leaving it to mpv's own <c>alang</c>/<c>slang</c> is what
    /// makes 「按优先级选字幕」 work at all: mpv cannot tell 简体 from 繁体 when both tracks are labelled
    /// <c>chi</c> and only their titles differ. It also means the index reported back to Emby is the
    /// track that is really playing.
    /// </summary>
    private (int? AudioIndex, int? SubtitleIndex, bool SubtitlesDisabled) ResolveTracks(
        PlaybackTicket ticket, MediaSource source, SubtitleMpvConfig subtitleConfig)
    {
        if (source.MediaParts.Count > 1 && !ticket.SubtitlesDisabled && ticket.SubtitleStreamIndex is { } requested
            && !source.SubtitleStreams.Any(stream => stream.Index == requested))
            throw new NotSupportedException("Plex 多段版本不支持该分段外挂字幕轨");
        var map = MpvTrackMap.Build(source);
        var explicitAudio = source.AudioStreams.FirstOrDefault(stream =>
            stream.Index == ticket.AudioStreamIndex && map.CanSelect(stream.Index));
        var audio = explicitAudio ?? TrackSelection.ChooseAudio(settings.Playback, source);

        if (ticket.SubtitlesDisabled) return (audio?.Index, null, true);
        if (ticket.SubtitleStreamIndex is { } chosen && map.SubtitleId(chosen) is not null)
            return (audio?.Index, chosen, false);

        var subtitle = TrackSelection.ChooseSubtitle(settings.Playback, source, audio);
        Describe(source, audio?.Index, subtitle, subtitleConfig);
        return (audio?.Index, subtitle.Stream?.Index, subtitle.Disabled);
    }

    private void Describe(MediaSource source, int? audioIndex, SubtitleChoice subtitle, SubtitleMpvConfig subtitleConfig)
    {
        var audio = audioIndex is { } index ? source.MediaStreams.FirstOrDefault(stream => stream.Index == index) : null;
        var subtitleLabel = subtitle.Disabled
            ? "关闭"
            : subtitle.Stream?.ToDisplayLabel() ?? $"mpv 兜底（{subtitleConfig.Summary}）";

        Log.Info(Category, $"自动选轨：音轨 {audio?.ToDisplayLabel() ?? "由 mpv 决定"}，字幕 {subtitleLabel}");
    }

    /// <summary>
    /// Backs the resume position up by 恢复播放自动快退 seconds so a file continues a moment before
    /// where it stopped. Applied here rather than in the caller so both the detail page's 继续播放 and
    /// the home row's play button go through it.
    /// </summary>
    private long ResumeFrom(long startTicks)
    {
        if (startTicks <= 0) return startTicks;
        var rewind = settings.Playback.ResumeRewindSeconds * TimeSpan.TicksPerSecond;
        return Math.Max(0, startTicks - rewind);
    }

    private static List<KeyValuePair<string, string>> BuildHeaders(EmbyConnection connection) =>
        MediaServerHeaders.Create(connection.Device, connection.AccessToken, connection.ServerKind);

    private static void WarnAboutUnavailableTracks((int? AudioIndex, int? SubtitleIndex, bool SubtitlesDisabled) tracks, MpvTrackMap map)
    {
        foreach (var index in new[] { tracks.AudioIndex, tracks.SubtitleIndex })
        {
            if (index is { } value && map.UnavailableIndexes.Contains(value))
                Log.Warn(Category, $"选择的外挂轨道（索引 {value}）无法交给 mpv，已交由 mpv 自行选择");
        }
    }
}
