using System.Text.Json.Nodes;
using Momoka.Media;

namespace Momoka.FnNas;

public sealed partial class FnNasClient
{
    internal async Task<IReadOnlyList<VideoQuality>> GetVideoQualitiesAsync(FnNasConnection connection, string mediaGuid,
        CancellationToken token)
    {
        var rows = await ListAsync(connection, HttpMethod.Post, "api/v1/play/quality",
            new JsonObject { ["media_guid"] = mediaGuid }, token).ConfigureAwait(false);
        var results = new List<VideoQuality>();
        foreach (var row in rows)
        {
            var resolution = row["resolution"]?.ToString();
            var height = resolution?.ToLowerInvariant() switch
            {
                "4k" or "2160" or "2160p" or "3840x2160" => 2160,
                "2k" or "1440" or "1440p" or "2560x1440" => 1440,
                "1080" or "1080p" or "1920x1080" => 1080,
                "720" or "720p" or "1280x720" => 720,
                "480" or "480p" or "854x480" => 480,
                "360" or "360p" or "640x360" => 360,
                "240" or "240p" => 240,
                _ => 0
            };
            if (height > 0 && int.TryParse(row["bitrate"]?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var rate)
                && rate > 0) results.Add(new(height, rate, resolution));
        }
        return results.DistinctBy(q => (q.Height, q.Bitrate)).OrderByDescending(q => q.Height)
            .ThenByDescending(q => q.Bitrate).Take(32).ToArray();
    }

    internal async Task<TranscodeStream> OpenTranscodeAsync(FnNasConnection connection, TranscodeInput input, CancellationToken token)
    {
        if (input.FnNas is not { VideoGuid.Length: > 0 } media || input.Quality.ServerResolution is not { } resolution)
            throw new InvalidOperationException("飞牛影视缺少可转码的轨道或清晰度");
        var body = new JsonObject
        {
            ["media_guid"] = input.SourceId,
            ["video_guid"] = media.VideoGuid,
            ["video_encoder"] = "h264",
            ["resolution"] = resolution,
            ["bitrate"] = input.Quality.Bitrate,
            ["startTimestamp"] = 0,
            ["subtitle_guid"] = input.EmbeddedSubtitleIndex.HasValue ? media.SubtitleGuid(input.EmbeddedSubtitleIndex) : ""
        };
        if (media.AudioGuid(input.AudioIndex) is { Length: > 0 } audio)
        {
            body["audio_guid"] = audio;
            body["audio_encoder"] = "aac";
            body["channels"] = 2;
        }
        var data = await ObjectAsync(connection, HttpMethod.Post, "api/v1/play/play", body, token).ConfigureAwait(false);
        var link = data["play_link"]?.ToString() ?? "";
        var api = connection.ApiBase;
        var address = link.Split('?', 2)[0];
        var path = address.Contains("api/v1/media/", StringComparison.Ordinal) ? "api/v1/media/"
            : address.Contains("api/v1/play/", StringComparison.Ordinal) ? "api/v1/play/" : "media/";
        var url = TranscodeAddress.Resolve(api, path, api, link, connection.AccessToken);
        var directory = url.AbsolutePath[api.AbsolutePath.Length..(url.AbsolutePath.LastIndexOf('/') + 1)];
        if (!url.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) || directory.Length <= path.Length)
            throw new InvalidDataException("飞牛未返回独立会话的转码播放列表");
        return new(input.Quality, url, Guid.NewGuid().ToString("N"), api, directory)
        {
            PlayLink = "/v/" + url.PathAndQuery[api.AbsolutePath.Length..]
        };
    }

    internal Task CloseTranscodeAsync(FnNasConnection connection, TranscodeStream stream, CancellationToken token) =>
        ActionAsync(connection, HttpMethod.Post, "api/v1/media/p", new JsonObject
        {
            ["req"] = "media.quit",
            ["reqid"] = Guid.NewGuid().ToString("N"),
            ["playLink"] = stream.PlayLink
        }, token);
}
