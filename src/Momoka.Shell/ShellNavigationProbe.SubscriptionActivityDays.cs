using System.Globalization;
using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.MoviePilot;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotSubscriptionActivityDaysAsync()
    {
        using var server = new SubscriptionProbeServer();
        var (settings, service) = SubscriptionService(server);
        using var connection = service;
        var view = new MoviePilotSubscriptionsView();
        _root.Children.Add(view);
        var today = DateOnly.FromDateTime(DateTime.Today);
        var yesterday = today.AddDays(-1);
        var older = today.AddDays(-2);
        var reads = new List<(DateOnly Date, string? Cursor)>();
        var failure = true;
        var refreshed = false;
        server.ActivityReply = (request, _) =>
        {
            string? since = Query(request, "since");
            string? until = Query(request, "until");
            string? before = Query(request, "before");
            var day = DateOnly.FromDateTime(DateTimeOffset.Parse(since!, CultureInfo.InvariantCulture).LocalDateTime);
            var bounds = MoviePilotService.ActivityDateRange(day, TimeZoneInfo.Local);
            Require(since == bounds.Since && until == bounds.Until
                && Query(request, "days") is null, "日组请求没有使用独立本地日界线");
            reads.Add((day, before));
            if (day == older && failure)
            {
                failure = false;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }
            string suffix = day == today ? "today" : day == yesterday ? "yesterday" : "other";
            int page = before is not null ? 2 : 1;
            if (before is not null) Require(before == suffix + "-next", "日组误用其他日期游标");
            var events = day >= yesterday
                ? new[] { ActivityFixture(day, suffix + "-" + page, page == 1 ? 8 : 6) }.ToList()
                : [];
            if (day == today && refreshed && before is null) events.Insert(0, ActivityFixture(day, "new-event", 9));
            return Task.FromResult(Json(new
            {
                items = events,
                next_cursor = day >= yesterday && page == 1 ? suffix + "-next" : null,
                supports_date_filter = true
            }));
        };

        ContentDialog? dialog = null;
        try
        {
            ResizeInspect(760, 900);
            view.Attach(service, _ => { });
            await UntilAsync(() => view.ViewModel.IsReady && view.ViewModel.Series.Count == 2);
            await LayoutAsync(view);
            MoviePilotSubscriptionPoster? poster = null;
            await UntilAsync(() => (poster = Descendants(view).OfType<MoviePilotSubscriptionPoster>()
                .SingleOrDefault(item => item.Card?.Subscription.Id == 4)) is not null);
            poster!.SetHovered(true);
            await LayoutAsync(poster);
            InvokeSubscriptionButton(Get<Button>(poster, "SubscriptionMore"));
            MenuFlyoutItem? activity = null;
            await UntilAsync(() => (activity = VisualTreeHelper.GetOpenPopupsForXamlRoot(view.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>()
                .FirstOrDefault(item => AutomationProperties.GetAutomationId(item) == "Subscription订阅活动")) is not null);
            new MenuFlyoutItemAutomationPeer(activity!).Invoke();
            await UntilAsync(() => (dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(view.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>().FirstOrDefault()) is not null);
            Expander Group(DateOnly date) => ActivityControl<Expander>(dialog!, "SubscriptionActivityDay_" + date.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            Button Action(DependencyObject parent, string id) => ActivityControl<Button>(parent, id);
            int Count(DependencyObject parent) => Descendants(parent).OfType<Expander>().Count(element =>
                AutomationProperties.GetAutomationId(element) == "SubscriptionActivityRow");

            await UntilAsync(() => reads.Count == 1 && Count(dialog!) == 1);
            Require(reads.Single().Date == today, "首次打开抓取了其他日期");
            var first = Group(today);
            var second = Group(yesterday);
            Require(first.IsExpanded && !second.IsExpanded, "日期组没有默认只展开今天");
            ToggleActivityExpander(second, true);
            await UntilAsync(() => Count(second) == 1);
            InvokeSubscriptionButton(Action(second, "SubscriptionActivityMore"));
            await UntilAsync(() => Count(second) == 2);
            InvokeSubscriptionButton(Action(first, "SubscriptionActivityMore"));
            await UntilAsync(() => Count(first) == 2);

            ToggleActivityExpander(Group(older), true);
            await UntilAsync(() => FindActivityControl<Button>(Group(older), "SubscriptionActivityRetryDay")?.Visibility == Visibility.Visible);
            Require(Count(first) == 2 && Count(second) == 2, "单日失败清空了其他日期");
            InvokeSubscriptionButton(Action(Group(older), "SubscriptionActivityRetryDay"));
            await UntilAsync(() => reads.Count(read => read.Date == older) == 2
                && FindActivityControl<Button>(Group(older), "SubscriptionActivityRetryDay")?.Visibility == Visibility.Collapsed);

            InvokeSubscriptionButton(Action(dialog!, "SubscriptionActivityExpandAll"));
            await UntilAsync(() => reads.Select(read => read.Date).Distinct().Count() == 7);
            InvokeSubscriptionButton(Action(dialog!, "SubscriptionActivityCollapseAll"));
            await UntilAsync(() => !first.IsExpanded && !second.IsExpanded);
            ToggleActivityExpander(first, true);
            var row = ActivityControl<Expander>(first, "SubscriptionActivityRow");
            ToggleActivityExpander(row, true);
            await LayoutAsync(dialog!);
            refreshed = true;
            await UntilAsync(() => Count(first) == 3, 720);
            Require(row.IsExpanded && !second.IsExpanded && Count(first) == 3, "静默刷新重置展开状态或已加载页");
            await SaveProbeScreenAsync("mp-subscription-activity-days-screen.png", PopupContaining(dialog!));

            settings.MoviePilot.Username = "another-anonymous-user";
            await UntilAsync(() => !VisualTreeHelper.GetOpenPopupsForXamlRoot(view.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).Contains(dialog!));
            Require(server.Writes.Count == 0, "浏览订阅活动提交了服务器写入");
        }
        finally
        {
            dialog?.Hide();
            view.Release();
            _root.Children.Remove(view);
            ResizeInspect(1420, 980);
        }
    }

    private static T ActivityControl<T>(DependencyObject root, string id) where T : DependencyObject =>
        Descendants(root).OfType<T>().First(element => AutomationProperties.GetAutomationId(element) == id);

    private static T? FindActivityControl<T>(DependencyObject root, string id) where T : DependencyObject =>
        Descendants(root).OfType<T>().FirstOrDefault(element => AutomationProperties.GetAutomationId(element) == id);

    private static void ToggleActivityExpander(Expander expander, bool expand)
    {
        var pattern = (IExpandCollapseProvider)FrameworkElementAutomationPeer.CreatePeerForElement(expander)
            .GetPattern(PatternInterface.ExpandCollapse);
        if (expand) pattern.Expand();
        else pattern.Collapse();
    }

    private static object ActivityFixture(DateOnly day, string id, int hour) => new
    {
        event_id = id,
        kind = "search",
        source = "manual",
        status = "completed",
        started_at = new DateTimeOffset(day.ToDateTime(new TimeOnly(hour, 0))).ToString("O", CultureInfo.InvariantCulture),
        counts = new { requested_sites = 2, sites = 2 },
        details = new { reason = id },
        details_loaded = true
    };
}
