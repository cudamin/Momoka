using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Playback;
using Momoka.Scrobbling;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class ScrobblingServiceTests
{
    private const long DurationTicks = TimeSpan.TicksPerSecond * 100;

    public static void Register()
    {
        RegisterHistory();
        Case("打格子验证：只读检查成功，不读取作品或写收藏", async () =>
        {
            using var fixture = new Fixture();
            fixture.EnableBangumi();
            fixture.Refresh();
            await fixture.Service.CheckConnectionsAsync(CancellationToken.None);
            Assert.Equal(ScrobblingConnectionState.Connected, fixture.Service.BangumiConnection);
            var sent = fixture.BangumiTransport.Requests.Single();
            Assert.Equal("GET /v0/me", sent.Key);
            Assert.True(sent.HeaderMatched);
        });
        Case("打格子验证：默认关闭不请求，Bangumi无密钥显示未配置", async () =>
        {
            using var fixture = new Fixture();
            await fixture.Service.CheckConnectionsAsync(CancellationToken.None);
            Assert.Equal(ScrobblingConnectionState.Unchecked, fixture.Service.BangumiConnection);
            fixture.Settings.Scrobbling.Bangumi.Enabled = true;
            fixture.Refresh();
            await fixture.Service.CheckConnectionsAsync(CancellationToken.None);
            Assert.Equal(ScrobblingConnectionState.MissingCredential, fixture.Service.BangumiConnection);
            Assert.Equal(0, fixture.BangumiTransport.Requests.Count);
        });
        Case("打格子验证：Bangumi失效密钥与服务故障分别显示", async () =>
        {
            using var fixture = new Fixture();
            fixture.EnableBangumi();
            fixture.Refresh();
            fixture.BangumiTransport.FailureStatus = HttpStatusCode.Unauthorized;
            await fixture.Service.CheckConnectionsAsync(CancellationToken.None);
            Assert.Equal(ScrobblingConnectionState.SignedOut, fixture.Service.BangumiConnection);
            fixture.BangumiTransport.FailureStatus = HttpStatusCode.ServiceUnavailable;
            await fixture.Service.CheckConnectionsAsync(CancellationToken.None);
            Assert.Equal(ScrobblingConnectionState.Failed, fixture.Service.BangumiConnection);
        });
        Case("打格子验证：较早的成功不能覆盖重新验证的失效结果", async () =>
        {
            using var fixture = new Fixture();
            fixture.EnableBangumi();
            fixture.Refresh();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.BangumiTransport.CheckGate = gate;
            var old = fixture.Service.CheckConnectionsAsync(CancellationToken.None);
            Assert.Equal(ScrobblingConnectionState.Checking, fixture.Service.BangumiConnection);
            fixture.BangumiTransport.CheckGate = null;
            fixture.BangumiTransport.FailureStatus = HttpStatusCode.Unauthorized;
            await fixture.Service.CheckConnectionsAsync(CancellationToken.None);
            gate.SetResult();
            await old;
            Assert.Equal(ScrobblingConnectionState.SignedOut, fixture.Service.BangumiConnection);
        });
        Case("打格子验证：改配置和离开设置取消检查，旧结果不能重新显示有效", async () =>
        {
            foreach (var changeConfiguration in new[] { true, false })
            {
                using var fixture = new Fixture();
                using var activity = new CancellationTokenSource();
                fixture.EnableBangumi();
                fixture.Refresh();
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                fixture.BangumiTransport.CheckGate = gate;
                var check = fixture.Service.CheckConnectionsAsync(activity.Token);
                if (changeConfiguration) fixture.Service.ConfigurationChanged();
                else activity.Cancel();
                gate.SetResult();
                await check;
                Assert.Equal(ScrobblingConnectionState.Unchecked, fixture.Service.BangumiConnection);
            }
        });
        Case("打格子服务：默认关闭，启用后所有媒体服务器账号均接纳场次", async () =>
        {
            using var fixture = new Fixture();
            var ticket = fixture.Ticket();
            fixture.Refresh();
            Assert.Null(fixture.Service.CreateAttempt(ticket, fixture.Scope, Request()));

            fixture.EnableBangumi();
            fixture.Refresh();
            var attempt = fixture.Create(ticket);
            await attempt.FinishAsync(null, false);
            await fixture.Create(ticket).FinishAsync(5, true);
            Assert.Equal(0, fixture.Identity.Requests.Count);
            Assert.Equal(0, fixture.BangumiTransport.Requests.Count);
        });
        Case("打格子服务：起播不写，进度到标记已看才按集标记", async () =>
        {
            using var fixture = new Fixture();
            fixture.EnableBangumi();
            fixture.Refresh();
            await fixture.Create(fixture.Ticket(1)).FinishAsync(89, true);
            Assert.Equal(0, fixture.BangumiTransport.Requests.Count);
            await fixture.Create(fixture.Ticket(1)).FinishAsync(90, true);
            Assert.Equal(1, fixture.Identity.Requests.Count);
            Assert.True(fixture.BangumiTransport.Requests.Any(request => request.Method == "PATCH"));
            var record = fixture.Service.GetRecords().Single();
            Assert.Equal(ScrobblingRecordOutcome.Watched, record.Outcome);
            Assert.Equal(1, record.EpisodeNumber);
        });
        Case("打格子日志：成功保持静默，识别不到时记录原因、季集和媒体库编号", async () =>
        {
            var sink = new Momoka.Tests.PlaybackSourceRevocation.RecordingSink();
            Log.UseSink(sink);
            try
            {
                using var fixture = new Fixture();
                fixture.EnableBangumi();
                fixture.SeriesProviderIds["Tmdb"] = "123";
                fixture.SeriesProviderIds["Bangumi"] = "77";
                fixture.BangumiTransport.SubjectId = 77;
                fixture.Refresh();
                await fixture.Create(fixture.Ticket()).FinishAsync(90, true);
                Assert.Equal(0, sink.Entries.Count(item => item.Category == "scrobbling"));
                Assert.Equal(ScrobblingRecordOutcome.Watched, fixture.Service.GetRecords().Single().Outcome);

                fixture.Identity.Reply = (_, _) => Task.FromResult<MoviePilotScrobblingMatch?>(null);
                await fixture.Create(fixture.Ticket()).FinishAsync(90, true);

                var record = fixture.Service.GetRecords().Single(item => item.Outcome == ScrobblingRecordOutcome.Skipped);
                Assert.Equal("Offline Series", record.Title);
                Assert.Equal(1, record.EpisodeNumber);
                Assert.Contains("MoviePilot 无法确认播放作品或季集", record.Detail);

                var entry = sink.Entries.Single(item => item.Category == "scrobbling");
                Assert.Equal(LogLevel.Warn, entry.Level);
                Assert.Contains("打格子匹配失败：站点 Bangumi", entry.Message);
                Assert.Contains("作品「Offline Series」", entry.Message);
                Assert.Contains("季 1 集 1", entry.Message);
                Assert.Contains("Tmdb=123", entry.Message);
                Assert.Contains("Bangumi=77", entry.Message);
                Assert.Contains("MoviePilot 无法确认播放作品或季集，已跳过同步", entry.Message);
                Assert.Contains("未取得可确认的作品身份", entry.Message);

                Assert.Equal("Offline Series · 第 1 集", ScrobblingRecordTitle.Format(record));
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });
        Case("打格子日志：识别异常只记录本地原因，不带私有错误", async () =>
        {
            const string PrivateError = "synthetic-private-error";
            var sink = new Momoka.Tests.PlaybackSourceRevocation.RecordingSink();
            Log.UseSink(sink);
            try
            {
                using var fixture = new Fixture();
                fixture.EnableBangumi();
                fixture.Identity.Reply = (_, _) => throw new IOException(PrivateError);
                fixture.Refresh();
                await fixture.Create(fixture.Ticket()).FinishAsync(90, true);

                var entry = sink.Entries.Single(item => item.Category == "scrobbling");
                Assert.Contains("MoviePilot 打格子识别失败，请检查连接和媒体资料", entry.Message);
                Assert.DoesNotContain(PrivateError, entry.Message);
                Assert.Null(entry.Detail);
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });
        foreach (var (route, status, stage) in new[]
        {
            ("/media/42?", HttpStatusCode.BadGateway, "读取作品详情"),
            ("/media/42?", HttpStatusCode.OK, "响应无法解析"),
            ("/tmdb/42/1", HttpStatusCode.ServiceUnavailable, "读取季集")
        })
        {
            Case(FormattableString.Invariant($"打格子日志：真实识别链保留{stage}和 HTTP {(int)status}，不带异常正文"), async () =>
            {
                const string privateResponse = "synthetic-private-upstream-response";
                using var responses = new StubTransport()
                    .Answer("/login/access-token", """{"access_token":"anonymous-only"}""")
                    .Answer("/dashboard/system", "{}")
                    .Answer("/media/42?", """{"media_source":"themoviedb","media_id":42,"type":"电视剧"}""")
                    .Answer(route, status, privateResponse);
                using var client = new MoviePilotClient(responses);
                using var fixture = new Fixture();
                fixture.EnableBangumi();
                fixture.Settings.MoviePilot.Enabled = true;
                fixture.Settings.MoviePilot.Url = "https://fixture.invalid:3001";
                fixture.Settings.MoviePilot.Username = "fixture";
                fixture.SeriesProviderIds["Tmdb"] = "42";
                var credentials = new MoviePilotCredentials(PassthroughSecretProtector.Instance);
                credentials.SetPassword(fixture.Settings.MoviePilot, "anonymous-only");
                using var moviePilot = new MoviePilotService(client, credentials, fixture.Settings);
                Assert.True(await moviePilot.RefreshAvailabilityAsync());
                using var service = new ScrobblingService(fixture.Settings, PassthroughSecretProtector.Instance,
                    fixture.Bangumi, notifyIssue: null, identityLookup: moviePilot);
                var sink = new Momoka.Tests.PlaybackSourceRevocation.RecordingSink();
                Log.UseSink(sink);
                try
                {
                    var attempt = service.CreateAttempt(fixture.Ticket(), fixture.Scope, Request())!;
                    await attempt.FinishAsync(90, true);

                    var record = service.GetRecords().Single();
                    Assert.Equal(ScrobblingRecordOutcome.Failed, record.Outcome);
                    Assert.Equal(0, fixture.BangumiTransport.Requests.Count);
                    var entry = sink.Entries.Single(item => item.Category == "scrobbling");
                    Assert.Contains(stage, entry.Message);
                    Assert.Contains(FormattableString.Invariant($"HTTP {(int)status}"), entry.Message);
                    Assert.DoesNotContain(privateResponse, entry.Message);
                    Assert.DoesNotContain(privateResponse, record.Detail);
                    Assert.Null(entry.Detail);
                }
                finally { Log.UseSink(NullLogSink.Instance); }
            });
        }

        Case("打格子日志：MoviePilot 返回的季集不符时记录实际返回值", async () =>
        {
            var sink = new Momoka.Tests.PlaybackSourceRevocation.RecordingSink();
            Log.UseSink(sink);
            try
            {
                using var fixture = new Fixture();
                fixture.EnableBangumi();
                fixture.Identity.Reply = (_, _) => Task.FromResult<MoviePilotScrobblingMatch?>(
                    new(fixture.Identity.Stamp, "themoviedb", "11", 11, 9, 1, 100, 101));
                fixture.Refresh();
                await fixture.Create(fixture.Ticket()).FinishAsync(90, true);

                var entry = sink.Entries.Single(item => item.Category == "scrobbling");
                Assert.Contains("打格子匹配失败", entry.Message);
                Assert.Contains("MoviePilot 返回 themoviedb 11，季 9 集 1", entry.Message);
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });

        Case("打格子日志：Bangumi 找不到对应集时记录跳过原因", async () =>
        {
            var sink = new Momoka.Tests.PlaybackSourceRevocation.RecordingSink();
            Log.UseSink(sink);
            try
            {
                using var fixture = new Fixture();
                fixture.EnableBangumi();
                fixture.SeriesProviderIds["Bangumi"] = "101";
                fixture.BangumiTransport.Episodes = [(1001, 1)];
                fixture.Refresh();
                await fixture.Create(fixture.Ticket(8)).FinishAsync(90, true);

                var entry = sink.Entries.Single(item => item.Category == "scrobbling");
                Assert.Contains("站点 Bangumi", entry.Message);
                Assert.Contains("季 1 集 8", entry.Message);
                Assert.Contains("Bangumi=101", entry.Message);
                Assert.Contains("对应集号无法确认，已跳过", entry.Message);
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });

        Case("打格子日志：未连接 MoviePilot 时记录媒体库编号并跳过", async () =>
        {
            var sink = new Momoka.Tests.PlaybackSourceRevocation.RecordingSink();
            Log.UseSink(sink);
            try
            {
                using var fixture = new Fixture();
                fixture.EnableBangumi();
                fixture.SeriesProviderIds["Tmdb"] = "123";
                fixture.Identity.Stamp = "";
                fixture.Refresh();
                await fixture.Create(fixture.Ticket()).FinishAsync(90, true);

                var entry = sink.Entries.Single(item => item.Category == "scrobbling");
                Assert.Contains("站点 Bangumi", entry.Message);
                Assert.Contains("作品「Offline Series」", entry.Message);
                Assert.Contains("季 1 集 1", entry.Message);
                Assert.Contains("Tmdb=123", entry.Message);
                Assert.Contains("请先连接 MoviePilot，已跳过打格子", entry.Message);
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });

        Case("打格子日志：Bangumi 核对失败也写入警告日志", async () =>
        {
            var sink = new Momoka.Tests.PlaybackSourceRevocation.RecordingSink();
            Log.UseSink(sink);
            try
            {
                using var fixture = new Fixture();
                fixture.EnableBangumi();
                fixture.SeriesProviderIds["Bangumi"] = "101";
                fixture.BangumiTransport.FailureStatus = HttpStatusCode.ServiceUnavailable;
                fixture.Refresh();
                await fixture.Create(fixture.Ticket()).FinishAsync(90, true);

                var record = fixture.Service.GetRecords().Single();
                Assert.Equal(ScrobblingRecordOutcome.Failed, record.Outcome);
                Assert.Equal("Bangumi 单集核对失败，已跳过同步", record.Detail);
                var entry = sink.Entries.Single(item => item.Category == "scrobbling");
                Assert.Equal(LogLevel.Warn, entry.Level);
                Assert.Contains("打格子匹配失败：站点 Bangumi", entry.Message);
                Assert.Contains("作品「Offline Series」", entry.Message);
                Assert.Contains("季 1 集 1", entry.Message);
                Assert.Contains("Bangumi=101", entry.Message);
                Assert.Contains("Bangumi 单集核对失败，已跳过同步", entry.Message);
                Assert.Null(entry.Detail);
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });

        Case("打格子日志：查询作品超时也写入警告日志", async () =>
        {
            var sink = new Momoka.Tests.PlaybackSourceRevocation.RecordingSink();
            Log.UseSink(sink);
            try
            {
                using var fixture = new Fixture(syncTimeout: TimeSpan.FromMilliseconds(150));
                fixture.EnableBangumi();
                fixture.SeriesProviderIds["Bangumi"] = "101";
                fixture.BangumiTransport.SubjectGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                fixture.Refresh();
                await fixture.Create(fixture.Ticket()).FinishAsync(90, true);
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
                while ((fixture.Service.GetRecords().Count == 0
                        || sink.Entries.Count(item => item.Category == "scrobbling") == 0)
                    && DateTime.UtcNow < deadline)
                    await Task.Delay(10);

                var record = fixture.Service.GetRecords().Single();
                Assert.Equal(ScrobblingRecordOutcome.Failed, record.Outcome);
                Assert.Equal("查询作品超时，已跳过同步", record.Detail);
                var entry = sink.Entries.Single(item => item.Category == "scrobbling");
                Assert.Equal(LogLevel.Warn, entry.Level);
                Assert.Contains("打格子匹配失败：站点 Bangumi", entry.Message);
                Assert.Contains("作品「Offline Series」", entry.Message);
                Assert.Contains("季 1 集 1", entry.Message);
                Assert.Contains("Bangumi=101", entry.Message);
                Assert.Contains("查询作品超时，已跳过同步", entry.Message);
                Assert.Null(entry.Detail);
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });

        Case("打格子日志：写入收藏失败也写入警告日志且不带私有错误", async () =>
        {
            const string PrivateError = "synthetic-private-error";
            var sink = new Momoka.Tests.PlaybackSourceRevocation.RecordingSink();
            Log.UseSink(sink);
            try
            {
                using var fixture = new Fixture();
                fixture.EnableBangumi();
                fixture.SeriesProviderIds["Bangumi"] = "101";
                fixture.BangumiTransport.PatchDelay = _ => Task.FromException(new HttpRequestException(PrivateError));
                fixture.Refresh();
                await fixture.Create(fixture.Ticket()).FinishAsync(90, true);

                var record = fixture.Service.GetRecords().Single();
                Assert.Equal(ScrobblingRecordOutcome.Failed, record.Outcome);
                Assert.Equal("未能确认同步结果，请到站点核对", record.Detail);
                var entry = sink.Entries.Single(item => item.Category == "scrobbling");
                Assert.Equal(LogLevel.Warn, entry.Level);
                Assert.Contains("打格子同步失败：站点 Bangumi", entry.Message);
                Assert.Contains("作品「Offline Series」", entry.Message);
                Assert.Contains("季 1 集 1", entry.Message);
                Assert.Contains("Bangumi=101", entry.Message);
                Assert.Contains("未能确认同步结果，请到站点核对", entry.Message);
                Assert.DoesNotContain(PrivateError, entry.Message);
                Assert.Null(entry.Detail);
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });

        Case("打格子服务：连载第八集跳过特别篇，Bangumi 按集标记", async () =>
        {
            using var fixture = new Fixture();
            fixture.EnableBangumi();
            fixture.SeriesStatus = "Continuing";
            fixture.EpisodeCount = 8;
            fixture.SeasonNumbers = [0, 1];
            fixture.IncludeInterleavedSpecial = true;
            fixture.Refresh();
            await fixture.Create(fixture.Ticket(8)).FinishAsync(90, true);

            var record = fixture.Service.GetRecords().Single();
            Assert.Equal(ScrobblingRecordOutcome.Watched, record.Outcome);
            Assert.Equal(8, record.EpisodeNumber);
            var update = fixture.BangumiTransport.Requests.Single(request => request.Key == "PATCH /v0/users/-/collections/101/episodes");
            using var body = JsonDocument.Parse(update.Body);
            Assert.Equal(1008L, body.RootElement.GetProperty("episode_id")[0].GetInt64());
        });

        Case("打格子服务：详情补齐父剧再匹配，父剧缺失或集号冲突会记录跳过", async () =>
        {
            foreach (var issue in new[] { "ready", "no-data", "wrong-episode", "wrong-parent" })
            {
                using var fixture = new Fixture();
                fixture.EnableBangumi();
                fixture.EpisodeDetail = issue switch
                {
                    "ready" => new() { Id = "episode-1", Type = EmbyItemType.Episode, SeriesId = "series", ParentIndexNumber = 1, IndexNumber = 1 },
                    "wrong-episode" => new() { Id = "episode-1", Type = EmbyItemType.Episode, SeriesId = "series", ParentIndexNumber = 1, IndexNumber = 2 },
                    "wrong-parent" => new() { Id = "episode-1", Type = EmbyItemType.Episode, SeriesId = "other", ParentIndexNumber = 2, IndexNumber = 1 },
                    _ => null
                };
                fixture.Refresh();
                var ticket = fixture.Ticket(1);
                ticket.Item.SeriesId = null;
                ticket.Item.SeriesName = "播放时的作品";
                ticket.Item.ParentIndexNumber = null;

                await fixture.Create(ticket).FinishAsync(90, true);

                var record = fixture.Service.GetRecords().Single();
                Assert.Equal(issue == "ready" ? ScrobblingRecordOutcome.Watched : ScrobblingRecordOutcome.Skipped, record.Outcome, issue);
                if (issue != "ready")
                {
                    Assert.Equal("播放时的作品 · 第 1 集", ScrobblingRecordTitle.Format(record), issue);
                }
                Assert.Equal(issue == "ready" ? 1 : 0, fixture.Identity.Requests.Count);
            }
        });

        Case("打格子通知：共享媒体库读取失败只记一次且不带响应正文", async () =>
        {
            using var fixture = new Fixture();
            fixture.EnableBangumi();
            fixture.Settings.Scrobbling.NotifyOnFailure = true;
            fixture.Playback.Transport.Reply = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("synthetic server response")
            });
            fixture.Refresh();
            await fixture.Create(fixture.Ticket(8)).FinishAsync(90, true);

            Assert.Equal(0, fixture.BangumiTransport.Requests.Count);
            var record = fixture.Service.GetRecords().Single();
            Assert.Equal(ScrobblingRecordOutcome.Failed, record.Outcome);
            Assert.Equal("自动匹配读取媒体库信息失败，已跳过同步", record.Detail);
            var notification = fixture.Notifications.Single();
            Assert.Equal(ScrobblingRecordOutcome.Failed, notification.Outcome);
            Assert.Equal("自动匹配读取媒体库信息失败，已跳过同步", notification.Detail);
        });

        Case("打格子通知：成功保持静默，无法可靠匹配只提示一次", async () =>
        {
            using var fixture = new Fixture();
            fixture.EnableBangumi();
            fixture.Settings.Scrobbling.NotifyOnFailure = true;
            fixture.Refresh();
            await fixture.Create(fixture.Ticket()).FinishAsync(90, true);
            Assert.Equal(0, fixture.Notifications.Count);
            fixture.Identity.Reply = (_, _) => Task.FromResult<MoviePilotScrobblingMatch?>(null);
            await fixture.Create(fixture.Ticket()).FinishAsync(90, true);

            var record = fixture.Service.GetLatestRecord()!;
            Assert.Equal(ScrobblingRecordOutcome.Skipped, record.Outcome);
            var notification = fixture.Notifications.Single();
            Assert.Equal(ScrobblingRecordOutcome.Skipped, notification.Outcome);
            Assert.Equal(record.Detail, notification.Detail);
            fixture.Settings.Scrobbling.NotifyOnFailure = false;
            await fixture.Create(fixture.Ticket()).FinishAsync(90, true);
            Assert.Equal(1, fixture.Notifications.Count);
        });

        Case("打格子通知：Bangumi 拒绝请求时提示令牌无效且零写入", async () =>
        {
            using var fixture = new Fixture();
            fixture.EnableBangumi();
            fixture.Settings.Scrobbling.NotifyOnFailure = true;
            fixture.BangumiTransport.FailureStatus = HttpStatusCode.Unauthorized;
            fixture.Refresh();

            await fixture.Create(fixture.Ticket(12)).FinishAsync(90, true);

            const string Reason = "Bangumi 拒绝请求，请检查令牌和权限";
            Assert.Equal((ScrobblingRecordOutcome.Failed, Reason), fixture.Notifications.Single());
            Assert.Equal(Reason, fixture.Service.GetRecords().Single().Detail);
        });

        Case("打格子通知：配置修改或退出媒体账号取消在途写入，迟到失败不会通知", async () =>
        {
            foreach (var revokeAccount in new[] { false, true })
            {
                using var fixture = new Fixture();
                fixture.EnableBangumi();
                fixture.Settings.Scrobbling.NotifyOnFailure = true;
                var entered = Signal();
                var cancelled = Signal();
                var lateReply = new TaskCompletionSource();
                fixture.BangumiTransport.PatchDelay = async token =>
                {
                    using var registration = token.Register(() => cancelled.TrySetResult());
                    entered.TrySetResult();
                    await lateReply.Task.ConfigureAwait(false);
                };
                fixture.Refresh();
                var finish = fixture.Create(fixture.Ticket(1)).FinishAsync(90, true);
                try
                {
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    if (revokeAccount) fixture.Playback.Session.SignOut();
                    else
                    {
                        fixture.Settings.Scrobbling.Bangumi.Enabled = false;
                        fixture.Refresh();
                    }
                    await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
                }
                finally { lateReply.TrySetException(new IOException("synthetic response after cancellation")); }
                await finish;
                Assert.Equal(0, fixture.Service.GetRecords().Count);
                Assert.Equal(0, fixture.Notifications.Count);
            }
        });

        Case("打格子服务：MoviePilot 连接代次改变，旧识别结果不能提交", async () =>
        {
            using var fixture = new Fixture();
            fixture.EnableBangumi();
            var entered = Signal();
            var release = Signal();
            fixture.Identity.Reply = async (request, _) =>
            {
                entered.TrySetResult();
                await release.Task.ConfigureAwait(false);
                return new("offline-mp", "themoviedb", "11", 11, request.Season, request.Episode, 1234, 101);
            };
            fixture.Refresh();
            var sync = fixture.Create(fixture.Ticket()).FinishAsync(90, true);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                fixture.Identity.Stamp = "replacement-mp";
            }
            finally { release.TrySetResult(); }
            await sync;
            Assert.Equal(0, fixture.BangumiTransport.Requests.Count);
            Assert.Equal(0, fixture.Service.GetRecords().Count);
        });

        Case("打格子服务：创建场次后起播前切换 MoviePilot，旧场次不向新连接发请求", async () =>
        {
            using var fixture = new Fixture();
            fixture.EnableBangumi();
            fixture.Settings.Scrobbling.NotifyOnFailure = true;
            fixture.Refresh();
            var attempt = fixture.Create(fixture.Ticket(12));
            fixture.Identity.Stamp = "replacement-mp";

            await attempt.FinishAsync(90, true);

            Assert.Equal(0, fixture.Identity.Requests.Count);
            Assert.Equal(0, fixture.BangumiTransport.Requests.Count);
            Assert.Equal(0, fixture.Notifications.Count);
            Assert.Equal(0, fixture.Service.GetRecords().Count);
        });

        Case("打格子通知：已匹配 Bangumi 作品但找不到对应集时提醒，零收藏写入", async () =>
        {
            using var fixture = new Fixture();
            fixture.EnableBangumi();
            fixture.Settings.Scrobbling.NotifyOnFailure = true;
            fixture.SeriesProviderIds["Bangumi"] = "101";
            fixture.BangumiTransport.Episodes = [(1001, 1)];
            fixture.Refresh();
            await fixture.Create(fixture.Ticket(8)).FinishAsync(90, true);
            Assert.Equal(ScrobblingRecordOutcome.Skipped, fixture.Service.GetRecords().Single().Outcome);
            Assert.Equal((ScrobblingRecordOutcome.Skipped, "对应集号无法确认，已跳过"),
                fixture.Notifications.Single());
            Assert.True(fixture.BangumiTransport.Requests.All(request => request.Method == "GET"));
        });

        Case("打格子服务：Bangumi 编号优先，保留已有收藏和已看集", async () =>
        {
            using var fixture = new Fixture();
            fixture.EnableBangumi();
            fixture.SeriesProviderIds["Bangumi"] = "101";
            fixture.BangumiTransport.CollectionExists = true;
            fixture.BangumiTransport.EpisodeWatched = true;
            fixture.Refresh();
            await fixture.Create(fixture.Ticket(1)).FinishAsync(100, true);
            Assert.Equal(5, fixture.BangumiTransport.Requests.Count);
            Assert.False(fixture.BangumiTransport.Requests.Any(request => request.Method != "GET"));
        });

        Case("打格子服务：固定播放来源独立于后来切换的默认媒体账号", async () =>
        {
            using var fixture = new Fixture();
            fixture.Settings.AggregateMode = true;
            fixture.EnableBangumi();
            fixture.Refresh();
            var original = fixture.Scope;
            var account = new AccountProfile { Id = "second-account", Username = "second", UserId = "second", ProtectedAccessToken = "offline-second" };
            var server = new ServerProfile { Id = "second-server", Url = "https://second.invalid", Accounts = [account] };
            Assert.True(await fixture.Playback.Session.TryRestoreAsync(server, account, CancellationToken.None));
            Assert.True(original.IsAvailable);
            Assert.Equal("second", fixture.Playback.Session.Capture().UserName);
            fixture.Refresh();
            await fixture.Create(fixture.Ticket(1), original).FinishAsync(90, true);
            var second = fixture.Playback.Session.Capture();
            await fixture.Create(fixture.Ticket(1, scope: second), second).FinishAsync(90, true);
            Assert.Equal(2, fixture.BangumiTransport.Requests.Count(request => request.Method == "PATCH"));
        });

        Case("打格子服务：场次捕获起播集号和剧集ID快照", async () =>
        {
            using var fixture = new Fixture();
            fixture.EnableBangumi();
            fixture.Refresh();
            var ticket = fixture.Ticket(1);
            var attempt = fixture.Create(ticket);
            ticket.Item.IndexNumber = 12;
            ticket.Item.SeriesId = "changed-series";
            ticket.Item.ParentIndexNumber = 99;
            await attempt.FinishAsync(90, true);
            Assert.True(fixture.Playback.Transport.Requests.Any(request => request.Path.EndsWith("/Users/a/Items/series", StringComparison.Ordinal)));
            Assert.False(fixture.Playback.Transport.Requests.Any(request => request.Path.EndsWith("/Users/a/Items/changed-series", StringComparison.Ordinal)));
            var write = fixture.BangumiTransport.Requests.Single(request => request.Method == "PATCH");
            using var body = JsonDocument.Parse(write.Body);
            Assert.Equal(1001L, body.RootElement.GetProperty("episode_id")[0].GetInt64());
        });

        Case("打格子服务：Stop 停止接纳并取消进行中同步，Dispose 仍幂等", async () =>
        {
            using var fixture = new Fixture();
            fixture.EnableBangumi();
            fixture.Refresh();
            var attempt = fixture.Create(fixture.Ticket(1));
            fixture.Service.Stop();
            fixture.Service.Stop();
            Assert.Null(fixture.Service.CreateAttempt(fixture.Ticket(), fixture.Scope, Request()));
            await attempt.FinishAsync(90, true);
            Assert.Equal(0, fixture.BangumiTransport.Requests.Count);
            fixture.Service.ConfigurationChanged();
            fixture.Service.Dispose();
            fixture.Service.Dispose();
            Assert.Null(fixture.Service.CreateAttempt(fixture.Ticket(), fixture.Scope, Request()));
        });

        Case("打格子服务：双次释放和释放后配置更新均安全", async () =>
        {
            using var fixture = new Fixture();
            fixture.EnableBangumi();
            fixture.Refresh();
            var attempt = fixture.Create(fixture.Ticket(1));
            fixture.Service.Dispose();
            fixture.Service.Dispose();
            fixture.Service.ConfigurationChanged();
            await attempt.FinishAsync(90, true);
            Assert.Equal(0, fixture.BangumiTransport.Requests.Count);
            Assert.Null(fixture.Service.CreateAttempt(fixture.Ticket(), fixture.Scope, Request()));
        });

        Case("打格子记录：旧文件里的豆瓣记录读入时丢弃，Bangumi 记录保留并改写", () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "momoka-scrobbling-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "records.json");
            try
            {
                File.WriteAllText(path, """
                    [
                      {"At":"2026-01-01T00:00:00+00:00","Provider":0,"Title":"旧 Bangumi 记录","EpisodeNumber":3,"Outcome":1,"Detail":"对应集已标记看过"},
                      {"At":"2026-01-02T00:00:00+00:00","Provider":1,"Title":"旧豆瓣记录","EpisodeNumber":null,"Outcome":0,"SeasonNumber":2,"Detail":"豆瓣已标记在看"}
                    ]
                    """);
                using var http = new HttpClient(new BangumiTransport());
                using var bangumi = new BangumiClient(http);
                using var service = new ScrobblingService(new AppSettings(), PassthroughSecretProtector.Instance,
                    bangumi, notifyIssue: null, recordsPath: path);

                var records = service.GetRecords();
                Assert.Equal(1, records.Count);
                Assert.Equal("旧 Bangumi 记录", records[0].Title);
                Assert.DoesNotContain("豆瓣", File.ReadAllText(path));
                Assert.DoesNotContain("\"Provider\"", File.ReadAllText(path));
            }
            finally { Directory.Delete(directory, recursive: true); }
        });
    }

    private static PlaybackRequest Request() => new()
    {
        MediaUrl = new Uri("https://media.invalid/offline.mkv"),
        Title = "离线测试",
        ItemId = "episode",
        RunTimeTicks = DurationTicks
    };

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Case(string name, Func<Task> run) => Test(name, () => run().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult());
    private static void Case(string name, Action run) => Test(name, run);

    private sealed class Fixture : IDisposable
    {
        public PlaybackLifecycleTests.Fixture Playback { get; } = new();
        public string SeriesName { get; set; } = "Offline Series";
        public int? SeriesYear { get; set; } = 2024;
        public string? SeriesStatus { get; set; }
        public Dictionary<string, string> SeriesProviderIds { get; } = new(StringComparer.Ordinal);
        public IReadOnlyList<int> SeasonNumbers { get; set; } = [1];
        public bool IncludeInterleavedSpecial { get; set; }
        public int? MissingEpisodeNumber { get; set; }
        public int EpisodeCount { get; set; } = 12;
        public int EpisodeSeason { get; set; } = 1;
        public AppSettings Settings => Playback.Settings;
        public EmbySessionScope Scope { get; }
        public FakeIdentityLookup Identity { get; } = new();
        public EmbyItem? EpisodeDetail { get; set; }
        public BangumiTransport BangumiTransport { get; } = new();
        public HttpClient Http { get; }
        public BangumiClient Bangumi { get; }
        public ScrobblingService Service { get; }
        public ConcurrentQueue<(ScrobblingRecordOutcome Outcome, string Detail)> Notifications { get; } = new();

        public Fixture(TimeSpan? syncTimeout = null, Action? onNotification = null, string? recordsPath = null)
        {
            Scope = Playback.Session.Capture();
            Playback.Transport.Reply = ReplyPlaybackAsync;
            Http = new HttpClient(BangumiTransport);
            Bangumi = new BangumiClient(Http);
            Service = new ScrobblingService(Settings, PassthroughSecretProtector.Instance, Bangumi,
                (outcome, detail) =>
                {
                    Notifications.Enqueue((outcome, detail));
                    onNotification?.Invoke();
                }, syncTimeout, Identity, recordsPath);
        }

        public void EnableBangumi()
        {
            Settings.Scrobbling.Bangumi.Enabled = true;
            Settings.Scrobbling.Bangumi.ProtectedAccessToken = "synthetic-bangumi-placeholder";
        }

        public PlaybackTicket Ticket(int episode = 1, int season = 1, EmbySessionScope? scope = null)
        {
            var ticket = PlaybackLifecycleTests.Ticket($"episode-{episode}");
            ticket.Item.Type = EmbyItemType.Episode;
            ticket.Item.IndexNumber = episode;
            ticket.Item.ParentIndexNumber = season;
            ticket.Item.SeriesId = "series";
            (scope ?? Scope).Bind(ticket.Item);
            return ticket;
        }

        public PlaybackScrobblingAttempt Create(PlaybackTicket ticket, EmbySessionScope? scope = null)
        {
            var attempt = Service.CreateAttempt(ticket, scope ?? Scope, Request());
            Assert.NotNull(attempt);
            return attempt!;
        }

        public void Refresh() => Service.ConfigurationChanged();
        public void Dispose() { Service.Dispose(); Bangumi.Dispose(); Http.Dispose(); Playback.Dispose(); }

        private Task<HttpResponseMessage> ReplyPlaybackAsync(PlaybackLifecycleTests.Sent sent, CancellationToken token)
        {
            if (sent.Path.EndsWith($"/Items/{EpisodeDetail?.Id ?? "episode-1"}", StringComparison.Ordinal))
                return Task.FromResult(Json(JsonSerializer.Serialize(EpisodeDetail ?? new EmbyItem())));
            if (sent.Path.EndsWith("/Items/series", StringComparison.Ordinal))
                return Task.FromResult(Json(JsonSerializer.Serialize(new
                {
                    Id = "series",
                    Type = "Series",
                    Name = SeriesName,
                    OriginalTitle = "",
                    ProductionYear = SeriesYear,
                    Status = SeriesStatus,
                    ProviderIds = SeriesProviderIds
                })));
            if (sent.Path.EndsWith("/Shows/series/Seasons", StringComparison.Ordinal))
                return Task.FromResult(Json(JsonSerializer.Serialize(new
                {
                    Items = SeasonNumbers.Select((number, index) => new
                    { Id = $"season-{index + 1}", Type = "Season", IndexNumber = number }).ToArray()
                })));
            if (sent.Path.EndsWith("/Shows/series/Episodes", StringComparison.Ordinal))
            {
                var episodes = Enumerable.Range(1, EpisodeCount).Where(index => index != MissingEpisodeNumber).Select(index => new
                {
                    Id = $"episode-{index}",
                    Type = "Episode",
                    IndexNumber = index,
                    ParentIndexNumber = EpisodeSeason
                }).ToList();
                if (IncludeInterleavedSpecial) episodes.Add(new
                {
                    Id = "special-1",
                    Type = "Episode",
                    IndexNumber = 1,
                    ParentIndexNumber = 0
                });
                return Task.FromResult(Json(JsonSerializer.Serialize(new { Items = episodes })));
            }
            return Task.FromResult(Json("{}"));
        }
    }

    private sealed record LookupRequest(string Title, int Season, int Episode);

    private sealed class FakeIdentityLookup : IScrobblingIdentityLookup
    {
        public ConcurrentQueue<LookupRequest> Requests { get; } = new();
        public string Stamp { get; set; } = "offline-mp";
        public int? TmdbSeasonLastEpisode { get; set; } = 12;
        public bool HasTmdbEpisode { get; set; } = true;
        public Func<LookupRequest, CancellationToken, Task<MoviePilotScrobblingMatch?>>? Reply { get; set; }
        public string ScrobblingConnectionStamp => Stamp;

        public bool IsCurrentScrobblingConnection(string stamp) => Stamp.Length > 0 && stamp == Stamp;

        public Task<MoviePilotScrobblingMatch?> ResolveScrobblingEpisodeAsync(string title, string? originalTitle,
            int? year, IReadOnlyDictionary<string, string>? providerIds, int season, int episode,
            CancellationToken cancellationToken, string expectedConnectionStamp)
        {
            if (!IsCurrentScrobblingConnection(expectedConnectionStamp)) return Task.FromResult<MoviePilotScrobblingMatch?>(null);
            var request = new LookupRequest(title, season, episode);
            Requests.Enqueue(request);
            if (Reply is { } reply) return reply(request, cancellationToken);
            var tmdbId = Number("Tmdb");
            var source = tmdbId.HasValue ? "themoviedb" : "bangumi";
            var mediaId = tmdbId ?? Number("Bangumi") ?? 101;
            var match = new MoviePilotScrobblingMatch(Stamp, source, mediaId.ToString(),
                tmdbId is { } id ? (int)id : null, season, episode, tmdbId.HasValue && HasTmdbEpisode ? 999 : null,
                Number("Bangumi") ?? 101, TmdbSeasonLastEpisode: tmdbId.HasValue ? TmdbSeasonLastEpisode : null);
            return Task.FromResult<MoviePilotScrobblingMatch?>(match);

            long? Number(string key) => long.TryParse(providerIds?.GetValueOrDefault(key), out var value) ? value : null;
        }
    }

    private sealed record Sent(string Method, string Path, string Query, string Body, string Host, string? Scheme, bool HeaderMatched)
    {
        public string Key => Method + " " + Path;
    }

    private sealed class BangumiTransport : HttpMessageHandler
    {
        public ConcurrentQueue<Sent> Requests { get; } = new();
        public bool CollectionExists { get; set; }
        public bool EpisodeWatched { get; set; }
        public bool Reject { get; set; }
        public HttpStatusCode? FailureStatus { get; set; }
        public TaskCompletionSource? CheckGate { get; set; }
        public TaskCompletionSource? SubjectGate { get; set; }
        public Func<CancellationToken, Task>? PatchDelay { get; set; }
        public int SubjectId { get; set; } = 101;
        public int SubjectEpisodeCount { get; set; } = 12;
        public string? SearchResults { get; set; }
        public string? SearchSecondPage { get; set; }
        public string? EpisodeList { get; set; }
        public Dictionary<int, (int SubjectId, int Type)> EpisodeDetails { get; } = [];
        public IReadOnlyList<(int Id, int Number)> Episodes { get; set; } = Enumerable.Range(1, 12)
            .Select(number => (1000 + number, number)).ToArray();

        public void ClearRequests()
        {
            while (Requests.TryDequeue(out _)) { }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var sent = new Sent(request.Method.Method, uri.AbsolutePath, uri.Query,
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken),
                uri.Host, request.Headers.Authorization?.Scheme,
                request.Headers.Authorization?.Parameter == "synthetic-bangumi-placeholder");
            if (sent.Key == "GET /v0/me" && CheckGate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            if (sent.Key == $"GET /v0/subjects/{SubjectId}" && SubjectGate is { } subjectGate)
            {
                await subjectGate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            if (sent.Method == "PATCH" && PatchDelay is { } delay)
            {
                await delay(cancellationToken).ConfigureAwait(false);
            }
            Requests.Enqueue(sent);
            if (FailureStatus is { } failure) return Json("{}", failure);
            if (Reject) return Json("{}", HttpStatusCode.ServiceUnavailable);
            if (sent.Key == "POST /v0/search/subjects")
            {
                if (sent.Query.Contains("&offset=20", StringComparison.Ordinal) && SearchSecondPage is not null) return Json(SearchSecondPage);
                return Json(SearchResults ?? "{\"data\":[{\"id\":101,\"name_cn\":\"Offline Series\",\"name\":\"Offline Series\",\"date\":\"2024-01-01\",\"eps\":12}]}");
            }
            if (sent.Key == $"GET /v0/subjects/{SubjectId}")
                return Json(JsonSerializer.Serialize(new { id = SubjectId, type = 2, name_cn = "Offline Series", eps = SubjectEpisodeCount }));
            if (sent.Key.StartsWith("GET /v0/episodes/", StringComparison.Ordinal)
                && int.TryParse(uri.Segments[^1], out var id) && EpisodeDetails.TryGetValue(id, out var detail))
                return Json(JsonSerializer.Serialize(new { id, subject_id = detail.SubjectId, type = detail.Type }));
            if (sent.Key == "GET /v0/episodes")
            {
                if (EpisodeList is not null) return Json(EpisodeList);
                var episodes = Episodes.Select(episode => new { id = episode.Id, sort = episode.Number, type = 0 }).ToArray();
                return Json(JsonSerializer.Serialize(new { data = episodes, total = episodes.Length }));
            }
            if (sent.Key == "GET /v0/me") return Json("{\"username\":\"bangumi-fixture\"}");
            if (sent.Key == $"GET /v0/users/bangumi-fixture/collections/{SubjectId}")
                return Json("{\"type\":2,\"rate\":8,\"comment\":\"keep\",\"tags\":[\"keep\"]}", CollectionExists ? HttpStatusCode.OK : HttpStatusCode.NotFound);
            if (sent.Key == $"POST /v0/users/-/collections/{SubjectId}") return Json("{}", HttpStatusCode.NoContent);
            if (sent.Key.StartsWith("GET /v0/users/-/collections/-/episodes/", StringComparison.Ordinal))
            {
                var episodeId = long.Parse(sent.Key[(sent.Key.LastIndexOf('/') + 1)..]);
                return Json(JsonSerializer.Serialize(new { episode = new { id = episodeId }, type = EpisodeWatched ? 2 : 0 }));
            }
            if (sent.Key == $"PATCH /v0/users/-/collections/{SubjectId}/episodes") return Json("{}", HttpStatusCode.NoContent);
            return Json("{}", HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
