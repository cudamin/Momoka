namespace Momoka.Media;

/// <summary>最高分辨率和总码率（bit/s）。原画保留原来的直放请求，不属于转码档位。</summary>
internal sealed record VideoQuality(int Height, int Bitrate, string? ServerResolution = null)
{
    internal int Width => Height switch { 2160 => 3840, 1440 => 2560, 1080 => 1920, 720 => 1280, 480 => 854, 360 => 640, _ => 426 };
    internal string Label => FormattableString.Invariant($"{Height}p · {Bitrate / 1_000_000m:0.###} Mbps");
    internal int AudioBitrate => Bitrate >= 2_000_000 ? 192_000 : 128_000;

    private static readonly VideoQuality[] Presets =
    [
        new(2160, 40_000_000), new(2160, 20_000_000), new(1440, 15_000_000),
        new(1080, 10_000_000), new(1080, 6_000_000), new(720, 4_000_000),
        new(720, 2_000_000), new(480, 1_500_000), new(360, 800_000), new(240, 400_000)
    ];

    internal static IReadOnlyList<VideoQuality> ForSource(int? height, int? width, int? bitrate) =>
        Presets.Where(q => (height is not > 0 && width is not > 0 || q.Height <= height || width >= q.Width)
            && (bitrate is not > 0 || q.Bitrate < bitrate)).ToArray();
}

internal sealed record TranscodeInput(string ItemId, string SourceId, VideoQuality Quality, int? AudioIndex,
    int? EmbeddedSubtitleIndex, int? MediaIndex, FnNasPlaybackSelection? FnNas);

/// <summary>仅保留这一条流所需的地址与关闭会话的标识。禁止把响应中的鉴权参数交给播放器。</summary>
internal sealed record TranscodeStream(VideoQuality Quality, Uri Url, string SessionId, Uri ApiBase, string ResourcePath)
{
    internal const int ManifestLimit = 4 * 1024 * 1024;
    internal string? PlayLink { get; init; }
    public override string ToString() => Quality.Label;
}
