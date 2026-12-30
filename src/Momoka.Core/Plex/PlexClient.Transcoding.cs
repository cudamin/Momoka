using Momoka.Emby;
using Momoka.Media;

namespace Momoka.Plex;

public sealed partial class PlexMediaAdapter
{
    internal async Task<IReadOnlyList<VideoQuality>> GetVideoQualitiesAsync(MediaSource source, CancellationToken token)
    {
        if (source.PlexMediaIndex is not >= 0 || source.MediaParts.Count != 0) return [];
        var server = await client.GetServerAsync(connection, token).ConfigureAwait(false);
        if (Flag(server, "transcoderVideoRemuxOnly") || Text(server, "transcoderVideo") is "0" or "false"
            || !Flag(server, "transcoderVideo") && string.IsNullOrWhiteSpace(Text(server, "transcoderVideoQualities"))) return [];
        var track = source.PrimaryVideoStream;
        return VideoQuality.ForSource(track?.Height, track?.Width, source.Bitrate ?? track?.BitRate);
    }

    internal TranscodeStream OpenTranscode(TranscodeInput input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return PlexClient.Transcode(connection, input);
    }

    internal Task CloseTranscodeAsync(TranscodeStream stream, CancellationToken token) =>
        client.StopTranscodeAsync(connection, stream.SessionId, token);
}

public sealed partial class PlexClient
{
    private const string TranscodePath = "video/:/transcode/universal/";

    internal static TranscodeStream Transcode(PlexConnection connection, TranscodeInput input)
    {
        connection.ThrowIfNotCurrent();
        if (input.MediaIndex is not >= 0) throw new InvalidOperationException("Plex 缺少可转码的版本序号");
        var session = Guid.NewGuid().ToString("N");
        var quality = input.Quality;
        var query = Query([
            new("path", "/library/metadata/" + PlexEndpoint.Segment(input.ItemId)),
            new("mediaIndex", input.MediaIndex.Value.ToString(CultureInfo.InvariantCulture)), new("partIndex", "0"),
            new("session", session), new("protocol", "hls"), new("directPlay", "0"), new("directStream", "0"),
            new("X-Plex-Client-Profile-Name", "Chrome"), new("videoQuality", "100"),
            new("videoResolution", FormattableString.Invariant($"{quality.Width}x{quality.Height}")),
            new("maxVideoBitrate", (quality.Bitrate / 1000).ToString(CultureInfo.InvariantCulture)),
            new("audioStreamID", input.AudioIndex?.ToString(CultureInfo.InvariantCulture)),
            new("subtitleStreamID", input.EmbeddedSubtitleIndex?.ToString(CultureInfo.InvariantCulture)),
            new("skipSubtitles", input.EmbeddedSubtitleIndex.HasValue ? "0" : "1"),
            new("subtitles", input.EmbeddedSubtitleIndex.HasValue ? "burn" : null)
        ]);
        var url = PlexEndpoint.Api(connection.ApiBase, TranscodePath + "start.m3u8" + query);
        return new(quality, url, session, connection.ApiBase, TranscodePath + "session/" + session + "/");
    }

    internal Task StopTranscodeAsync(PlexConnection connection, string session, CancellationToken token) =>
        http.WriteGetAsync(PlexEndpoint.Api(connection.ApiBase, TranscodePath + "stop" + Query([new("session", session)])),
            connection.Call, token);
}
