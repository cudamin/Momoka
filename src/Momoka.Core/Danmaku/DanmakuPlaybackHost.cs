using System.Text.Json;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;

namespace Momoka.Danmaku;

/// <summary>播放宿主在某一刻的只读快照；弹幕会话据此判断可用性、渲染管线与文件归属。</summary>
public readonly record struct DanmakuPlaybackSnapshot
{
    public bool IsPlaying { get; init; }
    public bool CanControl { get; init; }
    /// <summary>当前播放后端能渲染内置弹幕图层（内置 libmpv）。</summary>
    public bool CanRender { get; init; }
    /// <summary>独立视频窗（独占管线）；可见性与失败 OSD 走脚本消息。</summary>
    public bool HeadlessPlayback { get; init; }
    public bool PictureInHostWindow { get; init; }
    public bool PlayingWithSvp { get; init; }
    public double Position { get; init; }
    public double Duration { get; init; }
    public long Generation { get; init; }
    public long? ActiveFileGeneration { get; init; }
    /// <summary>播放身份修订号；切条目或页面接管时变化，供 IsCurrentPlayback 复核。</summary>
    public long Revision { get; init; }
}

public enum DanmakuNoticeLevel
{
    Info,
    Warning
}

public sealed record DanmakuNotice(DanmakuNoticeLevel Level, string Message, bool MatchFailed = false);

/// <summary>按当前文件归属核验的命令目标；面板状态与独占失败 OSD 使用。</summary>
public readonly record struct DanmakuFileTarget(long Generation, long? FileGeneration);

/// <summary>弹幕会话发给图层的强类型渲染选项；序列化由核心 mpv 线协议适配器负责。</summary>
public sealed record DanmakuRenderOptions(
    bool Show,
    double Opacity,
    double FontSize,
    double Speed,
    double Area,
    int Density,
    double Delay,
    bool WindowFormBig,
    int MonitorHeight,
    long WindowRevision,
    bool ScaleWithWindow,
    bool AvoidSubtitles,
    bool PreventOverlap,
    bool SpeedSyncPlayback,
    bool PreserveVideoSync,
    string FontFamily,
    bool Bold,
    int BorderStyle,
    int DensityMode)
{
    public static DanmakuRenderOptions From(DanmakuSettings settings, double delay,
        bool preserveVideoSync = false, bool windowFormBig = false, int monitorHeight = 0, long windowRevision = 0) =>
        new(settings.Show, settings.Opacity, settings.FontSize, settings.Speed, settings.Area, settings.Density,
            delay, windowFormBig, monitorHeight, windowRevision, settings.ScaleWithWindow, settings.AvoidSubtitles,
            settings.PreventOverlap, settings.SpeedSyncPlayback, preserveVideoSync, settings.FontFamily, settings.Bold,
            settings.BorderStyle, settings.DensityMode);
}

/// <summary>
/// 弹幕会话向播放宿主派发的强类型指令。核心弹幕命名空间只定义语义，不引用 mpv 或播放命名空间；
/// 由核心 mpv 线协议适配器翻译为既有脚本消息与命令参数。
/// </summary>
public abstract record DanmakuCommand
{
    public sealed record Ping : DanmakuCommand;

    public sealed record Clear(long Serial, long Transfer) : DanmakuCommand;

    public sealed record Begin(long Serial, long Transfer, DanmakuRenderOptions Options) : DanmakuCommand;

    public sealed record Chunk(long Serial, long Transfer, IReadOnlyList<DanmakuComment> Comments) : DanmakuCommand;

    public sealed record Commit(long Serial, long Transfer) : DanmakuCommand;

    public sealed record WindowForm(bool Big, int MonitorHeight, long Revision) : DanmakuCommand;

    public sealed record Visibility(bool Available) : DanmakuCommand;

    public sealed record Shown(bool Visible) : DanmakuCommand;

    public sealed record PanelState(long Generation, long? FileGeneration, DanmakuPanelState State) : DanmakuCommand;

    public sealed record InputState(bool Visible, bool CanSend, bool Busy, string Context, bool PreserveDraft)
        : DanmakuCommand;

    public sealed record InputResult(string Context, string RequestId, bool Success, string Message)
        : DanmakuCommand;

    public sealed record ShowText(string Message, int DurationMilliseconds, DanmakuFileTarget? Target = null)
        : DanmakuCommand;
}

/// <summary>原生面板提交的白名单动作与有界输入；归属校验由会话复查。</summary>
public sealed record DanmakuPanelRequest(string Context, string Action, string Key, JsonElement Value,
    int? Source, string Title, string Episode, string Season, string AirDate, string Tmdb,
    string ResultId, int? Index, string MatchMode);

public sealed record DanmakuPanelOption(int Id, string Title);

public sealed record DanmakuPanelPreferences(
    bool Show,
    bool ScaleWithWindow,
    bool AvoidSubtitles,
    bool PreventOverlap,
    bool SpeedSyncPlayback,
    bool Bold,
    bool Scroll,
    bool Top,
    bool Bottom,
    bool Color,
    bool Deduplicate,
    double Opacity,
    double FontSize,
    double Speed,
    double Area,
    int Density,
    int DensityMode,
    int BorderStyle,
    string FontFamily,
    string BlockedWords);

public sealed record DanmakuPanelDefaults(
    string Title,
    string Episode,
    string Season,
    string AirDate,
    string Tmdb,
    bool IsMovie);

public sealed record DanmakuPanelResult(string Title, string Hint);

/// <summary>原生面板状态快照：只含白名单外观偏好、搜索默认值、字体名与候选摘要。</summary>
public sealed record DanmakuPanelState(
    string Context,
    long Serial,
    bool Open,
    bool Available,
    string Status,
    DanmakuSourceMode SourceMode,
    IReadOnlyList<DanmakuPanelOption> SourceModes,
    IReadOnlyList<DanmakuPanelOption> Sources,
    DanmakuPanelPreferences Preferences,
    DanmakuPanelDefaults Defaults,
    IReadOnlyList<string> Fonts,
    IReadOnlyList<DanmakuPanelResult> Results,
    DanmakuSource ResultSource,
    string ResultId,
    bool Busy);

/// <summary>
/// 弹幕会话与桌面壳之间的唯一高层次接缝：播放快照与代次核验、媒体元数据查询、
/// 图层/原生面板/原生输入指令派发，以及界面通知与偏好广播。
/// </summary>
public interface IDanmakuPlaybackHost
{
    DanmakuPlaybackSnapshot Playback { get; }

    /// <summary>当前播放交互是否仍属于该快照（页面接管、换条目后返回 false）。</summary>
    bool IsCurrentPlayback(DanmakuPlaybackSnapshot snapshot);

    /// <summary>按所属来源回读条目元数据；没有可用来源或读取失败返回 null。</summary>
    Task<EmbyItem?> GetItemAsync(EmbyItem anchor, string itemId, string fields, CancellationToken cancellationToken);

    /// <summary>读取所属剧的全部季条目；没有可用来源或读取失败返回空。</summary>
    Task<IReadOnlyList<EmbyItem>> GetSeasonItemsAsync(EmbyItem anchor, string seriesId, CancellationToken cancellationToken);

    /// <summary>读取应用已扫描的字体目录；原生面板只取字体族名称。</summary>
    Task<FontCatalogue> GetFontsAsync(CancellationToken cancellationToken = default);

    Task<bool> DispatchAsync(DanmakuCommand command, CancellationToken cancellationToken = default);

    void Notify(DanmakuNotice notice);

    /// <summary>保存并广播弹幕偏好；偏好变更随后经 OnSettingsChanged 回到会话。</summary>
    void BroadcastPreferences();
}
