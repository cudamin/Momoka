using System.Globalization;
using System.Text.Json;

namespace Momoka.MoviePilot;

/// <summary>MoviePilot 已完成或归档订阅的只读历史查询。</summary>
public sealed record MoviePilotSubscriptionHistoryPage(
    IReadOnlyList<MoviePilotSubscription> Items, int Page, int PageSize, int? Total)
{
    public bool HasMore => Items.Count == PageSize && (Total is null || (long)Page * PageSize < Total.Value);
}

public sealed partial class MoviePilotService
{
    public async Task<MoviePilotSubscriptionHistoryPage> SubscriptionHistoryAsync(
        string mediaType, int page, int count, CancellationToken cancellationToken)
    {
        if (mediaType is not ("电影" or "电视剧")) throw new MoviePilotException("订阅历史类型无效");
        if (page is < 1 or > 100_000) throw new MoviePilotException("订阅历史页码无效");
        if (count is < 1 or > 100) throw new MoviePilotException("订阅历史每页条数无效");

        var identity = CaptureIdentity();
        var path = "subscribe/history/" + Uri.EscapeDataString(mediaType)
            + "?page=" + page.ToString(CultureInfo.InvariantCulture)
            + "&count=" + count.ToString(CultureInfo.InvariantCulture);
        var result = await CallAsync((address, token, client) =>
            client.GetCollectionAsync(address, token, path, cancellationToken), cancellationToken, identity).ConfigureAwait(false);
        if (result.Data.ValueKind != JsonValueKind.Array)
            throw new MoviePilotException("MoviePilot 订阅历史格式不正确，请刷新重试");

        var stamp = TransferConnectionStamp(identity);
        var items = MoviePilotSubscription.ParseList(result.Data).Select(item => item with
        {
            ConnectionStamp = stamp,
            Media = item.Media with { ConnectionStamp = stamp }
        }).ToArray();
        return new MoviePilotSubscriptionHistoryPage(items, page, count, result.Total);
    }

    /// <summary>删除一条完成/归档历史。此接口不会取消当前订阅。</summary>
    public async Task DeleteSubscriptionHistoryAsync(MoviePilotSubscription history, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (history.Id <= 0) throw new MoviePilotException("订阅历史编号无效");
        var identity = RequireResultConnection(history.ConnectionStamp);
        var key = OperationKey(history.ConnectionStamp, "subscription-history-delete", history.Id.ToString(CultureInfo.InvariantCulture));
        await WriteAsync(identity, [key],
            async (address, token, client) =>
            {
                var receipt = await client.MutateAsync(address, token, HttpMethod.Delete,
                    "subscribe/history/" + history.Id.ToString(CultureInfo.InvariantCulture), null, cancellationToken).ConfigureAwait(false);
                if (receipt.ValueKind != JsonValueKind.Object || !receipt.TryGetProperty("status", out var status)
                    || status.ValueKind != JsonValueKind.String || status.GetString() != "deleted")
                    throw new MoviePilotException("MoviePilot 没有确认删除订阅历史，请先核对服务端");
                return receipt;
            }, cancellationToken).ConfigureAwait(false);
        lock (_operationGate) _operations.Remove(key);
    }
}
