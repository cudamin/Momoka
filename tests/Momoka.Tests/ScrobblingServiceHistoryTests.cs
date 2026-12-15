using System.Text.Json;
using Momoka.MoviePilot;
using Momoka.Scrobbling;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class ScrobblingServiceTests
{
    private static void RegisterHistory()
    {
        Case("打格子历史：空记录弹窗的内存服务不继承上一次记录，新增记录也不回流", async () =>
        {
            using var original = new Fixture();
            using var fresh = new Fixture();
            foreach (var fixture in new[] { original, fresh })
            {
                fixture.EnableBangumi();
                fixture.Refresh();
            }
            await original.Create(original.Ticket(8)).FinishAsync(90, true);
            Assert.Equal(0, fresh.Service.GetRecords().Count);
            Assert.Null(fresh.Service.GetLatestRecord());
            await fresh.Create(fresh.Ticket(9)).FinishAsync(90, true);
            Assert.Equal(9, fresh.Service.GetRecords().Single().EpisodeNumber);
            Assert.Equal(8, original.Service.GetRecords().Single().EpisodeNumber);
        });

        Case("打格子历史：识别不到时，重启后保留跳过记录与集号", async () =>
        {
            var directory = Directory.CreateTempSubdirectory("momoka-scrobbling-episodes");
            try
            {
                var path = Path.Combine(directory.FullName, "scrobbling-records.json");
                var legacy = new ScrobblingRecord(DateTimeOffset.UnixEpoch, "旧作品", null,
                    ScrobblingRecordOutcome.Skipped, "已跳过同步");
                File.WriteAllText(path, JsonSerializer.Serialize(new[] { legacy }));
                using (var fixture = new Fixture(recordsPath: path))
                {
                    fixture.EnableBangumi();
                    fixture.Identity.Reply = (_, _) => Task.FromResult<MoviePilotScrobblingMatch?>(null);
                    fixture.Refresh();
                    foreach (var season in new[] { 1, 2 })
                        await fixture.Create(fixture.Ticket(7, season)).FinishAsync(90, true);
                }

                using var reopened = new Fixture(recordsPath: path);
                var records = reopened.Service.GetRecords();
                Assert.Equal(3, records.Count);
                Assert.Equal(ScrobblingRecordOutcome.Skipped, records[0].Outcome);
                Assert.Equal(7, records[0].EpisodeNumber);
                Assert.Equal("Offline Series · 第 7 集", ScrobblingRecordTitle.Format(records[0]));
                Assert.Equal("Offline Series · 第 7 集", ScrobblingRecordTitle.Format(records[1]));
                Assert.Equal("旧作品 · 集数未知", ScrobblingRecordTitle.Format(records[2]));
            }
            finally { directory.Delete(recursive: true); }
        });

        Case("打格子历史：播放记录在重启后保留且与凭据隔离", async () =>
        {
            var directory = Directory.CreateTempSubdirectory("momoka-scrobbling-records");
            try
            {
                var path = Path.Combine(directory.FullName, "scrobbling-records.json");
                ScrobblingRecord[] bangumi;
                string placeholder;
                using (var fixture = new Fixture(recordsPath: path))
                {
                    fixture.EnableBangumi();
                    fixture.Refresh();
                    placeholder = fixture.Settings.Scrobbling.Bangumi.ProtectedAccessToken;
                    await fixture.Create(fixture.Ticket(8)).FinishAsync(90, true);
                    fixture.SeriesName = "Second Offline Series";
                    await fixture.Create(fixture.Ticket(9)).FinishAsync(90, true);
                    bangumi = fixture.Service.GetRecords().ToArray();
                    Assert.Equal(2, bangumi.Length);
                    Assert.Equal(9, bangumi[0].EpisodeNumber);
                    Assert.Equal("Second Offline Series", bangumi[0].Title);
                }

                using var reopened = new Fixture(recordsPath: path);
                var reopenedBangumi = reopened.Service.GetRecords();
                Assert.Equal(2, reopenedBangumi.Count, "Bangumi 的记录应从磁盘恢复");
                Assert.True(bangumi.SequenceEqual(reopenedBangumi));
                Assert.Equal(bangumi[0], reopened.Service.GetLatestRecord());
                foreach (var file in directory.GetFiles())
                    Assert.DoesNotContain(placeholder, File.ReadAllText(file.FullName));
                Assert.Equal(0, reopened.BangumiTransport.Requests.Count);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });

        Case("打格子历史：保留最近 100 条并从备份恢复损坏记录", () =>
        {
            var directory = Directory.CreateTempSubdirectory("momoka-scrobbling-records");
            try
            {
                var path = Path.Combine(directory.FullName, "scrobbling-records.json");
                var backup = Path.ChangeExtension(path, ".backup.json");
                var records = Enumerable.Range(1, ScrobblingService.RecordLimit + 1)
                    .Select(number => new ScrobblingRecord(DateTimeOffset.UnixEpoch.AddMinutes(number),
                        $"匿名作品 {number}", number, ScrobblingRecordOutcome.Watched, "离线结果"));
                File.WriteAllText(backup, JsonSerializer.Serialize(records));
                const string Corrupt = "{";
                File.WriteAllText(path, Corrupt);

                using var reopened = new Fixture(recordsPath: path);
                var history = reopened.Service.GetRecords();
                Assert.Equal(ScrobblingService.RecordLimit, history.Count);
                Assert.Equal($"匿名作品 {ScrobblingService.RecordLimit + 1}", history[0].Title);
                Assert.Equal("匿名作品 2", history[^1].Title);
                Assert.Equal(Corrupt, File.ReadAllText(path));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });

        Case("打格子历史：写盘失败保留上一份文件，后续并发保存补齐结果", async () =>
        {
            var directory = Directory.CreateTempSubdirectory("momoka-scrobbling-records");
            try
            {
                var path = Path.Combine(directory.FullName, "scrobbling-records.json");
                var backup = Path.ChangeExtension(path, ".backup.json");
                using var fixture = new Fixture(recordsPath: path);
                fixture.EnableBangumi();
                fixture.Refresh();
                await fixture.Create(fixture.Ticket(8)).FinishAsync(90, true);
                var previous = File.ReadAllText(path);
                using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await fixture.Create(fixture.Ticket(9)).FinishAsync(90, true);
                }
                Assert.Equal(previous, File.ReadAllText(path));
                Assert.Equal(2, fixture.Service.GetRecords().Count);

                var first = fixture.Create(fixture.Ticket(10));
                var second = fixture.Create(fixture.Ticket(11));
                await Task.WhenAll(Task.Run(() => first.FinishAsync(90, true)),
                    Task.Run(() => second.FinishAsync(90, true)));
                using var reopened = new Fixture(recordsPath: path);
                Assert.True(fixture.Service.GetRecords().SequenceEqual(reopened.Service.GetRecords()));
                var backedUp = JsonSerializer.Deserialize<ScrobblingRecord[]>(File.ReadAllText(backup));
                Assert.NotNull(backedUp);
                Assert.True(backedUp!.Length > 0, "备份应保留上一份可读快照");
                var live = fixture.Service.GetRecords();
                Assert.True(backedUp.All(record => live.Contains(record)), "备份只应包含已写入过的记录");
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });

        Case("打格子历史：启动时记录文件被独占，解除后追加而不覆盖旧记录", async () =>
        {
            var directory = Directory.CreateTempSubdirectory("momoka-scrobbling-records");
            try
            {
                var path = Path.Combine(directory.FullName, "scrobbling-records.json");
                var original = new ScrobblingRecord(DateTimeOffset.UnixEpoch.AddDays(1), "旧匿名作品", 3,
                    ScrobblingRecordOutcome.Watched, "离线结果");
                var previous = JsonSerializer.Serialize(new[] { original });
                File.WriteAllText(path, previous);
                using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                using var fixture = new Fixture(recordsPath: path);
                fixture.EnableBangumi();
                fixture.Refresh();
                await fixture.Create(fixture.Ticket(9)).FinishAsync(90, true);
                locked.Dispose();
                Assert.Equal(previous, File.ReadAllText(path));

                await fixture.Create(fixture.Ticket(10)).FinishAsync(90, true);
                using var reopened = new Fixture(recordsPath: path);
                var records = reopened.Service.GetRecords();
                Assert.Equal(3, records.Count);
                Assert.Equal(original, records[^1]);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });
    }
}
