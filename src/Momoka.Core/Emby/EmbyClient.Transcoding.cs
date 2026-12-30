using Momoka.Media;

namespace Momoka.Emby;

internal sealed class VideoTranscodingUnavailableException() : EmbyApiException("当前版本不支持转码");

public sealed partial class EmbyClient
{
    internal bool CanTranscode(EmbyItem item, MediaSource source) =>
        Connection.Capabilities.SupportsVideoTranscoding && Connection.CanTranscodeVideo != false
        && source.SupportsTranscoding != false && source.PrimaryVideoStream is not null && source.MediaParts.Count == 0
        && item.IsPlayable && item.MediaSources.Contains(source) && IsValidPathSegment(item.Id)
        && IsValidPathSegment(source.Id) && !source.Id.Contains('%') && !item.Id.Contains('%')
        && !string.IsNullOrWhiteSpace(Connection.AccessToken);

    internal async Task<IReadOnlyList<VideoQuality>> GetVideoQualitiesAsync(EmbyItem item, MediaSource source, CancellationToken token)
    {
        if (!CanTranscode(item, source)) return [];
        if (Backend is { } backend)
            return backend.Playback is IMediaBackendTranscoding video
                ? await video.GetVideoQualitiesAsync(item.Id, source, token).ConfigureAwait(false) : [];
        var track = source.PrimaryVideoStream!;
        var qualities = VideoQuality.ForSource(track.Height, track.Width, source.Bitrate ?? track.BitRate);
        if (qualities.Count == 0 || source.SupportsTranscoding == true && Connection.CanTranscodeVideo == true)
            return qualities;
        // 通用详情有时省略能力位。只询问这一个版本，不打开直播源，也不分配播放器。
        var info = await PlaybackInfoAsync(item.Id, source.Id, qualities[^1], null, null, false, token).ConfigureAwait(false);
        return info.Allows(source.Id) ? qualities : [];
    }

    internal async Task<TranscodeStream> OpenTranscodeAsync(TranscodeInput input, CancellationToken token)
    {
        if (!Connection.Capabilities.SupportsVideoTranscoding || Connection.CanTranscodeVideo == false)
            throw new InvalidOperationException("当前账号不支持视频转码");
        if (Backend is { } backend)
            return backend.Playback is IMediaBackendTranscoding video
                ? await video.OpenTranscodeAsync(input, token).ConfigureAwait(false)
                : throw new NotSupportedException("此服务器不支持视频转码");

        var quality = input.Quality;
        var info = await PlaybackInfoAsync(input.ItemId, input.SourceId, quality, input.AudioIndex,
            input.EmbeddedSubtitleIndex, true, token).ConfigureAwait(false);
        if (info.Denies(input.SourceId)) throw new VideoTranscodingUnavailableException();
        if (!info.Allows(input.SourceId) || !IsValidPathSegment(info.PlaySessionId))
            throw new InvalidDataException("服务器未允许该版本转码");

        // 服务端返回的 TranscodingUrl 可能含认证参数。以确认的源和会话重新构造同源 HLS 请求。
        // 从完整的 VOD 时间轴起流，由播放器按当前时刻选分片，避免叠加两次起点。
        var path = $"Videos/{PathSegment(input.ItemId)}/";
        var url = Url(path + "master.m3u8",
            ("MediaSourceId", input.SourceId), ("DeviceId", Connection.Device.DeviceId), ("PlaySessionId", info.PlaySessionId),
            ("Container", "ts"), ("SegmentContainer", "ts"), ("VideoCodec", "h264"), ("AudioCodec", "aac"),
            ("EnableAutoStreamCopy", "false"), ("AllowVideoStreamCopy", "false"), ("EnableAdaptiveBitrateStreaming", "false"),
            ("EnableTrickplay", "false"), ("MaxWidth", Number(quality.Width)), ("MaxHeight", Number(quality.Height)),
            ("VideoBitrate", Number(quality.Bitrate - quality.AudioBitrate)), ("AudioBitrate", Number(quality.AudioBitrate)),
            ("MaxAudioChannels", "2"), ("AudioStreamIndex", Number(input.AudioIndex)),
            ("SubtitleStreamIndex", Number(input.EmbeddedSubtitleIndex)),
            ("SubtitleMethod", input.EmbeddedSubtitleIndex.HasValue ? "Encode" : null));
        return new(quality, url, info.PlaySessionId, ApiBase, path);

        static string? Number(int? value) => value?.ToString(CultureInfo.InvariantCulture);
    }

    internal Task CloseTranscodeAsync(TranscodeStream stream, CancellationToken token)
    {
        if (stream.ApiBase != ApiBase) throw new InvalidOperationException("转码会话所属的服务器已改变");
        return Backend?.Playback is IMediaBackendTranscoding video
            ? video.CloseTranscodeAsync(stream, token)
            : http.DeleteAsync(Url("Videos/ActiveEncodings", ("DeviceId", Connection.Device.DeviceId),
                ("PlaySessionId", stream.SessionId)), Context, token);
    }

    private Task<PlaybackInfo> PlaybackInfoAsync(string itemId, string sourceId, VideoQuality quality,
        int? audio, int? subtitle, bool start, CancellationToken token) =>
        http.PostPlaybackInfoAsync<PlaybackInfo>(Url($"Items/{PathSegment(itemId)}/PlaybackInfo"), new
        {
            Connection.UserId,
            MediaSourceId = sourceId,
            IsPlayback = start,
            AutoOpenLiveStream = false,
            EnableDirectPlay = false,
            EnableDirectStream = false,
            EnableTranscoding = true,
            AllowVideoStreamCopy = false,
            AudioStreamIndex = audio,
            SubtitleStreamIndex = subtitle ?? -1,
            MaxStreamingBitrate = quality.Bitrate,
            DeviceProfile = new
            {
                Name = "Momoka",
                MaxStreamingBitrate = quality.Bitrate,
                DirectPlayProfiles = Array.Empty<object>(),
                TranscodingProfiles = new[]
                {
                    new { Type = "Video", Context = "Streaming", Protocol = "hls", Container = "ts", VideoCodec = "h264", AudioCodec = "aac" }
                },
                SubtitleProfiles = subtitle.HasValue ? new[] { new { Format = "srt", Method = "Encode" } } : []
            }
        }, Context, token);

    private sealed class PlaybackInfo
    {
        public string PlaySessionId { get; set; } = "";
        public string? ErrorCode { get; set; }
        public List<SourceInfo>? MediaSources { get; set; }
        // 拒绝可能只带播放错误码，不带媒体源。限流和不完整响应仍允许重试。
        internal bool Denies(string id) => ErrorCode is "NotAllowed" or "NoCompatibleStream"
            || MediaSources?.Any(s => s is { SupportsTranscoding: false }
                && string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) == true;
        internal bool Allows(string id) => string.IsNullOrEmpty(ErrorCode) && MediaSources?.Any(s =>
            s is { SupportsTranscoding: true } && string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) == true;
    }

    private sealed record SourceInfo(string Id, bool? SupportsTranscoding);
}
