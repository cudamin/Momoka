using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Services;

namespace Momoka.Shell.Services;

// 桌面壳的弹幕播放宿主：把 Core 弹幕会话接到真实播放服务、媒体会话、字体库、通知与偏好广播。
internal sealed class PlayerDanmakuHost : IDanmakuPlaybackHost, IMpvDanmakuCommandReceiver
{
    private readonly PlaybackService _playback;
    private readonly ISettingsService _settings;
    private readonly EmbySession _session;
    private readonly FontLibrary _fonts;
    private readonly MpvDanmakuWire _wire;
    private readonly Action<DanmakuNotice> _notify;
    private readonly Action _broadcastPreferences;
    private readonly Func<PlayerStatus> _status;
    private readonly Func<bool> _canRender;
    private readonly Func<bool> _pictureInHostWindow;
    private readonly Func<long> _revision;
    private readonly Func<bool> _isAlive;

    internal PlayerDanmakuHost(PlaybackService playback, ISettingsService settings, EmbySession session,
        FontLibrary fonts, Action<DanmakuNotice> notify, Action broadcastPreferences, Func<PlayerStatus> status,
        Func<bool> canRender, Func<bool> pictureInHostWindow, Func<long> revision, Func<bool> isAlive)
    {
        _playback = playback;
        _settings = settings;
        _session = session;
        _fonts = fonts;
        _notify = notify;
        _broadcastPreferences = broadcastPreferences;
        _status = status;
        _canRender = canRender;
        _pictureInHostWindow = pictureInHostWindow;
        _revision = revision;
        _isAlive = isAlive;
        _wire = new MpvDanmakuWire(this);
    }

    public DanmakuPlaybackSnapshot Playback
    {
        get
        {
            var pictureInHostWindow = _pictureInHostWindow();
            var canRender = _canRender();
            var status = _status();
            return new DanmakuPlaybackSnapshot
            {
                IsPlaying = _playback.IsPlaying,
                CanControl = _playback.CanControl,
                CanRender = canRender,
                HeadlessPlayback = !pictureInHostWindow && canRender,
                PictureInHostWindow = pictureInHostWindow,
                PlayingWithSvp = _playback.PlayingWithSvp,
                Position = status.Position,
                Duration = status.Duration,
                Generation = _playback.Generation,
                ActiveFileGeneration = _playback.ActiveFileGeneration,
                Revision = _revision()
            };
        }
    }

    public bool IsCurrentPlayback(DanmakuPlaybackSnapshot snapshot) =>
        _isAlive() && snapshot.Generation == _playback.Generation && snapshot.Revision == _revision();

    public Task<bool> DispatchAsync(DanmakuCommand command, CancellationToken cancellationToken = default) =>
        _wire.DispatchAsync(command, cancellationToken);

    public void Notify(DanmakuNotice notice) => _notify(notice);

    public async Task<EmbyItem?> GetItemAsync(EmbyItem anchor, string itemId, string fields,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (anchor.Type == EmbyItemType.Movie && anchor.Source is null) return null;
        try
        {
            var scope = _session.Capture(anchor);
            return await scope.ExecuteAsync((client, token) => client.GetItemAsync(itemId, token, fields), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    public async Task<IReadOnlyList<EmbyItem>> GetSeasonItemsAsync(EmbyItem anchor, string seriesId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var scope = _session.Capture(anchor);
            var result = await scope.ExecuteAsync((client, token) => client.GetItemsAsync(new ItemQuery
            {
                ParentId = seriesId,
                IncludeItemTypes = [EmbyItemType.Season],
                Fields = "PremiereDate",
                Limit = 100
            }, token), cancellationToken).ConfigureAwait(false);
            return result.Items ?? [];
        }
        catch (OperationCanceledException) { throw; }
        catch { return []; }
    }

    public Task<FontCatalogue> GetFontsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _fonts.LoadAsync();
    }

    public void BroadcastPreferences()
    {
        _settings.TrySave();
        _broadcastPreferences();
    }

    public Task<bool> CommandAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken = default) =>
        cancellationToken.IsCancellationRequested || arguments.Count == 0
            ? Task.FromResult(false)
            : _playback.CommandAsync([.. arguments]);

    public Task<bool> CommandForActiveFileAsync(long playbackGeneration, long? fileGeneration,
        IReadOnlyList<string> arguments, CancellationToken cancellationToken = default) =>
        cancellationToken.IsCancellationRequested || arguments.Count == 0
            ? Task.FromResult(false)
            : _playback.CommandForActiveFileAsync(playbackGeneration, fileGeneration, [.. arguments]);
}
