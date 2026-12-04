using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Momoka.MoviePilot;

public sealed partial class MoviePilotService
{
    /// <summary>向 MoviePilot 分享服务发布这条电视剧订阅的规则；不是复制媒体网页地址。</summary>
    public async Task ShareSubscriptionAsync(MoviePilotSubscription subscription, string comment, string user, CancellationToken cancellationToken)
    {
        if (!subscription.IsSeries) throw new MoviePilotException("只有电视剧订阅可以分享");
        if (string.IsNullOrWhiteSpace(comment) || string.IsNullOrWhiteSpace(user))
            throw new MoviePilotException("请填写分享说明和分享人");
        var identity = RequireResultConnection(subscription.ConnectionStamp);
        var key = SubscriptionOperationKey(subscription);
        var title = subscription.Media.Title + (subscription.Media.Season is { } season ? $" S{season:D2}" : "");
        var body = new { subscribe_id = subscription.Id, share_title = title, share_comment = comment, share_user = user };
        // 分享只有 POST；405 也不能借用搜索/重置的旧 GET 兼容分支。结果不明与其他订阅写操作共享核对限制。
        await WriteAsync(identity, [key], (address, token, client) =>
            client.MutateAsync(address, token, HttpMethod.Post, "subscribe/share", body, cancellationToken), cancellationToken).ConfigureAwait(false);
        lock (_operationGate) _operations.Remove(key);
    }

    public async Task<MoviePilotSubscriptionActivityPage> SubscriptionActivityAsync(MoviePilotSubscription subscription,
        int? days, string? kind, string? before, CancellationToken cancellationToken, DateOnly? date = null, bool history = false)
    {
        if (days is < 1 or > 365) throw new MoviePilotException("活动时间范围须为1到365天");
        if (days is not null && date is not null) throw new MoviePilotException("活动不能同时按时间范围和指定日期筛选");
        if (kind is not null and not ("created" or "updated" or "status" or "completed" or "refresh" or "search"))
            throw new MoviePilotException("活动类型无效");
        if (before is not null && !MoviePilotSubscriptionActivity.ValidIdentifier(before))
            throw new MoviePilotException("活动分页标识无效，请重新读取");
        var identity = RequireResultConnection(subscription.ConnectionStamp);
        var query = new List<string> { "history=" + (history ? "true" : "false"), "limit=30" };
        if (days is { } period) query.Add("days=" + period.ToString(CultureInfo.InvariantCulture));
        if (date is { } selectedDate)
        {
            var (since, until) = ActivityDateRange(selectedDate, TimeZoneInfo.Local);
            query.Add("since=" + Uri.EscapeDataString(since));
            query.Add("until=" + Uri.EscapeDataString(until));
        }
        if (kind is not null) query.Add("kind=" + kind);
        if (before is not null) query.Add("before=" + before);
        var path = "subscribe/" + subscription.Id.ToString(CultureInfo.InvariantCulture) + "/activity?" + string.Join('&', query);
        var data = await ReadSubscriptionActivityAsync(path, identity, cancellationToken).ConfigureAwait(false);
        return MoviePilotSubscriptionActivityPage.Parse(data);
    }

    internal static (string Since, string Until) ActivityDateRange(DateOnly date, TimeZoneInfo timeZone)
    {
        if (date == DateOnly.MaxValue) throw new MoviePilotException("活动日期无效");
        static DateTimeOffset AtLocalMidnight(DateOnly value, TimeZoneInfo zone)
        {
            var local = value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(local))
            {
                // A few historical zones moved their clocks at midnight. The selected
                // calendar day starts at the first representable instant after that gap.
                var invalid = local;
                var valid = local.AddDays(1);
                while (zone.IsInvalidTime(valid)) valid = valid.AddDays(1);
                while (valid - invalid > TimeSpan.FromTicks(1))
                {
                    var middle = invalid + (valid - invalid) / 2;
                    if (zone.IsInvalidTime(middle)) invalid = middle;
                    else valid = middle;
                }
                local = valid;
            }

            if (zone.IsAmbiguousTime(local))
            {
                // Use the first occurrence of an ambiguous midnight so the range keeps
                // the repeated interval inside the selected local calendar day.
                var offset = zone.GetAmbiguousTimeOffsets(local).Max();
                return new DateTimeOffset(local, offset).ToUniversalTime();
            }

            return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone));
        }

        var since = AtLocalMidnight(date, timeZone);
        var until = AtLocalMidnight(date.AddDays(1), timeZone);
        return (since.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            until.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
    }

    public async Task<MoviePilotSubscriptionActivity> SubscriptionActivityDetailAsync(MoviePilotSubscription subscription,
        string eventId, CancellationToken cancellationToken, bool history = false)
    {
        if (!MoviePilotSubscriptionActivity.ValidIdentifier(eventId)) throw new MoviePilotException("活动事件标识无效");
        var identity = RequireResultConnection(subscription.ConnectionStamp);
        var path = "subscribe/" + subscription.Id.ToString(CultureInfo.InvariantCulture) + "/activity/" + eventId
            + "?history=" + (history ? "true" : "false");
        var data = await ReadSubscriptionActivityAsync(path, identity, cancellationToken).ConfigureAwait(false);
        var activity = MoviePilotSubscriptionActivity.Parse(data);
        if (activity.EventId != eventId) throw new MoviePilotException("活动详情身份不匹配，请重新读取");
        return activity;
    }

    private async Task<JsonElement> ReadSubscriptionActivityAsync(string path, SessionIdentity identity,
        CancellationToken cancellationToken)
    {
        var reply = await CallAsync(async (address, token, client) =>
        {
            try { return (Data: await client.GetAsync(address, token, path, cancellationToken).ConfigureAwait(false), Error: (MoviePilotException?)null); }
            catch (MoviePilotException error) when (error.Status == HttpStatusCode.ServiceUnavailable)
            {
                // Both activity endpoints report a missing repository with 503. Keep the session so the user can retry.
                return (Data: default, Error: error);
            }
        }, cancellationToken, identity).ConfigureAwait(false);
        if (reply.Error is { } error) throw error;
        return reply.Data;
    }
}
