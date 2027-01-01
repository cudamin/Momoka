using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using static Momoka.Tests.SubscriptionFixture;

namespace Momoka.Tests;

internal static class SubscribeSettingsTests
{
    internal static void Register(List<(string Name, Func<Task> Run)> cases)
    {
        void Test(string name, Func<Task> test) => cases.Add((name, test));
        Test("详情英文计数的单复数和缺省值，来源相同编号、组请求及文件摘要不串用", async () =>
        {
            var previous = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                using var f = new SubscriptionFixture();
                await f.ConnectAsync();
                using var vm = new MoviePilotMediaViewModel();
                f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path == "media/42"
                    ? FakeMoviePilot.Reply(Json("""
                        {"title":"搜索","type":"电影","media_source":"douban","media_id":"42","tmdb_id":42,"douban_id":"42",
                         "vote_count":1,"runtime":90,"release_dates":[{"type":4,"date":"2026-06-09","iso_code":"JP"}]}
                        """)) : null);
                vm.Attach(f.Service, f.Media("电影", "douban"));
                await vm.ReloadAsync();
                Check.True(vm.Facts.Any(fact => fact.Label == "ID" && fact.Value == "42"));
                Check.True(vm.Facts.Any(fact => fact.Label == "Digital release" && fact.Value == "2026-06-09" && fact.ReleaseCountry == "JP"));
                Check.True(vm.Facts.Any(fact => fact.Label == "Runtime" && fact.Value == "90 min"));
                Check.True(vm.Facts.Any(fact => fact.Label == "Ratings" && fact.Value == "1 vote"));
                f.Http.Groups = Json("""
                    [{"id":"only","name":"搜索","episode_count":1},{"id":"few","name":"电影","group_count":1}]
                    """);
                f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path switch
                {
                    "media/42" => FakeMoviePilot.Reply(Json("""
                        {"title":"搜索","type":"电视剧","media_source":"themoviedb","media_id":"42","episode_run_time":[0,"invalid"],
                         "number_of_seasons":1,"number_of_episodes":1,"vote_count":0,"season_info":[{"season_number":1,"episode_count":1}]}
                        """)),
                    "tmdb/42/7" => FakeMoviePilot.Reply(Json("[]")),
                    _ => null
                });
                vm.Attach(f.Service, f.Media());
                await vm.ReloadAsync();
                Check.True(vm.Facts.Select(fact => fact.Value).SequenceEqual(new[] { "1 season", "1 episode" }));
                Check.True(vm.Groups.Select(row => row.Summary).SequenceEqual(new[] { "1 season · 1 ep", "1 episode", "1 season" }));
                var choice = vm.Groups[1];
                Check.Equal("搜索", choice.Label);
                await choice.SwitchCommand.ExecuteAsync(null);
                var row = vm.Seasons.Single();
                await vm.LoadEpisodesAsync(row);
                Check.Equal("?episode_group=only", f.Http.Requests.Single(request => request.Path == "tmdb/42/7").Query);
                Check.Equal("No episode information available", row.EpisodeNotice);
                using var files = new MoviePilotSubscriptionsViewModel();
                row.Files = files;
                row.FilesSummary = "搜索";
                Check.Equal("搜索", row.HeaderStatus);
                row.Files = null;
                Check.Equal("Missing", row.HeaderStatus);
                Check.Equal(0, f.Http.Writes);
            }
            finally { UiText.Language = previous; }
        });
        Test("同一份订阅清单：搜索按季跨组汇总，详情与取消计划只认当前组", async () =>
        {
            using var f = new SubscriptionFixture();
            await f.ConnectAsync();
            f.Http.SearchResults = Json("""
                [{"title":"匿名示例","type":"电视剧","media_source":"themoviedb","media_id":"42","season":1},
                 {"title":"匿名示例","type":"电视剧","media_source":"themoviedb","media_id":"42","season":0},
                 {"title":"匿名示例","type":"电影","media_source":"themoviedb","media_id":"42"}]
                """);
            f.Http.GroupSeasons = Json("""[{"season_number":1,"name":"分组第一季","episode_count":8}]""");
            f.Seed(Subscription(10, group: "group-a"), Subscription(11), Subscription(12, season: 0),
                Subscription(13, source: "douban", season: 0), Subscription(14, type: "电影", season: null),
                Subscription(15, mediaId: "43", season: 0));
            using var search = new MoviePilotSearchViewModel();
            search.Attach(f.Service);
            var opened = new List<int?>();
            search.UseMediaOpener((_, subscription) => opened.Add(subscription?.Id));
            await search.SearchAsync("匿名");
            foreach (var row in search.Results)
            {
                Check.Equal(MoviePilotSubscribeState.Done, row.State);
                search.Open(row);
            }
            Check.True(opened.SequenceEqual(new int?[] { null, 12, 14 }));

            using var picker = Picker(f);
            await picker.ReloadAsync();
            Check.Equal(3, picker.SubscriptionSeasonCount);
            Check.True(picker.MovieSubscription is null);
            Check.Equal("已订阅 2 季", picker.SubscribeLabel);
            var first = picker.Seasons.Single(row => row.Season.Number == 1);
            first.Selected = false;
            Check.Equal(11, picker.Plan().Single().Original!.Id);
            await picker.SelectGroupAsync(picker.Groups.Single(row => row.Group.Id == "group-a"));
            Check.True(picker.IsFullySubscribed);
            Check.Equal(10, picker.Seasons.Single().CurrentSubscription!.Id);
            picker.Seasons.Single().Selected = false;
            Check.Equal(10, picker.Plan().Single().Original!.Id);
            Check.Equal(2, f.Http.Count("GET", "subscribe/"));
            Check.Equal(0, f.Http.Writes);
        });
        Test("重复电影只锁住该作品，核对后原卡恢复，其他作品仍可打开", async () =>
        {
            using var f = new SubscriptionFixture();
            f.Http.SearchResults = Json("""
                [{"title":"同名","type":"电影","media_source":"themoviedb","media_id":"42"},
                 {"title":"同名","type":"电影","media_source":"douban","media_id":"42"}]
                """);
            f.Seed(Subscription(1, type: "电影", season: null), Subscription(2, type: "电影", season: null),
                Subscription(3, type: "电影", season: null, source: "douban"));
            using var search = new MoviePilotSearchViewModel();
            search.Attach(f.Service);
            await search.SearchAsync("同名");
            var first = search.Results[0];
            Check.Equal(MoviePilotSubscribeState.Unknown, first.State);
            Check.True(first.Subscription is null);
            Check.Equal(3, search.Results[1].Subscription!.Id);
            f.Http.Subscriptions.RemoveAt(0);
            await first.SubscribeCommand.ExecuteAsync(null);
            Check.True(ReferenceEquals(first, search.Results[0]));
            Check.Equal(MoviePilotSubscribeState.Done, first.State);
            Check.Equal(2, first.Subscription!.Id);
            Check.Equal(1, f.Http.Count("GET", "media/search"));
            Check.Equal(0, f.Http.Writes);
        });
        Test("详情剧集组的默认项和统计随语言变化，切换仍传原始分组编号", async () =>
        {
            var previous = UiText.Language;
            try
            {
                foreach (var language in new[] { UiLanguages.English, UiLanguages.Chinese })
                {
                    UiText.Language = language;
                    var english = language == UiLanguages.English;
                    using var f = new SubscriptionFixture();
                    await f.ConnectAsync();
                    f.Http.Groups = Json("""
                        [{"id":"group-a","name":"默认","group_count":4,"episode_count":110},
                         {"id":"group-b","name":"搜索 {0}","group_count":1,"episode_count":1},
                         {"id":"group-c","name":""}]
                        """);
                    using var vm = new MoviePilotMediaViewModel();
                    vm.Attach(f.Service, f.Media());
                    await vm.ReloadAsync();
                    var first = vm.Groups[0];
                    Check.Equal(english ? "Default" : "默认", first.Label);
                    Check.Equal(english ? "3 seasons · 22 eps" : "3 季 · 22 集", first.Summary);
                    Check.Equal(english ? "Current episode group · Default" : "当前剧集组 · 默认", first.SwitchName);
                    Check.False(first.SwitchCommand.CanExecute(null));
                    var option = vm.Groups[1];
                    Check.Equal("默认", option.Label);
                    Check.Equal(english ? "4 seasons · 110 eps" : "4 季 · 110 集", option.Summary);
                    Check.Equal(english ? "Switch to episode group · 默认" : "切换到剧集组 · 默认", option.SwitchName);
                    Check.Equal("搜索 {0}", vm.Groups[2].Label);
                    Check.Equal(english ? "1 season · 1 ep" : "1 季 · 1 集", vm.Groups[2].Summary);
                    Check.Equal("group-c", vm.Groups[3].Label);
                    Check.Equal(Visibility.Collapsed, vm.Groups[3].SummaryVisibility);
                    await option.SwitchCommand.ExecuteAsync(null);
                    Check.Equal("group-a", vm.GroupId);
                    Check.Equal(1, f.Http.Count("GET", "media/group/seasons/group-a"));
                    Check.True(vm.Groups[1].IsCurrent && vm.Groups[1].Group.Name == "默认");
                    Check.Equal(7, vm.Seasons.Single().Season.Number);
                    Check.Equal(0, f.Http.Writes);
                }
            }
            finally { UiText.Language = previous; }
        });
        Test("详情订阅键只统计当前剧集组，特别篇也须订阅才算全部", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync();
            f.Seed(Subscription(1), Subscription(2, season: 3), Subscription(3, season: 7, group: "group-a"),
                Subscription(4, season: 0, source: "douban"));
            using var vm = new MoviePilotMediaViewModel();
            vm.Attach(f.Service, f.Media()); await vm.ReloadAsync();
            Check.Equal("已订阅 2 季", vm.SubscribeLabel);
            Check.Equal("\uEB52", vm.SubscribeGlyph); Check.False(vm.IsFullySubscribed);
            var changed = new HashSet<string?>();
            vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
            await vm.SelectGroupAsync(vm.Groups.Single(item => item.Group.Id == "group-a"));
            Check.Equal("已全部订阅", vm.SubscribeLabel);
            Check.Equal("\uEB52", vm.SubscribeGlyph); Check.True(vm.IsFullySubscribed);
            Check.True(changed.Contains(nameof(vm.IsFullySubscribed)) && changed.Contains(nameof(vm.SubscribeLabel)));
            await vm.SelectGroupAsync(vm.Groups.Single(item => item.Group.Id == "group-b"));
            Check.Equal("订阅", vm.SubscribeLabel);
            Check.Equal("\uEB51", vm.SubscribeGlyph); Check.False(vm.IsFullySubscribed);
            Check.True(changed.Contains(nameof(vm.SubscribeGlyph)));
            f.Seed(Subscription(5, season: 0));
            vm.Attach(f.Service, f.Media()); await vm.ReloadAsync();
            Check.Equal("已全部订阅", vm.SubscribeLabel);
            Check.True(vm.IsFullySubscribed);
            Check.Equal(0, f.Http.Writes);
        });
        Test("详情季行、展开的集和入库状态按语言展示，保留上游标题、业务状态与搜索季号", async () =>
        {
            var previous = UiText.Language;
            try
            {
                foreach (var language in new[] { UiLanguages.English, UiLanguages.Chinese })
                {
                    UiText.Language = language;
                    var english = language == UiLanguages.English;
                    using var f = new SubscriptionFixture();
                    await f.ConnectAsync();
                    f.Seed(Subscription(1));
                    f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path == "tmdb/42/3"
                        ? FakeMoviePilot.Reply(Json("""
                            [{"episode_number":1,"name":"搜索","overview":"已暂停","air_date":"电影"},
                             {"episode_number":3,"name":"默认"}]
                            """)) : null);
                    using var vm = new MoviePilotMediaViewModel();
                    (int? Season, int? Episode) search = default;
                    vm.Attach(f.Service, f.Media(), search: (season, episode) => search = (season, episode));
                    await vm.ReloadAsync();
                    var first = vm.Seasons.Single(row => row.Season.Number == 1);
                    Check.Equal(english ? "Season 1" : "第 1 季", first.Title);
                    Check.Equal(english ? "8 episodes" : "8 集", first.EpisodeCountLabel);
                    Check.Equal(english ? "Missing" : "缺失", first.HeaderStatus);
                    Check.Equal("缺失", first.Status);
                    Check.Equal(english ? "Subscribed · Standard" : "已订阅 · 普通订阅", first.SubscribeLabel);
                    var special = vm.Seasons.Single(row => row.Season.Number == 0);
                    Check.Equal(english ? "Season 0 · Specials" : "第 0 季 · 特别篇", special.Title);
                    var third = vm.Seasons.Single(row => row.Season.Number == 3);
                    Check.Equal(english ? "Not subscribed" : "未订阅", third.SubscribeLabel);
                    Check.Equal(english ? "Partly in library · 2 / 12 episodes" : "部分入库 · 2 / 12 集", third.HeaderStatus);
                    Check.Equal("部分入库 · 2 / 12 集", third.Status);
                    await vm.LoadEpisodesAsync(third);
                    Check.Equal("1 - 搜索", third.Episodes[0].Title);
                    Check.Equal("已暂停", third.Episodes[0].Overview);
                    Check.Equal(english ? "电影 · In library" : "电影 · 已入库", third.Episodes[0].Meta);
                    Check.Equal(english ? "Missing" : "缺失", third.Episodes[1].Meta);
                    third.Episodes[1].SearchCommand.Execute(null);
                    Check.True(search == (3, 3));
                    Check.Equal(1, f.Http.Count("GET", "tmdb/42/3"));
                    var one = new MoviePilotMediaSeasonRow(new(9, "搜索", 1, "", "", null), null, _ => { }, _ => { });
                    Check.Equal(english ? "1 episode" : "1 集", one.EpisodeCountLabel);
                    Check.Equal(english ? "Library status unknown" : "入库状态未知", one.HeaderStatus);
                    Check.Equal(0, f.Http.Writes);
                }
            }
            finally { UiText.Language = previous; }
        });
        Test("详情订阅键缺季表时去重计数，不伪造全部订阅", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync();
            f.Http.Seasons = Json("[]");
            f.Seed(Subscription(1, season: 0), Subscription(2, season: 0));
            using var vm = new MoviePilotMediaViewModel();
            vm.Attach(f.Service, f.Media()); await vm.ReloadAsync();
            Check.Equal("已订阅 1 季", vm.SubscribeLabel);
            Check.Equal("\uEB52", vm.SubscribeGlyph); Check.False(vm.IsFullySubscribed);
            Check.Equal(0, f.Http.Writes);
        });
        Test("详情订阅键保留电影取消动作，状态读取失败时不冒充未订阅", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync();
            f.Seed(Subscription(2, type: "电影", source: "douban", season: null), Subscription(3),
                Subscription(1, type: "电影", season: null));
            using var vm = new MoviePilotMediaViewModel();
            vm.Attach(f.Service, f.Media("电影")); await vm.ReloadAsync();
            Check.Equal("取消订阅", vm.SubscribeLabel);
            Check.Equal(1, vm.MovieSubscription!.Id);
            f.Http.Subscriptions.Clear();
            f.Seed(Subscription(4, type: "电影", season: null));
            Check.Equal(1, vm.MovieSubscription!.Id);
            await vm.ReloadAsync();
            Check.Equal(4, vm.MovieSubscription!.Id);
            Check.Equal("\uEB52", vm.SubscribeGlyph); Check.True(vm.IsFullySubscribed);
            f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path == "subscribe/"
                ? FakeMoviePilot.Reply(new { detail = "unavailable" }, HttpStatusCode.ServiceUnavailable) : null);
            await vm.ReloadAsync();
            Check.Equal("订阅状态未知", vm.SubscribeLabel); Check.False(vm.CanInteract);
            Check.True(vm.MovieSubscription is null);
            Check.Equal("\uEB51", vm.SubscribeGlyph); Check.False(vm.IsFullySubscribed);
            Check.Equal(0, f.Http.Writes);
        });
        Test("选季重读失败仍可查看季表，禁止按空清单提交，重试后采用新编号", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync();
            f.Seed(Subscription(1));
            using var vm = Picker(f);
            await vm.ReloadAsync();
            Check.Equal(1, vm.SubscriptionSeasonCount);
            f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path == "subscribe/"
                ? FakeMoviePilot.Reply(new { detail = "unavailable" }, HttpStatusCode.ServiceUnavailable) : null);
            await vm.ReloadAsync();
            Check.Equal(0, vm.SubscriptionSeasonCount);
            Check.Equal("订阅状态未知", vm.SubscribeLabel);
            Check.Equal(3, vm.Seasons.Count);
            Check.True(vm.Seasons.All(row => row.CurrentSubscription is null && !row.Editable));
            vm.Seasons[0].Selected = true;
            Check.False(vm.CanSubmit);
            Check.Equal(0, vm.Plan().Count);
            Check.Equal(MoviePilotSubscribeReportKind.Cancelled, (await vm.SubmitAsync()).Kind);
            f.Http.Before = null;
            f.Http.Subscriptions.Clear();
            f.Seed(Subscription(2));
            await vm.ReloadAsync();
            Check.True(vm.CanInteract);
            Check.Equal(2, vm.Seasons.Single(row => row.Selected).CurrentSubscription!.Id);
            Check.Equal(0, f.Http.Writes);
        });
        Test("旧订阅清单迟到不得覆盖重载后的选季与取消目标", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync();
            using var vm = Picker(f);
            var hold = new TaskCompletionSource<HttpResponseMessage?>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Http.Before = (request, _) => request.Path == "subscribe/" ? hold.Task : Task.FromResult<HttpResponseMessage?>(null);
            var stale = vm.ReloadAsync();
            Check.Equal(1, f.Http.Count("GET", "subscribe/"));
            f.Http.Before = null;
            f.Seed(Subscription(20, season: 0));
            await vm.ReloadAsync();
            var special = vm.Seasons.Single(row => row.Selected);
            hold.SetResult(FakeMoviePilot.Reply(new[] { Subscription(10), Subscription(11, season: 0) }));
            await stale;
            Check.True(ReferenceEquals(special, vm.Seasons.Single(row => row.Selected)));
            Check.Equal(1, vm.SubscriptionSeasonCount);
            Check.Equal(0, special.Season.Number);
            special.Selected = false;
            Check.Equal(20, vm.Plan().Single().Original!.Id);
            Check.Equal(0, f.Http.Writes);
        });
        Test("详情订阅键英文区分单季、多季和全部", async () =>
        {
            var previous = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                using var f = new SubscriptionFixture(); await f.ConnectAsync();
                using var vm = new MoviePilotMediaViewModel();
                vm.Attach(f.Service, f.Media()); await vm.ReloadAsync();
                Check.Equal("Subscribe", vm.SubscribeLabel);
                f.Seed(Subscription(1)); await vm.ReloadAsync();
                Check.Equal("1 season subscribed", vm.SubscribeLabel);
                f.Seed(Subscription(2, season: 3)); await vm.ReloadAsync();
                Check.Equal("2 seasons subscribed", vm.SubscribeLabel);
                f.Seed(Subscription(3, season: 0)); await vm.ReloadAsync();
                Check.Equal("All seasons subscribed", vm.SubscribeLabel);
                Check.Equal(0, f.Http.Writes);
            }
            finally { UiText.Language = previous; }
        });
        Test("订阅详情作品资料只翻标签和数字单位，保留来源值、云标和辅助编号", async () =>
        {
            var previous = UiText.Language;
            try
            {
                foreach (var language in new[] { UiLanguages.English, UiLanguages.Chinese })
                {
                    UiText.Language = language;
                    var english = language == UiLanguages.English;
                    using var f = new SubscriptionFixture();
                    await f.ConnectAsync();
                    using var vm = new MoviePilotMediaViewModel();
                    f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path == "media/42"
                        ? FakeMoviePilot.Reply(Json("""
                            {"title":"搜索","type":"电视剧","media_source":"themoviedb","media_id":"42","tmdb_id":42,
                             "original_title":"播放 {0}\n搜索\n电影","status":"已暂停","first_air_date":"2026-01-01","last_air_date":"2027-01-08",
                             "episode_run_time":[0,"bad","24"],"genres":[{"name":"剧情"}],"number_of_seasons":2,"number_of_episodes":8,
                             "vote_count":1234,"popularity":88.5,"original_language":"ja","production_countries":[{"name":"日本"}],
                             "production_companies":["电影","搜索"],"networks":["富士电视台","TOKYO MX"]}
                            """)) : null);
                    vm.Attach(f.Service, f.Media());
                    await vm.ReloadAsync();
                    Check.Equal(english
                        ? "Original title|Status|Release date|Last aired|Runtime|Type|Seasons|Episodes|Ratings|Popularity|Original language|Country|Production companies|Networks"
                        : "原始标题|状态|上映日期|最近播出|片长|类型|季数|集数|评分人数|热度|原始语言|出品国家|制作公司|播出平台",
                        string.Join('|', vm.Facts.Select(fact => fact.Label)));
                    Check.True(vm.Facts.Select(fact => fact.Value).SequenceEqual(new[]
                    {
                        "播放 {0}\n搜索\n电影", "已暂停", "2026-01-01", "2027-01-08", english ? "24 min/ep" : "24 分钟/集", "剧情",
                        english ? "2 seasons" : "2 季", english ? "8 episodes" : "8 集", english ? "1,234 votes" : "1,234 人",
                        "88.5", "ja", "日本", "电影\n搜索", "富士电视台\nTOKYO MX"
                    }));
                    Check.True(vm.Facts[2].Cloud && vm.Facts[^1].Last && vm.Facts.Count(fact => fact.Last) == 1);
                    Check.Equal("搜索", vm.Detail!.Media.Title);
                    Check.Equal("24 分钟/集", vm.Detail!.Facts.Single(fact => fact.Label == "片长").Value);
                    Check.Equal(0, f.Http.Writes);
                }
            }
            finally { UiText.Language = previous; }
        });
        Test("R08-006 订阅详情AniBT开关双向生效，释放后不接旧通知", async () =>
        {
            using var f = new SubscriptionFixture();
            await f.ConnectAsync();
            using var vm = new MoviePilotMediaViewModel();
            vm.Attach(f.Service, f.Media());
            vm.AniBtSearch = true;
            f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path == "media/42"
                ? FakeMoviePilot.Reply(Json("""
                    {"title":"匿名示例","type":"电视剧","media_source":"themoviedb","media_id":"42",
                     "genres":[{"name":"Animation"}],"original_language":"ja"}
                    """)) : null);
            await vm.ReloadAsync();
            Check.True(vm.CanSearchAniBt);
            var notices = 0;
            vm.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(vm.AniBtVisibility)) notices++; };
            f.Settings.MoviePilot.AniBtEnabled = false;
            Check.Equal(Visibility.Collapsed, vm.AniBtVisibility);
            Check.True(notices > 0);
            f.Settings.MoviePilot.AniBtEnabled = true;
            Check.True(vm.CanSearchAniBt);
            vm.Cancel();
            var after = notices;
            f.Settings.MoviePilot.AniBtEnabled = false;
            Check.Equal(after, notices);
        });
        foreach (var mode in Enum.GetValues<MoviePilotSubscribeMode>())
        {
            Test("按季新增 payload/读回 " + mode, async () =>
            {
                using var f = new SubscriptionFixture();
                var change = Change(f.Media(season: 3), "group-a", mode);
                await f.Service.ApplySubscriptionChangeAsync(change, default);
                var body = f.Http.Requests.Single(item => item.Method == "POST" && item.Path == "subscribe/").Body;
                Check.Equal("themoviedb", body.GetProperty("media_source").GetString());
                Check.Equal("42", body.GetProperty("media_id").GetString());
                Check.Equal("电视剧", body.GetProperty("type").GetString());
                Check.Equal(3, body.GetProperty("season").GetInt32());
                Check.Equal("group-a", body.GetProperty("episode_group").GetString());
                Check.Equal(mode == MoviePilotSubscribeMode.Normal ? 0 : 1, body.GetProperty("best_version").GetInt32());
                Check.Equal(mode == MoviePilotSubscribeMode.FullSeason ? 1 : 0, body.GetProperty("best_version_full").GetInt32());
                Check.False(body.TryGetProperty("year", out _));
                Check.Equal(MoviePilotOperationState.Idle, f.Service.SeasonSubscribeState(change.Media, "group-a"));
                Check.Equal(1, f.Http.Count("GET", "subscribe/100"));
            });
            Test("按季更新 payload 仅编号/模式 " + mode, async () =>
            {
                using var f = new SubscriptionFixture();
                var oldMode = mode == MoviePilotSubscribeMode.Normal ? MoviePilotSubscribeMode.FullSeason : MoviePilotSubscribeMode.Normal;
                f.Seed(Subscription(10, season: 3, group: "group-a", mode: oldMode));
                var original = await f.ExistingAsync(10);
                var change = new MoviePilotSubscribeChange(MoviePilotSubscribeChangeKind.Update, original.Media, "group-a", mode, original);
                await f.Service.ApplySubscriptionChangeAsync(change, default);
                var body = f.Http.Requests.Single(item => item.Method == "PUT").Body;
                Check.Equal(3, body.EnumerateObject().Count());
                Check.Equal(10, body.GetProperty("id").GetInt32());
                Check.Equal(mode == MoviePilotSubscribeMode.Normal ? 0 : 1, body.GetProperty("best_version").GetInt32());
                Check.Equal(mode == MoviePilotSubscribeMode.FullSeason ? 1 : 0, body.GetProperty("best_version_full").GetInt32());
                Check.Equal(mode, MoviePilotSubscriptionPlan.Mode(await f.ExistingAsync(10)));
            });
        }
        Test("身份包含来源/类型/编号/季/组，默认组不取消其他组或隐藏季", () =>
        {
            using var f = new SubscriptionFixture();
            var existing = new[] { Subscription(1), Subscription(2, season: 3), Subscription(3, group: "group-a"), Subscription(4, source: "douban"), Subscription(5, type: "电影", season: null) }
                .Select(item => MoviePilotSubscription.Parse(item)!).ToArray();
            var plan = MoviePilotSubscriptionPlan.Build(f.Media(), "", [new(1, false, MoviePilotSubscribeMode.Normal)], existing);
            Check.Equal(1, plan.Count); Check.Equal(1, plan[0].Original!.Id);
            var keys = existing.Select(MoviePilotSubscriptionIdentity.Of).Distinct().Count();
            Check.Equal(5, keys);
            return Task.CompletedTask;
        });
        Test("默认电视剧订阅模式读取公开配置，未设置或不可读回退普通", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync();
            var media = f.Media(season: 1);
            f.Http.DefaultTvSubscribeConfig = Json("""{"success":true,"data":{"value":{"best_version":1,"best_version_full":0}}}""");
            Check.Equal(MoviePilotSubscribeMode.Episodes, await f.Service.DefaultTvSubscribeModeAsync(media, default));
            f.Http.DefaultTvSubscribeConfig = Json("""{"success":true,"data":{"value":{"best_version":1,"best_version_full":1}}}""");
            Check.Equal(MoviePilotSubscribeMode.FullSeason, await f.Service.DefaultTvSubscribeModeAsync(media, default));
            f.Http.DefaultTvSubscribeConfig = Json("""{"success":true,"data":{"value":null}}""");
            Check.Equal(MoviePilotSubscribeMode.Normal, await f.Service.DefaultTvSubscribeModeAsync(media, default));
            Check.Equal(3, f.Http.Count("GET", "system/setting/public/DefaultTvSubscribeConfig"));
            Check.Equal(0, f.Http.Writes);
        });
        Test("稀疏季/特别篇保持原季号，重复季拒绝", () =>
        {
            using var f = new SubscriptionFixture();
            var plan = MoviePilotSubscriptionPlan.Build(f.Media(), "", [new(0, true, MoviePilotSubscribeMode.Episodes), new(7, true, MoviePilotSubscribeMode.FullSeason)], []);
            Check.Equal(0, plan[0].Media.Season); Check.Equal(7, plan[1].Media.Season);
            return Check.ThrowsAsync<MoviePilotException>(() => Task.FromResult(MoviePilotSubscriptionPlan.Build(f.Media(), "", [new(1, true, MoviePilotSubscribeMode.Normal), new(1, false, MoviePilotSubscribeMode.Normal)], [])));
        });
        foreach (var dimension in new[] { "source", "type", "id", "season", "group" })
            Test("伪造取消身份被拒绝 " + dimension, async () =>
            {
                using var f = new SubscriptionFixture();
                f.Seed(Subscription(1));
                var original = await f.ExistingAsync(1);
                var media = original.Media;
                var group = "";
                switch (dimension)
                {
                    case "source": media = media with { MediaSource = "douban" }; break;
                    case "type": media = media with { Type = "电影", Season = null }; break;
                    case "id": media = media with { MediaId = "99" }; break;
                    case "season": media = media with { Season = 3 }; break;
                    case "group": group = "group-a"; break;
                }
                await Check.ThrowsAsync<MoviePilotOperationBlockedException>(() => f.Service.ApplySubscriptionChangeAsync(new(MoviePilotSubscribeChangeKind.Delete, media, group, MoviePilotSubscribeMode.Normal, original), default));
                Check.Equal(0, f.Http.Writes);
            });
        Test("多季已存在仅取消指定季 ID", async () =>
        {
            using var f = new SubscriptionFixture();
            f.Seed(Subscription(1), Subscription(2, season: 3), Subscription(3, group: "group-a"), Subscription(4, source: "douban"));
            var existing = await f.Service.SubscriptionsAsync(default);
            var change = MoviePilotSubscriptionPlan.Build(f.Media(), "", [new(1, false, MoviePilotSubscribeMode.Normal)], existing).Single();
            await f.Service.ApplySubscriptionChangeAsync(change, default);
            Check.Equal("subscribe/1", f.Http.Requests.Single(FakeMoviePilot.IsWrite).Path);
            Check.Equal("2,3,4", string.Join(',', f.Http.Subscriptions.Select(item => item.GetProperty("id").GetInt32())));
        });
        Test("重复精确身份不选第一条，拒绝写入", async () =>
        {
            using var f = new SubscriptionFixture(); f.Seed(Subscription(1), Subscription(2));
            await Check.ThrowsAsync<MoviePilotException>(() => f.Service.ApplySubscriptionChangeAsync(Change(f.Media(season: 1)), default));
            Check.Equal(0, f.Http.Writes);
        });
        Test("电影直接新增、取消，再新增；不同来源同编号保留", async () =>
        {
            using var f = new SubscriptionFixture();
            f.Seed(Subscription(9, type: "电影", source: "douban", season: null));
            var movie = f.Media("电影");
            await f.Service.ApplyMovieSubscriptionAsync(movie, null, default);
            var current = MoviePilotSubscriptionPlan.Find(movie, "", await f.Service.SubscriptionsAsync(default));
            Check.True(current is not null);
            await f.Service.ApplyMovieSubscriptionAsync(movie, current, default);
            Check.Equal(1, f.Http.Subscriptions.Count); Check.Equal(9, f.Http.Subscriptions[0].GetProperty("id").GetInt32());
            await f.Service.ApplyMovieSubscriptionAsync(movie, null, default);
            Check.Equal(2, f.Http.Count("POST", "subscribe/"));
        });
        Test("新增前已存在同模式：不重复POST", async () =>
        {
            using var f = new SubscriptionFixture(); f.Seed(Subscription(1));
            await f.Service.ApplySubscriptionChangeAsync(Change(f.Media(season: 1)), default);
            Check.Equal(0, f.Http.Writes);
        });
        Test("已提交的订阅只读命中后仍受保护，明确取消后才允许再次新增", async () =>
        {
            using var f = new SubscriptionFixture();
            var change = Change(f.Media(season: 1));
            await f.Service.SubscribeAsync(change.Media, default);
            await f.Service.ApplySubscriptionChangeAsync(change, default);
            Check.Equal(MoviePilotOperationState.Submitted, f.Service.SubscribeState(change.Media));
            Check.Equal(1, f.Http.Writes);
            var original = await f.ExistingAsync(100);
            await f.Service.ManageSubscriptionAsync(original, MoviePilotSubscriptionAction.Delete, default);
            Check.Equal(MoviePilotOperationState.Idle, f.Service.SubscribeState(change.Media));
            await f.Service.ApplySubscriptionChangeAsync(change, default);
            Check.Equal(2, f.Http.Count("POST", "subscribe/"));
            Check.Equal(1, f.Http.Count("DELETE", "subscribe/100"));
        });
        Test("新增前已存在不同模式：不偷改、不POST", async () =>
        {
            using var f = new SubscriptionFixture(); f.Seed(Subscription(1));
            await Check.ThrowsAsync<MoviePilotOperationBlockedException>(() => f.Service.ApplySubscriptionChangeAsync(Change(f.Media(season: 1), mode: MoviePilotSubscribeMode.FullSeason), default));
            Check.Equal(0, f.Http.Writes);
        });
        Test("Service重入：在途只允许一次，读回前仍锁", async () =>
        {
            using var f = new SubscriptionFixture();
            var hold = new TaskCompletionSource<HttpResponseMessage?>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Http.Before = (request, _) => request.Method == "POST" && request.Path == "subscribe/" ? hold.Task : Task.FromResult<HttpResponseMessage?>(null);
            var change = Change(f.Media(season: 1));
            var pending = f.Service.ApplySubscriptionChangeAsync(change, default);
            Check.False(pending.IsCompleted);
            Check.Equal(MoviePilotOperationState.Working, f.Service.SeasonSubscribeState(change.Media));
            await Check.ThrowsAsync<MoviePilotOperationBlockedException>(() => f.Service.ApplySubscriptionChangeAsync(change, default));
            Check.Equal(1, f.Http.Count("POST", "subscribe/"));
            hold.SetResult(null); await pending;
        });
        Test("新增已回执但仍在回读：核对与重复点击都不能解锁，回读成功后才可取消", async () =>
        {
            using var f = new SubscriptionFixture();
            var change = Change(f.Media(season: 1), "group-a");
            var readBack = new TaskCompletionSource<HttpResponseMessage?>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Http.Before = (request, _) => request is { Method: "GET", Path: "subscribe/100" }
                ? readBack.Task : Task.FromResult<HttpResponseMessage?>(null);
            var pending = f.Service.ApplySubscriptionChangeAsync(change, default);
            try
            {
                Check.Equal(1, f.Http.Count("GET", "subscribe/100"));
                f.Service.ConfirmSeasonSubscriptionReviewed(change.Media, change.EpisodeGroup);
                Check.Equal(MoviePilotOperationState.Working, f.Service.SeasonSubscribeState(change.Media, change.EpisodeGroup));
                await Check.ThrowsAsync<MoviePilotOperationBlockedException>(() => f.Service.ApplySubscriptionChangeAsync(change, default));
                Check.Equal(1, f.Http.Count("GET", "subscribe/"));
                Check.Equal(1, f.Http.Writes);
            }
            finally { readBack.TrySetResult(null); await pending; }
            Check.Equal(MoviePilotOperationState.Idle, f.Service.SeasonSubscribeState(change.Media, change.EpisodeGroup));
            var original = await f.ExistingAsync(100);
            await f.Service.ApplySubscriptionChangeAsync(change with { Kind = MoviePilotSubscribeChangeKind.Delete, Original = original }, default);
            Check.Equal(1, f.Http.Count("DELETE", "subscribe/100"));
            Check.Equal(0, f.Http.Subscriptions.Count);
        });
        Test("同季两组都未取得编号：只核对一组仍不可重发，全部核对后按现状恢复", async () =>
        {
            using var f = new SubscriptionFixture();
            f.Http.NoId = true;
            var a = Change(f.Media(season: 1), "group-a");
            var b = a with { EpisodeGroup = "group-b" };
            var hold = new TaskCompletionSource<HttpResponseMessage?>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Http.Before = (request, _) => request is { Method: "POST", Path: "subscribe/" }
                && request.Body.GetProperty("episode_group").GetString() == a.EpisodeGroup
                    ? hold.Task : Task.FromResult<HttpResponseMessage?>(null);
            var first = f.Service.ApplySubscriptionChangeAsync(a, default);
            try
            {
                Check.False(first.IsCompleted);
                await Check.ThrowsAsync<MoviePilotException>(() => f.Service.ApplySubscriptionChangeAsync(b, default));
                Check.Equal(MoviePilotOperationState.Working, f.Service.SeasonSubscribeState(a.Media, a.EpisodeGroup));
                Check.Equal(MoviePilotOperationState.Uncertain, f.Service.SeasonSubscribeState(b.Media, b.EpisodeGroup));
            }
            finally { hold.TrySetResult(null); await Check.ThrowsAsync<MoviePilotException>(() => first); }
            Check.Equal(2, f.Http.Writes);
            var requests = f.Http.Requests.Count;
            f.Service.ConfirmSeasonSubscriptionReviewed(b.Media, b.EpisodeGroup);
            await Check.ThrowsAsync<MoviePilotOperationBlockedException>(() => f.Service.ApplySubscriptionChangeAsync(b, default));
            f.Service.ConfirmSeasonSubscriptionReviewed(a.Media, a.EpisodeGroup);
            Check.Equal(requests, f.Http.Requests.Count);
            Check.Equal(MoviePilotOperationState.Idle, f.Service.SeasonSubscribeState(b.Media, b.EpisodeGroup));
            await f.Service.ApplySubscriptionChangeAsync(b, default);
            Check.Equal(2, f.Http.Writes);
            Check.Equal(requests + 1, f.Http.Requests.Count);
        });
        Test("不同剧集组的确定身份独立，正常新增不被其他组状态冒充", async () =>
        {
            using var f = new SubscriptionFixture();
            await f.Service.ApplySubscriptionChangeAsync(Change(f.Media(season: 1), "group-a"), default);
            await f.Service.ApplySubscriptionChangeAsync(Change(f.Media(season: 1), "group-b"), default);
            Check.Equal(2, f.Http.Writes);
            Check.Equal(2, f.Http.Subscriptions.Count);
        });
        Test("回执缺ID：跨组不明锁，其他季仍独立", async () =>
        {
            using var f = new SubscriptionFixture(); f.Http.NoId = true;
            var change = Change(f.Media(season: 1), "group-a");
            await Check.ThrowsAsync<MoviePilotException>(() => f.Service.ApplySubscriptionChangeAsync(change, default));
            await Check.ThrowsAsync<MoviePilotOperationBlockedException>(() => f.Service.ApplySubscriptionChangeAsync(change with { EpisodeGroup = "group-b" }, default));
            Check.Equal(1, f.Http.Writes);
            f.Http.NoId = false;
            await f.Service.ApplySubscriptionChangeAsync(Change(f.Media(season: 3), "group-b"), default);
            Check.Equal(2, f.Http.Writes);
        });
        Test("明确核对只解指定组的不明回执", async () =>
        {
            using var f = new SubscriptionFixture(); f.Http.NoId = true;
            var change = Change(f.Media(season: 1), "group-a");
            await Check.ThrowsAsync<MoviePilotException>(() => f.Service.ApplySubscriptionChangeAsync(change, default));
            f.Service.ConfirmSeasonSubscriptionReviewed(change.Media, "group-b");
            Check.Equal(MoviePilotOperationState.Uncertain, f.Service.SeasonSubscribeState(change.Media, "group-a"));
            f.Service.ConfirmSeasonSubscriptionReviewed(change.Media, "group-a");
            Check.Equal(MoviePilotOperationState.Idle, f.Service.SeasonSubscribeState(change.Media, "group-a"));
        });
        Test("200错误/未变模式读回不当成功；锁住更新重试", async () =>
        {
            using var f = new SubscriptionFixture(); f.Seed(Subscription(1));
            var original = await f.ExistingAsync(1); f.Http.KeepWrongMode = true;
            var change = new MoviePilotSubscribeChange(MoviePilotSubscribeChangeKind.Update, original.Media, "", MoviePilotSubscribeMode.FullSeason, original);
            await Check.ThrowsAsync<MoviePilotException>(() => f.Service.ApplySubscriptionChangeAsync(change, default));
            Check.True(f.Service.SubscriptionNeedsReview(original));
            await Check.ThrowsAsync<MoviePilotOperationBlockedException>(() => f.Service.ApplySubscriptionChangeAsync(change, default));
            Check.Equal(1, f.Http.Writes);
        });
        Test("DELETE成功但记录仍在：不报取消成功、不继续删其他ID", async () =>
        {
            using var f = new SubscriptionFixture(); f.Seed(Subscription(1), Subscription(2, season: 3)); f.Http.RetainDeleted = true;
            var original = await f.ExistingAsync(1);
            var change = new MoviePilotSubscribeChange(MoviePilotSubscribeChangeKind.Delete, original.Media, "", MoviePilotSubscribeMode.Normal, original);
            await Check.ThrowsAsync<MoviePilotException>(() => f.Service.ApplySubscriptionChangeAsync(change, default));
            Check.Equal(MoviePilotOperationState.Uncertain, f.Service.SeasonSubscribeState(original.Media));
            Check.Equal(1, f.Http.Writes); Check.Equal(2, f.Http.Subscriptions.Count);
        });
        Test("422明确拒绝可重试，不保留不明锁", async () =>
        {
            using var f = new SubscriptionFixture();
            f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(FakeMoviePilot.IsWrite(request) ? FakeMoviePilot.Reply(new { detail = "fixture validation" }, HttpStatusCode.UnprocessableEntity) : null);
            var change = Change(f.Media(season: 1));
            await Check.ThrowsAsync<MoviePilotException>(() => f.Service.ApplySubscriptionChangeAsync(change, default));
            Check.Equal(MoviePilotOperationState.Idle, f.Service.SeasonSubscribeState(change.Media));
            f.Http.Before = null;
            await f.Service.ApplySubscriptionChangeAsync(change, default); Check.Equal(2, f.Http.Writes);
        });
        Test("旧连接订阅不发写，取消令牌不发请求", async () =>
        {
            using var f = new SubscriptionFixture(); f.Seed(Subscription(1));
            var original = await f.ExistingAsync(1); f.Settings.MoviePilot.Username = "new-placeholder";
            await Check.ThrowsAsync<MoviePilotOperationBlockedException>(() => f.Service.ApplySubscriptionChangeAsync(new(MoviePilotSubscribeChangeKind.Delete, original.Media, "", MoviePilotSubscribeMode.Normal, original), default));
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(() => f.Service.ApplySubscriptionChangeAsync(Change(f.Media(season: 1)), cancel.Token));
            Check.Equal(0, f.Http.Writes);
        });
        Test("普通电影payload明确模式且无季号", async () =>
        {
            using var f = new SubscriptionFixture(); await f.Service.ApplyMovieSubscriptionAsync(f.Media("电影"), null, default);
            var body = f.Http.Requests.Single(item => item.Method == "POST" && item.Path == "subscribe/").Body;
            Check.Equal(JsonValueKind.Null, body.GetProperty("season").ValueKind);
            Check.Equal(0, body.GetProperty("best_version").GetInt32()); Check.Equal(0, body.GetProperty("best_version_full").GetInt32());
        });
        Test("非法kind/mode/剧集组/季号均不发请求", async () =>
        {
            using var f = new SubscriptionFixture();
            foreach (var change in new[]
            {
                Change(f.Media(season: 1)) with { Kind = (MoviePilotSubscribeChangeKind)99 },
                Change(f.Media(season: 1), mode: (MoviePilotSubscribeMode)99),
                Change(f.Media("电影"), "group-a"), Change(f.Media(source: "douban", season: 1), "group-a"),
                Change(f.Media(season: -1)), Change(f.Media())
            }) await Check.ThrowsAsync<MoviePilotException>(() => f.Service.ApplySubscriptionChangeAsync(change, default));
            Check.Equal(0, f.Http.Requests.Count);
        });
        Test("读取后订阅身份漂移：不能取消相同ID的其他组", async () =>
        {
            using var f = new SubscriptionFixture(); f.Seed(Subscription(1)); var original = await f.ExistingAsync(1);
            f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path == "subscribe/1"
                ? FakeMoviePilot.Reply(Subscription(1, group: "group-a")) : null);
            await Check.ThrowsAsync<MoviePilotOperationBlockedException>(() => f.Service.ApplySubscriptionChangeAsync(new(MoviePilotSubscribeChangeKind.Delete, original.Media, "", MoviePilotSubscribeMode.Normal, original), default));
            Check.Equal(0, f.Http.Writes);
        });
        Test("提交结果网络不明：实际锁住组/季、不降级重试", async () =>
        {
            using var f = new SubscriptionFixture();
            f.Http.Before = (request, _) => FakeMoviePilot.IsWrite(request) ? Task.FromException<HttpResponseMessage?>(new HttpRequestException("anonymous response lost")) : Task.FromResult<HttpResponseMessage?>(null);
            var change = Change(f.Media(season: 1), "group-a");
            await Check.ThrowsAsync<MoviePilotOperationUncertainException>(() => f.Service.ApplySubscriptionChangeAsync(change, default));
            Check.False(f.Service.Available); Check.Equal(MoviePilotOperationState.Uncertain, f.Service.SeasonSubscribeState(change.Media, "group-a"));
            f.Http.Before = null; await f.ConnectAsync();
            await Check.ThrowsAsync<MoviePilotOperationBlockedException>(() => f.Service.ApplySubscriptionChangeAsync(change, default)); Check.Equal(1, f.Http.Writes);
        });
        Test("写后切换连接：迟到回执不恢复旧可用性", async () =>
        {
            using var f = new SubscriptionFixture();
            var hold = new TaskCompletionSource<HttpResponseMessage?>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Http.Before = (request, _) => FakeMoviePilot.IsWrite(request) ? hold.Task : Task.FromResult<HttpResponseMessage?>(null);
            var media = f.Media(season: 1); var pending = f.Service.ApplySubscriptionChangeAsync(Change(media), default);
            f.Settings.MoviePilot.Username = "other-anonymous"; hold.SetResult(null);
            await Check.ThrowsAsync<MoviePilotOperationUncertainException>(() => pending);
            Check.False(f.Service.Available); Check.False(f.Service.IsCurrentConnection(media.ConnectionStamp)); Check.Equal(1, f.Http.Writes);
        });
        Test("写接口仍拒绝无success裸对象，读取POST允许官方裸统计", async () =>
        {
            using var f = new SubscriptionFixture(); var detail = new MoviePilotMediaDetail(f.Media(), Json("{}"));
            var stats = await f.Service.MediaExistingEpisodesAsync(detail, "", default); Check.Equal(2, stats[3].Count);
            f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(FakeMoviePilot.IsWrite(request) ? FakeMoviePilot.Reply(Json("""{"id":123}""")) : null);
            await Check.ThrowsAsync<MoviePilotOperationUncertainException>(() => f.Service.ApplyMovieSubscriptionAsync(f.Media("电影"), null, default)); Check.Equal(1, f.Http.Writes);
        });
        Test("空或坏统计：官方空对象可缺失，坏对象不能报全缺", async () =>
        {
            using var f = new SubscriptionFixture(); var detail = new MoviePilotMediaDetail(f.Media(), Json("{}"));
            f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path == "mediaserver/exists_remote" ? FakeMoviePilot.Reply(Json("{}")) : null);
            Check.Equal(0, (await f.Service.MediaExistingEpisodesAsync(detail, "", default)).Count);
            f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path == "mediaserver/exists_remote" ? FakeMoviePilot.Reply(Json("""{"error":"unknown"}""")) : null);
            await Check.ThrowsAsync<MoviePilotException>(() => f.Service.MediaExistingEpisodesAsync(detail, "", default));
        });
        SearchTests(Test);
        MediaLoadingTests(Test);
        PickerTests(Test);
    }

    private static MoviePilotSubscribeChange Change(MoviePilotMedia media, string group = "", MoviePilotSubscribeMode mode = MoviePilotSubscribeMode.Normal) =>
        new(MoviePilotSubscribeChangeKind.Add, media, group, mode, null);

    private static void SearchTests(Action<string, Func<Task>> Test)
    {
        Test("搜索电影实际命令不确认/不建对话框，按钮订阅→取消→订阅", async () =>
        {
            ContentDialog.Reset(); using var f = new SubscriptionFixture(); using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service);
            var confirms = 0; var pickers = 0;
            vm.UseConfirm((_, _, _) => { confirms++; return Task.FromResult(true); });
            vm.UseSeasonPicker((_, _) => { pickers++; return Task.FromResult(MoviePilotSubscribeReport.Cancelled); });
            await vm.SearchAsync("匿名"); var row = vm.Results.Single(); Check.Equal("订阅", row.SubscribeLabel);
            await row.SubscribeCommand.ExecuteAsync(null); Check.Equal("取消订阅", row.SubscribeLabel); Check.True(row.CanSubscribe);
            Check.Contains("取消订阅（TMDB）", row.SubscribeAutomationName);
            await row.SubscribeCommand.ExecuteAsync(null); Check.Equal("订阅", row.SubscribeLabel);
            Check.Equal(2, f.Http.Writes); Check.Equal(0, confirms); Check.Equal(0, pickers); Check.Equal(0, ContentDialog.Created);
        });
        Test("搜索已有多季电视剧开picker，不直接取消任何季", async () =>
        {
            using var f = new SubscriptionFixture(); f.Http.SearchResults = Json("""[{"title":"匿名示例","type":"电视剧","media_source":"themoviedb","media_id":"42"}]""");
            f.Seed(Subscription(1), Subscription(2, season: 3)); using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service);
            var opened = 0; vm.UseSeasonPicker((media, _) => { opened++; Check.Equal("电视剧", media.Type); return Task.FromResult(MoviePilotSubscribeReport.Cancelled); });
            await vm.SearchAsync("匿名"); var row = vm.Results.Single(); Check.Contains("选择季", row.SubscribeLabel);
            await row.SubscribeCommand.ExecuteAsync(null); Check.Equal(1, opened); Check.Equal(0, f.Http.Writes); Check.Equal(MoviePilotSubscribeState.Done, row.State);
        });
        Test("季弹窗关窗后才提示成败，提示条写的是它交回的那句话", async () =>
        {
            using var f = new SubscriptionFixture();
            f.Http.SearchResults = Json("""[{"title":"匿名示例","type":"电视剧","media_source":"themoviedb","media_id":"42"}]""");
            using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service);
            var succeed = true; var notifications = 0;
            vm.UseSystemNotification((_, _) => notifications++);
            vm.UseSeasonPicker((_, _) =>
            {
                // 弹窗此刻已经收起来了：这里回的就是「窗外」那一趟的结论。
                return Task.FromResult(succeed
                    ? new MoviePilotSubscribeReport(MoviePilotSubscribeReportKind.Succeeded, "已提交订阅", "《匿名示例》第 1 季 · 普通订阅", InfoBarSeverity.Success)
                    : new MoviePilotSubscribeReport(MoviePilotSubscribeReportKind.Failed, "订阅未完成", "《匿名示例》订阅未提交：匿名拒绝。可以重试。", InfoBarSeverity.Error));
            });
            await vm.SearchAsync("匿名");
            var row = vm.Results.Single();
            await row.SubscribeCommand.ExecuteAsync(null);
            Check.True(vm.NoticeOpen); Check.Equal(InfoBarSeverity.Success, vm.NoticeSeverity);
            Check.Equal("已提交订阅", vm.NoticeTitle); Check.Contains("第 1 季 · 普通订阅", vm.NoticeMessage ?? "");
            Check.Equal(0, notifications);
            succeed = false;
            await row.SubscribeCommand.ExecuteAsync(null);
            Check.Equal(InfoBarSeverity.Error, vm.NoticeSeverity); Check.Contains("订阅未提交", vm.NoticeMessage ?? "");
            // 失败除了页面提示，还要走系统通知（2026-11-13 用户令）。
            Check.Equal(1, notifications);
            Check.Equal(0, f.Http.Writes);
        });
        Test("季弹窗什么都没交回时页面上一个字都不说", async () =>
        {
            using var f = new SubscriptionFixture();
            f.Http.SearchResults = Json("""[{"title":"匿名示例","type":"电视剧","media_source":"themoviedb","media_id":"42"}]""");
            using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service);
            vm.UseSeasonPicker((_, _) => Task.FromResult(MoviePilotSubscribeReport.Cancelled));
            await vm.SearchAsync("匿名");
            await vm.Results.Single().SubscribeCommand.ExecuteAsync(null);
            Check.False(vm.NoticeOpen); Check.Equal(0, f.Http.Writes);
        });
        Test("两张相同身份卡防重复点击，只开一个picker", async () =>
        {
            using var f = new SubscriptionFixture(); f.Http.SearchResults = Json("""[{"title":"匿名示例","type":"电视剧","media_source":"themoviedb","media_id":"42"},{"title":"重复卡","type":"电视剧","media_source":"themoviedb","media_id":"42"}]""");
            using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service);
            var hold = new TaskCompletionSource<MoviePilotSubscribeReport>(TaskCreationOptions.RunContinuationsAsynchronously); var opened = 0;
            vm.UseSeasonPicker((_, _) => { opened++; return hold.Task; }); await vm.SearchAsync("匿名");
            var first = vm.Results[0].SubscribeCommand.ExecuteAsync(null); await vm.Results[1].SubscribeCommand.ExecuteAsync(null);
            Check.Equal(1, opened); hold.SetResult(MoviePilotSubscribeReport.Cancelled); await first; Check.Equal(0, f.Http.Writes);
        });
        Test("电影写失败后实际重读，外部已订阅不显示为重试新增", async () =>
        {
            using var f = new SubscriptionFixture(); using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service); await vm.SearchAsync("匿名");
            var row = vm.Results.Single(); var notifications = 0;
            vm.UseSystemNotification((_, _) => notifications++);
            f.Http.Before = (request, _) =>
            {
                if (!FakeMoviePilot.IsWrite(request)) return Task.FromResult<HttpResponseMessage?>(null);
                f.Seed(Subscription(77, type: "电影", season: null));
                return Task.FromResult<HttpResponseMessage?>(FakeMoviePilot.Reply(new { detail = "fixture rejection" }, HttpStatusCode.UnprocessableEntity));
            };
            await row.SubscribeCommand.ExecuteAsync(null);
            Check.Equal("取消订阅", row.SubscribeLabel); Check.Equal(77, row.Subscription!.Id); Check.True(vm.NoticeOpen);
            Check.Equal(1, notifications);
        });
        Test("搜索状态读取失败，第一次点击仅重读不新增", async () =>
        {
            using var f = new SubscriptionFixture();
            f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Method == "GET" && request.Path == "subscribe/" ? FakeMoviePilot.Reply(new { detail = "fixture forbidden" }, HttpStatusCode.Forbidden) : null);
            using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service); await vm.SearchAsync("匿名");
            var row = vm.Results.Single(); Check.Equal(MoviePilotSubscribeState.Unknown, row.State); f.Http.Before = null;
            await row.SubscribeCommand.ExecuteAsync(null); Check.Equal(0, f.Http.Writes); Check.Equal(MoviePilotSubscribeState.Idle, row.State);
        });
        Test("断线当场清搜索结果、旧命令不写", async () =>
        {
            using var f = new SubscriptionFixture(); using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service); await vm.SearchAsync("匿名");
            var row = vm.Results.Single(); f.Settings.MoviePilot.Enabled = false; Check.Equal(0, vm.Results.Count);
            await row.SubscribeCommand.ExecuteAsync(null); Check.Equal(0, f.Http.Writes);
        });
        Test("离页后迟到picker不回写新结果，不误取消电影", async () =>
        {
            using var f = new SubscriptionFixture(); f.Http.SearchResults = Json("""[{"title":"匿名示例","type":"电视剧","media_source":"themoviedb","media_id":"42"}]""");
            using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service);
            var hold = new TaskCompletionSource<MoviePilotSubscribeReport>(TaskCreationOptions.RunContinuationsAsynchronously); vm.UseSeasonPicker((_, _) => hold.Task);
            await vm.SearchAsync("匿名"); var old = vm.Results.Single(); var pending = old.SubscribeCommand.ExecuteAsync(null);
            vm.Cancel(); f.Http.SearchResults = Json("""[{"title":"新电影","type":"电影","media_source":"douban","media_id":"42"}]""");
            await vm.SearchAsync("新词"); var fresh = vm.Results.Single(); hold.SetResult(MoviePilotSubscribeReport.Cancelled); await pending;
            Check.True(ReferenceEquals(fresh, vm.Results.Single())); Check.Equal(MoviePilotSubscribeState.Idle, fresh.State); Check.Equal(0, f.Http.Writes);
        });
        Test("电影不明结果的显式恢复键只读，恢复后可明确取消", async () =>
        {
            using var f = new SubscriptionFixture(); f.Http.NoId = true; using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service); await vm.SearchAsync("匿名");
            var row = vm.Results.Single(); await row.SubscribeCommand.ExecuteAsync(null); Check.Equal(Visibility.Visible, row.ReviewVisibility); Check.True(row.CanReview);
            await row.ReviewCommand.ExecuteAsync(null); Check.Equal(1, f.Http.Writes); Check.Equal("取消订阅", row.SubscribeLabel); Check.Equal(Visibility.Collapsed, row.ReviewVisibility);
            await row.SubscribeCommand.ExecuteAsync(null); Check.Equal(2, f.Http.Writes); Check.Equal("订阅", row.SubscribeLabel);
        });
        Test("电影重入：同一键还在读回，重复执行不反向取消", async () =>
        {
            using var f = new SubscriptionFixture(); using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service); await vm.SearchAsync("匿名");
            var hold = new TaskCompletionSource<HttpResponseMessage?>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Http.Before = (request, _) => FakeMoviePilot.IsWrite(request) ? hold.Task : Task.FromResult<HttpResponseMessage?>(null);
            var row = vm.Results.Single(); var pending = row.SubscribeCommand.ExecuteAsync(null); Check.False(row.CanSubscribe);
            await row.SubscribeCommand.ExecuteAsync(null); Check.Equal(1, f.Http.Writes); hold.SetResult(null); await pending;
            Check.Equal("取消订阅", row.SubscribeLabel); Check.Equal(1, f.Http.Writes);
        });
        Test("同步Busy通知重入新查询，旧请求不覆盖代次与电影按钮", async () =>
        {
            using var f = new SubscriptionFixture(); using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service);
            Task? replacement = null; var once = false;
            vm.PropertyChanged += (_, args) =>
            {
                if (!once && args.PropertyName == nameof(vm.Busy) && vm.Busy)
                {
                    once = true; replacement = vm.SearchAsync("新词");
                }
            };
            await vm.SearchAsync("旧词"); await replacement!;
            var row = vm.Results.Single(); await row.SubscribeCommand.ExecuteAsync(null); Check.Equal("取消订阅", row.SubscribeLabel);
            Check.Equal(1, f.Http.Count("GET", "media/search")); Check.Equal(1, f.Http.Writes);
        });
        Test("排队断线旧通知不清后来新查询", async () =>
        {
            using var f = new SubscriptionFixture(); using var vm = new MoviePilotSearchViewModel(); var queue = new Queue<Action>(); vm.Attach(f.Service, queue.Enqueue);
            await vm.SearchAsync("旧词"); while (queue.TryDequeue(out var action)) action();
            f.Settings.MoviePilot.Enabled = false; f.Settings.MoviePilot.Enabled = true; await f.ConnectAsync();
            await vm.SearchAsync("新词"); var fresh = vm.Results.Single(); while (queue.TryDequeue(out var action)) action();
            Check.True(ReferenceEquals(fresh, vm.Results.Single())); Check.Equal(0, f.Http.Writes);
        });
        Test("电影收到无ID回执后只准核对，不自动重发或取消", async () =>
        {
            using var f = new SubscriptionFixture(); f.Http.NoId = true; using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service); await vm.SearchAsync("匿名");
            var row = vm.Results.Single(); await row.SubscribeCommand.ExecuteAsync(null); Check.Equal(MoviePilotSubscribeState.Uncertain, row.State);
            await row.SubscribeCommand.ExecuteAsync(null); Check.Equal(1, f.Http.Writes); Check.Equal(MoviePilotSubscribeState.Uncertain, row.State);
        });
        Test("点搜索结果打开对应媒体：唯一订阅随行，多季或未订阅进媒体页", async () =>
        {
            using var f = new SubscriptionFixture();
            f.Seed(Subscription(7, type: "电影", season: null));
            using var vm = new MoviePilotSearchViewModel(); vm.Attach(f.Service);
            var opened = new List<(MoviePilotMedia Media, MoviePilotSubscription? Subscription)>();
            vm.UseMediaOpener((media, subscription) => opened.Add((media, subscription)));
            await vm.SearchAsync("匿名");
            var movie = vm.Results.Single();
            vm.Open(movie);
            Check.Equal(1, opened.Count); Check.Equal(7, opened[0].Subscription!.Id);
            Check.Equal(movie.Media, opened[0].Media);

            // 不在当前结果集里的旧卡不打开。
            await vm.SearchAsync("");
            vm.Open(movie);
            Check.Equal(1, opened.Count);

            // 电视剧只对得上一条订阅：连同订阅一起打开订阅详情。
            f.Http.SearchResults = Json("""[{"title":"匿名示例","type":"电视剧","media_source":"themoviedb","media_id":"43"}]""");
            f.Seed(Subscription(8, type: "电视剧", mediaId: "43", season: 1));
            await vm.SearchAsync("匿名");
            var series = vm.Results.Single();
            vm.Open(series);
            Check.Equal(2, opened.Count); Check.Equal(8, opened[1].Subscription!.Id);

            // 同一部剧有多季订阅：没有唯一订阅，交给媒体页。
            f.Http.SearchResults = Json("""[{"title":"匿名示例","type":"电视剧","media_source":"themoviedb","media_id":"44"}]""");
            f.Seed(Subscription(9, type: "电视剧", mediaId: "44", season: 1), Subscription(10, type: "电视剧", mediaId: "44", season: 2));
            await vm.SearchAsync("匿名");
            vm.Open(vm.Results.Single());
            Check.Equal(3, opened.Count); Check.True(opened[2].Subscription is null);

            // 断线后旧卡不再打开。
            f.Settings.MoviePilot.Enabled = false;
            vm.Open(series);
            Check.Equal(3, opened.Count);
        });
    }

    private static void MediaLoadingTests(Action<string, Func<Task>> Test)
    {
        ConnectedPosterTests(Test);
        Test("电影连接封面在相同地址重复刷新时保留同一张图且不重新取图", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync();
            const string posterUrl = "https://images.invalid/connected-movie.jpg";
            var media = f.Media("电影") with { PosterUrl = posterUrl };
            f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path == "media/42"
                ? FakeMoviePilot.Reply(new { title = media.Title, type = media.Type, media_source = media.MediaSource, media_id = media.MediaId, poster_path = posterUrl })
                : null);
            using var vm = new MoviePilotMediaViewModel();
            vm.Attach(f.Service, media);
            var seed = new BitmapImage { PixelWidth = 170, PixelHeight = 255 };
            Check.True(UseConnectedPoster(vm, media, seed));
            var fetches = 0;
            Func<string, CancellationToken, Task<byte[]>> fetch = (_, _) => { fetches++; return Task.FromResult<byte[]>([1, 2, 3]); };
            typeof(MoviePilotMediaViewModel).GetField("_fetchImage", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, fetch);
            for (var reload = 0; reload < 2; reload++)
            {
                await vm.ReloadAsync();
                Check.True(vm.Detail is not null);
                Check.True(ReferenceEquals(seed, vm.Poster), "同地址的连接封面不能在落位后被第二张图替换");
                Check.False(vm.PosterPending);
                Check.Equal(0, fetches);
            }
            Check.Equal(0, f.Http.Writes);
        });
        Test("订阅详情首载与刷新显示顶部进度，局部封面仅在首载等待时显示流光", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync();
            var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Http.Before = async (request, _) =>
            {
                if (request.Method == "GET" && request.Path == "media/42") await hold.Task;
                return null;
            };
            using var vm = new MoviePilotMediaViewModel();
            vm.Attach(f.Service, f.Media());
            var loading = vm.ReloadAsync();
            Check.True(vm.InitialLoading); Check.Equal(Visibility.Visible, vm.BusyVisibility);
            Check.True(vm.PosterPending); Check.Equal(Visibility.Collapsed, vm.PosterEmptyVisibility);
            Check.Equal(Visibility.Visible, vm.DetailContentVisibility);
            Check.Equal(f.Media().Display, vm.Title);
            hold.SetResult();
            await loading;
            Check.True(vm.Detail is not null);
            Check.False(vm.InitialLoading); Check.Equal(Visibility.Collapsed, vm.BusyVisibility);
            Check.False(vm.PosterPending); Check.Equal(Visibility.Visible, vm.PosterEmptyVisibility);

            // 已有内容刷新只显示顶部进度，不重新启动空封面的首次加载流光。
            var refresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Http.Before = async (request, _) =>
            {
                if (request.Method == "GET" && request.Path == "media/42") await refresh.Task;
                return null;
            };
            var reloading = vm.ReloadAsync();
            Check.True(vm.Busy); Check.False(vm.InitialLoading);
            Check.Equal(Visibility.Visible, vm.BusyVisibility); Check.False(vm.PosterPending);
            Check.Equal(Visibility.Visible, vm.DetailContentVisibility);
            refresh.SetResult();
            await reloading;
            Check.False(vm.InitialLoading); Check.Equal(Visibility.Collapsed, vm.BusyVisibility);
        });
        Test("片名下只呈现有效的十分制评分，刷新无评分时撤掉旧值", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync();
            double? vote = 8.5;
            f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Method == "GET" && request.Path == "media/42"
                ? FakeMoviePilot.Reply(new { title = "匿名示例", type = "电影", media_source = "themoviedb", media_id = "42", vote_average = vote })
                : null);
            using var vm = new MoviePilotMediaViewModel();
            vm.Attach(f.Service, f.Media("电影"));
            foreach (var value in new double?[] { 8.5, 0, 10, 12, null })
            {
                vote = value;
                await vm.ReloadAsync();
                Check.True(vm.Detail is not null);
                Check.Equal(value is > 0 and <= 10 ? $"★ {value:0.0} / 10" : "", vm.Rating);
            }
        });
        Test("媒体详情读取失败也收起加载动画", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync();
            var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Http.Before = async (request, _) =>
            {
                if (request.Method != "GET" || request.Path != "media/42") return null;
                await hold.Task;
                return FakeMoviePilot.Reply(new { detail = "fixture forbidden" }, HttpStatusCode.Forbidden);
            };
            using var vm = new MoviePilotMediaViewModel();
            vm.Attach(f.Service, f.Media());
            var loading = vm.ReloadAsync();
            Check.True(vm.InitialLoading); Check.True(vm.PosterPending);
            hold.SetResult();
            await loading;
            Check.False(vm.InitialLoading); Check.Equal(Visibility.Collapsed, vm.BusyVisibility);
            Check.False(vm.PosterPending);
            Check.Equal(Visibility.Visible, vm.DetailErrorVisibility);
            Check.Equal(Visibility.Collapsed, vm.DetailContentVisibility);
            Check.True(vm.DetailError.Length > 0);
        });
        Test("首载离页立即停进度与封面流光，迟到详情不能回填", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync();
            var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Http.Before = async (request, _) =>
            {
                if (request.Method == "GET" && request.Path == "media/42") await hold.Task;
                return null;
            };
            using var vm = new MoviePilotMediaViewModel();
            vm.Attach(f.Service, f.Media());
            var loading = vm.ReloadAsync();
            Check.True(vm.InitialLoading); Check.True(vm.PosterPending);
            vm.Cancel();
            Check.False(vm.InitialLoading); Check.False(vm.PosterPending);
            Check.Equal(Visibility.Collapsed, vm.BusyVisibility);
            hold.SetResult();
            await loading;
            Check.True(vm.Detail is null); Check.True(vm.Poster is null);
            Check.False(vm.PosterPending); Check.Equal(Visibility.Collapsed, vm.BusyVisibility);
            Check.Equal("", vm.DetailError);
        });
        foreach (var succeeds in new[] { true, false })
        {
            Test("媒体信息先到、封面晚到后停止流光：" + (succeeds ? "成功" : "失败"), async () =>
            {
                using var f = new SubscriptionFixture(); await f.ConnectAsync();
                f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Method == "GET" && request.Path == "media/42"
                    ? FakeMoviePilot.Reply(new { title = "匿名示例", type = "电影", media_source = "themoviedb", media_id = "42", poster_path = "/fixture-poster.jpg" })
                    : null);
                using var vm = new MoviePilotMediaViewModel();
                vm.Attach(f.Service, f.Media("电影"), picker: true);
                var picture = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                // 只替换服务取图边界；生产 ReloadAsync、图像等待和状态通知照常执行。
                Func<string, CancellationToken, Task<byte[]>> fetch = (_, _) => picture.Task;
                typeof(MoviePilotMediaViewModel).GetField("_fetchImage", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, fetch);
                await vm.ReloadAsync();
                Check.True(vm.Detail is not null); Check.False(vm.InitialLoading);
                Check.Equal(Visibility.Collapsed, vm.BusyVisibility);
                Check.True(vm.PosterPending); Check.True(vm.Poster is null);
                Check.Equal(Visibility.Collapsed, vm.PosterEmptyVisibility);
                var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                vm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(vm.PosterPending) && !vm.PosterPending && vm.Detail is not null)
                        stopped.TrySetResult();
                };
                if (succeeds) picture.SetResult([1, 2, 3]);
                else picture.SetException(new IOException("anonymous image fixture failure"));
                await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Check.False(vm.PosterPending);
                Check.Equal(succeeds, vm.Poster is not null);
                Check.Equal(succeeds ? Visibility.Collapsed : Visibility.Visible, vm.PosterEmptyVisibility);
                Check.Equal(Visibility.Collapsed, vm.BusyVisibility);
            });
        }
        foreach (var reenter in new[] { false, true })
        {
            Test("封面等待中离页，迟到图片不回填" + (reenter ? "且不停止新封面流光" : "或复活动画"), async () =>
            {
                using var f = new SubscriptionFixture(); await f.ConnectAsync();
                using var vm = new MoviePilotMediaViewModel();
                vm.Attach(f.Service, f.Media("电影"), picker: true);
                await vm.ReloadAsync();
                var detailProperty = typeof(MoviePilotMediaViewModel).GetProperty(nameof(vm.Detail))!;
                var fetchField = typeof(MoviePilotMediaViewModel).GetField("_fetchImage", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var imagesField = typeof(MoviePilotMediaViewModel).GetField("_detailImages", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var loadImages = typeof(MoviePilotMediaViewModel).GetMethod("LoadHeroImagesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var oldDetail = vm.Detail! with { Media = vm.Detail!.Media with { PosterUrl = "/old-fixture.jpg" } };
                detailProperty.SetValue(vm, oldDetail);
                var oldPicture = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                Func<string, CancellationToken, Task<byte[]>> oldFetch = (_, _) => oldPicture.Task;
                fetchField.SetValue(vm, oldFetch);
                var token = ((CancellationTokenSource)imagesField.GetValue(vm)!).Token;
                var oldLoad = (Task)loadImages.Invoke(vm, [oldDetail, token])!;
                Check.True(vm.PosterPending);
                vm.Cancel();
                Check.False(vm.PosterPending);

                Task? newLoad = null;
                TaskCompletionSource<byte[]>? newPicture = null;
                if (reenter)
                {
                    vm.Attach(f.Service, f.Media("电影"), picker: true);
                    await vm.ReloadAsync();
                    var newDetail = vm.Detail! with { Media = vm.Detail!.Media with { PosterUrl = "/new-fixture.jpg" } };
                    detailProperty.SetValue(vm, newDetail);
                    newPicture = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    Func<string, CancellationToken, Task<byte[]>> newFetch = (_, _) => newPicture.Task;
                    fetchField.SetValue(vm, newFetch);
                    var newToken = ((CancellationTokenSource)imagesField.GetValue(vm)!).Token;
                    newLoad = (Task)loadImages.Invoke(vm, [newDetail, newToken])!;
                    Check.True(vm.PosterPending);
                }
                // 服务边界故意忽略取消，等待真实生产图像方法走完迟到回调。
                oldPicture.SetResult([1, 2, 3]);
                await oldLoad;
                Check.True(vm.Poster is null);
                Check.Equal(reenter, vm.PosterPending);
                if (newLoad is not null)
                {
                    newPicture!.SetResult([4, 5, 6]);
                    await newLoad;
                    Check.True(vm.Poster is not null); Check.False(vm.PosterPending);
                }
            });
        }
    }

    private static void ConnectedPosterTests(Action<string, Func<Task>> Test)
    {
        foreach (var type in new[] { "电影", "电视剧" })
        {
            Test(type + "连接封面连续刷新保持引用且零取图零解码", async () =>
            {
                using var f = new SubscriptionFixture(); await f.ConnectAsync();
                using var h = new ConnectedPosterFixture(f, type);
                var seed = new BitmapImage { PixelWidth = 170, PixelHeight = 255 };
                Check.True(UseConnectedPoster(h.ViewModel, h.Media, seed));
                for (var reload = 0; reload < 2; reload++)
                {
                    await h.ViewModel.ReloadAsync();
                    Check.True(h.ViewModel.Detail is not null);
                    Check.True(ReferenceEquals(seed, h.ViewModel.Poster));
                    Check.False(h.ViewModel.PosterPending);
                    Check.Equal(0, h.Fetched.Count); Check.Equal(0, h.Decodes);
                }
                Check.Equal(0, f.Http.Writes);
            });
            Test(type + "连接封面与详情地址不同仍在本次停留直接复用且零取图零解码", async () =>
            {
                using var f = new SubscriptionFixture(); await f.ConnectAsync();
                using var h = new ConnectedPosterFixture(f, type);
                var seed = new BitmapImage { PixelWidth = 170, PixelHeight = 255 };
                Check.True(UseConnectedPoster(h.ViewModel, h.Media, seed));
                h.PosterUrl = "https://images.invalid/different-detail-poster.jpg";
                for (var reload = 0; reload < 2; reload++)
                {
                    await h.ViewModel.ReloadAsync();
                    Check.Equal(h.PosterUrl, h.ViewModel.Detail?.Media.PosterUrl);
                    Check.True(ReferenceEquals(seed, h.ViewModel.Poster), "本次停留须一直显示点击时的有效来源封面");
                    Check.True(h.ViewModel.HasConnectedPoster, "详情地址变化不能撤销原生转场的来源图资格");
                    Check.False(h.ViewModel.PosterPending);
                    Check.Equal(0, h.Fetched.Count); Check.Equal(0, h.Decodes);
                }
                Check.Equal(0, f.Http.Writes);
            });
        }
        Test("连接封面异址仍复用，重新绑定后正常取图且不能恢复旧种子资格", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync();
            using var h = new ConnectedPosterFixture(f, "电影");
            var seed = new BitmapImage { PixelWidth = 170, PixelHeight = 255 };
            Check.True(UseConnectedPoster(h.ViewModel, h.Media, seed));
            await h.ViewModel.ReloadAsync();
            h.PosterUrl = "https://images.invalid/revised-poster.jpg";
            await h.ViewModel.ReloadAsync();
            Check.True(ReferenceEquals(seed, h.ViewModel.Poster));
            Check.Equal(0, h.Fetched.Count); Check.Equal(0, h.Decodes);
            h.ViewModel.Attach(f.Service, h.Media); h.InstallFetchBoundary();
            await h.ViewModel.ReloadAsync();
            Check.True(h.Fetched.SequenceEqual(new[] { h.PosterUrl })); Check.Equal(1, h.Decodes);
            Check.True(h.ViewModel.Poster is not null && !ReferenceEquals(seed, h.ViewModel.Poster));
            h.ViewModel.Poster = seed;
            h.PosterUrl = h.Media.PosterUrl;
            await h.ViewModel.ReloadAsync();
            Check.True(h.Fetched.SequenceEqual(new[] { "https://images.invalid/revised-poster.jpg", h.Media.PosterUrl! }));
            Check.Equal(2, h.Decodes); Check.False(ReferenceEquals(seed, h.ViewModel.Poster));
            Check.Equal(0, f.Http.Writes);
        });
        foreach (var invalidation in new[] { "替换", "清空", "像素失效" })
        {
            Test("连接封面被" + invalidation + "后同地址仍正常取图", async () =>
            {
                using var f = new SubscriptionFixture(); await f.ConnectAsync();
                using var h = new ConnectedPosterFixture(f, "电影");
                var seed = new BitmapImage { PixelWidth = 170, PixelHeight = 255 };
                Check.True(UseConnectedPoster(h.ViewModel, h.Media, seed));
                if (invalidation == "替换") h.ViewModel.Poster = new() { PixelWidth = 240, PixelHeight = 360 };
                else if (invalidation == "清空") h.ViewModel.Poster = null;
                else seed.PixelHeight = 0;
                await h.ViewModel.ReloadAsync();
                Check.True(h.Fetched.SequenceEqual(new[] { h.Media.PosterUrl! })); Check.Equal(1, h.Decodes);
                Check.True(h.ViewModel.Poster is not null && !ReferenceEquals(seed, h.ViewModel.Poster));
                Check.False(h.ViewModel.PosterPending); Check.Equal(0, f.Http.Writes);
            });
        }
        foreach (var cancelFirst in new[] { false, true })
        {
            Test("连接封面" + (cancelFirst ? "取消后重入" : "同媒体重新绑定") + "撤销上一趟复用资格", async () =>
            {
                using var f = new SubscriptionFixture(); await f.ConnectAsync();
                using var h = new ConnectedPosterFixture(f, "电影");
                var seed = new BitmapImage { PixelWidth = 170, PixelHeight = 255 };
                Check.True(UseConnectedPoster(h.ViewModel, h.Media, seed));
                if (cancelFirst)
                {
                    h.ViewModel.Cancel();
                    Check.True(h.ViewModel.Poster is null);
                    Check.False(UseConnectedPoster(h.ViewModel, h.Media, seed));
                }
                h.ViewModel.Attach(f.Service, h.Media); h.InstallFetchBoundary();
                // 即使其他展示接线又赋回旧引用，新一趟也不能借用上一趟的种子凭据。
                h.ViewModel.Poster = seed;
                await h.ViewModel.ReloadAsync();
                Check.Equal(1, h.Fetched.Count); Check.Equal(1, h.Decodes);
                Check.False(ReferenceEquals(seed, h.ViewModel.Poster)); Check.Equal(0, f.Http.Writes);
            });
        }
        Test("连接封面拒绝连接作品类型季号地址像素和已有封面不匹配", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync();
            using var h = new ConnectedPosterFixture(f, "电视剧");
            var vm = h.ViewModel; var media = h.Media;
            var valid = new BitmapImage { PixelWidth = 170, PixelHeight = 255 };
            foreach (var mismatch in new[]
            {
                media with { ConnectionStamp = "previous-anonymous-connection" },
                media with { MediaSource = "douban" },
                media with { MediaId = "43" },
                media with { Type = "电影" },
                media with { Season = 2 },
                media with { Season = null },
                media with { PosterUrl = "https://images.invalid/other-poster.jpg" }
            })
            {
                Check.False(UseConnectedPoster(vm, mismatch, valid)); Check.True(vm.Poster is null);
            }
            foreach (var picture in new[] { new BitmapImage { PixelWidth = 0, PixelHeight = 255 }, new BitmapImage { PixelWidth = 170, PixelHeight = 0 } })
            {
                Check.False(UseConnectedPoster(vm, media, picture)); Check.True(vm.Poster is null);
            }
            var occupied = new BitmapImage { PixelWidth = 240, PixelHeight = 360 };
            vm.Poster = occupied;
            Check.False(UseConnectedPoster(vm, media, valid)); Check.True(ReferenceEquals(occupied, vm.Poster));
            vm.Poster = null;
            f.Settings.MoviePilot.Enabled = false;
            Check.False(UseConnectedPoster(vm, media, valid)); Check.True(vm.Poster is null);
            Check.Equal(0, h.Fetched.Count); Check.Equal(0, h.Decodes); Check.Equal(0, f.Http.Writes);
        });
        Test("详情已经返回另一封面地址时拒绝迟到的连接封面", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync();
            using var h = new ConnectedPosterFixture(f, "电影");
            h.PosterUrl = "https://images.invalid/current-detail.jpg";
            await h.ViewModel.ReloadAsync();
            h.ViewModel.Poster = null;
            var stale = new BitmapImage { PixelWidth = 170, PixelHeight = 255 };
            Check.False(UseConnectedPoster(h.ViewModel, h.Media, stale)); Check.True(h.ViewModel.Poster is null);
            Check.Equal(1, h.Fetched.Count); Check.Equal(1, h.Decodes); Check.Equal(0, f.Http.Writes);
        });
        Test("同地址封面请求在途时拒绝详情返回后才到的连接封面", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync();
            using var h = new ConnectedPosterFixture(f, "电影");
            var vm = h.ViewModel;
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var picture = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Func<string, CancellationToken, Task<byte[]>> fetch = (url, _) =>
            {
                Check.Equal(h.Media.PosterUrl, url);
                started.TrySetResult();
                return picture.Task;
            };
            typeof(MoviePilotMediaViewModel).GetField("_fetchImage", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, fetch);
            void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(vm.PosterPending) && !vm.PosterPending && vm.Poster?.DecodePixelWidth == 240)
                    applied.TrySetResult();
            }
            vm.PropertyChanged += OnChanged;
            try
            {
                await vm.ReloadAsync();
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Check.True(vm.Detail is not null); Check.True(vm.Poster is null); Check.True(vm.PosterPending);
                var lateSeed = new BitmapImage { PixelWidth = 170, PixelHeight = 255 };
                Check.False(UseConnectedPoster(vm, h.Media, lateSeed), "详情已返回后不得插入会被在途请求再次替换的连接图");
                Check.True(vm.Poster is null);
            }
            finally
            {
                // 红测也释放并等待真实取图尾部，不能把挂起图片任务留给下一项。
                picture.TrySetResult([1, 2, 3]);
                try
                {
                    if (started.Task.IsCompleted) await applied.Task.WaitAsync(TimeSpan.FromSeconds(5));
                }
                finally { vm.PropertyChanged -= OnChanged; }
            }
            Check.True(vm.Poster is not null); Check.False(vm.PosterPending);
            Check.Equal(1, h.Decodes); Check.Equal(0, f.Http.Writes);
        });
        Test("复用来源封面时背景图仍正常取图解码并回填", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync();
            using var h = new ConnectedPosterFixture(f, "电影");
            h.PosterUrl = "https://images.invalid/different-detail-poster.jpg";
            h.BackdropUrl = "https://images.invalid/connected-backdrop.jpg";
            var seed = new BitmapImage { PixelWidth = 170, PixelHeight = 255 };
            Check.True(UseConnectedPoster(h.ViewModel, h.Media, seed));
            var previous = Momoka.Shell.Media.HeroPictureLoader.DecodeEndpoint;
            var pixelDecodes = 0;
            var pixels = new Momoka.Shell.Media.HeroPictureLoader.HeroPixels([1, 2, 3, 4], 1, 1);
            Momoka.Shell.Media.HeroPictureLoader.DecodeEndpoint = (bytes, width, token) =>
            {
                Check.True(bytes.SequenceEqual(new byte[] { 1, 2, 3 })); Check.Equal(1200, width); Check.False(token.IsCancellationRequested);
                pixelDecodes++;
                return Task.FromResult<Momoka.Shell.Media.HeroPictureLoader.HeroPixels?>(pixels);
            };
            try
            {
                await h.ViewModel.ReloadAsync();
                Check.Equal(h.PosterUrl, h.ViewModel.Detail?.Media.PosterUrl);
                Check.True(ReferenceEquals(seed, h.ViewModel.Poster));
                Check.True(h.Fetched.SequenceEqual(new[] { h.BackdropUrl })); Check.Equal(1, h.Decodes); Check.Equal(1, pixelDecodes);
                Check.True(h.ViewModel.Backdrop is { DecodePixelWidth: 1200 });
                Check.True(ReferenceEquals(pixels, h.ViewModel.BackdropPixels));
                Check.False(h.ViewModel.BackdropPending); Check.False(h.ViewModel.PosterPending); Check.Equal(0, f.Http.Writes);
            }
            finally { Momoka.Shell.Media.HeroPictureLoader.DecodeEndpoint = previous; }
        });
    }

    private sealed class ConnectedPosterFixture : IDisposable
    {
        private readonly Action<int>? _previousDecode = Momoka.Shell.Media.PosterLoader.Decoding;
        internal MoviePilotMediaViewModel ViewModel { get; } = new();
        internal MoviePilotMedia Media { get; }
        internal string? PosterUrl { get; set; }
        internal string? BackdropUrl { get; set; }
        internal List<string> Fetched { get; } = [];
        internal int Decodes { get; private set; }

        internal ConnectedPosterFixture(SubscriptionFixture fixture, string type)
        {
            PosterUrl = "https://images.invalid/connected-poster.jpg";
            Media = fixture.Media(type, season: type == "电视剧" ? 1 : null) with { PosterUrl = PosterUrl };
            fixture.Http.Seasons = Json("[]"); fixture.Http.Groups = Json("[]");
            fixture.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path == "media/42"
                ? FakeMoviePilot.Reply(new { title = Media.Title, type = Media.Type, media_source = Media.MediaSource, media_id = Media.MediaId, poster_path = PosterUrl, backdrop_path = BackdropUrl })
                : null);
            ViewModel.Attach(fixture.Service, Media);
            InstallFetchBoundary();
            Momoka.Shell.Media.PosterLoader.Decoding = _ => Decodes++;
        }

        internal void InstallFetchBoundary()
        {
            Func<string, CancellationToken, Task<byte[]>> fetch = (url, _) => { Fetched.Add(url); return Task.FromResult<byte[]>([1, 2, 3]); };
            typeof(MoviePilotMediaViewModel).GetField("_fetchImage", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(ViewModel, fetch);
        }

        public void Dispose()
        {
            Momoka.Shell.Media.PosterLoader.Decoding = _previousDecode;
            ViewModel.Dispose();
        }
    }

    private static bool UseConnectedPoster(MoviePilotMediaViewModel vm, MoviePilotMedia media, BitmapImage picture)
    {
        var accept = typeof(MoviePilotMediaViewModel).GetMethod("UseConnectedPoster", BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, types: [typeof(MoviePilotMedia), typeof(BitmapImage)], modifiers: null);
        Check.True(accept is not null, "详情模型须提供连接封面的受控接收入口");
        return (bool)accept!.Invoke(vm, [media, picture])!;
    }

    private static void PickerTests(Action<string, Func<Task>> Test)
    {
        Test("季设置默认组可见，首播/集数/缺失/模式/按季开关都有状态", async () =>
        {
            using var f = new SubscriptionFixture(); f.Http.Groups = Json("[]"); await f.ConnectAsync(); using var vm = Picker(f);
            await vm.ReloadAsync(); Check.Equal(Visibility.Visible, vm.GroupsVisibility); Check.Equal(1, vm.Groups.Count);
            Check.False(vm.Seasons.Any(row => row.Selected)); Check.False(vm.CanSubmit); Check.Equal("请选择订阅季", vm.SubmitButtonText);
            var row = vm.Seasons.Single(item => item.Season.Number == 1); Check.Equal("缺失", row.Status);
            Check.Contains("8 集", row.Summary); Check.Contains("首播于 2026-07-31", row.Summary);
            row.Selected = true; Check.True(vm.CanSubmit); Check.Equal("提交订阅", vm.SubmitButtonText);
            Check.Equal(Visibility.Collapsed, row.SubscriptionVisibility);
            row.FullMode = true; Check.Equal(2, row.ModeIndex); Check.True(row.FullMode); Check.False(row.NormalMode);
            row.Selected = false; Check.Equal(Visibility.Collapsed, row.SelectedVisibility); Check.False(vm.CanSubmit); Check.Equal("请选择订阅季", vm.SubmitButtonText);
            row.Selected = true; Check.Equal(2, row.ModeIndex);
        });
        Test("入口指定季才预选；已入库季默认全集洗版，其余跟随公开默认模式", async () =>
        {
            using var f = new SubscriptionFixture();
            f.Http.DefaultTvSubscribeConfig = Json("""{"success":true,"data":{"value":{"best_version":1,"best_version_full":0}}}""");
            f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path == "mediaserver/exists_remote"
                ? FakeMoviePilot.Reply(Json("""{"1":[1,2,3,4,5,6,7,8],"3":[1,2],"0":[]}""")) : null);
            await f.ConnectAsync();
            using (var vm = Picker(f))
            {
                await vm.ReloadAsync();
                Check.False(vm.Seasons.Any(row => row.Selected));
                Check.Equal(2, vm.Seasons.Single(row => row.Season.Number == 1).ModeIndex);
                Check.Equal(1, vm.Seasons.Single(row => row.Season.Number == 3).ModeIndex);
                Check.Equal(1, vm.Seasons.Single(row => row.Season.Number == 0).ModeIndex);
            }
            var preselected = new MoviePilotMediaViewModel();
            preselected.Attach(f.Service, f.Media(), picker: true, preselect: 3);
            try
            {
                await preselected.ReloadAsync();
                Check.True(preselected.Seasons.Single(row => row.Season.Number == 3).Selected);
                Check.False(preselected.Seasons.Single(row => row.Season.Number == 1).Selected);
                Check.Equal("提交订阅", preselected.SubmitButtonText);
            }
            finally { preselected.Cancel(); }
        });
        Test("默认订阅配置读取失败仍可打开季选择并按普通订阅", async () =>
        {
            using var f = new SubscriptionFixture();
            f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path == "system/setting/public/DefaultTvSubscribeConfig"
                ? FakeMoviePilot.Reply(new { detail = "not found" }, HttpStatusCode.NotFound) : null);
            await f.ConnectAsync(); using var vm = Picker(f); await vm.ReloadAsync();
            Check.Equal(3, vm.Seasons.Count); Check.Equal(0, vm.Seasons[0].ModeIndex);
            vm.Seasons[0].Selected = true; Check.True(vm.CanSubmit);
        });
        Test("已订阅季保留服务器模式，不被入库状态默认值覆盖", async () =>
        {
            using var f = new SubscriptionFixture();
            f.Seed(Subscription(1, season: 1, mode: MoviePilotSubscribeMode.Normal));
            f.Http.DefaultTvSubscribeConfig = Json("""{"success":true,"data":{"value":{"best_version":1,"best_version_full":1}}}""");
            f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path == "mediaserver/exists_remote"
                ? FakeMoviePilot.Reply(Json("""{"1":[1,2,3,4,5,6,7,8]}""")) : null);
            await f.ConnectAsync(); using var vm = Picker(f); await vm.ReloadAsync();
            var row = vm.Seasons.Single(item => item.Season.Number == 1);
            Check.True(row.Selected); Check.Equal(0, row.ModeIndex); Check.Equal(Visibility.Visible, row.SubscriptionVisibility);
            Check.Contains("已订阅 · 普通订阅", row.SubscribeLabel);
        });
        Test("已有组和多季：季开关/模式来自精确身份，不污染默认组", async () =>
        {
            using var f = new SubscriptionFixture(); f.Seed(Subscription(1, season: 3, mode: MoviePilotSubscribeMode.FullSeason), Subscription(2, group: "group-a"), Subscription(3, source: "douban"));
            await f.ConnectAsync(); using var vm = Picker(f); await vm.ReloadAsync();
            Check.False(vm.Seasons.Single(item => item.Season.Number == 1).Selected);
            var third = vm.Seasons.Single(item => item.Season.Number == 3); Check.True(third.Selected); Check.Equal(2, third.ModeIndex); Check.False(vm.CanSubmit);
            third.Selected = false; var plan = vm.Plan(); Check.Equal(1, plan.Count); Check.Equal(1, plan[0].Original!.Id);
        });
        Test("切组保各组草稿和模式，稀疏季7不改为1", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync(); using var vm = Picker(f); await vm.ReloadAsync();
            var original = vm.Seasons.Single(item => item.Season.Number == 1); original.EpisodesMode = true; original.MarkModePicked();
            await vm.SelectGroupAsync(vm.Groups.Single(item => item.Group.Id == "group-a"));
            Check.Equal(7, vm.Seasons.Single().Season.Number); vm.Seasons.Single().Selected = true; vm.Seasons.Single().FullMode = true; vm.Seasons.Single().MarkModePicked();
            await vm.SelectGroupAsync(vm.Groups.Single(item => item.Group.Id == "")); Check.Equal(1, vm.Seasons.First().Season.Number); Check.Equal(1, vm.Seasons.First().ModeIndex);
            await vm.SelectGroupAsync(vm.Groups.Single(item => item.Group.Id == "group-a")); Check.Equal(2, vm.Seasons.Single().ModeIndex); Check.True(vm.Seasons.Single().Selected);
            Check.Equal(0, f.Http.Writes);
        });
        Test("季列表迟到：切B后A响应不能改组/季/入库状态", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync(); using var vm = Picker(f); await vm.ReloadAsync();
            var hold = new TaskCompletionSource<HttpResponseMessage?>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Http.Before = (request, _) => request.Path == "media/group/seasons/group-a" ? hold.Task : Task.FromResult<HttpResponseMessage?>(null);
            var pending = vm.SelectGroupAsync(vm.Groups.Single(item => item.Group.Id == "group-a")); Check.False(vm.CanSubmit);
            await vm.SelectGroupAsync(vm.Groups.Single(item => item.Group.Id == "group-b")); var row = vm.Seasons.Single();
            hold.SetResult(FakeMoviePilot.Reply(Json("""[{"season_number":99,"episode_count":1}]"""))); await pending;
            Check.Equal("group-b", vm.GroupId); Check.True(ReferenceEquals(row, vm.Seasons.Single())); Check.Equal(7, row.Season.Number);
        });
        Test("失败后真状态回读：第一季已成功不重发，后续季停下可重试", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync(); using var vm = Picker(f); await vm.ReloadAsync();
            vm.Seasons.Single(item => item.Season.Number == 1).Selected = true;
            vm.Seasons.Single(item => item.Season.Number == 3).Selected = true;
            f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Method == "POST" && request.Path == "subscribe/" && request.Body.GetProperty("season").GetInt32() == 3
                ? FakeMoviePilot.Reply(new { detail = "fixture rejection" }, HttpStatusCode.UnprocessableEntity) : null);
            Check.Equal(MoviePilotSubscribeReportKind.Failed, (await vm.SubmitAsync()).Kind); Check.False(vm.Submitted);
            Check.True(vm.Seasons.Single(item => item.Season.Number == 1).CurrentSubscription is not null);
            Check.False(vm.Seasons.Single(item => item.Season.Number == 3).Selected); Check.Contains("重新读取", vm.SubmitSummary);
            f.Http.Before = null; vm.Seasons.Single(item => item.Season.Number == 3).Selected = true;
            Check.Equal(MoviePilotSubscribeReportKind.Succeeded, (await vm.SubmitAsync()).Kind);
            Check.Equal(1, f.Http.Requests.Count(item => item.Method == "POST" && item.Path == "subscribe/" && item.Body.GetProperty("season").GetInt32() == 1));
        });
        Test("picker重入只提交一次；提交中切组无效", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync(); using var vm = Picker(f); await vm.ReloadAsync();
            vm.Seasons.Single(item => item.Season.Number == 1).Selected = true;
            var hold = new TaskCompletionSource<HttpResponseMessage?>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Http.Before = (request, _) => request.Method == "POST" && request.Path == "subscribe/" ? hold.Task : Task.FromResult<HttpResponseMessage?>(null);
            var pending = vm.SubmitAsync(); Check.False(vm.CanSubmit); Check.Equal(Visibility.Visible, vm.SubscribeProgressVisibility);
            Check.Equal(MoviePilotSubscribeReportKind.Cancelled, (await vm.SubmitAsync()).Kind); await vm.SelectGroupAsync(vm.Groups.Single(item => item.Group.Id == "group-a")); Check.Equal("", vm.GroupId);
            hold.SetResult(null); Check.Equal(MoviePilotSubscribeReportKind.Succeeded, (await pending).Kind); Check.Equal(1, f.Http.Writes);
        });
        Test("入库统计错误不显示成缺失，选择模式前不提交", async () =>
        {
            using var f = new SubscriptionFixture();
            f.Http.Before = (request, _) => Task.FromResult<HttpResponseMessage?>(request.Path == "mediaserver/exists_remote" ? FakeMoviePilot.Reply(new { detail = "fixture forbidden" }, HttpStatusCode.Forbidden) : null);
            await f.ConnectAsync(); using var vm = Picker(f); await vm.ReloadAsync();
            var row = vm.Seasons[0]; Check.Equal("入库状态未知", row.Status);
            row.Selected = true; Check.False(vm.CanSubmit); Check.Equal(Visibility.Visible, vm.SeasonStateRetryVisibility);
            row.EpisodesMode = true; row.MarkModePicked(); Check.True(vm.CanSubmit);
            f.Http.Before = null;
            await vm.RetrySeasonStatesAsync();
            Check.Equal("缺失", row.Status); Check.Equal(Visibility.Collapsed, vm.SeasonStateRetryVisibility);
        });
        Test("季读取断线/离页：迟到响应不重建季和可提交按钮", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync(); using var vm = Picker(f); await vm.ReloadAsync();
            var hold = new TaskCompletionSource<HttpResponseMessage?>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Http.Before = (request, _) => request.Path == "media/group/seasons/group-a" ? hold.Task : Task.FromResult<HttpResponseMessage?>(null);
            var pending = vm.SelectGroupAsync(vm.Groups.Single(item => item.Group.Id == "group-a")); vm.Cancel();
            hold.SetResult(null); await pending; Check.Equal(0, vm.Seasons.Count); Check.False(vm.CanSubmit); Check.Equal(0, f.Http.Writes);
        });
        Test("提交同步绑定取消：封存计划不发送，迟到不能成功关闭", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync(); using var vm = Picker(f); await vm.ReloadAsync();
            vm.Seasons.Single(item => item.Season.Number == 1).Selected = true;
            vm.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(vm.Submitting) && vm.Submitting) vm.Cancel(); };
            Check.Equal(MoviePilotSubscribeReportKind.Cancelled, (await vm.SubmitAsync()).Kind); Check.Equal(0, f.Http.Writes); Check.False(vm.CanSubmit);
        });
        Test("已保存组草稿与写后真实模式冲突，review必须采用真实模式", async () =>
        {
            using var f = new SubscriptionFixture(); f.Http.KeepWrongMode = true; await f.ConnectAsync(); using var vm = Picker(f); await vm.ReloadAsync();
            await vm.SelectGroupAsync(vm.Groups.Single(item => item.Group.Id == "group-a")); vm.Seasons.Single().Selected = true; vm.Seasons.Single().FullMode = true; vm.Seasons.Single().MarkModePicked();
            await vm.SelectGroupAsync(vm.Groups.Single(item => item.Group.Id == "")); await vm.SelectGroupAsync(vm.Groups.Single(item => item.Group.Id == "group-a"));
            Check.Equal(MoviePilotSubscribeReportKind.Failed, (await vm.SubmitAsync()).Kind); Check.True(vm.Submitted); Check.Equal(0, vm.Seasons.Single().ModeIndex);
            vm.ReviewConfirmed = true; await vm.ReviewAsync(); Check.Equal(0, vm.Seasons.Single().ModeIndex); Check.False(vm.CanSubmit); Check.Equal(1, f.Http.Writes);
        });
        Test("提交不明后真实订阅可见但不解锁，明确review只读恢复", async () =>
        {
            using var f = new SubscriptionFixture(); f.Http.NoId = true; await f.ConnectAsync(); using var vm = Picker(f); await vm.ReloadAsync();
            vm.Seasons.Single(item => item.Season.Number == 1).Selected = true;
            Check.Equal(MoviePilotSubscribeReportKind.Failed, (await vm.SubmitAsync()).Kind); Check.True(vm.Submitted); Check.False(vm.CanSubmit);
            Check.True(vm.Seasons.Single(item => item.Season.Number == 1).CurrentSubscription is not null); Check.Equal(Visibility.Visible, vm.ReviewVisibility);
            vm.ReviewConfirmed = true; await vm.ReviewAsync(); Check.False(vm.Submitted); Check.False(vm.CanSubmit); Check.Equal(1, f.Http.Writes);
            Check.Equal(MoviePilotOperationState.Idle, f.Service.SeasonSubscribeState(f.Media(season: 1)));
        });
        Test("载入Busy同步离页不读取已释放lifetime、不保留旧季", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync(); using var vm = Picker(f);
            vm.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(vm.Busy) && vm.Busy) vm.Cancel(); };
            await vm.ReloadAsync(); Check.False(vm.CanSubmit); Check.Equal(0, vm.Seasons.Count); Check.Equal(0, f.Http.Count("GET", "media/42"));
        });
        Test("入库统计迟到：A组库状态不污染B组", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync(); using var vm = Picker(f); await vm.ReloadAsync();
            var hold = new TaskCompletionSource<HttpResponseMessage?>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Http.Before = (request, _) => request.Path == "mediaserver/exists_remote" && request.Body.GetProperty("episode_group").GetString() == "group-a"
                ? hold.Task : Task.FromResult<HttpResponseMessage?>(null);
            var pending = vm.SelectGroupAsync(vm.Groups.Single(item => item.Group.Id == "group-a"));
            await vm.SelectGroupAsync(vm.Groups.Single(item => item.Group.Id == "group-b")); var row = vm.Seasons.Single(); Check.Equal("缺失", row.Status);
            hold.SetResult(FakeMoviePilot.Reply(Json("""{"7":[1,2,3,4,5,6,7,8,9,10]}"""))); await pending;
            Check.True(ReferenceEquals(row, vm.Seasons.Single())); Check.Equal("缺失", row.Status);
        });
        Test("外部模式变更后提交不偷覆盖，读取后按钮同步真模式", async () =>
        {
            using var f = new SubscriptionFixture(); f.Seed(Subscription(1)); await f.ConnectAsync(); using var vm = Picker(f); await vm.ReloadAsync();
            vm.Seasons.Single(item => item.Season.Number == 1).FullMode = true;
            f.Http.Subscriptions[0] = Subscription(1, mode: MoviePilotSubscribeMode.Episodes);
            Check.Equal(MoviePilotSubscribeReportKind.Failed, (await vm.SubmitAsync()).Kind); Check.Equal(0, f.Http.Writes);
            Check.Equal(1, vm.Seasons.Single(item => item.Season.Number == 1).ModeIndex); Check.False(vm.Submitted);
        });
        Test("取消对话只读无写；电影误入Show不构造dialog", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync(); ContentDialog.Reset();
            ContentDialog.ShowEndpoint = async dialog => { var picker = (MoviePilotSeasonPicker)dialog; await picker.ViewModel.ReloadAsync(); return ContentDialogResult.None; };
            Check.Equal(MoviePilotSubscribeReportKind.Cancelled, (await MoviePilotSeasonPicker.ShowAsync(new FrameworkElement(), f.Service, f.Media(), "", null)).Kind);
            Check.Equal(0, f.Http.Writes); Check.Equal(1, ContentDialog.Created);
            Check.Equal(MoviePilotSubscribeReportKind.Cancelled, (await MoviePilotSeasonPicker.ShowAsync(new FrameworkElement(), f.Service, f.Media("电影"), "", null)).Kind);
            Check.Equal(1, ContentDialog.Created); ContentDialog.Reset();
        });
        Test("点提交就收窗：不等写入，成败随 ShowAsync 交回", async () =>
        {
            foreach (var fail in new[] { false, true })
            {
                using var f = new SubscriptionFixture(); await f.ConnectAsync(); ContentDialog.Reset();
                f.Http.NoId = fail;
                var closedBeforeWrite = false;
                ContentDialog.ShowEndpoint = async dialog =>
                {
                    var picker = (MoviePilotSeasonPicker)dialog;
                    await picker.ViewModel.ReloadAsync();
                    picker.ViewModel.Seasons.Single(row => row.Season.Number == 1).Selected = true;
                    var args = new ContentDialogButtonClickEventArgs();
                    typeof(MoviePilotSeasonPicker).GetMethod("OnSubmit", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(picker, [picker, args]);
                    // 点下去当场放行关闭，不等提交；此时一个写请求都还没发。
                    Check.False(args.Cancel); Check.Equal(0, f.Http.Writes);
                    closedBeforeWrite = true;
                    return ContentDialogResult.Primary;
                };
                var report = await MoviePilotSeasonPicker.ShowAsync(new FrameworkElement(), f.Service, f.Media(), "", null);
                Check.True(closedBeforeWrite);
                Check.Equal(fail ? MoviePilotSubscribeReportKind.Failed : MoviePilotSubscribeReportKind.Succeeded, report.Kind);
                Check.True(report.NoticeMessage.Contains(fail ? "订阅未提交" : "普通订阅", StringComparison.Ordinal));
                Check.Equal(1, f.Http.Writes);
                ContentDialog.Reset();
            }
        });
        Test("季卡元数据：篇名日期评分拆开，缺数据不伪造", () =>
        {
            var row = new MoviePilotMediaSeasonRow(new(2, "学前篇", 6, "2026-10-30", "", 8), null, _ => { }, _ => { });
            Check.Equal("第 2 季 · 学前篇", row.PickerTitle);
            Check.Equal("首播于 2026年10月30日", row.AirDateText); Check.Equal("★ 8", row.RatingText); Check.Equal("6 集", row.EpisodeCountText);
            var missing = new MoviePilotMediaSeasonRow(new(3, "Season 3", 0, "", "", null), null, _ => { }, _ => { });
            Check.Equal("第 3 季", missing.PickerTitle); Check.Equal(Visibility.Collapsed, missing.RatingVisibility); Check.Equal(Visibility.Collapsed, missing.AirDateVisibility);
            return Task.CompletedTask;
        });
        Test("对话打开期间断线立即隐藏，恢复不接受迟到Primary", async () =>
        {
            using var f = new SubscriptionFixture(); await f.ConnectAsync(); ContentDialog.Reset();
            var hold = new TaskCompletionSource<ContentDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            MoviePilotSeasonPicker? active = null;
            ContentDialog.ShowEndpoint = dialog => { active = (MoviePilotSeasonPicker)dialog; return hold.Task; };
            var pending = MoviePilotSeasonPicker.ShowAsync(new FrameworkElement(), f.Service, f.Media(), "", null);
            Check.True(active is not null); f.Settings.MoviePilot.Enabled = false; Check.True(active!.Hidden);
            f.Settings.MoviePilot.Enabled = true; await f.ConnectAsync(); hold.SetResult(ContentDialogResult.Primary);
            Check.Equal(MoviePilotSubscribeReportKind.Cancelled, (await pending).Kind);
            Check.False(active.ViewModel.CanSubmit); Check.Equal(0, f.Http.Writes); ContentDialog.Reset();
        });
        Test("订阅搜索：移除来源筛选与空列，保留标题和结果计数", () =>
        {
            var xaml = XDocument.Parse(Resource("Production.MoviePilotSearchPanel.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            Check.False(xaml.Descendants().Any(item => (string?)item.Attribute(x + "Name") == "SourceFilter"));
            Check.False(xaml.Descendants().Any(item => (string?)item.Attribute("Header") == "来源"));
            var content = xaml.Descendants().Single(item => (string?)item.Attribute(x + "Name") == "SearchContent");
            var heading = content.Elements().Single(item => (string?)item.Attribute("Grid.Row") == "2");
            Check.Equal("StackPanel", heading.Name.LocalName);
            Check.Equal(2, heading.Elements().Count());
            Check.True(heading.Elements().Any(item => ((string?)item.Attribute("Text"))?.Contains("ViewModel.Heading", StringComparison.Ordinal) == true));
            Check.True(heading.Elements().Any(item => ((string?)item.Attribute("Text"))?.Contains("ViewModel.ResultCount", StringComparison.Ordinal) == true));
            var code = Resource("Production.MoviePilotSearchPanel.xaml.cs");
            Check.False(code.Contains("SourceFilter", StringComparison.Ordinal));
            Check.False(code.Contains("OnSourceChanged", StringComparison.Ordinal));
            return Task.CompletedTask;
        });
        Test("订阅搜索：首次、刷新和清空重搜不发送来源筛选或来源目录请求", async () =>
        {
            using var f = new SubscriptionFixture();
            using var vm = new MoviePilotSearchViewModel();
            vm.Attach(f.Service);
            await vm.SearchAsync(" 匿名 ");
            await vm.ReloadAsync();
            await vm.SearchAsync("");
            Check.Equal(0, vm.Results.Count);
            await vm.SearchAsync("再次");
            var searches = f.Http.Requests.Where(item => item.Method == "GET" && item.Path == "media/search").ToArray();
            Check.Equal(3, searches.Length);
            Check.True(searches.All(item => !item.Query.Contains("media_source", StringComparison.Ordinal)));
            Check.Equal(0, f.Http.Count("GET", "media/source"));
            Check.Equal(0, f.Http.Writes);
        });
        Test("订阅搜索：默认范围返回的同号跨来源结果保持独立身份", async () =>
        {
            using var f = new SubscriptionFixture();
            f.Http.SearchResults = Json("""[{"title":"匿名示例","type":"电影","media_source":"themoviedb","media_id":"42"},{"title":"匿名示例","type":"电影","media_source":"douban","media_id":"42"}]""");
            using var vm = new MoviePilotSearchViewModel();
            vm.Attach(f.Service);
            await vm.SearchAsync("匿名");
            Check.Equal(2, vm.Results.Count);
            Check.Equal("themoviedb", vm.Results[0].Media.MediaSource);
            Check.Equal("douban", vm.Results[1].Media.MediaSource);
            Check.True(vm.Results.All(item => item.Media.MediaId == "42" && item.SourceLabel.Length > 0));
            Check.Equal(0, f.Http.Writes);
        });
        Test("实际XAML合同：取消/下方提交/季开关/三个模式/状态海报可定位", () =>
        {
            var xaml = XDocument.Parse(Resource("Production.MoviePilotSeasonPicker.xaml"));
            var root = xaml.Root!; Check.Equal("取消", (string?)root.Attribute("CloseButtonText"));
            Check.Equal("None", (string?)root.Attribute("DefaultButton"));
            // 2026-11-28 用户令「这下面的按钮怎么这么圆，请跟其他页面统一」：底部主次键接弹窗那一档
            // （32 高、4 DIP 圆角、常规内边距），不再用 22/20 的胶囊。
            // 2026-12-05 弹窗表面统一：三颗键的样式改由 EgDialogSurfaceStyle 统一提供（Styles.xaml
            // 已把 local:MoviePilotSeasonPicker 登记到该样式），弹窗不再各写一份局部样式；统一形状
            // 与主键强调由 Momoka.Tests 的 DialogChromeTests 断言。
            Check.False(root.Attribute("PrimaryButtonStyle") is not null, "主键样式由统一弹窗表面提供");
            Check.False(root.Attribute("CloseButtonStyle") is not null, "关闭键样式由统一弹窗表面提供");
            Check.Contains("SubmitButtonText", root.Attribute("PrimaryButtonText")?.Value ?? "");
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var names = xaml.Descendants().Select(item => (string?)item.Attribute(x + "Name")).ToHashSet();
            foreach (var name in new[] { "SubscribeSeasons", "PickerEpisodeGroups", "SelectSubscribeSeason", "NormalSubscribeMode", "EpisodeUpgradeMode", "FullSeasonUpgradeMode", "RetrySeasonStates" }) Check.True(names.Contains(name), name);
            Check.True(names.Contains("DismissSeasonPicker"));
            // 季卡和开关共享弹窗主题。系统高对比度下保留原生开关，整张卡不能与开关轨道同色。
            Check.True(xaml.Descendants().Any(item => (string?)item.Attribute("Source") == "ms-appx:///Theme/DialogControls.xaml"));
            Check.False(xaml.Descendants().Any(item => (string?)item.Attribute(x + "Key") == "AccentButtonBackground"));
            var controls = XDocument.Parse(Resource("Production.DialogControls.xaml"));
            var palette = XDocument.Parse(Resource("Production.Palette.xaml"));
            XElement Theme(XDocument document, string name) => document.Descendants().Single(item => (string?)item.Attribute(x + "Key") == name);
            var toggle = xaml.Descendants().Single(item => (string?)item.Attribute(x + "Name") == "SelectSubscribeSeason");
            Check.Equal("ToggleSwitch", toggle.Name.LocalName);
            Check.True(toggle.Attribute("Style") is null);
            Check.Equal("{x:Bind Selected, Mode=TwoWay}", (string?)toggle.Attribute("IsOn"));
            Check.Equal("{x:Bind Editable, Mode=OneWay}", (string?)toggle.Attribute("IsEnabled"));
            var implicitSwitch = controls.Descendants().Single(item => (string?)item.Attribute("TargetType") == "ToggleSwitch" && item.Attribute(x + "Key") is null);
            Check.Equal("{StaticResource EgPanelSwitchStyle}", (string?)implicitSwitch.Attribute("BasedOn"));
            foreach (var layer in new[] { xaml.Root!, controls.Root!, Theme(palette, "HighContrast") })
                Check.False(layer.Descendants().Any(item => ((string?)item.Attribute(x + "Key"))?.StartsWith("ToggleSwitchFillOn", StringComparison.Ordinal) == true),
                    "选季开关不得覆盖主调色板或平台高对比度的轨道");
            foreach (var theme in new[] { "Dark", "Light" })
            {
                var track = Theme(palette, theme).Elements().Single(item => (string?)item.Attribute(x + "Key") == "ToggleSwitchFillOn");
                Check.Equal("AccentFillColorDefaultBrush", (string?)track.Attribute("ResourceKey"));
                var card = Theme(controls, theme).Elements().Single(item => (string?)item.Attribute(x + "Key") == "EgPanelAccentSurfaceBrush");
                Check.Equal("EgAccentMutedBrush", (string?)card.Attribute("ResourceKey"));
            }
            var contrast = Theme(controls, "HighContrast");
            Check.True(contrast.Elements().Any(item => (string?)item.Attribute(x + "Key") == "EgPanelAccentSurfaceBrush"
                && (string?)item.Attribute("Color") == "{ThemeResource SystemColorWindowColor}"));
            Check.True(xaml.Descendants().Any(item => ((string?)item.Attribute("Text"))?.Contains("AirDateText", StringComparison.Ordinal) == true
                && (string?)item.Attribute("TextWrapping") == "Wrap"));
            var groups = xaml.Descendants().Single(item => (string?)item.Attribute(x + "Name") == "PickerEpisodeGroups");
            Check.True(groups.Descendants().Any(item => item.Name.LocalName == "StackLayout" && (string?)item.Attribute("Orientation") == "Horizontal"));
            var modes = xaml.Descendants().Single(item => (string?)item.Attribute(x + "Name") == "SeasonModes");
            Check.Equal("Segmented", modes.Name.LocalName);
            Check.Contains("ModeIndex", modes.Attribute("SelectedIndex")?.Value ?? "");
            // 2026-11-13 用户令「弹窗窗口缩小一点」与「参考网页端重新设计卡片」：窄一档，三种订阅方式各带一枚字形。
            var maxWidth = xaml.Descendants().Single(item => (string?)item.Attribute(x + "Key") == "ContentDialogMaxWidth");
            Check.Equal("620", maxWidth.Value);
            foreach (var name in new[] { "NormalSubscribeMode", "EpisodeUpgradeMode", "FullSeasonUpgradeMode" })
            {
                var item = xaml.Descendants().Single(element => (string?)element.Attribute(x + "Name") == name);
                Check.True(item.Elements().Any(element => element.Name.LocalName == "SegmentedItem.Icon"), name + " 没有图标");
            }
            Check.True(xaml.Descendants().Any(item => (string?)item.Attribute(x + "Name") == "ToggleSeasonCard" && (string?)item.Attribute("Click") == "OnToggleSeasonCard"));
            var text = Resource("Production.MoviePilotSearchPanel.xaml.cs"); Check.Contains("UseSeasonPicker", text); Check.Contains("MoviePilotSeasonPicker.ShowAsync", text);
            var page = Resource("Production.MoviePilotSubscriptionPage.xaml.cs")
                + Resource("Production.MoviePilotSubscriptionPage.Lifecycle.cs");
            Check.Contains("ApplyMovieSubscriptionAsync", page);
            // 搜索结果卡可调用（点封面进订阅页）；加载视觉按 2026-11-29 用户令与媒体详情统一。
            var search = XDocument.Parse(Resource("Production.MoviePilotSearchPanel.xaml"));
            var results = search.Descendants().Single(item => (string?)item.Attribute(x + "Name") == "Results");
            Check.Equal("False", (string?)results.Attribute("IsItemInvokedEnabled"));
            Check.True(results.Attribute("ItemInvoked") is null);
            var open = search.Descendants().Single(item => (string?)item.Attribute(x + "Name") == "OpenMedia");
            Check.Equal("OnOpenResult", (string?)open.Attribute("Click"));
            Check.Contains("ViewModel.Open(", text);
            var subscriptionPage = XDocument.Parse(Resource("Production.MoviePilotSubscriptionPage.xaml"));
            var mediaPage = XDocument.Parse(Resource("Production.DetailPage.xaml"));
            var loadingProgress = subscriptionPage.Descendants().Single(item => (string?)item.Attribute(x + "Name") == "DetailLoadingProgress");
            var loadingStatus = subscriptionPage.Descendants().Single(item => (string?)item.Attribute(x + "Name") == "DetailLoadingStatus");
            var mediaProgress = mediaPage.Descendants().Single(item => item.Name.LocalName == "ProgressBar"
                && (string?)item.Attribute("Visibility") == "{x:Bind ViewModel.BusyVisibility, Mode=OneWay}");
            Check.Equal("ProgressBar", loadingProgress.Name.LocalName);
            Check.Equal("{x:Bind MediaViewModel.BusyVisibility, Mode=OneWay}", (string?)loadingProgress.Attribute("Visibility"));
            Check.Equal((string?)mediaProgress.Attribute("IsIndeterminate"), (string?)loadingProgress.Attribute("IsIndeterminate"));
            Check.Equal("False", (string?)loadingStatus.Attribute("IsHitTestVisible"));
            Check.True(ReferenceEquals(loadingProgress.Parent, loadingStatus));
            Check.Equal("StackPanel", loadingStatus.Name.LocalName);
            foreach (var property in new[] { "Margin", "Spacing", "VerticalAlignment" })
                Check.Equal((string?)mediaProgress.Parent!.Attribute(property), (string?)loadingStatus.Attribute(property));
            Check.True(ReferenceEquals(loadingStatus.Parent, subscriptionPage.Root!.Elements().Last()));
            Check.True(ReferenceEquals(loadingStatus.Parent!.Elements().Last(), loadingStatus), "进度应浮在页面最后一层，不占滚动布局行");
            Check.True(loadingStatus.Attribute("Background") is null, "进度容器不能覆盖现有详情内容");

            var poster = subscriptionPage.Descendants().Single(item => (string?)item.Attribute(x + "Name") == "DetailPoster");
            var loadingShimmer = poster.Descendants().Single(item => (string?)item.Attribute(x + "Name") == "DetailPosterShimmer");
            var posterSurface = poster.Descendants().Single(item => (string?)item.Attribute(x + "Name") == "DetailPosterSurface");
            var posterBrush = posterSurface.Descendants().Single(item => (string?)item.Attribute(x + "Name") == "DetailPosterBrush");
            Check.Equal("{x:Bind MediaViewModel.PosterPending, Mode=OneWay}", (string?)loadingShimmer.Attribute("IsActive"));
            Check.Equal("{StaticResource EgPosterCornerRadius}", (string?)loadingShimmer.Attribute("CornerRadius"));
            Check.True(ReferenceEquals(loadingShimmer.Parent, posterSurface.Parent), "封面流光与独立图片表层应为兄弟，避免图片淡入带动占位");
            Check.Equal("{x:Bind MediaViewModel.Poster, Mode=OneWay}", (string?)posterBrush.Attribute("ImageSource"));
            Check.False(subscriptionPage.Descendants().Any(item => (string?)item.Attribute(x + "Name") is "DetailLoading" or "DetailLoadingSkeleton"),
                "订阅页仍保留整页骨架遮层");
            Check.False(subscriptionPage.Descendants().Any(item => item.Name.LocalName == "ProgressRing"),
                "订阅页又用转圈当加载动画");
            return Task.CompletedTask;
        });
        Test("订阅商店档顶部留白与媒体详情同一条顶线，窄档与左右同值", () =>
        {
            // 2026-11-15 用户令「增加详情页/订阅详情页上方的空位」：两页读同一个 StoreHeroTop。
            using var vm = new MoviePilotMediaViewModel { PageWidth = 1200 };
            Check.Equal(DetailHero.StoreHeroTop, vm.HeaderPadding.Top);
            Check.Equal(DetailHero.StorePageInset(1200), vm.HeaderPadding.Left);
            Check.Equal(DetailHero.StorePageInset(1200), vm.HeaderPadding.Right);
            // 2026-11-17 用户令「窄窗口出现亚克力背景时候组件整体向上移一点，左边跟上面的间距要一致」：
            // 窄档顶部读 StoreHeroInsetTop，和左右留白同值；宽窄两档仍和媒体详情页同一条顶线。
            foreach (var width in new[] { 360d, 760d })
            {
                vm.PageWidth = width;
                Check.Equal(DetailHero.StorePageInset(width), vm.HeaderPadding.Top);
                Check.Equal(vm.HeaderPadding.Left, vm.HeaderPadding.Top);
                Check.Equal(DetailHero.StoreHeroInsetTop(width), vm.HeaderPadding.Top);
            }
            vm.PageWidth = 1200;
            // 2026-12-21 沉浸模式退役：订阅详情固定商店版式，不再保留沉浸档 12 的顶线。
            Check.Equal(DetailHero.StoreHeroTop, vm.HeaderPadding.Top);
            return Task.CompletedTask;
        });
        Test("订阅详情连续调宽时列宽不倒退，标题与正文左右对齐", () =>
        {
            using var vm = new MoviePilotMediaViewModel { PageWidth = 360 };
            var previous = vm.HeaderPadding;
            for (var width = 361; width <= 2560; width++)
            {
                vm.PageWidth = width;
                var next = vm.HeaderPadding;
                Check.True(next.Left >= previous.Left && next.Left - previous.Left <= .501);
                Check.True(next.Top >= previous.Top && next.Top - previous.Top <= .501);
                Check.Equal(next.Left, vm.BodySheetPadding.Left);
                Check.Equal(next.Left, vm.BodySheetPadding.Right);
                if (width < DetailHero.StoreWideFloor) Check.Equal(next.Top, next.Left);
                previous = next;
            }
            return Task.CompletedTask;
        });
        Test("订阅详情静态剧照在中等宽度连续转入预告画框，窄窗和宽窗沿用原尺寸", () =>
        {
            using var vm = new MoviePilotMediaViewModel { HeroBandHeight = 470, PageWidth = 759 };
            var last = (vm.StoreBackdropWidth, vm.StoreBackdropHeight, vm.StorePreviewMargin.Right);
            for (var width = 760; width <= 1024; width++)
            {
                vm.PageWidth = width;
                Check.True(Math.Abs(vm.StoreBackdropWidth - last.StoreBackdropWidth) < 4, $"{width} 裁切突变");
                Check.True(Math.Abs(vm.StoreBackdropHeight - last.StoreBackdropHeight) < 3, $"{width} 图底突变");
                Check.True(Math.Abs(vm.StorePreviewMargin.Right - last.Right) < 1, $"{width} 右边距突变");
                Check.Equal(vm.StoreBackdropHeight, vm.StoreAmbientHeight);
                if (width == 760 || vm.StoreWide)
                {
                    Check.Equal(DetailHero.StoreBackdropWidth(width), vm.StoreBackdropWidth);
                    Check.Equal(DetailHero.StoreBackdropHeight(width, vm.HeroBandHeight), vm.StoreBackdropHeight);
                    Check.Equal(DetailHero.StorePreviewRightMargin(width, width), vm.StorePreviewMargin.Right);
                }
                last = (vm.StoreBackdropWidth, vm.StoreBackdropHeight, vm.StorePreviewMargin.Right);
            }
            return Task.CompletedTask;
        });
        Test("订阅详情仅在商店宽版给右侧画面留位，窄窗不留空行", () =>
        {
            using var vm = new MoviePilotMediaViewModel { HeroBandHeight = 250, Backdrop = new() };
            // 2026-12-21 宽窄断点降到 921.6：921 仍是窄窗，921.6 起给右侧画面留位。
            foreach (var width in new[] { 760, 921, 921.6, 922, 1023, 1024, 1025, 1200 })
            {
                vm.PageWidth = width;
                var gap = Math.Max(0, vm.StoreBackdropHeight + DetailHero.StorePreviewGap - vm.HeroBandHeight);
                Check.True(gap > 0, "夹具须覆盖画面高过正文的情况");
                Check.Equal(width < DetailHero.StoreWideFloor ? 0d : Math.Round(gap), vm.StoreTailHeight);
            }
            return Task.CompletedTask;
        });
        Test("订阅详情整列收窄：窗口过 1500 后 170，2K 最大化 2560 时 300", () =>
        {
            // 2026-11-17 用户令「订阅详情页的卡片和媒体详情页的卡片：窗口宽度大于 1500 时卡片和窗口的间距
            // 自动切换为 170，窗口大于 2250 时拉宽窗口不直接切换间距，而是跟随窗口大小调整」；
            // 2026-11-18 补「窗口最宽时卡片和侧边栏的间距为 300」。
            using var vm = new MoviePilotMediaViewModel { PageWidth = 1200, FullWindowWidth = 1200 };
            Check.Equal(DetailHero.StorePageInset(1200), vm.HeaderPadding.Left);
            Check.Equal(DetailHero.StorePageInset(1200), vm.BodySheetPadding.Left);
            vm.PageWidth = 1600;
            vm.FullWindowWidth = 1600;
            Check.Equal(170d, vm.HeaderPadding.Left);
            Check.Equal(170d, vm.HeaderPadding.Right);
            Check.Equal(170d, vm.BodySheetPadding.Left);
            Check.Equal(170d, vm.BodySheetPadding.Right);
            vm.PageWidth = 2560;
            vm.FullWindowWidth = 2560;
            var gap = DetailHero.CardWindowGap(2560);
            Check.Equal(300d, gap);
            // 2026-11-24 用户令「媒体详情页和订阅详情页的卡片最大宽度，要和主页轮播图的最大宽度一致」：
            // 自然宽 1960 过了 1860 的上限，两侧各再收 50，整列停在 1860。
            var capped = gap + DetailHero.StoreCardCapGutter(2560, DetailHero.StorePageInset(2560), 2560);
            Check.Equal(350d, capped);
            Check.Equal(DetailHero.StoreCardMaxWidth, 2560 - (2 * capped));
            Check.True(System.Math.Abs(vm.HeaderPadding.Left - capped) < 1e-6);
            Check.True(System.Math.Abs(vm.BodySheetPadding.Right - capped) < 1e-6);
            return Task.CompletedTask;
        });
    }
    private static MoviePilotMediaViewModel Picker(SubscriptionFixture f)
    {
        var vm = new MoviePilotMediaViewModel(); vm.Attach(f.Service, f.Media(), picker: true); return vm;
    }
    private static string Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new InvalidOperationException(name);
        using var reader = new StreamReader(stream); return reader.ReadToEnd();
    }
}
