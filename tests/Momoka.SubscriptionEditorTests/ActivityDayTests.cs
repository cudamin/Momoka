using System.Globalization;
using System.Net;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.SubscriptionFixture;

namespace Momoka.Tests;

internal static class ActivityDayTests
{
    private static readonly DateOnly Today = new(2026, 12, 4);
    private static readonly DateOnly Yesterday = Today.AddDays(-1);

    internal static async Task BrowseAsync()
    {
        using var fixture = new SubscriptionFixture();
        fixture.Seed(Subscription(12));
        await fixture.ConnectAsync();
        var subscription = await fixture.ExistingAsync(12);
        var failOnce = true;
        var refresh = false;
        var detailUnavailable = true;
        fixture.Http.Before = (request, _) =>
        {
            if (request.Path == "subscribe/12/activity/initial")
            {
                Check(request.Query.Contains("history=true", StringComparison.Ordinal), "活动详情丢失历史订阅标记");
                return detailUnavailable
                    ? Task.FromResult<HttpResponseMessage?>(FakeMoviePilot.Reply(new { }, HttpStatusCode.ServiceUnavailable))
                    : Task.FromResult<HttpResponseMessage?>(FakeMoviePilot.Reply(new
                    {
                        event_id = "initial",
                        kind = "search",
                        status = "completed",
                        counts = new { },
                        details = new { reason = "搜索完成" }
                    }));
            }
            if (request.Path != "subscribe/12/activity") return Task.FromResult<HttpResponseMessage?>(null);
            var query = Uri.UnescapeDataString(request.Query);
            var today = MoviePilotService.ActivityDateRange(Today, TimeZoneInfo.Local);
            var yesterday = MoviePilotService.ActivityDateRange(Yesterday, TimeZoneInfo.Local);
            Check(query.Contains("history=true", StringComparison.Ordinal)
                && query.Contains("kind=search", StringComparison.Ordinal)
                && !query.Contains("days=", StringComparison.Ordinal), "历史或活动类型过滤未随请求保留");
            if (Matches(query, yesterday))
            {
                if (failOnce)
                {
                    failOnce = false;
                    return Task.FromResult<HttpResponseMessage?>(FakeMoviePilot.Reply(new { }, HttpStatusCode.ServiceUnavailable));
                }
                return Answer(Yesterday, "previous", "previous-next");
            }
            Check(Matches(query, today), "当天查询没有同时保留两个本地日界线");
            if (query.Contains("before=gap-next", StringComparison.Ordinal)) return Answer(Today, "gap", "gap-tail", 10, state: "completed");
            if (query.Contains("before=gap-tail", StringComparison.Ordinal)) return Answer(Today, "initial", "today-next", 9, state: "completed");
            if (query.Contains("before=", StringComparison.Ordinal))
            {
                Check(query.Contains("before=today-next", StringComparison.Ordinal), "日期之间共用了分页游标");
                return Answer(Today, "more", null, 8, state: "completed");
            }
            return refresh ? Answer(Today, "new", "gap-next", 11, state: "completed")
                : Answer(Today, "initial", "today-next", 9, state: "completed", detailsLoaded: false);
        };
        using var browser = new MoviePilotActivityBrowser(fixture.Service, subscription, () => true, history: true);
        await browser.SelectAsync(7, null, "search", Today);
        var current = browser.Days[0];
        var previous = browser.Days[1];
        Check(browser.Days.Count == 7 && current.Expanded && !previous.Expanded, "首次没有按日期分组或默认展开当天");
        Check(current.Items.Single().EventId == "initial" && previous.Items.Count == 0, "首次读取了非当前日期");
        try
        {
            await browser.DetailsAsync(current, current.Items[0]);
            throw new InvalidOperationException("详情 503 未进入错误分支");
        }
        catch (MoviePilotException error) when (error.Status == HttpStatusCode.ServiceUnavailable)
        {
            Check(browser.Live, "活动详情暂时不可用关闭了 MoviePilot 会话");
        }
        detailUnavailable = false;
        Check(await browser.DetailsAsync(current, current.Items[0]) == "搜索完成", "详情 503 后不能重试");
        await browser.ExpandAsync(previous, true);
        Check(previous.Failed is not null && current.Items.Count == 1,
            $"某天失败影响其他日期：失败={previous.Failed}，今天={current.Items.Count}，前天={previous.Items.Count}，查询={string.Join('|', fixture.Http.Requests.Select(r => r.Query))}");
        await browser.RetryAsync(previous);
        Check(previous.Items.Single().EventId == "previous" && previous.MoreCursor == "previous-next", "仅重试失败日期后状态不正确");
        await browser.MoreAsync(current);
        Check(current.MoreCursor is null && current.Items.Count == 2 && previous.MoreCursor == "previous-next", "两日游标没有独立推进");
        var cached = current.Items[0];
        refresh = true;
        await browser.RefreshAsync(Today, quiet: false);
        Check(current.Expanded && previous.Expanded && current.Items.Count == 3 && ReferenceEquals(current.Items[1], cached)
            && current.MoreCursor == "gap-next", "刷新破坏展开状态、原记录或丢失新旧之间页");
        await browser.MoreAsync(current);
        Check(current.Items[1].EventId == "gap" && current.MoreCursor == "gap-tail", "刷新后的间隔页没有接回原记录");
        await browser.MoreAsync(current);
        Check(current.Items.Count == 4 && current.MoreCursor is null, "补齐间隔后重复记录或丢失先前页尾");
        await browser.ExpandAllAsync(false);
        var reads = fixture.Http.Count("GET", "subscribe/12/activity");
        await browser.RefreshAsync(Today, quiet: false);
        Check(fixture.Http.Count("GET", "subscribe/12/activity") == reads + 2 && !current.Expanded && !previous.Expanded,
            "收起全部后手动刷新没有重新读取或破坏了收起状态");
        Check(fixture.Http.Writes == 0, "活动浏览发出写请求");
    }

    internal static async Task CursorCycleAsync()
    {
        using var fixture = new SubscriptionFixture();
        fixture.Seed(Subscription(12));
        await fixture.ConnectAsync();
        var subscription = await fixture.ExistingAsync(12);
        var recover = false;
        fixture.Http.Before = (request, _) =>
        {
            if (request.Path != "subscribe/12/activity") return Task.FromResult<HttpResponseMessage?>(null);
            return request.Query.Contains("before=a", StringComparison.Ordinal) ? Answer(Today, "second", "b", 8)
                : request.Query.Contains("before=b", StringComparison.Ordinal) ? Answer(Today, "third", recover ? null : "a", 7)
                : Answer(Today, "first", "a");
        };
        using var browser = new MoviePilotActivityBrowser(fixture.Service, subscription, () => true, history: false);
        await browser.SelectAsync(7, null, null, Today);
        var day = browser.Days[0];
        await browser.MoreAsync(day);
        await browser.MoreAsync(day);
        Check(day.Failed == MoviePilotActivityBrowser.ReadKind.More && day.Items.Count == 2 && day.MoreCursor == "b",
            "游标循环仍合并了错误分页或无法从出错位置重试");
        recover = true;
        await browser.RetryAsync(day);
        Check(day.Failed is null && day.Items.Count == 3 && day.MoreCursor is null, "修复游标后未能从同一页恢复");
        // The server may have pruned older events between reads. A background refresh
        // must not remove entries that the user has already paged through.
        fixture.Http.Before = (request, _) => request.Path == "subscribe/12/activity"
            ? Answer(Today, "first", null)
            : Task.FromResult<HttpResponseMessage?>(null);
        await browser.RefreshAsync(Today, quiet: true);
        Check(day.Items.Count == 3 && day.MoreCursor is null, "无后续游标的静默刷新清空了已读页");
    }

    internal static async Task SupersededAsync()
    {
        using var fixture = new SubscriptionFixture();
        fixture.Seed(Subscription(12));
        await fixture.ConnectAsync();
        var subscription = await fixture.ExistingAsync(12);
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource<HttpResponseMessage?>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Http.Before = (request, token) =>
        {
            if (request.Path != "subscribe/12/activity") return Task.FromResult<HttpResponseMessage?>(null);
            string query = Uri.UnescapeDataString(request.Query);
            if (query.Contains("kind=search", StringComparison.Ordinal))
            {
                entered.TrySetResult(token);
                return completion.Task;
            }
            // Return data that an older server supplied even though the date was requested.
            return Answer(Today, "must-not-leak", null, support: false);
        };
        using var browser = new MoviePilotActivityBrowser(fixture.Service, subscription, () => true, history: false);
        var opened = browser.SelectAsync(7, null, "search", Today);
        var firstToken = await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await browser.SelectAsync(null, Yesterday, "created", Today);
        Check(firstToken.IsCancellationRequested, "切换过滤没有取消旧查询");
        Check(browser.Notice.Contains("不支持指定日期", StringComparison.Ordinal)
            && browser.Days.Single().Items.Count == 0, "旧服务非精确数据冒充指定日活动");
        completion.SetResult(await Answer(Today, "old", null));
        await opened;
        Check(browser.Days.Single().Items.Count == 0, "旧响应重新填入当前日期");
        browser.Dispose();
        var reads = fixture.Http.Count("GET", "subscribe/12/activity");
        await browser.SelectAsync(7, null, null, Today);
        Check(fixture.Http.Count("GET", "subscribe/12/activity") == reads, "关闭后仍发送活动请求");
    }

    private static bool Matches(string query, (string Since, string Until) bounds) =>
        query.Contains("since=" + bounds.Since, StringComparison.Ordinal) && query.Contains("until=" + bounds.Until, StringComparison.Ordinal);

    private static Task<HttpResponseMessage?> Answer(DateOnly day, string id, string? next, int hour = 9, bool support = true,
        string state = "running", bool detailsLoaded = true) =>
        Task.FromResult<HttpResponseMessage?>(FakeMoviePilot.Reply(new
        {
            items = new[] { new
            {
                event_id = id, kind = "search", status = state,
                started_at = new DateTimeOffset(day.ToDateTime(new TimeOnly(hour, 0))).ToString("O", CultureInfo.InvariantCulture),
                counts = new { }, details = new { }, details_loaded = detailsLoaded
            } },
            next_cursor = next,
            supports_date_filter = support
        }));

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
