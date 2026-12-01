using System.Globalization;
using System.Text.Json;

namespace Momoka.MoviePilot;

public sealed partial class MoviePilotClient
{
    internal sealed record MoviePilotCollectionReply(JsonElement Data, int? Total);

    /// <summary>读取分页集合并保留上游提供的精确总数响应头。</summary>
    internal async Task<MoviePilotCollectionReply> GetCollectionAsync(Uri apiBase, string token, string path,
        CancellationToken cancellationToken)
    {
        var url = MoviePilotAddress.Combine(apiBase, "api/v1/" + path.TrimStart('/'));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        var reply = await ReadReplyAsync(response, cancellationToken).ConfigureAwait(false);
        if (!response.Headers.TryGetValues("X-Total-Count", out var values)
            || !int.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            || parsed < 0)
            throw new MoviePilotException("MoviePilot 订阅历史总数格式不正确，请刷新重试");
        if (!reply.Success) throw new MoviePilotException(MoviePilotReply.Rejected);
        return new(reply.Data, parsed);
    }
}
