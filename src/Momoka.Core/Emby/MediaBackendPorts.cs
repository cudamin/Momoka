using Momoka.Music;

namespace Momoka.Emby;

/// <summary>
/// 后端协议异常的统一基类与翻译入口。Emby 会话只按本基类翻译异常，不再直接引用各后端的异常类型。
/// </summary>
public abstract class MediaBackendException(string message) : Exception(message)
{
    public abstract EmbyApiException Translate();
}

/// <summary>匿名探测结果：是否识别成功、静默跳过或构成需要保留的权威失败。</summary>
public enum BackendProbeStatus
{
    Detected,
    Silent,
    AuthoritativeFailure
}

public sealed record BackendProbeResult(
    BackendProbeStatus Status,
    PublicSystemInfo? Info = null,
    EmbyApiException? Failure = null);

/// <summary>认证与匿名探测端口。</summary>
public interface IMediaBackendAuthentication
{
    Task<PublicSystemInfo> DetectAsync(string address, CancellationToken cancellationToken);
    Task<BackendProbeResult> ProbeAsync(string address, CancellationToken cancellationToken);
    Task<EmbyConnection> SignInAsync(Uri apiBase, string username, string password, DeviceIdentity device,
        string? serverVersion, string? serverId, CancellationToken cancellationToken);
}

/// <summary>浏览端口。</summary>
public interface IMediaBackendBrowse
{
    Task<EmbyUser> GetCurrentUserAsync(CancellationToken cancellationToken);
    Task<EmbySystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken);
    Task<List<EmbyItem>> GetViewsAsync(CancellationToken cancellationToken);
    Task<ItemsResult> GetItemsAsync(ItemQuery query, CancellationToken cancellationToken);
    Task<ItemsResult> QueryResumeAsync(int startIndex, int limit, CancellationToken cancellationToken);
    Task<List<EmbyItem>> GetLatestAsync(string? parentId, int limit, string? includeItemTypes, CancellationToken cancellationToken);
    Task<List<EmbyItem>> GetRandomAsync(int limit, IReadOnlyList<string> includeItemTypes, CancellationToken cancellationToken);
    Task<List<EmbyItem>> WithCarouselArtworkAsync(IReadOnlyList<EmbyItem> items, int slots, CancellationToken cancellationToken);
    Task<ItemsResult> QueryNextUpAsync(string? seriesId, int limit, CancellationToken cancellationToken);
    Task<List<EmbyItem>> GetSeasonsAsync(string seriesId, CancellationToken cancellationToken);
    Task<List<EmbyItem>> GetEpisodesAsync(string seriesId, string? seasonId, CancellationToken cancellationToken);
    Task<List<EmbyItem>> GetSimilarAsync(string itemId, int limit, CancellationToken cancellationToken);
    Task<MusicLyrics?> GetLyricsAsync(string itemId, CancellationToken cancellationToken);
}

/// <summary>详情、媒体图片与用户状态端口。</summary>
public interface IMediaBackendDetail
{
    Task<EmbyItem> GetItemAsync(string itemId, bool includePeople, CancellationToken cancellationToken);
    Task<byte[]> GetImageAsync(string itemId, string imageType, string? tag, int maxWidth, int? index, CancellationToken cancellationToken);
    Task<EmbyUserData?> SetWatchedAsync(string itemId, bool watched, CancellationToken cancellationToken);
    Task<EmbyUserData?> SetFavoriteAsync(string itemId, bool favorite, CancellationToken cancellationToken);
    Task<EmbyUserData?> GetUserDataAsync(string itemId, CancellationToken cancellationToken);
}

/// <summary>播放地址解析与播放进度上报端口。</summary>
public interface IMediaBackendPlayback
{
    Uri StreamUrl(EmbyItem item, MediaSource? source);
    Uri SubtitleUrl(EmbyItem item, MediaSource source, MediaStream subtitle);
    Task ReportStartAsync(PlaybackReport report, CancellationToken cancellationToken);
    Task ReportProgressAsync(PlaybackReport report, CancellationToken cancellationToken);
    Task ReportStoppedAsync(PlaybackReport report, CancellationToken cancellationToken);
}

/// <summary>仅视频来源实现。能力读取不创建会话，关闭独立于观看进度上报。</summary>
internal interface IMediaBackendTranscoding
{
    Task<IReadOnlyList<Media.VideoQuality>> GetVideoQualitiesAsync(string itemId, MediaSource source, CancellationToken cancellationToken);
    Task<Media.TranscodeStream> OpenTranscodeAsync(Media.TranscodeInput input, CancellationToken cancellationToken);
    Task CloseTranscodeAsync(Media.TranscodeStream stream, CancellationToken cancellationToken);
}

/// <summary>管理操作端口（账号凭据变更等）。</summary>
public interface IMediaBackendManagement
{
    Task<string?> ChangePasswordAsync(string newPassword, CancellationToken cancellationToken);
}

/// <summary>一个已认证连接上的对称后端会话（浏览、详情与用户状态、播放、管理）。</summary>
public interface IMediaBackendSession
{
    IMediaBackendBrowse Browse { get; }
    IMediaBackendDetail Detail { get; }
    IMediaBackendPlayback Playback { get; }
    IMediaBackendManagement Management { get; }
}

/// <summary>同一适配器承接四个端口，所有入口使用同一连接和缓存。</summary>
internal interface IMediaBackendAdapter : IMediaBackendSession, IMediaBackendBrowse, IMediaBackendDetail,
    IMediaBackendPlayback, IMediaBackendManagement
{
    IMediaBackendBrowse IMediaBackendSession.Browse => this;
    IMediaBackendDetail IMediaBackendSession.Detail => this;
    IMediaBackendPlayback IMediaBackendSession.Playback => this;
    IMediaBackendManagement IMediaBackendSession.Management => this;
}

/// <summary>
/// 后端提供者：由组合根（<c>Momoka.Services</c>）实现并注册。Emby/Jellyfin 走自己的协议实现，返回
/// <see langword="null"/>；飞牛影视、飞牛音乐与 Plex 由各自命名空间的适配器实现这些端口。
/// </summary>
public interface IMediaBackendProvider
{
    IMediaBackendAuthentication? Authentication(MediaServerKind kind, EmbyHttp http, DeviceIdentity device);
    IMediaBackendSession? Session(MediaServerKind kind, EmbyHttp http, EmbyConnection connection);
}

public static class MediaBackends
{
    private static readonly IMediaBackendProvider Unregistered = new UnregisteredProvider();
    private static IMediaBackendProvider _provider = Unregistered;

    public static IMediaBackendProvider Provider => Volatile.Read(ref _provider);

    public static void Register(IMediaBackendProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        Volatile.Write(ref _provider, provider);
    }

    /// <summary>只允许测试替换组合根；复原时传 <see langword="null"/>。</summary>
    internal static void Reset(IMediaBackendProvider? provider) => Volatile.Write(ref _provider, provider ?? Unregistered);

    private sealed class UnregisteredProvider : IMediaBackendProvider
    {
        private static InvalidOperationException Missing() => new("媒体后端适配器尚未注册");

        public IMediaBackendAuthentication? Authentication(MediaServerKind kind, EmbyHttp http, DeviceIdentity device) =>
            kind is MediaServerKind.FnNas or MediaServerKind.FnMusic or MediaServerKind.Plex ? throw Missing() : null;

        public IMediaBackendSession? Session(MediaServerKind kind, EmbyHttp http, EmbyConnection connection) =>
            kind is MediaServerKind.FnNas or MediaServerKind.FnMusic or MediaServerKind.Plex ? throw Missing() : null;
    }
}
