using Momoka.Emby;
using Momoka.Media;
using Momoka.Music;

namespace Momoka.Plex;

internal static class PlexTransport
{
    internal static PlexClient PlexClient(this EmbyHttp http) => http.BackendTransport((handler, injected) =>
    {
        var transport = injected ? new PlexHttp(handler, disposeHandler: false) : new PlexHttp();
        http.TrackBackendDisposable(transport);
        return new PlexClient(transport);
    });

    internal static PlexConnection PlexConnection(this EmbyConnection connection) =>
        new(connection.ApiBase, connection.AccessToken, connection.UserId, connection.UserName,
            connection.Device.DeviceId, connection.Device.Version);
}

/// <summary>Plex 的认证端口实现。</summary>
internal sealed class PlexBackendAuthentication(EmbyHttp http, DeviceIdentity device) : IMediaBackendAuthentication
{
    private PlexCall Call => PlexCall.For(null, device.DeviceId, device.Version);

    public async Task<PublicSystemInfo> DetectAsync(string address, CancellationToken cancellationToken)
    {
        try { return await PlexMediaAdapter.DetectAsync(http.PlexClient(), address, Call, cancellationToken).ConfigureAwait(false); }
        catch (PlexApiException error) { throw PlexMediaAdapter.Translate(error); }
    }

    public async Task<BackendProbeResult> ProbeAsync(string address, CancellationToken cancellationToken)
    {
        try
        {
            return new(BackendProbeStatus.Detected,
                await PlexMediaAdapter.DetectAsync(http.PlexClient(), address, Call, cancellationToken).ConfigureAwait(false));
        }
        catch (PlexApiException)
        {
            // No credential has been sent; an unspecified origin may also host the music application.
            return new(BackendProbeStatus.Silent);
        }
    }

    public Task<EmbyConnection> SignInAsync(Uri apiBase, string username, string password, DeviceIdentity device,
        string? serverVersion, string? serverId, CancellationToken cancellationToken) =>
        PlexMediaAdapter.SignInAsync(http.PlexClient(), apiBase, username, password, device, serverVersion, serverId,
            cancellationToken);
}

/// <summary>Plex 的浏览、详情与用户状态、播放端口实现。</summary>
internal sealed class PlexBackendSession : IMediaBackendBrowse, IMediaBackendDetail, IMediaBackendPlayback, IMediaBackendTranscoding,
    IMediaBackendManagement, IMediaBackendSession
{
    private readonly EmbyConnection _connection;
    private readonly PlexMediaAdapter _media;

    public PlexBackendSession(PlexClient client, EmbyConnection connection)
    {
        _connection = connection;
        _media = new(client, connection.PlexConnection());
    }

    // Plex 专属目录入口与通用列表必须共用同一连接的目录缓存和刷新代次。
    internal PlexMediaAdapter Media => _media;

    public IMediaBackendBrowse Browse => this;
    public IMediaBackendDetail Detail => this;
    public IMediaBackendPlayback Playback => this;
    public IMediaBackendManagement Management => this;

    public Task<MusicLyrics?> GetLyricsAsync(string itemId, CancellationToken cancellationToken) =>
        Task.FromResult<MusicLyrics?>(null);

    public Task<string?> ChangePasswordAsync(string newPassword, CancellationToken cancellationToken) =>
        throw new NotSupportedException("该账号不是飞牛影视账号");

    public Task<EmbyUser> GetCurrentUserAsync(CancellationToken cancellationToken) => _media.GetCurrentUserAsync(cancellationToken);

    public Task<EmbySystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken) =>
        _media.GetSystemInfoAsync(_connection.ServerName, _connection.ServerVersion, cancellationToken);

    public Task<List<EmbyItem>> GetViewsAsync(CancellationToken cancellationToken) => _media.GetViewsAsync(cancellationToken);

    public Task<ItemsResult> GetItemsAsync(ItemQuery query, CancellationToken cancellationToken) =>
        _media.GetItemsAsync(query, cancellationToken);

    public Task<ItemsResult> QueryResumeAsync(int startIndex, int limit, CancellationToken cancellationToken) =>
        _media.QueryResumeAsync(startIndex, limit, cancellationToken);

    public Task<List<EmbyItem>> GetLatestAsync(string? parentId, int limit, string? includeItemTypes, CancellationToken cancellationToken) =>
        _media.GetLatestAsync(parentId, limit, includeItemTypes, cancellationToken);

    public Task<List<EmbyItem>> GetRandomAsync(int limit, IReadOnlyList<string> includeItemTypes, CancellationToken cancellationToken) =>
        _media.GetRandomAsync(limit, includeItemTypes, cancellationToken);

    public Task<List<EmbyItem>> WithCarouselArtworkAsync(IReadOnlyList<EmbyItem> items, int slots, CancellationToken cancellationToken) =>
        Task.FromResult(items.ToList());

    public async Task<ItemsResult> QueryNextUpAsync(string? seriesId, int limit, CancellationToken cancellationToken)
    {
        var items = await _media.GetNextUpAsync(seriesId, limit, cancellationToken).ConfigureAwait(false);
        return new ItemsResult { Items = items, TotalRecordCount = items.Count };
    }

    public Task<List<EmbyItem>> GetSeasonsAsync(string seriesId, CancellationToken cancellationToken) =>
        _media.GetSeasonsAsync(seriesId, cancellationToken);

    public Task<List<EmbyItem>> GetEpisodesAsync(string seriesId, string? seasonId, CancellationToken cancellationToken) =>
        _media.GetEpisodesAsync(seriesId, seasonId, cancellationToken);

    public Task<List<EmbyItem>> GetSimilarAsync(string itemId, int limit, CancellationToken cancellationToken) =>
        _media.GetSimilarAsync(itemId, limit, cancellationToken);

    public Task<EmbyItem> GetItemAsync(string itemId, bool includePeople, CancellationToken cancellationToken) =>
        _media.GetItemAsync(itemId, cancellationToken);

    public Task<byte[]> GetImageAsync(string itemId, string imageType, string? tag, int maxWidth, int? index,
        CancellationToken cancellationToken) => _media.GetImageAsync(tag, maxWidth, cancellationToken);

    public Task<EmbyUserData?> SetWatchedAsync(string itemId, bool watched, CancellationToken cancellationToken) =>
        _media.SetWatchedAsync(itemId, watched, cancellationToken);

    // Plex's server API has no per-item favourite flag at all — favourites there belong to the
    // account service, not to the library — so this is refused rather than faked as a label.
    public Task<EmbyUserData?> SetFavoriteAsync(string itemId, bool favorite, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Plex 不支持收藏条目");

    public Task<EmbyUserData?> GetUserDataAsync(string itemId, CancellationToken cancellationToken) =>
        _media.GetUserDataAsync(itemId, cancellationToken);

    public Uri StreamUrl(EmbyItem item, MediaSource? source) =>
        PlexPlaybackSelectionPaths.MediaUrl(_connection.ApiBase, source);

    public Uri SubtitleUrl(EmbyItem item, MediaSource source, MediaStream subtitle) =>
        PlexPlaybackSelectionPaths.SubtitleUrl(_connection.ApiBase, subtitle);

    public Task ReportStartAsync(PlaybackReport report, CancellationToken cancellationToken) =>
        _media.ReportPlaybackStartAsync(report, cancellationToken);

    public Task<IReadOnlyList<VideoQuality>> GetVideoQualitiesAsync(string itemId, MediaSource source, CancellationToken token) =>
        _media.GetVideoQualitiesAsync(source, token);

    public Task<TranscodeStream> OpenTranscodeAsync(TranscodeInput input, CancellationToken token) =>
        Task.FromResult(_media.OpenTranscode(input, token));

    public Task CloseTranscodeAsync(TranscodeStream stream, CancellationToken token) =>
        _media.CloseTranscodeAsync(stream, token);

    public Task ReportProgressAsync(PlaybackReport report, CancellationToken cancellationToken) =>
        _media.ReportPlaybackProgressAsync(report, cancellationToken);

    public Task ReportStoppedAsync(PlaybackReport report, CancellationToken cancellationToken) =>
        _media.ReportPlaybackStoppedAsync(report, cancellationToken);
}
