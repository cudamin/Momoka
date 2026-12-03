using System.ComponentModel;
using System.Globalization;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Music;
using Momoka.Playback;
using Momoka.Shell.Platform;

namespace Momoka.Shell.ViewModels;

/// <summary>
/// Bridges the resident playback view models to <see cref="SystemMediaSession"/>.
/// <para>
/// The playback service owns 「what is actually playing」; the music queue and the player's episode
/// list own 「can we go next」; neither knows about WinRT. This class is the one place those answers
/// meet, and every answer is rebuilt from the current generation rather than remembered from the
/// event that triggered it — a late status from the previous track must not repaint the card.
/// </para>
/// </summary>
internal sealed class MediaSessionCoordinator : IDisposable
{
    private const string Category = "系统媒体";

    private static readonly HashSet<string> MusicSurfaceProperties =
        ["QueueIndex", "Shuffle", "RepeatLabel", "Visible", "CurrentItem"];

    private readonly PlaybackService _playback;
    private readonly MusicPlaybackViewModel _music;
    private readonly PlayerViewModel _player;
    private readonly EmbyImageStore _images;
    private readonly SystemMediaSession _session;
    private readonly IUiDispatcher _ui;

    private long _artworkVersion;
    private string _artworkKey = "";
    private double _queuedPosition = double.NegativeInfinity;
    private double _queuedDuration = -1;
    private bool _queuedPaused;
    private bool _disposed;

    internal MediaSessionCoordinator(
        PlaybackService playback,
        MusicPlaybackViewModel music,
        PlayerViewModel player,
        EmbyImageStore images,
        SystemMediaSession session,
        IUiDispatcher ui)
    {
        _playback = playback;
        _music = music;
        _player = player;
        _images = images;
        _session = session;
        _ui = ui;

        _playback.NowPlayingUpdated += OnNowPlaying;
        _playback.StatusUpdated += OnStatus;
        _music.PropertyChanged += OnMusicProperty;
        _player.PropertyChanged += OnPlayerProperty;
        _session.CommandRequested += OnCommand;
        _session.PositionRequested += OnPositionRequested;
        _session.ShuffleRequested += OnShuffleRequested;
        _session.RepeatRequested += OnRepeatRequested;

        Refresh();
    }

    private void OnNowPlaying(PlaybackUpdate<EmbyItem?> update) => _ui.Post(Refresh);

    /// <summary>
    /// Status arrives several times a second. The card only needs a new timeline about once a
    /// second; pause, duration and a seek still move it immediately.
    /// </summary>
    private void OnStatus(PlaybackUpdate<PlayerStatus> update)
    {
        var status = update.Value;
        if (status.Paused == _queuedPaused
            && Math.Abs(status.Position - _queuedPosition) < 0.9
            && status.Duration == _queuedDuration)
            return;

        _queuedPaused = status.Paused;
        _queuedPosition = status.Position;
        _queuedDuration = status.Duration;
        _ui.Post(Refresh);
    }

    private void OnMusicProperty(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is { } name && MusicSurfaceProperties.Contains(name)) _ui.Post(Refresh);
    }

    private void OnPlayerProperty(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PlayerViewModel.EpisodeControlsVisible)) _ui.Post(Refresh);
    }

    /// <summary>Rebuilds and publishes the one snapshot the system currently should show.</summary>
    private void Refresh()
    {
        if (_disposed) return;

        var item = _playback.NowPlaying;
        var audio = _playback.IsAudioOnly;
        var playing = _playback.IsPlaying;
        var snapshot = MediaSessionSnapshot.Create(
            item,
            _playback.Status,
            audio,
            playing,
            canNext: audio ? _music.CanSkipNext : _player.CanGoNextEpisode,
            canPrevious: audio ? _music.CanSkipPrevious : _player.CanGoPreviousEpisode,
            shuffle: audio && _music.Shuffle,
            repeat: audio ? _music.Repeat : MusicRepeat.None);

        _session.Apply(snapshot);
        RefreshArtwork(item, snapshot.State is MediaSessionState.Closed or MediaSessionState.Stopped
            ? null
            : item);
    }

    /// <summary>
    /// Loads the current item's cover once per identity + image tag. The tag is part of the key
    /// because playback often starts with the browse DTO and receives the full detail (and its
    /// artwork tag) a moment later; the same song must be allowed to gain its picture then.
    /// </summary>
    private void RefreshArtwork(EmbyItem? item, EmbyItem? artworkItem)
    {
        var key = artworkItem is null ? "" : $"{artworkItem.IdentityKey}|{artworkItem.PrimaryImageTag}";
        if (key == _artworkKey) return;

        _artworkKey = key;
        var version = ++_artworkVersion;
        if (artworkItem is null)
        {
            _ = _session.SetArtworkAsync(null);
            return;
        }

        _ = LoadArtworkAsync(artworkItem, version);
    }

    private async Task LoadArtworkAsync(EmbyItem item, long version)
    {
        try
        {
            var bytes = await _images.GetAsync(item, "Primary", 512, CancellationToken.None)
                .ConfigureAwait(false);
            if (_disposed || version != _artworkVersion) return;
            _ui.Post(() =>
            {
                if (!_disposed && version == _artworkVersion) _ = _session.SetArtworkAsync(bytes);
            });
        }
        catch (Exception error)
        {
            Log.Debug(Category, $"取系统媒体会话封面失败：{error.Message}");
        }
    }

    private void OnCommand(MediaSessionCommand command)
    {
        if (_disposed) return;
        switch (command)
        {
            case MediaSessionCommand.Play:
                if (_playback.IsPlaying && _playback.Status.Paused) TogglePause();
                break;
            case MediaSessionCommand.Pause:
                if (_playback.IsPlaying && !_playback.Status.Paused) TogglePause();
                break;
            case MediaSessionCommand.Stop:
                if (_playback.IsPlaying) Stop();
                break;
            case MediaSessionCommand.Next:
                if (_playback.IsPlaying) Next();
                break;
            case MediaSessionCommand.Previous:
                if (_playback.IsPlaying) Previous();
                break;
        }
    }

    private void TogglePause()
    {
        if (_playback.IsAudioOnly) _ = _music.TogglePauseAsync();
        else _player.TogglePause();
    }

    private void Stop()
    {
        if (_playback.IsAudioOnly) _ = _music.StopAsync();
        else _player.Stop();
    }

    private void Next()
    {
        if (_playback.IsAudioOnly) _ = _music.NextAsync();
        else _player.NextEpisode();
    }

    private void Previous()
    {
        if (_playback.IsAudioOnly) _ = _music.PreviousAsync();
        else _player.PreviousEpisode();
    }

    private void OnPositionRequested(double seconds)
    {
        if (_disposed || !_playback.IsPlaying || !double.IsFinite(seconds) || seconds < 0) return;
        if (_playback.IsAudioOnly)
        {
            _ = _music.SeekAsync(seconds);
            return;
        }

        var duration = _playback.Status.Duration;
        if (duration <= 0.05) return;
        var target = Math.Clamp(seconds, 0, duration);
        _ = _playback.CommandAsync("seek", target.ToString("0.###", CultureInfo.InvariantCulture), "absolute");
    }

    private void OnShuffleRequested(bool enabled)
    {
        if (_disposed || !_playback.IsAudioOnly) return;
        _music.SetShuffle(enabled);
        Refresh();
    }

    private void OnRepeatRequested(MusicRepeat repeat)
    {
        if (_disposed || !_playback.IsAudioOnly) return;
        _music.SetRepeat(repeat);
        Refresh();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _playback.NowPlayingUpdated -= OnNowPlaying;
        _playback.StatusUpdated -= OnStatus;
        _music.PropertyChanged -= OnMusicProperty;
        _player.PropertyChanged -= OnPlayerProperty;
        _session.CommandRequested -= OnCommand;
        _session.PositionRequested -= OnPositionRequested;
        _session.ShuffleRequested -= OnShuffleRequested;
        _session.RepeatRequested -= OnRepeatRequested;
    }
}
