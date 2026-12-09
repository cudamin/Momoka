using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Momoka.Danmaku;

public sealed partial class DandanPlayClient
{
    /// <summary>
    /// danmu_api 的 /api/v2/match：用片名、年份和集号获取候选，由调用方核对作品、季集和年份。
    /// 只走用户自部署的来源，不签名，也不跟随跳转。
    /// </summary>
    public async Task<DandanPlaySearchResult> MatchAsync(string fileName, CancellationToken cancellationToken = default)
    {
        fileName = (fileName ?? "").Trim();
        if (fileName.Length is < 2 or > 200 || fileName.Any(char.IsControl))
            throw new DandanPlayException("自动匹配需要一个 2～200 字的片名。");

        using var operation = BeginOperation(cancellationToken);
        cancellationToken = operation.Token;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var entered = false;
        try
        {
            await _requests.WaitAsync(deadline.Token).ConfigureAwait(false);
            entered = true;
            var connection = await ResolveAsync(DanmakuSource.DanmuApi, deadline.Token).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(connection.BaseUri, "api/v2/match"));
            request.Headers.Accept.ParseAdd("application/json");
            request.Content = new StringContent(JsonSerializer.Serialize(new { fileName }), Encoding.UTF8, "application/json");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .ConfigureAwait(false);
            if (IsRedirect(response.StatusCode)) throw new DandanPlayException("danmu_api 返回了跳转，已阻止。");
            if (!response.IsSuccessStatusCode) throw Failure(connection, response);
            var bytes = await ReadBoundedAsync(response.Content, deadline.Token).ConfigureAwait(false);
            return ParseMatch(bytes);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DandanPlayException("danmu_api 自动匹配超时，请手动搜索。", DandanPlayErrorKind.Timeout);
        }
        catch (HttpRequestException)
        {
            throw new DandanPlayException("无法连接 danmu_api，请检查地址与网络。", DandanPlayErrorKind.Network);
        }
        catch (IOException)
        {
            throw new DandanPlayException("读取 danmu_api 自动匹配结果失败，请稍后重试。", DandanPlayErrorKind.Network);
        }
        finally { if (entered) _requests.Release(); }
    }

    private static DandanPlaySearchResult ParseMatch(byte[] bytes)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(bytes); }
        catch (JsonException) { throw new DandanPlayException("danmu_api 返回了无法识别的自动匹配结果。"); }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False
                || root.TryGetProperty("errorCode", out var code)
                    && (code.ValueKind != JsonValueKind.Number || !code.TryGetInt32(out var number) || number != 0))
                throw new DandanPlayException("danmu_api 拒绝了自动匹配请求。");
            if (!root.TryGetProperty("isMatched", out var matched) || matched.ValueKind != JsonValueKind.True
                || !root.TryGetProperty("matches", out var matches) || matches.ValueKind != JsonValueKind.Array)
                return DandanPlaySearchResult.Empty;
            var results = new List<DandanPlayEpisode>();
            var hasMore = root.TryGetProperty("hasMore", out var more) && more.ValueKind == JsonValueKind.True;
            foreach (var match in matches.EnumerateArray())
            {
                if (match.ValueKind != JsonValueKind.Object
                    || !match.TryGetProperty("episodeId", out var id) || id.ValueKind != JsonValueKind.Number
                    || !id.TryGetInt64(out var episodeId) || episodeId <= 0) continue;
                var animeTitle = Text(match, "animeTitle");
                if (animeTitle.Length == 0) continue;
                if (results.Count == 1000) return new(results, true);
                results.Add(new(episodeId, animeTitle, Text(match, "episodeTitle")));
            }
            return new(results, hasMore);
        }
    }
}
