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
public sealed partial class PlexMediaAdapter : IMediaBackendAdapter, IMediaBackendTranscoding
{
    private readonly string _serverName = "";
    private readonly string? _serverVersion;

    internal PlexMediaAdapter(EmbyConnection server, PlexClient client) : this(client, server.PlexConnection())
    {
        _serverName = server.ServerName;
        _serverVersion = server.ServerVersion;
    }

    Task<MusicLyrics?> IMediaBackendBrowse.GetLyricsAsync(string itemId, CancellationToken token) =>
        Task.FromResult<MusicLyrics?>(null);

    Task<string?> IMediaBackendManagement.ChangePasswordAsync(string newPassword, CancellationToken token) =>
        throw new NotSupportedException("该账号不是飞牛影视账号");

    Task<EmbySystemInfo> IMediaBackendBrowse.GetSystemInfoAsync(CancellationToken token) =>
        GetSystemInfoAsync(_serverName, _serverVersion, token);

    Task<List<EmbyItem>> IMediaBackendBrowse.WithCarouselArtworkAsync(IReadOnlyList<EmbyItem> items, int slots, CancellationToken token) =>
        Task.FromResult(items.ToList());

    async Task<ItemsResult> IMediaBackendBrowse.QueryNextUpAsync(string? seriesId, int limit, CancellationToken token)
    {
        var items = await GetNextUpAsync(seriesId, limit, token).ConfigureAwait(false);
        return new ItemsResult { Items = items, TotalRecordCount = items.Count };
    }

    Task<EmbyItem> IMediaBackendDetail.GetItemAsync(string itemId, bool includePeople, CancellationToken token) =>
        GetItemAsync(itemId, token);

    Task<byte[]> IMediaBackendDetail.GetImageAsync(string itemId, string imageType, string? tag, int maxWidth, int? index,
        CancellationToken token) => GetImageAsync(tag, maxWidth, token);

    // Plex's server API has no per-item favourite flag at all — favourites there belong to the
    // account service, not to the library — so this is refused rather than faked as a label.
    Task<EmbyUserData?> IMediaBackendDetail.SetFavoriteAsync(string itemId, bool favorite, CancellationToken token) =>
        throw new NotSupportedException("Plex 不支持收藏条目");

    Uri IMediaBackendPlayback.StreamUrl(EmbyItem item, MediaSource? source) =>
        PlexPlaybackSelectionPaths.MediaUrl(connection.ApiBase, source);

    Uri IMediaBackendPlayback.SubtitleUrl(EmbyItem item, MediaSource source, MediaStream subtitle) =>
        PlexPlaybackSelectionPaths.SubtitleUrl(connection.ApiBase, subtitle);

    Task IMediaBackendPlayback.ReportStartAsync(PlaybackReport report, CancellationToken token) =>
        ReportPlaybackStartAsync(report, token);

    Task<IReadOnlyList<VideoQuality>> IMediaBackendTranscoding.GetVideoQualitiesAsync(string itemId, MediaSource source, CancellationToken token) =>
        GetVideoQualitiesAsync(source, token);

    Task<TranscodeStream> IMediaBackendTranscoding.OpenTranscodeAsync(TranscodeInput input, CancellationToken token) =>
        Task.FromResult(OpenTranscode(input, token));

    Task IMediaBackendTranscoding.CloseTranscodeAsync(TranscodeStream stream, CancellationToken token) =>
        CloseTranscodeAsync(stream, token);

    Task IMediaBackendPlayback.ReportProgressAsync(PlaybackReport report, CancellationToken token) =>
        ReportPlaybackProgressAsync(report, token);

    Task IMediaBackendPlayback.ReportStoppedAsync(PlaybackReport report, CancellationToken token) =>
        ReportPlaybackStoppedAsync(report, token);
}
