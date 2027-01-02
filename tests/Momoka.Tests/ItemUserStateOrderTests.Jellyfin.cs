#if ITEM_USER_STATE_ORDER_FIXTURE
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Shell.Presentation;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// Jellyfin 菜单从真实可见入口覆盖从这里播放、全部下载与媒体信息流程。
/// <para>
/// 命令从真实 <see cref="PosterCard"/> 触发上下文请求并点击菜单行。
/// 点击执行生产 Jellyfin／Download 动作，经匿名假 HTTP 由 IShellActions 记录结果，
/// 覆盖取消/换来源、权限回收、403、失败恢复与旧版本路由。
/// </para>
/// </summary>
internal static partial class ItemUserStateOrderTests
{
    private static void RegisterJellyfinMenuFlows()
    {
        RegisterJellyfinSelectOrderFlows();
        Test("Jellyfin 菜单夹具：用例失败仍移走本次下载和图片目录", () =>
        {
            var root = "";
            var expected = new InvalidOperationException("synthetic failure");
            var error = Assert.Catch<InvalidOperationException>(() => ItemUserStateContext.Run(async () =>
            {
                await using var fixture = new JellyfinMenuFlowFixture();
                root = fixture.Root;
                File.WriteAllText(Path.Combine(fixture.DownloadFolder, "sample"), "offline");
                throw expected;
            }));
            Assert.True(ReferenceEquals(expected, error));
            Assert.False(Directory.Exists(root), root);
        });
        Case("Jellyfin 菜单流程：从这里播放只收点击卡及其后的可见卡", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture();
            var first = f.Card(f.Item("first", EmbyItemType.Movie));
            var clicked = f.Card(f.Item("clicked", EmbyItemType.Movie));
            var after = f.Card(f.Item("after", EmbyItemType.Movie));

            var menu = f.OpenMenu(clicked, [first, clicked, after]);
            Row(menu, ItemCommand.PlayAllFromHere).ClickForFixture();

            await Wait(() => f.Shell.Plays.Count == 1, "「从这里开始播放」没有把队列交给播放器");
            var play = f.Shell.Plays.Single();
            Assert.Equal("clicked", play.Item.Id);
            Assert.Equal("clicked,after", Ids(play.Episodes));
            var queue = play.Episodes as UserPlaybackQueue;
            Assert.NotNull(queue, "播放队列必须保留起点供「上一项」回退");
            Assert.Equal(0, queue!.CurrentIndex);
            Assert.Equal(0, f.Handler.Requests.Count);
        });

        Case("Jellyfin 菜单流程：主页和推荐页取点击所在货架，排除其他行和重复条目", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture();
            var other = f.Card(f.Item("other", EmbyItemType.Movie));
            var clicked = f.Card(f.Item("clicked", EmbyItemType.Movie));
            var after = f.Card(f.Item("after", EmbyItemType.Movie));
            var menu = f.OpenMenu(clicked, [other], playFromHere: row => [row.Item, after.Item, after.Item]);
            Row(menu, ItemCommand.PlayAllFromHere).ClickForFixture();
            await Wait(() => f.Shell.Plays.Count == 1, "推荐货架没有交给播放器");
            Assert.Equal("clicked,after", Ids(f.Shell.Plays.Single().Episodes));
            Assert.Equal(0, f.Handler.Requests.Count);
        });

        Case("Jellyfin 菜单流程：展开季前冻结点击时货架，异步返回不混用其他网格", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture();
            var season = f.Card(f.Item("season", EmbyItemType.Season));
            var other = f.Card(f.Item("other", EmbyItemType.Movie));
            var shelf = new List<EmbyItem> { season.Item, f.Item("old", EmbyItemType.Movie) };
            var menu = f.OpenMenu(season, [season, other], playFromHere: _ => shelf.Select(item => item));
            shelf[1] = f.Item("clicked", EmbyItemType.Movie);
            Row(menu, ItemCommand.PlayAllFromHere).ClickForFixture();
            await Wait(() => f.Handler.Requests.Count == 1, "未读取季");
            shelf[1] = f.Item("late", EmbyItemType.Movie);
            f.Handler.Requests.Single().FinishJson(ItemsJson(EpisodeJson("e1", "第一集", 1, false, "2026-01-01T00:00:00Z")));
            await Wait(() => f.Shell.Plays.Count == 1, "季播放队列未交接");
            Assert.Equal("e1,clicked", Ids(f.Shell.Plays.Single().Episodes));
            Assert.Equal(1, f.Handler.Requests.Count);
        });
        foreach (var empty in new[] { true, false })
            Case($"Jellyfin 菜单流程：仅缺少货架时回退网格，显式空货架={empty}", async () =>
            {
                await using var f = new JellyfinMenuFlowFixture();
                var movie = f.Card(f.Item("movie", EmbyItemType.Movie));
                var after = f.Card(f.Item("after", EmbyItemType.Movie));
                var menu = f.OpenMenu(movie, [movie, after], playFromHere: _ => empty ? [] : null);
                Row(menu, ItemCommand.PlayAllFromHere).ClickForFixture();
                await Wait(() => f.Shell.Plays.Count == 1, "电影播放队列未交接");
                Assert.Equal(empty ? "movie" : "movie,after", Ids(f.Shell.Plays.Single().Episodes));
                Assert.Equal(0, f.Handler.Requests.Count);
            });

        Case("Jellyfin 菜单流程：季卡从这里开始播放展开单集并按播出顺序从未看那一集起播", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture();
            var season = f.Card(f.Item("season1", EmbyItemType.Season, "测试季"));
            var after = f.Card(f.Item("after", EmbyItemType.Movie, "后面的电影"));
            f.Handler.Responder = request =>
                request.Method == HttpMethod.Get && request.Path == "/Items"
                    && request.Parameters.GetValueOrDefault("ParentId") == "season1"
                    ? request.Json(ItemsJson(
                        EpisodeJson("e3", "第 3 集", 3, played: false, "2026-01-03T00:00:00Z"),
                        EpisodeJson("e1", "第 1 集", 1, played: true, "2026-01-01T00:00:00Z"),
                        EpisodeJson("e2", "第 2 集", 2, played: false, "2026-01-02T00:00:00Z")))
                    : Unexpected(request);

            var menu = f.OpenMenu(season, [season, after]);
            Row(menu, ItemCommand.PlayAllFromHere).ClickForFixture();

            await Wait(() => f.Shell.Plays.Count == 1, "季卡没有起播");
            var query = f.Handler.Requests.Single();
            Assert.Equal("season1", query.Parameters["ParentId"]);
            Assert.Equal("true", query.Parameters["Recursive"]);
            Assert.Contains("Episode", query.Parameters["IncludeItemTypes"]);
            AssertViaJellyfinHeaders(f);

            var play = f.Shell.Plays.Single();
            Assert.Equal("e2", play.Item.Id, "第一集未看的是第 2 集");
            Assert.Equal("e1,e2,e3,after", Ids(play.Episodes));
            Assert.Equal(1, ((UserPlaybackQueue)play.Episodes!).CurrentIndex);
        });

        Case("Jellyfin 菜单流程：从这里开始播放遇空容器给警告、服务器失败提示后可重试成功", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture();
            var season = f.Card(f.Item("season1", EmbyItemType.Season, "空季"));
            var mode = 0;
            f.Handler.Responder = request => request.Path == "/Items"
                ? mode switch
                {
                    0 => request.Json(ItemsJson()),
                    1 => request.Fail(HttpStatusCode.ServiceUnavailable, "maintenance"),
                    _ => request.Json(ItemsJson(EpisodeJson("e1", "第 1 集", 1, played: false, "2026-01-01T00:00:00Z")))
                }
                : Unexpected(request);

            var menu = f.OpenMenu(season);
            Row(menu, ItemCommand.PlayAllFromHere).ClickForFixture();
            await Wait(() => f.Shell.Notices.Count == 1, "空容器没有在提示条上说明");
            Assert.Equal(InfoBarSeverity.Warning, f.Shell.Notices[0].Severity);
            Assert.Contains("没有可播放的内容", f.Shell.Notices[0].Message);
            Assert.Equal(0, f.Shell.Plays.Count);

            mode = 1;
            Row(menu, ItemCommand.PlayAllFromHere).ClickForFixture();
            await Wait(() => f.Shell.Notices.Count == 2, "服务器失败没有提示");
            Assert.Equal(InfoBarSeverity.Error, f.Shell.Notices[1].Severity);
            Assert.Contains("从这里开始播放失败", f.Shell.Notices[1].Message);
            Assert.Equal(0, f.Shell.Plays.Count);

            mode = 2;
            Row(menu, ItemCommand.PlayAllFromHere).ClickForFixture();
            await Wait(() => f.Shell.Plays.Count == 1, "失败之后重试没有起播");
            Assert.Equal("e1", f.Shell.Plays.Single().Item.Id);
            Assert.Equal(3, f.Handler.Requests.Count);
        });

        Case("Jellyfin 菜单流程：收集单集途中来源退出，迟到的响应不起播也不提示", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture();
            var season = f.Card(f.Item("season1", EmbyItemType.Season, "回收季"));
            var menu = f.OpenMenu(season);
            Row(menu, ItemCommand.PlayAllFromHere).ClickForFixture();
            await Wait(() => f.Handler.Requests.Count == 1, "没有发出单集查询");

            f.RevokeSource();
            f.Handler.Requests[0].FinishJson(ItemsJson(EpisodeJson("e1", "第 1 集", 1, played: false, "2026-01-01T00:00:00Z")));
            await Task.Delay(120);
            Assert.Equal(0, f.Shell.Plays.Count);
            Assert.Equal(0, f.Shell.Notices.Count);
        });

        Case("Jellyfin 菜单流程：单集没有网页端未提供的所属剧集和详细信息入口", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture();
            var episode = f.Item("episode", EmbyItemType.Episode, "测试单集");
            episode.SeriesId = "series";
            var menu = f.OpenMenu(f.Card(episode));
            Assert.False(Has(menu, ItemCommand.Details));
            Assert.False(Has(menu, ItemCommand.OpenSeason));
            Assert.False(Has(menu, ItemCommand.OpenSeries));
        });

        Case("Jellyfin 菜单流程：媒体信息按 id 重拉完整条目并弹出版本与流（管理员可见路径，12.x 文案）", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture(uses12: true);
            f.Shell.Permissions = new(IsAdministrator: true);
            var movie = f.Card(f.Item("movie1", EmbyItemType.Movie, "测试电影"));
            Assert.Equal(0, movie.Item.MediaSources.Count);
            f.Handler.Responder = request => request.Path switch
            {
                "/Items/movie1" => request.Json(MovieDetailJson("movie1", "测试电影")),
                _ when request.Path.StartsWith("/MediaSegments/", StringComparison.Ordinal) => request.Fail(HttpStatusCode.NotFound),
                _ => Unexpected(request)
            };

            var menu = f.OpenMenu(movie);
            Row(menu, ItemCommand.MoreMediaInfo).ClickForFixture();
            await Wait(() => JellyfinMediaInfoDialog.ShownForFixture.Count == 1, "没有弹出媒体信息");
            AssertViaJellyfinHeaders(f);

            var detail = f.Handler.Requests.First(request => request.Path == "/Items/movie1");
            Assert.Equal("flow-user", detail.Parameters["UserId"]);
            Assert.False(detail.Parameters.ContainsKey("Fields"), "12.x 的条目详情不再发送 Fields");

            var report = JellyfinMediaInfoDialog.ShownForFixture.Single();
            Assert.Equal("测试电影", report.ItemName);
            Assert.Equal(2, report.Sources.Count);
            var source = report.Sources[0];
            Assert.Equal("4K HDR", source.Name);
            var rows = source.Rows.ToDictionary(item => item.Label, item => item.Value);
            Assert.Equal("mkv", rows["容器"]);
            Assert.Equal("mkv,h264", rows["格式"]);
            Assert.Equal("/media/movies/Movie.mkv", rows["路径"]);
            Assert.Equal("1.5 GB", rows["大小"]);
            Assert.Equal(3, source.Streams.Count);
            // 网页端 sortTracks：默认轨优先（默认音轨、默认字幕排在非默认的视频前），同为默认按 Index 升序。
            Assert.Equal("Audio,Subtitle,Video", string.Join(',', source.Streams.Select(stream => stream.Type)));
            Assert.Equal("音频,字幕,视频", string.Join(',', source.Streams.Select(stream => stream.TypeLabel)));
            var video = source.Streams.Single(stream => stream.Type == "Video").Rows.ToDictionary(item => item.Label, item => item.Value);
            Assert.Equal("HEVC", video["编解码器"]);
            Assert.Equal("23.976", video["帧率"]);
            Assert.Equal("3840x2160", video["分辨率"]);
            Assert.Equal("Dolby Vision", video["杜比视界标题"]);
            var audio = source.Streams.Single(stream => stream.Type == "Audio").Rows.ToDictionary(item => item.Label, item => item.Value);
            Assert.Equal("6 ch", audio["声道"]);
            Assert.Equal("640 kbps", audio["码率"]);
            Assert.Equal("是", audio["默认"]);
            Assert.True(source.CopyText.Contains("帧率: 23.976", StringComparison.Ordinal));
            Assert.False(source.CopyText.Contains("http", StringComparison.OrdinalIgnoreCase), "复制文本不得带 URL");
            Assert.False(source.CopyText.Contains("flow-token", StringComparison.Ordinal), "复制文本不得带令牌");
        });

        Case("Jellyfin 菜单流程：10.10.x 媒体信息走旧用户路由与 Fields，大小和帧率按 10.x 文案", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture(uses12: false);
            f.Shell.Permissions = new(IsAdministrator: true);
            var movie = f.Card(f.Item("movie1", EmbyItemType.Movie, "旧版电影"));
            f.Handler.Responder = request => request.Path switch
            {
                "/Users/flow-user/Items/movie1" => request.Json(MovieDetailJson("movie1", "旧版电影")),
                _ when request.Path.StartsWith("/MediaSegments/", StringComparison.Ordinal) => request.Fail(HttpStatusCode.NotFound),
                _ => Unexpected(request)
            };

            Row(f.OpenMenu(movie), ItemCommand.MoreMediaInfo).ClickForFixture();
            await Wait(() => JellyfinMediaInfoDialog.ShownForFixture.Count == 1, "10.x 没有弹出媒体信息");

            var detail = f.Handler.Requests.First(request => request.Path == "/Users/flow-user/Items/movie1");
            Assert.False(detail.Parameters.ContainsKey("UserId"), "10.x 的用户 id 在路径里，不再重复放到查询串");
            Assert.Contains("Chapters", detail.Parameters["Fields"]);
            Assert.Contains("CanDownload", detail.Parameters["Fields"]);
            var report = JellyfinMediaInfoDialog.ShownForFixture.Single();
            Assert.Equal("1536 MB", report.Sources[0].Rows.ToDictionary(item => item.Label, item => item.Value)["大小"]);
            Assert.Equal("24", report.Sources[0].Streams.Single(stream => stream.Type == "Video")
                .Rows.ToDictionary(item => item.Label, item => item.Value)["帧率"]);
        });

        Case("Jellyfin 菜单流程：媒体信息被服务器 403 拒绝后提示错误，不弹窗；修复后重试可弹出", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture();
            var movie = f.Card(f.Item("movie1", EmbyItemType.Movie, "拒绝电影"));
            var deny = true;
            f.Handler.Responder = request => deny
                ? request.Fail(HttpStatusCode.Forbidden, "denied")
                : request.Path == "/Items/movie1"
                    ? request.Json(MovieDetailJson("movie1", "拒绝电影"))
                    : request.Fail(HttpStatusCode.NotFound);

            var menu = f.OpenMenu(movie);
            Row(menu, ItemCommand.MoreMediaInfo).ClickForFixture();
            await Wait(() => f.Shell.Notices.Count == 1, "403 没有提示");
            Assert.Equal(InfoBarSeverity.Error, f.Shell.Notices[0].Severity);
            Assert.Contains("读取媒体信息失败", f.Shell.Notices[0].Message);
            Assert.Equal(0, JellyfinMediaInfoDialog.ShownForFixture.Count);

            deny = false;
            Row(menu, ItemCommand.MoreMediaInfo).ClickForFixture();
            await Wait(() => JellyfinMediaInfoDialog.ShownForFixture.Count == 1, "重试后没有弹出媒体信息");
            Assert.Equal("拒绝电影", JellyfinMediaInfoDialog.ShownForFixture.Single().ItemName);
        });

        Case("Jellyfin 菜单流程：媒体信息请求在途时来源退出，迟到的响应不弹窗不提示", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture();
            var movie = f.Card(f.Item("movie1", EmbyItemType.Movie, "回收电影"));
            Row(f.OpenMenu(movie), ItemCommand.MoreMediaInfo).ClickForFixture();
            await Wait(() => f.Handler.Requests.Count == 1, "没有发出条目详情请求");

            f.RevokeSource();
            f.Handler.Requests[0].FinishJson(MovieDetailJson("movie1", "回收电影"));
            await Task.Delay(120);
            Assert.Equal(0, JellyfinMediaInfoDialog.ShownForFixture.Count);
            Assert.Equal(0, f.Shell.Notices.Count);
        });

        Case("Jellyfin 流程：剧集卡「全部下载」逐集落盘，缺媒体源的集补问详情后下载", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture();
            var series = f.Card(f.Item("series", EmbyItemType.Series, "测试剧"));
            f.Handler.Responder = request => request.Path switch
            {
                "/Shows/series/Episodes" => request.Json(ItemsJson(
                    EpisodeJson("e1", "第 1 集", 1, played: false, "2026-01-01T00:00:00Z", container: "mkv"),
                    EpisodeJson("e2", "第 2 集", 2, played: false, "2026-01-02T00:00:00Z"))),
                "/Items/e2" => request.Json(Serialize(EpisodeJson("e2", "第 2 集", 2, played: false, "2026-01-02T00:00:00Z", container: "mp4"))),
                "/Items/e1/Download" => request.Bytes(Encoding.UTF8.GetBytes("payload-e1")),
                "/Items/e2/Download" => request.Bytes(Encoding.UTF8.GetBytes("payload-e2")),
                _ => Unexpected(request)
            };

            var menu = f.OpenMenu(series);
            var row = Row(menu, ItemCommand.DownloadAll);
            Assert.Equal("全部下载", row.Text);
            row.ClickForFixture();
            await Wait(() => f.Shell.Notices.Any(notice => notice.Message.Contains("已下载 2 个文件", StringComparison.Ordinal)),
                "全部下载没有报告完成");

            AssertViaJellyfinHeaders(f);
            var requests = f.Handler.Requests;
            var episodes = requests.Single(request => request.Path == "/Shows/series/Episodes");
            Assert.Equal("flow-user", episodes.Parameters["UserId"]);
            Assert.Contains("MediaSources", episodes.Parameters["Fields"]);
            var refetch = requests.Single(request => request.Path == "/Items/e2");
            Assert.Equal("flow-user", refetch.Parameters["UserId"]);
            Assert.Equal(HttpMethod.Get, requests.Single(request => request.Path == "/Items/e1/Download").Method);

            var files = Directory.GetFiles(f.DownloadFolder, "*", SearchOption.AllDirectories);
            Assert.Equal(2, files.Length);
            Assert.True(files.Any(file => file.EndsWith(".mkv", StringComparison.Ordinal)), "后缀必须跟服务器媒体容器走");
            Assert.True(files.Any(file => file.EndsWith(".mp4", StringComparison.Ordinal)), "补问回来的容器决定后缀");
            Assert.Equal("payload-e1", File.ReadAllText(files.Single(file => file.EndsWith(".mkv", StringComparison.Ordinal))));
            Assert.Equal(0, Directory.GetFiles(f.DownloadFolder, "*.part", SearchOption.AllDirectories).Length);
            var last = f.Shell.Notices[^1];
            Assert.Equal(InfoBarSeverity.Informational, last.Severity);
            Assert.Contains("已下载 2 个文件到", last.Message);
        });

        Case("Jellyfin 流程：12.x 合集卡「全部下载」递归子项并落盘", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture(uses12: true);
            var box = f.Card(f.Item("box", EmbyItemType.BoxSet, "合集"));
            f.Handler.Responder = request => request.Path switch
            {
                "/Items" when request.Parameters.GetValueOrDefault("ParentId") == "box" => request.Json(ItemsJson(
                    MovieWithSourceJson("m1", "电影一", "mkv"),
                    MovieWithSourceJson("m2", "电影二", "mp4"))),
                "/Items/m1/Download" => request.Bytes(Encoding.UTF8.GetBytes("box-m1")),
                "/Items/m2/Download" => request.Bytes(Encoding.UTF8.GetBytes("box-m2")),
                _ => Unexpected(request)
            };

            Row(f.OpenMenu(box), ItemCommand.DownloadAll).ClickForFixture();
            await Wait(() => f.Shell.Notices.Any(notice => notice.Message.Contains("已下载 2 个文件", StringComparison.Ordinal)),
                "合集全部下载没有完成");
            Assert.Equal(2, Directory.GetFiles(f.DownloadFolder, "*", SearchOption.AllDirectories).Length);
            var query = f.Handler.Requests.Single(request => request.Path == "/Items" && request.Parameters.GetValueOrDefault("ParentId") == "box");
            Assert.Equal("true", query.Parameters["Recursive"]);
            Assert.Contains("Movie", query.Parameters["IncludeItemTypes"]);
        });

        Case("Jellyfin 流程：全部下载遇 403 提示失败、不留下残件，随后重试成功", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture();
            var series = f.Card(f.Item("series", EmbyItemType.Series, "失败剧"));
            var deny = true;
            f.Handler.Responder = request => request.Path switch
            {
                "/Shows/series/Episodes" => request.Json(ItemsJson(
                    EpisodeJson("e1", "第 1 集", 1, played: false, "2026-01-01T00:00:00Z", container: "mkv"),
                    EpisodeJson("e2", "第 2 集", 2, played: false, "2026-01-02T00:00:00Z", container: "mkv"))),
                "/Items/e1/Download" or "/Items/e2/Download" => deny
                    ? request.Fail(HttpStatusCode.Forbidden, "denied")
                    : request.Bytes(Encoding.UTF8.GetBytes("ok")),
                _ => Unexpected(request)
            };

            var menu = f.OpenMenu(series);
            Row(menu, ItemCommand.DownloadAll).ClickForFixture();
            await Wait(() => f.Shell.Notices.Any(notice => notice.Severity == InfoBarSeverity.Error), "403 没有提示失败");
            Assert.Contains("全部下载失败", f.Shell.Notices.Last(notice => notice.Severity == InfoBarSeverity.Error).Message);
            Assert.Equal(0, Directory.GetFiles(f.DownloadFolder, "*", SearchOption.AllDirectories).Length);

            deny = false;
            Row(menu, ItemCommand.DownloadAll).ClickForFixture();
            await Wait(() => f.Shell.Notices.Any(notice => notice.Message.Contains("已下载 2 个文件", StringComparison.Ordinal)),
                "403 之后重试没有完成（下载队列闸门可能没有释放）");
            Assert.Equal(2, Directory.GetFiles(f.DownloadFolder, "*", SearchOption.AllDirectories).Length);
        });

        Case("Jellyfin 流程：全部下载途中权限被收回，立刻停在下一个文件之前", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture();
            var series = f.Card(f.Item("series", EmbyItemType.Series, "失权剧"));
            var requested = new List<string>();
            f.Handler.Responder = request => request.Path switch
            {
                "/Shows/series/Episodes" => request.Json(ItemsJson(
                    EpisodeJson("e1", "第 1 集", 1, played: false, "2026-01-01T00:00:00Z", container: "mkv"),
                    EpisodeJson("e2", "第 2 集", 2, played: false, "2026-01-02T00:00:00Z", container: "mkv"))),
                "/Items/e1/Download" or "/Items/e2/Download" => Download(request),
                _ => Unexpected(request)
            };
            HttpResponseMessage Download(JellyfinFlowRequest request)
            {
                requested.Add(request.Path);
                if (request.Path == "/Items/e1/Download") f.Shell.Permissions = new(CanDownload: false);
                return request.Bytes(Encoding.UTF8.GetBytes("one"));
            }

            Row(f.OpenMenu(series), ItemCommand.DownloadAll).ClickForFixture();
            await Wait(() => f.Shell.Notices.Any(notice => notice.Severity == InfoBarSeverity.Error), "失权没有提示失败");
            Assert.Contains("当前账号已不允许此操作", f.Shell.Notices.Last(notice => notice.Severity == InfoBarSeverity.Error).Message);
            Assert.Equal("/Items/e1/Download", string.Join(',', requested));
            Assert.Equal(1, Directory.GetFiles(f.DownloadFolder, "*", SearchOption.AllDirectories).Length);
        });

        Case("Jellyfin 流程：全部下载在途时来源退出，迟到响应不提示失败、不再请求下一集", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture();
            var series = f.Card(f.Item("series", EmbyItemType.Series, "退出剧"));
            f.Handler.Responder = request => request.Path switch
            {
                "/Shows/series/Episodes" => request.Json(ItemsJson(
                    EpisodeJson("e1", "第 1 集", 1, played: false, "2026-01-01T00:00:00Z", container: "mkv"),
                    EpisodeJson("e2", "第 2 集", 2, played: false, "2026-01-02T00:00:00Z", container: "mkv"))),
                "/Items/e1/Download" => null!,
                _ => Unexpected(request)
            };
            Row(f.OpenMenu(series), ItemCommand.DownloadAll).ClickForFixture();
            await Wait(() => f.Handler.Requests.Count == 2, "没有发出第一集的下载请求");

            f.RevokeSource();
            f.Handler.Requests[1].FinishBytes(Encoding.UTF8.GetBytes("late"));
            await Task.Delay(150);
            Assert.Equal(0, f.Shell.Notices.Count(notice => notice.Severity == InfoBarSeverity.Error));
            Assert.False(f.Handler.Requests.Any(request => request.Path == "/Items/e2/Download"));
        });

        Case("Jellyfin 流程：全部下载按版本与权限显隐，菜单打开后失权点击也不执行", async () =>
        {
            await using (var f = new JellyfinMenuFlowFixture(uses12: true))
            {
                f.Shell.Permissions = new(CanDownload: false);
                var box = f.Card(f.Item("box", EmbyItemType.BoxSet, "无下载权限的合集"));
                Assert.False(Has(f.OpenMenu(box), ItemCommand.DownloadAll));
            }
            await using (var f = new JellyfinMenuFlowFixture(uses12: false))
            {
                var box = f.Card(f.Item("box", EmbyItemType.BoxSet, "10.x 合集"));
                Assert.False(Has(f.OpenMenu(box), ItemCommand.DownloadAll), "10.x 的合集卡没有全部下载");
                var series = f.Card(f.Item("series", EmbyItemType.Series, "10.x 剧集"));
                Assert.Equal("全部下载", Row(f.OpenMenu(series), ItemCommand.DownloadAll).Text);
            }
            await using (var f = new JellyfinMenuFlowFixture(uses12: true))
            {
                var series = f.Card(f.Item("series", EmbyItemType.Series, "12.x 剧集"));
                var menu = f.OpenMenu(series);
                Assert.Equal("全部下载", Row(menu, ItemCommand.DownloadAll).Text);
                f.Shell.Permissions = new(CanDownload: false);
                Row(menu, ItemCommand.DownloadAll).ClickForFixture();
                await Task.Delay(80);
                Assert.Equal(0, f.Handler.Requests.Count);
                Assert.Equal(0, f.Shell.Notices.Count);
                Assert.False(Directory.Exists(f.DownloadFolder) && Directory.GetFiles(f.DownloadFolder, "*", SearchOption.AllDirectories).Length > 0);
            }
        });

        foreach (var canDownload in new bool?[] { null, false })
        {
            var permission = canDownload;
            Case($"Jellyfin 流程：单文件下载授权为 {permission?.ToString() ?? "未知"} 时全部下载不请求文件，明确授权后可恢复", async () =>
            {
                await using var f = new JellyfinMenuFlowFixture();
                var series = f.Card(f.Item("series", EmbyItemType.Series, "授权剧"));
                var current = permission;
                f.Handler.Responder = request => request.Path switch
                {
                    "/Shows/series/Episodes" => request.Json(ItemsJson(
                        EpisodeJson("e1", "第 1 集", 1, played: false, "2026-01-01T00:00:00Z",
                            container: "mkv", canDownload: current))),
                    "/Items/e1/Download" => request.Bytes(Encoding.UTF8.GetBytes("allowed")),
                    _ => Unexpected(request)
                };

                var menu = f.OpenMenu(series);
                Row(menu, ItemCommand.DownloadAll).ClickForFixture();
                await Wait(() => f.Shell.Notices.Any(notice => notice.Severity == InfoBarSeverity.Error),
                    "条目没有明确下载授权时应提示失败");
                Assert.Contains("当前账号已不允许此操作",
                    f.Shell.Notices.Last(notice => notice.Severity == InfoBarSeverity.Error).Message);
                Assert.False(f.Handler.Requests.Any(request => request.Path.EndsWith("/Download", StringComparison.Ordinal)),
                    "条目下载授权未知或被拒绝时不得请求文件");
                Assert.Equal(0, Directory.GetFiles(f.DownloadFolder, "*", SearchOption.AllDirectories).Length);

                current = true;
                Row(menu, ItemCommand.DownloadAll).ClickForFixture();
                await Wait(() => f.Shell.Notices.Any(notice => notice.Message.StartsWith("已下载到 ", StringComparison.Ordinal)),
                    "明确授权后重试应报告下载完成");
                Assert.Equal(1, f.Handler.Requests.Count(request => request.Path == "/Items/e1/Download"));
                Assert.Equal("allowed", File.ReadAllText(Directory.GetFiles(f.DownloadFolder, "*.mkv", SearchOption.AllDirectories).Single()));
            });
        }
    }

    private static void RegisterJellyfinSelectOrderFlows()
    {
        Case("Jellyfin 流程：卡片菜单「多选」在播放组后，与加入集合相邻", async () =>
        {
            foreach (var uses12 in new[] { false, true })
            {
                await using var f = new JellyfinMenuFlowFixture(uses12);
                var movie = f.Card(f.Item("movie", EmbyItemType.Movie, "电影"));
                CardItem? chosen = null;
                var menu = f.OpenMenu(movie, select: card => chosen = card);
                var items = menu.Items.ToList();
                var labels = items.OfType<MenuFlyoutItem>().Select(row => row.Text).ToList();

                Assert.True(labels.Count > 0 && labels[0] != "多选", "多选不能排在菜单最顶");
                var select = labels.IndexOf("多选");
                Assert.False(labels.Contains("标为已播放") || labels.Contains("加入收藏"));
                var collection = labels.IndexOf("加入集合");
                var playlist = labels.IndexOf("加入播放列表…");
                var download = labels.IndexOf("下载");
                Assert.True(select > labels.IndexOf("从头开始"),
                    $"多选应在播放段之后（{string.Join(" / ", labels)}）");
                Assert.True(collection > select && playlist > select && download > select,
                    $"多选应排在加入集合／加入播放列表／下载之前（{string.Join(" / ", labels)}）");

                // Jellyfin 的选择与加入集合、列表和下载同组。
                var selectIndex = items.FindIndex(row => row is MenuFlyoutItem { Text: "多选" });
                Assert.True(selectIndex > 0 && items[selectIndex - 1] is MenuFlyoutSeparator,
                    "多选前面应有一条分隔线");
                Assert.True(selectIndex + 1 < items.Count && items[selectIndex + 1] is MenuFlyoutItem { Text: "加入集合" },
                    "多选后面应紧跟加入集合");

                ((MenuFlyoutItem)items[selectIndex]).ClickForFixture();
                Assert.True(ReferenceEquals(chosen, movie), "点多选应把当前卡片交给选择回调");
            }
        });

        Case("Jellyfin 流程：媒体库卡片把「多选」置于组织段开头", async () =>
        {
            await using var f = new JellyfinMenuFlowFixture();
            var library = f.Item("lib", EmbyItemType.CollectionFolder, "电影库");
            library.CollectionType = "movies";
            var card = f.Card(library);
            var menu = f.OpenMenu(card, select: _ => { });
            var labels = menu.Items.OfType<MenuFlyoutItem>().Select(row => row.Text).ToList();
            var select = labels.IndexOf("多选");
            Assert.True(select > 0, $"媒体库菜单没有多选：{string.Join(" / ", labels)}");
            Assert.True(select > labels.IndexOf("打开") && select < labels.IndexOf("加入播放列表…"),
                $"多选应接在打开之后、组织段之前（{string.Join(" / ", labels)}）");
        });
    }

    private static string Ids(IReadOnlyList<EmbyItem>? items) => string.Join(',', (items ?? []).Select(item => item.Id));

    private static MenuFlyoutItem Row(MenuFlyout menu, ItemCommand command) =>
        menu.Items.OfType<MenuFlyoutItem>().FirstOrDefault(row => row.Tag is ItemCommand value && value == command)
        ?? throw new AssertionException($"菜单上没有 {command}");

    private static bool Has(MenuFlyout menu, ItemCommand command) =>
        menu.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is ItemCommand value && value == command);

    private static HttpResponseMessage Unexpected(JellyfinFlowRequest request) =>
        throw new AssertionException($"流程夹具收到未登记的请求：{request.Method} {request.Path}?{request.Query}");

    private static void AssertViaJellyfinHeaders(JellyfinMenuFlowFixture f)
    {
        Assert.True(f.Handler.Requests.Count > 0, "应该至少发出过一条请求");
        foreach (var request in f.Handler.Requests)
        {
            Assert.True(request.AuthorizationStarted, $"{request.Path} 必须使用 Authorization: MediaBrowser 头");
            Assert.True(request.CarriedToken, $"{request.Path} 必须在 Authorization 头里携带当前令牌");
            Assert.False(request.TokenInQuery, $"{request.Path} 的 URL 不得携带令牌");
            Assert.False(request.EmbyHeaderPresent, $"{request.Path} 不得发送 Emby 专用鉴权头");
            Assert.Equal("jellyfin-flow.invalid", request.Host);
        }
    }

    private static Task Wait(Func<bool> condition, string message) => ItemUserStateContext.UntilAsync(condition, message);

    private static string ItemsJson(params object[] items) =>
        JsonSerializer.Serialize(new { Items = items, TotalRecordCount = items.Length }, JsonOptions);

    private static string Serialize(object value) => JsonSerializer.Serialize(value, JsonOptions);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static object EpisodeJson(string id, string name, int index, bool played, string premiere,
        string? container = null, bool? canDownload = true) => new
    {
        Id = id,
        Name = name,
        Type = EmbyItemType.Episode,
        MediaType = "Video",
        CanDownload = canDownload,
        SeriesId = "series",
        SeriesName = "测试剧",
        SeasonId = "season1",
        ParentIndexNumber = 1,
        IndexNumber = index,
        PremiereDate = premiere,
        UserData = new { Played = played },
        MediaSources = container is null ? null : new[] { SourceJson(id, container) }
    };

    private static object MovieWithSourceJson(string id, string name, string container) => new
    {
        Id = id,
        Name = name,
        Type = EmbyItemType.Movie,
        MediaType = "Video",
        CanDownload = true,
        UserData = new { Played = false },
        MediaSources = new[] { SourceJson(id, container) }
    };

    private static object SourceJson(string id, string container) => new
    {
        Id = "src-" + id,
        Path = "/media/tv/" + id + "." + container,
        Container = container,
        Size = 1024L
    };

    private static string MovieDetailJson(string id, string name) => Serialize(new
    {
        Id = id,
        Name = name,
        Type = EmbyItemType.Movie,
        MediaType = "Video",
        CanDelete = true,
        CanDownload = true,
        MediaSources = new object[]
        {
            new
            {
                Id = "src-1",
                Name = "4K HDR",
                Path = "/media/movies/Movie.mkv",
                Container = "mkv",
                Formats = new[] { "mkv", "h264" },
                Size = 1_610_612_736L,
                Timestamp = "00:01:02",
                MediaStreams = new object[]
                {
                    new
                    {
                        Index = 0,
                        Type = "Video",
                        Codec = "hevc",
                        CodecTag = "hvc1",
                        IsAVC = false,
                        Profile = "Main 10",
                        Level = 153,
                        Width = 3840,
                        Height = 2160,
                        AspectRatio = "16:9",
                        IsAnamorphic = false,
                        IsInterlaced = false,
                        ReferenceFrameRate = 23.976,
                        AverageFrameRate = 24.0,
                        RealFrameRate = 24.0,
                        BitRate = 15_000_000,
                        VideoRange = "HDR",
                        VideoRangeType = "DOVIWithHDR10",
                        VideoDoViTitle = "Dolby Vision",
                        DvVersionMajor = 1,
                        DvVersionMinor = 0,
                        DvProfile = 8,
                        DvLevel = 6,
                        RpuPresentFlag = 1,
                        ElPresentFlag = 0,
                        BlPresentFlag = 1,
                        DvBlSignalCompatibilityId = 1,
                        ColorSpace = "bt2020nc",
                        ColorTransfer = "smpte2084",
                        ColorPrimaries = "bt2020",
                        PixelFormat = "yuv420p10le",
                        RefFrames = 4,
                        Rotation = 0,
                        NalLengthSize = "4"
                    },
                    new
                    {
                        Index = 1,
                        Type = "Audio",
                        Codec = "eac3",
                        Language = "jpn",
                        DisplayTitle = "日语 EAC3 5.1",
                        ChannelLayout = "5.1",
                        Channels = 6,
                        BitRate = 640_000,
                        SampleRate = 48000,
                        BitDepth = 16,
                        IsDefault = true,
                        IsForced = false,
                        IsExternal = false
                    },
                    new
                    {
                        Index = 2,
                        Type = "Subtitle",
                        Codec = "ass",
                        Language = "chi",
                        DisplayTitle = "简体中文",
                        IsDefault = true,
                        IsForced = false,
                        IsExternal = false
                    }
                }
            },
            new
            {
                Id = "src-2",
                Name = "1080p",
                Path = "/media/movies/Movie-1080.mp4",
                Container = "mp4",
                Formats = new[] { "mp4" },
                Size = 536_870_912L,
                MediaStreams = new object[]
                {
                    new
                    {
                        Index = 0,
                        Type = "Video",
                        Codec = "h264",
                        Width = 1920,
                        Height = 1080,
                        ReferenceFrameRate = 30.0,
                        AverageFrameRate = 29.97,
                        RealFrameRate = 30.0,
                        IsAnamorphic = true,
                        IsInterlaced = true
                    }
                }
            }
        }
    });
}

/// <summary>
/// Jellyfin 流程夹具：匿名本地会话（ServerKind=Jellyfin，12.4 或 10.10.7）+ 假 HTTP + 记录型外壳。
/// 不写真实配置、不登录、不连网络；下载根目录指到本夹具自己的临时文件夹。
/// </summary>
internal sealed class JellyfinMenuFlowFixture : IAsyncDisposable
{
    private readonly List<CancellationTokenSource> _lifetimes = [];
    private readonly EmbyImageStore _images;
    private readonly Func<string> _previousDownloadRoot;
    public string Root { get; } = ItemUserStateContext.CreateFixtureRoot();
    public EmbySession Session { get; }
    public EmbySessionScope Scope { get; }
    public JellyfinMenuHandler Handler { get; } = new();
    public JellyfinFlowShell Shell { get; } = new();
    public string DownloadFolder { get; }

    public JellyfinMenuFlowFixture(bool uses12 = true)
    {
        var device = new DeviceIdentity("jellyfin-flow", "jellyfin-flow", "jellyfin-flow", "1");
        var protector = new NoSecrets();
        Session = (EmbySession)Activator.CreateInstance(typeof(EmbySession), BindingFlags.Instance | BindingFlags.NonPublic,
            null, [new AppSettings(), new SettingsStore(new AppPaths(Root), protector), new CredentialVault(protector), device, Handler], null)!;
        var http = (EmbyHttp)typeof(EmbySession).GetField("_http", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Session)!;
        var connection = new EmbyConnection(new Uri("http://jellyfin-flow.invalid/"), "flow-token", "flow-user", "flow-user", "offline-flow", device)
        {
            ServerKind = MediaServerKind.Jellyfin,
            ServerVersion = uses12 ? "12.4.0" : "10.10.7"
        };
        var identityType = typeof(EmbySessionScope).GetNestedType("Identity", BindingFlags.NonPublic)!;
        var identity = Activator.CreateInstance(identityType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [new EmbyClient(http, connection), new ServerProfile { Id = "flow-server" }, new AccountProfile { Id = "flow-account" }], null)!;
        Scope = (EmbySessionScope)Activator.CreateInstance(typeof(EmbySessionScope),
            BindingFlags.Instance | BindingFlags.NonPublic, null, [Session, identity], null)!;
        _lifetimes.Add((CancellationTokenSource)identityType.GetProperty("Lifetime")!.GetValue(identity)!);
        var sources = (Dictionary<string, EmbySessionScope>)typeof(EmbySession)
            .GetField("_sources", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Session)!;
        sources.Add(Scope.Key, Scope);
        typeof(EmbySession).GetField("_current", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Session, Scope);
        _images = new EmbyImageStore(Session, Path.Combine(Root, "images"));
        DownloadFolder = Path.Combine(Root, "videos");
        Directory.CreateDirectory(DownloadFolder);
        _previousDownloadRoot = ItemCommands.DownloadRoot;
        ItemCommands.DownloadRoot = () => DownloadFolder;
        JellyfinMediaInfoDialog.ShownForFixture.Clear();
    }

    public EmbyItem Item(string id, string type, string? name = null) => Scope.Bind(new EmbyItem
    {
        Id = id,
        Name = name ?? id,
        Type = type,
        MediaType = type is EmbyItemType.Movie or EmbyItemType.Episode or EmbyItemType.Video ? "Video" : null,
        CanDownload = true,
        UserData = new EmbyUserData()
    });

    public CardItem Card(EmbyItem item) => new(item, _images, 170);

    /// <summary>模拟 LibraryPage 的上下文菜单请求：PosterCard → 真实 MenuFlyout。</summary>
    public MenuFlyout OpenMenu(CardItem card, IReadOnlyList<CardItem>? visible = null, Action<CardItem>? select = null,
        Func<CardItem, IEnumerable<EmbyItem>?>? playFromHere = null)
    {
        var poster = new PosterCard { Card = card };
        MenuFlyout? shown = null;
        MenuFlyout.ShownForFixture = menu => shown = menu;
        try
        {
            ItemCommands.Handle(Session, Shell, poster, new ContextRequestedEventArgs(),
                select: select is null ? null : _ => () => select(card), playFromHere: playFromHere, visible: visible);
        }
        finally
        {
            MenuFlyout.ShownForFixture = null;
        }
        return shown ?? throw new AssertionException("上下文请求没有弹出菜单");
    }

    public void RevokeSource() => _lifetimes[0].Cancel();

    public ValueTask DisposeAsync()
    {
        Handler.ReleaseAll();
        ItemCommands.DownloadRoot = _previousDownloadRoot;
        Session.Dispose();
        foreach (var lifetime in _lifetimes) lifetime.Dispose();
        return ValueTask.CompletedTask;
    }

    private sealed class NoSecrets : ISecretProtector
    {
        public string Protect(string value) => throw new InvalidOperationException("流程夹具不得保存凭据");
        public string Unprotect(string value) => throw new InvalidOperationException("流程夹具不得读取凭据");
    }
}

internal sealed class JellyfinFlowShell : IShellActions
{
    public ItemMenuPermissions Permissions { get; set; }
    public List<(EmbyItem Item, EmbyItem? Parent, PlaybackChoice? Choice, IReadOnlyList<EmbyItem>? Episodes)> Plays { get; } = [];
    public List<EmbyItem> Opened { get; } = [];
    public List<(string Message, InfoBarSeverity Severity)> Notices { get; } = [];
    public ItemMenuPermissions MenuPermissionsFor(EmbySessionScope scope) => Permissions;
    public Task PlayAsync(EmbyItem item, EmbyItem? parent = null, PlaybackChoice? choice = null, IReadOnlyList<EmbyItem>? episodes = null)
    {
        Plays.Add((item, parent, choice, episodes));
        return Task.CompletedTask;
    }
    public void Notify(string message, InfoBarSeverity severity = InfoBarSeverity.Informational) => Notices.Add((message, severity));
    public bool MoviePilotEnabled => false;
    public bool AniBtEnabled => false;
    public bool MoviePilotMediaManagementEnabled => false;
    public bool MoviePilotSmartReorganizeEnabled => false;
    public event EventHandler? MoviePilotAvailabilityChanged { add { } remove { } }
    private static Exception Unrelated() => new InvalidOperationException("流程夹具只验证菜单、从这里开始播放、全部下载与媒体信息");
    public void OpenItem(EmbyItem item) => Opened.Add(item);
    public void ReportMarkedWatched(EmbyItem item) { }
    public void RefreshFavorites(EmbyItem? changed = null) { }
    public bool TryOpenLibrary(string id, EmbySessionScope? source = null) => throw Unrelated();
    public void OpenGenre(string genre, EmbySessionScope? source = null) => throw Unrelated();
    public void OpenRow(HomeLayout.HomeRowTarget target, EmbySessionScope? source = null) => throw Unrelated();
    public void OpenSignIn(ServerProfile? server = null, bool newAccount = false) => throw Unrelated();
    public Task SwitchProfileAsync(ServerProfile server, AccountProfile? account) => throw Unrelated();
    public void SetTitleStrip(TitleStrip strip) => throw Unrelated();
    public void OpenMoviePilotMedia(Momoka.MoviePilot.MoviePilotMedia media, Momoka.MoviePilot.MoviePilotSubscription? subscription = null) => throw Unrelated();
    public void SearchMoviePilotVersions(EmbyItem item) => throw Unrelated();
    public void SearchAniBtVersions(EmbyItem item) => throw Unrelated();
    public void ShowMoviePilotReorganize(Momoka.MoviePilot.MoviePilotTransferContext context) => throw Unrelated();
    public void ShowMoviePilotHistoryAction(EmbySessionScope scope, EmbyItem item, Momoka.MoviePilot.MoviePilotHistoryAction action) { }
    public void ShowAniBtScrape(EmbySessionScope scope, EmbyItem item) => throw Unrelated();
    public void ShowMissingEpisodes(EmbyItem item, IReadOnlyList<EmbyItem> missing) => throw Unrelated();
}

internal sealed class JellyfinMenuHandler : HttpMessageHandler
{
    private readonly List<JellyfinFlowRequest> _requests = [];
    public IReadOnlyList<JellyfinFlowRequest> Requests => _requests;
    public Func<JellyfinFlowRequest, HttpResponseMessage?>? Responder { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var authorization = request.Headers.TryGetValues("Authorization", out var values)
            ? string.Join(" ", values) : "";
        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => Uri.UnescapeDataString(pair[0]),
                pair => Uri.UnescapeDataString(pair.Length == 2 ? pair[1] : ""), StringComparer.Ordinal);
        var pending = new JellyfinFlowRequest(request.Method, uri.Host, uri.AbsolutePath, query, uri.Query, cancellationToken)
        {
            AuthorizationStarted = authorization.StartsWith("MediaBrowser ", StringComparison.Ordinal),
            CarriedToken = authorization.Contains("Token=\"flow-token\"", StringComparison.Ordinal),
            TokenInQuery = uri.Query.Contains("api_key", StringComparison.OrdinalIgnoreCase)
                || uri.Query.Contains("token", StringComparison.OrdinalIgnoreCase),
            EmbyHeaderPresent = request.Headers.Contains("X-Emby-Token") || request.Headers.Contains("X-Emby-Authorization")
        };
        _requests.Add(pending);
        var response = Responder?.Invoke(pending);
        if (response is not null) pending.Complete(response);
        return pending.Response;
    }

    public void ReleaseAll()
    {
        foreach (var request in _requests)
            if (!request.Responded) request.FinishFail(HttpStatusCode.ServiceUnavailable, "fixture disposed");
    }
}

internal sealed class JellyfinFlowRequest(HttpMethod method, string host, string path,
    Dictionary<string, string> parameters, string query, CancellationToken token)
{
    private readonly TaskCompletionSource<HttpResponseMessage> _response = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public HttpMethod Method { get; } = method;
    public string Host { get; } = host;
    public string Path { get; } = path;
    public Dictionary<string, string> Parameters { get; } = parameters;
    public string Query { get; } = query;
    public CancellationToken Token { get; } = token;
    public bool AuthorizationStarted { get; init; }
    public bool CarriedToken { get; init; }
    public bool TokenInQuery { get; init; }
    public bool EmbyHeaderPresent { get; init; }
    public bool Responded { get; private set; }
    public Task<HttpResponseMessage> Response => _response.Task;

    /// <summary>造一份 JSON 响应（供 Responder 直接返回；持有中的请求用 <see cref="FinishJson"/> 才放行）。</summary>
    public HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public HttpResponseMessage Bytes(byte[] bytes) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    public HttpResponseMessage Fail(HttpStatusCode status, string text = "synthetic failure") =>
        new(status) { Content = new StringContent(text, Encoding.UTF8, "text/plain") };

    public void FinishJson(string json) => Complete(Json(json));
    public void FinishBytes(byte[] bytes) => Complete(Bytes(bytes));
    public void FinishFail(HttpStatusCode status, string text = "synthetic failure") => Complete(Fail(status, text));

    public void Complete(HttpResponseMessage response)
    {
        Responded = true;
        if (!_response.TrySetResult(response)) response.Dispose();
    }
}
#endif
