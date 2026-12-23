namespace Momoka.MoviePilot;

public sealed partial class MoviePilotService
{
    /// <summary>
    /// 网页端「选择订阅季」在打开时读取的公开默认电视剧订阅模式。未设置时服务端给 <c>value:null</c>，按普通订阅；
    /// 旧服务器没有这个公开入口时由调用方回退，不阻断季选择。
    /// </summary>
    public async Task<MoviePilotSubscribeMode> DefaultTvSubscribeModeAsync(MoviePilotMedia media, CancellationToken cancellationToken)
    {
        var identity = RequireResultConnection(media.ConnectionStamp);
        var data = await GetAsync(identity, "system/setting/public/DefaultTvSubscribeConfig", cancellationToken).ConfigureAwait(false);
        return MoviePilotSubscriptionPlan.DefaultMode(data);
    }

    /// <summary>电影按钮直接执行一个已确定方向的新增或取消；重复点击不会被解释成反向操作。</summary>
    public Task ApplyMovieSubscriptionAsync(MoviePilotMedia media, MoviePilotSubscription? existing, CancellationToken cancellationToken)
    {
        if (media.Type != "电影") throw new MoviePilotOperationBlockedException("电视剧必须先选择订阅季");
        var target = media with { Season = null };
        var change = new MoviePilotSubscribeChange(existing is null ? MoviePilotSubscribeChangeKind.Add : MoviePilotSubscribeChangeKind.Delete,
            target, "", MoviePilotSubscribeMode.Normal, existing);
        return ApplySubscriptionChangeAsync(change, cancellationToken);
    }

    /// <summary>按完整身份防重，写前重读，写后核实。失败不重放已完成季，也不把回执当服务器现状。</summary>
    public async Task ApplySubscriptionChangeAsync(MoviePilotSubscribeChange change, CancellationToken cancellationToken)
    {
        MoviePilotSubscriptionPlan.Validate(change);
        var identity = RequireResultConnection(change.Media.ConnectionStamp);
        if (change.Original is { } input && !IsCurrentSubscription(input))
            throw new MoviePilotOperationBlockedException("订阅来自旧连接，请重新读取");
        await _writes.ApplySubscriptionAsync(identity, change, cancellationToken).ConfigureAwait(false);
    }

    private async Task<MoviePilotSubscription?> ReadSubscriptionTargetAsync(SessionIdentity identity,
        MoviePilotSubscribeChange change, CancellationToken cancellationToken)
    {
        var subscriptions = await SubscriptionsAsync(cancellationToken).ConfigureAwait(false);
        CheckIdentity(identity, cancellationToken);
        if (!Available) throw new MoviePilotOperationBlockedException("MoviePilot 连接不可用，未发送订阅操作");
        var current = MoviePilotSubscriptionPlan.Find(change.Media, change.EpisodeGroup, subscriptions);
        if (change.Kind == MoviePilotSubscribeChangeKind.Add)
        {
            if (current is not null && MoviePilotSubscriptionPlan.Mode(current) != change.Mode)
                throw new MoviePilotOperationBlockedException("服务器上已存在不同模式的订阅，请重新读取后再修改");
            return current;
        }

        var original = change.Original!;
        if (current is null || current.Id != original.Id || MoviePilotSubscriptionPlan.Mode(current) != MoviePilotSubscriptionPlan.Mode(original))
            throw new MoviePilotOperationBlockedException("服务器上的订阅已改变，请重新读取，未修改或取消其他订阅");
        current = await SubscriptionAsync(original, cancellationToken).ConfigureAwait(false);
        if (!MoviePilotSubscriptionPlan.Matches(change.Media, change.EpisodeGroup, current)
            || MoviePilotSubscriptionPlan.Mode(current) != MoviePilotSubscriptionPlan.Mode(original))
            throw new MoviePilotOperationBlockedException("服务器上的订阅身份或模式已改变，请重新读取");
        CheckIdentity(identity, cancellationToken);
        if (!Available) throw new MoviePilotOperationBlockedException("MoviePilot 连接不可用，未发送订阅操作");
        return current;
    }

    private async Task<JsonElement> SendSubscriptionChangeAsync(SessionIdentity identity, MoviePilotSubscribeChange change,
        MoviePilotSubscription? current, CancellationToken cancellationToken)
    {
        if (change.Kind == MoviePilotSubscribeChangeKind.Add)
            return await _writes.SubmitAsync(identity, [SubscribeKey(change.Media, change.EpisodeGroup)], (address, token, client) =>
                client.PostAsync(address, token, "subscribe/", MoviePilotSubscriptionPlan.Body(change), cancellationToken), cancellationToken).ConfigureAwait(false);
        if (change.Kind == MoviePilotSubscribeChangeKind.Delete)
        {
            await ManageSubscriptionAsync(current!, MoviePilotSubscriptionAction.Delete, cancellationToken).ConfigureAwait(false);
            return default;
        }
        return await MutateSubscriptionAsync(current!, HttpMethod.Put, "subscribe/", MoviePilotSubscriptionPlan.Body(change), cancellationToken).ConfigureAwait(false);
    }

    private async Task VerifySubscriptionChangeAsync(MoviePilotSubscribeChange change, MoviePilotSubscription? current,
        JsonElement receipt, CancellationToken cancellationToken)
    {
        if (change.Kind == MoviePilotSubscribeChangeKind.Delete)
        {
            var subscriptions = await SubscriptionsAsync(cancellationToken).ConfigureAwait(false);
            if (subscriptions.Any(item => item.Id == current!.Id || MoviePilotSubscriptionPlan.Matches(change.Media, change.EpisodeGroup, item)))
                throw new MoviePilotException("取消请求已提交，但服务器仍存在此订阅，请先核对，未继续取消其他记录");
            return;
        }
        if (change.Kind == MoviePilotSubscribeChangeKind.Add)
        {
            var id = MoviePilotSubscription.Number(receipt, "id");
            if (id is not > 0) throw new MoviePilotException("订阅已提交，但服务器未返回订阅编号，请刷新核对");
            current = new MoviePilotSubscription
            {
                Id = id.Value,
                Media = change.Media,
                Data = receipt,
                ConnectionStamp = change.Media.ConnectionStamp
            };
        }
        var saved = await SubscriptionAsync(current!, cancellationToken).ConfigureAwait(false);
        if (!MoviePilotSubscriptionPlan.Matches(change.Media, change.EpisodeGroup, saved) || MoviePilotSubscriptionPlan.Mode(saved) != change.Mode)
            throw new MoviePilotException("服务器返回的订阅与所选来源、类型、季、剧集组或模式不同，请刷新核对");
    }
}
