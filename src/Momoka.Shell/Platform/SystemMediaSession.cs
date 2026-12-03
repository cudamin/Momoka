using Momoka.Diagnostics;
using Momoka.Music;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Windows.Media;
using Windows.Storage.Streams;

namespace Momoka.Shell.Platform;

/// <summary>
/// The Shell's single system media card. It owns the WinRT object and nothing else: the decision
/// about what belongs in it lives in <see cref="MediaSessionSnapshot"/>, and the decision about when
/// to rebuild it lives in <see cref="ViewModels.MediaSessionCoordinator"/>.
/// <para>
/// Created only for the real main window. Probes and the trailer/preview <c>MediaPlayer</c>s never
/// reach this class, so an anonymous run cannot leave a Momoka card on the user's lock screen.
/// </para>
/// </summary>
internal sealed class SystemMediaSession : IDisposable
{
    private const string Category = "系统媒体";

    private readonly IUiDispatcher _ui;
    private readonly SystemMediaTransportControls? _controls;
    private MediaSessionSnapshot _last = MediaSessionSnapshot.Closed;
    private TimeSpan _lastTimelinePosition = TimeSpan.MinValue;
    private InMemoryRandomAccessStream? _artworkStream;
    private int _artworkVersion;
    private bool _disposed;

    internal SystemMediaSession(IntPtr window, IUiDispatcher ui)
    {
        _ui = ui;
        try
        {
            _controls = Interop.SystemMediaTransportControlsInterop.ForWindow(window);
        }
        catch (Exception error)
        {
            Log.Warn(Category, "取得系统媒体传输控件失败；本次运行不显示系统媒体卡片", error);
        }

        if (_controls is null)
        {
            Log.Warn(Category, "系统媒体传输控件不可用；本次运行不显示系统媒体卡片");
            return;
        }

        _controls.ButtonPressed += OnButtonPressed;
        _controls.PlaybackPositionChangeRequested += OnPositionRequested;
        _controls.ShuffleEnabledChangeRequested += OnShuffleRequested;
        _controls.AutoRepeatModeChangeRequested += OnRepeatRequested;
        _controls.IsEnabled = false;
    }

    internal bool IsAvailable => _controls is not null;

    /// <summary>Readback for the anonymous probe; production callers publish, they do not read back.</summary>
    internal bool CardEnabled => _controls?.IsEnabled == true;

    internal MediaPlaybackType CardType => _controls?.DisplayUpdater.Type ?? MediaPlaybackType.Unknown;

    internal string CardTitle => CardType == MediaPlaybackType.Video
        ? _controls?.DisplayUpdater.VideoProperties.Title ?? ""
        : _controls?.DisplayUpdater.MusicProperties.Title ?? "";

    internal string CardArtist => _controls?.DisplayUpdater.MusicProperties.Artist ?? "";

    internal string CardAlbum => _controls?.DisplayUpdater.MusicProperties.AlbumTitle ?? "";

    internal string CardSubtitle => _controls?.DisplayUpdater.VideoProperties.Subtitle ?? "";

    internal bool CardHasArtwork => _controls?.DisplayUpdater.Thumbnail is not null;

    internal MediaPlaybackStatus CardStatus => _controls?.PlaybackStatus ?? MediaPlaybackStatus.Closed;

    internal double CardTimelineSeconds => _lastTimelinePosition.TotalSeconds;

    internal event Action<MediaSessionCommand>? CommandRequested;
    internal event Action<double>? PositionRequested;
    internal event Action<bool>? ShuffleRequested;
    internal event Action<MusicRepeat>? RepeatRequested;

    /// <summary>Publishes a snapshot. Safe to call for every status tick: unchanged surfaces are skipped.</summary>
    internal void Apply(MediaSessionSnapshot snapshot)
    {
        if (_disposed || _controls is null) return;

        try
        {
            if (snapshot.State == MediaSessionState.Closed)
            {
                if (_last.State == MediaSessionState.Closed) return;
                _controls.IsEnabled = false;
                _controls.PlaybackStatus = MediaPlaybackStatus.Closed;
                _controls.DisplayUpdater.ClearAll();
                _controls.DisplayUpdater.Update();
                _last = snapshot;
                _lastTimelinePosition = TimeSpan.MinValue;
                _artworkVersion++;
                _artworkStream?.Dispose();
                _artworkStream = null;
                return;
            }

            _controls.IsEnabled = true;
            if (!_last.HasSameSurface(snapshot)) ApplySurface(snapshot);

            _controls.PlaybackStatus = snapshot.State switch
            {
                MediaSessionState.Paused => MediaPlaybackStatus.Paused,
                MediaSessionState.Playing => MediaPlaybackStatus.Playing,
                MediaSessionState.Stopped => MediaPlaybackStatus.Stopped,
                _ => MediaPlaybackStatus.Closed
            };

            ApplyTimeline(snapshot);
            _last = snapshot;
        }
        catch (Exception error)
        {
            Log.Warn(Category, "更新系统媒体会话失败", error);
        }
    }

    /// <summary>Replaces the card's thumbnail; null clears it. Runs on the UI thread.</summary>
    internal async Task SetArtworkAsync(byte[]? bytes)
    {
        if (_disposed || _controls is null) return;

        var version = ++_artworkVersion;
        try
        {
            if (bytes is not { Length: > 0 })
            {
                _controls.DisplayUpdater.Thumbnail = null;
                _controls.DisplayUpdater.Update();
                _artworkStream?.Dispose();
                _artworkStream = null;
                return;
            }

            var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }

            if (_disposed || version != _artworkVersion)
            {
                stream.Dispose();
                return;
            }

            stream.Seek(0);
            _controls.DisplayUpdater.Thumbnail = RandomAccessStreamReference.CreateFromStream(stream);
            _controls.DisplayUpdater.Update();
            _artworkStream?.Dispose();
            _artworkStream = stream;
        }
        catch (Exception error)
        {
            Log.Warn(Category, "设置系统媒体会话封面失败", error);
        }
    }

    private void ApplySurface(MediaSessionSnapshot snapshot)
    {
        var updater = _controls!.DisplayUpdater;
        if (snapshot.Kind == MediaSessionKind.Music)
        {
            updater.Type = MediaPlaybackType.Music;
            updater.MusicProperties.Title = snapshot.Title;
            updater.MusicProperties.Artist = snapshot.Artist;
            updater.MusicProperties.AlbumTitle = snapshot.Album;
        }
        else
        {
            updater.Type = MediaPlaybackType.Video;
            updater.VideoProperties.Title = snapshot.Title;
            updater.VideoProperties.Subtitle = snapshot.Subtitle;
        }

        updater.Update();

        _controls.IsPlayEnabled = snapshot.CanPlay;
        _controls.IsPauseEnabled = snapshot.CanPause;
        _controls.IsStopEnabled = snapshot.CanStop;
        _controls.IsNextEnabled = snapshot.CanNext;
        _controls.IsPreviousEnabled = snapshot.CanPrevious;
        _controls.ShuffleEnabled = snapshot.Shuffle;
        _controls.AutoRepeatMode = snapshot.Repeat switch
        {
            MusicRepeat.All => MediaPlaybackAutoRepeatMode.List,
            MusicRepeat.One => MediaPlaybackAutoRepeatMode.Track,
            _ => MediaPlaybackAutoRepeatMode.None
        };
    }

    private void ApplyTimeline(MediaSessionSnapshot snapshot)
    {
        var controls = _controls!;
        if (!snapshot.HasTimeline)
        {
            controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                EndTime = TimeSpan.Zero,
                Position = TimeSpan.Zero,
                MinSeekTime = TimeSpan.Zero,
                MaxSeekTime = TimeSpan.Zero
            });
            _lastTimelinePosition = TimeSpan.MinValue;
            return;
        }

        var position = TimeSpan.FromSeconds(snapshot.ClampedPosition);
        var stateChanged = _last.State != snapshot.State;
        if (!stateChanged
            && _last.Duration == snapshot.Duration
            && _lastTimelinePosition != TimeSpan.MinValue
            && Math.Abs((position - _lastTimelinePosition).TotalSeconds) < 0.9)
            return;

        var duration = TimeSpan.FromSeconds(snapshot.Duration);
        controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
        {
            StartTime = TimeSpan.Zero,
            EndTime = duration,
            Position = position,
            MinSeekTime = TimeSpan.Zero,
            MaxSeekTime = duration
        });
        _lastTimelinePosition = position;
    }

    private void OnButtonPressed(SystemMediaTransportControls sender,
        SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var command = args.Button switch
        {
            SystemMediaTransportControlsButton.Play => MediaSessionCommand.Play,
            SystemMediaTransportControlsButton.Pause => MediaSessionCommand.Pause,
            SystemMediaTransportControlsButton.Stop => MediaSessionCommand.Stop,
            SystemMediaTransportControlsButton.Next => MediaSessionCommand.Next,
            SystemMediaTransportControlsButton.Previous => MediaSessionCommand.Previous,
            _ => (MediaSessionCommand?)null
        };
        if (command is { } value) _ui.Post(() => CommandRequested?.Invoke(value));
    }

    private void OnPositionRequested(SystemMediaTransportControls sender,
        PlaybackPositionChangeRequestedEventArgs args)
    {
        var seconds = args.RequestedPlaybackPosition.TotalSeconds;
        _ui.Post(() => PositionRequested?.Invoke(seconds));
    }

    private void OnShuffleRequested(SystemMediaTransportControls sender,
        ShuffleEnabledChangeRequestedEventArgs args)
    {
        var enabled = args.RequestedShuffleEnabled;
        _ui.Post(() => ShuffleRequested?.Invoke(enabled));
    }

    private void OnRepeatRequested(SystemMediaTransportControls sender,
        AutoRepeatModeChangeRequestedEventArgs args)
    {
        var repeat = args.RequestedAutoRepeatMode switch
        {
            MediaPlaybackAutoRepeatMode.List => MusicRepeat.All,
            MediaPlaybackAutoRepeatMode.Track => MusicRepeat.One,
            _ => MusicRepeat.None
        };
        _ui.Post(() => RepeatRequested?.Invoke(repeat));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _artworkVersion++;

        if (_controls is not null)
        {
            try
            {
                _controls.ButtonPressed -= OnButtonPressed;
                _controls.PlaybackPositionChangeRequested -= OnPositionRequested;
                _controls.ShuffleEnabledChangeRequested -= OnShuffleRequested;
                _controls.AutoRepeatModeChangeRequested -= OnRepeatRequested;
                _controls.IsEnabled = false;
                _controls.DisplayUpdater.ClearAll();
                _controls.DisplayUpdater.Update();
            }
            catch (Exception error)
            {
                Log.Warn(Category, "关闭系统媒体会话失败", error);
            }
        }

        _artworkStream?.Dispose();
        _artworkStream = null;
    }
}
