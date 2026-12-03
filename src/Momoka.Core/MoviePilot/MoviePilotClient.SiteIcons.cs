using System.Net.Http.Headers;
using System.Text.Json;

namespace Momoka.MoviePilot;

public sealed partial class MoviePilotClient
{
    internal const int SiteIconByteLimit = 2 * 1024 * 1024;

    internal async Task<string> GetSiteIconAsync(Uri apiBase, string token, int siteId, CancellationToken cancellationToken)
    {
        var url = MoviePilotAddress.Combine(apiBase, $"{BasePath}site/icon/{siteId}");
        var bytes = await GetSiteIconContentAsync(url, token, cancellationToken).ConfigureAwait(false);
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False) return "";
            var data = root.TryGetProperty("data", out var inner) ? inner : root;
            return data.ValueKind == JsonValueKind.Object && data.TryGetProperty("icon", out var icon)
                && icon.ValueKind == JsonValueKind.String ? icon.GetString() ?? "" : "";
        }
        catch (JsonException) { throw new MoviePilotException("MoviePilot 站点图标无法解析"); }
    }

    internal async Task<byte[]> GetSiteIconContentAsync(Uri url, string? token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await SendAsync(request, cancellationToken, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized) throw new MoviePilotTokenExpiredException("MoviePilot 登录已过期");
        if (!response.IsSuccessStatusCode) throw new MoviePilotException(Describe(response, "读取站点图标"), response.StatusCode);
        try
        {
            await response.Content.LoadIntoBufferAsync(SiteIconByteLimit, cancellationToken).ConfigureAwait(false);
            return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException) { throw new MoviePilotException("MoviePilot 站点图标读取失败或超过大小限制"); }
    }
}
