using Momoka.Emby;

namespace Momoka.FnMusic;

internal static class FnMusicTransport
{
    internal static FnMusicClient FnMusicClient(this EmbyHttp http) => http.BackendTransport((handler, injected) =>
    {
        var transport = injected ? new FnMusicHttp(handler, disposeHandler: false) : new FnMusicHttp();
        http.TrackBackendDisposable(transport);
        return new FnMusicClient(transport);
    });

    internal static FnMusicConnection FnMusicConnection(this EmbyConnection connection) =>
        new(connection.ApiBase, connection.AccessToken);
}

/// <summary>飞牛音乐的认证端口实现。</summary>
internal sealed class FnMusicBackendAuthentication(EmbyHttp http) : IMediaBackendAuthentication
{
    public Task<PublicSystemInfo> DetectAsync(string address, CancellationToken cancellationToken) =>
        FnMusicMediaAdapter.DetectAsync(http.FnMusicClient(), address, cancellationToken);

    public async Task<BackendProbeResult> ProbeAsync(string address, CancellationToken cancellationToken)
    {
        try { return new(BackendProbeStatus.Detected, await DetectAsync(address, cancellationToken).ConfigureAwait(false)); }
        catch (EmbyApiException error) { return new(BackendProbeStatus.AuthoritativeFailure, Failure: error); }
    }

    public Task<EmbyConnection> SignInAsync(Uri apiBase, string username, string password, DeviceIdentity device,
        string? serverVersion, string? serverId, CancellationToken cancellationToken) =>
        FnMusicMediaAdapter.SignInAsync(http.FnMusicClient(), apiBase, username, password, device, serverVersion, serverId,
            cancellationToken);
}

/// <summary>飞牛音乐的浏览、详情与用户状态、播放端口实现。</summary>
public sealed partial class FnMusicMediaAdapter : IMediaBackendAdapter
{
    private const string Unsupported = "飞牛音乐不支持此影视操作";

    private readonly string _serverName = "";
    private readonly string? _serverVersion;
    private readonly string? _serverId;

    internal FnMusicMediaAdapter(EmbyConnection server, FnMusicClient client) : this(client, server.FnMusicConnection())
    {
        _serverName = server.ServerName;
        _serverVersion = server.ServerVersion;
        _serverId = server.ServerId;
    }

    Task<string?> IMediaBackendManagement.ChangePasswordAsync(string newPassword, CancellationToken token) =>
        throw new NotSupportedException("该账号不是飞牛影视账号");

    Task<EmbySystemInfo> IMediaBackendBrowse.GetSystemInfoAsync(CancellationToken token) => Task.FromResult(new EmbySystemInfo
    {
        ServerName = _serverName,
        Version = _serverVersion,
        Id = _serverId,
        IsRestricted = true
    });

    Task<ItemsResult> IMediaBackendBrowse.QueryResumeAsync(int startIndex, int limit, CancellationToken token) =>
        Task.FromResult(new ItemsResult());

    Task<List<EmbyItem>> IMediaBackendBrowse.GetLatestAsync(string? parentId, int limit, string? includeItemTypes, CancellationToken token) =>
        Task.FromResult(new List<EmbyItem>());

    Task<List<EmbyItem>> IMediaBackendBrowse.GetRandomAsync(int limit, IReadOnlyList<string> includeItemTypes, CancellationToken token) =>
        Task.FromResult(new List<EmbyItem>());

    Task<List<EmbyItem>> IMediaBackendBrowse.WithCarouselArtworkAsync(IReadOnlyList<EmbyItem> items, int slots, CancellationToken token) =>
        Task.FromResult(items.ToList());

    Task<ItemsResult> IMediaBackendBrowse.QueryNextUpAsync(string? seriesId, int limit, CancellationToken token) =>
        Task.FromResult(new ItemsResult());

    Task<List<EmbyItem>> IMediaBackendBrowse.GetSeasonsAsync(string seriesId, CancellationToken token) =>
        throw new NotSupportedException(Unsupported);

    Task<List<EmbyItem>> IMediaBackendBrowse.GetEpisodesAsync(string seriesId, string? seasonId, CancellationToken token) =>
        throw new NotSupportedException(Unsupported);

    Task<List<EmbyItem>> IMediaBackendBrowse.GetSimilarAsync(string itemId, int limit, CancellationToken token) =>
        throw new NotSupportedException(Unsupported);

    Task<EmbyItem> IMediaBackendDetail.GetItemAsync(string itemId, bool includePeople, CancellationToken token) =>
        GetItemAsync(itemId, token);

    Task<byte[]> IMediaBackendDetail.GetImageAsync(string itemId, string imageType, string? tag, int maxWidth, int? index,
        CancellationToken token) => imageType == EmbyImageStore.Primary
        ? GetImageAsync(tag, maxWidth, token)
        : throw new NotSupportedException("飞牛音乐不支持此图像类型");

    Task<EmbyUserData?> IMediaBackendDetail.SetWatchedAsync(string itemId, bool watched, CancellationToken token) =>
        throw new NotSupportedException(Unsupported);

    Task<EmbyUserData?> IMediaBackendDetail.GetUserDataAsync(string itemId, CancellationToken token) =>
        throw new NotSupportedException(Unsupported);

    Uri IMediaBackendPlayback.StreamUrl(EmbyItem item, MediaSource? source) =>
        source?.DirectStreamUrl ?? throw new NotSupportedException("飞牛音乐不支持播放此曲目格式");

    Uri IMediaBackendPlayback.SubtitleUrl(EmbyItem item, MediaSource source, MediaStream subtitle) =>
        throw new NotSupportedException("飞牛音乐不支持字幕操作");

    Task IMediaBackendPlayback.ReportStartAsync(PlaybackReport report, CancellationToken token) =>
        ReportPlaybackStartAsync(report, token);

    Task IMediaBackendPlayback.ReportProgressAsync(PlaybackReport report, CancellationToken token) => Task.CompletedTask;

    Task IMediaBackendPlayback.ReportStoppedAsync(PlaybackReport report, CancellationToken token) => Task.CompletedTask;
}
