using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Media;

namespace Momoka.Playback;

internal sealed record VideoQualityMenu(long Generation, long Revision, IReadOnlyList<VideoQuality> Options, VideoQuality? Current);
internal sealed record VideoQualityChange(VideoQualityMenu Menu, VideoQuality? Target);

public sealed partial class PlaybackService
{
    /// <summary>与当前播放和账号权限快照绑定，获取档位不切流、不上报。</summary>
    internal async Task<VideoQualityMenu?> GetVideoQualityMenuAsync(CancellationToken token)
    {
        var attempt = _active;
        if (attempt is not { Scope: { IsAvailable: true } scope, Ending: false, Request.AudioOnly: false }
            || !CanControl || NowPlaying is not { } item || PlayingSource is not { } source) return null;
        var revision = scope.PermissionRevision;
        var query = Interlocked.Increment(ref attempt.QualityQuery);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, scope.Lifetime);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        // 同一版本转码成功后沿用已经确认的档位，避免额外查询失败导致无法切回原画。
        var options = attempt.Request.Transcode is { } media && media.Menu.Revision == revision
            ? media.Menu.Options
            : await scope.ExecuteAsync((client, ct) => client.GetVideoQualitiesAsync(item, source, ct), deadline.Token)
                .ConfigureAwait(false);
        deadline.Token.ThrowIfCancellationRequested();
        lock (_requestGate)
        {
            if (!IsCurrent(attempt) || revision != scope.PermissionRevision || query != attempt.QualityQuery) return null;
            return attempt.QualityMenu = options.Count == 0 ? null
                : new(attempt.Generation, revision, options, attempt.Request.Transcode?.Stream.Quality);
        }
    }

    internal bool IsCurrentMenu(VideoQualityMenu menu) =>
        _active is { Ending: false, Scope: { IsAvailable: true } scope } active && ReferenceEquals(active.QualityMenu, menu)
        && scope.PermissionRevision == menu.Revision && menu.Generation == Generation && CanControl;

    internal PlaybackChoice? ChooseVideoQuality(VideoQualityMenu menu, VideoQuality? quality)
    {
        if (_active is not { } attempt || PlayingSource is not { } source || !IsCurrentMenu(menu)
            || menu.Current == quality || quality is not null && !menu.Options.Contains(quality)) return null;
        var (audio, subtitle) = attempt.TrackState.Selection;
        var position = Status.HasPosition ? Status.Position : (double?)null;
        return new(source, audio is >= 0 ? audio : attempt.Request.AudioStreamIndex,
            subtitle is >= 0 ? subtitle : null, subtitle == -1 || subtitle is null && attempt.Request.SubtitlesDisabled,
            MediaVersionSwitch.StartTicks(position, TimeFormat.ToTicks(attempt.Request.StartSeconds)))
        { ExactStart = true, QualityChange = new(menu, quality) };
    }

    private void CheckQualityChange(EmbySessionScope scope, PlaybackTicket ticket)
    {
        if (ticket.QualityChange is not { } change) return;
        if (ticket.AudioOnly || !IsCurrentMenu(change.Menu) || !ReferenceEquals(scope.UserStateOwner, _active?.Scope?.UserStateOwner)
            || !ReferenceEquals(PlayingSource, ticket.Source) || !ReferenceEquals(NowPlaying, ticket.Item)
            || change.Target == change.Menu.Current || change.Target is { } target && !change.Menu.Options.Contains(target))
            throw new OperationCanceledException("原播放已结束或转码选项已变更");
    }

    private static PlaybackRequest ApplyTranscode(PlaybackRequest request, TranscodeMedia media)
    {
        var stream = media.Stream;
        return request with
        {
            Transcode = media,
            MediaUrl = stream.Url,
            // 转码后通常只有一条音轨，ff-index 与原容器无关。字幕由服务端合成或沿用原外挂。
            AudioId = null,
            SubtitleId = null,
            SubtitlesDisabled = request.SelectedExternalSubtitle is null && !media.EmbeddedSubtitle,
            FnNasSelection = request.FnNasSelection is { } fn ? fn with
            {
                PlayLink = stream.PlayLink,
                Resolution = stream.Quality.ServerResolution!,
                Bitrate = stream.Quality.Bitrate
            } : null
        };
    }
}

/// <summary>每次转码的独立会话。清单预读、后端启动、换片、关闭任一出口都收回已创建的会话。</summary>
internal sealed class TranscodeMedia : IAsyncDisposable
{
    private readonly EmbySessionScope _scope;
    private readonly string _token;
    internal TranscodeStream Stream { get; }
    internal VideoQualityMenu Menu { get; }
    private readonly Dictionary<Uri, TranscodePlaylist> _playlists = [];
    internal IReadOnlyDictionary<Uri, TranscodePlaylist> Playlists => _playlists;
    internal bool EmbeddedSubtitle { get; }

    private TranscodeMedia(EmbySessionScope scope, TranscodeStream stream, VideoQualityMenu menu, string token, bool embeddedSubtitle)
    {
        _scope = scope;
        _token = token;
        Stream = stream;
        Menu = menu;
        EmbeddedSubtitle = embeddedSubtitle;
    }

    internal TranscodePlaylist Parse(Uri url, byte[] bytes, int depth) => TranscodePlaylist.Parse(Stream, url, bytes, _token, depth);

    internal static async Task<TranscodeMedia?> PrepareAsync(EmbySessionScope scope, PlaybackTicket ticket, PlaybackRequest request,
        CancellationToken cancellationToken)
    {
        if (ticket.QualityChange?.Target is not { } quality) return null;
        var source = ticket.Source;
        var embedded = request.SelectedExternalSubtitle is null ? request.SubtitleStreamIndex : null;
        var input = new TranscodeInput(ticket.Item.Id, source.Id, quality, request.AudioStreamIndex, embedded,
            source.PlexMediaIndex, request.FnNasSelection);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, scope.Lifetime);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        TranscodeStream? stream = null;
        try
        {
            var client = await scope.ExecuteAsync(async (current, token) =>
            {
                if (!current.CanTranscode(ticket.Item, source)) throw new InvalidOperationException("当前视频无法转码");
                stream = await current.OpenTranscodeAsync(input, token).ConfigureAwait(false);
                return current;
            }, deadline.Token).ConfigureAwait(false);
            var connection = client.Connection;
            var headers = MediaServerHeaders.Create(connection.Device, connection.AccessToken, connection.ServerKind);
            var media = new TranscodeMedia(scope, stream!, ticket.QualityChange.Menu, connection.AccessToken, embedded.HasValue);
            // 主清单成功仍可能没有可用视频。在交接前验证第一条视频清单，预读结果交给回环代理使用。
            Uri? url = media.Stream.Url;
            for (var depth = 0; url is not null; depth++)
            {
                if (media._playlists.ContainsKey(url)) throw new InvalidDataException("转码播放列表循环引用");
                var bytes = await client.Transport.ReadTranscodeManifestAsync(url, headers, deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                var playlist = media.Parse(url, bytes, depth);
                media._playlists.Add(url, playlist);
                url = playlist.FirstVariant;
            }
            return media;
        }
        catch
        {
            if (stream is not null) await CloseAsync(scope, stream).ConfigureAwait(false);
            if (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested && scope.IsAvailable)
                throw new TimeoutException("转码请求超时");
            throw;
        }
    }

    public ValueTask DisposeAsync() => new(CloseAsync(_scope, Stream));

    private static async Task CloseAsync(EmbySessionScope scope, TranscodeStream stream)
    {
        if (!scope.IsAvailable) return;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await scope.ExecuteAsync((client, token) => client.CloseTranscodeAsync(stream, token), deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!scope.IsAvailable) { }
        catch (Exception error) { Log.Warn("playback", $"服务器转码停止未确认（{error.GetType().Name}）"); }
    }
}
