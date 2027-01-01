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
public sealed partial class FnNasMediaAdapter : IMediaBackendAdapter, IMediaBackendTranscoding
{
    private readonly string _serverName = "";
    private readonly string? _serverVersion;

    internal FnNasMediaAdapter(EmbyConnection server, FnNasClient client) : this(client, server.FnNasConnection())
    {
        _serverName = server.ServerName;
        _serverVersion = server.ServerVersion;
    }

    Task<MusicLyrics?> IMediaBackendBrowse.GetLyricsAsync(string itemId, CancellationToken token) =>
        Task.FromResult<MusicLyrics?>(null);

    Task<string?> IMediaBackendManagement.ChangePasswordAsync(string newPassword, CancellationToken token) =>
        client.ChangePasswordAsync(connection, newPassword, token);

    Task<EmbySystemInfo> IMediaBackendBrowse.GetSystemInfoAsync(CancellationToken token) =>
        GetSystemInfoAsync(_serverName, _serverVersion, token);

    async Task<ItemsResult> IMediaBackendBrowse.QueryNextUpAsync(string? seriesId, int limit, CancellationToken token)
    {
        var items = await GetNextUpAsync(seriesId, limit, token).ConfigureAwait(false);
        return new ItemsResult { Items = items, TotalRecordCount = items.Count };
    }

    Task<EmbyItem> IMediaBackendDetail.GetItemAsync(string itemId, bool includePeople, CancellationToken token) =>
        GetItemAsync(itemId, token, includePeople);

    Task<byte[]> IMediaBackendDetail.GetImageAsync(string itemId, string imageType, string? tag, int maxWidth, int? index,
        CancellationToken token) => GetImageAsync(tag, maxWidth, token);

    Uri IMediaBackendPlayback.StreamUrl(EmbyItem item, MediaSource? source) =>
        FnNasPlaybackSelectionPaths.MediaUrl(connection.ApiBase, source);

    Uri IMediaBackendPlayback.SubtitleUrl(EmbyItem item, MediaSource source, MediaStream subtitle) =>
        FnNasPlaybackSelectionPaths.SubtitleUrl(connection.ApiBase, subtitle);

    Task IMediaBackendPlayback.ReportStartAsync(PlaybackReport report, CancellationToken token) =>
        ReportPlaybackAsync(report, token);

    Task<IReadOnlyList<VideoQuality>> IMediaBackendTranscoding.GetVideoQualitiesAsync(string itemId, MediaSource source, CancellationToken token) =>
        string.IsNullOrWhiteSpace(source.PrimaryVideoStream?.ProviderId) || source.Container?.Equals("strm", StringComparison.OrdinalIgnoreCase) == true
            ? Task.FromResult<IReadOnlyList<VideoQuality>>([]) : client.GetVideoQualitiesAsync(connection, source.Id, token);

    Task<TranscodeStream> IMediaBackendTranscoding.OpenTranscodeAsync(TranscodeInput input, CancellationToken token) =>
        client.OpenTranscodeAsync(connection, input, token);

    Task IMediaBackendTranscoding.CloseTranscodeAsync(TranscodeStream stream, CancellationToken token) =>
        client.CloseTranscodeAsync(connection, stream, token);

    Task IMediaBackendPlayback.ReportProgressAsync(PlaybackReport report, CancellationToken token) =>
        ReportPlaybackAsync(report, token);

    Task IMediaBackendPlayback.ReportStoppedAsync(PlaybackReport report, CancellationToken token) =>
        ReportPlaybackAsync(report, token);
}
