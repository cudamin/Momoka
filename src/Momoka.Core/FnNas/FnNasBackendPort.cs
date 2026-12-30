using System.Net;
using Momoka.Emby;
using Momoka.Media;
using Momoka.Music;

namespace Momoka.FnNas;

internal static class FnNasTransport
{
    internal static FnNasClient FnNasClient(this EmbyHttp http) => http.BackendTransport((handler, injected) =>
    {
        // Emby 禁用 Cookie；飞牛访问码由自己的 Cookie 容器保存，不能共用生产 handler。
        var transport = injected ? new FnNasHttp(handler, disposeHandler: false) : new FnNasHttp();
        http.TrackBackendDisposable(transport);
        return new FnNasClient(transport);
    });

    internal static FnNasConnection FnNasConnection(this EmbyConnection connection) =>
        new(connection.ApiBase, connection.AccessToken);
}

/// <summary>飞牛影视的认证端口实现。</summary>
internal sealed class FnNasBackendAuthentication(EmbyHttp http) : IMediaBackendAuthentication
{
    public async Task<PublicSystemInfo> DetectAsync(string address, CancellationToken cancellationToken)
    {
        try { return await FnNasMediaAdapter.DetectAsync(http.FnNasClient(), address, cancellationToken).ConfigureAwait(false); }
        catch (FnNasApiException error) { throw FnNasMediaAdapter.Translate(error); }
    }

    public async Task<BackendProbeResult> ProbeAsync(string address, CancellationToken cancellationToken)
    {
        try
        {
            return new(BackendProbeStatus.Detected,
                await FnNasMediaAdapter.DetectAsync(http.FnNasClient(), address, cancellationToken).ConfigureAwait(false));
        }
        catch (FnNasApiException error)
        {
            // 路由不存在仍可继续探测 Plex；已返回的身份／签名／服务故障必须保留，不能被最后一个 404 覆盖。
            return error.StatusCode == HttpStatusCode.NotFound || error.Code is -6 or -13 or -60
                ? new(BackendProbeStatus.Silent)
                : new(BackendProbeStatus.AuthoritativeFailure, Failure: FnNasMediaAdapter.Translate(error));
        }
    }

    public Task<EmbyConnection> SignInAsync(Uri apiBase, string username, string password, DeviceIdentity device,
        string? serverVersion, string? serverId, CancellationToken cancellationToken) =>
        FnNasMediaAdapter.SignInAsync(http.FnNasClient(), apiBase, username, password, device, serverVersion, serverId,
            cancellationToken);
}

/// <summary>飞牛影视的浏览、详情与用户状态、播放端口实现。</summary>
internal sealed class FnNasBackendSession : IMediaBackendBrowse, IMediaBackendDetail, IMediaBackendPlayback, IMediaBackendTranscoding,
    IMediaBackendManagement, IMediaBackendSession
{
    private readonly FnNasClient _client;
    private readonly FnNasConnection _fnNasConnection;
    private readonly EmbyConnection _connection;
    private readonly FnNasMediaAdapter _media;

    public FnNasBackendSession(FnNasClient client, EmbyConnection connection)
    {
        _client = client;
        _connection = connection;
        _fnNasConnection = connection.FnNasConnection();
        _media = new(client, _fnNasConnection);
    }

    public IMediaBackendBrowse Browse => this;
    public IMediaBackendDetail Detail => this;
    public IMediaBackendPlayback Playback => this;
    public IMediaBackendManagement Management => this;

    public Task<MusicLyrics?> GetLyricsAsync(string itemId, CancellationToken cancellationToken) =>
        Task.FromResult<MusicLyrics?>(null);

    public Task<string?> ChangePasswordAsync(string newPassword, CancellationToken cancellationToken) =>
        _client.ChangePasswordAsync(_fnNasConnection, newPassword, cancellationToken);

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
        _media.WithCarouselArtworkAsync(items, slots, cancellationToken);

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
        _media.GetItemAsync(itemId, cancellationToken, includePeople);

    public Task<byte[]> GetImageAsync(string itemId, string imageType, string? tag, int maxWidth, int? index,
        CancellationToken cancellationToken) => _media.GetImageAsync(tag, maxWidth, cancellationToken);

    public Task<EmbyUserData?> SetWatchedAsync(string itemId, bool watched, CancellationToken cancellationToken) =>
        _media.SetWatchedAsync(itemId, watched, cancellationToken);

    public Task<EmbyUserData?> SetFavoriteAsync(string itemId, bool favorite, CancellationToken cancellationToken) =>
        _media.SetFavoriteAsync(itemId, favorite, cancellationToken);

    public Task<EmbyUserData?> GetUserDataAsync(string itemId, CancellationToken cancellationToken) =>
        _media.GetUserDataAsync(itemId, cancellationToken);

    public Uri StreamUrl(EmbyItem item, MediaSource? source) =>
        FnNasPlaybackSelectionPaths.MediaUrl(_connection, source);

    public Uri SubtitleUrl(EmbyItem item, MediaSource source, MediaStream subtitle) =>
        FnNasPlaybackSelectionPaths.SubtitleUrl(_connection.ApiBase, subtitle);

    public Task ReportStartAsync(PlaybackReport report, CancellationToken cancellationToken) =>
        _media.ReportPlaybackAsync(report, cancellationToken);

    public Task<IReadOnlyList<VideoQuality>> GetVideoQualitiesAsync(string itemId, MediaSource source, CancellationToken token) =>
        string.IsNullOrWhiteSpace(source.PrimaryVideoStream?.ProviderId) || source.Container?.Equals("strm", StringComparison.OrdinalIgnoreCase) == true
            ? Task.FromResult<IReadOnlyList<VideoQuality>>([]) : _client.GetVideoQualitiesAsync(_fnNasConnection, source.Id, token);

    public Task<TranscodeStream> OpenTranscodeAsync(TranscodeInput input, CancellationToken token) =>
        _client.OpenTranscodeAsync(_fnNasConnection, input, token);

    public Task CloseTranscodeAsync(TranscodeStream stream, CancellationToken token) =>
        _client.CloseTranscodeAsync(_fnNasConnection, stream, token);

    public Task ReportProgressAsync(PlaybackReport report, CancellationToken cancellationToken) =>
        _media.ReportPlaybackAsync(report, cancellationToken);

    public Task ReportStoppedAsync(PlaybackReport report, CancellationToken cancellationToken) =>
        _media.ReportPlaybackAsync(report, cancellationToken);
}
