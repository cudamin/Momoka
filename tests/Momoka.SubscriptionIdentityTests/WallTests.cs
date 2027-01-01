using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;

namespace Momoka.SubscriptionWallFixture;

/// <summary>
/// 订阅墙视图模型的离线验收：真实 <see cref="MoviePilotSubscriptionsViewModel"/>（含 Wall 分部）＋真实
/// <see cref="MoviePilotService"/>，只把 HTTP 换成假处理器。覆盖筛选排序、排序偏好落盘、拖拽回滚、批量操作、
/// 订阅维护、执行横幅与轮询节拍。WinUI 类型用 Boundaries.cs 里的惰性桩。
/// </summary>
internal static class WallTests
{
    internal static async Task<int> RunAsync(List<string> failures)
    {
        Func<List<string>, Task>[] cases =
        [
            errors => RunSynchronously(CardUpdatedLanguage, errors),
            PosterRequests,
            FilterAndSort,
            SortPreference,
            OrderSaveRestore,
            BatchSelection,
            BatchOperations,
            errors => RunSynchronously(SubscriptionSummaryLanguage, errors),
            errors => RunSynchronously(SubscriptionSummaryLifetime, errors),
            Maintenance,
            MaintenanceAfterReattach,
            ExecutionBanner,
            Polling,
            FullListRefreshGate,
            errors => RunSynchronously(CardExecution, errors),
            errors => RunSynchronously(CardLanguage, errors),
            errors => RunSynchronously(CardYearAboveTitle, errors),
            ListFailure
        ];
        foreach (var run in cases)
            await run(failures);
        return cases.Length;

        static Task RunSynchronously(Action<List<string>> run, List<string> errors)
        {
            run(errors);
            return Task.CompletedTask;
        }
    }

    private static async Task PosterRequests(List<string> failures)
    {
        using var wall = new WallHarness(HomeLayout.MoviePilotSeries);
        wall.Handler.Subscriptions = [Sub(1, "海报", "电视剧", "R")];
        await wall.Vm.ReloadAsync();
        var item = wall.Vm.Wall.Single().Subscription;
        MoviePilotSubscription WithPoster(string url) => item with { Media = item.Media with { PosterUrl = url } };
        var card = new MoviePilotSubscriptionCard(item);
        var requests = new List<(string Url, CancellationToken Token)>();
        var first = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        card.BindImages((url, token) =>
        {
            requests.Add((url, token));
            return url == "https://wall.invalid/a%20b.png" ? first.Task : Task.FromResult(Array.Empty<byte>());
        });
        foreach (var invalid in new[] { "", "relative.png", "file:///poster.png", "ftp://wall.invalid/poster" })
        {
            card.Update(WithPoster(invalid));
            if (MoviePilotSubscriptionPresentation.PosterUrl(card.Subscription) is not null)
                failures.Add("poster: preview accepted an invalid source");
            await card.LoadPosterAsync(wall.Service);
        }
        if (requests.Count != 0) failures.Add("poster: wall requested an invalid source");
        card.Update(WithPoster("HTTPS://WALL.invalid:443/a b.png"));
        var loading = card.LoadPosterAsync(wall.Service);
        var repeated = card.LoadPosterAsync(wall.Service);
        card.Update(WithPoster("http://wall.invalid/replacement.png"));
        var replacement = card.LoadPosterAsync(wall.Service);
        first.SetResult([]);
        await Task.WhenAll(loading, repeated, replacement);
        if (requests.Count != 2 || requests[0].Url != "https://wall.invalid/a%20b.png" || !requests[0].Token.IsCancellationRequested
            || requests[1].Url != "http://wall.invalid/replacement.png" || requests[1].Token.IsCancellationRequested)
            failures.Add("poster: expected one normalized request per address and cancellation of the old one");
        wall.Settings.MoviePilot.Username = "other";
        await card.LoadPosterAsync(wall.Service);
        if (requests.Count != 2) failures.Add("poster: stale subscription requested an image");
    }

    private static void CardUpdatedLanguage(List<string> failures)
    {
        var original = UiText.Language;
        try
        {
            var now = new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.FromHours(8));
            var card = new MoviePilotSubscriptionCard(Parse(Sub(1, "搜索", "电视剧", "R")));
            foreach (var (seconds, chinese, english) in new[]
            {
                (-25, "几秒前", "Seconds ago"), (25, "几秒内", "In seconds"),
                (-60, "1分钟前", "1 min ago"), (180, "3分钟内", "In 3 min"),
                (-3600, "1小时前", "1 hr ago"), (7200, "2小时内", "In 2 hr"),
                (86400, "1天内", "In 1 d"), (-348 * 86400, "348天前", "348 d ago")
            })
            {
                // 固定时钟核对旧的两参入口。卡片走真实时钟，取远离阈值的样本。
                if (MoviePilotSubscriptionPresentation.Updated(Stamp(now.AddSeconds(seconds)), now) != chinese)
                    failures.Add("update: default output changed for " + seconds);
                card.Update(Parse(Sub(1, "搜索", "电视剧", "R", lastUpdate: Stamp(DateTimeOffset.UtcNow.AddSeconds(seconds)))));
                UiText.Language = UiLanguages.English;
                if (card.UpdatedText != english) failures.Add("update: expected " + english + ", got " + card.UpdatedText);
                UiText.Language = UiLanguages.Chinese;
                if (card.UpdatedText != chinese) failures.Add("update: Chinese changed for " + seconds);
            }
            foreach (var (seconds, expected) in new[]
            {
                (44, "几秒前"), (45, "1分钟前"), (89, "1分钟前"), (90, "2分钟前"),
                (2669, "44分钟前"), (2670, "1小时前"), (5369, "1小时前"), (5370, "1小时前"),
                (5399, "1小时前"), (5400, "2小时前"), (77399, "21小时前"), (77400, "1天前"),
                (127799, "1天前"), (127800, "1天前"), (129599, "1天前"), (129600, "2天前")
            })
            {
                if (MoviePilotSubscriptionPresentation.Updated(Stamp(now.AddSeconds(-seconds)), now) != expected
                    || MoviePilotSubscriptionPresentation.Updated(Stamp(now.AddSeconds(seconds)), now) != expected[..^1] + "内")
                    failures.Add("update: time threshold changed for " + seconds);
            }
            UiText.Language = UiLanguages.English;
            foreach (var value in new[] { "", "搜索" })
            {
                card.Update(Parse(Sub(1, "搜索", "电影", "R", lastUpdate: value)));
                if (card.UpdatedText != "" || card.UpdatedVisibility != Microsoft.UI.Xaml.Visibility.Collapsed)
                    failures.Add("update: invalid update became visible");
            }
        }
        finally { UiText.Language = original; }

        static string Stamp(DateTimeOffset time) => time.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task FilterAndSort(List<string> failures)
    {
        using var wall = new WallHarness(HomeLayout.MoviePilotSeries);
        wall.Handler.Subscriptions =
        [
            Sub(1, "Alpha", "电视剧", "R", total: 10, lack: 0, completed: 10, date: "2026-11-01T00:00:00"),
            Sub(2, "Beta", "电视剧", "S", date: "2026-11-03T00:00:00"),
            Sub(3, "Gamma", "电视剧", "P", date: "2026-11-02T00:00:00")
        ];
        await wall.Vm.ReloadAsync();
        if (wall.Vm.Wall.Count != 3) failures.Add($"filter: expected 3 wall cards, got {wall.Vm.Wall.Count}");
        if (!ReferenceEquals(wall.Vm.Wall[0], wall.Vm.Series.First(card => card.Subscription.Id == wall.Vm.Wall[0].Subscription.Id)))
            failures.Add("filter: wall did not reuse the series card instance");

        wall.Vm.SelectWallFilter(MoviePilotSubscriptionWallFilter.Paused);
        if (!wall.Vm.Wall.Select(card => card.Subscription.Id).SequenceEqual(new[] { 2 }))
            failures.Add("filter: paused filter did not isolate Beta");
        wall.Vm.SelectWallFilter(MoviePilotSubscriptionWallFilter.Completed);
        if (!wall.Vm.Wall.Select(card => card.Subscription.Id).SequenceEqual(new[] { 1 }))
            failures.Add("filter: completed filter did not isolate Alpha");
        wall.Vm.SelectWallFilter(MoviePilotSubscriptionWallFilter.Pending);
        if (!wall.Vm.Wall.Select(card => card.Subscription.Id).SequenceEqual(new[] { 3 }))
            failures.Add("filter: pending filter did not isolate Gamma");
        wall.Vm.SelectWallFilter(MoviePilotSubscriptionWallFilter.All);

        var changes = new List<string>();
        wall.Vm.PropertyChanged += Record;
        wall.Vm.WallKeyword = "alp";
        wall.Vm.PropertyChanged -= Record;
        if (!changes.SequenceEqual(new[]
        {
            "WallVisibleBatch", "WallBatchVisibility", "WallBatchLabel", "WallBatchTone", "WallBatchProgressText",
            "WallBatchProgress", "WallBatchIndeterminate", "WallBatchCanCancel", "WallBatchCanDismiss",
            "WallCount", "WallVisibility", "WallEmptyVisibility", "WallEmptyTitle", "WallEmptyDescription",
            "EffectiveWallSort", "CanWallSort", "CanWallDrag", "WallSortLabel", "WallFilterLabel", "WallMixed",
            "WallMaintainVisibility", "WallSortModeVisibility", "WallSelectedCount", "IsWallAllSelected",
            "WallBatchSummary", "WallBatchBannerVisibility", "CanWallBatchOperate", "WallKeyword"
        })) failures.Add("filter: notification order changed: " + string.Join(", ", changes));
        void Record(object? sender, System.ComponentModel.PropertyChangedEventArgs args) => changes.Add(args.PropertyName ?? "");
        if (!wall.Vm.Wall.Select(card => card.Subscription.Id).SequenceEqual(new[] { 1 }))
            failures.Add("filter: keyword did not match case-insensitively");
        wall.Vm.WallKeyword = "";

        wall.Vm.SelectWallSort(MoviePilotSubscriptionSort.AddTime);
        if (!wall.Vm.Wall.Select(card => card.Subscription.Id).SequenceEqual(new[] { 2, 3, 1 }))
            failures.Add("sort: add-time descending order wrong");
        if (wall.Vm.WallEmptyVisibility != Microsoft.UI.Xaml.Visibility.Collapsed)
            failures.Add("filter: non-empty wall showed empty state");
    }

    private static async Task SortPreference(List<string> failures)
    {
        using var wall = new WallHarness(HomeLayout.MoviePilotSeries);
        wall.Handler.Subscriptions = [Sub(1, "Alpha", "电视剧", "R")];
        await wall.Vm.ReloadAsync();
        if (wall.Vm.WallSortChoice != MoviePilotSubscriptionSort.AddTime)
            failures.Add("sortpref: empty order did not default to add-time");
        if (wall.Settings.MoviePilot.SubscriptionSorts.GetValueOrDefault("电视剧") != "date")
            failures.Add("sortpref: default sort was not persisted");

        wall.Vm.SelectWallSort(MoviePilotSubscriptionSort.LastUpdate);
        if (wall.Settings.MoviePilot.SubscriptionSorts.GetValueOrDefault("电视剧") != "last_update")
            failures.Add("sortpref: explicit choice was not persisted");
        if (wall.Vm.WallSortLabel != "最后更新时间") failures.Add("sortpref: sort label wrong");

        // 再附加（离页又回来）复位墙状态，但不能抹掉设置文件里已存的排序偏好。
        wall.Vm.Attach(wall.Service);
        if (wall.Settings.MoviePilot.SubscriptionSorts.GetValueOrDefault("电视剧") != "last_update")
            failures.Add("sortpref: re-attach wiped the persisted sort");

        using var movie = new WallHarness(HomeLayout.MoviePilotMovies);
        movie.Handler.Subscriptions = [Sub(9, "Movie", "电影", "R")];
        await movie.Vm.ReloadAsync();
        movie.Vm.SelectWallSort(MoviePilotSubscriptionSort.LackEpisode);
        if (movie.Vm.EffectiveWallSort == MoviePilotSubscriptionSort.LackEpisode)
            failures.Add("sortpref: movie accepted lack-episode sort");
        if (movie.Vm.WallSortOptions.Contains(MoviePilotSubscriptionSort.LackEpisode))
            failures.Add("sortpref: movie sort options included lack-episode");

        using var custom = new WallHarness(HomeLayout.MoviePilotSeries);
        custom.Handler.Subscriptions = [Sub(1, "Alpha", "电视剧", "R"), Sub(2, "Beta", "电视剧", "R")];
        custom.Handler.Order = new object[] { new { id = 2 }, new { id = 1 } };
        await custom.Vm.ReloadAsync();
        if (custom.Vm.WallSortChoice != MoviePilotSubscriptionSort.Custom)
            failures.Add("sortpref: stored custom order did not default to custom");
        if (!custom.Vm.Wall.Select(card => card.Subscription.Id).SequenceEqual(new[] { 2, 1 }))
            failures.Add("sortpref: custom order not applied to wall");

        // 顺序读取失败按空表兜底，列表照常立起来。
        using var broken = new WallHarness(HomeLayout.MoviePilotSeries);
        broken.Handler.Subscriptions = [Sub(1, "Alpha", "电视剧", "R")];
        broken.Handler.FailOrderLoad = true;
        await broken.Vm.ReloadAsync();
        if (broken.Vm.Wall.Count != 1 || broken.Vm.WallSortChoice != MoviePilotSubscriptionSort.AddTime)
            failures.Add("sortpref: order load failure did not fall back to add-time");
    }

    private static async Task OrderSaveRestore(List<string> failures)
    {
        using var wall = new WallHarness(HomeLayout.MoviePilotSeries);
        wall.Handler.Subscriptions =
        [
            Sub(1, "Alpha", "电视剧", "R", date: "2026-11-01T00:00:00"),
            Sub(2, "Beta", "电视剧", "R", date: "2026-11-02T00:00:00"),
            Sub(3, "Gamma", "电视剧", "R", date: "2026-11-03T00:00:00")
        ];
        wall.Handler.Order = new object[] { new { id = 1 }, new { id = 2 }, new { id = 3 } };
        await wall.Vm.ReloadAsync();
        wall.Vm.ToggleWallSortMode();
        if (!wall.Vm.WallSortMode || !wall.Vm.CanWallDrag) failures.Add("order: sort mode did not enable drag");
        if (wall.Vm.WallBatchMode) failures.Add("order: sort mode left batch mode on");

        // 拖拽：把 Gamma 移到最前，落盘。
        wall.Vm.Wall.Move(2, 0);
        await wall.Vm.SaveWallOrderAsync();
        if (wall.Handler.OrderSaves != 1) failures.Add($"order: expected 1 save, got {wall.Handler.OrderSaves}");
        if (wall.Handler.Bodies.Last() != "[{\"id\":3},{\"id\":1},{\"id\":2}]")
            failures.Add("order: save body did not match the dragged order: " + wall.Handler.Bodies.Last());

        // 落盘失败：回滚到落盘前的顺序并提示。
        wall.Handler.FailOrderSave = true;
        wall.Vm.Wall.Move(0, 2);
        await wall.Vm.SaveWallOrderAsync();
        if (!wall.Vm.Wall.Select(card => card.Subscription.Id).SequenceEqual(new[] { 3, 1, 2 }))
            failures.Add("order: failed save did not restore the confirmed order");
        if (!wall.Vm.NoticeOpen) failures.Add("order: failed save did not notify");

        // 关键词语境不允许拖拽：排序模式自动退出。
        wall.Handler.FailOrderSave = false;
        wall.Vm.WallKeyword = "alpha";
        if (wall.Vm.WallSortMode) failures.Add("order: keyword did not auto-exit sort mode");
    }

    private static async Task BatchSelection(List<string> failures)
    {
        using var wall = new WallHarness(HomeLayout.MoviePilotSeries);
        wall.Handler.Subscriptions = [Sub(1, "Alpha", "电视剧", "R"), Sub(2, "Beta", "电视剧", "R"), Sub(3, "Gamma", "电视剧", "R")];
        await wall.Vm.ReloadAsync();
        wall.Vm.ToggleWallBatchMode();
        if (!wall.Vm.WallBatchMode) failures.Add("batch: toggle did not enter batch mode");
        if (!wall.Vm.Wall.All(card => card.BatchMode)) failures.Add("batch: cards did not enter batch mode");

        wall.Vm.ToggleWallSelected(wall.Vm.Wall[0]);
        wall.Vm.ToggleWallSelected(wall.Vm.Wall[1]);
        if (wall.Vm.WallSelectedCount != 2) failures.Add($"batch: expected 2 selected, got {wall.Vm.WallSelectedCount}");
        if (wall.Vm.WallBatchSummary != "已选择 2/3 项") failures.Add("batch: summary wrong: " + wall.Vm.WallBatchSummary);
        if (wall.Vm.IsWallAllSelected) failures.Add("batch: partial selection reported all-selected");

        wall.Vm.ToggleWallSelectAll();
        if (!wall.Vm.IsWallAllSelected || wall.Vm.WallSelectedCount != 3) failures.Add("batch: select-all did not select all");
        wall.Vm.ToggleWallSelectAll();
        if (wall.Vm.WallSelectedCount != 0) failures.Add("batch: deselect-all did not clear");

        // 筛选裁剪选择集：选全部后切到暂停，选择集只剩可见项。
        wall.Vm.ToggleWallSelectAll();
        wall.Handler.Subscriptions = [Sub(1, "Alpha", "电视剧", "R"), Sub(2, "Beta", "电视剧", "S")];
        await wall.Vm.ReloadAsync();
        wall.Vm.SelectWallFilter(MoviePilotSubscriptionWallFilter.Paused);
        if (wall.Vm.WallSelectedCount != 1) failures.Add($"batch: filter did not prune selection, got {wall.Vm.WallSelectedCount}");

        wall.Vm.ExitWallBatchMode();
        if (wall.Vm.WallBatchMode || wall.Vm.WallSelectedCount != 0) failures.Add("batch: exit did not clear mode and selection");
    }

    private static async Task BatchOperations(List<string> failures)
    {
        using var wall = new WallHarness(HomeLayout.MoviePilotSeries);
        wall.Handler.Subscriptions = [Sub(1, "Alpha", "电视剧", "R"), Sub(2, "Beta", "电视剧", "R")];
        await wall.Vm.ReloadAsync();
        wall.Vm.ToggleWallBatchMode();
        wall.Vm.ToggleWallSelectAll();

        // 无选择 → 警告，不发请求。
        wall.Vm.ToggleWallSelectAll();
        await wall.Vm.WallBatchPauseAsync();
        if (wall.Vm.NoticeMessage != "请先选择要操作的订阅") failures.Add("batch: empty selection did not warn");
        if (wall.Handler.Requests.Any(request => request.Contains("subscribe/status/"))) failures.Add("batch: empty selection sent requests");

        // 暂停全部成功 → 成功提示并退出批量。
        var prompts = new List<(string Title, string Message, string Button)>();
        wall.Vm.UseConfirm((title, message, button) =>
        {
            prompts.Add((title, message, button));
            return Task.FromResult(true);
        });
        wall.Vm.ToggleWallSelectAll();
        await wall.Vm.WallBatchPauseAsync();
        if (wall.Handler.Requests.Count(request => request.Contains("subscribe/status/") && request.Contains("state=S")) != 2)
            failures.Add("batch: pause did not send two state=S requests");
        if (wall.Vm.NoticeMessage != "成功暂停 2 个订阅") failures.Add("batch: pause notice wrong: " + wall.Vm.NoticeMessage);
        if (wall.Vm.WallBatchMode) failures.Add("batch: pause did not exit batch mode");

        wall.Vm.ToggleWallBatchMode();
        wall.Vm.ToggleWallSelectAll();
        await wall.Vm.WallBatchResumeAsync();
        if (wall.Vm.NoticeTitle != "批量启用" || wall.Vm.NoticeMessage != "成功启用 2 个订阅" || wall.Vm.WallBatchMode
            || wall.Handler.Requests.Count(request => request.Contains("subscribe/status/") && request.Contains("state=R")) != 2)
            failures.Add("batch: resume did not restore both subscriptions");

        // 删除部分失败：失败项保留选中、留在批量模式。
        wall.Handler.DeleteFailIds.Add(2);
        wall.Vm.ToggleWallBatchMode();
        wall.Vm.ToggleWallSelectAll();
        await wall.Vm.WallBatchDeleteAsync();
        if (!prompts.SequenceEqual(new[]
        {
            ("批量暂停", "确定要暂停选中的 2 个订阅吗？", "批量暂停"),
            ("批量启用", "确定要启用选中的 2 个订阅吗？", "批量启用"),
            ("批量删除", "确定要删除选中的 2 个订阅吗？此操作不可恢复！", "批量删除")
        })) failures.Add("batch: confirmation did not identify action, count and irreversible deletion");
        if (!wall.Vm.NoticeMessage!.StartsWith("成功删除 1 个订阅；删除失败 1 个订阅", StringComparison.Ordinal))
            failures.Add("batch: mixed delete counts wrong: " + wall.Vm.NoticeMessage);
        if (wall.Vm.NoticeSeverity != Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning)
            failures.Add("batch: mixed delete did not warn");
        if (wall.Vm.WallSelectedCount != 1 || !wall.Vm.Wall.First(card => card.Subscription.Id == 2).IsSelected)
            failures.Add("batch: failed delete item was not kept selected");
        if (!wall.Vm.WallBatchMode) failures.Add("batch: partial delete exited batch mode");

        // 确认拒绝 → 不发请求。
        using var denied = new WallHarness(HomeLayout.MoviePilotSeries, confirm: false);
        denied.Handler.Subscriptions = [Sub(1, "Alpha", "电视剧", "R")];
        await denied.Vm.ReloadAsync();
        denied.Vm.ToggleWallBatchMode();
        denied.Vm.ToggleWallSelectAll();
        await denied.Vm.WallBatchDeleteAsync();
        if (denied.Handler.Requests.Any(request => request.StartsWith("DELETE"))) failures.Add("batch: denied confirm still deleted");
    }

    private static void SubscriptionSummaryLanguage(List<string> failures)
    {
        var original = UiText.Language;
        try
        {
            UiText.Language = UiLanguages.English;
            using var vm = new MoviePilotSubscriptionsViewModel { SubscribedSeasons = 2 };
            if (vm.DetailSummaryFacts.Count != 0) failures.Add("summary: pure media acquired subscription rows");
            var card = new MoviePilotSubscriptionCard(Parse(Sub(1, "搜索", "电视剧", "R")));
            vm.Selected = card;
            foreach (var (code, status) in new[] { ("S", "Paused"), ("R", "Active"), ("N", "Pending"), ("P", "Pending"), ("?", "Unknown") })
            {
                card.Update(Parse(Sub(1, "搜索", "电视剧", code, total: 12, lack: 4, completed: 3, lastUpdate: "搜索", bestVersion: 1)));
                var facts = vm.DetailSummaryFacts;
                if (vm.DetailStatus != status || !facts.SequenceEqual(new MoviePilotSubscriptionFact[]
                    {
                        new("Status", status), new("Seasons", "2 seasons"), new("Progress", "8 / 12 episodes"),
                        new("Last updated", "搜索", Last: true)
                    })) failures.Add("summary: labels, status, download progress or original date changed for " + code);
            }
            vm.SubscribedSeasons = 1;
            if (!vm.DetailSummaryFacts.Any(f => f.Label == "Seasons" && f.Value == "1 season")) failures.Add("summary: singular season");
            vm.Deleted = true;
            if (!vm.DetailSummaryFacts.SequenceEqual(new MoviePilotSubscriptionFact[]
                {
                    new("Status", "Unsubscribed"), new("Last updated", "搜索", Last: true)
                })) failures.Add("summary: stale counts after unsubscribe");
            UiText.Language = UiLanguages.Chinese;
            if (!vm.DetailSummaryFacts.Any(f => f.Label == "订阅状态" && f.Value == "已取消订阅")) failures.Add("summary: Chinese status changed");
        }
        finally { UiText.Language = original; }
    }

    private static void SubscriptionSummaryLifetime(List<string> failures)
    {
        using var vm = new MoviePilotSubscriptionsViewModel();
        var notices = new List<string?>();
        vm.PropertyChanged += (_, args) => notices.Add(args.PropertyName);
        void Check(bool condition, string message)
        {
            if (!condition) failures.Add("summary: " + message);
        }
        void Read(bool shown)
        {
            var facts = vm.DetailSummaryFacts;
            Check((vm.DetailSummaryVisibility == Visibility.Visible) == shown && (facts.Count != 0) == shown,
                "summary visibility disagreed with the displayed rows");
            Check(!shown || (facts[0].Value == vm.DetailStatus && facts[^1].Last && facts.Count(f => f.Last) == 1),
                "wrong status or last divider");
            Check(notices.Contains(nameof(vm.DetailSummaryFacts)), "missing summary refresh");
            notices.Clear();
        }

        var card = new MoviePilotSubscriptionCard(Parse(Sub(1, "First", "电视剧", "?", 12, 12)));
        Check(vm.DetailSummaryVisibility == Visibility.Collapsed && vm.DetailSummaryFacts.Count == 0, "initial media");
        vm.Selected = card;
        Check(notices.Contains(nameof(vm.DetailSummaryVisibility)), "first selection did not show summary");
        Read(true);
        Check(card.ProgressVisibility == Visibility.Visible && card.WallRegularProgressVisibility == Visibility.Visible
            && card.MetadataVisibility == Visibility.Visible && vm.DetailMetrics.Single().Value == "0 / 12",
            "unknown state with zero downloads");
        vm.SubscribedSeasons = 2;
        Read(true);
        var metrics = vm.DetailMetrics;
        var rows = vm.DetailSummaryFacts;
        card.CardWidth += 30;
        card.Poster = new();
        card.SubscriberAvatar = new();
        card.Backdrop = new();
        card.IsSelected = card.BatchMode = true;
        card.Release();
        Check(ReferenceEquals(vm.DetailMetrics, metrics) && rows.SequenceEqual(vm.DetailSummaryFacts),
            "poster, avatar, width or selection changed statistics");
        Check(notices.Count == 0, "unrelated card changes notified the detail page");
        notices.Clear();
        card.Update(Parse(Sub(1, "First", "电视剧", "S", 12, 4, bestVersion: 1)));
        Check(vm.DetailPaused && vm.DetailMetrics.Single().Value == "8 / 12"
            && card.WallRegularProgressVisibility == Visibility.Collapsed && card.WallUpgradeProgressVisibility == Visibility.Visible,
            "same card missed a real update");
        Check(notices.Contains(nameof(vm.DetailStatus)) && notices.Contains(nameof(vm.DetailSeason)), "missing status change");
        Read(true);
        vm.Deleted = true;
        Check(vm.DetailMetrics.Count == 0 && vm.DetailSummaryFacts.Count == 1 && vm.DetailSeason.Length == 0, "cancelled rows");
        Read(true);
        vm.Deleted = false;
        Check(vm.DetailSeason.Length > 0 && vm.DetailMetrics.Single().Value == "8 / 12", "restored rows");
        Read(true);
        var movie = new MoviePilotSubscriptionCard(Parse(Sub(2, "Second", "电影", "R", 12, 3)));
        vm.Selected = movie;
        Check(movie.ProgressVisibility == Visibility.Collapsed && movie.MetadataVisibility == Visibility.Collapsed
            && vm.DetailMetrics.Count == 0 && vm.DetailSummaryFacts.Count == 1 && !vm.DetailPaused, "movie received series progress");
        Read(true);
        card.Update(Parse(Sub(1, "Old", "电视剧", "N")));
        Check(notices.Count == 0 && ReferenceEquals(vm.Selected, movie), "late former selection");
        vm.Cancel();
        Check(notices.Contains(nameof(vm.DetailSummaryVisibility)), "cancel did not hide summary");
        Read(false);
        movie.Update(Parse(Sub(2, "Late", "电影", "S")));
        Check(notices.Count == 0 && vm.DetailSummaryVisibility == Visibility.Collapsed, "late released card");
    }

    private static async Task Maintenance(List<string> failures)
    {
        using var wall = new WallHarness(HomeLayout.MoviePilotSeries);
        wall.Handler.Subscriptions = [Sub(1, "Alpha", "电视剧", "R")];
        await wall.Vm.ReloadAsync();
        if (!wall.Vm.CanWallAdmin) failures.Add("maintenance: superuser not surfaced");

        var confirmations = 0;
        wall.Vm.UseConfirm((_, _, _) =>
        {
            confirmations++;
            return Task.FromResult(true);
        });
        wall.Handler.SearchData = new { target_count = 3, queued_count = 2, ongoing_count = 1 };
        await wall.Vm.WallSearchAllAsync();
        if (!wall.Handler.Requests.Any(request => request.StartsWith("POST subscribe/search?") && request.Contains("%E7%94%B5%E8%A7%86%E5%89%A7")))
            failures.Add("maintenance: search did not POST the TV type");
        if (wall.Vm.NoticeMessage != "已安排 2 个当前媒体类型订阅搜索，另有 1 个正在处理中")
            failures.Add("maintenance: search notice ladder wrong: " + wall.Vm.NoticeMessage);
        if (wall.Vm.WallSearchBusy) failures.Add("maintenance: search busy flag stuck");

        wall.Handler.SearchData = new { target_count = 2, queued_count = 0, ongoing_count = 2 };
        await wall.Vm.WallSearchAllAsync();
        if (wall.Vm.NoticeMessage != "2 个当前媒体类型订阅已经在搜索中，请稍候"
            || wall.Vm.NoticeSeverity != Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational)
            failures.Add("maintenance: ongoing search did not report an informational notice");

        wall.Handler.SearchSuccess = false;
        await wall.Vm.WallSearchAllAsync();
        if (wall.Vm.NoticeSeverity != Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error)
            failures.Add("maintenance: search rejection did not report error");

        await wall.Vm.WallRefreshResourcesAsync();
        if (wall.Vm.NoticeMessage != "订阅刷新任务已启动！") failures.Add("maintenance: refresh notice wrong");
        if (!wall.Handler.Requests.Any(request => request.StartsWith("POST subscribe/refresh?"))) failures.Add("maintenance: refresh not sent");

        await wall.Vm.WallRefreshMetadataAsync();
        if (wall.Vm.NoticeMessage != "订阅元数据更新任务已启动！") failures.Add("maintenance: metadata notice wrong");
        if (!wall.Handler.Requests.Any(request => request.StartsWith("POST subscribe/check?"))) failures.Add("maintenance: metadata not sent");
        if (confirmations != 3 || wall.Vm.WallMetadataBusy || wall.Vm.WallRefreshBusy || wall.Vm.WallSearchBusy)
            failures.Add("maintenance: only search should confirm and all commands should return to idle");
        wall.Vm.UsePageCategory("mp-subscriptions");
        var prior = wall.Handler.Requests.Count;
        await wall.Vm.WallSearchAllAsync();
        await wall.Vm.WallRefreshResourcesAsync();
        await wall.Vm.WallRefreshMetadataAsync();
        if (confirmations != 3 || wall.Handler.Requests.Count != prior) failures.Add("maintenance: aggregate view ran a typed operation");

        using var user = new WallHarness(HomeLayout.MoviePilotSeries, superUser: false);
        user.Handler.Subscriptions = [Sub(1, "Alpha", "电视剧", "R")];
        await user.Vm.ReloadAsync();
        if (user.Vm.CanWallAdmin) failures.Add("maintenance: non-admin surfaced admin entry");
    }

    private static async Task MaintenanceAfterReattach(List<string> failures)
    {
        using var wall = new WallHarness(HomeLayout.MoviePilotSeries);
        var vm = wall.Vm;
        wall.Handler.Subscriptions = [Sub(1, "Alpha", "电视剧", "R")];
        await vm.ReloadAsync();
        wall.Handler.Requests.Clear();
        var oldAnswer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.UseConfirm((_, _, _) => oldAnswer.Task);
        var oldSearch = vm.WallSearchAllAsync();
        if (!vm.WallSearchBusy) failures.Add("maintenance: search was not busy during confirmation");
        if (wall.Handler.Requests.Count != 0) failures.Add("maintenance: search sent a request before confirmation");

        // 旧页的确认晚于新页打开。返回后应能再点搜索，旧答复不得发送请求或解锁新操作。
        vm.Attach(wall.Service);
        await vm.ReloadAsync();
        wall.Handler.Requests.Clear();
        if (vm.WallSearchBusy) failures.Add("maintenance: reattached page kept the cancelled search busy");
        var newAnswer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.UseConfirm((_, _, _) => newAnswer.Task);
        var newSearch = vm.WallSearchAllAsync();
        oldAnswer.SetResult(true);
        await oldSearch;
        if (!vm.WallSearchBusy || newSearch.IsCompleted || vm.NoticeOpen || wall.Handler.Requests.Count != 0)
            failures.Add("maintenance: old search interfered with new confirmation");
        newAnswer.SetResult(false);
        await newSearch;
        if (vm.WallSearchBusy || vm.NoticeOpen || wall.Handler.Requests.Count != 0)
            failures.Add("maintenance: declined search did not return cleanly to idle");

        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        wall.Handler.WaitForRefresh = pending.Task;
        var resources = vm.WallRefreshResourcesAsync();
        var metadata = vm.WallRefreshMetadataAsync();
        try
        {
            if (!vm.WallRefreshBusy || !vm.WallMetadataBusy || vm.WallSearchBusy)
                failures.Add("maintenance: independent refreshes did not enter busy state");
            vm.Cancel();
            if (vm.WallRefreshBusy || vm.WallMetadataBusy) failures.Add("maintenance: cancelled refresh flags stayed busy");
        }
        finally
        {
            pending.TrySetResult();
            await Task.WhenAll(resources, metadata);
        }
        if (vm.NoticeOpen) failures.Add("maintenance: stale refresh published a notice after cancel");

        // Busy 的同步监听器可以直接离页。状态通知返回前不能借用新页面的连接发送旧请求。
        vm.Attach(wall.Service);
        await vm.ReloadAsync();
        wall.Handler.Requests.Clear();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.WallRefreshBusy) && vm.WallRefreshBusy) vm.Attach(wall.Service);
        };
        await vm.WallRefreshResourcesAsync();
        if (wall.Handler.Requests.Count != 0 || vm.WallRefreshBusy || vm.NoticeOpen)
            failures.Add("maintenance: synchronous page replacement dispatched the old refresh");
    }

    private static async Task ExecutionBanner(List<string> failures)
    {
        using var wall = new WallHarness(HomeLayout.MoviePilotSeries);
        wall.Handler.Subscriptions = [Sub(1, "Alpha", "电视剧", "R")];
        wall.Handler.Batches = [Batch("b1", "manual", "running", total: 4, processed: 1, canCancel: true)];
        wall.Vm.SetWallActive(true);
        await wall.Vm.ReloadAsync();
        await wall.Vm.PollWallExecutionAsync();
        if (wall.Vm.WallVisibleBatch?.BatchId != "b1") failures.Add("banner: active manual batch not shown");
        if (!wall.Vm.WallBatchCanCancel || wall.Vm.WallBatchCanDismiss) failures.Add("banner: active batch cancel/dismiss flags wrong");
        if (wall.Vm.WallBatchProgressText != "1/4" || wall.Vm.WallBatchProgress != 25) failures.Add("banner: progress wrong");

        await wall.Vm.CancelWallBatchAsync();
        if (!wall.Handler.Requests.Any(request => request.StartsWith("PUT subscribe/execution/batches/b1/cancel")))
            failures.Add("banner: cancel did not PUT the batch");
        if (wall.Vm.NoticeMessage != "正在停止这次搜索") failures.Add("banner: cancel notice wrong");

        // 停止失败：按网页端原话提示，不抛服务器细节。
        wall.Handler.FailCancel = true;
        wall.Handler.Batches = [Batch("b1", "manual", "running", total: 4, processed: 1, canCancel: true)];
        await wall.Vm.PollWallExecutionAsync();
        await wall.Vm.CancelWallBatchAsync();
        if (wall.Vm.NoticeMessage != "暂时无法停止，请稍后重试") failures.Add("banner: cancel failure notice wrong: " + wall.Vm.NoticeMessage);
        wall.Handler.FailCancel = false;

        // 终态失败批次：可收起；收起后横幅消失。
        wall.Handler.Batches = [Batch("b2", "manual", "failed", updatedAt: DateTimeOffset.Now.ToString("O"))];
        await wall.Vm.PollWallExecutionAsync();
        if (wall.Vm.WallVisibleBatch?.BatchId != "b2" || !wall.Vm.WallBatchCanDismiss)
            failures.Add("banner: recent failed batch not dismissible");
        wall.Vm.DismissWallBatch();
        if (wall.Vm.WallVisibleBatch is not null) failures.Add("banner: dismiss did not hide the batch");

        // 后台来源不展示横幅。
        using var background = new WallHarness(HomeLayout.MoviePilotSeries);
        background.Handler.Subscriptions = [Sub(1, "Alpha", "电视剧", "R")];
        background.Handler.Batches = [Batch("b3", "new", "running")];
        background.Vm.SetWallActive(true);
        await background.Vm.ReloadAsync();
        await background.Vm.PollWallExecutionAsync();
        if (background.Vm.WallVisibleBatch is not null) failures.Add("banner: background source showed a banner");

        var language = UiText.Language;
        try
        {
            UiText.Language = UiLanguages.English;
            using var active = new WallHarness(HomeLayout.MoviePilotSeries);
            active.Handler.Subscriptions = [Sub(1, "电影", "电视剧", "R")];
            active.Handler.Batches = [Batch("en", "manual", "running", total: 4, processed: 1, canCancel: true)];
            active.Vm.SetWallActive(true);
            await active.Vm.ReloadAsync();
            await active.Vm.PollWallExecutionAsync();
            if (active.Vm.WallBatchLabel != "Searching" || active.Vm.WallBatchProgressText != "1/4") failures.Add("banner: English progress");
            active.Handler.FailCancel = true;
            await active.Vm.CancelWallBatchAsync();
            if (active.Vm.NoticeTitle != "Subscription search" || active.Vm.NoticeMessage != "Could not stop the search. Try again later.")
                failures.Add("banner: English stop failure");
            active.Handler.FailCancel = false;
            await active.Vm.CancelWallBatchAsync();
            if (active.Vm.NoticeMessage != "Stopping this search") failures.Add("banner: English stop confirmation");
        }
        finally { UiText.Language = language; }
    }

    private static async Task Polling(List<string> failures)
    {
        using var wall = new WallHarness(HomeLayout.MoviePilotSeries);
        wall.Handler.Subscriptions = [Sub(1, "Alpha", "电视剧", "R")];
        wall.Handler.Batches = [Batch("b1", "manual", "running", total: 4, processed: 1)];
        wall.Vm.SetWallActive(true);
        await wall.Vm.ReloadAsync();
        var listReadsAfterReload = wall.Handler.ListReads;
        await wall.Vm.PollWallExecutionAsync();
        var batchReads = wall.Handler.BatchReads;
        if (batchReads < 1) failures.Add("poll: first tick did not read batches");

        // 签名不变 → 不补刷完整列表。
        await wall.Vm.PollWallExecutionAsync();
        if (wall.Handler.ListReads != listReadsAfterReload) failures.Add("poll: unchanged signature refreshed the list");
        if (wall.Handler.BatchReads <= batchReads) failures.Add("poll: second tick did not read batches");

        // 签名变化 → 静默补刷完整列表。
        wall.Handler.Batches = [Batch("b1", "manual", "running", total: 4, processed: 2)];
        await wall.Vm.PollWallExecutionAsync();
        if (wall.Handler.ListReads != listReadsAfterReload + 1) failures.Add("poll: changed signature did not refresh the list");

        // 页面不活动 → 轮询不动。
        wall.Vm.SetWallActive(false);
        var reads = wall.Handler.BatchReads;
        await wall.Vm.PollWallExecutionAsync();
        if (wall.Handler.BatchReads != reads) failures.Add("poll: inactive page still polled");

        // 批次读取失败保留快照，不判列表失败。
        using var failing = new WallHarness(HomeLayout.MoviePilotSeries);
        failing.Handler.Subscriptions = [Sub(1, "Alpha", "电视剧", "R")];
        failing.Handler.Batches = [Batch("b1", "manual", "running")];
        failing.Vm.SetWallActive(true);
        await failing.Vm.ReloadAsync();
        await failing.Vm.PollWallExecutionAsync();
        failing.Handler.FailBatches = true;
        await failing.Vm.PollWallExecutionAsync();
        if (failing.Vm.WallVisibleBatch?.BatchId != "b1") failures.Add("poll: failed batch read dropped the snapshot");
        if (failing.Vm.WallListFailed) failures.Add("poll: batch failure marked the list failed");
    }

    /// <summary>
    /// 完整列表补刷的两道闸：有活动卡，或上一次列表读取失败，都至少隔 15 秒；
    /// 批次签名变化不受此闸限制（见 <see cref="Polling"/>）。
    /// </summary>
    private static async Task FullListRefreshGate(List<string> failures)
    {
        using var active = new WallHarness(HomeLayout.MoviePilotSeries);
        active.Handler.Subscriptions =
        [
            Sub(1, "Alpha", "电视剧", "R",
                execution: new { state = "searching", phase = "searching", source = "manual" })
        ];
        active.Handler.Batches = [Batch("b1", "manual", "running", total: 4, processed: 1)];
        active.Vm.SetWallActive(true);
        await active.Vm.ReloadAsync();
        var reads = active.Handler.ListReads;

        SetListRequestedAt(active.Vm, DateTimeOffset.Now.AddSeconds(-14));
        await active.Vm.PollWallExecutionAsync();
        if (active.Handler.ListReads != reads) failures.Add("gate: active card refreshed the full list before 15s");

        SetListRequestedAt(active.Vm, DateTimeOffset.Now.AddSeconds(-16));
        await active.Vm.PollWallExecutionAsync();
        if (active.Handler.ListReads != reads + 1) failures.Add("gate: active card did not refresh the full list after 15s");

        using var failed = new WallHarness(HomeLayout.MoviePilotSeries);
        failed.Handler.Subscriptions = [Sub(1, "Alpha", "电视剧", "R")];
        failed.Vm.SetWallActive(true);
        await failed.Vm.ReloadAsync();
        failed.Handler.FailList = true;
        await failed.Vm.RefreshWallListAsync(false);
        if (!failed.Vm.WallListFailed) failures.Add("gate: failed list did not latch the failure flag");
        var failedReads = failed.Handler.ListReads;

        SetListRequestedAt(failed.Vm, DateTimeOffset.Now.AddSeconds(-14));
        await failed.Vm.PollWallExecutionAsync();
        if (failed.Handler.ListReads != failedReads) failures.Add("gate: failed list retried before 15s");

        SetListRequestedAt(failed.Vm, DateTimeOffset.Now.AddSeconds(-16));
        await failed.Vm.PollWallExecutionAsync();
        if (failed.Handler.ListReads != failedReads + 1) failures.Add("gate: failed list did not retry after 15s");
    }

    private static void SetListRequestedAt(MoviePilotSubscriptionsViewModel vm, DateTimeOffset value) =>
        typeof(MoviePilotSubscriptionsViewModel)
            .GetField("_wallListRequestedAt", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(vm, value);

    private static void CardLanguage(List<string> failures)
    {
        var original = UiText.Language;
        try
        {
            const string name = "播放 {0}\n搜索\n第 0 季";
            var series = Parse(new
            {
                id = 42,
                name,
                year = 2026,
                type = "tv",
                season = 0,
                state = "P",
                total_episode = 12,
                lack_episode = 4,
                media_source = "搜索",
                media_id = "电影",
                username = "已暂停"
            });
            var card = new MoviePilotSubscriptionCard(series);
            foreach (var locale in new[] { UiLanguages.Chinese, UiLanguages.English })
            {
                UiText.Language = locale;
                card.Update(series);
                var english = locale == UiLanguages.English;
                var season = english ? " · Season 0" : " · 第 0 季";
                if (card.Title != name + " (2026)" + season || card.WallTitle != name + season || card.WallYear != "2026"
                    || card.Meta != "搜索 · 电影 · " + (english ? "TV series" : "电视剧") + season
                    || card.SubscriberName != "已暂停" || card.ProgressCount != (english ? "8 / 12 episodes" : "8 / 12 集"))
                    failures.Add("card language: raw data, season zero, year or progress changed");
                card.Update(series with { Media = series.Media with { Type = "电影", Title = "搜索", Season = null, Year = null } });
                if (card.Title != "搜索" || card.WallTitle != "搜索" || card.ProgressCount != ""
                    || card.Meta != "搜索 · 电影 · " + (english ? "Movie" : "电影"))
                    failures.Add("card language: movie reused stale season or translated the title");
                card.Update(series with { Media = series.Media with { Season = null, Type = "搜索", MediaSource = null, MediaId = null } });
                if (card.Meta != "搜索" || card.Title != name + " (2026)") failures.Add("card language: unknown type translated");
            }
        }
        finally { UiText.Language = original; }
    }

    private static void CardExecution(List<string> failures)
    {
        var now = new DateTimeOffset(2026, 11, 11, 12, 0, 0, TimeSpan.FromHours(8));
        var searching = new MoviePilotSubscriptionCard(Parse(Sub(1, "Alpha", "电视剧", "R",
            execution: new { state = "searching", phase = "searching", source = "manual", updated_at = now.ToString("O") })));
        searching.RefreshExecution(now);
        if (searching.ExecutionText != "搜索中" || !searching.HasExecution) failures.Add("card: searching execution not shown");
        if (searching.WallStateText != "搜索中") failures.Add("card: wall state did not prefer execution");

        // 终态完成：窗口内显示，窗口外恢复卡片原始信息。
        var completed = new MoviePilotSubscriptionCard(Parse(Sub(2, "Beta", "电视剧", "R",
            execution: new { state = "completed", phase = "completed", source = "manual", submitted_count = 2, updated_at = now.ToString("O") })));
        completed.RefreshExecution(now);
        if (completed.ExecutionText != "已添加下载") failures.Add("card: completed-with-submits label wrong: " + completed.ExecutionText);
        completed.RefreshExecution(now.AddSeconds(6));
        if (completed.HasExecution) failures.Add("card: completed execution outlived its 5s window");

        // 后台来源不显示执行态。
        var background = new MoviePilotSubscriptionCard(Parse(Sub(3, "Gamma", "电视剧", "S",
            execution: new { state = "searching", phase = "searching", source = "new", updated_at = now.ToString("O") })));
        background.RefreshExecution(now);
        if (background.HasExecution) failures.Add("card: background source showed execution");
        if (background.WallStateText != "已暂停") failures.Add("card: paused wall state wrong without execution");

        var original = UiText.Language;
        try
        {
            foreach (var english in new[] { true, false })
            {
                UiText.Language = english ? UiLanguages.English : UiLanguages.Chinese;
                var pending = new MoviePilotSubscriptionCard(Parse(Sub(4, "搜索", "电影", "P")));
                if (pending.WallStateText != (english ? "Pending" : "待定中")
                    || background.WallStateText != (english ? "Paused" : "已暂停")) failures.Add("card: incorrect idle state");
                var time = now.AddSeconds(121).ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
                foreach (var (state, count, wait, chinese, translated) in new[]
                {
                    ("queued", 0, 0, "排队中", "Queued"), ("searching", 0, 0, "搜索中", "Searching"),
                    ("waiting_site_budget", 0, 120, "搜索中", "Searching"), ("waiting_site_budget", 0, 121, time + " 再搜", "Retry " + time),
                    ("submitting", 0, 0, "添加下载", "Adding"), ("completed", 1, 0, "已添加下载", "Added"),
                    ("completed", 0, 0, "暂无资源", "No results"), ("failed", 0, 0, "搜索失败", "Failed"),
                    ("cancelling", 0, 0, "停止中", "Stopping"), ("cancelled", 0, 0, "已停止", "Stopped")
                })
                {
                    var card = new MoviePilotSubscriptionCard(Parse(Sub(5, "播放", "电影", "S", execution: new
                    {
                        state,
                        source = "manual",
                        submitted_count = count,
                        updated_at = now.ToString("O"),
                        next_run_at = now.AddSeconds(wait).ToString("O")
                    })));
                    card.RefreshExecution(now);
                    if (MoviePilotExecutionText.LabelText(card.Subscription.Execution!, now) != chinese
                        || card.WallStateText != (english ? translated : chinese) || !card.HasExecution)
                        failures.Add($"card: expected {(english ? translated : chinese)}, got {card.WallStateText}");
                    if (state is "completed" or "failed" or "cancelled")
                    {
                        card.RefreshExecution(now.AddSeconds(60));
                        if (card.HasExecution || card.WallStateText != (english ? "Paused" : "已暂停")) failures.Add("card: terminal feedback did not expire");
                    }
                }
            }
        }
        finally { UiText.Language = original; }
    }

    /// <summary>
    /// 卡片上那一段文字（2026-11-12 用户令：日期该到片名上方，不要和更多按钮一行）。
    /// 网页端 SubscribeCard 桌面档是「年份一行 + 片名一行」；片名本身不再带年份，电视剧只跟季号。
    /// </summary>
    private static void CardYearAboveTitle(List<string> failures)
    {
        var movie = new MoviePilotSubscriptionCard(Parse(Sub(1, "Alpha", "电影", "R", year: 2025)));
        if (movie.WallYear != "2025") failures.Add("card: movie year missing above the title");
        if (movie.WallYearVisibility != Microsoft.UI.Xaml.Visibility.Visible) failures.Add("card: movie year row not visible");
        if (movie.WallTitle != "Alpha") failures.Add($"card: movie title should drop the year, got '{movie.WallTitle}'");

        var series = new MoviePilotSubscriptionCard(Parse(Sub(2, "Beta", "电视剧", "R", total: 10, year: 2020)));
        if (series.WallYear != "2020") failures.Add("card: series year missing above the title");
        if (series.WallTitle != "Beta · 第 1 季") failures.Add($"card: series title should keep only the season, got '{series.WallTitle}'");

        // 服务器没给年份时那一行整行收起，片名照旧。
        var unknown = new MoviePilotSubscriptionCard(Parse(Sub(3, "Gamma", "电影", "R")));
        if (unknown.WallYear.Length != 0) failures.Add("card: missing year invented a value");
        if (unknown.WallYearVisibility != Microsoft.UI.Xaml.Visibility.Collapsed) failures.Add("card: missing year left an empty row");
        if (unknown.WallTitle != "Gamma") failures.Add("card: title without year wrong");
    }

    private static async Task ListFailure(List<string> failures)
    {
        using var wall = new WallHarness(HomeLayout.MoviePilotSeries);
        wall.Handler.Subscriptions = [Sub(1, "Alpha", "电视剧", "R")];
        await wall.Vm.ReloadAsync();
        wall.Handler.FailList = true;
        await wall.Vm.RefreshWallListAsync(false);
        if (!wall.Vm.WallListFailed) failures.Add("listfail: explicit refresh failure did not raise the error flag");
        if (wall.Vm.WallListErrorVisibility != Microsoft.UI.Xaml.Visibility.Visible) failures.Add("listfail: error bar not visible");
        if (wall.Vm.Wall.Count != 1) failures.Add("listfail: failure dropped the previous snapshot");

        wall.Handler.FailList = false;
        await wall.Vm.RefreshWallListAsync(false);
        if (wall.Vm.WallListFailed || wall.Vm.WallListErrorVisibility != Microsoft.UI.Xaml.Visibility.Collapsed)
            failures.Add("listfail: recovery did not clear the error flag");

        wall.Handler.Subscriptions = [];
        await wall.Vm.ReloadAsync();
        if (wall.Vm.WallEmptyVisibility != Microsoft.UI.Xaml.Visibility.Visible)
            failures.Add("listfail: successful empty list did not show empty state");
        wall.Handler.FailList = true;
        await wall.Vm.RefreshWallListAsync(silent: true);
        if (wall.Vm.WallListErrorVisibility != Microsoft.UI.Xaml.Visibility.Visible || wall.Vm.NoticeOpen
            || wall.Vm.WallEmptyVisibility != Microsoft.UI.Xaml.Visibility.Collapsed
            || wall.Vm.EmptyStateVisibility != Microsoft.UI.Xaml.Visibility.Collapsed)
            failures.Add("listfail: silent failure should show retry instead of a successful empty state");
        wall.Handler.FailList = false;
        await wall.Vm.RefreshCommand.ExecuteAsync(null);
        if (wall.Vm.WallListErrorVisibility != Microsoft.UI.Xaml.Visibility.Collapsed
            || wall.Vm.WallEmptyVisibility != Microsoft.UI.Xaml.Visibility.Visible
            || wall.Vm.EmptyStateVisibility != Microsoft.UI.Xaml.Visibility.Visible)
            failures.Add("listfail: retry should restore a successful empty state on both tabs");
    }

    private static MoviePilotSubscription Parse(object subscription)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(subscription));
        return MoviePilotSubscription.Parse(document.RootElement)!;
    }

    private static object Sub(int id, string name, string type, string state, int total = 0, int lack = 0, int completed = 0,
        string date = "", string lastUpdate = "", object? execution = null, int bestVersion = 0, int year = 0) => new
        {
            id,
            name,
            type,
            state,
            total_episode = total,
            lack_episode = lack,
            completed_episode = completed,
            date,
            last_update = lastUpdate,
            execution_status = execution,
            best_version = bestVersion,
            year = year > 0 ? year : (int?)null,
            media_source = "themoviedb",
            media_id = id.ToString(),
            season = type == "电视剧" ? 1 : (int?)null,
            username = "tester"
        };

    private static object Batch(string id, string source, string state, string phase = "", int total = 0, int processed = 0,
        bool canCancel = false, string updatedAt = "") => new
        {
            batch_id = id,
            source,
            state,
            phase,
            total_count = total,
            processed_count = processed,
            can_cancel = canCancel,
            updated_at = updatedAt,
            download_counts = new { submitted = 0 },
            downloads = Array.Empty<object>()
        };
}

/// <summary>一套真实服务＋真实墙 VM，只把 HTTP 换成假处理器；Dispose 时收掉寿命与连接。</summary>
internal sealed class WallHarness : IDisposable
{
    private readonly MoviePilotClient _client;
    public WallHandler Handler { get; }
    public MoviePilotService Service { get; }
    public MoviePilotSubscriptionsViewModel Vm { get; }
    public AppSettings Settings { get; }

    public WallHarness(string category, bool confirm = true, bool superUser = true)
    {
        Handler = new WallHandler { SuperUser = superUser };
        _client = new MoviePilotClient(Handler);
        Settings = new AppSettings();
        Settings.MoviePilot.Enabled = true;
        Settings.MoviePilot.Url = "http://wall.invalid:3001";
        Settings.MoviePilot.Username = "tester";
        var credentials = new MoviePilotCredentials(PassthroughSecretProtector.Instance);
        credentials.SetPassword(Settings.MoviePilot, "placeholder");
        Service = new MoviePilotService(_client, credentials, Settings);
        Vm = new MoviePilotSubscriptionsViewModel();
        Vm.UsePageCategory(category);
        Vm.Attach(Service);
        Vm.UseConfirm((_, _, _) => Task.FromResult(confirm));
    }

    public void Dispose()
    {
        Vm.Cancel();
        Vm.Dispose();
        Service.Dispose();
        _client.Dispose();
        Handler.Dispose();
    }
}

/// <summary>订阅墙用到的全部路由；可配置列表／批次／顺序与各类失败，并记录请求与正文。</summary>
internal sealed class WallHandler : HttpMessageHandler
{
    public object[] Subscriptions = [];
    public object[] Batches = [];
    public object? Order;
    public bool SuperUser = true;
    public bool FailList, FailBatches, FailOrderLoad, FailOrderSave, FailCancel, SearchSuccess = true;
    public object? SearchData;
    public Task WaitForRefresh = Task.CompletedTask;
    public HashSet<int> DeleteFailIds = [];
    public List<string> Requests = [];
    public List<string> Bodies = [];
    public int ListReads, BatchReads, OrderSaves;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("Missing URI");
        if (uri.Host != "wall.invalid") throw new InvalidOperationException("Only the wall fixture URI is allowed");
        var path = uri.AbsolutePath.Replace("/api/v1/", "", StringComparison.Ordinal);
        var method = request.Method;
        Requests.Add(method + " " + path + uri.Query);
        if (request.Content is not null) Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));

        if (path == "login/access-token") return Reply(new { access_token = "placeholder-token", super_user = SuperUser, user_name = "tester" });
        if (path == "subscribe/" && method == HttpMethod.Get) { ListReads++; return FailList ? Error() : Reply(Subscriptions); }
        if (path == "subscribe/execution/batches" && method == HttpMethod.Get) { BatchReads++; return FailBatches ? Error() : Reply(Batches); }
        if (path.StartsWith("subscribe/execution/batches/", StringComparison.Ordinal) && path.EndsWith("/cancel", StringComparison.Ordinal) && method == HttpMethod.Put)
            return FailCancel ? Reply(new { success = false, message = "已经结束，暂时无法停止" }) : Reply(new { success = true });
        if (path.StartsWith("user/config/", StringComparison.Ordinal) && method == HttpMethod.Get) return FailOrderLoad ? Error() : Reply(new { value = Order });
        if (path.StartsWith("user/config/", StringComparison.Ordinal) && method == HttpMethod.Post)
        { OrderSaves++; return FailOrderSave ? Reply(new { success = false, message = "超出大小上限" }) : Reply(new { success = true }); }
        if (path.StartsWith("subscribe/status/", StringComparison.Ordinal) && method == HttpMethod.Put) return Reply(new { success = true });
        if (path.StartsWith("subscribe/", StringComparison.Ordinal) && method == HttpMethod.Delete)
        {
            var id = int.Parse(path["subscribe/".Length..]);
            return Reply(new { success = true, data = new { status = DeleteFailIds.Contains(id) ? "pending" : "deleted" } });
        }
        if (path == "subscribe/search" && method == HttpMethod.Post)
            return SearchSuccess ? Reply(new { success = true, data = SearchData }) : Reply(new { success = false, message = "没有需要搜索的订阅" });
        if (path is "subscribe/refresh" or "subscribe/check" && method == HttpMethod.Post)
        {
            await WaitForRefresh.WaitAsync(cancellationToken);
            return Reply(new { success = true });
        }
        throw new InvalidOperationException("Unexpected wall route: " + method + " " + path + uri.Query);
    }

    private static HttpResponseMessage Reply(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    private static HttpResponseMessage Error() => new(HttpStatusCode.NotFound)
    { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
}
