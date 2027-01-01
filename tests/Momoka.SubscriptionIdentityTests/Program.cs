using System.Net;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

var observations = new List<object>();
var failures = new List<string>();
var ownershipCases = 0;
foreach (var changeKind in new[] { "season", "group", "keyword-control" })
{
    using var handler = new AnonymousSubscriptions();
    using var client = new MoviePilotClient(handler);
    using var service = CreateService(client);
    var original = (await service.SubscriptionsAsync(default)).Single();
    using var files = new MoviePilotSubscriptionsViewModel();
    files.Attach(service, original);
    await files.ReloadAsync();
    var card = files.Selected ?? throw new InvalidOperationException("Missing actual card");
    var media = new MoviePilotMediaViewModel();
    media.Seed(original, service);
    media.Seasons.Add(new(new(1, "First", 1, "", "", null), original, _ => { }, _ => { }));
    media.Seasons.Add(new(new(2, "Second", 1, "", "", null), null, _ => { }, _ => { }));
    var view = new MoviePilotMediaSeasonsView();
    view.Attach(media, files);
    if (media.Seasons.Any(row => row.Expanded)) failures.Add("season headers must start collapsed");
    media.Seasons[0].Expanded = true;
    view.Attach(media, files);
    if (!media.Seasons[0].Expanded) failures.Add("reattach changed manual expansion");
    media.Seasons[0].Expanded = false;
    view.Attach(media, files);
    if (media.Seasons.Any(row => row.Expanded)) failures.Add("reattach reopened a manually collapsed season");
    var before = HostSeason(media);
    var notifications = new List<string?>();
    files.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);
    await files.EditAsync(card, async (subscription, save, remove) =>
    {
        var draft = MoviePilotSubscriptionEdit.From(subscription);
        draft = changeKind switch
        {
            "season" => draft with { Season = 2 },
            "group" => draft with { EpisodeGroup = "new-group" },
            _ => draft with { Keyword = "new keyword" }
        };
        await save(draft);
    });
    var selected = files.Selected?.Subscription ?? throw new InvalidOperationException("Missing reloaded subscription");
    var hostAfterEdit = HostSeason(media);
    if (media.Seasons.Any(row => row.Expanded)) failures.Add("identity update expanded a season");
    var visibleEpisodeTitle = media.Seasons.FirstOrDefault(row => row.Files is not null)?.FilesEpisodes?.Single().RowTitle;
    var expectedHost = changeKind == "season" ? 2 : changeKind == "group" ? (int?)null : 1;
    if (before != 1 || !ReferenceEquals(card, files.Selected) || handler.Writes != 1)
        throw new InvalidOperationException("Actual edit path did not execute");
    if (hostAfterEdit != expectedHost) failures.Add($"{changeKind}: expected host {expectedHost}, actual {hostAfterEdit}");
    if (notifications.Contains("SelectedIdentity") != (changeKind != "keyword-control"))
        failures.Add(changeKind + ": incorrect identity change notification");
    if (changeKind == "season" && visibleEpisodeTitle?.Contains("Season 2", StringComparison.Ordinal) != true)
        failures.Add("new season does not own its actual files");
    if (changeKind == "group" && media.Seasons.Any(row => row.FilesEpisodes is not null))
        failures.Add("old group retained file collection");
    // Calling the production Attach path again is a positive control for the existing identity predicate.
    view.Attach(media, files);
    var hostAfterReattach = HostSeason(media);
    if (hostAfterReattach != expectedHost) throw new InvalidOperationException("Reattach control failed");
    observations.Add(new
    {
        changeKind,
        selectedSeason = selected.Media.Season,
        selectedGroup = selected.EpisodeGroup,
        mediaGroup = media.GroupId,
        hostBeforeEdit = before,
        hostAfterEdit,
        expectedHost,
        visibleEpisodeTitle,
        sameSelectedCard = ReferenceEquals(card, files.Selected),
        selectedNotification = notifications.Contains("Selected"),
        hostAfterReattach,
        handler.Writes
    });
    media.SyncSubscriptionIdentity(selected);
    if (media.OldGroupCancelled != (changeKind != "keyword-control")) failures.Add("old group request ownership was not preserved");
    if (media.GroupId != selected.EpisodeGroup || media.Reloads != (changeKind == "keyword-control" ? 0 : 1))
        failures.Add(changeKind + ": media group/season reload not synchronized");
    media.SyncSubscriptionIdentity(selected);
    if (media.Reloads > 1) failures.Add("unchanged identity redundantly reloads media");
    if (changeKind == "keyword-control")
    {
        var notices = new List<string?>();
        media.PropertyChanged += (_, args) => notices.Add(args.PropertyName);
        media.AvailabilityNotice(new object());
        if (notices.Count != 0) failures.Add("foreign availability sender notified current media");
        media.AvailabilityNotice(service);
        if (!notices.SequenceEqual(new[] { "AniBtVisibility", "CanSearchAniBt" }))
            failures.Add("actual availability handler did not notify both properties");
        notices.Clear();
        media.Live = false;
        media.AvailabilityNotice(service);
        if (notices.Count != 0) failures.Add("departed media accepted late availability notification");
        media.Live = true;
        ownershipCases++;
    }
    view.Attach(media, null);
    if (media.Seasons.Any(row => row.Files is not null || row.FilesEpisodes is not null))
        failures.Add("detach retained old file owner");
    files.Cancel();
}
var wallCases = await Momoka.SubscriptionWallFixture.WallTests.RunAsync(failures);
await CheckSearchManagementAsync(failures);
await CheckSubscriptionRefreshAsync(failures);
var statisticsCases = await CheckStatisticsAsync(failures);
var playbackCases = await Momoka.SubscriptionWallFixture.PlaybackOwnerTests.RunAsync(failures);
var navigationCases = await Momoka.SubscriptionWallFixture.NavigationPresentationTests.RunAsync(failures);
Console.WriteLine(JsonSerializer.Serialize(new { production = "Actual subscription VM/card/episode row, actual MediaSeasonsView, verbatim media row source; inert WinUI and metadata owner", network = "none", observations }, new JsonSerializerOptions { WriteIndented = true }));

Console.WriteLine($"{observations.Count} identity edit cases; {failures.Count} failures");
Console.WriteLine($"{ownershipCases} actual availability-handler ownership case completed (foreign/current/departed).");
Console.WriteLine($"{wallCases} subscription-wall cases completed (card update language, poster requests, filter/sort, preference, order, selection, batch, summary language and lifetime, maintenance, maintenance after reattach, banner, polling, full-list refresh gate, card execution, card language, card year/title, list failure).");
Console.WriteLine("Search subscription management checked confirmation, refresh, editing and stale cards.");
Console.WriteLine("Subscription refresh checked original ID, unique replacement and ambiguous replacements without writes.");
if (failures.Count > 0) throw new InvalidOperationException(string.Join("; ", failures));

Console.WriteLine($"{statisticsCases} detail file statistics cases completed (states, filters, failure, recovery, release).");
Console.WriteLine($"{playbackCases} playback owner cases completed (movie and series commands, queue, user/permission revisions, retired scope).");
Console.WriteLine($"{navigationCases} navigation presentation cases completed (source artwork, access cancellation, late image completion and next-attach cleanup).");
var passed = observations.Count + ownershipCases + wallCases + statisticsCases + playbackCases + navigationCases + 2; // Search management and subscription refresh.
Console.WriteLine($"TOTAL {passed}; PASS {passed}; FAIL 0; SKIP 0");

static int? HostSeason(MoviePilotMediaViewModel media) => media.Seasons.SingleOrDefault(row => row.Files is not null)?.Season.Number;

static async Task<int> CheckStatisticsAsync(List<string> failures)
{
    using var handler = new AnonymousSubscriptions();
    handler.SetStatistics(4, 2, 1, 2);
    using var client = new MoviePilotClient(handler);
    using var service = CreateService(client);
    using var files = new MoviePilotSubscriptionsViewModel();
    var original = (await service.SubscriptionsAsync(default)).Single();
    files.Attach(service, original);
    await files.ReloadAsync();
    var count = 0;
    void Check(bool condition, string name)
    {
        count++;
        if (!condition) failures.Add("subscription detail: " + name);
    }
    bool Values(params string[] expected) => files.DetailMetrics.Select(metric => metric.Value).SequenceEqual(expected);
    bool NoPlayback() => !files.PlayFirstCommand.CanExecute(null) && files.PlayFirstName.Length == 0
        && files.PlayFirstCompactLabel.Length == 0
        && files.Episodes.All(row => !row.HasPlayableTarget && !row.PlayCommand.CanExecute(null));
    var view = new MoviePilotMediaSeasonsView();
    var media = new MoviePilotMediaViewModel();
    media.Seed(original, service);
    var season = new MoviePilotMediaSeasonRow(new(1, "First", 4, "", "", null), original, _ => { }, _ => { });
    media.Seasons.Add(season);
    view.Attach(media, files);
    bool FiltersAvailable() => season.FilesHostVisibility == Microsoft.UI.Xaml.Visibility.Visible;
    Check(FiltersAvailable(), "missing file filters when statistics are available");
    var picture = new Microsoft.UI.Xaml.Controls.Border();
    var text = new Microsoft.UI.Xaml.Controls.StackPanel { Column = 1 };
    var grid = new Microsoft.UI.Xaml.Controls.Grid { Children = { picture, text, new Microsoft.UI.Xaml.Controls.StackPanel() } };
    foreach (var (width, visible, expected, stacked) in new (int, bool, double, bool)[]
    {
        (540, true, 144, false), (320, true, 320d / 3, false), (319, true, 144, true),
        (188, true, 132, true), (188, false, 132, false), (188, true, 132, true), (390, true, 130, false)
    })
    {
        picture.Visibility = visible ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        view.ResizeFileRow(grid, width);
        Check(Math.Abs(picture.Width - expected) < 0.01 && Math.Abs(picture.Height - expected * 9 / 16) < 0.01
            && text.Row == (stacked ? 1 : 0) && text.Column == (stacked ? 0 : 1)
            && text.ColumnSpan == (stacked ? 3 : 1) && picture.ColumnSpan == (stacked ? 2 : 1)
            && grid.RowSpacing == (stacked ? 8 : 0), $"file row width {width}, artwork visible {visible}");
    }
    var all = files.Episodes.ToArray();
    var collection = files.Episodes;
    var metrics = files.DetailMetrics;
    Check(Values("2 / 4", "1", "1", "2") && files.LibraryBadge == "部分入库"
        && metrics.Select(metric => metric.Label).SequenceEqual(["订阅进度", "已入库", "待入库", "缺集"])
        && all.Select(row => row.Status).SequenceEqual(["已入库", "已下载 · 待入库", "缺集", "缺集"]),
        "library and download on the same episode must count once");
    Check(files.FileSummary == "已入库 1 / 4" && files.FileRemainder == "未入库 3", "season header totals");
    Check(all.Select(row => row.StatusGlyph).SequenceEqual(["\uE73E", "\uE823", "\uE738", "\uE738"]),
        "episode icons must use the same library-first order as the file dialog");
    Check(NoPlayback() && files.PlaybackHint.Contains("Emby", StringComparison.Ordinal)
        && files.PlaybackHint.Contains("Jellyfin", StringComparison.Ordinal), "library count is not play permission");
    foreach (var (index, numbers) in new (int, int[])[] { (1, [1]), (2, [2, 3, 4]), (3, [2]), (4, [3, 4]), (99, [1, 2, 3, 4]), (0, [1, 2, 3, 4]) })
    {
        files.FilterIndex = index;
        Check(ReferenceEquals(metrics, files.DetailMetrics) && ReferenceEquals(collection, files.Episodes)
            && files.FileSummary == "已入库 1 / 4" && files.FileRemainder == "未入库 3"
            && files.Episodes.Select(row => row.Episode.Number).SequenceEqual(numbers)
            && files.Episodes.All(row => ReferenceEquals(row, all[row.Episode.Number - 1])) && NoPlayback(),
            $"filter {index} mutated the counts or original rows");
    }
    // Keep the same badge, progress and library count. Only the split within the unimported episodes changes.
    files.FilterIndex = 3;
    handler.SetStatistics(4, 2, 1, 3);
    await files.RefreshCommand.ExecuteAsync(null);
    Check(files.LibraryBadge == "部分入库" && Values("2 / 4", "1", "2", "1") && files.FileRemainder == "未入库 3"
        && files.Episodes.Select(row => row.Episode.Number).SequenceEqual([2, 3]) && ReferenceEquals(collection, files.Episodes),
        "refresh with the same badge must replace counts and reapply the pending filter");
    files.FilterIndex = 4;
    Check(files.Episodes.Single().Episode.Number == 4 && files.FileSummary == "已入库 1 / 4" && NoPlayback(),
        "missing filter must exclude both pending episodes after refresh");
    files.FilterIndex = 0;
    handler.SetStatistics(4, 2, 1, 2);
    var initialLanguage = UiText.Language;
    try
    {
        UiText.Language = UiLanguages.English;
        await files.ReloadAsync();
        Check(Values("2 / 4", "1", "1", "2") && files.DetailMetrics.Select(item => item.Label)
            .SequenceEqual(["Progress", "In library", "To import", "Missing"])
            && files.Episodes[1].Status == "Downloaded · Pending import", "compact status headings lost file semantics");
    }
    finally { UiText.Language = initialLanguage; }
    handler.SetStatistics(4, 0, 4, 4);
    await files.ReloadAsync();
    files.FilterIndex = 4;
    Check(Values("4 / 4", "4", "0", "0") && files.LibraryBadge == "已入库" && files.Episodes.Count == 0
        && files.FilterNotice.Contains("没有缺集", StringComparison.Ordinal) && NoPlayback(), "all stored");
    Check(FiltersAvailable() && season.FilesFilterIndex == 4, "empty filter hid the way back to all episodes");
    handler.SetStatistics(4, 3, 0, 1);
    await files.ReloadAsync();
    Check(Values("1 / 4", "0", "1", "3") && files.LibraryBadge == "未入库" && files.Episodes.Count == 3
        && files.PlaybackHint.Length == 0 && NoPlayback(), "pending only");
    handler.FailStatistics = true;
    await files.ReloadAsync();
    Check(Values("1 / 4") && files.Episodes.Count == 0 && files.LibraryBadge.Length == 0 && files.PlaybackHint.Length == 0
        && files.FileRemainder.Length == 0 && files.FileSummary.Contains("未读取成功", StringComparison.Ordinal) && NoPlayback(), "failed read kept stale counts");
    Check(files.NoticeOpen && files.NoticeActionLabel == "重试", "read failure did not offer a retry");
    Check(!service.Available && !FiltersAvailable() && season.HeaderStatus == files.FileSummary && season.FilesRetryCommand is null,
        "offline service left active file controls");
    handler.FailStatistics = false;
    handler.MissingStatistics = true;
    await files.ReloadAsync();
    Check(service.Available && !FiltersAvailable() && season.HeaderStatus == files.FileSummary
        && ReferenceEquals(season.FilesRetryCommand, files.RefreshCommand), "online failure did not offer a retry");
    handler.MissingStatistics = false;
    handler.SetStatistics(4, 2, 1, 2);
    await season.FilesRetryCommand!.ExecuteAsync(null);
    Check(!files.NoticeOpen && files.NoticeActionLabel is null && handler.Writes == 0, "read retry leaked a notice or wrote to server");
    Check(Values("2 / 4", "1", "1", "2") && files.Episodes.Count == 2 && files.FilterIndex == 4 && NoPlayback(), "recovery lost filter");
    Check(FiltersAvailable() && season.FilesFilterIndex == 4 && season.FilesRetryCommand is null, "retry did not restore the same selector");
    handler.SetStatistics(0, 0, 0, 0);
    await files.ReloadAsync();
    Check(Values() && files.LibraryBadge.Length == 0 && files.PlaybackHint.Length == 0 && files.Episodes.Count == 0 && NoPlayback(), "unknown total and no files");
    Check(!FiltersAvailable(), "missing episode range left an empty selector");
    handler.SetStatistics(4, 4, 0, 0);
    await files.ReloadAsync();
    Check(Values("0 / 4", "0", "0", "4") && files.LibraryBadge == "未入库" && files.Episodes.Count == 4
        && files.Episodes.All(row => row.Status == "缺集") && NoPlayback(), "empty episode map with explicit subscription range");
    handler.SetStatistics(4, 2, 1, 2);
    await files.ReloadAsync();
    files.FilterIndex = 0;
    var oldEpisode = files.Episodes[0];
    files.Deleted = true;
    Check(files.DetailMetrics.Count == 0 && files.LibraryBadge.Length == 0 && !oldEpisode.CanSearch && files.Episodes.Count == 0
        && files.PlaybackStatus.Length == 0 && files.FileRemainder.Length == 0 && !FiltersAvailable()
        && files.FileSummary == "这条订阅已取消，已入库文件保留。", "cancel left stale file stats on the media view");
    Check(files.DetailSummaryFacts.Any(fact => fact.Label == "入库情况" && fact.Value == "部分入库")
        && files.DetailSummaryFacts.All(fact => fact.Label is not ("订阅进度" or "订阅季数")), "cancel lost the last library snapshot");
    files.Cancel();
    Check(files.DetailStatus.Length == 0 && files.Selected is null && files.FilterIndex == 0 && Values() && files.PlaybackHint.Length == 0
        && files.FileSummary == "正在读取文件统计…" && files.Episodes.Count == 0 && NoPlayback() && handler.Writes == 0,
        "release, read-only operations");
    return count;
}

static MoviePilotService CreateService(MoviePilotClient client)
{
    var settings = new AppSettings();
    settings.MoviePilot.Enabled = true;
    settings.MoviePilot.Url = "http://round6-subscription.invalid:3001";
    settings.MoviePilot.Username = "anonymous-review";
    var credentials = new MoviePilotCredentials(PassthroughSecretProtector.Instance);
    credentials.SetPassword(settings.MoviePilot, "placeholder");
    return new MoviePilotService(client, credentials, settings);
}

static async Task CheckSubscriptionRefreshAsync(List<string> failures)
{
    using var handler = new AnonymousSubscriptions();
    using var client = new MoviePilotClient(handler);
    using var service = CreateService(client);
    var original = (await service.SubscriptionsAsync(default)).Single();
    using var vm = new MoviePilotSubscriptionsViewModel();
    vm.Attach(service, original);
    var selected = vm.Selected;
    handler.Rows = [handler.Row(13), handler.Row(12)];
    await vm.RefreshAfterMediaChangesAsync();
    if (vm.Deleted || vm.Selected?.Subscription.Id != 12 || !ReferenceEquals(selected, vm.Selected))
        failures.Add("a second match displaced the original subscription");
    handler.Rows = [handler.Row(12, group: "elsewhere"), handler.Row(13), handler.Row(14, season: 0)];
    await vm.RefreshAfterMediaChangesAsync();
    if (vm.Deleted || vm.Selected?.Subscription.Id != 13 || !vm.CanWriteSelected)
        failures.Add("a reused ID in another group displaced the unique replacement");
    handler.Rows = [handler.Row(14), handler.Row(15)];
    await vm.RefreshAfterMediaChangesAsync();
    if (!vm.Deleted || vm.CanWriteSelected || !handler.ReadIds.SequenceEqual(new[] { 12, 13 }) || handler.Writes != 0)
        failures.Add("ambiguous replacement was selected or refresh wrote to the server");
}

static async Task CheckSearchManagementAsync(List<string> failures)
{
    using var handler = new AnonymousSubscriptions();
    using var client = new MoviePilotClient(handler);
    using var service = CreateService(client);
    var card = new MoviePilotSubscriptionCard((await service.SubscriptionsAsync(default)).Single());
    MoviePilotSubscriptionCard? hit = card;
    var refreshed = new List<int?>();
    using var manager = new MoviePilotSubscriptionsViewModel();
    manager.AttachForSearch(service, candidate => ReferenceEquals(candidate, hit), id =>
    {
        refreshed.Add(id);
        if (id == card.Subscription.Id) hit = null;
        return Task.CompletedTask;
    });
    if (!manager.CanManage || !manager.Owns(card) || manager.Owns(new(card.Subscription)))
        failures.Add("search manager did not own only the current hit");

    var confirmations = 0;
    manager.UseConfirm((_, _, _) => { confirmations++; return Task.FromResult(false); });
    if (await manager.ManageAsync(card, MoviePilotSubscriptionAction.Delete) || confirmations != 1
        || handler.Writes != 0 || refreshed.Count != 0)
        failures.Add("cancelling did not leave the current hit unchanged");

    await manager.EditAsync(card, async (subscription, save, _) =>
        await save(MoviePilotSubscriptionEdit.From(subscription) with { Keyword = "edited from search" }));
    if (handler.Writes != 1 || !refreshed.SequenceEqual(new int?[] { null }))
        failures.Add("editing the current hit did not refresh the search list");

    manager.UseConfirm((_, _, _) =>
    {
        hit = null;
        return Task.FromResult(true);
    });
    if (await manager.ManageAsync(card, MoviePilotSubscriptionAction.Delete) || handler.Writes != 1)
        failures.Add("a hit that disappeared while confirming could still be managed");

    hit = card;
    manager.UseConfirm((_, _, _) => Task.FromResult(true));
    if (!await manager.ManageAsync(card, MoviePilotSubscriptionAction.Delete) || handler.Writes != 2
        || !refreshed.SequenceEqual(new int?[] { null, card.Subscription.Id }) || manager.Owns(card))
        failures.Add("confirmed removal did not invalidate the correct search hit");
    manager.Cancel();
    hit = card;
    if (manager.Owns(card) || await manager.ManageAsync(card, MoviePilotSubscriptionAction.Delete) || handler.Writes != 2)
        failures.Add("a released manager could still manage a search hit");
}

internal sealed class AnonymousSubscriptions : HttpMessageHandler
{
    private readonly Dictionary<string, object?> _subscription = new()
    {
        ["id"] = 12,
        ["name"] = "Anonymous series",
        ["type"] = "电视剧",
        ["media_source"] = "themoviedb",
        ["media_id"] = "42",
        ["season"] = 1,
        ["episode_group"] = "",
        ["total_episode"] = 1,
        ["start_episode"] = 1,
        ["state"] = "R"
    };
    internal int Writes { get; private set; }
    internal Dictionary<string, object?>[]? Rows { get; set; }
    internal List<int> ReadIds { get; } = [];
    internal Dictionary<string, object?> Row(int id, string group = "", int season = 1) =>
        new(_subscription) { ["id"] = id, ["episode_group"] = group, ["season"] = season };
    internal bool FailStatistics { get; set; }
    internal bool MissingStatistics { get; set; }
    private Dictionary<string, object>? _episodes;

    internal void SetStoredMovie()
    {
        _subscription["name"] = "Anonymous movie";
        _subscription["type"] = "电影";
        _subscription.Remove("season");
        _subscription.Remove("total_episode");
        _subscription.Remove("start_episode");
        _episodes = new() { ["0"] = new { library = "/library/movie.mkv" } };
    }

    internal void SetStatistics(int total, int lack, int inLibrary, int downloaded)
    {
        _subscription["total_episode"] = total;
        _subscription["lack_episode"] = lack;
        _episodes = [];
        for (var episode = 1; episode <= Math.Max(inLibrary, downloaded); episode++)
            _episodes[episode.ToString()] = new
            {
                library = episode <= inLibrary ? $"/library/{episode}.mkv" : "",
                download = episode <= downloaded ? $"/download/{episode}.mkv" : ""
            };
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("Missing URI");
        if (uri.Host != "round6-subscription.invalid") throw new InvalidOperationException("Only anonymous fixture URI is allowed");
        var path = uri.AbsolutePath.Replace("/api/v1/", "", StringComparison.Ordinal);
        if (path == "login/access-token") return Reply(new { access_token = "placeholder-token" });
        if (path == "subscribe/" && request.Method == HttpMethod.Put)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            foreach (var property in body.RootElement.EnumerateObject()) _subscription[property.Name] = property.Value.Clone();
            Writes++;
            return Reply(new { success = true });
        }
        if (path == "subscribe/") return Reply(Rows ?? [_subscription]);
        if (path == "subscribe/12" && request.Method == HttpMethod.Delete)
        {
            Writes++;
            return Reply(new { success = true });
        }
        if (path.StartsWith("tmdb/", StringComparison.Ordinal)) return Reply(Array.Empty<object>());
        var parts = path.Split('/');
        if (request.Method != HttpMethod.Get || parts is not (["subscribe", _] or ["subscribe", "files", _]) || !int.TryParse(parts[^1], out var id))
            throw new InvalidOperationException("Unexpected anonymous route: " + request.Method + " " + path);
        var current = (Rows ?? [_subscription]).Single(row => row["id"]?.ToString() == parts[^1]);
        if (parts.Length == 2)
        {
            ReadIds.Add(id);
            return Reply(current);
        }
        if (FailStatistics) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        if (MissingStatistics) return Reply(new { subscribe = (object?)null, episodes = new { } });
        return Reply(new
        {
            subscribe = current,
            episodes = _episodes ?? new Dictionary<string, object> { ["1"] = new { title = $"Season {current["season"]} group {current["episode_group"]}", library = Array.Empty<object>(), download = Array.Empty<object>() } }
        });
    }
    private static HttpResponseMessage Reply(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
