namespace Momoka.MoviePilot;

public sealed partial class MoviePilotService
{
    /// <summary>
    /// 热门订阅列表（<c>subscribe/popular</c>）。参数与分页照网页端 <c>SubscribePopularView.vue</c>
    /// （MoviePilot-Frontend 1da0317）：<c>stype</c> 是「电影／电视剧」，每页 30 条，热度读 <c>popularity</c>。
    /// <para>
    /// 去重、分页终止和空页判定都由调用方负责 —— 服务器可能跨页回同一批媒体，网页端也是拿页签名
    /// 判断循环的。这里只把一页原样拆成 <see cref="MoviePilotMedia"/> 并盖上当前连接戳，迟到回话不能被
    /// 别的连接当成自己的结果。
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<MoviePilotMedia>> PopularAsync(
        string type, int page, int count, MoviePilotPopularFilter filter, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(type)) throw new MoviePilotException("热门订阅缺少媒体类型");

        var identity = CaptureIdentity();
        var path = "subscribe/popular?" + filter.Query(type.Trim(), page, count);
        var data = await CallAsync((address, token, client) =>
            client.GetAsync(address, token, path, cancellationToken), cancellationToken, identity).ConfigureAwait(false);
        CheckIdentity(identity, cancellationToken);

        var stamp = TransferConnectionStamp(identity);
        return MoviePilotMediaParser.Parse(data).Select(media => media with { ConnectionStamp = stamp }).ToArray();
    }
}
