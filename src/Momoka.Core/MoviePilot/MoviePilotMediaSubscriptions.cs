namespace Momoka.MoviePilot;

/// <summary>订阅身份必须包含来源、类型、编号、季及剧集组；标题和跨库编号不是取消依据。</summary>
public readonly record struct MoviePilotSubscriptionIdentity(string Source, string Type, string Id, int? Season, string EpisodeGroup)
{
    public static MoviePilotSubscriptionIdentity Of(MoviePilotMedia media, string group) =>
        new((media.MediaSource ?? "").ToLowerInvariant(), media.Type ?? "", media.MediaId ?? "", media.Season, group);
    public static MoviePilotSubscriptionIdentity Of(MoviePilotSubscription subscription) => Of(subscription.Media, subscription.EpisodeGroup);

    internal static bool SameMedia(MoviePilotMedia left, MoviePilotMedia right) =>
        left.CanSubscribe && right.CanSubscribe && string.Equals(left.MediaSource, right.MediaSource, StringComparison.OrdinalIgnoreCase)
        && left.MediaId == right.MediaId && left.Type == right.Type;

    internal static bool Matches(MoviePilotMedia media, string group, MoviePilotSubscription subscription) =>
        SameMedia(media, subscription.Media) && Of(media, group) == Of(subscription);
}

/// <summary>一次读取中同一作品的订阅。搜索允许汇总，选季和写入必须定位到唯一的季与剧集组。</summary>
internal sealed class MoviePilotMediaSubscriptions
{
    private readonly ILookup<MoviePilotSubscriptionIdentity, MoviePilotSubscription> _byIdentity;

    internal MoviePilotMediaSubscriptions(MoviePilotMedia media, IReadOnlyList<MoviePilotSubscription> subscriptions)
    {
        Media = media;
        _byIdentity = ForMedia(media, subscriptions).ToLookup(MoviePilotSubscriptionIdentity.Of);
        RecordCount = _byIdentity.Sum(group => group.Count());
    }

    internal MoviePilotMedia Media { get; }
    internal int RecordCount { get; }

    internal int SeasonCount(string group) => _byIdentity.Count(items => items.Key.EpisodeGroup == group && items.Key.Season is >= 0);

    // 重复只阻断命中的目标。其他组或未显示季有重复记录时，仍可处理当前选择。
    internal MoviePilotSubscription? Find(int? season, string group)
    {
        var matches = _byIdentity[MoviePilotSubscriptionIdentity.Of(Media, group) with { Season = season }];
        if (matches.Count() > 1) throw new MoviePilotException("同一来源、类型、季和剧集组存在多条订阅，请先在 MoviePilot 核对");
        return matches.FirstOrDefault();
    }

    /// <summary>整剧汇总各季，指定季号（含特别篇）跨组汇总。多条命中可标已订阅，但不能直接打开某一条。</summary>
    internal static (bool Subscribed, MoviePilotSubscription? Unique) MatchSearch(MoviePilotMedia media,
        IReadOnlyList<MoviePilotSubscription> subscriptions)
    {
        if (media.Type == "电影")
        {
            var movie = new MoviePilotMediaSubscriptions(media, subscriptions).Find(null, "");
            return (movie is not null, movie);
        }
        var matches = ForMedia(media, subscriptions).Where(item => media.Season is null || item.Media.Season == media.Season).Take(2).ToArray();
        return (matches.Length > 0, matches.Length == 1 ? matches[0] : null);
    }

    /// <summary>回到已打开的订阅时优先保留原编号。原编号消失后，只接受完整身份相同且唯一的替代项。</summary>
    internal static MoviePilotSubscription? ResolveAfterRefresh(MoviePilotSubscription original, IReadOnlyList<MoviePilotSubscription> subscriptions)
    {
        var group = original.EpisodeGroup;
        var matches = subscriptions.Where(item => MoviePilotSubscriptionIdentity.Matches(original.Media, group, item)).ToArray();
        return matches.FirstOrDefault(item => item.Id == original.Id) ?? (matches.Length == 1 ? matches[0] : null);
    }

    internal static bool HasNewSubscription(MoviePilotMedia media, IReadOnlyList<MoviePilotSubscription> subscriptions, IReadOnlySet<int> previousIds) =>
        ForMedia(media, subscriptions).Any(item => !previousIds.Contains(item.Id));

    private static IEnumerable<MoviePilotSubscription> ForMedia(MoviePilotMedia media, IReadOnlyList<MoviePilotSubscription> subscriptions) =>
        subscriptions.Where(item => MoviePilotSubscriptionIdentity.SameMedia(media, item.Media));
}
