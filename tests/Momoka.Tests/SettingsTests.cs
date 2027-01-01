using System.Collections;
using System.Reflection;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// Settings loading, v1 migration and the credential vault. Uses
/// <see cref="PassthroughSecretProtector"/> so nothing here depends on DPAPI — the real
/// protector lives in the Windows shell project.
/// </summary>
internal static partial class SettingsTests
{
    private static readonly ISecretProtector Protector = PassthroughSecretProtector.Instance;

    public static void Register()
    {
        Test("播放页信息开关：旧配置默认显示，两个开关可独立保存恢复", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            var store = new SettingsStore(paths, Protector);
            File.WriteAllText(paths.SettingsFile, """{"SchemaVersion":2,"Playback":{"AutoPlayNextEpisode":true}}""");
            var settings = store.LoadStrict();
            Assert.True(settings.Playback.ShowNetworkSpeed);
            Assert.True(settings.Playback.ShowFileInfo);
            foreach (var (networkSpeed, fileInfo) in new[] { (false, true), (true, false), (false, false), (true, true) })
            {
                settings.Playback.ShowNetworkSpeed = networkSpeed;
                settings.Playback.ShowFileInfo = fileInfo;
                store.Save(settings);
                var restarted = new SettingsStore(paths, Protector).LoadStrict();
                Assert.Equal(networkSpeed, restarted.Playback.ShowNetworkSpeed);
                Assert.Equal(fileInfo, restarted.Playback.ShowFileInfo);
                var restored = new AppSettings();
                SettingsPreferences.Apply(restored, SettingsPreferences.ToBackupDocument(restarted));
                Assert.Equal(networkSpeed, restored.Playback.ShowNetworkSpeed);
                Assert.Equal(fileInfo, restored.Playback.ShowFileInfo);
                SettingsPreferences.Apply(restored, new AppSettings());
                Assert.True(restored.Playback.ShowNetworkSpeed);
                Assert.True(restored.Playback.ShowFileInfo);
            }
        });

        Test("播放页信息开关：非布尔配置不写回，严格读取拒绝", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            var store = new SettingsStore(paths, Protector);
            foreach (var property in new[] { "ShowNetworkSpeed", "ShowFileInfo" })
            {
                var invalid = "{\"SchemaVersion\":2,\"Playback\":{\"" + property + "\":[]}}";
                File.WriteAllText(paths.SettingsFile, invalid);
                Assert.Throws<JsonException>(() => store.LoadStrict());
                Assert.Equal(invalid, File.ReadAllText(paths.SettingsFile));
            }
        });

        Test("弹幕匹配失败提示：缺字段默认开启，关闭后可重读、备份还原和恢复默认", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            var store = new SettingsStore(paths, Protector);
            File.WriteAllText(paths.SettingsFile, """{"SchemaVersion":2,"Danmaku":{"AutoMatch":true}}""");
            var settings = store.LoadStrict();
            Assert.True(settings.Danmaku.ShowMatchFailureNotice);
            settings.Danmaku.ShowMatchFailureNotice = false;
            store.Save(settings);
            var restarted = new SettingsStore(paths, Protector).LoadStrict();
            Assert.False(restarted.Danmaku.ShowMatchFailureNotice);
            Assert.True(restarted.Danmaku.AutoMatch);
            var restored = new AppSettings();
            SettingsPreferences.Apply(restored, SettingsPreferences.ToBackupDocument(restarted));
            Assert.False(restored.Danmaku.ShowMatchFailureNotice);
            SettingsPreferences.Apply(restored, new AppSettings());
            Assert.True(restored.Danmaku.ShowMatchFailureNotice);

            const string invalid = """{"SchemaVersion":2,"Danmaku":{"ShowMatchFailureNotice":[]}}""";
            File.WriteAllText(paths.SettingsFile, invalid);
            Assert.Throws<JsonException>(() => store.LoadStrict());
            Assert.Equal(invalid, File.ReadAllText(paths.SettingsFile));
        });

        Test("Windows HDR：旧版三种偏好原样载入，本机授权仅随本机设置保存、重启和撤销", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var directory = temp.FullName;
                var paths = new AppPaths(directory);
                var store = new SettingsStore(paths, Protector);
                Assert.Equal("tonemap", store.Load().Video.HdrMode);
                foreach (var mode in new[] { "", "tonemap", "passthrough" })
                {
                    File.WriteAllText(paths.SettingsFile, JsonSerializer.Serialize(new
                    {
                        SchemaVersion = AppSettings.CurrentSchemaVersion - 1,
                        Video = new { HdrMode = mode }
                    }));
                    var previous = new SettingsStore(paths, Protector).LoadStrict();
                    Assert.Equal(mode, previous.Video.HdrMode);
                    Assert.False(previous.Video.TemporaryWindowsHdr);
                    previous.Video.TemporaryWindowsHdr = true;
                    store.Save(previous);
                    var restarted = new SettingsStore(paths, Protector).LoadStrict();
                    Assert.True(restarted.Video.TemporaryWindowsHdr);
                    Assert.Equal(mode, restarted.Video.HdrMode);
                    restarted.Video.TemporaryWindowsHdr = false;
                    store.Save(restarted);
                    Assert.False(new SettingsStore(paths, Protector).LoadStrict().Video.TemporaryWindowsHdr);
                }
            }
        });
        Test("AniBT 开关：旧配置默认显示、关闭持久化且不触发 MoviePilot 重连", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var directory = temp.FullName;
                var paths = new AppPaths(directory);
                var store = new SettingsStore(paths, Protector);
                var settings = store.Load();
                Assert.True(settings.MoviePilot.AniBtEnabled);
                var toggles = 0;
                var reconnects = 0;
                settings.MoviePilot.AniBtChanged += (_, _) => toggles++;
                settings.MoviePilot.ConnectionChanged += (_, _) => reconnects++;
                settings.MoviePilot.AniBtEnabled = false;
                settings.MoviePilot.AniBtEnabled = false;
                Assert.Equal(1, toggles);
                Assert.Equal(0, reconnects);
                store.Save(settings);
                var restored = new SettingsStore(paths, Protector).Load();
                Assert.False(restored.MoviePilot.AniBtEnabled);
                restored.MoviePilot.AniBtEnabled = true;
                store.Save(restored);
                Assert.True(new SettingsStore(paths, Protector).Load().MoviePilot.AniBtEnabled);
            }
        });
        Test("MP 日历设置：旧配置默认显示，关闭保存并独立于连接状态", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var directory = temp.FullName;
                var paths = new AppPaths(directory);
                var store = new SettingsStore(paths, Protector);
                File.WriteAllText(paths.SettingsFile, JsonSerializer.Serialize(new
                {
                    SchemaVersion = AppSettings.CurrentSchemaVersion,
                    MoviePilot = new { Enabled = true }
                }));
                var settings = store.Load();
                Assert.True(settings.MoviePilot.Enabled);
                Assert.True(settings.MoviePilot.CalendarEnabled);
                Assert.False(settings.MoviePilot.CalendarRefreshOnStartup, "启动后台刷新日历默认关闭");
                var calendarChanges = 0;
                var connectionChanges = 0;
                var aniBtChanges = 0;
                settings.MoviePilot.CalendarChanged += (_, _) => calendarChanges++;
                settings.MoviePilot.ConnectionChanged += (_, _) => connectionChanges++;
                settings.MoviePilot.AniBtChanged += (_, _) => aniBtChanges++;

                settings.MoviePilot.CalendarEnabled = false;
                settings.MoviePilot.CalendarEnabled = false;
                Assert.Equal(1, calendarChanges);
                Assert.Equal(0, connectionChanges);
                Assert.Equal(0, aniBtChanges);

                settings.MoviePilot.Enabled = false;
                store.Save(settings);
                var restored = store.Load();
                Assert.False(restored.MoviePilot.Enabled);
                restored.MoviePilot.Enabled = true;
                Assert.False(restored.MoviePilot.CalendarEnabled);
                restored.MoviePilot.CalendarEnabled = true;
                restored.MoviePilot.CalendarRefreshOnStartup = true;
                store.Save(restored);
                Assert.True(store.Load().MoviePilot.CalendarEnabled);
                Assert.True(store.Load().MoviePilot.CalendarRefreshOnStartup);
            }
        });
        Test("MP 搜索站点：旧设置先确认，直接搜索开关可保存、备份和重置，站点与凭据只留本机", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            var store = new SettingsStore(paths, Protector);
            File.WriteAllText(paths.SettingsFile, JsonSerializer.Serialize(new
            {
                SchemaVersion = AppSettings.CurrentSchemaVersion,
                MoviePilot = new { Enabled = true }
            }));
            var settings = store.LoadStrict();
            Assert.False(settings.MoviePilot.DirectSearchWithDefaultSites);
            var reconnects = 0;
            settings.MoviePilot.ConnectionChanged += (_, _) => reconnects++;
            settings.MoviePilot.DirectSearchWithDefaultSites = true;
            Assert.Equal(0, reconnects);
            store.Save(settings);
            var restored = store.LoadStrict();
            Assert.True(restored.MoviePilot.DirectSearchWithDefaultSites);

            restored.MoviePilot.ProtectedPassword = "fake-mp-default-sites-secret";
            restored.MoviePilot.SearchSitePreferences["fixture-sites"] = new() { UseDefault = false, SiteIds = [7] };
            var path = Path.Combine(temp.FullName, "preferences.json");
            store.SaveBackup(path, restored);
            var text = File.ReadAllText(path);
            Assert.DoesNotContain("fake-mp-default-sites-secret", text);
            Assert.DoesNotContain("fixture-sites", text);
            var backup = store.ReadBackup(path);
            Assert.True(backup.MoviePilot.DirectSearchWithDefaultSites);
            Assert.Equal(0, backup.MoviePilot.SearchSitePreferences.Count);
            SettingsReset.Restore(restored);
            Assert.False(restored.MoviePilot.DirectSearchWithDefaultSites);
            SettingsPreferences.Apply(restored, backup);
            Assert.True(restored.MoviePilot.DirectSearchWithDefaultSites);
            Assert.Equal(7, restored.MoviePilot.SearchSitePreferences["fixture-sites"].SiteIds.Single());
            Assert.Equal("fake-mp-default-sites-secret", restored.MoviePilot.ProtectedPassword);
        });
        Test("MP 日历设置：备份恢复和默认只复制界面偏好，保留原连接", () =>
        {
            var source = new AppSettings();
            source.MoviePilot.CalendarEnabled = false;
            source.MoviePilot.CalendarRefreshOnStartup = true;
            source.MoviePilot.Enabled = true;
            source.MoviePilot.Url = "http://mp-source.invalid:3001";
            source.MoviePilot.Username = "source-account";
            var backup = SettingsPreferences.ToBackupDocument(source);
            Assert.False(backup.MoviePilot.CalendarEnabled);
            Assert.True(backup.MoviePilot.CalendarRefreshOnStartup);
            Assert.False(backup.MoviePilot.Enabled);
            Assert.Equal("", backup.MoviePilot.Url);
            Assert.Equal("", backup.MoviePilot.Username);

            var live = new AppSettings();
            live.MoviePilot.Enabled = true;
            live.MoviePilot.Url = "http://mp-target.invalid:3001";
            live.MoviePilot.Username = "target-account";
            var moviePilot = live.MoviePilot;
            var calendarChanges = 0;
            var connectionChanges = 0;
            moviePilot.CalendarChanged += (_, _) => calendarChanges++;
            moviePilot.ConnectionChanged += (_, _) => connectionChanges++;
            SettingsPreferences.Apply(live, backup);
            Assert.True(ReferenceEquals(moviePilot, live.MoviePilot));
            Assert.False(moviePilot.CalendarEnabled);
            Assert.True(moviePilot.CalendarRefreshOnStartup);
            Assert.Equal(1, calendarChanges);
            Assert.Equal(0, connectionChanges);
            Assert.True(moviePilot.Enabled);
            Assert.Equal("http://mp-target.invalid:3001", moviePilot.Url);
            Assert.Equal("target-account", moviePilot.Username);

            SettingsReset.Restore(live);
            Assert.True(moviePilot.CalendarEnabled);
            Assert.False(moviePilot.CalendarRefreshOnStartup);
            Assert.Equal(2, calendarChanges);
            Assert.Equal(0, connectionChanges);
            Assert.True(moviePilot.Enabled);
            Assert.Equal("http://mp-target.invalid:3001", moviePilot.Url);
        });
        RegisterMigration();
        RegisterReviewMigration();
        RegisterNormalize();
        RegisterAnimationPreferences();
        RegisterHomeLibraryCoverSettings();
        RegisterHomeDragPagingSettings();
        RegisterTrailerSettings();
        RegisterReset();
        RegisterBackup();
        RegisterVault();
        RegisterStore();
        SettingsSaveSnapshotTests.Register();
        RegisterSchemaRecovery();
        RegisterAccountNulls();
        RegisterMoviePilotNulls();
        RegisterDirectoryRecovery();
        RegisterDirectoryMigration();
        RegisterLegacyCredentialMigration();
        RegisterPaths();
    }

    /// <summary>
    /// 主页「拖动封面翻页」是用户点名新增的交互，所以缺键的旧设置文件读出来要是开的；关掉之后照常往返保存。
    /// 恢复默认由 <see cref="RegisterReset"/> 的整组反射比对盯着，这一项自动跟着回开。
    /// </summary>
    private static void RegisterHomeDragPagingSettings()
    {
        Test("主页拖动封面翻页：旧配置默认开启，关闭后往返保存", () =>
        {
            var json = JsonSerializer.Serialize(new
            {
                SchemaVersion = AppSettings.CurrentSchemaVersion,
                Ui = new { ShowHomeBanner = true }
            });
            var settings = SettingsMigration.FromJson(json, Protector);
            Assert.True(settings.Ui.HomeDragPaging, "缺这个键的旧设置文件读出来要是开的");
            Assert.True(new UiSettings().HomeDragPaging);

            using (var temp = new FixtureDirectory())
            {
                var directory = temp.FullName;
                var store = new SettingsStore(new AppPaths(directory), Protector);
                settings.Ui.HomeDragPaging = false;
                store.Save(settings);
                Assert.False(store.Load().Ui.HomeDragPaging);

                settings.Ui.HomeDragPaging = true;
                store.Save(settings);
                Assert.True(store.Load().Ui.HomeDragPaging);
            }
        });
    }

    /// <summary>
    /// <see cref="AppPaths.UnvirtualizeLocalAppData"/>, the one judgment in the MSIX data migration with
    /// a single right answer per input. Everything else about that migration needs a real installed
    /// package to exercise; this part does not, so it is the part that gets pinned here.
    /// </summary>
    private static void RegisterPaths()
    {
        Test("数据目录：打包之后认得出被重定向的 LocalAppData", () =>
        {
            var real = AppPaths.UnvirtualizeLocalAppData(
                @"C:\Users\someone\AppData\Local\Packages\Momoka_8wekyb3d8bbwe\LocalCache\Local");
            Assert.Equal(@"C:\Users\someone\AppData\Local", real);
        });

        Test("数据目录：没被重定向的路径答「不是」，而不是硬切四段", () =>
        {
            foreach (var path in new[]
            {
                @"C:\Users\someone\AppData\Local",
                @"C:\Users\someone\AppData\Local\Packages\Momoka_8wekyb3d8bbwe",
                @"C:\Users\someone\AppData\Local\Packages\Momoka_8wekyb3d8bbwe\LocalState",
                @"C:\a\b\LocalCache\Local",
            })
                Assert.True(AppPaths.UnvirtualizeLocalAppData(path) is null,
                    $"「{path}」不是包内那条路径，不该被当成重定向过的");

            Assert.True(AppPaths.UnvirtualizeLocalAppData("") is null, "空串答「不是」");
        });

        Test("数据目录：迁移候选里第一个是不打包那一份", () =>
        {
            var roots = AppPaths.PriorRoots.ToArray();
            Assert.True(roots.Length >= 3, "至少要有三个旧名字可以试");
            // Not packaged while the tests run, so the redirected candidate is absent by design and the
            // list is exactly the three old product names, newest first.
            Assert.True(roots[^3].EndsWith("EmbyNian", StringComparison.Ordinal), "倒数第三个是 v4 那个名字");
            Assert.True(roots[^2].EndsWith("EmbyGearless", StringComparison.Ordinal), "倒数第二个是 v3 那个名字");
            Assert.True(roots[^1].EndsWith("EmbyMpvClient", StringComparison.Ordinal), "最后一个是 v2 那个名字");
        });

        Test("数据目录：自检找的是真有设置的那一份，不是假定的生产目录", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var current = Path.Combine(root, "now");
                var prior = Path.Combine(root, "before");
                var oldest = Path.Combine(root, "oldest");
                var blank = Path.Combine(root, "blank");
                foreach (var directory in new[] { current, prior, oldest, blank }) Directory.CreateDirectory(directory);

                // 改名后还没正常启动过一次的机器：设置只在旧名字底下。这一档以前会静默走新默认值，
                // 于是自检永远登不进去，一百多项要登录才跑的检查整批不发生，报告却照样说自己跑完了。
                File.WriteAllText(Path.Combine(prior, "settings.json"), "{}");
                Assert.Equal(prior, AppPaths.ResolveProfile([current, prior, oldest]).Root);

                // 生产目录自己有了就优先它，不看旧的。
                File.WriteAllText(Path.Combine(current, "settings.json"), "{}");
                Assert.Equal(current, AppPaths.ResolveProfile([current, prior, oldest]).Root);

                // 一份都没有时答第一个候选，好让调用方拿到一个落点而不是 null。
                Assert.Equal(blank, AppPaths.ResolveProfile([blank, oldest]).Root);
            }
        });

        Test("数据目录：本目录已有 settings.json 就一个候选都不抄", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var current = Path.Combine(root, "now");
                var prior = Path.Combine(root, "before");
                Directory.CreateDirectory(current);
                Directory.CreateDirectory(prior);
                File.WriteAllText(Path.Combine(current, "settings.json"), "{}");
                File.WriteAllText(Path.Combine(prior, "settings.json"), "{\"old\":true}");

                var migrated = new AppPaths(current).MigrateFromAny([prior]);

                Assert.True(migrated is null, "已经有自己的设置时不该迁移");
                Assert.Equal("{}", File.ReadAllText(Path.Combine(current, "settings.json")));
            }
        });

        Test("数据目录：按顺序抄第一个有设置的候选", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var current = Path.Combine(root, "now");
                var empty = Path.Combine(root, "empty");
                var wanted = Path.Combine(root, "wanted");
                var later = Path.Combine(root, "later");
                foreach (var directory in new[] { empty, wanted, later }) Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(wanted, "settings.json"), "\"要的是这一份\"");
                File.WriteAllText(Path.Combine(later, "settings.json"), "\"不该是这一份\"");

                var paths = new AppPaths(current);
                var migrated = paths.MigrateFromAny([empty, wanted, later]);

                Assert.Equal(wanted, migrated);
                Assert.Equal("\"要的是这一份\"", File.ReadAllText(paths.SettingsFile));
            }
        });
    }

    private static void RegisterMigration()
    {
        Test("设置：旧侧边栏与沉浸显示模式键均被忽略且不再保存", () =>
        {
            Assert.Null(typeof(UiSettings).GetProperty("EnableImmersive"));
            var settings = SettingsMigration.FromJson("{\"Ui\":{}}", Protector);
            Assert.False(JsonSerializer.Serialize(settings, SettingsSerializer.WriteOptions).Contains("EnableImmersive", StringComparison.Ordinal));
            foreach (var mode in new[] { true, false })
                foreach (var sidebar in new[] { true, false })
                {
                    var json = JsonSerializer.Serialize(new { SchemaVersion = AppSettings.CurrentSchemaVersion, Ui = new { EnableImmersive = mode, SidebarMode = sidebar, Theme = "midnight" } });
                    settings = SettingsMigration.FromJson(json, Protector);
                    Assert.Equal("midnight", settings.Ui.Theme);
                    var saved = JsonSerializer.Serialize(settings, SettingsSerializer.WriteOptions);
                    Assert.DoesNotContain("SidebarMode", saved);
                    Assert.DoesNotContain("EnableImmersive", saved);
                    Assert.Equal("midnight", SettingsMigration.FromJson(saved, Protector).Ui.Theme);
                }
        });

        Test("设置：旧文档里的每页条目数被忽略且不再保存", () =>
        {
            // 这一格已从设置里删掉，旧文件里还留着它；读的时候不能因此读挂，存回去也不能再写出来。
            var json = JsonSerializer.Serialize(new
            {
                SchemaVersion = AppSettings.CurrentSchemaVersion,
                Ui = new { PageSize = 100, Theme = "midnight", AnimationsEnabled = false }
            });
            var settings = SettingsMigration.FromJson(json, Protector);
            Assert.Equal("midnight", settings.Ui.Theme);
            Assert.False(settings.Ui.AnimationsEnabled);
            var saved = JsonSerializer.Serialize(settings, SettingsSerializer.WriteOptions);
            Assert.DoesNotContain("PageSize", saved);
        });

        Test("设置：UI 动画旧配置默认开启，关闭后保存读回仍关闭", () =>
        {
            var settings = SettingsMigration.FromJson("{\"Ui\":{}}", Protector);
            Assert.True(settings.Ui.AnimationsEnabled);
            settings.Ui.AnimationsEnabled = false;
            var saved = JsonSerializer.Serialize(settings, SettingsSerializer.WriteOptions);
            Assert.False(SettingsMigration.FromJson(saved, Protector).Ui.AnimationsEnabled);
        });

        Test("设置：旧文件选跟随系统主题时补成跟随系统模式，其余保持深色", () =>
        {
            // 新键缺省 dark 对应「一直深色」的旧用户；旧文件里「跟随系统」色板说过的话必须继续成立。
            // v1 扁平结构里还没有主题这一格，所以这里用当前结构、只缺 AppearanceMode 的文件来验升级路。
            var follows = SettingsMigration.FromJson(
                JsonSerializer.Serialize(new { SchemaVersion = AppSettings.CurrentSchemaVersion, Ui = new { Theme = "system" } }),
                Protector);
            Assert.Equal(Momoka.Theming.UiThemes.ModeSystem, follows.Ui.AppearanceMode);

            var dark = SettingsMigration.FromJson(
                JsonSerializer.Serialize(new { SchemaVersion = AppSettings.CurrentSchemaVersion, Ui = new { Theme = "midnight" } }),
                Protector);
            Assert.Equal(Momoka.Theming.UiThemes.ModeDark, dark.Ui.AppearanceMode);

            // 显式写下的选择不再被迁移改写。
            var explicitDark = SettingsMigration.FromJson(
                JsonSerializer.Serialize(new
                {
                    SchemaVersion = AppSettings.CurrentSchemaVersion,
                    Ui = new { Theme = "system", AppearanceMode = "dark" }
                }),
                Protector);
            Assert.Equal(Momoka.Theming.UiThemes.ModeDark, explicitDark.Ui.AppearanceMode);
            var oldCase = SettingsMigration.FromJson("""{"SchemaVersion":30,"ui":{"theme":"system"}}""", Protector);
            Assert.Equal(Theming.UiThemes.ModeSystem, oldCase.Ui.AppearanceMode);
            var explicitCase = SettingsMigration.FromJson("""{"SchemaVersion":30,"Ui":{"theme":"system","appearanceMode":"light"}}""", Protector);
            Assert.Equal(Theming.UiThemes.ModeLight, explicitCase.Ui.AppearanceMode);
        });

        Test("设置：服务器页排序偏好默认手动，保存读回一致", () =>
        {
            var settings = SettingsMigration.FromJson("{\"Ui\":{}}", Protector);
            Assert.Equal(ServerListOrder.ManualValue, settings.Ui.ServerSortBy);
            Assert.False(settings.Ui.ServerSortDescending);

            settings.Ui.ServerSortBy = ServerListOrder.NameValue;
            settings.Ui.ServerSortDescending = true;
            var saved = JsonSerializer.Serialize(settings, SettingsSerializer.WriteOptions);
            var restored = SettingsMigration.FromJson(saved, Protector);
            Assert.Equal(ServerListOrder.NameValue, restored.Ui.ServerSortBy);
            Assert.True(restored.Ui.ServerSortDescending);
        });

        Test("迁移：空文件与损坏内容都回到默认设置", () =>
        {
            foreach (var json in new[] { "", "   ", "[]", "\"文本\"" })
            {
                var settings = SettingsMigration.FromJson(json, Protector);
                Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
                Assert.Equal(1, settings.Servers.Count, "默认给一台服务器好让登录页有东西可选");
                Assert.True(settings.DeviceId.Length > 0, "设备 ID 必须补上");
            }
        });

        Test("迁移：文件里某一节写成 null 也照样开得起来", () =>
        {
            // 每一节都有属性初始化器，可 `"Playback": null` 会把它盖掉 —— 反序列化听 JSON 的，不听初始化器。
            // 从前这样一份文件会在 Normalize 的 settings.Playback.MarkWatchedPercent 上抛
            // NullReferenceException，而那不在 SettingsStore 认的「文件坏了」名单里：备份、隔离、退回默认三条
            // 路一条都没走，窗口根本没出来。
            const string json = """
            {
              "SchemaVersion": 10,
              "DeviceId": "d-1",
              "Mpv": null, "Playback": null, "Video": null, "Audio": null, "Shaders": null, "Ui": null
            }
            """;

            var settings = SettingsMigration.FromJson(json, Protector);

            Assert.Equal(90, settings.Playback.MarkWatchedPercent, "缺的那一节回到装机值");
            Assert.Equal("gpu-next", settings.Video.Renderer);
            Assert.Equal(100, settings.Audio.Volume);
            Assert.False(settings.Shaders.Enabled, "缺的那一节回到装机值，而着色器的装机值是关");
            Assert.Equal("d-1", settings.DeviceId, "文件里还好的东西要留着，不能整份丢掉");
        });

        Test("迁移：旧版空着色器节和当前空 MoviePilot 节不丢其他设置", () =>
        {
            foreach (var version in new[] { 2, 6, AppSettings.CurrentSchemaVersion })
            {
                var settings = SettingsMigration.FromJson($$$"""
                    {"SchemaVersion":{{{version}}},"DeviceId":"fixture-device","Shaders":null,"MoviePilot":null,"Ui":{"Theme":"midnight"}}
                    """, Protector);
                Assert.NotNull(settings.Shaders);
                Assert.NotNull(settings.MoviePilot);
                Assert.Equal("midnight", settings.Ui.Theme);
                Assert.Equal("fixture-device", settings.DeviceId);
            }
        });

        Test("迁移：列表、字典和它们里头的 null 都要挡住", () =>
        {
            const string json = """
            {
              "SchemaVersion": 10,
              "LastServerId": "s-1",
              "Servers": [ null, { "Id": "s-1", "Name": "果服", "Url": "http://h:8096", "Accounts": [ null ] } ],
              "Playback": { "AudioLanguages": null, "SubtitleLanguages": null },
              "Audio": { "PassthroughCodecs": null },
              "Shaders": { "AnimeKeywords": null },
              "Ui": { "HomeRows": [ null ], "Sort": { "lib-1": null }, "Filters": { "lib-1": null } }
            }
            """;

            var settings = SettingsMigration.FromJson(json, Protector);

            Assert.Equal(1, settings.Servers.Count, "空洞那一项丢掉，真的那台留着");
            Assert.Equal("果服", settings.Servers[0].Name);
            Assert.Equal("s-1", settings.LastServerId);
            Assert.Equal(0, settings.Servers[0].Accounts.Count, "账号列表里的空洞同样丢掉");

            // 列表写成 null 读出来是空列表，而不是那一项的装机默认值：`null` 和 `[]` 在文件里分不出来，而
            // 「一个都不选」本来就是这几行合法的答案（字幕语言留空就是交给 mpv 自己挑）。
            Assert.Equal(0, settings.Playback.SubtitleLanguages.Count);
            Assert.Equal(0, settings.Playback.AudioLanguages.Count);
            Assert.Equal(0, settings.Audio.PassthroughCodecs.Count);
            Assert.Equal(0, settings.Shaders.AnimeKeywords.Count);

            Assert.Equal(0, settings.Ui.HomeRows.Count);
            Assert.Equal(0, settings.Ui.Sort.Count, "指向 null 的库不算一条记档");
            Assert.Equal(0, settings.Ui.Filters.Count);
        });

        Test("迁移：v1 扁平结构升级为服务器/账户列表", () =>
        {
            const string v1 = """
            {
              "ServerUrl": "http://192.0.2.10:8896",
              "Username": "老王",
              "UserId": "u-1",
              "AccessToken": "token-v1",
              "MpvPath": "D:\\mpv\\mpv.exe",
              "MpvConfigPath": "D:\\mpv\\portable_config\\mpv.conf"
            }
            """;

            var settings = SettingsMigration.FromJson(v1, Protector);

            Assert.Equal(1, settings.Servers.Count);
            var server = settings.Servers[0];
            Assert.Equal("http://192.0.2.10:8896", server.Url);
            Assert.Equal(1, server.Accounts.Count);
            Assert.Equal("老王", server.Accounts[0].Username);
            Assert.Equal("u-1", server.Accounts[0].UserId);
            Assert.Equal(@"D:\mpv\mpv.exe", settings.Mpv.ExecutablePath, "旧的 mpv 路径要跟着搬过来");
            Assert.Equal(server.Id, settings.LastServerId, "升级后必须记得上次用的服务器");
            Assert.Equal(server.Accounts[0].Id, settings.LastAccountId);
        });

        Test("迁移：v1 明文令牌升级后不再是明文", () =>
        {
            const string v1 = """{"ServerUrl":"http://h:8096","Username":"我","AccessToken":"token-v1"}""";

            var settings = SettingsMigration.FromJson(v1, Protector);
            var account = settings.Servers[0].Accounts[0];

            Assert.True(account.HasSavedToken, "令牌要保留下来，用户不必重新登录");
            Assert.Equal("", account.ProtectedPassword, "v1 这一支没有存密码");

            // 用直通保护器时包装后仍等于原文，所以这里验证的是「走了保护器」这条路径；
            // 真实的 DPAPI 实现在 Windows shell 工程里，密文与明文自然不同。
            Assert.Equal("token-v1", new CredentialVault(Protector).GetAccessToken(account));
        });

        Test("迁移：v1 的 Servers 数组与已加密密码原样带过来", () =>
        {
            const string v1 = """
            {
              "LastServerId": "s-1",
              "Servers": [
                {
                  "Id": "s-1",
                  "Name": "果服",
                  "Url": "http://192.0.2.10:8896",
                  "Accounts": [
                    { "Id": "a-1", "Username": "我", "UserId": "u-1", "ProtectedPassword": "AQAAdpapi==", "AccessToken": "tok" }
                  ]
                }
              ]
            }
            """;

            var settings = SettingsMigration.FromJson(v1, Protector);
            var account = settings.Servers[0].Accounts[0];

            Assert.Equal("果服", settings.Servers[0].Name);
            Assert.Equal("s-1", settings.LastServerId);
            Assert.Equal("AQAAdpapi==", account.ProtectedPassword, "v1 用的是同一个 DPAPI 熵，密文不能重新包装");
            Assert.True(account.RememberPassword, "存过密码就说明当时勾了记住密码");
            Assert.True(account.HasSavedToken);
        });

        Test("设置往返：当前结构保留服务器与播放偏好", () =>
        {
            var original = SettingsMigration.NewDefaults();
            original.Servers[0].Name = "果服";
            original.Servers[0].Url = "http://192.0.2.10:8896";
            original.Shaders.Enabled = false;
            original.Shaders.Gpu = Momoka.Mpv.GpuTier.High;
            original.Shaders.ManualGroup = "anime-sweet";
            original.Shaders.RestoreVintageSources = false;
            original.Playback.AudioLanguages = ["日语", "粤语"];
            original.Playback.SubtitleLanguages = ["繁体中文", "中文"];
            original.Mpv.ExecutablePath = @"D:\mpv\mpv.exe";

            var json = JsonSerializer.Serialize(original, SettingsSerializer.WriteOptions);
            var loaded = SettingsMigration.FromJson(json, Protector);

            Assert.Equal("果服", loaded.Servers[0].Name);
            Assert.False(loaded.Shaders.Enabled, "开关状态必须往返一致");
            Assert.Equal(Momoka.Mpv.GpuTier.High, loaded.Shaders.Gpu);
            Assert.Equal("anime-sweet", loaded.Shaders.ManualGroup);
            Assert.False(loaded.Shaders.RestoreVintageSources, "老片源修复关掉了就得记住，不然每次开机又打开");
            Assert.Equal("日语,粤语", string.Join(",", loaded.Playback.AudioLanguages), "音轨优先级的顺序同样不能被打乱");
            Assert.Equal("繁体中文,中文", string.Join(",", loaded.Playback.SubtitleLanguages), "字幕优先级的顺序不能被读写打乱");
            Assert.Equal(@"D:\mpv\mpv.exe", loaded.Mpv.ExecutablePath);
            Assert.Equal(original.DeviceId, loaded.DeviceId, "设备 ID 不能每次启动都变");
        });

        // 「在设置中新增一个开始播放后自动全屏的功能」（用户的话，2026-09-13）。这是「加在旧文件上」的
        // 那一类：装机默认关，所以一条迁移都不需要 —— 缺键读出来就是关，行为一个像素都不变。这几条钉的
        // 正是那件事，加上「开了要记得住」。
        // （「用独立窗口播放」曾与它同批（2026-09-13），2026-09-19 随用户令删除：行为并入独占模式，
        // 设置里不再有这个键。旧文件里残留的键值由反序列化直接忽略，不需要迁移。）
        Test("播放行为：自动全屏出厂是关的，而且旧的设置文件里没有它", () =>
        {
            var fresh = SettingsMigration.NewDefaults();
            Assert.False(fresh.Playback.AutoFullscreenOnPlayback, "开始播放后自动全屏默认关 —— 没动过这一行的人行为不该变");

            // 一份没有这个键的文件（也就是任何一份 v14 及以前的 settings.json）。缺键＝装机默认，这是
            // 「不必加迁移」这句话的全部依据，所以它值得一条断言而不是一句注释。
            var older = SettingsMigration.FromJson(
                "{\"SchemaVersion\":" + AppSettings.CurrentSchemaVersion
                    + ",\"Playback\":{\"AutoPlayNextEpisode\":true}}",
                Protector);

            Assert.False(older.Playback.AutoFullscreenOnPlayback);
        });

        Test("播放行为：自动全屏开着能记住", () =>
        {
            var original = SettingsMigration.NewDefaults();
            original.Playback.AutoFullscreenOnPlayback = true;

            var loaded = SettingsMigration.FromJson(
                JsonSerializer.Serialize(original, SettingsSerializer.WriteOptions),
                Protector);

            Assert.True(loaded.Playback.AutoFullscreenOnPlayback, "开了就得记住，不然每次开机都要重开");
        });

        // 「非前台窗口无法点击画面播放/暂停」（2026-11-20 新增，2026-12-11 用户令改名并反向、默认打开）。
        // 偏好值住在 PlaybackSettings：装机默认开，关掉能记住；旧文件里那个含义相反的键由 v30 迁移按相反值搬过来。
        Test("播放偏好：非前台窗口无法点击画面播放/暂停出厂是开的", () =>
        {
            var fresh = SettingsMigration.NewDefaults();
            Assert.True(fresh.Playback.BlockInactiveClickPlayback,
                "出厂开 —— 没动过这一行的人从别的窗口回来，第一下只把窗口带到前台");

            var older = SettingsMigration.FromJson(
                "{\"SchemaVersion\":" + AppSettings.CurrentSchemaVersion
                    + ",\"Playback\":{\"AutoPlayNextEpisode\":true}}",
                Protector);

            Assert.True(older.Playback.BlockInactiveClickPlayback);
        });

        Test("播放偏好：非前台窗口无法点击画面播放/暂停关掉能记住", () =>
        {
            var original = SettingsMigration.NewDefaults();
            original.Playback.BlockInactiveClickPlayback = false;

            var loaded = SettingsMigration.FromJson(
                JsonSerializer.Serialize(original, SettingsSerializer.WriteOptions),
                Protector);

            Assert.False(loaded.Playback.BlockInactiveClickPlayback, "关掉就得记住，不然每次开机都要重关");
        });

        Test("播放偏好：旧的反向键按相反值搬到新开关，升级不改变行为", () =>
        {
            // v29 的旧键 true＝用户特意允许第一下直接播放/暂停：升级后新开关必须是关（不拦）。
            var allowed = SettingsMigration.FromJson(
                "{\"SchemaVersion\":29,\"Playback\":{\"ActivationClickTogglesPlayback\":true}}",
                Protector);
            Assert.False(allowed.Playback.BlockInactiveClickPlayback, "旧开关打开过的人继续享有第一下直接切");
            Assert.Equal(AppSettings.CurrentSchemaVersion, allowed.SchemaVersion);

            // 旧键 false＝当年默认（叫醒那一下不作数）：升级后新开关是开，行为一个像素都不变。
            var blocked = SettingsMigration.FromJson(
                "{\"SchemaVersion\":29,\"Playback\":{\"ActivationClickTogglesPlayback\":false}}",
                Protector);
            Assert.True(blocked.Playback.BlockInactiveClickPlayback);
        });

        // 播放页置顶（2026-11-20 用户令「持久化保存播放页面右上角的置顶状态，不再固定设置为置顶」）：
        // 出厂不置顶；旧文件里存着的那一档照旧尊重；恢复默认回到不置顶。自动跟随撤下之后，这三条就是
        // 「不固定设置为置顶」在设置这一层的全部 —— 播放、暂停再来盖它的是别的代码，不归这里管。
        Test("播放页置顶：出厂不置顶，旧文件缺键也是不置顶", () =>
        {
            Assert.False(SettingsMigration.NewDefaults().Playback.PinWindowTopmost,
                "新装不该一进播放页就置顶");

            // 缺键＝装机默认。旧版本写下的文件里本来就没有这个键，升级后不该忽然变成置顶。
            var older = SettingsMigration.FromJson(
                "{\"SchemaVersion\":" + AppSettings.CurrentSchemaVersion
                    + ",\"Playback\":{\"AutoPlayNextEpisode\":true}}",
                Protector);
            Assert.False(older.Playback.PinWindowTopmost);

            // 用户自己拨成置顶的那一档不能被新默认值盖掉：新默认只管「没存过」的机器。
            var kept = SettingsMigration.FromJson(
                "{\"SchemaVersion\":" + AppSettings.CurrentSchemaVersion
                    + ",\"Playback\":{\"PinWindowTopmost\":true}}",
                Protector);
            Assert.True(kept.Playback.PinWindowTopmost, "存过的置顶必须读得回来");
        });

        Test("播放页置顶：恢复默认回到不置顶", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            settings.Playback.PinWindowTopmost = true;

            SettingsReset.Restore(settings);

            Assert.False(settings.Playback.PinWindowTopmost, "恢复默认之后不该还是置顶");
        });

        // 渲染管线默认（2026-11-29 用户令「把集成模式改成默认」）：新装与缺键读成集成，旧文件里存着的
        // 独占档照旧尊重（不被新默认盖掉），恢复默认回到集成。枚举按数值存，Standalone = 1。
        Test("渲染管线：出厂集成，旧文件缺键也是集成，存过的独占照旧", () =>
        {
            Assert.Equal(VideoPipelineKind.Integrated, SettingsMigration.NewDefaults().Mpv.Pipeline,
                "新装的渲染管线应该是集成模式");

            // 缺键＝装机默认；2026-09-16 之前写下的文件里没有这个键。
            var older = SettingsMigration.FromJson(
                "{\"SchemaVersion\":" + AppSettings.CurrentSchemaVersion + ",\"Mpv\":{}}",
                Protector);
            Assert.Equal(VideoPipelineKind.Integrated, older.Mpv.Pipeline);

            // 存过的独占不能被新默认值盖掉：新默认只管「没存过」的机器。
            var kept = SettingsMigration.FromJson(
                "{\"SchemaVersion\":" + AppSettings.CurrentSchemaVersion + ",\"Mpv\":{\"Pipeline\":1}}",
                Protector);
            Assert.Equal(VideoPipelineKind.Standalone, kept.Mpv.Pipeline, "旧文件里的独占档必须读得回来");
        });

        Test("渲染管线：恢复默认回到集成", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            settings.Mpv.Pipeline = VideoPipelineKind.Standalone;

            SettingsReset.Restore(settings);

            Assert.Equal(VideoPipelineKind.Integrated, settings.Mpv.Pipeline, "恢复默认之后应该回到集成");
        });

        Test("迁移：中文写进文件时不该变成 \\uXXXX", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            settings.Servers[0].Name = "果服";

            var json = JsonSerializer.Serialize(settings, SettingsSerializer.WriteOptions);
            Assert.Contains("果服", json, "手工检查 settings.json 时要能看懂");
        });

        Test("迁移：容忍注释与多余逗号（用户手改过的文件）", () =>
        {
            const string json = """
            {
              // 我改过这里
              "SchemaVersion": 2,
              "Servers": [ { "Name": "果服", "Url": "http://h:8896" }, ],
            }
            """;

            var settings = SettingsMigration.FromJson(json, Protector);
            Assert.Equal("果服", settings.Servers[0].Name);
        });

        Test("迁移：v2 的字幕/音轨优先级字符串都升级成多选", () =>
        {
            const string json = """
            {
              "SchemaVersion": 2,
              "Servers": [ { "Name": "果服", "Url": "http://h:8896" } ],
              "Playback": {
                "SubtitleLanguagePriority": "Simplified Chinese>中文>繁體中文",
                "AudioLanguagePriority": "日语, 英语",
                "PreferForcedSubtitles": false
              }
            }
            """;

            var settings = SettingsMigration.FromJson(json, Protector);

            Assert.Equal("简体中文,中文,繁体中文", string.Join(",", settings.Playback.SubtitleLanguages),
                "顺序就是优先级，而且要落到目录里的规范名字上");

            // v3 到 v9 之间音轨只放得下一种语言，所以这里从前是「只留第一种」。v10 把它变回列表，v2 文件里那一整
            // 串于是完整活下来了 —— 它本来的意思就是一串。
            Assert.Equal("日语,英语", string.Join(",", settings.Playback.AudioLanguages));
            Assert.Equal(SubtitleMode.Always, settings.Playback.SubtitleMode);
            Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
        });

        Test("迁移：v9 的单个音轨语言变成一元列表，而被关掉的那一档不许复活", () =>
        {
            // AudioTrack 1 是「按语言挑」，0 是「跟随服务器默认」。一个文件完全可能存着 AudioTrack=0 加一个
            // 用不上的 AudioLanguage —— 那个语言当时是被忽略的，在这儿把它捡起来就是悄悄换掉播哪条音轨。
            const string used = """
            {
              "SchemaVersion": 9,
              "Servers": [ { "Name": "果服", "Url": "http://h:8896" } ],
              "Playback": { "AudioTrack": 1, "AudioLanguage": "粤语" }
            }
            """;

            Assert.Equal("粤语", string.Join(",", SettingsMigration.FromJson(used, Protector).Playback.AudioLanguages),
                "在用的那一个要变成一元列表");

            const string ignored = """
            {
              "SchemaVersion": 9,
              "Servers": [ { "Name": "果服", "Url": "http://h:8896" } ],
              "Playback": { "AudioTrack": 0, "AudioLanguage": "粤语" }
            }
            """;

            Assert.Equal(0, SettingsMigration.FromJson(ignored, Protector).Playback.AudioLanguages.Count,
                "当时被忽略的语言不许在迁移里复活");
        });

        Test("迁移：v2 的「优先强制字幕」变成只显示强制字幕", () =>
        {
            const string json = """
            {
              "SchemaVersion": 2,
              "Servers": [ { "Name": "果服", "Url": "http://h:8896" } ],
              "Playback": { "PreferForcedSubtitles": true }
            }
            """;

            var settings = SettingsMigration.FromJson(json, Protector);
            Assert.Equal(SubtitleMode.ForcedOnly, settings.Playback.SubtitleMode);
        });

        // v3 之前这些字段留空是「让 mpv.conf 说话」。现在不读那个文件了，留空就等于 mpv 的裸默认值，
        // 画面会当场变样，所以 v4 要把原来 mpv.conf 提供的那一套补进去。
        Test("迁移：v3 里留空的画面与字幕项，v4 补成原先 mpv.conf 给的值", () =>
        {
            const string v3 = """
            {
              "SchemaVersion": 3,
              "Servers": [ { "Name": "果服", "Url": "http://h:8896" } ],
              "Video": { "Renderer": "", "GpuApi": "", "Dither": "", "Deband": "", "HdrMode": "", "OutputLevels": "" },
              "Playback": {
                "SubtitleFontFamily": "",
                "SubtitleFontPath": "C:\\Windows\\Fonts\\simhei.ttf",
                "SubtitleCodepage": "",
                "SubtitleColor": "",
                "SubtitleBorderSize": "",
                "SubtitleBorderColor": "",
                "SubtitleShadowOffset": "",
                "SubtitleFontSize": 0
              }
            }
            """;

            var settings = SettingsMigration.FromJson(v3, Protector);

            Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
            Assert.Equal("gpu-next", settings.Video.Renderer);
            Assert.Equal("vulkan", settings.Video.GpuApi,
                "v4 先补成 d3d11，v8 再把它挪到 vulkan —— 没人主动选过 d3d11，那只是当年装机带的值");
            Assert.Equal("fruit", settings.Video.Dither);
            Assert.Equal("auto", settings.Video.Deband);
            Assert.Equal("tonemap", settings.Video.HdrMode);
            Assert.Equal("full", settings.Video.OutputLevels, "v5 起色彩范围默认 PC(0-255)，留空不能再等于「跟随片源标记」");
            Assert.Equal("default", settings.Video.QualityPreset, "v4 的文件没有画质预设这一项，升级后必须落在 default 上");

            Assert.Equal("", settings.Playback.SubtitleCodepage,
                "字幕编码是 v4 唯一不再补的一项：v11 判定 gb18030 那个值本身是错的，补了也要被清掉");
            Assert.Equal("#FFFFFF", settings.Playback.SubtitleColor);
            Assert.Equal("0.5", settings.Playback.SubtitleBorderSize);
            Assert.Equal("#000000", settings.Playback.SubtitleBorderColor);
            Assert.Equal("0.5", settings.Playback.SubtitleShadowOffset);
            Assert.Equal(50, settings.Playback.SubtitleFontSize);
            Assert.False(settings.Playback.SubtitleBold,
                "v13 之前的文件里加粗不是一个选择，一律落到不加粗（v20 是 bool）");
            Assert.Equal("#000000", settings.Playback.SubtitleBackColor, "文件没存过底板颜色，v13 带上新的出厂黑");
            Assert.Equal("SimHei", settings.Playback.SubtitleFontFamily, "旧的字体文件路径要换成 mpv 认的字体族名");
        });

        Test("迁移：v3 里自己选过的画面与字幕项，v4 一个都不改", () =>
        {
            const string v3 = """
            {
              "SchemaVersion": 3,
              "Servers": [ { "Name": "果服", "Url": "http://h:8896" } ],
              "Video": { "Renderer": "gpu", "GpuApi": "vulkan", "Dither": "no", "Deband": "no", "HdrMode": "passthrough" },
              "Playback": {
                "SubtitleFontFamily": "思源黑体 CN",
                "SubtitleCodepage": "big5",
                "SubtitleColor": "#FFF200",
                "SubtitleBorderSize": "0",
                "SubtitleBorderColor": "#FFFFFF",
                "SubtitleShadowOffset": "0",
                "SubtitleFontSize": 36,
                "SubtitleBold": false
              }
            }
            """;

            var settings = SettingsMigration.FromJson(v3, Protector);

            Assert.Equal("gpu", settings.Video.Renderer);
            Assert.Equal("vulkan", settings.Video.GpuApi);
            Assert.Equal("no", settings.Video.Dither, "明确选了「关闭」不是「没选」");
            Assert.Equal("no", settings.Video.Deband);
            Assert.Equal("passthrough", settings.Video.HdrMode);

            Assert.Equal("思源黑体 CN", settings.Playback.SubtitleFontFamily);
            Assert.Equal("big5", settings.Playback.SubtitleCodepage);
            Assert.Equal("#FFF200", settings.Playback.SubtitleColor);
            Assert.Equal("0", settings.Playback.SubtitleBorderSize, "「无描边」也是一种选择");
            Assert.Equal("#FFFFFF", settings.Playback.SubtitleBorderColor);
            Assert.Equal("0", settings.Playback.SubtitleShadowOffset);
            Assert.Equal(36, settings.Playback.SubtitleFontSize);
            Assert.False(settings.Playback.SubtitleBold,
                "v13 之前加粗与否都不是选择，一律落到不加粗");
        });

        // 「色彩范围默认使用 PC(0-255)」。v4 之前留空的意思是「跟随片源标记」，绝大多数片源标的是 TV 范围，
        // 接电脑显示器时就会灰蒙蒙一片。v5 把留空的补成 full，但自己挑过的一个都不动。
        Test("迁移：v4 里留空的色彩范围，v5 补成 PC(0-255)", () =>
        {
            const string v4 = """
            {
              "SchemaVersion": 4,
              "Servers": [ { "Name": "果服", "Url": "http://h:8896" } ],
              "Video": { "OutputLevels": "" },
              "Mpv": {
                "ExecutablePath": "D:\\mpv\\mpv.exe",
                "LibMpvPath": "D:\\mpv\\libmpv-2.dll",
                "ExtraArguments": "--fullscreen --volume=80"
              }
            }
            """;

            var settings = SettingsMigration.FromJson(v4, Protector);
            var json = JsonSerializer.Serialize(settings, SettingsSerializer.WriteOptions);

            Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
            Assert.Equal("full", settings.Video.OutputLevels);
            Assert.Equal(@"D:\mpv\mpv.exe", settings.Mpv.ExecutablePath, "mpv 本体的路径还是要留着");
            Assert.DoesNotContain("LibMpvPath", json, "libmpv-2.dll 的路径已删除，写回去只会让人以为它还有用");
            Assert.DoesNotContain("ExtraArguments", json);
            Assert.DoesNotContain("--fullscreen", json, "旧的附加参数不能悄悄留在文件里等着某天又被读回来");
        });

        Test("迁移：v4 里自己选过的色彩范围，v5 不改", () =>
        {
            const string v4 = """
            {
              "SchemaVersion": 4,
              "Servers": [ { "Name": "果服", "Url": "http://h:8896" } ],
              "Video": { "OutputLevels": "limited" }
            }
            """;

            var settings = SettingsMigration.FromJson(v4, Protector);
            Assert.Equal("limited", settings.Video.OutputLevels, "接电视特意选了 16-235 的人不该被改回来");
        });

        // v6 是第一个真的把窗口尺寸读回来的版本。v5 之前那三个字段每次保存都写、谁也不读 —— v1 的 WinForms
        // 外壳会还原它们，WinUI 外壳从来没有 —— 所以 v5 文件里那个数要么来自一个已经不存在的外壳，要么就是
        // v5 自己那个没有任何窗口是这个尺寸的默认值 1360×860。
        Test("迁移：v5 里那份没人读过的窗口尺寸，v6 清掉", () =>
        {
            const string v5 = """
            {
              "SchemaVersion": 5,
              "Servers": [ { "Name": "果服", "Url": "http://h:8896" } ],
              "Ui": { "WindowWidth": 1360, "WindowHeight": 860, "WindowMaximized": true }
            }
            """;

            var settings = SettingsMigration.FromJson(v5, Protector);

            Assert.Equal(0, settings.Ui.WindowWidth, "0 就是「还没记过」，下次照外壳算出来的尺寸开");
            Assert.Equal(0, settings.Ui.WindowHeight);
            Assert.Equal(0, settings.Ui.WindowLeft);
            Assert.Equal(0, settings.Ui.WindowTop);
            Assert.False(settings.Ui.WindowMaximized, "连最大化那一位也不算数：它也从来没被读过");
        });

        Test("迁移：v6 记下来的窗口尺寸原样留着", () =>
        {
            const string v6 = """
            {
              "SchemaVersion": 6,
              "Servers": [ { "Name": "果服", "Url": "http://h:8896" } ],
              "Ui": { "WindowLeft": 300, "WindowTop": 200, "WindowWidth": 1471, "WindowHeight": 839 }
            }
            """;

            var settings = SettingsMigration.FromJson(v6, Protector);

            Assert.Equal(300, settings.Ui.WindowLeft);
            Assert.Equal(200, settings.Ui.WindowTop);
            Assert.Equal(1471, settings.Ui.WindowWidth);
            Assert.Equal(839, settings.Ui.WindowHeight);
        });

        Test("校正：没记过的窗口尺寸不许被夹成 400×300", () =>
        {
            // 夹一下就等于替用户宣布他拉过一个 400 宽的窗口，而下次开窗就真的是那个尺寸。
            var fresh = SettingsMigration.Normalize(new AppSettings());

            Assert.Equal(0, fresh.Ui.WindowWidth);
            Assert.Equal(0, fresh.Ui.WindowHeight);
        });

        Test("校正：手改出来的荒唐窗口尺寸还是要夹", () =>
        {
            var settings = new AppSettings();
            settings.Ui.WindowWidth = 60;
            settings.Ui.WindowHeight = 99999;

            SettingsMigration.Normalize(settings);

            Assert.Equal(400, settings.Ui.WindowWidth);
            Assert.Equal(8000, settings.Ui.WindowHeight);
        });

        Test("迁移：旧文件里 mpv.conf / input.conf 的路径直接丢掉", () =>
        {
            const string v1 = """
            {
              "ServerUrl": "http://h:8096",
              "MpvPath": "D:\\mpv\\mpv.exe",
              "MpvConfigPath": "D:\\mpv\\portable_config\\mpv.conf",
              "InputConfigPath": "D:\\mpv\\portable_config\\input.conf"
            }
            """;

            var settings = SettingsMigration.FromJson(v1, Protector);
            var json = JsonSerializer.Serialize(settings, SettingsSerializer.WriteOptions);

            Assert.Equal(@"D:\mpv\mpv.exe", settings.Mpv.ExecutablePath, "mpv 本体的路径还是要留着");
            Assert.DoesNotContain("mpv.conf", json, "客户端已经不读配置文件了，留着路径只会让人以为它还有用");
            Assert.DoesNotContain("input.conf", json);
        });

        // 「删掉这个功能」（2026-09-03）：设置页那张「配置文件」卡片连它那两个路径框一起删掉了，于是 v2 之后
        // 那两个键也跟 v1 的一样直接丢掉。这一条钉的是「丢掉」而不是「读得出来」—— 反序列化器碰到没处放的键
        // 本来就不出声，写回去时它悄悄留在文件里才是问题。
        Test("迁移：新版文件里 mpv.conf / input.conf 的路径也丢掉", () =>
        {
            const string v6 = """
            {
              "SchemaVersion": 6,
              "Servers": [ { "Name": "果服", "Url": "http://h:8896" } ],
              "Mpv": {
                "ExecutablePath": "D:\\mpv\\mpv.exe",
                "ConfigPath": "D:\\mpv\\portable_config\\mpv.conf",
                "InputConfigPath": "D:\\mpv\\portable_config\\input.conf"
              }
            }
            """;

            var settings = SettingsMigration.FromJson(v6, Protector);
            var json = JsonSerializer.Serialize(settings, SettingsSerializer.WriteOptions);

            Assert.Equal(@"D:\mpv\mpv.exe", settings.Mpv.ExecutablePath, "mpv 本体的路径还是要留着");
            // 只检查退役字段；新功能的 CustomConfigPath 不能被子串匹配误报为旧 ConfigPath。
            Assert.DoesNotContain("\"ConfigPath\"", json);
            Assert.DoesNotContain("\"InputConfigPath\"", json);
            Assert.False(settings.Mpv.CustomConfigEnabled);
            Assert.Equal("", settings.Mpv.CustomConfigPath);
            Assert.DoesNotContain("mpv.conf", json);
            Assert.DoesNotContain("input.conf", json);
        });

        // 设置页每个路径框都走 TypedPath.Clean。资源管理器的「复制为路径」给出的就是带引号的路径，而 Windows
        // 路径里不可能出现双引号，所以带着引号的值只可能是这么来的；留着引号，后面每一次 GetFullPath 都会抛，
        // 那个框就永远找不到它的文件了。之前的版本真这么存过。
        Test("路径框：粘进来的带引号路径去掉引号，别的一个字不动", () =>
        {
            Assert.Equal(@"D:\mpv\mpv.exe", TypedPath.Clean("  \"D:\\mpv\\mpv.exe\"  "));
            Assert.Equal(@"D:\mpv\mpv.exe", TypedPath.Clean(@"  D:\mpv\mpv.exe  "));
            Assert.Equal("", TypedPath.Clean(null));
            Assert.Equal("", TypedPath.Clean("   "));
            Assert.Equal("\"", TypedPath.Clean("\""), "只有一个引号不成对，不能把它当成一对剥掉");
            Assert.Equal(@"D:\一半""引号", TypedPath.Clean(@"D:\一半""引号"), "只有一头带引号的不动");
        });
    }

    private static void RegisterNormalize()
    {
        Test("规整：越界数值被夹回合理范围", () =>
        {
            var settings = SettingsMigration.NewDefaults();

            // 国漫那一档出厂 85、全局那一档出厂 90（用户令 2026-09-26「国漫的标记已看默认改为百分之85，
            // 其他的默认为百分之90」）—— 出厂值本身也要钉住，别让哪次手滑把两档并成同一个数。
            Assert.Equal(85, settings.Playback.DonghuaMarkWatchedPercent);
            Assert.Equal(90, settings.Playback.MarkWatchedPercent);

            settings.Playback.MarkWatchedPercent = 5;
            settings.Playback.DonghuaMarkWatchedPercent = 5;
            settings.Ui.ImageCacheMegabytes = 999999;

            SettingsMigration.Normalize(settings);

            Assert.Equal(50, settings.Playback.MarkWatchedPercent);
            Assert.Equal(50, settings.Playback.DonghuaMarkWatchedPercent,
                "国漫那一档的范围和全局那一档是同一对数");
            Assert.Equal(Momoka.Emby.ImageCachePolicy.MaxMegabytes, settings.Ui.ImageCacheMegabytes,
                "图片缓存上限的范围必须和设置页那一行是同一对数");

            // 到阈值补报播放停止那一格（用户令 2026-09-29）：它自己不带数值 —— 阈值就是上面那两档标记已看阈值，
            // 国漫走国漫那一档（取数在 PlaybackService.StopReportPercent）。这一位只管开不开：出厂关着（替
            // 服务器提前对条目下结论这件事得用户自己拨开），规整也不碰它。
            Assert.False(SettingsMigration.NewDefaults().Playback.StopReportEnabled, "出厂关着");
            settings.Playback.StopReportEnabled = true;
            SettingsMigration.Normalize(settings);
            Assert.True(settings.Playback.StopReportEnabled, "规整不动这一位：拨开了就保持拨开");
        });

        Test("规整：设置文件里没有图片缓存上限那一键时读成装机默认值", () =>
        {
            // 从旧版本升上来就是这一档：缺键反序列化出来是 0，而 0 不能读成「一张都不缓存」。
            var settings = SettingsMigration.NewDefaults();
            settings.Ui.ImageCacheMegabytes = 0;

            SettingsMigration.Normalize(settings);

            Assert.Equal(Momoka.Emby.ImageCachePolicy.DefaultMegabytes, settings.Ui.ImageCacheMegabytes);
        });

        Test("规整：侧边栏宽度只在拖动允许的范围内，坏值读成出厂宽度", () =>
        {
            // 2026-11-14 用户令「拖动侧边栏边缘调整宽度」：上下限、出厂值与拖动那一头共用 UiSettings 上的
            // 同一对常量 —— 两处各写一遍就是「设置页显示一个数、保存时被悄悄搬走」那一类老 bug。
            var settings = SettingsMigration.NewDefaults();
            Assert.Equal(UiSettings.DefaultSidebarWidth, settings.Ui.SidebarWidth);

            settings.Ui.SidebarWidth = 40;
            SettingsMigration.Normalize(settings);
            Assert.Equal(UiSettings.MinSidebarWidth, settings.Ui.SidebarWidth);

            settings.Ui.SidebarWidth = 9999;
            SettingsMigration.Normalize(settings);
            Assert.Equal(UiSettings.MaxSidebarWidth, settings.Ui.SidebarWidth);

            settings.Ui.SidebarWidth = double.NaN;
            SettingsMigration.Normalize(settings);
            Assert.Equal(UiSettings.DefaultSidebarWidth, settings.Ui.SidebarWidth, "NaN 不能交给布局");

            settings.Ui.SidebarWidth = 320;
            SettingsMigration.Normalize(settings);
            Assert.Equal(320, settings.Ui.SidebarWidth, "范围内的宽度原样保留");
        });

        Test("设置：侧边栏开合记住用户上次那一档，缺键仍是未选择", () =>
        {
            // 2026-11-17 用户令「持久化保存侧边栏为展开或者折叠，不要每次打开都默认展开」：三档都要原样穿过
            // 设置文件。null 是「还没选过」—— 缺键的旧文件读出来就是它，启动仍按窗宽定初值，升级行为不变；
            // true／false 是用户最后一次按折叠键的结果，重启后照这一档还原。
            var settings = SettingsMigration.FromJson("{\"Ui\":{}}", Protector);
            Assert.Null(settings.Ui.SidebarExpanded);
            SettingsMigration.Normalize(settings);
            Assert.Null(settings.Ui.SidebarExpanded, "规整不能替用户编一个选择出来");

            foreach (var expanded in new bool?[] { true, false })
            {
                settings.Ui.SidebarExpanded = expanded;
                SettingsMigration.Normalize(settings);
                var saved = JsonSerializer.Serialize(settings, SettingsSerializer.WriteOptions);
                Assert.Equal(expanded, SettingsMigration.FromJson(saved, Protector).Ui.SidebarExpanded);
            }
        });

        Test("规整：认不出来的主题 id 被写回默认那套", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            Assert.Equal(Momoka.Theming.UiThemes.DefaultId, settings.Ui.Theme);

            settings.Ui.Theme = "以前那套已经删掉的主题";
            SettingsMigration.Normalize(settings);
            Assert.Equal(Momoka.Theming.UiThemes.DefaultId, settings.Ui.Theme);

            // 真发生过的那一次：「晴昼」（daylight）2026-09-05 按用户一句「删掉晴昼主题」删了，而用过它的人设置
            // 文件里还存着这个 id。他们下次开机该落到默认那套上，而不是卡在一个不存在的主题上 —— 这三句就是那
            // 条升级路，也是「删一套主题」这件事在代码里唯一需要额外照顾的地方。
            settings.Ui.Theme = "daylight";
            SettingsMigration.Normalize(settings);
            Assert.Equal(Momoka.Theming.UiThemes.DefaultId, settings.Ui.Theme);

            // 认得出来的就别动 —— 这条才是这段代码存在的风险所在。
            settings.Ui.Theme = "midnight";
            SettingsMigration.Normalize(settings);
            Assert.Equal("midnight", settings.Ui.Theme);
        });

        Test("外观：旧深色与系统色只迁移一次，恢复默认后不会复活历史预设", () =>
        {
            foreach (var legacy in Theming.UiThemes.All)
            {
                var json = JsonSerializer.Serialize(new { SchemaVersion = AppSettings.CurrentSchemaVersion, Ui = new { Theme = legacy.Id } });
                var settings = SettingsMigration.FromJson(json, Protector);
                var expected = !legacy.FollowsSystem && legacy.Id != Theming.UiThemes.DefaultId;
                Assert.Equal(expected, settings.Ui.Appearance.SeparateModes);
                Assert.Equal(legacy.Colors, Theming.AppearancePalette.Resolve(settings.Ui, true).Colors);
                settings.Ui.Appearance = new();
                var again = SettingsMigration.FromJson(JsonSerializer.Serialize(settings), Protector);
                Assert.Equal(legacy.Id, again.Ui.Theme);
                Assert.Equal(Theming.UiThemes.Default.Colors, Theming.AppearancePalette.Resolve(again.Ui, true).Colors);
            }
        });
        Test("外观：新字段缺失、非法格式与错误类型保留无关偏好，严格导入拒绝错型", () =>
        {
            var saved = SettingsMigration.FromJson("""
                {"SchemaVersion":30,"Ui":{"Appearance":{"SeparateModes":true,"Dark":null,"Light":{"FontFamily":"C:/bad.ttf#name",
                    "FontSize":700,"Accent":"#zzzzzz","Foreground":"#1a3b5c","Background":null,"FontWeight":"bold"},"Shared":null}}}
                """, Protector);
            Assert.Equal(new UiAppearanceProfile(), saved.Ui.Appearance.For(true));
            Assert.Equal(new UiAppearanceProfile { Foreground = "#1A3B5C" }, saved.Ui.Appearance.For(false));
            const string wrong = """{"SchemaVersion":30,"Ui":{"AnimationsEnabled":false,"appearance":{"Light":{"FontSize":"big"}}}}""";
            var repaired = SettingsMigration.FromJson(wrong, Protector);
            Assert.False(repaired.Ui.AnimationsEnabled);
            Assert.Equal(new UiAppearance(), repaired.Ui.Appearance);
            Assert.Throws<JsonException>(() => SettingsMigration.FromStrictJson(wrong, "无效备份"));
        });
        Test("外观：错型字段逐个回退，保留同档其他偏好、另一档和共用设置", () =>
        {
            const string json = """
                {"SchemaVersion":30,"uI":{"AnimationsEnabled":false,"appearance":{
                    "SeparateModes":true,"shared":{"FontSize":17,"FontWeight":false},
                    "Dark":{"Accent":"#ABDCEF","FontSize":100000000000},
                    "lIght":{"fOntSize":"big","Background":"a1b2c3","Foreground":[12],"FontFamily":"Segoe UI"},
                }}}
                """;
            var settings = SettingsMigration.FromJson(json, Protector);
            Assert.False(settings.Ui.AnimationsEnabled);
            var appearance = settings.Ui.Appearance;
            Assert.True(appearance.SeparateModes);
            Assert.Equal(new UiAppearanceProfile { FontSize = 17 }, appearance.Shared);
            Assert.Equal(new UiAppearanceProfile { Accent = "#ABDCEF" }, appearance.Dark);
            Assert.Equal(new UiAppearanceProfile { Background = "#A1B2C3", FontFamily = "Segoe UI" }, appearance.Light);
            Assert.Equal(appearance, SettingsMigration.FromJson(JsonSerializer.Serialize(settings), Protector).Ui.Appearance);
            Assert.Throws<JsonException>(() => SettingsMigration.FromStrictJson(json, "无效备份"));
        });
        Test("外观：错型档位与开关独立回退，其他区域的读取错误照常报告", () =>
        {
            const string wrong = """
                {"SchemaVersion":30,"Ui":{"Theme":"midnight","Appearance":{"SeparateModes":"yes","Light":[],
                    "Dark":{"FontSize":19},"Shared":{"FontSize":18}}}}
                """;
            var appearance = SettingsMigration.FromJson(wrong, Protector).Ui.Appearance;
            Assert.False(appearance.SeparateModes);
            Assert.Equal(18, appearance.For(true).FontSize);
            Assert.Equal(19, appearance.WithSeparateModes(true).For(true).FontSize);
            Assert.Equal(18, appearance.WithSeparateModes(true).For(false).FontSize);
            var invalidField = SettingsMigration.FromJson("""
                {"SchemaVersion":30,"Ui":{"Appearance":{"SeparateModes":true,"Light":{"FontSize":null},
                    "Dark":{"FontFamily":5,"FontSize":16,"FutureField":[42]},"Shared":{"FontSize":18}}}}
                """, Protector).Ui.Appearance;
            Assert.Equal(18, invalidField.For(false).FontSize);
            Assert.Equal(16, invalidField.For(true).FontSize);
            var invalidSection = SettingsMigration.FromJson("""{"SchemaVersion":30,"Ui":{"Theme":"midnight","Appearance":[]}}""", Protector);
            Assert.Equal(new UiAppearance(), invalidSection.Ui.Appearance);
            Assert.Throws<JsonException>(() => SettingsMigration.FromJson(
                """{"SchemaVersion":30,"Ui":{"Appearance":{"Light":false},"AnimationsEnabled":5}}""", Protector));
        });
        Test("外观：导入和严格自检拒绝非法值且不改写文件，普通启动只回退坏值", () =>
        {
            using var dir = new FixtureDirectory();
            var paths = new AppPaths(dir.FullName);
            paths.EnsureCreated();
            var store = new SettingsStore(paths, Protector);
            var backup = Path.Combine(dir.FullName, "bad-appearance.json");
            foreach (var appearance in new[]
            {
                """{"Shared":{"FontSize":21}}""", """{"Dark":{"FontSize":11}}""", """{"Light":{"FontWeight":"bold"}}""",
                """{"Shared":{"FontFamily":"C:/bad.ttf#name"}}""", """{"Light":{"FontFamily":"A,B"}}""",
                """{"Dark":{"Accent":"#zzzzzz"}}""", """{"Light":{"Background":"##123456"}}""",
                """{"Shared":{"Foreground":"#123"}}""", """{"Dark":{"Accent":null}}""", """{"Shared":null}""", "null"
            })
            {
                var json = "{\"SchemaVersion\":30,\"Ui\":{\"AnimationsEnabled\":false,\"Appearance\":" + appearance + "}}";
                File.WriteAllText(backup, json);
                File.WriteAllText(paths.SettingsFile, json);
                Assert.Throws<InvalidDataException>(() => store.ReadBackup(backup), appearance);
                Assert.Throws<InvalidDataException>(() => store.LoadStrict(), appearance);
                Assert.Equal(json, File.ReadAllText(backup));
                Assert.Equal(json, File.ReadAllText(paths.SettingsFile));
                var ui = store.Load().Ui;
                Assert.False(ui.AnimationsEnabled);
                Assert.Equal(new UiAppearanceProfile(), ui.Appearance.Shared);
                Assert.Equal(new UiAppearanceProfile(), ui.Appearance.WithSeparateModes(true).For(true));
                Assert.Equal(new UiAppearanceProfile(), ui.Appearance.WithSeparateModes(true).For(false));
            }
        });
        Test("外观：严格读取保留可规整的颜色、旧版缺字段与本机缺失字体", () =>
        {
            using var dir = new FixtureDirectory();
            var paths = new AppPaths(dir.FullName);
            paths.EnsureCreated();
            var store = new SettingsStore(paths, Protector);
            File.WriteAllText(paths.SettingsFile, """{"SchemaVersion":29,"Ui":{"Theme":"midnight"}}""");
            Assert.True(store.LoadStrict().Ui.Appearance.SeparateModes);
            const string valid = """
                {"SchemaVersion":30,"Ui":{"AppearanceMode":" LIGHT ","Appearance":{"SeparateModes":true,
                    "Shared":{"FontFamily":"Microsoft YaHei UI","FontWeight":"regular","Accent":""},
                    "Dark":null,"Light":{"FontSize":20,"FontWeight":"medium","Background":" #aBcDEF ",
                        "Foreground":"012345","FontFamily":"Missing UI"}}}}
                """;
            File.WriteAllText(paths.SettingsFile, valid);
            var ui = store.LoadStrict().Ui;
            Assert.Equal("light", ui.AppearanceMode);
            Assert.Equal(new UiAppearanceProfile(), ui.Appearance.For(true));
            Assert.Equal(new UiAppearanceProfile
            {
                FontSize = 20,
                FontWeight = "medium",
                Background = "#ABCDEF",
                Foreground = "#012345",
                FontFamily = "Missing UI"
            }, ui.Appearance.For(false));
            Assert.Equal(ui.Appearance, store.ReadBackup(paths.SettingsFile).Ui.Appearance);
            Assert.Equal(valid, File.ReadAllText(paths.SettingsFile));
        });
        Test("外观：非法模式严格拒绝，普通启动按默认深色加载", () =>
        {
            foreach (var mode in new[] { "\"sepia\"", "null" })
            {
                var json = "{\"SchemaVersion\":30,\"Ui\":{\"AppearanceMode\":" + mode + "}}";
                Assert.Throws<InvalidDataException>(() => SettingsMigration.FromStrictJson(json, "无效备份"));
                Assert.Equal("dark", SettingsMigration.FromJson(json, Protector).Ui.AppearanceMode);
            }
        });
        Test("外观：模式错型的普通启动保留同级偏好及有效档案，不隔离整份设置", () =>
        {
            using var dir = new FixtureDirectory();
            var paths = new AppPaths(dir.FullName);
            paths.EnsureCreated();
            var store = new SettingsStore(paths, Protector);
            const string json = """
                {"SchemaVersion":30,"Ui":{"aPpearanceMode":[],"AnimationsEnabled":false,
                    "Appearance":{"Shared":{"FontSize":17,"Accent":false}}}}
                """;
            File.WriteAllText(paths.SettingsFile, json);
            Assert.Throws<JsonException>(() => store.LoadStrict());
            var ui = store.Load().Ui;
            Assert.False(ui.AnimationsEnabled);
            Assert.Equal("dark", ui.AppearanceMode);
            Assert.Equal(new UiAppearanceProfile { FontSize = 17 }, ui.Appearance.Shared);
            Assert.Equal(json, File.ReadAllText(paths.SettingsFile));
        });
        Test("外观：深浅偏好与字体经备份、还原和重置，详情页和字幕值相互独立", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            settings.Ui.BackdropColor = "#123456";
            settings.Ui.ControlBackgroundColor = "#775544";
            settings.Ui.Appearance = new UiAppearance().WithSeparateModes(true)
                .WithProfile(true, new() { Background = "#112233", FontFamily = "Unavailable font", FontSize = 18 })
                .WithProfile(false, new() { Foreground = "#654321", FontWeight = UiAppearanceProfile.Medium });
            var backup = SettingsPreferences.ToBackupDocument(settings);
            var restored = SettingsPreferences.Apply(SettingsMigration.NewDefaults(),
                SettingsMigration.FromStrictJson(JsonSerializer.Serialize(backup), "无效备份"));
            Assert.Equal(settings.Ui.Appearance, restored.Ui.Appearance);
            Assert.Equal("#123456", restored.Ui.BackdropColor);
            Assert.Equal("#775544", restored.Ui.ControlBackgroundColor);
            Assert.Equal(settings.Playback.SubtitleFontFamily, restored.Playback.SubtitleFontFamily);
            Assert.Equal(settings.Danmaku.FontFamily, restored.Danmaku.FontFamily);
            SettingsReset.Restore(restored);
            Assert.Equal(new UiAppearance(), restored.Ui.Appearance);
        });
        Test("规整：选择模式只留认得的值，透明效果默认开", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            Assert.Equal(Momoka.Theming.UiThemes.ModeDark, settings.Ui.AppearanceMode);
            Assert.True(settings.Ui.TransparencyEffects);

            settings.Ui.AppearanceMode = "浅色";
            settings.Ui.TransparencyEffects = false;
            SettingsMigration.Normalize(settings);
            Assert.Equal(Momoka.Theming.UiThemes.ModeDark, settings.Ui.AppearanceMode, "认不出来的模式回深色");
            Assert.False(settings.Ui.TransparencyEffects, "透明效果的关档必须保留");

            settings.Ui.AppearanceMode = "LIGHT";
            SettingsMigration.Normalize(settings);
            Assert.Equal(Momoka.Theming.UiThemes.ModeLight, settings.Ui.AppearanceMode, "开关值不分大小写");
        });

        Test("规整：封面文字对齐只认居中与向左，缺省向左", () =>
        {
            CardCaption.Apply(CardCaption.Center);
            var settings = SettingsMigration.NewDefaults();
            Assert.Equal(CardCaption.Left, settings.Ui.CardCaptionAlignment, "缺键的新设置默认向左");
            Assert.False(CardCaption.LeftAligned);

            settings.Ui.CardCaptionAlignment = "CENTER";
            SettingsMigration.Normalize(settings);
            Assert.Equal(CardCaption.Center, settings.Ui.CardCaptionAlignment, "开关值不分大小写");

            settings.Ui.CardCaptionAlignment = "右对齐";
            SettingsMigration.Normalize(settings);
            Assert.Equal(CardCaption.Left, settings.Ui.CardCaptionAlignment, "认不出来的写法回向左");

            var broadcasts = 0;
            void OnChanged() => broadcasts++;
            CardCaption.Changed += OnChanged;
            try
            {
                CardCaption.Apply("left");
                Assert.True(CardCaption.LeftAligned);
                CardCaption.Apply("center");
                Assert.False(CardCaption.LeftAligned);
                CardCaption.Apply("center");
                Assert.Equal(2, broadcasts, "同一档重复喊不该再广播");
            }
            finally
            {
                CardCaption.Changed -= OnChanged;
                CardCaption.Apply(CardCaption.Default);
            }
        });

        Test("规整：记住的账户与记住的服务器必须对得上", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            var other = new ServerProfile { Id = "s-2", Name = "另一台" };
            other.Accounts.Add(new AccountProfile { Id = "a-2", Username = "我" });
            settings.Servers.Add(other);

            settings.LastServerId = settings.Servers[0].Id;
            settings.LastAccountId = "a-2";

            SettingsMigration.Normalize(settings);

            Assert.Equal("s-2", settings.LastServerId, "账户在另一台服务器上，就该跟着切过去");
        });

        Test("规整：指向已删除服务器的记录被清理", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            settings.LastServerId = "已经删掉的-id";
            settings.LastAccountId = "也删掉了";

            SettingsMigration.Normalize(settings);

            Assert.Equal(settings.Servers[0].Id, settings.LastServerId);
            Assert.Null(settings.LastAccountId, "找不到的账户不能留着，否则登录页选中一个不存在的项");
        });

        Test("规整：空白服务器名与网址两端空格", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            settings.Servers[0].Name = "   ";
            settings.Servers[0].Url = "  http://h:8896  ";

            SettingsMigration.Normalize(settings);

            Assert.Equal("Emby 服务器", settings.Servers[0].Name);
            Assert.Equal("http://h:8896", settings.Servers[0].Url);
        });

        Test("规整：手改进来的 mpv 选项值只认设置页给出的那些", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            settings.Video.Renderer = "gpu-next";
            settings.Video.GpuApi = "我随手写的";
            settings.Video.HardwareDecoding = "d3d11va";
            settings.Audio.Channels = "7.1.4";
            settings.Audio.PassthroughCodecs = ["truehd", "不存在的编码", "ac3"];
            settings.Playback.SubtitleBackColor = "rgb(1,2,3)";

            SettingsMigration.Normalize(settings);

            Assert.Equal("gpu-next", settings.Video.Renderer);
            Assert.Equal("", settings.Video.GpuApi, "mpv 遇到不认识的选项值会直接退出，不是无视它");
            Assert.Equal("d3d11va", settings.Video.HardwareDecoding);
            Assert.Equal("", settings.Audio.Channels);
            Assert.Equal("ac3,truehd", string.Join(",", settings.Audio.PassthroughCodecs));
            Assert.Equal("", settings.Playback.SubtitleBackColor);
        });

        // 「为当前的插值功能设置更多的可选项」＋「新增刷新率阈值输入框」（2026-09-10）两个新键的规矩：
        // 算法只认目录里那几档（没有「不设置」，落回装机那一档）；阈值 0 是旧文件缺键，读成装机默认 120。
        Test("规整：插值算法落回装机那档，刷新率阈值 0 读成装机默认", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            settings.Video.Tscale = "我随手写的";
            settings.Video.HighRefreshRateLimitHz = 0;

            SettingsMigration.Normalize(settings);

            Assert.Equal("oversample", settings.Video.Tscale,
                "插值开着时每次都点名算法，空串或认不出的值会让 mpv 和设置页各说各话，所以落回第一档");
            Assert.Equal(120, settings.Video.HighRefreshRateLimitHz,
                "0 是旧文件缺键 —— 这个键 2026-09-10 才有，缺键升级的人行为一个数都不许变，不能读成下限 24");

            settings.Video.Tscale = "bicubic";
            settings.Video.HighRefreshRateLimitHz = 99999;
            SettingsMigration.Normalize(settings);
            Assert.Equal("bicubic", settings.Video.Tscale, "目录里有的值原样留着");
            Assert.Equal(1000, settings.Video.HighRefreshRateLimitHz, "越界夹回上限");
        });

        Test("规整：认不出来的着色器档位 id 退回「自动」，认不出来的显卡档退回低档", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            settings.Shaders.ManualGroup = "我自己起的名字";
            settings.Shaders.Gpu = (Momoka.Mpv.GpuTier)99;

            SettingsMigration.Normalize(settings);

            Assert.Equal("", settings.Shaders.ManualGroup, "退回「自动」而不是退回「不上着色器」——后者屏上很难看出来");
            Assert.Equal(Momoka.Mpv.GpuTier.Low, settings.Shaders.Gpu, "认不出来的数字就是「没人选过」，那就用最省的那一列");

            settings.Shaders.ManualGroup = "anime-large";
            SettingsMigration.Normalize(settings);
            Assert.Equal("anime-large", settings.Shaders.ManualGroup, "表里有的 id 要原样留着");
        });

        // 截图画质（2026-10-11 用户令「参考文档新增自定义选项」）。存储端与下发端（MpvBaseline.ScreenshotOptions）
        // 是同一套常量：手改设置文件写出的越界值在两条路上都到不了 mpv —— 外置 mpv.exe 对越界值是拒绝起播，不是忽略。
        Test("规整：截图格式认不出回预设默认，质量与压缩夹回 mpv 的范围", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            settings.Mpv.ScreenshotFormat = "WEBP";
            settings.Mpv.ScreenshotWebpQuality = 200;
            settings.Mpv.ScreenshotWebpCompression = 9;

            SettingsMigration.Normalize(settings);

            Assert.Equal("webp", settings.Mpv.ScreenshotFormat, "大小写变体归一回 mpv 的拼写");
            Assert.Equal(100, settings.Mpv.ScreenshotWebpQuality, "质量夹回上限");
            Assert.Equal(6, settings.Mpv.ScreenshotWebpCompression, "压缩夹回上限");

            settings.Mpv.ScreenshotFormat = "bmp";
            SettingsMigration.Normalize(settings);
            Assert.Equal("png", settings.Mpv.ScreenshotFormat, "认不出的格式回装机默认（png，用户令「默认要用png」），不是 mpv 出厂的 jpg");

            settings.Mpv.ScreenshotFormat = "jxl";
            settings.Mpv.ScreenshotWebpQuality = 85;
            settings.Mpv.ScreenshotWebpCompression = 4;
            settings.Mpv.ScreenshotJpegQuality = 200;
            SettingsMigration.Normalize(settings);
            Assert.Equal("png", settings.Mpv.ScreenshotFormat,
                "jxl 已从候选删掉（用户令 2026-10-11「另外两个删掉」），存过的值归回装机默认");
            Assert.Equal(85, settings.Mpv.ScreenshotWebpQuality, "范围内的值一个不动");
            Assert.Equal(100, settings.Mpv.ScreenshotJpegQuality, "JPG 质量夹回上限");

            settings.Mpv.ScreenshotFormat = "jpg";
            SettingsMigration.Normalize(settings);
            Assert.Equal("jpg", settings.Mpv.ScreenshotFormat, "目录里有的值原样留着");
        });

        // 媒体源排序（2026-09-24「媒体源排序 默认/新入库在前」）。装机默认「新入库在前」—— 那是同一天
        // 「把最新入库的排前面」的原始要求，「默认」那档是给他留的回头路。枚举存整数，和评分来源、跳过片头
        // 片尾一条规矩：手改的文件留下认不出来的数字，拨回装机默认，别让那颗下拉不知道显示什么。
        Test("规整：媒体源排序装机默认「新入库在前」，认不出来的值拨回去，选过的「默认」不动", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            Assert.Equal(Emby.MediaSourceOrder.NewestFirst, settings.Playback.MediaSourceOrder,
                "装机默认就是当天那条原始要求");

            settings.Playback.MediaSourceOrder = (Emby.MediaSourceOrder)99;
            SettingsMigration.Normalize(settings);
            Assert.Equal(Emby.MediaSourceOrder.NewestFirst, settings.Playback.MediaSourceOrder,
                "认不出来的数字就是「没人选过」");

            settings.Playback.MediaSourceOrder = Emby.MediaSourceOrder.Default;
            SettingsMigration.Normalize(settings);
            Assert.Equal(Emby.MediaSourceOrder.Default, settings.Playback.MediaSourceOrder, "选过的档要留着");

            // 旧版本升上来的文件根本没有这个键：反序列化落到属性初始值上，还是「新入库在前」。
            var upgraded = SettingsMigration.FromJson(
                "{ \"SchemaVersion\":" + AppSettings.CurrentSchemaVersion + " }", Protector);
            Assert.Equal(Emby.MediaSourceOrder.NewestFirst, upgraded.Playback.MediaSourceOrder);
        });

        Test("迁移：v6 那四个配置组名和两个阈值不再写回文件，而「所有视频默认启用」跟着走", () =>
        {
            // 属性没了，反序列化器碰到没处放的键本来就不出声 —— 这一条钉的是「真的不出声」，
            // 以及那一个有后继的开关（所有视频默认启用 → 启用着色器）在升级时不会被悄悄打开。
            const string v6 = """
            {
              "SchemaVersion": 6,
              "Shaders": {
                "ApplyToAllVideos": false,
                "DefaultProfile": "2K-iGPU",
                "AnimeProfile": "2K-iGPU-Anime",
                "HighResProfile": "2K-iGPU-Light",
                "HighResThresholdHeight": 1600,
                "LowResProfile": "2K-iGPU",
                "LowResThresholdHeight": 720
              }
            }
            """;

            var loaded = SettingsMigration.FromJson(v6, Protector);
            Assert.Equal(AppSettings.CurrentSchemaVersion, loaded.SchemaVersion);
            Assert.False(loaded.Shaders.Enabled, "他关掉过着色器，升级不能替他打开");
            Assert.Equal("", loaded.Shaders.ManualGroup, "旧文件里没有手动指定这一项");
            Assert.Equal(Momoka.Mpv.GpuTier.Low, loaded.Shaders.Gpu);

            var written = JsonSerializer.Serialize(loaded, SettingsSerializer.WriteOptions);
            foreach (var gone in new[]
            {
                "\"ApplyToAllVideos\"", "\"DefaultProfile\"", "\"AnimeProfile\"",
                "\"HighResProfile\"", "\"LowResProfile\"", "ThresholdHeight"
            })
            {
                Assert.DoesNotContain(gone, written, $"{gone} 已经没有属性了，不该再出现在写回去的文件里");
            }
        });

        Test("迁移：v6 里没关过着色器的文件升上来照旧是开着的", () =>
        {
            // 装机默认 2026-09-05 从「开」改成了「关」，所以这一条从「什么都不用做」变成了真有一手要做：
            // v6 那个开关是开的就得照抄成开，不然升级会替他关掉一件他当年打开的东西。
            var loaded = SettingsMigration.FromJson("""{ "SchemaVersion": 6, "Shaders": { "ApplyToAllVideos": true } }""", Protector);
            Assert.True(loaded.Shaders.Enabled);

            // 而 v6 之后的文件里这个键本来就存着，所以照文件说的算，不受新默认影响。
            var stored = SettingsMigration.FromJson("""{ "SchemaVersion": 7, "Shaders": { "Enabled": true } }""", Protector);
            Assert.True(stored.Shaders.Enabled, "存过「开」的人不该被新的装机默认关掉");
        });

        Test("迁移：文件里存着删掉的画质预设 HQ，读回来退成 default", () =>
        {
            // HQ 2026-09-04 删掉了（它是用户 mpv.conf 里手抄的段名，mpv 自己并不认识这个 profile）。存着它的文件
            // 不能坏，也不能把这个名字留在文件里 —— 校验退不回出厂值的话，下一次启动就是 profile=HQ 交给 mpv，
            // 而 mpv 碰到不认识的 profile 名会直接退出、一个字节都不播。
            var loaded = SettingsMigration.FromJson("""{ "SchemaVersion": 7, "Video": { "QualityPreset": "HQ" } }""", Protector);

            Assert.Equal("default", loaded.Video.QualityPreset, "认不出来的预设名要退回出厂那一项");
            Assert.DoesNotContain("\"HQ\"", JsonSerializer.Serialize(loaded, SettingsSerializer.WriteOptions),
                "退回去之后写回文件里也不该再留着这个名字");
        });

        Test("迁移：v7 之前的图形接口挪到 vulkan，opengl 那种自己选过的不动", () =>
        {
            // 2026-09-04 实测：同一条 ArtCNN_C4F16 + CfL 的链，1080p 放到 2560×1440，只换图形接口 —— vulkan
            // 45 fps、d3d11 8.7 fps，而 24fps 的片子要 24。「自动挑选」在 Windows 上就是 d3d11，所以两个都要挪；
            // 这两个值都不是有人特意选的，它们是当年装机带的。
            Assert.Equal("vulkan",
                SettingsMigration.FromJson("""{ "SchemaVersion": 7, "Video": { "GpuApi": "d3d11" } }""", Protector).Video.GpuApi);
            Assert.Equal("vulkan",
                SettingsMigration.FromJson("""{ "SchemaVersion": 7, "Video": { "GpuApi": "" } }""", Protector).Video.GpuApi,
                "「自动挑选」在 Windows 上落的就是 d3d11");
            Assert.Equal("vulkan",
                SettingsMigration.FromJson("""{ "SchemaVersion": 7 }""", Protector).Video.GpuApi,
                "整个 Video 段都没有的文件，读出来是装机默认，也该是 vulkan");

            Assert.Equal("opengl",
                SettingsMigration.FromJson("""{ "SchemaVersion": 7, "Video": { "GpuApi": "opengl" } }""", Protector).Video.GpuApi,
                "没人会因为装机默认落到 opengl —— 写着它就是有人选的");

            Assert.Equal("vulkan", new AppSettings().Video.GpuApi, "装机默认");
            Assert.Equal("vulkan", Mpv.MpvRenderCheck.PreferredApi, "迁移和装机默认读的是同一个常量");
        });

        Test("迁移：v9 把「高帧率或高刷新率时使用音频同步」拨回开，v9 之后关掉的不动", () =>
        {
            // 这个开关到 v8 只管「高帧率片源」，2026-09-04 长出了第二半 ——「屏幕超过 120Hz」。所以 v9 以前存下来的
            // 一个「关」，是拿一句关于帧率的回答当成了关于屏幕的回答。这台机器上它正好把唯一那条实测能把 144Hz
            // 屏上显卡占用砍一半的规则（24.7% 对 50.1%）挡在门外，而且一个字都不会说 —— 日志只在规则真出手时才写。
            // 和上面 v8 挪图形接口是同一个判断：一个值不是有人为它现在的含义选的，那就不是偏好。
            Assert.True(
                SettingsMigration.FromJson(
                    """{ "SchemaVersion": 8, "Video": { "HighFrameRateAudioSync": false } }""", Protector)
                    .Video.HighFrameRateAudioSync,
                "v8 的文件里那个「关」是关于帧率的，不能当成关于屏幕的");

            Assert.True(
                SettingsMigration.FromJson("""{ "SchemaVersion": 6 }""", Protector).Video.HighFrameRateAudioSync,
                "更老的文件同样，而且它本来就是开着的");

            // 只搬一次。v9 起设置页那一行的名字和说明把两半都写出来了，所以从这里往后关掉它是真的选择。
            Assert.False(
                SettingsMigration.FromJson(
                    $$"""{ "SchemaVersion": {{AppSettings.CurrentSchemaVersion}}, "Video": { "HighFrameRateAudioSync": false } }""",
                    Protector)
                    .Video.HighFrameRateAudioSync,
                "v9 之后关掉的是他自己的决定，迁移不许再碰");

            Assert.True(new AppSettings().Video.HighFrameRateAudioSync, "装机默认是开着的");
        });

        Test("规整：字幕外观的数值范围", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            settings.Playback.SubtitleBackOpacity = 400;
            settings.Playback.SubtitleFontSize = 5;
            settings.Playback.SubtitleScalePercent = 9000;

            SettingsMigration.Normalize(settings);

            Assert.Equal(100, settings.Playback.SubtitleBackOpacity);
            Assert.Equal(16, settings.Playback.SubtitleFontSize);
            Assert.Equal(PlaybackSettings.MaximumSubtitleScale, settings.Playback.SubtitleScalePercent);

            settings.Playback.SubtitleFontSize = 0;
            SettingsMigration.Normalize(settings);
            Assert.Equal(0, settings.Playback.SubtitleFontSize, "0 是「用 mpv 自己的默认字号」，不能被夹成 16");

            // 设置页那一行和这里必须是同一条规则：以前只有这儿夹，于是屏上填 5 这一次播放就是 5，
            // 下次启动才变成 16 —— 用户看见的那个值既没留下也没被拒绝。
            Assert.Equal(16, PlaybackSettings.ClampFontSize(5), "行里输的数走的是同一条规则");
            Assert.Equal(0, PlaybackSettings.ClampFontSize(0));
            Assert.Equal(0, PlaybackSettings.ClampFontSize(-8), "负数也当「不指定」");
            Assert.Equal(PlaybackSettings.MaximumSubtitleFontSize, PlaybackSettings.ClampFontSize(9999));
            Assert.Equal(72, PlaybackSettings.ClampFontSize(72));
        });

        Test("迁移：v11 把写死的 gb18030 字幕编码改回自动识别", () =>
        {
            // 那个值是装机默认，不是谁挑的，而它把 mpv 的自动识别关掉了：Big5 的繁体字幕会被按 GB18030
            // 读成乱码（2026-09-05 渲图对比过，简体 GBK 那一半两种读法逐字节相同）。所以这一步跟 v8 的
            // 图形接口、v9 的音频同步同一个道理 —— 没人选过的值不算偏好。
            var upgraded = SettingsMigration.FromJson(
                """{"SchemaVersion":10,"Playback":{"SubtitleCodepage":"gb18030"}}""", Protector);
            Assert.Equal("", upgraded.Playback.SubtitleCodepage);

            // 自己挑的编码不许动 —— 自动识别也会认错，那一档就是给这种情况留的。
            var chosen = SettingsMigration.FromJson(
                """{"SchemaVersion":10,"Playback":{"SubtitleCodepage":"big5"}}""", Protector);
            Assert.Equal("big5", chosen.Playback.SubtitleCodepage);

            // v11 之后再填回 gb18030 就是他的决定，迁移不许再碰。
            var deliberate = SettingsMigration.FromJson(
                "{\"SchemaVersion\":" + AppSettings.CurrentSchemaVersion
                    + ",\"Playback\":{\"SubtitleCodepage\":\"gb18030\"}}",
                Protector);
            Assert.Equal("gb18030", deliberate.Playback.SubtitleCodepage);

            Assert.Equal("", new PlaybackSettings().SubtitleCodepage, "装机默认是自动识别");
        });

        Test("迁移：旧文件里的「无背景」不再画出底板", () =>
        {
            // 「无背景」以前是一个全透明的黑色，靠把阴影也一起弄没来表达「没有底板」。它不是颜色，Rgb
            // 不认，于是 v13 的「不是颜色就换出厂黑」把它一起接了过去；底板样式那一行照样关着 ——
            // 屏上还是没有底板，变的只是阴影的颜色从此钉在黑色上（mpv 自己的阴影本来就是黑的）。
            var carried = SettingsMigration.FromJson(
                """{"SchemaVersion":10,"Playback":{"SubtitleBackColor":"none"}}""", Protector);

            Assert.Equal("#000000", carried.Playback.SubtitleBackColor);
            Assert.Equal("", carried.Playback.SubtitleBackStyle);
        });

        Test("迁移：默认字体最终落在微软雅黑 UI 半粗（v14 雅黑、v17 Noto、v18 回雅黑、v19 又改半粗）", () =>
        {
            // 一路的出厂默认：v14 雅黑 →v17 Noto →v18 雅黑 →v19「默认设雅黑UI半粗 + 删掉方正 ttf」
            // （2026-09-22）。这些断言读的是整条链的终点：存着任何一代旧出厂默认（方正 / 雅黑 / Noto / 空）
            // 都算「没挑过」，一路跟到 v19 的雅黑 UI 半粗；自己挑的字体（思源黑体）一步都不动。
            var v12default = SettingsMigration.FromJson(
                """{"SchemaVersion":13,"Playback":{"SubtitleFontFamily":"方正中等线简体"}}""", Protector);
            Assert.Equal("Microsoft YaHei UI Semibold", v12default.Playback.SubtitleFontFamily);

            var alias = SettingsMigration.FromJson(
                """{"SchemaVersion":13,"Playback":{"SubtitleFontFamily":"FZZhongDengXian-Z07S"}}""", Protector);
            Assert.Equal("Microsoft YaHei UI Semibold", alias.Playback.SubtitleFontFamily, "英文族名是同一家族，一样跟到新默认");

            var v11 = SettingsMigration.FromJson(
                """{"SchemaVersion":11,"Playback":{"SubtitleFontFamily":"Microsoft YaHei"}}""", Protector);
            Assert.Equal("Microsoft YaHei UI Semibold", v11.Playback.SubtitleFontFamily);

            var macish = SettingsMigration.FromJson(
                """{"SchemaVersion":11,"Playback":{"SubtitleFontFamily":".Heiti J"}}""", Protector);
            Assert.Equal("Microsoft YaHei UI Semibold", macish.Playback.SubtitleFontFamily);

            var picked = SettingsMigration.FromJson(
                """{"SchemaVersion":13,"Playback":{"SubtitleFontFamily":"思源黑体 CN"}}""", Protector);
            Assert.Equal("思源黑体 CN", picked.Playback.SubtitleFontFamily, "自己挑的字体不是装机默认，不许动");

            var empty = SettingsMigration.FromJson(
                """{"SchemaVersion":13,"Playback":{"SubtitleFontFamily":""}}""", Protector);
            Assert.Equal("Microsoft YaHei UI Semibold", empty.Playback.SubtitleFontFamily, "空值走兜底族名，兜底族名就是新默认");
        });

        Test("迁移：字幕字体保留 v12 与 v19 起的同名选择，旧字体路径按原顺序解析", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var directory = temp.FullName;
                var paths = new AppPaths(directory);
                foreach (var (version, family, expected) in new[]
                {
                    (11, " .HEITI J ", FontFamilies.Default),
                    (12, " .HEITI J ", ".HEITI J"),
                    (18, " fzzhongdengxian-z07s ", FontFamilies.Default),
                    (19, " fzzhongdengxian-z07s ", "fzzhongdengxian-z07s"),
                    (18, "Noto Sans CJK SC", FontFamilies.Default),
                    (19, "Noto Sans CJK SC", "Noto Sans CJK SC"),
                    (18, "msyh.ttc", "Microsoft YaHei")
                })
                {
                    File.WriteAllText(paths.SettingsFile, JsonSerializer.Serialize(new
                    {
                        SchemaVersion = version,
                        Playback = new { SubtitleFontFamily = family }
                    }));
                    var store = new SettingsStore(paths, Protector);
                    // 严格读取主文件，避免前一组留下的新版备份或默认字体掩盖迁移失败。
                    var settings = store.LoadStrict();
                    Assert.Equal(expected, settings.Playback.SubtitleFontFamily, $"v{version} {family}");
                    store.Save(settings);
                    var restored = new SettingsStore(paths, Protector).LoadStrict();
                    Assert.Equal(expected, restored.Playback.SubtitleFontFamily, $"保存重读 v{version} {family}");
                }
            }
        });

        Test("迁移：v19 默认改微软雅黑 UI 半粗、方正带走；v20 字重退回加粗开关", () =>
        {
            // v18「不要放字体进去，默认就用雅黑」；v19「默认设雅黑UI半粗 + 删掉方正 ttf」（2026-09-22）。
            // 这些跑到当前版本（19），所以终点是雅黑 UI 半粗。v17 的 Noto、旧出厂雅黑、空值都算「没挑过」，
            // 跟到新默认。方正在 v19 之前是「自带可选、真选择不动」，v19 把它从自带目录删了 —— 于是和 v18
            // 处理 Noto 同一条理：不再随程序走的字体留着只会画成 libass 的兜底，索性带到新默认。别的字体
            // （思源黑体之类真选择）不动。
            var fromNoto = SettingsMigration.FromJson(
                """{"SchemaVersion":17,"Playback":{"SubtitleFontFamily":"Noto Sans CJK SC"}}""", Protector);
            Assert.Equal("Microsoft YaHei UI Semibold", fromNoto.Playback.SubtitleFontFamily, "v17 的 Noto（已不打包）跟到新默认");

            var empty = SettingsMigration.FromJson(
                """{"SchemaVersion":17,"Playback":{"SubtitleFontFamily":""}}""", Protector);
            Assert.Equal("Microsoft YaHei UI Semibold", empty.Playback.SubtitleFontFamily, "空值走兜底族名");

            var deliberateYahei = SettingsMigration.FromJson(
                """{"SchemaVersion":17,"Playback":{"SubtitleFontFamily":"Microsoft YaHei"}}""", Protector);
            Assert.Equal("Microsoft YaHei UI Semibold", deliberateYahei.Playback.SubtitleFontFamily, "旧出厂雅黑算没挑过，跟到新默认");

            var deliberateFangzheng = SettingsMigration.FromJson(
                """{"SchemaVersion":17,"Playback":{"SubtitleFontFamily":"方正中等线简体"}}""", Protector);
            Assert.Equal("Microsoft YaHei UI Semibold", deliberateFangzheng.Playback.SubtitleFontFamily,
                "方正 v19 起不再打包，和 v18 的 Noto 同理带到新默认");

            // 加粗（一个 bool）。只有 v13+ 存下的「加粗=开」是真决定（v13 把旧出厂的开强制关，此后的开才
            // 算数）→ 留开；其余、含 v13 之前，一律关。v18 那一步定，v20 之后仍是这个 bool。
            var reallyBold = SettingsMigration.FromJson(
                """{"SchemaVersion":16,"Playback":{"SubtitleBold":true}}""", Protector);
            Assert.True(reallyBold.Playback.SubtitleBold, "v13+ 存下的加粗是真决定，留开");

            var notBold = SettingsMigration.FromJson(
                """{"SchemaVersion":16,"Playback":{"SubtitleBold":false}}""", Protector);
            Assert.False(notBold.Playback.SubtitleBold);

            var preV13Bold = SettingsMigration.FromJson(
                """{"SchemaVersion":12,"Playback":{"SubtitleBold":true}}""", Protector);
            Assert.False(preV13Bold.Playback.SubtitleBold, "v13 之前加粗不是选择，落到关");

            // v18/v19 存的是三档字重的整数，v20 按它折算：粗（≥550）→ 开，常规/细 → 关。
            var weightBold = SettingsMigration.FromJson(
                """{"SchemaVersion":19,"Playback":{"SubtitleFontWeight":700}}""", Protector);
            Assert.True(weightBold.Playback.SubtitleBold, "旧的「粗」这一档折成加粗开");

            var weightRegular = SettingsMigration.FromJson(
                """{"SchemaVersion":19,"Playback":{"SubtitleFontWeight":400}}""", Protector);
            Assert.False(weightRegular.Playback.SubtitleBold, "旧的「常规」折成不加粗");

            var weightLight = SettingsMigration.FromJson(
                """{"SchemaVersion":18,"Playback":{"SubtitleFontWeight":300}}""", Protector);
            Assert.False(weightLight.Playback.SubtitleBold, "旧的「细」折成不加粗");

            // 当前版本的文件不再跑 v20 步，加粗照存值来。
            var deliberateBold = SettingsMigration.FromJson(
                "{\"SchemaVersion\":" + AppSettings.CurrentSchemaVersion
                    + ",\"Playback\":{\"SubtitleBold\":true}}",
                Protector);
            Assert.True(deliberateBold.Playback.SubtitleBold);

            Assert.Equal("Microsoft YaHei UI Semibold", new PlaybackSettings().SubtitleFontFamily, "装机默认是系统自带的雅黑 UI 半粗");
            Assert.Equal("Microsoft YaHei UI Semibold", FontFamilies.Default, "兜底族名也是它：每台 Windows 都有");
            Assert.False(new PlaybackSettings().SubtitleBold, "装机默认不加粗");
        });

        Test("描边大小、阴影：从固定几档改成自由数字输入", () =>
        {
            // 「这个不用弄成固定的选项，改成输入数字」（2026-09-06）。不在旧档位里的数字现在是合法值；
            // 逗号当小数点；范围外的拉回 0–10（mpv.exe 拿到范围外的选项值是拒启动，上限不能松，跟字号
            // 那行「填更小的会被抬上来」一条规矩）；不是数的退回「不设置」，和颜色那三行同一条规矩。
            // 这些走的是 Normalize，每次加载都过一遍，不用版本号。
            var free = SettingsMigration.FromJson(
                """{"SchemaVersion":14,"Playback":{"SubtitleBorderSize":"0.75","SubtitleShadowOffset":"2"}}""", Protector);
            Assert.Equal("0.75", free.Playback.SubtitleBorderSize, "不在旧档位里的数字现在是合法值");
            Assert.Equal("2", free.Playback.SubtitleShadowOffset);

            var comma = SettingsMigration.FromJson(
                """{"SchemaVersion":14,"Playback":{"SubtitleBorderSize":"1,5"}}""", Protector);
            Assert.Equal("1.5", comma.Playback.SubtitleBorderSize, "逗号当小数点收下");

            var clamped = SettingsMigration.FromJson(
                """{"SchemaVersion":14,"Playback":{"SubtitleBorderSize":"-1","SubtitleShadowOffset":"11"}}""", Protector);
            Assert.Equal("0", clamped.Playback.SubtitleBorderSize, "负的拉回下限，正好是「无描边」");
            Assert.Equal("10", clamped.Playback.SubtitleShadowOffset, "超出上限的拉回 10 —— mpv.exe 拿到范围外的值是拒启动");

            var junk = SettingsMigration.FromJson(
                """{"SchemaVersion":14,"Playback":{"SubtitleBorderSize":"abc"}}""", Protector);
            Assert.Equal("", junk.Playback.SubtitleBorderSize, "不是数的退回「不设置」，mpv 自己的 1.65 接手");
        });

        Test("迁移：v13 把出厂底板颜色钉成黑色", () =>
        {
            // 「把默认字幕样式设置为…」（2026-09-06）。底板颜色旧出厂是「不设置」（从来没人挑过颜色），
            // v13 带上黑色；自己挑过的一律不动。（加粗那一半的迁移见「v19…v20」那条测试。）
            var upgraded = SettingsMigration.FromJson(
                """{"SchemaVersion":12,"Playback":{"SubtitleBackColor":""}}""", Protector);
            Assert.Equal("#000000", upgraded.Playback.SubtitleBackColor, "存着「不设置」就是没挑过颜色，带上新出厂的黑");

            var untouched = SettingsMigration.FromJson(
                """{"SchemaVersion":12,"Playback":{"SubtitleBackColor":"#ff0000"}}""", Protector);
            Assert.Equal("#FF0000", untouched.Playback.SubtitleBackColor, "自己挑的颜色不动，只统一大小写");

            var deliberate = SettingsMigration.FromJson(
                "{\"SchemaVersion\":" + AppSettings.CurrentSchemaVersion
                    + ",\"Playback\":{\"SubtitleBackColor\":\"\"}}",
                Protector);
            Assert.Equal("", deliberate.Playback.SubtitleBackColor, "v13 之后清回「不设置」是他的决定");

            Assert.Equal("#000000", new PlaybackSettings().SubtitleBackColor, "装机底板颜色是黑色");
        });

        Test("迁移：三行字幕颜色认一切合法的 HTML 颜色代码，不再限于旧色板", () =>
        {
            // 从前颜色是六个预设里选一个，迁移把不在色板上的值全数扔掉。拾色器进了门之后那一半就是
            // 错的：用户挑的任何 #RRGGBB 都得原样过迁移，只有真的不是颜色的才退回「不设置」。
            var carried = SettingsMigration.FromJson(
                """
                {"SchemaVersion":11,"Playback":{
                  "SubtitleColor":"#ac5d5d",
                  "SubtitleBorderColor":"#123ABC",
                  "SubtitleBackColor":"#ffffff"}}
                """, Protector);

            Assert.Equal("#AC5D5D", carried.Playback.SubtitleColor, "写出去统一大写，文件里是哪一种写法无关紧要");
            Assert.Equal("#123ABC", carried.Playback.SubtitleBorderColor);
            Assert.Equal("#FFFFFF", carried.Playback.SubtitleBackColor);

            var junk = SettingsMigration.FromJson(
                """{"SchemaVersion":11,"Playback":{"SubtitleColor":"黄色","SubtitleBorderColor":"#12345"}}""", Protector);
            Assert.Equal("", junk.Playback.SubtitleColor, "不是颜色的值退到「不设置」");
            Assert.Equal("", junk.Playback.SubtitleBorderColor, "位数不够的也一样");
        });

        Test("迁移 v16：左右键的跨度从 10 改成 5，只翻两行都还停在旧默认的那份文件", () =>
        {
            // 「新增键盘上的左和右设置为播放进度快退五秒和快进五秒」（2026-09-20）。10 是 v15 的装机默认，
            // 而且这两行从来是一起动的 —— 所以「两行都还是 10」＝ 没人挑过，可以翻；只动过其中一行的是他
            // 自己的决定，一律不碰。
            var untouched = SettingsMigration.FromJson(
                """{"SchemaVersion":15,"Playback":{"SeekForwardSeconds":10,"SeekBackwardSeconds":10}}""", Protector);
            Assert.Equal(5, untouched.Playback.SeekForwardSeconds);
            Assert.Equal(5, untouched.Playback.SeekBackwardSeconds);

            var chosen = SettingsMigration.FromJson(
                """{"SchemaVersion":15,"Playback":{"SeekForwardSeconds":15,"SeekBackwardSeconds":10}}""", Protector);
            Assert.Equal(15, chosen.Playback.SeekForwardSeconds, "动过的那一行是他的决定，迁移不许碰");
            Assert.Equal(10, chosen.Playback.SeekBackwardSeconds, "两行不一致就不是「没人挑过」，这一份整个不动");

            // 大步那对是 v16 新加的字段，v15 的文件里根本没有这两个键：落到装机默认 30，和任何新字段一样，
            // 不需要为它写一行迁移。
            Assert.Equal(30, untouched.Playback.SeekForwardLongSeconds);
            Assert.Equal(30, untouched.Playback.SeekBackwardLongSeconds);
            Assert.Equal(AppSettings.CurrentSchemaVersion, untouched.SchemaVersion);
            Assert.Equal(30, SettingsMigration.FromJson("""{"SchemaVersion":15}""", Protector)
                .Playback.SeekForwardLongSeconds, "老文件没有这两个键时走属性的初始值");
            Assert.Equal(30, new PlaybackSettings().SeekForwardLongSeconds, "装机默认就是 30");
            Assert.Equal(5, new PlaybackSettings().SeekForwardSeconds, "装机默认就是 5");
        });

        Test("规整：跨度与音频延迟被夹回范围", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            settings.Playback.SeekForwardSeconds = 0;
            settings.Playback.SeekBackwardSeconds = 9000;
            settings.Playback.SeekForwardLongSeconds = 0;
            settings.Playback.SeekBackwardLongSeconds = 9000;
            // 长按倍率（2026-11-24）：快退、快进各一格，2～10，越界的两头都夹回来。
            settings.Playback.SeekBackwardHoldMultiplier = 1;
            settings.Playback.SeekForwardHoldMultiplier = 99;
            settings.Playback.ResumeRewindSeconds = -5;
            settings.Audio.DelayMilliseconds = 99999;

            SettingsMigration.Normalize(settings);

            Assert.Equal(1, settings.Playback.SeekForwardSeconds);
            Assert.Equal(600, settings.Playback.SeekBackwardSeconds);
            Assert.Equal(1, settings.Playback.SeekForwardLongSeconds);
            Assert.Equal(600, settings.Playback.SeekBackwardLongSeconds);
            Assert.Equal(2, settings.Playback.SeekBackwardHoldMultiplier, "低于下限夹回 2 倍");
            Assert.Equal(10, settings.Playback.SeekForwardHoldMultiplier);
            Assert.Equal(2, new PlaybackSettings().SeekBackwardHoldMultiplier, "快退装机默认就是 2 倍");
            Assert.Equal(2, new PlaybackSettings().SeekForwardHoldMultiplier, "快进装机默认就是 2 倍");
            Assert.Equal(0, settings.Playback.ResumeRewindSeconds);
            Assert.Equal(5000, settings.Audio.DelayMilliseconds);
        });

        // v29 把「网络缓冲（MB）」一行拆成内网、外网两组（大小 + 时长）。0 是那一行的出厂值、不是选择，
        // 手改出来的越界值读盘时夹回范围 —— 设置页上不存在 0，屏上永远读得到一个真的数。
        Test("规整：缓冲两组四个数夹回范围，0 不是「跟随默认」", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            settings.Buffer.LanMegabytes = 0;
            settings.Buffer.LanSeconds = -3;
            settings.Buffer.WanMegabytes = 99999;
            settings.Buffer.WanSeconds = 99999;

            SettingsMigration.Normalize(settings);

            Assert.Equal(BufferSettings.MinimumMegabytes, settings.Buffer.LanMegabytes);
            Assert.Equal(BufferSettings.MinimumSeconds, settings.Buffer.LanSeconds);
            Assert.Equal(BufferSettings.MaximumMegabytes, settings.Buffer.WanMegabytes);
            Assert.Equal(BufferSettings.MaximumSeconds, settings.Buffer.WanSeconds);
        });

        Test("迁移：旧的网络缓冲（MB）照抄到内网与外网两组，0 走装机默认", () =>
        {
            var carried = SettingsMigration.FromJson(
                """{"SchemaVersion":28,"Video":{"NetworkCacheMegabytes":200}}""", Protector);
            Assert.Equal(200, carried.Buffer.LanMegabytes, "用户当年手调的那个量级要原样保留");
            Assert.Equal(200, carried.Buffer.WanMegabytes);
            Assert.Equal(BufferSettings.DefaultSeconds, carried.Buffer.LanSeconds, "旧文件没有时长这一项，走装机默认");
            Assert.Equal(BufferSettings.DefaultSeconds, carried.Buffer.WanSeconds);

            var untouched = SettingsMigration.FromJson(
                """{"SchemaVersion":28,"Video":{"NetworkCacheMegabytes":0}}""", Protector);
            Assert.Equal(BufferSettings.DefaultMegabytes, untouched.Buffer.LanMegabytes, "0 是没填过，不是选择");
            Assert.Equal(BufferSettings.DefaultMegabytes, untouched.Buffer.WanMegabytes);

            var missing = SettingsMigration.FromJson("""{"SchemaVersion":28}""", Protector);
            Assert.Equal(BufferSettings.DefaultMegabytes, missing.Buffer.LanMegabytes);
            Assert.Equal(BufferSettings.DefaultSeconds, missing.Buffer.WanSeconds);

            // 越界的手改值也走同一道夹取：mpv 对超范围的值是拒绝起播，不是忽略。
            var silly = SettingsMigration.FromJson(
                """{"SchemaVersion":28,"Video":{"NetworkCacheMegabytes":99999}}""", Protector);
            Assert.Equal(BufferSettings.MaximumMegabytes, silly.Buffer.LanMegabytes);
        });

        // 缓冲是设置页上的四行，和别的偏好一样：备份要带上，恢复默认要拨回装机值。漏了这一组，
        // 新设置就会悄悄不在备份里、恢复默认也动不了它 —— SettingsPreferences 的类注释提醒的正是这种漏。
        Test("偏好：缓冲两组跟着备份与恢复默认走", () =>
        {
            var live = new AppSettings();
            live.Buffer.LanMegabytes = 512;
            live.Buffer.LanSeconds = 60;
            live.Buffer.WanMegabytes = 1024;
            live.Buffer.WanSeconds = 120;

            var backup = SettingsPreferences.ToBackupDocument(live);
            Assert.Equal(512, backup.Buffer.LanMegabytes);
            Assert.Equal(1024, backup.Buffer.WanMegabytes);
            Assert.Equal(120, backup.Buffer.WanSeconds);

            SettingsPreferences.Apply(live, new AppSettings());
            Assert.Equal(BufferSettings.DefaultMegabytes, live.Buffer.LanMegabytes);
            Assert.Equal(BufferSettings.DefaultSeconds, live.Buffer.LanSeconds);
            Assert.Equal(BufferSettings.DefaultMegabytes, live.Buffer.WanMegabytes);
            Assert.Equal(BufferSettings.DefaultSeconds, live.Buffer.WanSeconds);
        });

        Test("规整：音量默认 100，越界夹回 0–130", () =>
        {
            Assert.Equal(100, SettingsMigration.NewDefaults().Audio.Volume, "没人调过音量就是满的");

            // 天花板是 AudioSettings.MaxVolume（130，mpv 自己的 volume-max 默认值），不是这里写死的一个数 ——
            // 这一条正是「六处必须一致」里的一处。
            var loud = SettingsMigration.NewDefaults();
            loud.Audio.Volume = 400;
            SettingsMigration.Normalize(loud);
            Assert.Equal(AudioSettings.MaxVolume, loud.Audio.Volume);

            var boosted = SettingsMigration.NewDefaults();
            boosted.Audio.Volume = 130;
            SettingsMigration.Normalize(boosted);
            Assert.Equal(130, boosted.Audio.Volume, "130 在范围之内，不许被夹回 100");

            var negative = SettingsMigration.NewDefaults();
            negative.Audio.Volume = -20;
            SettingsMigration.Normalize(negative);
            Assert.Equal(0, negative.Audio.Volume);
        });

        Test("规整：音量均衡只收目录里那三档", () =>
        {
            // 这个值会原样变成一条 af 滤镜串交给 mpv，而 mpv 碰到认不出的滤镜会直接退出、一个字节都不播。
            var typo = SettingsMigration.NewDefaults();
            typo.Audio.VolumeNormalize = "lavfi=[definitely-not-a-filter]";
            SettingsMigration.Normalize(typo);
            Assert.Equal("", typo.Audio.VolumeNormalize, "认不出来的滤镜串要退回「不启用」");

            var kept = SettingsMigration.NewDefaults();
            kept.Audio.VolumeNormalize = MpvOutputOptions.LoudNorm;
            SettingsMigration.Normalize(kept);
            Assert.Equal(MpvOutputOptions.LoudNorm, kept.Audio.VolumeNormalize);
        });

        Test("规整：设置文件里存着的 auto 读成空串", () =>
        {
            // 0.0.1 那个版本的音频输出设备下拉里，中文的「跟随系统默认设备」下面还并排放着 mpv 自己那一项英文的
            // 「Autoselect device」，点了它存下来的是 auto。那一项现在不在下拉里了，所以留着这个值的话，这一行会
            // 走 Options 的「设置文件中的值」兜底分支，显示成「auto（设置文件中的值，这台机器上没找到）」——
            // 一句不实的话：auto 恰恰是永远找得到的那一个。
            var stored = SettingsMigration.NewDefaults();
            stored.Audio.Device = "auto";
            SettingsMigration.Normalize(stored);
            Assert.Equal("", stored.Audio.Device, "auto 就是「跟随系统默认设备」，两者只留一个写法");

            var upper = SettingsMigration.NewDefaults();
            upper.Audio.Device = "AUTO";
            SettingsMigration.Normalize(upper);
            Assert.Equal("", upper.Audio.Device);

            // 真设备名一个字都不许动 —— 它是从 mpv 那儿读来的、没人抄得对的一串东西。
            var real = SettingsMigration.NewDefaults();
            real.Audio.Device = "wasapi/{0.0.0.00000000}.{9c3d1b2e}";
            SettingsMigration.Normalize(real);
            Assert.Equal("wasapi/{0.0.0.00000000}.{9c3d1b2e}", real.Audio.Device);
        });

        Test("规整：档位表按放大倍数挑，装机默认不会把任何一档挑成摆设", () =>
        {
            // 从前这一条钉的是「低清阈值必须低于高清阈值」：两个框的范围在 720–1080 上重叠、Resolve 先判高清，
            // 于是低清阈值一顶到高清阈值上，低清配置组就成了摆设 —— 设了、看着像设了、永远不生效。两个阈值
            // 2026-09-03 连同那四个组名一起删掉了，接替它们的是放大倍数，而这一条守的还是同一件事：八个档位
            // 每一个都真的挑得到，没有一个是永远轮不到的摆设。
            var shaders = SettingsMigration.Normalize(SettingsMigration.NewDefaults()).Shaders;

            // 开关明写成开：装机默认 2026-09-05 改成了关（那一条由「着色器档位：设置里的装机默认值」钉着），
            // 而这一条问的是「开着的时候八个档位是不是都挑得到」—— 别的几项照旧是装机值，那才是这一条的意思。
            shaders.Enabled = true;

            (int SourceWidth, int SourceHeight, int OutWidth, int OutHeight, bool Animated, string Id)[] reachable =
            [
                (3840, 2160, 2560, 1440, false, "live-shrink"),
                (1920, 1080, 2560, 1440, false, "live-slight"),
                (1280, 720, 2560, 1440, false, "live-sweet"),
                (854, 480, 2560, 1440, false, "live-large"),
                (3840, 2160, 2560, 1440, true, "anime-shrink"),
                (1920, 1080, 2560, 1440, true, "anime-slight"),
                (1280, 720, 2560, 1440, true, "anime-sweet"),
                (854, 480, 2560, 1440, true, "anime-large")
            ];

            foreach (var row in reachable)
            {
                Assert.Equal(
                    row.Id,
                    shaders.Resolve(row.Animated, row.SourceWidth, row.SourceHeight, row.OutWidth, row.OutHeight).Group?.Id,
                    $"{row.SourceHeight}p 上 {row.OutHeight}p 该挑到 {row.Id}");
            }

            Assert.Equal(8, reachable.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count(), "八个档位一个不落");
        });

        Test("语言列表：mpv 的「>」写法和全角分隔符都算分隔符", () =>
        {
            // 设置页那个框以前只认半角和全角的逗号、分号。而 mpv 自己、以及本客户端 v2 的设置文件，
            // 都是用「>」写这个列表的 —— 于是「简体中文 > 中文」被当成一整个语言名存了下来，匹配不到
            // 任何轨道，框里还照样把它显示回来。
            Assert.Equal("简体中文, 中文, 繁体中文", Joined("简体中文 > 中文 > 繁体中文"));
            Assert.Equal("简体中文, 中文", Joined("简体中文＞中文"));
            Assert.Equal("日语, 英语", Joined("日语、英语"));
            Assert.Equal("日语, 英语", Joined("日语；英语"));
            Assert.Equal("日语, 英语", Joined("日语 → 英语"));

            // 写成 mpv 代码的归到目录里的名字上，重复的只留第一次出现的位置，空白项直接消失。
            Assert.Equal("简体中文, 英语", Joined("chs, eng, zh-Hans, , 英语"));

            // 目录里没有的原样留着：它会作为原始 mpv 语言代码传下去，这是指定目录外语言的唯一办法。
            Assert.Equal("hu, pl", Joined("hu, pl"));

            // 中英写法是同一门语言：出厂默认列出的四种写法归并成两个名字，别名不占优先级的位置。
            Assert.Equal("简体中文, 中文", Joined("Chinese Simplified, 简体中文, Chinese, 中文"));

            // 出厂默认（2026-09-05 定版）：简体中文在前，中文兜底。中文是 zh 家族的统称项，
            // 繁体不用单独列 —— 没有简体时它就是中文会命中的那一条。
            Assert.Equal("简体中文, 中文", string.Join(", ", SettingsMigration.NewDefaults().Playback.SubtitleLanguages));

            Assert.Equal(0, TrackLanguagePriority.ParseList("   ").Count);
            Assert.Equal(0, TrackLanguagePriority.ParseList(null).Count);

            // 设置文件里存的是已经拆好的列表，规整时走的是同一套清理。**音轨那一份也走这一套** —— 它 v10 才变成
            // 列表，而字幕那边正是在「简体中文 > 中文 被当成一个语言名」上栽过的，所以两边必须是同一段代码。
            var settings = SettingsMigration.NewDefaults();
            settings.Playback.SubtitleLanguages = ["  简体中文  ", "chs", "", "eng"];
            settings.Playback.AudioLanguages = ["日语", "jpn", "  ", "粤语"];
            SettingsMigration.Normalize(settings);
            Assert.Equal("简体中文, 英语", string.Join(", ", settings.Playback.SubtitleLanguages));
            Assert.Equal("日语, 粤语", string.Join(", ", settings.Playback.AudioLanguages),
                "音轨列表同样去重、去空白、归到目录里的名字上");

            Assert.Equal("日语, 粤语, 英语", Joined("日语 > 粤语 > 英语"),
                "音轨那一行现在也吃这种写法，而它从前一整串会被当成一个语言名");

            static string Joined(string? typed) => string.Join(", ", TrackLanguagePriority.ParseList(typed));
        });

        Test("设置：关键词规则出厂值、规整去空去重", () =>
        {
            // 字幕标题筛选出厂给「双语」「特效」两个词，都设成默认（中立、不生效）；视频文件名筛选出厂为空。
            var defaults = SettingsMigration.NewDefaults().Playback;
            Assert.Equal("双语,特效", string.Join(",", defaults.SubtitleTitleRules.Select(rule => rule.Term)));
            Assert.True(defaults.SubtitleTitleRules.All(rule => rule.State == TitlePreference.Neutral), "两个默认词都是中立");
            Assert.Equal(0, defaults.VideoFileRules.Count, "视频文件名筛选出厂为空");
            // 音轨格式筛选出厂给几条常见格式词，也都是默认（中立、不生效）——看得见能改哪些词，装机行为不变。
            Assert.Equal("Atmos,TrueHD,DTS-HD,DTS,FLAC,7.1,5.1", string.Join(",", defaults.AudioFormatRules.Select(rule => rule.Term)));
            Assert.True(defaults.AudioFormatRules.All(rule => rule.State == TitlePreference.Neutral), "格式预置词都是中立");

            // 规整：修掉两头空白、丢掉空词、同一个词只留第一条（大小写不敏感保留先出现的态度），认不出的态度落回默认。
            // 字幕标题、视频文件名两张表走同一段清理（CleanKeywordRules）。
            var settings = SettingsMigration.NewDefaults();
            settings.Playback.SubtitleTitleRules =
            [
                new("  双语  ", TitlePreference.Exclude),
                new("", TitlePreference.Prefer),
                new("双语", TitlePreference.Prefer),
                new("特效", (TitlePreference)999)
            ];
            settings.Playback.VideoFileRules =
            [
                new("REMUX", TitlePreference.Prefer),
                new("remux", TitlePreference.Exclude)
            ];
            settings.Playback.AudioFormatRules =
            [
                new("  TrueHD  ", TitlePreference.Prefer),
                new("truehd", TitlePreference.Exclude)
            ];
            SettingsMigration.Normalize(settings);
            var cleaned = settings.Playback.SubtitleTitleRules;
            Assert.Equal("双语,特效", string.Join(",", cleaned.Select(rule => rule.Term)), "去空去重、修空白");
            Assert.Equal(TitlePreference.Exclude, cleaned[0].State, "重复的词只留第一条那个态度");
            Assert.Equal(TitlePreference.Neutral, cleaned[1].State, "认不出的态度落回默认");
            Assert.Equal("REMUX", string.Join(",", settings.Playback.VideoFileRules.Select(rule => rule.Term)), "文件名规则大小写不敏感去重");
            Assert.Equal("TrueHD", string.Join(",", settings.Playback.AudioFormatRules.Select(rule => rule.Term)), "格式规则同样去空白、大小写不敏感去重");
            Assert.Equal(TitlePreference.Prefer, settings.Playback.AudioFormatRules[0].State, "重复的词只留第一条那个态度");
        });
    }

    /// <summary>
    /// 预告片设置（2026-11-16「在设置中新增跟预告片有关的设置」）：四项出厂都开着，缺键或显式 null
    /// 都读成出厂值，关掉之后保存重读仍是关的。
    /// </summary>
    private static void RegisterTrailerSettings()
    {
        Test("预告片设置：四项出厂开着，缺键与显式 null 读成出厂值", () =>
        {
            foreach (var json in new[] { "{}", """{"Trailer":null}""", """{"Trailer":{}}""" })
            {
                var trailer = SettingsMigration.FromJson(json, Protector).Trailer;
                Assert.True(trailer.HoverAutoplay, $"{json}：封面悬停自动播放应出厂开着");
                Assert.True(trailer.HoverMuted, $"{json}：悬停预告应出厂静音");
                Assert.True(trailer.HoverLoop, $"{json}：悬停预告应出厂循环");
                Assert.True(trailer.DetailAutoplay, $"{json}：详情页自动播放应出厂开着");
            }
        });

        Test("预告片设置：关掉四项后保存重读保持关闭", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var directory = temp.FullName;
                var paths = new AppPaths(directory);
                var store = new SettingsStore(paths, Protector);
                var settings = store.Load();
                settings.Trailer.HoverAutoplay = false;
                settings.Trailer.HoverMuted = false;
                settings.Trailer.HoverLoop = false;
                settings.Trailer.DetailAutoplay = false;
                store.Save(settings);

                var restored = new SettingsStore(paths, Protector).Load().Trailer;
                Assert.False(restored.HoverAutoplay);
                Assert.False(restored.HoverMuted);
                Assert.False(restored.HoverLoop);
                Assert.False(restored.DetailAutoplay);
            }
        });
    }

    /// <summary>
    /// 恢复默认设置。四条钉的是同一件事的四个角：该回默认的一项不漏、不该动的一项不碰、身份那一摊一个字不动，
    /// 以及子对象还是原来那几个。
    /// <para>
    /// 头一条用反射逐个属性扫，理由和 <see cref="SettingsReset"/> 里用反射同一个：以后往设置类上加一项，这一条
    /// 自己就会把它算进来。手写一份「该回默认的属性名单」的话，漏掉新加那一项的测试和漏掉它的实现会一起漏。
    /// </para>
    /// </summary>
    private static void RegisterReset()
    {
        Test("恢复默认：设置页管的每一项都回到装机值", () =>
        {
            var settings = SettingsMigration.NewDefaults();

            // 每一组挨个属性改掉，再看恢复之后是不是一项不差地回到了一个全新对象的样子。「音频」也在里面 ——
            // 它是唯一一组用「列出要留的」写法的，也就是以后新加的字段一律会被清掉，所以更要有人逐项看着；
            // 它那一项例外（音量留着）由下面单独对付。
            foreach (var group in new object[]
                { settings.Mpv, settings.Playback, settings.Video, settings.Audio, settings.Shaders })
            {
                var before = Snapshot(group);
                var changed = MutateAll(group);

                Assert.True(changed > 0, $"{group.GetType().Name} 一项都没改动，这一条会变成空话");
                Assert.True(Snapshot(group) != before, $"{group.GetType().Name} 改完和改前一模一样");
            }

            // 音量是上面那一趟顺带改掉的，而它本来就该原样留着（播放器上次被留在哪儿，设置页上没有这一行），
            // 所以「装机的样子」对这一组来说是「除音量之外全默认」。留不留由下一条单独钉，这里只是别错报。
            var keptVolume = settings.Audio.Volume;

            // 「界面」那一组混着两类，这里只改设置页上有的那几行；记下来的那几项由下一条管。
            var ui = settings.Ui;
            ui.Theme = "midnight";
            ui.ShowHomeBanner = false;
            ui.CarouselLayout = CarouselLayout.Store;
            ui.CompactMode = true;
            ui.AnimationsEnabled = false;
            ui.ImageCacheMegabytes = ImageCachePolicy.MaxMegabytes;
            ui.HomeRows = [new HomeRowSetting { Key = "library:1", Title = "改过", Visible = false }];

            settings.Trailer.HoverAutoplay = false;
            settings.Trailer.HoverMuted = false;
            settings.Trailer.HoverLoop = false;
            settings.Trailer.DetailAutoplay = false;

            // 快捷键那一组只有一张字典，MutateAll 跳过字典（见它的注释），所以上面那趟反射改不到它 ——
            // 这里手动塞一条改动，好让下面「回默认＝清空」那一句不是空话（同 HomeRows 的手法）。
            settings.Shortcuts.Bindings["toggle-pause"] = "F";

            SettingsReset.Restore(settings);

            AssertDefaults(settings.Mpv, new MpvSettings());
            AssertDefaults(settings.Playback, new PlaybackSettings());
            AssertDefaults(settings.Video, new VideoSettings());
            AssertDefaults(settings.Audio, new AudioSettings { Volume = keptVolume });
            AssertDefaults(settings.Shaders, new ShaderAutomationSettings());
            AssertDefaults(settings.Trailer, new TrailerSettings());
            Assert.False(settings.Shaders.Enabled, "「恢复默认」之后着色器要是关的 —— 用户 2026-09-05 定的");

            var fresh = new UiSettings();
            Assert.Equal(fresh.Theme, ui.Theme, "主题回默认那一套");
            Assert.Equal(fresh.ShowHomeBanner, ui.ShowHomeBanner, "「恢复默认」之后主页轮播大图要是开的");
            Assert.Equal(fresh.CarouselLayout, ui.CarouselLayout, "「恢复默认」之后轮播版式回到整宽大图");
            Assert.Equal(fresh.CompactMode, ui.CompactMode, "「恢复默认」之后精简模式要是关的（说明全部放回来）");
            Assert.True(ui.AnimationsEnabled, "恢复默认重新开启 UI 动画");
            Assert.Equal(fresh.ImageCacheMegabytes, ui.ImageCacheMegabytes);
            Assert.Equal(0, ui.HomeRows.Count, "主页版面回到空，也就是「照默认版面排」");
            Assert.Equal(0, settings.Shortcuts.Bindings.Count, "快捷键改动清空，回到全默认");
        });

        RegisterResetKeeps();
    }

    /// <summary>恢复默认不许动的那几摊：身份、记下来的位置、子对象本身。</summary>
    private static void RegisterResetKeeps()
    {
        Test("恢复默认：服务器、账号和令牌一个字都不动", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            var vault = new CredentialVault(Protector);

            var server = settings.Servers[0];
            server.Name = "客厅那台";
            server.Url = "http://192.0.2.10:8896";

            var account = new AccountProfile { Username = "老王", UserId = "u-1" };
            vault.SetPassword(account, "密码123", remember: true);
            vault.SetAccessToken(account, "token-abc");
            server.Accounts.Add(account);
            settings.Remember(server, account);

            var deviceId = settings.DeviceId;

            SettingsReset.Restore(settings);

            Assert.Equal(1, settings.Servers.Count, "服务器一台都不许少");
            Assert.True(ReferenceEquals(server, settings.Servers[0]), "还是原来那一台，不是重建的");
            Assert.Equal("客厅那台", server.Name);
            Assert.Equal("http://192.0.2.10:8896", server.Url);
            Assert.Equal(1, server.Accounts.Count);
            Assert.Equal("老王", server.Accounts[0].Username);
            Assert.Equal("密码123", vault.GetPassword(account), "密码还在，恢复默认不等于退出登录");
            Assert.Equal("token-abc", vault.GetAccessToken(account), "令牌还在");
            Assert.Equal(deviceId, settings.DeviceId, "设备 id 换掉就等于让 Emby 把这台机器当成新设备");
            Assert.Equal(server.Id, settings.LastServerId);
            Assert.Equal(account.Id, settings.LastAccountId);
        });

        Test("恢复默认：记下来的位置不算设置", () =>
        {
            var settings = SettingsMigration.NewDefaults();
            var ui = settings.Ui;

            ui.WindowLeft = 120;
            ui.WindowTop = 60;
            ui.WindowWidth = 1600;
            ui.WindowHeight = 900;
            ui.WindowMaximized = true;
            ui.LastLibraryId = "lib-7";
            ui.MusicPlaybackShuffle = true;
            ui.Sort["lib-7"] = new LibrarySort { By = "DateCreated", Descending = true };
            ui.Filters["lib-7"] = new ItemFilters();
            ui.Views["lib-7"] = LibraryView.List;
            settings.Audio.Volume = 118;

            SettingsReset.Restore(settings);

            Assert.Equal(120, ui.WindowLeft, "窗口位置不是设置页上的一行");
            Assert.Equal(60, ui.WindowTop);
            Assert.Equal(1600, ui.WindowWidth, "清成 0 就等于替用户宣布他从没拉过这个窗口");
            Assert.Equal(900, ui.WindowHeight);
            Assert.True(ui.WindowMaximized);
            Assert.Equal("lib-7", ui.LastLibraryId);
            Assert.True(ui.MusicPlaybackShuffle, "保留播放器上次选择的随机模式");
            Assert.Equal("DateCreated", ui.Sort["lib-7"].By, "每个库各自的排序是 Emby 也按库记的东西");
            Assert.True(ui.Filters.ContainsKey("lib-7"));
            Assert.Equal(LibraryView.List, ui.Views["lib-7"]);
            Assert.Equal(118, settings.Audio.Volume, "音量是播放器上次被留在哪儿，设置页上没有这一行");
        });

        Test("恢复默认：几个子对象还是原来那几个", () =>
        {
            // 这一条钉的是那个「三处读数全对、行为照旧」的坑：容器把 AppSettings.Shaders 直接交给了单例
            // ShaderGroupResolver，AudioDeviceCatalogue 闭包着 AppSettings.Mpv，设置页每一行捕获的也是子对象
            // 本身。换成新对象的话，屏上每一行都显示成默认值，而真去放片子时一个都没变。
            var settings = SettingsMigration.NewDefaults();
            var (mpv, playback, video, audio, shaders, trailer, ui) =
                (settings.Mpv, settings.Playback, settings.Video, settings.Audio, settings.Shaders, settings.Trailer, settings.Ui);

            settings.Video.Renderer = "gpu";
            SettingsReset.Restore(settings);

            Assert.True(ReferenceEquals(mpv, settings.Mpv), "Mpv 必须是就地改的");
            Assert.True(ReferenceEquals(playback, settings.Playback), "Playback 必须是就地改的");
            Assert.True(ReferenceEquals(video, settings.Video), "Video 必须是就地改的");
            Assert.True(ReferenceEquals(audio, settings.Audio), "Audio 必须是就地改的");
            Assert.True(ReferenceEquals(shaders, settings.Shaders), "Shaders 必须是就地改的");
            Assert.True(ReferenceEquals(trailer, settings.Trailer), "Trailer 必须是就地改的");
            Assert.True(ReferenceEquals(ui, settings.Ui), "Ui 必须是就地改的");
            Assert.Equal(new VideoSettings().Renderer, video.Renderer, "而且那个原来的对象里真的换成了默认值");
        });
    }

    /// <summary>
    /// 配置文件备份与恢复配置（用户令 2026-09-24）。和恢复默认走的是同一份分区（<see cref="SettingsPreferences"/>），
    /// 所以钉的是同一件事的几个角：偏好从备份盖回来、身份和记下来的一个字不动、备份文件里不带任何凭据，认不出来
    /// 的文件被拒绝。头一条也用反射逐组比，理由和恢复默认那几条一样：以后往设置类上加一项偏好，这一条自己就会
    /// 把它算进来。
    /// </summary>
    private static void RegisterBackup()
    {
        Test("备份恢复：偏好从备份盖回来，身份和记下来的都不动", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var dir = temp.FullName;
                var store = new SettingsStore(new AppPaths(dir), Protector);

                // 源：偏好每一组都改过，还带着身份、记下来的窗口大小和一个非默认音量。
                var source = SettingsMigration.NewDefaults();
                foreach (var group in new object[] { source.Mpv, source.Playback, source.Video, source.Shaders })
                    Assert.True(MutateAll(group) > 0, $"{group.GetType().Name} 一项都没改，这一条会变空话");
                source.Ui.Theme = "midnight";
                source.Ui.AnimationsEnabled = false;
                source.Ui.MusicPlaybackShuffle = true;
                source.Trailer.HoverAutoplay = false;
                source.Trailer.HoverMuted = false;
                source.Trailer.HoverLoop = false;
                source.Trailer.DetailAutoplay = false;
                source.Shortcuts.Bindings["toggle-pause"] = "F";
                source.Audio.ExclusiveMode = true;
                source.Audio.DelayMilliseconds = 250;
                source.Audio.Volume = 118;
                source.Ui.WindowWidth = 1600;
                source.Servers[0].Name = "源那台";

                var path = Path.Combine(dir, "backup.json");
                store.SaveBackup(path, source);
                var loaded = store.ReadBackup(path);
                Assert.False(loaded.Ui.MusicPlaybackShuffle, "备份不带走本机的随机播放状态");

                // 目的地：自己的身份、自己记下来的窗口大小和音量，偏好都还在默认值上。
                var target = SettingsMigration.NewDefaults();
                var targetDeviceId = target.DeviceId;
                target.Servers[0].Name = "目的地那台";
                target.Audio.Volume = 77;
                target.Ui.WindowWidth = 800;
                target.Ui.MusicPlaybackShuffle = true;

                SettingsPreferences.Apply(target, loaded);

                // 偏好：四组整组、快捷键、界面里的偏好都从备份盖过来了（逐组比对上归一化之后的备份）。
                AssertDefaults(target.Mpv, loaded.Mpv);
                AssertDefaults(target.Playback, loaded.Playback);
                AssertDefaults(target.Video, loaded.Video);
                AssertDefaults(target.Shaders, loaded.Shaders);
                Assert.Equal("midnight", target.Ui.Theme);
                Assert.False(target.Ui.AnimationsEnabled, "UI 动画偏好随备份恢复");
                AssertDefaults(target.Trailer, loaded.Trailer);
                Assert.Equal("F", target.Shortcuts.Bindings["toggle-pause"]);
                Assert.True(target.Audio.ExclusiveMode, "音频独占是偏好，跟着备份走");
                Assert.Equal(250, target.Audio.DelayMilliseconds, "音频延迟是偏好，跟着备份走");

                // 身份、记下来的位置、音量：一个字都没动，还是目的地自己的。
                Assert.Equal(targetDeviceId, target.DeviceId, "备份不带设备 id，恢复也不改它");
                Assert.Equal("目的地那台", target.Servers[0].Name, "服务器是目的地自己的");
                Assert.Equal(77, target.Audio.Volume, "音量是记下来的，不跟着备份走");
                Assert.True(target.Ui.MusicPlaybackShuffle, "保留目的地自己的随机播放状态");
                Assert.Equal(800, target.Ui.WindowWidth, "窗口大小是记下来的，不跟着备份走");
            }
        });

        Test("备份：拒绝覆盖主文件与两份恢复副本，普通导出写败保旧且能重试", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            var store = new SettingsStore(paths, Protector);
            var settings = R007Settings(Guid.NewGuid().ToString("N"));
            foreach (var path in new[] { paths.SettingsFile, paths.SettingsBackupFile, paths.SettingsLegacyRecoveryFile })
            {
                var alias = Path.Combine(paths.Root, ".", Path.GetFileName(path).ToUpperInvariant());
                Assert.Throws<InvalidDataException>(() => store.SaveBackup(alias, settings));
                Assert.False(File.Exists(path));
                File.WriteAllText(path, "original");
                Assert.Throws<InvalidDataException>(() => store.SaveBackup(path, settings));
                Assert.Equal("original", File.ReadAllText(path));
            }
            var file = Path.Combine(paths.Root, "preferences.json");
            File.WriteAllText(file, "previous");
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var failure = Assert.Catch<Exception>(() => store.SaveBackup(file, settings));
                Assert.True(failure is IOException or UnauthorizedAccessException);
            }
            Assert.Equal("previous", File.ReadAllText(file));
            Assert.Equal(0, Directory.GetFiles(paths.Root, "*.tmp").Length);
            using (var reader = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                store.SaveBackup(file, settings);
                using var prior = new StreamReader(reader);
                Assert.Equal("previous", prior.ReadToEnd(), "旧读取者应看到替换前的完整文档");
            }
            Assert.DoesNotContain(settings.Servers[0].Accounts[1].ProtectedAccessToken, File.ReadAllText(file));
            Assert.DoesNotContain(settings.DeviceId, File.ReadAllText(file));
            Assert.Equal(settings.Playback.SeekForwardSeconds, store.ReadBackup(file).Playback.SeekForwardSeconds);
        });

        if (OperatingSystem.IsWindows()) Test("备份：通过目录联接也不能覆盖本机配置，外部同名文件仍可用", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(Path.Combine(temp.FullName, "local"));
            Directory.CreateDirectory(paths.Root);
            var store = new SettingsStore(paths, Protector);
            var settings = SettingsMigration.NewDefaults();
            File.WriteAllText(paths.SettingsFile, "original");
            LogProbeArtifactsTests.WithJunction(Path.Combine(temp.FullName, "alias"), paths.Root, link =>
            {
                var alias = new AppPaths(link);
                Assert.Throws<InvalidDataException>(() => store.SaveBackup(alias.SettingsFile, settings));
                Assert.Throws<InvalidDataException>(() => store.SaveBackup(alias.SettingsBackupFile, settings));
                Assert.Equal("original", File.ReadAllText(paths.SettingsFile));
                Assert.False(File.Exists(paths.SettingsBackupFile));
                var external = Path.Combine(temp.FullName, "settings.json");
                store.SaveBackup(external, settings);
                Assert.Equal(settings.Ui.CarouselSeconds, store.ReadBackup(external).Ui.CarouselSeconds);
            });
        });

        Test("备份：导出的文件不含服务器、账号和令牌", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var dir = temp.FullName;
                var store = new SettingsStore(new AppPaths(dir), Protector);
                var vault = new CredentialVault(Protector);

                var settings = SettingsMigration.NewDefaults();
                var server = settings.Servers[0];
                server.Name = "客厅那台";
                var account = new AccountProfile { Username = "老王" };
                vault.SetAccessToken(account, "token-abc");
                vault.SetPassword(account, "密码123", remember: true);
                server.Accounts.Add(account);
                settings.MoviePilot.Username = "mp用户";

                var path = Path.Combine(dir, "backup.json");
                store.SaveBackup(path, settings);
                var text = File.ReadAllText(path);

                // Passthrough protector 存的是明文，所以这几个字面值真出现的话就查得到。
                Assert.DoesNotContain("token-abc", text, "备份文件里不该有访问令牌");
                Assert.DoesNotContain("密码123", text, "备份文件里不该有密码");
                Assert.DoesNotContain("客厅那台", text, "备份文件里不该有服务器");
                Assert.DoesNotContain("老王", text, "备份文件里不该有账号");
                Assert.DoesNotContain("mp用户", text, "备份文件里不该有 MoviePilot 账号");

                // 身份那几栏在文件里是空的：服务器空数组、设备 id 空串。（读回来时归一化会给临时对象补出设备 id
                // 和占位服务器，但那是 loaded 的事 —— 恢复配置只从它抄偏好、身份一栏都不碰，见「偏好从备份盖回来」
                // 那条。所以这里查的是文件本身，不是读回来的对象。）
                Assert.Contains("\"Servers\": []", text, "备份文件里没有服务器");
                Assert.Contains("\"DeviceId\": \"\"", text, "备份文件里没有设备 id");

                // 仍是个能认的有效备份：认不出来的文件 ReadBackup 会抛（见「认不出来的文件被拒绝」那条）。
                _ = store.ReadBackup(path);
            }
        });

        Test("严格读取：自检与导入拒绝损坏文档及不支持的版本，保留各自提示和原文件", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            var store = new SettingsStore(paths, Protector);
            const string recovery = """{"SchemaVersion":2,"DeviceId":"valid-recovery"}""";
            File.WriteAllText(paths.SettingsBackupFile, recovery);

            foreach (var json in new[] { "", "  ", "{ 这不是 JSON" })
            {
                File.WriteAllText(paths.SettingsFile, json);
                Assert.Throws<JsonException>(() => store.LoadStrict(), json);
                Assert.Throws<JsonException>(() => store.ReadBackup(paths.SettingsFile), json);
                Assert.Equal(json, File.ReadAllText(paths.SettingsFile));
            }

            foreach (var json in new[]
            {
                "null", "[]", "{}", """{"SchemaVersion":"2"}""", """{"SchemaVersion":1}""",
                $$"""{"SchemaVersion":{{AppSettings.CurrentSchemaVersion + 1}}}"""
            })
            {
                File.WriteAllText(paths.SettingsFile, json);
                Assert.Equal("自检需要已保存的 DPAPI 格式设置，不导入旧明文设置或默认值",
                    Assert.Catch<InvalidDataException>(() => store.LoadStrict(), json).Message);
                Assert.Equal("这个文件不是有效的 Momoka 配置备份",
                    Assert.Catch<InvalidDataException>(() => store.ReadBackup(paths.SettingsFile), json).Message);
                Assert.Equal(json, File.ReadAllText(paths.SettingsFile));
            }
            Assert.Equal(recovery, File.ReadAllText(paths.SettingsBackupFile));
            Assert.Equal(0, Directory.GetFiles(temp.FullName, "*.corrupt-*").Length);
        });

        Test("严格读取：两个入口兼容注释、尾逗号和混合大小写，按原始 v2 字段迁移", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            var store = new SettingsStore(paths, Protector);
            const string json = """
                { /* 旧版 */ "sChemaVersion":2, "Ui":null, "Video":{"NetworkCacheMegabytes":512,}, }
                """;
            File.WriteAllText(paths.SettingsFile, json);
            foreach (var settings in new[] { store.LoadStrict(), store.ReadBackup(paths.SettingsFile) })
            {
                Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
                Assert.Equal(512, settings.Buffer.LanMegabytes);
                Assert.Equal(512, settings.Buffer.WanMegabytes);
                Assert.NotNull(settings.Ui);
            }
            Assert.Equal(json, File.ReadAllText(paths.SettingsFile));
        });

        Test("严格读取：先拒绝空值快捷键，普通启动才清理坏键", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            var store = new SettingsStore(paths, Protector);
            const string json = """{"SchemaVersion":29,"Shortcuts":{"Bindings":{"toggle-mute":null}}}""";
            File.WriteAllText(paths.SettingsFile, json);
            Assert.Throws<InvalidDataException>(() => store.LoadStrict());
            Assert.Throws<InvalidDataException>(() => store.ReadBackup(paths.SettingsFile));
            Assert.Equal(json, File.ReadAllText(paths.SettingsFile));
            Assert.False(store.Load().Shortcuts.Bindings.ContainsKey("toggle-mute"));
        });

        Test("快捷键存储：导入和严格自检拒绝坏键，普通加载保留容错", () =>
        {
            using (var dir = new FixtureDirectory())
            {
                var paths = new AppPaths(dir.FullName);
                paths.EnsureCreated();
                var store = new SettingsStore(paths, Protector);
                const string invalid = """
                    {"SchemaVersion": 29, "shortcuts": {"bindings": {"toggle-mute": "Ctrl", "toggle-pin": ""}}}
                    """;
                var backup = Path.Combine(dir.FullName, "bad-shortcut-backup.json");
                File.WriteAllText(backup, invalid);
                File.WriteAllText(paths.SettingsFile, invalid);

                Assert.Throws<InvalidDataException>(() => store.ReadBackup(backup));
                Assert.Throws<InvalidDataException>(() => store.LoadStrict());
                Assert.Equal(invalid, File.ReadAllText(backup));
                Assert.Equal(invalid, File.ReadAllText(paths.SettingsFile));
                var loaded = store.Load();
                Assert.False(loaded.Shortcuts.Bindings.ContainsKey("toggle-mute"));
                Assert.Equal("", loaded.Shortcuts.Bindings["toggle-pin"]);
                Assert.Equal("toggle-mute", ShortcutCatalog.Lookup(loaded.Shortcuts.Bindings, new KeyStroke("M", false, false, false)));
            }
        });

        Test("快捷键存储：旧备份可省略快捷键或含退役动作，显式解绑和合法键可靠读回", () =>
        {
            using (var dir = new FixtureDirectory())
            {
                var store = new SettingsStore(new AppPaths(dir.FullName), Protector);
                var backup = Path.Combine(dir.FullName, "old-shortcuts.json");
                File.WriteAllText(backup, """{"SchemaVersion":28,"Playback":{"SeekForwardSeconds":17}}""");
                Assert.Equal(17, store.ReadBackup(backup).Playback.SeekForwardSeconds);
                Assert.Equal(0, store.ReadBackup(backup).Shortcuts.Bindings.Count);

                File.WriteAllText(backup, """
                    {"SchemaVersion": 28, "Shortcuts": {"Bindings": {
                        "retired-action": "Legacy key", "toggle-pause": "Ctrl+F9", "toggle-pin": ""
                    }}}
                    """);
                var bindings = store.ReadBackup(backup).Shortcuts.Bindings;
                Assert.Equal(2, bindings.Count);
                Assert.Equal("Ctrl+F9", bindings["toggle-pause"]);
                Assert.Equal("", bindings["toggle-pin"]);
            }
        });

        Test("恢复配置：几个子对象还是原来那几个", () =>
        {
            // 同恢复默认那一条钉的坑：容器和设置页各处抓着子对象本身，换成新对象的话屏上全默认、行为照旧。
            var source = SettingsMigration.NewDefaults();
            source.Video.Renderer = "gpu";

            var target = SettingsMigration.NewDefaults();
            var (mpv, playback, video, audio, shaders, ui) =
                (target.Mpv, target.Playback, target.Video, target.Audio, target.Shaders, target.Ui);

            SettingsPreferences.Apply(target, source);

            Assert.True(ReferenceEquals(mpv, target.Mpv), "Mpv 必须是就地改的");
            Assert.True(ReferenceEquals(playback, target.Playback), "Playback 必须是就地改的");
            Assert.True(ReferenceEquals(video, target.Video), "Video 必须是就地改的");
            Assert.True(ReferenceEquals(audio, target.Audio), "Audio 必须是就地改的");
            Assert.True(ReferenceEquals(shaders, target.Shaders), "Shaders 必须是就地改的");
            Assert.True(ReferenceEquals(ui, target.Ui), "Ui 必须是就地改的");
            Assert.Equal("gpu", target.Video.Renderer, "而且那个原来的对象里真的盖上了备份的值");
        });
    }

    private static void RegisterVault()
    {
        Test("凭据：勾选记住密码才会写入文件", () =>
        {
            var vault = new CredentialVault(Protector);
            var account = new AccountProfile();

            vault.SetPassword(account, "密码123", remember: true);
            Assert.True(account.HasSavedPassword);
            Assert.Equal("密码123", vault.GetPassword(account));

            vault.SetPassword(account, "密码123", remember: false);
            Assert.False(account.HasSavedPassword, "没勾记住密码就不该留下任何痕迹");
            Assert.Equal("", vault.GetPassword(account));
        });

        Test("凭据：令牌可写入、读出与清除", () =>
        {
            var vault = new CredentialVault(Protector);
            var account = new AccountProfile();

            vault.SetAccessToken(account, "tok-1");
            Assert.Equal("tok-1", vault.GetAccessToken(account));

            vault.ClearAccessToken(account);
            Assert.False(account.HasSavedToken);
            Assert.Equal("", vault.GetAccessToken(account));
        });

        Test("凭据：换台机器解不开时只是要求重新登录", () =>
        {
            var vault = new CredentialVault(new ThrowingProtector());
            var account = new AccountProfile { ProtectedPassword = "别的电脑加密的" };

            Assert.Equal("", vault.GetPassword(account), "解不开要返回空而不是抛异常");

            vault.SetPassword(account, "密码", remember: true);
            Assert.Equal("", account.ProtectedPassword, "加密失败就不保存，绝不退回明文");
        });
    }

    private static void RegisterStore()
    {
        Test("音乐随机播放：新安装和旧版列表乱序均默认顺序播放，开启和关闭后均能保存", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            var store = new SettingsStore(paths, Protector);
            Assert.False(store.Load().Ui.MusicPlaybackShuffle);
            foreach (var ui in new object[]
            {
                new { AnimationsEnabled = false },
                new { AnimationsEnabled = false, MusicLibraryAutoShuffle = true },
                new { AnimationsEnabled = false, MusicLibraryAutoShuffle = false }
            })
            {
                File.WriteAllText(paths.SettingsFile, JsonSerializer.Serialize(new
                {
                    SchemaVersion = AppSettings.CurrentSchemaVersion,
                    Ui = ui
                }));
                var old = store.LoadStrict();
                Assert.False(old.Ui.AnimationsEnabled, "应读到旧设置文件");
                Assert.False(old.Ui.MusicPlaybackShuffle, "旧列表乱序开关不能改变播放顺序");
            }

            var settings = store.LoadStrict();
            settings.Ui.MusicPlaybackShuffle = true;
            store.Save(settings);
            Assert.False(File.ReadAllText(paths.SettingsFile).Contains("MusicLibraryAutoShuffle", StringComparison.OrdinalIgnoreCase));
            var reopened = new SettingsStore(paths, Protector).LoadStrict();
            Assert.True(reopened.Ui.MusicPlaybackShuffle);
            reopened.Ui.MusicPlaybackShuffle = false;
            store.Save(reopened);
            Assert.False(new SettingsStore(paths, Protector).LoadStrict().Ui.MusicPlaybackShuffle);
        });

        Test("音乐随机播放：错误类型严格读取失败，普通启动回到默认顺序播放", () =>
        {
            using var temp = new FixtureDirectory();
            var paths = new AppPaths(temp.FullName);
            var store = new SettingsStore(paths, Protector);
            var invalid = JsonSerializer.Serialize(new
            {
                SchemaVersion = AppSettings.CurrentSchemaVersion,
                Ui = new { MusicPlaybackShuffle = "invalid" }
            });
            File.WriteAllText(paths.SettingsFile, invalid);
            Assert.Throws<JsonException>(() => store.LoadStrict());
            Assert.Equal(invalid, File.ReadAllText(paths.SettingsFile));
            Assert.False(store.Load().Ui.MusicPlaybackShuffle);
        });

        RecoveryTest("存储：首次保存不能把独占中的旧备份当作缺失，解锁后可重试", fixture =>
        {
            var (_, paths, _, store) = fixture;
            var backup = RecoveryDocument("old", false);
            File.WriteAllText(paths.SettingsBackupFile, backup);
            using (File.Open(paths.SettingsBackupFile, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.Throws<IOException>(() => store.Save(new AppSettings()));
            Assert.False(File.Exists(paths.SettingsFile));
            Assert.Equal(backup, File.ReadAllText(paths.SettingsBackupFile));
            store.Save(new AppSettings());
            Assert.True(File.Exists(paths.SettingsFile));
            Assert.Equal(backup, File.ReadAllText(paths.SettingsBackupFile));
        });

        Test("存储：保存后读回内容一致，并留下备份", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var store = new SettingsStore(new AppPaths(root), Protector);
                var settings = SettingsMigration.NewDefaults();
                settings.Servers[0].Name = "果服";
                settings.Shaders.AutoAnimeProfile = false;

                store.Save(settings);
                Assert.True(File.Exists(store.Paths.SettingsFile), "settings.json 应已写出");

                var loaded = store.Load();
                Assert.Equal("果服", loaded.Servers[0].Name);
                Assert.False(loaded.Shaders.AutoAnimeProfile);

                store.Save(loaded);
                Assert.True(File.Exists(store.Paths.SettingsBackupFile), "第二次保存前应先备份上一份");
            }
        });

        Test("存储：每个库记住的排序与筛选都能读回来", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var store = new SettingsStore(new AppPaths(root), Protector);
                var settings = SettingsMigration.NewDefaults();

                settings.Ui.Sort["lib-1"] = new LibrarySort { By = "DateCreated,SortName", Descending = true };
                settings.Ui.Filters["lib-1"] = new ItemFilters
                {
                    Toggles = ["unplayed", "hd"],
                    Genres = ["动画"],
                    Years = ["2020"]
                };

                store.Save(settings);
                var loaded = store.Load();

                Assert.True(loaded.Ui.Sort["lib-1"].Descending);
                var filters = loaded.Ui.Filters["lib-1"];

                // 4 项：徽标上的数字要和存盘前一样
                Assert.Equal(4, filters.Count);
                Assert.True(filters.Has("hd"));
                Assert.Equal("动画", filters.Genres[0]);
                Assert.Equal("2020", filters.Years[0]);
                Assert.Equal(0, filters.Tags.Count, "没选过的分组读回来是空的，不是 null");

                Assert.Equal(0, loaded.Ui.Filters.Count(entry => entry.Key == "lib-2"), "没存过的库不该凭空出现");
            }
        });

        Test("存储：改过的快捷键绑定能读回来，显式解绑（空串）也不丢", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var store = new SettingsStore(new AppPaths(root), Protector);
                var settings = SettingsMigration.NewDefaults();

                settings.Shortcuts.Bindings["toggle-mute"] = "Ctrl+M"; // 改过
                settings.Shortcuts.Bindings["toggle-pin"] = "";        // 显式解绑
                settings.Shortcuts.Bindings[ShortcutCatalog.ExitPlayback] = "Ctrl+F8";
                settings.Shortcuts.Bindings[ShortcutCatalog.DismissNotice] = "Ctrl+M";
                settings.Shortcuts.Bindings[ShortcutCatalog.DismissSkip] = "Ctrl+M";
                settings.Shortcuts.Bindings[ShortcutCatalog.TakeSkip] = "";

                store.Save(settings);
                var loaded = store.Load();

                Assert.Equal("Ctrl+M", loaded.Shortcuts.Bindings["toggle-mute"]);
                Assert.Equal("", loaded.Shortcuts.Bindings["toggle-pin"], "显式解绑要原样读回来，不能被当空丢掉");
                Assert.Equal("toggle-mute",
                    ShortcutCatalog.Lookup(loaded.Shortcuts.Bindings, new KeyStroke("M", true, false, false)));
                Assert.Equal("Ctrl+F8", loaded.Shortcuts.Bindings[ShortcutCatalog.ExitPlayback]);
                Assert.Equal("Ctrl+M", loaded.Shortcuts.Bindings[ShortcutCatalog.DismissNotice]);
                Assert.Equal("Ctrl+M", loaded.Shortcuts.Bindings[ShortcutCatalog.DismissSkip]);
                Assert.Equal("", loaded.Shortcuts.Bindings[ShortcutCatalog.TakeSkip]);
                Assert.Equal(ShortcutCatalog.DismissSkip,
                    ShortcutCatalog.Lookup(loaded.Shortcuts.Bindings, new KeyStroke("M", true, false, false), skipOffered: true));
                Assert.Equal(ShortcutCatalog.DismissNotice,
                    ShortcutCatalog.Lookup(loaded.Shortcuts.Bindings, new KeyStroke("M", true, false, false), skipOffered: true, noticeShown: true));
                Assert.Equal(ShortcutCatalog.ExitPlayback,
                    ShortcutCatalog.Lookup(loaded.Shortcuts.Bindings, new KeyStroke("F8", true, false, false)));
                Assert.Null(ShortcutCatalog.Lookup(loaded.Shortcuts.Bindings, new KeyStroke("Enter", false, false, false), skipOffered: true));
                Assert.Null(ShortcutCatalog.Lookup(loaded.Shortcuts.Bindings, new KeyStroke("NumPadEnter", false, false, false), skipOffered: true));
            }
        });

        Test("存储：文件损坏时启动仍能用默认设置", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var paths = new AppPaths(root);
                Directory.CreateDirectory(paths.Root);
                File.WriteAllText(paths.SettingsFile, "{ 这不是 JSON");

                var loaded = new SettingsStore(paths, Protector).Load();

                Assert.Equal(1, loaded.Servers.Count, "坏文件不能让程序打不开");
                Assert.False(File.Exists(paths.SettingsFile), "损坏的文件应被改名保留");
                Assert.True(Directory.GetFiles(paths.Root, "*.corrupt-*").Length > 0, "改名后的文件要还在，方便找回服务器地址");
            }
        });

        Test("存储：主文件坏了就用备份", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var paths = new AppPaths(root);
                var store = new SettingsStore(paths, Protector);

                var settings = SettingsMigration.NewDefaults();
                settings.Servers[0].Name = "果服";
                store.Save(settings);
                store.Save(settings);            // 这一次会生成 settings.backup.json
                File.WriteAllText(paths.SettingsFile, "坏了");

                Assert.Equal("果服", store.Load().Servers[0].Name, "备份里有好的内容就该用它");
                Assert.False(File.Exists(paths.SettingsFile), "坏主文件应已隔离");
                Assert.Equal("果服", new SettingsStore(paths, Protector).Load().Servers[0].Name,
                    "隔离后没有保存就再次启动，仍应恢复备份");
            }
        });

        Test("存储：主文件缺失时仍恢复已有备份", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var paths = new AppPaths(root);
                var store = new SettingsStore(paths, Protector);
                var settings = SettingsMigration.NewDefaults();
                settings.Servers[0].Name = "备份里的服务器";
                store.Save(settings);
                File.Move(paths.SettingsFile, paths.SettingsBackupFile);

                var loaded = store.Load();

                Assert.Equal("备份里的服务器", loaded.Servers[0].Name);
                Assert.True(File.Exists(paths.SettingsBackupFile), "恢复不能消耗仅存的备份");
            }
        });

        Test("存储：只有损坏的备份时使用默认设置并保留原件", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var paths = new AppPaths(root);
                Directory.CreateDirectory(paths.Root);
                File.WriteAllText(paths.SettingsBackupFile, "损坏的备份");

                var loaded = new SettingsStore(paths, Protector).Load();

                Assert.Equal(SettingsMigration.NewDefaults().Servers[0].Name, loaded.Servers[0].Name);
                Assert.Equal("损坏的备份", File.ReadAllText(paths.SettingsBackupFile));
            }
        });

        Test("存储：结构对不上的设置文件也走「坏文件」那条路，不是拖着程序一起死", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var paths = new AppPaths(root);
                Directory.CreateDirectory(paths.Root);

                // 一台服务器的 Url 写成 null。**整节缺席和整份列表缺席由迁移自己补齐**（见上面那两条），而一个
                // 字段里的 null 刻意不补 —— 那要把每个设置类的每个字符串属性都列一遍，而那份名单必然跟不上以后
                // 新加的字段。所以这一档由这里兜住：Normalize 会在 server.Url.Trim() 上抛，而 Load 必须照旧交回
                // 一份能用的设置，把认不出来的那份改名留在磁盘上。
                File.WriteAllText(paths.SettingsFile, """{"SchemaVersion":10,"Servers":[{"Url":null}]}""");

                var loaded = new SettingsStore(paths, Protector).Load();

                Assert.Equal(1, loaded.Servers.Count, "回到默认设置，而不是抛出去让窗口开不出来");
                Assert.False(File.Exists(paths.SettingsFile), "认不出来的文件要改名保留");
                Assert.True(Directory.GetFiles(paths.Root, "*.corrupt-*").Length > 0, "改名后的那份要还在，方便找回服务器地址");
            }
        });

        foreach (var invalid in new[] { "", "   ", "null", "[]", "\"not-settings\"" })
            Test($"存储：无效主文档 {JsonSerializer.Serialize(invalid)} 不能挡住有效备份", () =>
            {
                using (var temp = new FixtureDirectory())
                {
                    var root = temp.FullName;
                    var paths = new AppPaths(root);
                    var store = new SettingsStore(paths, Protector);
                    var settings = SettingsMigration.NewDefaults();
                    settings.Servers[0].Name = "备份里的服务器";
                    store.Save(settings);
                    File.Move(paths.SettingsFile, paths.SettingsBackupFile);
                    File.WriteAllText(paths.SettingsFile, invalid);

                    Assert.Equal("备份里的服务器", store.Load().Servers[0].Name, "无效文档不能冒充读取成功");
                    Assert.False(File.Exists(paths.SettingsFile));
                    Assert.Equal(invalid, File.ReadAllText(Directory.GetFiles(root, "*.corrupt-*").Single()));
                    Assert.Equal("备份里的服务器", store.Load().Servers[0].Name, "再次启动仍可恢复同一备份");
                }
            });

        Test("存储：主文件替换失败不能提前改写上一次备份", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var paths = new AppPaths(root);
                var store = new SettingsStore(paths, Protector);
                var settings = SettingsMigration.NewDefaults();
                settings.Servers[0].Name = "第一版";
                store.Save(settings);
                settings.Servers[0].Name = "第二版";
                store.Save(settings);
                var primary = File.ReadAllText(paths.SettingsFile);
                var backup = File.ReadAllText(paths.SettingsBackupFile);
                settings.Servers[0].Name = "第三版";

                using (var locked = new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var failure = Assert.Catch<Exception>(() => store.Save(settings));
                    Assert.True(failure is IOException or UnauthorizedAccessException);
                }

                Assert.Equal(primary, File.ReadAllText(paths.SettingsFile));
                Assert.Equal(backup, File.ReadAllText(paths.SettingsBackupFile));
                Assert.Equal(2, Directory.GetFiles(root).Length, "失败后不留半份文件");
                store.Save(settings);
                Assert.Equal("第三版", store.Load().Servers[0].Name);
                Assert.Equal(primary, File.ReadAllText(paths.SettingsBackupFile), "成功才把原主文件变成备份");
            }
        });

        Test("存储：并发保存每次都提交完整文档，备份也是完整前值", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var store = new SettingsStore(new AppPaths(root), Protector);
                var documents = Enumerable.Range(120, 16).Select(size =>
                {
                    var settings = SettingsMigration.NewDefaults();
                    settings.Servers[0].Name = $"fixture-{size}";
                    return settings;
                }).ToArray();
                store.Save(documents[0]);
                Parallel.ForEach(documents, store.Save);
                foreach (var path in new[] { store.Paths.SettingsFile, store.Paths.SettingsBackupFile })
                {
                    var saved = SettingsMigration.FromJson(File.ReadAllText(path), Protector);
                    Assert.True(documents.Any(document => document.Servers[0].Name == saved.Servers[0].Name));
                }
                Assert.Equal(2, Directory.GetFiles(root).Length);
            }
        });

        Test("原子写入：同目标并发文本和字节写入不争用临时文件", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var path = Path.Combine(root, "fixture.bin");
                var contents = Enumerable.Range(0, 12).Select(index => new string((char)('a' + index), 65536)).ToArray();
                Parallel.For(0, contents.Length, index =>
                {
                    if (index % 2 == 0)
                        AtomicFile.WriteAllText(path, contents[index], new System.Text.UTF8Encoding(false));
                    else
                        AtomicFile.WriteAllBytes(path, System.Text.Encoding.UTF8.GetBytes(contents[index]));
                });
                Assert.True(contents.Contains(File.ReadAllText(path)), "最终值只能是一份完整的写入");
                Assert.Equal(1, Directory.GetFiles(root).Length);
            }
        });

        Test("原子写入：编码失败不能留下部分临时文件", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var target = Path.Combine(root, "a.conf");
                File.WriteAllText(target, "original");
                Assert.Throws<System.Text.EncoderFallbackException>(() =>
                    AtomicFile.WriteAllText(target, new string('x', 10000) + "\ud800", new System.Text.UTF8Encoding(false, true)));
                Assert.Equal("original", File.ReadAllText(target));
                Assert.Equal(1, Directory.GetFiles(root).Length, "写入正文的失败也必须清理");
            }
        });

        Test("原子写入：临时文件不会留在目录里", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var target = Path.Combine(root, "a.conf");
                AtomicFile.WriteAllText(target, "内容", new System.Text.UTF8Encoding(false));
                AtomicFile.WriteAllText(target, "新内容", new System.Text.UTF8Encoding(false));

                Assert.Equal("新内容", File.ReadAllText(target));
                Assert.Equal(1, Directory.GetFiles(root).Length, "不该留下 .tmp 之类的残骸");
                using (File.Open(target, FileMode.Open, FileAccess.Read, FileShare.None)) AtomicFile.TryDelete(target);
                Assert.Equal("新内容", File.ReadAllText(target));
                AtomicFile.TryDelete(target);
                Assert.False(File.Exists(target));
            }
        });
    }

    private sealed class ThrowingProtector : ISecretProtector
    {
        public string Protect(string plainText) => throw new InvalidOperationException("模拟 DPAPI 失败");

        public string Unprotect(string cipherText) => throw new InvalidOperationException("模拟 DPAPI 失败");
    }

    // ── 恢复默认那几条用的反射小工具 ────────────────────────────────────────────────────────────
    //
    // 为什么这几条测试也用反射：这样一来，以后往设置类上加一项，测试自己就会把它算进来。手写一份「该回默认的
    // 属性名单」的话，漏掉新加那一项的实现和漏掉它的测试会一起漏 —— 那正是这一条要防的事。

    /// <summary>一个对象上每一个可读可写的公开实例属性，和 <see cref="SettingsReset"/> 扫的是同一批。</summary>
    private static IEnumerable<PropertyInfo> Fields(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property is { CanRead: true, CanWrite: true });

    /// <summary>把一个对象的每一项值写成一串，好拿来比「改过没有」。</summary>
    private static string Snapshot(object target) =>
        string.Join('\n', Fields(target.GetType())
            .Select(property => $"{property.Name}={Describe(property.GetValue(target))}"));

    /// <summary>逐项比对：<paramref name="actual"/> 上每一项都该等于一个全新对象上的那一项。</summary>
    private static void AssertDefaults(object actual, object fresh)
    {
        foreach (var property in Fields(actual.GetType()))
        {
            Assert.Equal(
                Describe(property.GetValue(fresh)),
                Describe(property.GetValue(actual)),
                $"{actual.GetType().Name}.{property.Name} 没有回到装机值");
        }
    }

    /// <summary>把每一项都改成和现在不一样的值，交回改动了几项。字典跳过（调用处自己按名字改）。</summary>
    private static int MutateAll(object target)
    {
        var changed = 0;
        foreach (var property in Fields(target.GetType()))
        {
            if (Mutate(target, property)) changed++;
        }

        return changed;
    }

    private static bool Mutate(object target, PropertyInfo property)
    {
        var current = property.GetValue(target);
        var type = property.PropertyType;

        if (type == typeof(bool))
        {
            property.SetValue(target, !(bool)current!);
            return true;
        }

        if (type == typeof(int))
        {
            property.SetValue(target, (int)current! + 1);
            return true;
        }

        if (type == typeof(string))
        {
            property.SetValue(target, (current as string ?? "") + "改过");
            return true;
        }

        if (type.IsEnum)
        {
            foreach (var value in Enum.GetValues(type))
            {
                if (Equals(value, current)) continue;

                property.SetValue(target, value);
                return true;
            }

            return false;
        }

        if (type == typeof(List<string>))
        {
            property.SetValue(target, new List<string> { "改过" });
            return true;
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
        {
            var list = (IList)Activator.CreateInstance(type)!;
            list.Add(Activator.CreateInstance(type.GetGenericArguments()[0]));
            property.SetValue(target, list);
            return true;
        }

        return false;
    }

    /// <summary>一项值写成一句话。列表和字典按内容展开 —— 不然两个不同的列表比出来永远「相等」。</summary>
    private static string Describe(object? value) => value switch
    {
        null => "null",
        string text => text,
        IDictionary map => string.Join('|', map.Keys.Cast<object>()
            .Select(key => $"{key}={Describe(map[key])}")),
        IEnumerable items => string.Join('|', items.Cast<object?>().Select(Describe)),
        _ => value.ToString() ?? "?"
    };
}
