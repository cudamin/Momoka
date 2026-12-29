using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class SettingsTests
{
    private static void RegisterSchemaRecovery()
    {
        Test("导入：拒绝只有版本、身份、窗口记录或无关字段的文件，仍接受部分旧偏好", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            var store = new SettingsStore(paths, Protector);
            var file = Path.Combine(paths.Root, "preferences.json");
            foreach (var json in new[]
            {
                """{"SchemaVersion":28}""", """{"SchemaVersion":30,"unrelated":true}""",
                """{"SchemaVersion":30,"Ui":{},"Audio":{"Volume":67}}""",
                """{"SchemaVersion":30,"Playback":{"unrelated":1},"Ui":{"WindowWidth":900}}""",
                """{"SchemaVersion":30,"DeviceId":"sample","Servers":[],"MoviePilot":{"Enabled":true}}""",
                """{"SchemaVersion":30,"Video":{"TemporaryWindowsHdr":true,"NetworkCacheMegabytes":512}}""",
                """{"SchemaVersion":30,"Danmaku":{"Enabled":true},"SubtitleTranslation":{"Enabled":true}}""",
                """{"SchemaVersion":30,"Ui":{"Theme":"dark","theme":null}}""",
                """{"SchemaVersion":30,"Ui":{"Appearance":{"Shared":{"Other":1}}}}""",
                """{"SchemaVersion":30,"Playback":{"SeekForwardSeconds":43},"playback":null}"""
            })
            {
                File.WriteAllText(file, json);
                Assert.Throws<InvalidDataException>(() => store.ReadBackup(file), json);
                Assert.Equal(json, File.ReadAllText(file));
                Assert.False(File.Exists(paths.SettingsFile));
            }
            File.WriteAllText(file, """{"schemaVersion":28,"video":{"networkCacheMegabytes":512}}""");
            Assert.Equal(512, store.ReadBackup(file).Buffer.LanMegabytes);
            File.WriteAllText(file, """{"SchemaVersion":30,"playback":{"seekForwardSeconds":43}}""");
            Assert.Equal(43, store.ReadBackup(file).Playback.SeekForwardSeconds);
            File.WriteAllText(file, """{"SchemaVersion":2,"Playback":{"PreferForcedSubtitles":true}}""");
            Assert.Equal(SubtitleMode.ForcedOnly, store.ReadBackup(file).Playback.SubtitleMode);
            File.WriteAllText(file, """{"SchemaVersion":30,"MoviePilot":{"CalendarEnabled":true}}""");
            Assert.True(store.ReadBackup(file).MoviePilot.CalendarEnabled);
        });

        Test("迁移：现代文档缺版本或版本损坏时保留原件并恢复备份", () =>
        {
            foreach (var field in new[] { "", "\"SchemaVersion\":\"30\",", "\"SchemaVersion\":0,", "\"SchemaVersion\":null," })
            {
                using var temp = new FixtureDirectory();
                var paths = new AppPaths(temp.FullName);
                var store = new SettingsStore(paths, Protector);
                var source = "{" + field + """ "DeviceId":"original","Playback":{"SeekForwardSeconds":43}}""";
                File.WriteAllText(paths.SettingsFile, source);
                File.WriteAllText(paths.SettingsBackupFile, """{"SchemaVersion":28,"DeviceId":"backup","Playback":{"SeekForwardSeconds":17}}""");
                var recovered = store.Load();
                Assert.Equal("backup", recovered.DeviceId);
                Assert.Equal(17, recovered.Playback.SeekForwardSeconds);
                store.Save(recovered);
                Assert.Equal(source, File.ReadAllText(Directory.GetFiles(paths.Root, "*.corrupt-*").Single()));
                Assert.Equal("backup", store.LoadStrict().DeviceId);
            }
        });

        Test("迁移：任意位置的未来版本都阻止主备写入，严格读取拒绝冲突", () =>
        {
            foreach (var source in new[]
            {
                """{"SchemaVersion":28,"schemaVersion":999,"Ui":{"CarouselSeconds":8}}""",
                """{"schemaVersion":999,"SchemaVersion":28,"Ui":{"CarouselSeconds":8}}""",
                """{"SchemaVersion":999,"SchemaVersion":28,"Ui":{"CarouselSeconds":8}}"""
            })
            {
                using var temp = new FixtureDirectory();
                var paths = new AppPaths(temp.FullName);
                var store = new SettingsStore(paths, Protector);
                File.WriteAllText(paths.SettingsFile, source);
                Assert.Throws<InvalidDataException>(() => store.LoadStrict());
                Assert.Throws<InvalidDataException>(() => store.ReadBackup(paths.SettingsFile));
                var loaded = store.Load();
                Assert.Throws<InvalidDataException>(() => store.Save(loaded));
                Assert.Equal(source, File.ReadAllText(paths.SettingsFile));
                File.Move(paths.SettingsFile, paths.SettingsBackupFile);
                Assert.Throws<InvalidDataException>(() => store.Save(loaded));
                Assert.Equal(source, File.ReadAllText(paths.SettingsBackupFile));
            }
        });

        Test("迁移：旧字段按最后一个大小写匹配的值转换，保存重读一致", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            var store = new SettingsStore(paths, Protector);
            File.WriteAllText(paths.SettingsFile, """
                {"schemaVersion":28,"Video":{"NetworkCacheMegabytes":128},
                 "video":{"NetworkCacheMegabytes":256,"networkCacheMegabytes":512,"deinterlace":true},
                 "playback":{"activationClickTogglesPlayback":true}}
                """);
            foreach (var settings in new[] { store.Load(), store.LoadStrict(), store.ReadBackup(paths.SettingsFile) })
            {
                Assert.Equal(512, settings.Buffer.LanMegabytes);
                Assert.Equal(512, settings.Buffer.WanMegabytes);
                Assert.False(settings.Playback.BlockInactiveClickPlayback);
                Assert.Equal("yes", settings.Video.DeinterlaceMode);
            }
            store.Save(store.Load());
            Assert.Equal(512, store.LoadStrict().Buffer.LanMegabytes);
            var legacy = SettingsMigration.FromJson("""{"serverUrl":"http://localhost:8096","username":"fixture"}""", Protector);
            Assert.Equal("fixture", legacy.ResolveLastAccount()?.Username);
        });
    }
}
