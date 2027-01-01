using System.Text.Json;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Services;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class SettingsTests
{
    private static void RegisterAnimationPreferences()
    {
        Test("UI 动画硬件加速：新装及升级默认关，旧 GPU 值不决定新开关，坏值只在普通启动时忽略", () =>
        {
            Assert.False(SettingsMigration.NewDefaults().Ui.UiAnimationHardwareAcceleration);
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            var store = new SettingsStore(paths, Protector);
            foreach (var legacy in new[] { "true", "false" })
            {
                var fields = "{\"AnimationLevel\":2,\"GpuAnimationsEnabled\":" + legacy;
                File.WriteAllText(paths.SettingsFile, AnimationDocument(fields + "}"));
                var old = store.LoadStrict();
                Assert.False(old.Ui.UiAnimationHardwareAcceleration);
                store.Save(old);
                Assert.DoesNotContain("UiAnimationHardwareAcceleration", File.ReadAllText(paths.SettingsFile));
                foreach (var invalid in new[] { "null", "1", "\"true\"", "[]", "{}" })
                {
                    var text = AnimationDocument(fields + ",\"uiAnimationHardwareAcceleration\":" + invalid + "}");
                    File.WriteAllText(paths.SettingsFile, text);
                    Assert.Throws<JsonException>(() => store.LoadStrict());
                    Assert.Throws<JsonException>(() => store.ReadBackup(paths.SettingsFile));
                    var startup = store.Load();
                    AssertAnimation(startup, UiAnimationLevel.Full, legacy == "true");
                    Assert.False(startup.Ui.UiAnimationHardwareAcceleration);
                    Assert.Equal(text, File.ReadAllText(paths.SettingsFile));
                }
            }
        });

        Test("界面动画：新装和旧设置仅沿用原开关，保存、备份及恢复不补写未选择的字段", () =>
        {
            foreach (var (json, level) in new (string?, UiAnimationLevel)[]
            {
                (null, UiAnimationLevel.Full),
                ("""{"SchemaVersion":2}""", UiAnimationLevel.Full),
                (AnimationDocument("{}"), UiAnimationLevel.Full),
                (AnimationDocument("""{"animationsenabled":true}"""), UiAnimationLevel.Full),
                (AnimationDocument("""{"AnimationsEnabled":false}"""), UiAnimationLevel.Off)
            })
            {
                using var temp = new FixtureDirectory();
                var store = new SettingsStore(new AppPaths(temp.FullName), Protector);
                var path = store.Paths.SettingsFile;
                if (json is not null) File.WriteAllText(path, json);
                var settings = store.Load();
                AssertAnimation(settings, level, false);
                store.Save(settings);
                AssertSavedAnimation(path, level, null, null);
                AssertAnimation(store.LoadStrict(), level, false);
                var export = Path.Combine(temp.FullName, "export.json");
                store.SaveBackup(export, settings);
                AssertSavedAnimation(export, level, null, null);
                settings.Ui.AnimationLevel = UiAnimationLevel.Reduced;
                settings.Ui.GpuAnimationsEnabled = true;
                SettingsPreferences.Apply(settings, store.ReadBackup(export));
                AssertAnimation(settings, level, false);
                store.Save(settings);
                AssertSavedAnimation(path, level, null, null);
                settings.Ui.GpuAnimationsEnabled = true;
                store.Save(settings);
                AssertSavedAnimation(path, level, null, true);
                AssertAnimation(store.LoadStrict(), level, true);
            }
        });

        Test("界面动画：有效新档位优先于旧开关，字段顺序和大小写不改变结果", () =>
        {
            using var temp = new FixtureDirectory();
            var store = new SettingsStore(new AppPaths(temp.FullName), Protector);
            foreach (var (fields, level) in new[]
            {
                ("""{"AnimationsEnabled":true,"AnimationLevel":0}""", 0),
                ("""{"AnimationLevel":1,"AnimationsEnabled":false}""", 1),
                ("""{"animationsenabled":false,"aNiMaTionLevel":2}""", 2)
            })
            {
                var json = AnimationDocument(fields);
                File.WriteAllText(store.Paths.SettingsFile, json);
                foreach (var settings in new[] { store.Load(), store.LoadStrict(), store.ReadBackup(store.Paths.SettingsFile) })
                {
                    Assert.Equal(level != 0, settings.Ui.AnimationsEnabled, fields);
                    var saved = JsonSerializer.SerializeToElement(settings.Ui);
                    Assert.Equal(level, saved.GetProperty("AnimationLevel").GetInt32());
                    Assert.Equal(level != 0, saved.GetProperty("AnimationsEnabled").GetBoolean());
                    Assert.False(saved.TryGetProperty("GpuAnimationsEnabled", out _));
                }
                Assert.Equal(json, File.ReadAllText(store.Paths.SettingsFile));
            }
        });

        Test("界面动画：严格自检和导入拒绝非法档位、偏好及旧开关，主备均零写入", () =>
        {
            using var temp = new FixtureDirectory();
            var store = new SettingsStore(new AppPaths(temp.FullName), Protector);
            var paths = store.Paths;
            var recovery = AnimationDocument("""{"AnimationLevel":1}""");
            File.WriteAllText(paths.SettingsBackupFile, recovery);
            foreach (var fields in new[]
            {
                """{"AnimationLevel":3}""", """{"AnimationLevel":-1,"AnimationsEnabled":true}""",
                """{"animationlevel":null}""", """{"AnimationLevel":"1"}""", """{"AnimationLevel":true}""",
                """{"AnimationLevel":"Reduced"}""", """{"AnimationLevel":1,"animationLevel":3}""",
                """{"AnimationLevel":[]}""", """{"AnimationLevel":1.25}""", """{"AnimationLevel":999999999999}""",
                """{"GpuAnimationsEnabled":0}""", """{"gpuAnimationsEnabled":null}""",
                """{"GpuAnimationsEnabled":"false","AnimationLevel":0}""", """{"GpuAnimationsEnabled":{}}""",
                """{"AnimationLevel":1,"AnimationsEnabled":null}""", """{"AnimationsEnabled":0}""",
                """{"AnimationLevel":3,"animationLevel":1}""", """{"GpuAnimationsEnabled":3,"GPUanimationsenabled":true}"""
            })
            {
                var json = AnimationDocument(fields);
                File.WriteAllText(paths.SettingsFile, json);
                var error = Assert.Catch<Exception>(() => store.LoadStrict(), fields);
                Assert.True(error is JsonException or InvalidDataException, fields);
                error = Assert.Catch<Exception>(() => store.ReadBackup(paths.SettingsFile), fields);
                Assert.True(error is JsonException or InvalidDataException, fields);
                Assert.Equal(json, File.ReadAllText(paths.SettingsFile));
                Assert.Equal(recovery, File.ReadAllText(paths.SettingsBackupFile));
                Assert.Equal(2, Directory.GetFiles(temp.FullName).Length);
            }
        });

        Test("界面动画：普通启动只修复无效字段，保留有效的旧开关、另一项和窗口位置", () =>
        {
            using var temp = new FixtureDirectory();
            var store = new SettingsStore(new AppPaths(temp.FullName), Protector);
            foreach (var (fields, level, gpu) in new[]
            {
                (""" "AnimationLevel":255,"GpuAnimationsEnabled":true""", UiAnimationLevel.Off, true),
                (""" "AnimationLevel":"1","GpuAnimationsEnabled":true""", UiAnimationLevel.Off, true),
                (""" "aNImationLevel":null,"GpuAnimationsEnabled":true""", UiAnimationLevel.Off, true),
                (""" "AnimationLevel":1,"GpuAnimationsEnabled":null""", UiAnimationLevel.Reduced, false),
                (""" "AnimationLevel":2,"gpUAnimationsEnabled":{}""", UiAnimationLevel.Full, false),
                (""" "AnimationLevel":[],"GpuAnimationsEnabled":0,"AppearanceMode":{}""", UiAnimationLevel.Off, false)
            })
            {
                var json = AnimationDocument("{\"WindowLeft\":117,\"AnimationsEnabled\":false," + fields + "}");
                File.WriteAllText(store.Paths.SettingsFile, json);
                var settings = store.Load();
                Assert.Equal(117, settings.Ui.WindowLeft, fields);
                AssertAnimation(settings, level, gpu);
                Assert.Equal(json, File.ReadAllText(store.Paths.SettingsFile));
                Assert.Equal(1, Directory.GetFiles(temp.FullName).Length);
            }
        });

        Test("界面动画：合法新档位覆盖损坏的旧开关，普通读取不误隔离，严格读取仍拒绝", () =>
        {
            foreach (var fields in new[]
            {
                """{"AnimationsEnabled":null,"AnimationLevel":1,"GpuAnimationsEnabled":true,"WindowLeft":173}""",
                """{"aNimationLeVel":1,"GpuAnimationsEnabled":true,"WindowLeft":173,"animationsenabled":"false"}""",
                """{"AnimationLevel":1,"AnimationsEnabled":0,"GpuAnimationsEnabled":true,"WindowLeft":173}"""
            })
            {
                using var temp = new FixtureDirectory();
                var paths = new AppPaths(temp.FullName);
                var json = AnimationDocument(fields);
                var backup = AnimationDocument("""{"AnimationsEnabled":false,"WindowLeft":271}""");
                File.WriteAllText(paths.SettingsFile, json);
                File.WriteAllText(paths.SettingsBackupFile, backup);
                var store = new SettingsStore(paths, Protector);
                Assert.Throws<JsonException>(() => store.LoadStrict());
                Assert.Throws<JsonException>(() => store.ReadBackup(paths.SettingsFile));
                var settings = store.Load();
                AssertAnimation(settings, UiAnimationLevel.Reduced, true);
                Assert.Equal(173, settings.Ui.WindowLeft);
                Assert.Equal(json, File.ReadAllText(paths.SettingsFile));
                Assert.Equal(backup, File.ReadAllText(paths.SettingsBackupFile));
                Assert.Equal(2, Directory.GetFiles(temp.FullName).Length);
            }
            foreach (var fields in new[] { """{"AnimationsEnabled":null}""", """{"AnimationsEnabled":null,"AnimationLevel":3}""" })
                Assert.Throws<JsonException>(() => SettingsMigration.FromJson(AnimationDocument(fields), Protector));
        });

        Test("界面动画：只改三档和恢复备份时保留旧 GPU 字段的缺省、显式关和显式开", () =>
        {
            foreach (var gpu in new bool?[] { null, false, true })
            {
                using var temp = new FixtureDirectory();
                var store = new SettingsStore(new AppPaths(temp.FullName), Protector);
                var fields = gpu is null ? "{}" : JsonSerializer.Serialize(new { GpuAnimationsEnabled = gpu });
                File.WriteAllText(store.Paths.SettingsFile, AnimationDocument(fields));
                var export = Path.Combine(temp.FullName, "preferences.json");
                foreach (var level in new[] { UiAnimationLevel.Reduced, UiAnimationLevel.Off, UiAnimationLevel.Full })
                {
                    var settings = store.LoadStrict();
                    settings.Ui.AnimationLevel = level;
                    store.Save(settings);
                    AssertSavedAnimation(store.Paths.SettingsFile, level, level, gpu);
                    using var service = new SettingsService(store, settings);
                    service.ExportPreferences(export);
                    AssertSavedAnimation(export, level, level, gpu);
                    var restored = SettingsMigration.NewDefaults();
                    SettingsPreferences.Apply(restored, service.ReadBackup(export));
                    AssertAnimation(restored, level, gpu ?? false);
                    store.Save(restored);
                    AssertSavedAnimation(store.Paths.SettingsFile, level, level, gpu);
                }
            }
        });

        Test("界面动画：三档与兼容字段的六种存档保存、重启、无身份导出、就地恢复和全局重置", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            var store = new SettingsStore(paths, Protector);
            var source = SettingsMigration.NewDefaults();
            source.DeviceId = "source-device";
            source.Servers[0].Name = "source-server";
            source.Servers[0].Accounts.Add(new AccountProfile { Username = "source-user", ProtectedAccessToken = "source-secret" });
            using var service = new SettingsService(store, source);
            var export = Path.Combine(temp.FullName, "export.json");
            foreach (var level in Enum.GetValues<UiAnimationLevel>())
                foreach (var gpu in new[] { false, true })
                {
                    source.Ui.GpuAnimationsEnabled = gpu;
                    source.Ui.AnimationLevel = level;
                    Assert.True(service.TrySave());
                    AssertSavedAnimation(paths.SettingsFile, level, level, gpu);
                    var restarted = new SettingsStore(paths, Protector);
                    AssertAnimation(restarted.Load(), level, gpu);
                    AssertAnimation(restarted.LoadStrict(), level, gpu);
                    service.ExportPreferences(export);
                    AssertSavedAnimation(export, level, level, gpu);
                    Assert.False(File.ReadAllText(export).Contains("source-", StringComparison.Ordinal));
                    var live = SettingsMigration.NewDefaults();
                    var server = live.Servers[0];
                    var device = live.DeviceId;
                    var ui = live.Ui;
                    ui.WindowLeft = 219;
                    ui.AnimationLevel = level == UiAnimationLevel.Off ? UiAnimationLevel.Full : UiAnimationLevel.Off;
                    ui.GpuAnimationsEnabled = !gpu;
                    SettingsPreferences.Apply(live, service.ReadBackup(export));
                    AssertAnimation(live, level, gpu);
                    store.Save(live);
                    AssertSavedAnimation(paths.SettingsFile, level, level, gpu);
                    AssertAnimation(store.LoadStrict(), level, gpu);
                    SettingsReset.Restore(live);
                    AssertAnimation(live, UiAnimationLevel.Full, false);
                    Assert.True(ReferenceEquals(ui, live.Ui));
                    Assert.True(ReferenceEquals(server, live.Servers[0]));
                    Assert.Equal(device, live.DeviceId);
                    Assert.Equal(219, live.Ui.WindowLeft);
                    store.Save(live);
                    AssertSavedAnimation(paths.SettingsFile, UiAnimationLevel.Full, null, null);
                    AssertAnimation(store.LoadStrict(), UiAnimationLevel.Full, false);
                }
        });

        Test("界面动画：保存失败保留主备和内存选择，重试成功后过时的延迟快照不能改回旧档", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            var store = new SettingsStore(paths, Protector);
            var settings = store.Load();
            using var service = new SettingsService(store, settings);
            store.Save(settings);
            settings.Ui.AnimationLevel = UiAnimationLevel.Off;
            store.Save(settings);
            var main = File.ReadAllBytes(paths.SettingsFile);
            var backup = File.ReadAllBytes(paths.SettingsBackupFile);
            store.RegisterDeferredChange();
            var delayed = store.CapturePendingSave(settings) ?? throw new InvalidOperationException();
            settings.Ui.AnimationLevel = UiAnimationLevel.Reduced;
            settings.Ui.GpuAnimationsEnabled = true;
            using (var locked = new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.False(service.TrySave());
            Assert.True(service.HasUnsavedChanges);
            AssertAnimation(settings, UiAnimationLevel.Reduced, true);
            Assert.True(File.ReadAllBytes(paths.SettingsFile).SequenceEqual(main));
            Assert.True(File.ReadAllBytes(paths.SettingsBackupFile).SequenceEqual(backup));
            Assert.True(service.TrySave());
            Assert.False(service.HasUnsavedChanges);
            Assert.True(store.TrySaveSnapshot(delayed));
            AssertAnimation(store.LoadStrict(), UiAnimationLevel.Reduced, true);
            Assert.True(File.ReadAllBytes(paths.SettingsBackupFile).SequenceEqual(main));
        });

        Test("界面动画：延迟保存只写捕获时的选择，重启后未选择的字段仍缺省", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            var store = new SettingsStore(paths, Protector);
            File.WriteAllText(paths.SettingsFile, AnimationDocument("""{"AnimationsEnabled":false}"""));
            var live = store.Load();
            store.RegisterDeferredChange();
            var original = store.CapturePendingSave(live) ?? throw new InvalidOperationException();
            live.Ui.AnimationLevel = UiAnimationLevel.Reduced;
            Assert.True(store.TrySaveSnapshot(original));
            AssertSavedAnimation(paths.SettingsFile, UiAnimationLevel.Off, null, null);
            AssertAnimation(new SettingsStore(paths, Protector).Load(), UiAnimationLevel.Off, false);
            store.RegisterDeferredChange();
            var levelOnly = store.CapturePendingSave(live) ?? throw new InvalidOperationException();
            live.Ui.GpuAnimationsEnabled = true;
            Assert.True(store.TrySaveSnapshot(levelOnly));
            AssertSavedAnimation(paths.SettingsFile, UiAnimationLevel.Reduced, UiAnimationLevel.Reduced, null);
            AssertAnimation(new SettingsStore(paths, Protector).Load(), UiAnimationLevel.Reduced, false);
            store.RegisterDeferredChange();
            var both = store.CapturePendingSave(live) ?? throw new InvalidOperationException();
            Assert.True(store.TrySaveSnapshot(both));
            AssertAnimation(new SettingsStore(paths, Protector).LoadStrict(), UiAnimationLevel.Reduced, true);
            AssertSavedAnimation(paths.SettingsBackupFile, UiAnimationLevel.Reduced, UiAnimationLevel.Reduced, null);
        });

        Test("界面动画：主文件损坏时隔离原件，两次重启均沿用备份档位和 GPU 选择", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            const string corrupt = "{\"Ui\":{\"AnimationLevel\":";
            var backup = AnimationDocument("""{"AnimationLevel":1,"GpuAnimationsEnabled":true}""");
            File.WriteAllText(paths.SettingsFile, corrupt);
            File.WriteAllText(paths.SettingsBackupFile, backup);
            for (var i = 0; i < 2; i++)
                AssertAnimation(new SettingsStore(paths, Protector).Load(), UiAnimationLevel.Reduced, true);
            Assert.False(File.Exists(paths.SettingsFile));
            Assert.Equal(corrupt, File.ReadAllText(Directory.GetFiles(paths.Root, "*.corrupt-*").Single()));
            Assert.Equal(backup, File.ReadAllText(paths.SettingsBackupFile));
        });

        Test("界面动画：原样覆盖和旧布尔开关同值回写不固化默认值、不覆盖精简档或 GPU 选择", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            SettingsPreferences.Apply(settings, settings);
            var ui = settings.Ui;
            ui.AnimationsEnabled = true;
            var saved = JsonSerializer.SerializeToElement(ui);
            Assert.False(saved.TryGetProperty("AnimationLevel", out _));
            Assert.False(saved.TryGetProperty("GpuAnimationsEnabled", out _));
            ui.AnimationLevel = UiAnimationLevel.Reduced;
            ui.GpuAnimationsEnabled = true;
            ui.AnimationsEnabled = true;
            Assert.Catch<ArgumentOutOfRangeException>(() => ui.AnimationLevel = (UiAnimationLevel)42);
            AssertAnimation(settings, UiAnimationLevel.Reduced, true);
            ui.AnimationsEnabled = false;
            AssertAnimation(settings, UiAnimationLevel.Off, true);
            ui.AnimationsEnabled = true;
            AssertAnimation(settings, UiAnimationLevel.Full, true);
        });
    }

    private static void AssertAnimation(AppSettings settings, UiAnimationLevel level, bool gpu)
    {
        Assert.Equal(level, settings.Ui.AnimationLevel);
        Assert.Equal(level != UiAnimationLevel.Off, settings.Ui.AnimationsEnabled);
        Assert.Equal(gpu, settings.Ui.GpuAnimationsEnabled);
    }

    private static void AssertSavedAnimation(string path, UiAnimationLevel effective, UiAnimationLevel? chosen, bool? gpu)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var ui = document.RootElement.GetProperty("Ui");
        Assert.Equal(effective != UiAnimationLevel.Off, ui.GetProperty("AnimationsEnabled").GetBoolean());
        Assert.Equal(chosen.HasValue, ui.TryGetProperty("AnimationLevel", out var savedLevel));
        Assert.Equal(gpu.HasValue, ui.TryGetProperty("GpuAnimationsEnabled", out var savedGpu));
        if (chosen.HasValue) Assert.Equal((int)chosen.Value, savedLevel.GetInt32());
        if (gpu.HasValue) Assert.Equal(gpu.Value, savedGpu.GetBoolean());
    }

    private static string AnimationDocument(string fields) =>
        "{\"SchemaVersion\":" + AppSettings.CurrentSchemaVersion + ",\"uI\":" + fields + "}";
}
