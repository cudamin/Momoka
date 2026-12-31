using Momoka.Emby;
using Momoka.Media;

namespace Momoka.FnNas;

public static class FnNasPlaybackSelectionPaths
{
    public static FnNasPlaybackSelection FromSource(MediaSource source, long duration)
    {
        var video = source.PrimaryVideoStream;
        return new(
            video?.ProviderId ?? "",
            source.AudioStreams.Where(stream => !string.IsNullOrEmpty(stream.ProviderId))
                .ToDictionary(stream => stream.Index, stream => stream.ProviderId!),
            source.SubtitleStreams.Where(stream => !string.IsNullOrEmpty(stream.ProviderId))
                .ToDictionary(stream => stream.Index, stream => stream.ProviderId!), duration)
        {
            DefaultAudioGuid = DefaultAudio(source),
            Resolution = video?.ResolutionType ?? "",
            Bitrate = video?.BitRate ?? 0
        };
    }

    /// <summary>
    /// 服务器点名的默认音轨优先，其次第一条带 GUID 的音轨。逐条问 <see cref="MediaSource.AudioStreams"/>
    /// 而不是翻 <see cref="FnNasPlaybackSelection.AudioGuids"/> 的值：后者的顺序是字典自己的，不该拿来决定「第一条」是谁。
    /// </summary>
    private static string DefaultAudio(MediaSource source) =>
        (source.DefaultAudioStreamIndex is { } index
            ? source.AudioStreams.FirstOrDefault(stream => stream.Index == index && !string.IsNullOrEmpty(stream.ProviderId))
            : null)?.ProviderId
        ?? source.AudioStreams.FirstOrDefault(stream => !string.IsNullOrEmpty(stream.ProviderId))?.ProviderId
        ?? "";

    public static Uri MediaUrl(EmbyConnection connection, MediaSource? source) => MediaUrl(connection.ApiBase, source);

    internal static Uri MediaUrl(Uri apiBase, MediaSource? source)
    {
        if (source?.DirectStreamUrl is not { } address || !FnNasEndpoint.SameOrigin(apiBase, address)
            || !string.IsNullOrEmpty(address.UserInfo) || !string.IsNullOrEmpty(address.Query) || !string.IsNullOrEmpty(address.Fragment))
            throw new InvalidOperationException("飞牛影视未提供可安全播放的原始媒体地址");
        return address;
    }

    public static Uri SubtitleUrl(Uri apiBase, MediaStream stream)
    {
        if (!stream.IsExternal || !stream.IsSubtitle || !stream.IsTextSubtitle || string.IsNullOrWhiteSpace(stream.ProviderId))
            throw new InvalidOperationException("飞牛影视字幕缺少可加载的外部文件身份");
        var expected = FnNasClient.SubtitleUrl(apiBase, stream.ProviderId);
        if (!Uri.TryCreate(stream.DeliveryUrl, UriKind.Absolute, out var address) || address != expected)
            throw new InvalidOperationException("飞牛影视字幕地址与文件身份不一致，请重新读取详情");
        return address;
    }
}
