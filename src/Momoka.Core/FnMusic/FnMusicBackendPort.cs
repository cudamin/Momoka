using Momoka.Emby;
using Momoka.Music;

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
internal sealed class FnMusicBackendSession : IMediaBackendBrowse, IMediaBackendDetail, IMediaBackendPlayback,
    IMediaBackendManagement, IMediaBackendSession
{
    private const string Unsupported = "飞牛音乐不支持此影视操作";

    private readonly EmbyConnection _connection;
    private readonly FnMusicMediaAdapter _media;

    public FnMusicBackendSession(FnMusicClient client, EmbyConnection connection)
    {
        _connection = connection;
        _media = new(client, connection.FnMusicConnection());
    }

    public IMediaBackendBrowse Browse => this;
    public IMediaBackendDetail Detail => this;
    public IMediaBackendPlayback Playback => this;
    public IMediaBackendManagement Management => this;

    public Task<MusicLyrics?> GetLyricsAsync(string itemId, CancellationToken cancellationToken) =>
        _media.GetLyricsAsync(itemId, cancellationToken);

    public Task<string?> ChangePasswordAsync(string newPassword, CancellationToken cancellationToken) =>
        throw new NotSupportedException("该账号不是飞牛影视账号");

    public Task<EmbyUser> GetCurrentUserAsync(CancellationToken cancellationToken) => _media.GetCurrentUserAsync(cancellationToken);

    public Task<EmbySystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken) => Task.FromResult(new EmbySystemInfo
    {
        ServerName = _connection.ServerName,
        Version = _connection.ServerVersion,
        Id = _connection.ServerId,
        IsRestricted = true
    });

    public Task<List<EmbyItem>> GetViewsAsync(CancellationToken cancellationToken) => _media.GetViewsAsync(cancellationToken);

    public Task<ItemsResult> GetItemsAsync(ItemQuery query, CancellationToken cancellationToken) =>
        _media.GetItemsAsync(query, cancellationToken);

    public Task<ItemsResult> QueryResumeAsync(int startIndex, int limit, CancellationToken cancellationToken) =>
        Task.FromResult(new ItemsResult());

    public Task<List<EmbyItem>> GetLatestAsync(string? parentId, int limit, string? includeItemTypes, CancellationToken cancellationToken) =>
        Task.FromResult(new List<EmbyItem>());

    public Task<List<EmbyItem>> GetRandomAsync(int limit, IReadOnlyList<string> includeItemTypes, CancellationToken cancellationToken) =>
        Task.FromResult(new List<EmbyItem>());

    public Task<List<EmbyItem>> WithCarouselArtworkAsync(IReadOnlyList<EmbyItem> items, int slots, CancellationToken cancellationToken) =>
        Task.FromResult(items.ToList());

    public Task<ItemsResult> QueryNextUpAsync(string? seriesId, int limit, CancellationToken cancellationToken) =>
        Task.FromResult(new ItemsResult());

    public Task<List<EmbyItem>> GetSeasonsAsync(string seriesId, CancellationToken cancellationToken) =>
        throw new NotSupportedException(Unsupported);

    public Task<List<EmbyItem>> GetEpisodesAsync(string seriesId, string? seasonId, CancellationToken cancellationToken) =>
        throw new NotSupportedException(Unsupported);

    public Task<List<EmbyItem>> GetSimilarAsync(string itemId, int limit, CancellationToken cancellationToken) =>
        throw new NotSupportedException(Unsupported);

    public Task<EmbyItem> GetItemAsync(string itemId, bool includePeople, CancellationToken cancellationToken) =>
        _media.GetItemAsync(itemId, cancellationToken);

    public Task<byte[]> GetImageAsync(string itemId, string imageType, string? tag, int maxWidth, int? index,
        CancellationToken cancellationToken) => imageType == EmbyImageStore.Primary
        ? _media.GetImageAsync(tag, maxWidth, cancellationToken)
        : throw new NotSupportedException("飞牛音乐不支持此图像类型");

    public Task<EmbyUserData?> SetWatchedAsync(string itemId, bool watched, CancellationToken cancellationToken) =>
        throw new NotSupportedException(Unsupported);

    public Task<EmbyUserData?> SetFavoriteAsync(string itemId, bool favorite, CancellationToken cancellationToken) =>
        _media.SetFavoriteAsync(itemId, favorite, cancellationToken);

    public Task<EmbyUserData?> GetUserDataAsync(string itemId, CancellationToken cancellationToken) =>
        throw new NotSupportedException(Unsupported);

    public Uri StreamUrl(EmbyItem item, MediaSource? source) =>
        source?.DirectStreamUrl ?? throw new NotSupportedException("飞牛音乐不支持播放此曲目格式");

    public Uri SubtitleUrl(EmbyItem item, MediaSource source, MediaStream subtitle) =>
        throw new NotSupportedException("飞牛音乐不支持字幕操作");

    public Task ReportStartAsync(PlaybackReport report, CancellationToken cancellationToken) =>
        _media.ReportPlaybackStartAsync(report, cancellationToken);

    public Task ReportProgressAsync(PlaybackReport report, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task ReportStoppedAsync(PlaybackReport report, CancellationToken cancellationToken) => Task.CompletedTask;
}
