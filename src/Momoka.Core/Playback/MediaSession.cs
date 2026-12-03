using Momoka.Emby;
using Momoka.Music;

namespace Momoka.Playback;

/// <summary>What the system media session should show — music and video share one shape.</summary>
public enum MediaSessionKind { Music, Video }

/// <summary>The state Windows draws in the volume flyout, Quick Settings and on the lock screen.</summary>
public enum MediaSessionState { Closed, Stopped, Playing, Paused }

/// <summary>A transport button the system may ask the app to perform.</summary>
public enum MediaSessionCommand { Play, Pause, Stop, Next, Previous }

/// <summary>
/// One immutable answer to 「the system asks what is playing」. It is deliberately free of WinRT:
/// the Shell owns the COM object, while this record owns the decision about what belongs in it.
/// <para>
/// Capabilities are per snapshot rather than derived by the caller at click time. The next/previous
/// buttons in particular depend on things the playback service does not know — the music queue's
/// repeat/shuffle state and the episode list's boundaries — so they arrive as arguments from the
/// owner that does know.
/// </para>
/// </summary>
public readonly record struct MediaSessionSnapshot
{
    public MediaSessionKind Kind { get; init; }
    public string Title { get; init; }
    public string Artist { get; init; }
    public string Album { get; init; }
    public string Subtitle { get; init; }
    public MediaSessionState State { get; init; }
    public double Position { get; init; }
    public double Duration { get; init; }
    public bool CanPlay { get; init; }
    public bool CanPause { get; init; }
    public bool CanStop { get; init; }
    public bool CanSeek { get; init; }
    public bool CanNext { get; init; }
    public bool CanPrevious { get; init; }
    public bool Shuffle { get; init; }
    public MusicRepeat Repeat { get; init; }

    public bool HasTimeline => Duration > 0.05 && Position >= 0;

    public double ClampedPosition => HasTimeline ? Math.Clamp(Position, 0, Duration) : 0;

    public static MediaSessionSnapshot Closed => new() { State = MediaSessionState.Closed };

    /// <summary>
    /// Builds the snapshot from the shared playback state. <paramref name="audioOnly"/> decides the
    /// media type; <paramref name="canNext"/> and <paramref name="canPrevious"/> are supplied by the
    /// queue/episode owner because they are not facts of the native handle.
    /// </summary>
    public static MediaSessionSnapshot Create(
        EmbyItem? item,
        PlayerStatus status,
        bool audioOnly,
        bool isPlaying,
        bool canNext = false,
        bool canPrevious = false,
        bool shuffle = false,
        MusicRepeat repeat = MusicRepeat.None)
    {
        if (item is null) return Closed;

        var kind = audioOnly ? MediaSessionKind.Music : MediaSessionKind.Video;
        var artist = "";
        var album = "";
        var subtitle = "";
        if (kind == MediaSessionKind.Music)
        {
            artist = MusicCatalog.ArtistLine(item);
            if (string.IsNullOrWhiteSpace(artist))
                artist = string.Join(" / ", item.AlbumArtists
                    .Select(value => value.Name)
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
            album = item.Album?.Trim() ?? "";
        }
        else
        {
            subtitle = PlaybackTitles.Subline(item.DefaultMediaSource);
        }

        var title = kind == MediaSessionKind.Music ? item.Name : item.ToPlaybackTitle();
        var state = !isPlaying
            ? MediaSessionState.Stopped
            : status.Paused ? MediaSessionState.Paused : MediaSessionState.Playing;

        return new MediaSessionSnapshot
        {
            Kind = kind,
            Title = title,
            Artist = artist,
            Album = album,
            Subtitle = subtitle,
            State = state,
            Position = status.Position,
            Duration = status.Duration,
            CanPlay = isPlaying,
            CanPause = isPlaying,
            CanStop = isPlaying,
            CanSeek = isPlaying && status.HasDuration,
            CanNext = isPlaying && canNext,
            CanPrevious = isPlaying && canPrevious,
            Shuffle = kind == MediaSessionKind.Music && shuffle,
            Repeat = kind == MediaSessionKind.Music ? repeat : MusicRepeat.None
        };
    }

    /// <summary>True when both snapshots would draw the same transport surface.</summary>
    public bool HasSameSurface(MediaSessionSnapshot other) =>
        Kind == other.Kind
        && Title == other.Title
        && Artist == other.Artist
        && Album == other.Album
        && Subtitle == other.Subtitle
        && State == other.State
        && CanPlay == other.CanPlay
        && CanPause == other.CanPause
        && CanStop == other.CanStop
        && CanSeek == other.CanSeek
        && CanNext == other.CanNext
        && CanPrevious == other.CanPrevious
        && Shuffle == other.Shuffle
        && Repeat == other.Repeat;
}
