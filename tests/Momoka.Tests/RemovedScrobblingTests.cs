using System.IO;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Infrastructure;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>打格子功能退役后，旧设置与偏好备份里的 Scrobbling 段必须直接被忽略。</summary>
internal static class RemovedScrobblingTests
{
    internal static void Register()
    {
        Test("打格子退役：旧设置里的 Scrobbling 段读入忽略，不再报错也不回写", () =>
        {
            var payloads = new[]
            {
                "{\"SchemaVersion\":30,\"Scrobbling\":{\"Bangumi\":{\"Enabled\":true,\"ProtectedAccessToken\":\"synthetic-placeholder\"}}}",
                "{\"SchemaVersion\":30,\"Scrobbling\":null}",
                "{\"SchemaVersion\":30,\"Scrobbling\":{\"Bangumi\":null}}",
                "{\"SchemaVersion\":30,\"Scrobbling\":{\"Bangumi\":{\"ProtectedAccessToken\":null}}}",
                "{\"SchemaVersion\":30,\"Scrobbling\":{\"NotifyOnFailure\":\"invalid\"}}"
            };
            foreach (var json in payloads)
            {
                var settings = SettingsMigration.FromJson(json, PassthroughSecretProtector.Instance);
                var written = JsonSerializer.Serialize(settings, SettingsSerializer.WriteOptions);
                Assert.DoesNotContain("Scrobbling", written);
                Assert.DoesNotContain("synthetic-placeholder", written);
            }
        });

        Test("打格子退役：设置模型与数据路径不再暴露打格子入口", () =>
        {
            Assert.Null(typeof(AppSettings).GetProperty("Scrobbling"));
            Assert.Null(typeof(AppPaths).GetProperty("ScrobblingRecordsFile"));
            Assert.DoesNotContain("Scrobbling", JsonSerializer.Serialize(new AppSettings(), SettingsSerializer.WriteOptions));
        });

        Test("打格子退役：旧偏好备份忽略 Scrobbling 段且不覆盖其他偏好", () =>
        {
            var json = "{\"SchemaVersion\":30,\"Scrobbling\":{\"NotifyOnFailure\":true},\"Ui\":{\"Theme\":\"light\"}}";
            var backup = SettingsMigration.FromJson(json, PassthroughSecretProtector.Instance);
            var live = new AppSettings();
            SettingsPreferences.Apply(live, backup);
            Assert.DoesNotContain("Scrobbling", JsonSerializer.Serialize(live, SettingsSerializer.WriteOptions));
        });

        Test("打格子退役：旧设置文件经存储读写后自然去掉 Scrobbling 段", () =>
        {
            var directory = Directory.CreateTempSubdirectory("momoka-scrobbling-retired");
            try
            {
                var paths = new AppPaths(directory.FullName);
                var legacy = "{\"SchemaVersion\":30,\"DeviceId\":\"retired-device\",\"Scrobbling\":{\"Bangumi\":{\"Enabled\":true,"
                    + "\"ProtectedAccessToken\":\"synthetic-placeholder\"}}}";
                File.WriteAllText(paths.SettingsFile, legacy);
                var store = new SettingsStore(paths, PassthroughSecretProtector.Instance);
                var loaded = store.Load();
                Assert.Equal("retired-device", loaded.DeviceId);
                store.Save(loaded);
                var written = File.ReadAllText(paths.SettingsFile);
                Assert.DoesNotContain("Scrobbling", written);
                Assert.DoesNotContain("synthetic-placeholder", written);
            }
            finally { directory.Delete(recursive: true); }
        });
    }
}
