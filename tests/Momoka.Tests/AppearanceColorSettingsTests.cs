using System.Reflection;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Theming;

namespace Momoka.Tests;

internal static class AppearanceColorSettingsTests
{
    public static void Register()
    {
        RegisterPresets();
        TestHarness.Test("应用配色：只接受可选单个井号和六位十六进制，旧颜色输入规则保持不变", () =>
        {
            foreach (var invalid in new[] { "##123456", "# 12345", "#12345G", "#ABCDEF0", "#12345", "#12345\0" })
            {
                var profile = new UiAppearanceProfile { Accent = invalid, Foreground = invalid, Background = invalid };
                Assert.Equal(new UiAppearanceProfile(), profile.Normalize(), invalid);
            }
            Assert.True(HtmlColor.TryParse("##123456", out var rgb));
            Assert.Equal(0x123456, rgb);
            var settings = SettingsMigration.FromJson("""
                {"SchemaVersion":30,"Ui":{"Appearance":{"Shared":{"Accent":" ##123456 ","Foreground":" #aBCdEF ","Background":"01abc0"}}}}
                """, PassthroughSecretProtector.Instance);
            Assert.Equal(new UiAppearanceProfile { Foreground = "#ABCDEF", Background = "#01ABC0" }, settings.Ui.Appearance.Shared);
            using var fixture = new FixtureDirectory();
            var store = new SettingsStore(new AppPaths(fixture.FullName), PassthroughSecretProtector.Instance);
            settings.Ui.Appearance = settings.Ui.Appearance.WithProfile(false, settings.Ui.Appearance.Shared with { Accent = "# 12345" });
            store.Save(settings);
            Assert.Equal(new UiAppearanceProfile { Foreground = "#ABCDEF", Background = "#01ABC0" }, store.LoadStrict().Ui.Appearance.Shared);
        });
        TestHarness.Test("外观颜色：缺键和损坏颜色回各自默认，旧透明度原样保留", () =>
        {
            foreach (var raw in new[] { "null", "\"\"", "\"#FFF\"", "\"#FF808080\"", "\"无颜色\"" })
            {
                var settings = SettingsMigration.FromJson("{\"SchemaVersion\":28,\"Ui\":{\"ControlBackgroundColor\":"
                    + raw + ",\"BackdropColor\":" + raw + ",\"ControlBackgroundOpacity\":0,\"BackdropTintOpacity\":15.25}}",
                    PassthroughSecretProtector.Instance);
                Assert.Equal("#808080", Color(settings.Ui, "ControlBackgroundColor"));
                Assert.Equal("#404040", Color(settings.Ui, "BackdropColor"));
                Assert.Equal(0d, settings.Ui.ControlBackgroundOpacity);
                Assert.Equal(15.25, settings.Ui.BackdropTintOpacity);
            }
            var missing = SettingsMigration.FromJson("{\"SchemaVersion\":28}", PassthroughSecretProtector.Instance);
            Assert.Equal("#808080", Color(missing.Ui, "ControlBackgroundColor"));
            Assert.Equal("#404040", Color(missing.Ui, "BackdropColor"));
            Assert.Equal(UiSettings.DefaultBackdropTintOpacity, missing.Ui.BackdropTintOpacity);
        });
        TestHarness.Test("外观颜色：保存、偏好导入与恢复默认保留独立RGB，窗口记录不变", () =>
        {
            var source = SettingsMigration.FromJson("""
                {"SchemaVersion":28,"Ui":{"ControlBackgroundColor":"a1b2c3","BackdropColor":"#123456",
                "ControlBackgroundOpacity":37.5,"BackdropTintOpacity":0,"ControlTintOpacity":100}}
                """, PassthroughSecretProtector.Instance);
            Assert.Equal("#A1B2C3", Color(source.Ui, "ControlBackgroundColor"));
            var restored = SettingsMigration.FromJson(JsonSerializer.Serialize(source), PassthroughSecretProtector.Instance);
            Assert.Equal("#123456", Color(restored.Ui, "BackdropColor"));
            var live = new AppSettings();
            live.Ui.WindowWidth = 1510;
            SettingsPreferences.Apply(live, SettingsPreferences.ToBackupDocument(restored));
            Assert.Equal("#A1B2C3", Color(live.Ui, "ControlBackgroundColor"));
            Assert.Equal("#123456", Color(live.Ui, "BackdropColor"));
            Assert.Equal(37.5, live.Ui.ControlBackgroundOpacity);
            Assert.Equal(0d, live.Ui.BackdropTintOpacity);
            Assert.Equal(100d, live.Ui.ControlTintOpacity);
            SettingsPreferences.Apply(live, new AppSettings());
            Assert.Equal("#808080", Color(live.Ui, "ControlBackgroundColor"));
            Assert.Equal("#404040", Color(live.Ui, "BackdropColor"));
            Assert.Equal(1510d, live.Ui.WindowWidth);
        });
    }

    private static void RegisterPresets()
    {
        TestHarness.Test("主题预设：二十八套中文名称对应稳定标识，旧标识继续解析原配色", () =>
        {
            (string Id, string Name)[] expected =
            [
                ("", "默认"), ("terracotta", "赤陶"), ("ayu", "暖砂"), ("catppuccin", "奶油猫"),
                ("dracula", "莓果粉"), ("everforest", "常绿森林"), ("github", "晴空蓝"), ("gruvbox", "复古暖棕"),
                ("indigo", "靛蓝"), ("coral", "珊瑚红"), ("material", "青瓷"), ("matrix", "矩阵"),
                ("monokai", "青柠"), ("night-owl", "夜枭"), ("nord", "北境"), ("notion", "暖灰"),
                ("og", "松石绿"), ("one", "暮蓝"), ("oscurange", "暮橙"), ("raycast", "流光"),
                ("rose-pine", "玫瑰松"), ("sentry", "紫水晶"), ("solarized", "日光"),
                ("temple", "古寺"), ("tokyo-night", "东京之夜"), ("vercel", "极简黑白"),
                ("vscode-plus", "深海蓝"), ("xcode", "雾蓝")
            ];
            Assert.True(AppearancePresets.All.Select(preset => (preset.Id, preset.Name)).SequenceEqual(expected));
            Assert.Equal(expected.Length, AppearancePresets.All.Select(preset => preset.Id).Distinct().Count());
            Assert.Equal(expected.Length, AppearancePresets.All.Select(preset => preset.Name).Distinct().Count());
            foreach (var preset in AppearancePresets.All)
            {
                Assert.True(preset.Name.Any(character => character is >= '\u4E00' and <= '\u9FFF'), preset.Id + " 缺中文名称");
                Assert.False(preset.Name.Any(char.IsAsciiLetter), preset.Id + " 显示名仍包含拉丁字母");
                Assert.Equal(preset, AppearancePresets.Find(" " + preset.Id.ToUpperInvariant() + " "), preset.Id);
                Assert.True(preset.For(true).IsDark, preset.Name);
                Assert.False(preset.For(false).IsDark, preset.Name);
                Assert.True(preset.For(true).Colors.Window != preset.For(false).Colors.Window, preset.Name);
                Assert.Equal(preset.Id, AppearancePresets.Normalize(preset.Id.ToUpperInvariant()));
            }
            foreach (var dark in new[] { true, false })
                Assert.Equal(expected.Length, AppearancePresets.All.Select(preset =>
                    (preset.For(dark).Colors.Window, preset.For(dark).Colors.Accent)).Distinct().Count(), "主题具有不同底色或强调色");
            Assert.Equal(UiThemes.Default, AppearancePresets.Resolve("").For(true));
            Assert.Equal(UiThemes.System(false), AppearancePresets.Resolve("").For(false));
            Assert.Equal("catppuccin", new UiAppearanceProfile { Preset = " Catppuccin " }.Normalize().Preset);
            foreach (var (id, window, accent) in new[]
            {
                ("ayu", "#10151D", "#F0B35D"), ("catppuccin", "#1E1E2E", "#C8A6F7"),
                ("dracula", "#24252F", "#F48BC6"), ("everforest", "#222C28", "#AFCD92"),
                ("github", "#10151C", "#78B7FF"), ("gruvbox", "#272522", "#D8AE62"),
                ("nord", "#272E3B", "#91CAD4")
            })
            {
                var stored = SettingsMigration.FromStrictJson(
                    "{\"SchemaVersion\":30,\"Ui\":{\"Appearance\":{\"Shared\":{\"Preset\":\"" + id + "\"}}}}", "无效备份");
                var theme = AppearancePalette.Resolve(stored.Ui, true);
                Assert.Equal(id, stored.Ui.Appearance.Shared.Preset);
                Assert.Equal(window, theme.Colors.Window.ToRgbHex(), id);
                Assert.Equal(accent, theme.Colors.Accent.ToRgbHex(), id);
            }
            foreach (var invalid in new string?[] { null, "unknown", "midnight" })
            {
                Assert.Equal("", new UiAppearanceProfile { Preset = invalid! }.Normalize().Preset);
                Assert.Equal(AppearancePresets.All[0], AppearancePresets.Resolve(invalid));
                Assert.Null(AppearancePresets.Find(invalid));
            }
        });
        TestHarness.Test("主题预设：全部深浅色板的正文、辅助文字、按钮和状态角色保持可读层级", () =>
        {
            foreach (var preset in AppearancePresets.All)
                foreach (var dark in new[] { false, true })
                {
                    var theme = preset.For(dark);
                    Readable(theme, preset.Name);
                    // 内置色样可以挑选高对比度的色对。自定义色样忠实反映用户实际的强调色与背景色。
                    Assert.True(ThemeColor.Contrast(theme.Colors.Accent, theme.Colors.Window) >= 4.5,
                        $"{preset.Name} 深色={dark} 的 Aa 色样对比度不足");
                }
        });
        TestHarness.Test("主题预设：深浅各档保存重读与偏好导入保留预设和颜色覆盖，旧缺字段默认", () =>
        {
            using var dir = new FixtureDirectory();
            var paths = new AppPaths(dir.FullName);
            var store = new SettingsStore(paths, PassthroughSecretProtector.Instance);
            foreach (var preset in AppearancePresets.All)
            {
                var settings = new AppSettings();
                settings.Ui.Appearance = new UiAppearance
                {
                    SeparateModes = true,
                    Shared = new() { Preset = preset.Id, FontSize = 16 },
                    Dark = new() { Preset = preset.Id, Accent = "#ABCDEF", FontFamily = "Segoe UI" },
                    Light = new() { Preset = preset.Id, Foreground = "#234567", FontWeight = UiAppearanceProfile.SemiBold }
                };
                store.Save(settings);
                var loaded = store.LoadStrict();
                Assert.Equal(settings.Ui.Appearance, loaded.Ui.Appearance, preset.Name);
                Assert.Equal(settings.Ui.Appearance, SettingsMigration.FromJson(JsonSerializer.Serialize(loaded),
                    PassthroughSecretProtector.Instance).Ui.Appearance, preset.Name);
                var target = new AppSettings();
                SettingsPreferences.Apply(target, SettingsPreferences.ToBackupDocument(loaded));
                Assert.Equal(settings.Ui.Appearance, target.Ui.Appearance, preset.Name);
            }
            var old = SettingsMigration.FromStrictJson(
                """{"SchemaVersion":30,"Ui":{"Appearance":{"Shared":{"Accent":"#ABCDEF","FontSize":18}}}}""", "无效备份");
            Assert.Equal(new UiAppearanceProfile { Accent = "#ABCDEF", FontSize = 18 }, old.Ui.Appearance.Shared);
        });
        TestHarness.Test("主题预设：严格读取拒绝空值和未知值且保留文件，启动只修复失效预设", () =>
        {
            using var dir = new FixtureDirectory();
            var paths = new AppPaths(dir.FullName);
            paths.EnsureCreated();
            var store = new SettingsStore(paths, PassthroughSecretProtector.Instance);
            var backup = Path.Combine(dir.FullName, "bad-preset.json");
            foreach (var mode in new[] { "Shared", "Dark", "Light" })
                foreach (var invalid in new[] { "null", "\"unknown\"" })
                {
                    var json = "{\"SchemaVersion\":30,\"Ui\":{\"Appearance\":{\"" + mode
                        + "\":{\"Preset\":" + invalid + ",\"FontSize\":18}}}}";
                    File.WriteAllText(paths.SettingsFile, json);
                    File.WriteAllText(backup, json);
                    Assert.Throws<InvalidDataException>(() => store.LoadStrict(), mode + invalid);
                    Assert.Throws<InvalidDataException>(() => store.ReadBackup(backup), mode + invalid);
                    Assert.Equal(json, File.ReadAllText(paths.SettingsFile));
                    Assert.Equal(json, File.ReadAllText(backup));
                    var repaired = store.Load().Ui.Appearance;
                    var profile = mode == "Shared" ? repaired.Shared : mode == "Dark" ? repaired.Dark! : repaired.Light!;
                    Assert.Equal(new UiAppearanceProfile { FontSize = 18 }, profile);
                }
            const string wrongType = """{"SchemaVersion":30,"Ui":{"Appearance":{"Shared":{"Preset":42,"FontSize":17}}}}""";
            Assert.Throws<JsonException>(() => SettingsMigration.FromStrictJson(wrongType, "无效备份"));
            Assert.Equal(new UiAppearanceProfile { FontSize = 17 },
                SettingsMigration.FromJson(wrongType, PassthroughSecretProtector.Instance).Ui.Appearance.Shared);
        });
        TestHarness.Test("主题预设：预览与生效配色共用深浅基底，三色覆盖经对比度校准且不改原值", () =>
        {
            foreach (var preset in AppearancePresets.All)
                foreach (var dark in new[] { false, true })
                {
                    var profile = new UiAppearanceProfile { Preset = preset.Id };
                    var basis = preset.For(dark);
                    Assert.Equal(basis, AppearancePalette.Compose(profile, dark), preset.Name);
                    var ui = new UiSettings { AppearanceMode = UiThemes.ModeSystem, Appearance = new() { Shared = profile } };
                    Assert.Equal(basis, AppearancePalette.Resolve(ui, dark), preset.Name);
                    var fontOnly = profile with { FontFamily = "Segoe UI", FontSize = 20, FontWeight = UiAppearanceProfile.SemiBold };
                    Assert.Equal(basis, AppearancePalette.Compose(fontOnly, dark), preset.Name);
                    var inkOnly = AppearancePalette.Compose(profile with { Foreground = basis.Colors.Text.ToRgbHex() }, dark);
                    Assert.Equal(basis.Colors.Window, inkOnly.Colors.Window, "只改文字保留预设底色");
                    Assert.Equal(basis.Colors.Accent, inkOnly.Colors.Accent, "只改文字保留预设强调色");
                    var accentOnly = AppearancePalette.Compose(profile with { Accent = basis.Colors.Accent.ToRgbHex() }, dark);
                    Assert.Equal(basis.Colors.Window, accentOnly.Colors.Window, "只改强调色保留预设底色");
                    Assert.Equal(basis.Colors.Text, accentOnly.Colors.Text, "只改强调色保留预设文字");
                    foreach (var value in new[] { "#000000", "#FFFFFF", "#484848", "#FF0088" })
                    {
                        var custom = fontOnly with { Accent = value, Foreground = value, Background = value };
                        var applied = AppearancePalette.Compose(custom, dark);
                        Assert.Equal(value, custom.Accent);
                        Assert.Equal(value, custom.Foreground);
                        Assert.Equal(value, custom.Background);
                        Assert.Equal(preset.Id, custom.Preset);
                        Assert.Equal(UiAppearanceProfile.SemiBold, custom.FontWeight);
                        Assert.Equal(20, custom.FontSize);
                        Assert.Equal("Segoe UI", custom.FontFamily);
                        Readable(applied, preset.Name);
                    }
                    var legacy = UiThemes.Resolve("midnight");
                    if (preset.Id.Length > 0 && dark)
                    {
                        var customized = profile with { Background = legacy.Colors.Window.ToRgbHex() };
                        var expected = AppearancePalette.Compose(customized, true);
                        Assert.Equal(expected, AppearancePalette.Compose(customized, true, legacy.Id), "预设不受旧色板干扰");
                    }
                }
        });
    }

    private static void Readable(UiTheme theme, string preset)
    {
        var colors = theme.Colors;
        var label = preset + (theme.IsDark ? "/深色" : "/浅色");
        foreach (var surface in new[] { colors.Window, colors.Surface, colors.SurfaceAlt, colors.SurfaceElevated, colors.SurfaceHover })
            Ratio(colors.Text, surface, 4.5, "正文");
        foreach (var surface in new[] { colors.Window, colors.Surface, colors.SurfaceAlt })
        {
            Ratio(colors.TextDim, surface, 4.5, "辅助说明");
            Ratio(colors.Accent, surface, 3, "强调色");
            Ratio(colors.Danger, surface, 3, "危险色");
            Ratio(colors.Warning, surface, 3, "警告色");
            Ratio(colors.Info, surface, 3, "信息色");
        }
        foreach (var surface in new[] { colors.Window, colors.Surface }) Ratio(colors.TextFaint, surface, 3, "淡字");
        foreach (var surface in new[] { colors.AccentSoft, colors.InfoSoft, colors.WarningSoft }) Ratio(colors.Text, surface, 4.5, "状态浅底正文");
        Ratio(colors.TextOnAccent, colors.Accent, 4.5, "按钮文字");
        Ratio(colors.TextOnAccent, colors.AccentHover, 4, "悬停按钮文字");
        Ratio(colors.TextOnAccent, colors.AccentPressed, 4, "按下按钮文字");
        Ratio(colors.Info, colors.InfoSoft, 3, "信息图标");
        Ratio(colors.Warning, colors.WarningSoft, 3, "警告图标");
        Assert.True(colors.Window != colors.Surface && colors.Surface != colors.SurfaceAlt, label + " 面板层级");
        Assert.True(colors.Accent != colors.AccentHover && colors.Accent != colors.AccentPressed
            && colors.AccentHover != colors.AccentPressed, label + " 操作反馈色");
        Assert.Equal(theme.IsDark, colors.SurfaceHover.Luminance > colors.SurfaceAlt.Luminance, label + " 悬停层方向");

        void Ratio(ThemeColor front, ThemeColor back, double least, string role)
        {
            var ratio = ThemeColor.Contrast(front, back);
            Assert.True(ratio >= least, $"{label} {role} {front.ToRgbHex()}/{back.ToRgbHex()} 对比度 {ratio:0.00}:1，需要 {least:0.0}:1");
        }
    }

    private static string Color(UiSettings ui, string property)
    {
        var member = typeof(UiSettings).GetProperty(property, BindingFlags.Public | BindingFlags.Instance);
        Assert.True(member is not null, "外观颜色缺少持久化属性 " + property);
        return (string)member!.GetValue(ui)!;
    }
}
