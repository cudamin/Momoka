using System.Text.Json;
using Momoka.Scrobbling;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class ScrobblingServiceTests
{
    private static void RegisterHistory()
    {
        Case("打格子历史：两站播放记录在重启后保留且与凭据隔离", async () =>
        {
            var directory = Directory.CreateTempSubdirectory("momoka-scrobbling-records");
            try
            {
                var path = Path.Combine(directory.FullName, "scrobbling-records.json");
                ScrobblingRecord[] bangumi;
                ScrobblingRecord[] douban;
                string placeholder;
                using (var fixture = new Fixture(recordsPath: path))
                {
                    fixture.Enable(ScrobblingProvider.Bangumi);
                    fixture.Enable(ScrobblingProvider.Douban);
                    fixture.Refresh();
                    placeholder = fixture.Settings.Scrobbling.Bangumi.ProtectedAccessToken;
                    await fixture.Create(fixture.Ticket(8)).FinishAsync(90, true);
                    fixture.SeriesName = "Second Offline Series";
                    await fixture.Create(fixture.Ticket(9)).FinishAsync(90, true);
                    bangumi = fixture.Service.GetRecords(ScrobblingProvider.Bangumi).ToArray();
                    douban = fixture.Service.GetRecords(ScrobblingProvider.Douban).ToArray();
                    Assert.Equal(2, bangumi.Length);
                    Assert.Equal(2, douban.Length);
                    Assert.Equal(9, bangumi[0].EpisodeNumber);
                    Assert.Equal("Second Offline Series", douban[0].Title);
                }

                using var reopened = new Fixture(recordsPath: path);
                var reopenedBangumi = reopened.Service.GetRecords(ScrobblingProvider.Bangumi);
                var reopenedDouban = reopened.Service.GetRecords(ScrobblingProvider.Douban);
                Assert.Equal(2, reopenedBangumi.Count, "Bangumi 的记录应从磁盘恢复");
                Assert.Equal(2, reopenedDouban.Count, "豆瓣的记录应从磁盘恢复");
                Assert.True(bangumi.SequenceEqual(reopenedBangumi));
                Assert.True(douban.SequenceEqual(reopenedDouban));
                Assert.Equal(douban[0], reopened.Service.GetLatestRecord(ScrobblingProvider.Douban));
                foreach (var file in directory.GetFiles())
                    Assert.DoesNotContain(placeholder, File.ReadAllText(file.FullName));
                Assert.Equal(0, reopened.BangumiTransport.Requests.Count);
                Assert.Equal(0, reopened.Douban.Marks.Count);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });

        Case("打格子历史：按站点保留最近 100 条并从备份恢复损坏记录", () =>
        {
            var directory = Directory.CreateTempSubdirectory("momoka-scrobbling-records");
            try
            {
                var path = Path.Combine(directory.FullName, "scrobbling-records.json");
                var backup = Path.ChangeExtension(path, ".backup.json");
                var records = Enumerable.Range(1, ScrobblingService.RecordLimitPerProvider + 1)
                    .SelectMany(number => Enum.GetValues<ScrobblingProvider>().Select(provider => new ScrobblingRecord(
                        DateTimeOffset.UnixEpoch.AddMinutes(number), provider, $"匿名作品 {number}",
                        provider == ScrobblingProvider.Bangumi ? number : null, ScrobblingRecordOutcome.Watched, "离线结果")));
                File.WriteAllText(backup, JsonSerializer.Serialize(records));
                const string Corrupt = "{";
                File.WriteAllText(path, Corrupt);

                using var reopened = new Fixture(recordsPath: path);
                foreach (var provider in Enum.GetValues<ScrobblingProvider>())
                {
                    var history = reopened.Service.GetRecords(provider);
                    Assert.Equal(ScrobblingService.RecordLimitPerProvider, history.Count);
                    Assert.Equal($"匿名作品 {ScrobblingService.RecordLimitPerProvider + 1}", history[0].Title);
                    Assert.Equal("匿名作品 2", history[^1].Title);
                }
                Assert.Equal(Corrupt, File.ReadAllText(path));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });

        Case("打格子历史：写盘失败保留上一份文件，后续并发保存补齐两站结果", async () =>
        {
            var directory = Directory.CreateTempSubdirectory("momoka-scrobbling-records");
            try
            {
                var path = Path.Combine(directory.FullName, "scrobbling-records.json");
                var backup = Path.ChangeExtension(path, ".backup.json");
                using var fixture = new Fixture(recordsPath: path);
                fixture.Enable(ScrobblingProvider.Douban);
                fixture.Refresh();
                await fixture.Create(fixture.Ticket(8)).FinishAsync(90, true);
                var previous = File.ReadAllText(path);
                fixture.Enable(ScrobblingProvider.Bangumi);
                fixture.Refresh();
                using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await fixture.Create(fixture.Ticket(9)).FinishAsync(90, true);
                }
                Assert.Equal(previous, File.ReadAllText(path));
                Assert.Equal(1, fixture.Service.GetRecords(ScrobblingProvider.Bangumi).Count);
                Assert.Equal(2, fixture.Service.GetRecords(ScrobblingProvider.Douban).Count);

                var first = fixture.Create(fixture.Ticket(10));
                var second = fixture.Create(fixture.Ticket(11));
                await Task.WhenAll(Task.Run(() => first.FinishAsync(90, true)),
                    Task.Run(() => second.FinishAsync(90, true)));
                using var reopened = new Fixture(recordsPath: path);
                foreach (var provider in Enum.GetValues<ScrobblingProvider>())
                    Assert.True(fixture.Service.GetRecords(provider).SequenceEqual(reopened.Service.GetRecords(provider)));
                var backedUp = JsonSerializer.Deserialize<ScrobblingRecord[]>(File.ReadAllText(backup));
                Assert.Equal(6, backedUp!.Length);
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
                var original = new ScrobblingRecord(DateTimeOffset.UnixEpoch.AddDays(1),
                    ScrobblingProvider.Douban, "旧匿名作品", null, ScrobblingRecordOutcome.Watching, "离线结果");
                var previous = JsonSerializer.Serialize(new[] { original });
                File.WriteAllText(path, previous);
                using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                using var fixture = new Fixture(recordsPath: path);
                fixture.Enable(ScrobblingProvider.Douban);
                fixture.Refresh();
                await fixture.Create(fixture.Ticket(9)).FinishAsync(90, true);
                locked.Dispose();
                Assert.Equal(previous, File.ReadAllText(path));

                await fixture.Create(fixture.Ticket(10)).FinishAsync(90, true);
                using var reopened = new Fixture(recordsPath: path);
                var records = reopened.Service.GetRecords(ScrobblingProvider.Douban);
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
