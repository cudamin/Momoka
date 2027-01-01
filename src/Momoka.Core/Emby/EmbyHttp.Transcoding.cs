using Momoka.Infrastructure;

namespace Momoka.Emby;

public sealed partial class EmbyHttp
{
    internal Task<T> PostPlaybackInfoAsync<T>(Uri url, object body, RequestContext context, CancellationToken cancellationToken) =>
        SendAndReadAsync(HttpMethod.Post, url, body, context, static async (response, token) =>
        {
            var bytes = await BoundedResponse.ReadAsync(response.Content, 4 * 1024 * 1024, token,
                static () => new EmbyApiException("播放信息超过大小限制")).ConfigureAwait(false);
            try { return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new EmbyApiException("播放信息为空"); }
            catch (JsonException) { throw new EmbyApiException("服务器返回的播放信息无效"); }
        }, cancellationToken);

    // 先取得主清单，明确拒绝、超时或畸形响应时仍能保留当前播放。转码地址不跟随重定向。
    internal async Task<byte[]> ReadTranscodeManifestAsync(Uri url, IReadOnlyList<KeyValuePair<string, string>> headers,
        CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        foreach (var pair in headers) request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode != System.Net.HttpStatusCode.OK || response.Content.Headers.ContentEncoding.Count != 0)
            throw new EmbyApiException("无法获取转码播放列表", response.StatusCode);
        return await BoundedResponse.ReadAsync(response.Content, Media.TranscodeStream.ManifestLimit, token,
            static () => new InvalidDataException("转码播放列表超过大小限制")).ConfigureAwait(false);
    }
}
