using Momoka.Configuration;
using Momoka.Theming;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 「生成几套主题」，在没有窗口的地方压住。
/// <para>
/// 一套主题坏掉的样子不是崩溃，是某一行字看不见 —— 而这件事只有把整份角色表拿对比度量一遍才发现得了。
/// 覆盖五套固定主题及系统深浅两套的全部角色组合。这里只证明配色关系，真实界面仍需运行截图核对。
/// </para>
/// </summary>
internal static class ThemeTests
{
    public static void Register()
    {
        RegisterColor();
        RegisterCatalog();
        RegisterAppearance();
        RegisterProfiles();
        RegisterContrast();
        RegisterDerivation();
    }

    private static void RegisterColor()
    {
        Test("颜色：六位和八位都认，八位输出", () =>
        {
            Assert.Equal("#FF52B54B", ThemeColor.Parse("#52B54B").ToHex());
            Assert.Equal("#B40C0E11", ThemeColor.Parse("#B40C0E11").ToHex());
            Assert.Equal("#FF52B54B", ThemeColor.Parse("52B54B").ToHex());
        });

        Test("颜色：写坏的色值当场抛，不静悄悄回退", () =>
        {
            Assert.Throws<FormatException>(() => ThemeColor.Parse("#52B54"));
            Assert.Throws<FormatException>(() => ThemeColor.Parse(""));
            Assert.Throws<FormatException>(() => ThemeColor.Parse("#5"));
        });

        Test("颜色：兑色的两头就是两头，alpha 不动", () =>
        {
            var green = ThemeColor.Parse("#8052B54B");
            var white = ThemeColor.Rgb(0xFF, 0xFF, 0xFF);

            Assert.Equal(green, green.Mix(white, 0));
            Assert.Equal("#80FFFFFF", green.Mix(white, 1).ToHex());

            // 正中间：0x52 → 168.5，落在半档上，按 Math.Round 的默认规则取偶数 168 = 0xA8。
            Assert.Equal("#80A8DAA5", green.Mix(white, 0.5).ToHex());
        });

        Test("颜色：对比度的两个极端", () =>
        {
            var black = ThemeColor.Rgb(0, 0, 0);
            var white = ThemeColor.Rgb(0xFF, 0xFF, 0xFF);

            Assert.True(Math.Abs(ThemeColor.Contrast(black, white) - 21) < 0.01, "黑白应当是 21:1");
            Assert.True(Math.Abs(ThemeColor.Contrast(white, white) - 1) < 0.01, "同色应当是 1:1");
        });
    }

    private static void RegisterCatalog()
    {
        Test("主题目录：id 不重复、名字和说明都在", () =>
        {
            Assert.True(UiThemes.All.Count >= 4, $"只有 {UiThemes.All.Count} 套主题");
            Assert.Equal(UiThemes.All.Count, UiThemes.All.Select(theme => theme.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());

            foreach (var theme in UiThemes.All)
            {
                Assert.True(theme.Id.Length > 0, "有一套主题没有 id");
                Assert.True(theme.Name.Length > 0, $"{theme.Id} 没有名字");
                Assert.True(theme.Note.Length > 0, $"{theme.Id} 没有说明");
            }
        });

        Test("主题目录：五套固定深色与一个系统选项，已删除的晴昼不恢复", () =>
        {
            Assert.Equal(5, UiThemes.All.Count(theme => !theme.FollowsSystem));
            Assert.True(UiThemes.All.Where(theme => !theme.FollowsSystem).All(theme => theme.IsDark));
            Assert.Equal(1, UiThemes.All.Count(theme => theme.FollowsSystem));
            Assert.Equal(UiThemes.SystemId, UiThemes.System(true).Id);
            Assert.Equal(UiThemes.SystemId, UiThemes.System(false).Id);
            Assert.True(UiThemes.System(true).IsDark);
            Assert.False(UiThemes.System(false).IsDark);
            Assert.Null(UiThemes.Find("daylight"));
        });

        Test("主题目录：认不出来的 id 回落到默认那套", () =>
        {
            Assert.Equal(UiThemes.DefaultId, UiThemes.Resolve("并不存在的主题").Id);
            Assert.Equal(UiThemes.DefaultId, UiThemes.Resolve(null).Id);
            Assert.Equal(UiThemes.DefaultId, UiThemes.Default.Id);
            Assert.Null(UiThemes.Find("并不存在的主题"));

            // 大小写不敏感：这个 id 会被人手写进 settings.json。
            Assert.Equal(UiThemes.DefaultId, UiThemes.Resolve(UiThemes.DefaultId.ToUpperInvariant()).Id);
        });

        Test("主题目录：默认那套与 Palette.xaml 的影院底色和薄荷强调色一致", () =>
        {
            // 第一帧由 Theme/Palette.xaml 的字面值画，之后 ThemeHost 用这里的表盖上去。两份差得太远，
            // 启动就会闪一下颜色。窗口底色和强调色是最看得出来的两个，所以钉住它们。
            Assert.Equal("#FF0C1116", UiThemes.Default.Colors.Window.ToHex());
            Assert.Equal("#FF6EE7C5", UiThemes.Default.Colors.Accent.ToHex());
        });
    }

    private static void RegisterAppearance()
    {
        Test("选择模式：深色用色板、浅色用系统浅色、跟随系统随 Windows 深浅", () =>
        {
            var dark = UiThemes.Compose("midnight", UiThemes.ModeDark, systemDark: false);
            Assert.Equal("midnight", dark.Id);
            Assert.True(dark.IsDark);

            var light = UiThemes.Compose("midnight", UiThemes.ModeLight, systemDark: true);
            Assert.Equal(UiThemes.SystemId, light.Id);
            Assert.False(light.IsDark);
            Assert.Equal(UiThemes.System(false).Colors.Accent, light.Colors.Accent);

            var systemLight = UiThemes.Compose("midnight", UiThemes.ModeSystem, systemDark: false);
            Assert.Equal(UiThemes.SystemId, systemLight.Id);
            Assert.False(systemLight.IsDark);

            var systemDark = UiThemes.Compose("midnight", UiThemes.ModeSystem, systemDark: true);
            Assert.Equal("midnight", systemDark.Id);
            Assert.True(systemDark.IsDark);

            // 色板本身就是「跟随系统」时，深色档用系统深色配色，不再落到默认那套。
            var follows = UiThemes.Compose(UiThemes.SystemId, UiThemes.ModeDark, systemDark: false);
            Assert.Equal(UiThemes.SystemId, follows.Id);
            Assert.True(follows.IsDark);
        });

        Test("选择模式：认不出来的值、缺键与大小写都回深色", () =>
        {
            Assert.Equal(UiThemes.ModeDark, UiThemes.NormalizeMode(null));
            Assert.Equal(UiThemes.ModeDark, UiThemes.NormalizeMode(""));
            Assert.Equal(UiThemes.ModeDark, UiThemes.NormalizeMode("浅色"));
            Assert.Equal(UiThemes.ModeLight, UiThemes.NormalizeMode(" LIGHT "));
            Assert.Equal(UiThemes.ModeSystem, UiThemes.NormalizeMode("System"));
        });

        Test("主题：强调色始终取所选色板自带，不被 Windows 主题色顶掉", () =>
        {
            // 2026-11-16 晚用户报「薄荷影院不生效」：底色没问题，是强调色被 Windows 个性化里的灰色盖掉了。
            // 合成之后每套色板都该保住自己的签名色。
            var mint = UiThemes.Compose(UiThemes.DefaultId, UiThemes.ModeDark, systemDark: true);
            Assert.Equal("#FF6EE7C5", mint.Colors.Accent.ToHex());

            var midnight = UiThemes.Compose("midnight", UiThemes.ModeDark, systemDark: true);
            Assert.Equal("#FF4C8DF6", midnight.Colors.Accent.ToHex());

            var light = UiThemes.Compose("midnight", UiThemes.ModeLight, systemDark: true);
            Assert.Equal(UiThemes.System(false).Colors.Accent, light.Colors.Accent);
        });
    }

    private static void RegisterProfiles()
    {
        Test("外观：独立配色首次从共用复制，关闭与再次开启保留三份偏好", () =>
        {
            var shared = new UiAppearanceProfile { Accent = "#0987AB", FontFamily = "Segoe UI", FontSize = 16 };
            var value = new UiAppearance { Shared = shared }.WithSeparateModes(true);
            Assert.Equal(shared, value.For(true));
            Assert.Equal(shared, value.For(false));
            var dark = shared with { Accent = "#FFFFFF", FontWeight = UiAppearanceProfile.SemiBold };
            value = value.WithProfile(true, dark);
            Assert.Equal(shared, value.For(false));
            Assert.Equal(dark, value.For(true));
            value = value.WithSeparateModes(false);
            Assert.Equal(shared, value.For(true));
            value = value.WithProfile(false, new());
            Assert.Equal(new UiAppearanceProfile(), value.For(true));
            value = value.WithSeparateModes(true);
            Assert.Equal(dark, value.For(true));
            Assert.Equal(shared, value.For(false));
            value = value.WithProfile(true, new());
            Assert.Equal(new UiAppearanceProfile(), value.For(true));
            Assert.Equal(shared, value.For(false));
            Assert.Equal(16d, shared.Scale(14));
            Assert.True(shared.Scale(12) < shared.Scale(14) && shared.Scale(14) < shared.Scale(26));
        });
        Test("外观：三种模式与系统变化使用对应配色，默认角色保持原样", () =>
        {
            var ui = new UiSettings();
            Assert.Equal(UiThemes.Default, AppearancePalette.Resolve(ui, false));
            ui.AppearanceMode = UiThemes.ModeLight;
            Assert.Equal(UiThemes.System(false), AppearancePalette.Resolve(ui, true));
            ui.AppearanceMode = UiThemes.ModeSystem;
            ui.Appearance = ui.Appearance.WithSeparateModes(true)
                .WithProfile(true, new() { Accent = "#FFBBDD", Background = "#202020", Foreground = "#DDEEFF" })
                .WithProfile(false, new() { Accent = "#024678", Background = "#FBFBFA", Foreground = "#231313" });
            foreach (var dark in new[] { true, false, true })
            {
                var theme = AppearancePalette.Resolve(ui, dark);
                Assert.Equal(dark, theme.IsDark);
                var expected = ui.Appearance.For(dark);
                Assert.Equal(expected.Accent, theme.Colors.Accent.ToRgbHex());
                Assert.Equal(expected.Background, theme.Colors.Window.ToRgbHex());
                Assert.Equal(expected.Foreground, theme.Colors.Text.ToRgbHex());
            }
        });
        Test("外观：偏亮深色卡片上的状态图标和辅助说明保持可读", () =>
        {
            var theme = AppearancePalette.Compose(new() { Background = "#484848" }, true);
            var c = theme.Colors;
            Ratio(theme, "危险色", c.Danger, c.Surface, 3);
            Ratio(theme, "信息色", c.Info, c.Surface, 3);
            Ratio(theme, "实色卡片说明", c.TextDim, c.SurfaceAlt, 4.5);
        });
        Test("外观：浅色下自定义亮粉色时，已选分类的文字在柔光底上保持可读", () =>
        {
            var profile = new UiAppearanceProfile { Accent = "#FF0088" };
            var theme = AppearancePalette.Compose(profile, false);
            var c = theme.Colors;
            Ratio(theme, "选中分类文字", c.Accent, c.AccentSoft, 4.5);
            Ratio(theme, "选中分类悬停描边", c.Accent, c.Window, 3);
            Assert.Equal("#FF0088", profile.Accent);
            Assert.Equal(UiThemes.System(false), AppearancePalette.Compose(profile with { Accent = "" }, false));
        });
        Test("外观：浅色下只改文字时保留默认绿色，仅校正选中底色", () =>
        {
            var theme = AppearancePalette.Compose(new() { Foreground = "#112233" }, false);
            Assert.Equal(UiThemes.System(false).Colors.Accent, theme.Colors.Accent);
            Ratio(theme, "选中分类文字", theme.Colors.Accent, theme.Colors.AccentSoft, 4.5);
        });
        Test("外观：偏亮深色背景上的分类悬停后仍可读", () =>
        {
            var theme = AppearancePalette.Compose(new() { Background = "#484848", Accent = "#484848", Foreground = "#484848" }, true);
            Ratio(theme, "未选分类悬停文字", theme.Colors.Text, theme.Colors.SurfaceHover, 4.5);
        });
        Test("外观：极端颜色与跨模式共用不产生看不清的正文、次要文字、选中态或按钮", () =>
        {
            string[] colors = ["#000000", "#FFFFFF", "#777777", "#484848", "#FEFEFE", "#010101", "#123456", "#808080", "#FF0088", "#0033FF", "#FFEE00", "#00FF3C"];
            foreach (var dark in new[] { true, false })
                foreach (var background in colors)
                    foreach (var accent in colors)
                    {
                        var profile = new UiAppearanceProfile { Background = background, Accent = accent, Foreground = background };
                        var theme = AppearancePalette.Compose(profile, dark);
                        var c = theme.Colors;
                        Assert.Equal(background, profile.Background);
                        foreach (var surface in new[] { c.Window, c.Surface, c.SurfaceAlt, c.SurfaceElevated, c.SurfaceHover, c.AccentSoft, c.InfoSoft, c.WarningSoft })
                            Ratio(theme, "主要文字", c.Text, surface, 4.5);
                        Ratio(theme, "选中分类文字", c.Accent, c.AccentSoft, 4.5);
                        foreach (var surface in new[] { c.Window, c.Surface, c.SurfaceAlt })
                        {
                            Ratio(theme, "辅助说明", c.TextDim, surface, 4.5);
                            Ratio(theme, "淡字", c.TextFaint, surface, 3);
                            Ratio(theme, "强调标记", c.Accent, surface, 3);
                            Ratio(theme, "信息", c.Info, surface, 3);
                            Ratio(theme, "警告", c.Warning, surface, 3);
                            Ratio(theme, "危险", c.Danger, surface, 3);
                        }
                        Assert.True(c.Window != c.Surface && c.Surface != c.SurfaceAlt, $"{background} 面板层级消失");
                        Assert.True(c.Accent != c.AccentHover && c.Accent != c.AccentPressed && c.AccentHover != c.AccentPressed,
                            $"{accent} 强调按钮的悬停、按下和普通状态同色");
                        Ratio(theme, "提示图标", c.Info, c.InfoSoft, 3);
                        Ratio(theme, "警告图标", c.Warning, c.WarningSoft, 3);
                        Ratio(theme, "选中按钮", c.TextOnAccent, c.Accent, 4.5);
                        Ratio(theme, "悬停按钮", c.TextOnAccent, c.AccentHover, 4);
                        Ratio(theme, "按下按钮", c.TextOnAccent, c.AccentPressed, 4);
                    }
        });
    }

    private static void RegisterContrast()
    {
        Test("主题对比度：正文在窗口底和面上都够 4.5:1", () =>
        {
            foreach (var theme in RenderedThemes())
            {
                var colors = theme.Colors;
                Ratio(theme, "正文/窗口底", colors.Text, colors.Window, 4.5);
                Ratio(theme, "正文/面", colors.Text, colors.Surface, 4.5);
                Ratio(theme, "正文/次面", colors.Text, colors.SurfaceAlt, 4.5);
                Ratio(theme, "正文/浮起层", colors.Text, colors.SurfaceElevated, 4.5);
            }
        });

        Test("主题对比度：暗字够 4.5:1，最淡的字够 3:1", () =>
        {
            foreach (var theme in RenderedThemes())
            {
                var colors = theme.Colors;

                // 暗字是副标题、说明行，成段的正文，所以和正文同一条线。
                Ratio(theme, "暗字/面", colors.TextDim, colors.Surface, 4.5);
                Ratio(theme, "暗字/窗口底", colors.TextDim, colors.Window, 4.5);

                // 最淡的一档只用在单词和图标上，按大字号那条 3:1 量。
                Ratio(theme, "淡字/面", colors.TextFaint, colors.Surface, 3.0);
                Ratio(theme, "淡字/窗口底", colors.TextFaint, colors.Window, 3.0);
            }
        });

        Test("主题对比度：强调色上的字够 4.5:1，强调色自己够 3:1", () =>
        {
            foreach (var theme in RenderedThemes())
            {
                var colors = theme.Colors;

                // 一颗强调色按钮上的字。这一条是 OnAccent 那段挑深墨还是浅纸的全部理由。
                Ratio(theme, "按钮字/强调色", colors.TextOnAccent, colors.Accent, 4.5);
                Ratio(theme, "按钮字/强调色（悬停）", colors.TextOnAccent, colors.AccentHover, 4.0);
                Ratio(theme, "按钮字/强调色（按下）", colors.TextOnAccent, colors.AccentPressed, 4.0);

                // 强调色本身也当字和图标用：选中的侧边栏项、链接、进度条。
                Ratio(theme, "强调色/面", colors.Accent, colors.Surface, 3.0);
                Ratio(theme, "强调色/窗口底", colors.Accent, colors.Window, 3.0);

                // 信息条：强调色兑进底色那一层上面压正文。
                Ratio(theme, "正文/强调色浅底", colors.Text, colors.AccentSoft, 4.5);

                // 订阅详情操作排（2026-11-28）：信息色/警告色的浅底键上压正文与图标。
                // 正文门槛同信息条；图标当图形对象，按 3:1。角色色直接当字用只有 3.8–4.3:1，所以那里只用图标。
                Ratio(theme, "正文/信息色浅底", colors.Text, colors.InfoSoft, 4.5);
                Ratio(theme, "正文/警告色浅底", colors.Text, colors.WarningSoft, 4.5);
                Ratio(theme, "信息色/信息色浅底", colors.Info, colors.InfoSoft, 3.0);
                Ratio(theme, "警告色/警告色浅底", colors.Warning, colors.WarningSoft, 3.0);
            }
        });

        Test("主题对比度：三个状态色在面上读得出来", () =>
        {
            foreach (var theme in RenderedThemes())
            {
                var colors = theme.Colors;
                Ratio(theme, "危险色/面", colors.Danger, colors.Surface, 3.0);
                Ratio(theme, "警告色/面", colors.Warning, colors.Surface, 3.0);
                Ratio(theme, "信息色/面", colors.Info, colors.Surface, 3.0);
            }
        });
    }

    private static void RegisterDerivation()
    {
        Test("主题推导：每一层都真的和上一层分得开", () =>
        {
            foreach (var theme in RenderedThemes())
            {
                var colors = theme.Colors;

                // 一层和下一层撞成同一个值，界面上就是「侧边栏没了」「悬停没反应」这种说不清的坏。
                Assert.True(colors.Window != colors.Surface, $"{theme.Id}：窗口底和面同色");
                Assert.True(colors.Surface != colors.SurfaceAlt, $"{theme.Id}：面和次面同色");
                Assert.True(colors.SurfaceAlt != colors.SurfaceHover, $"{theme.Id}：次面和悬停同色");
                Assert.True(colors.SurfaceAlt != colors.Border, $"{theme.Id}：次面和边框同色");
                Assert.True(colors.Border != colors.BorderStrong, $"{theme.Id}：两档边框同色");
                Assert.True(colors.Accent != colors.AccentHover, $"{theme.Id}：强调色和悬停同色");
                Assert.True(colors.Accent != colors.AccentPressed, $"{theme.Id}：强调色和按下同色");
            }
        });

        Test("主题推导：深色主题里悬停更亮，浅色主题里更暗", () =>
        {
            foreach (var theme in RenderedThemes())
            {
                var colors = theme.Colors;
                var brighter = colors.SurfaceHover.Luminance > colors.SurfaceAlt.Luminance;
                Assert.Equal(theme.IsDark, brighter);

                var elevated = colors.SurfaceElevated.Luminance > colors.Surface.Luminance;
                Assert.Equal(theme.IsDark, elevated);
            }
        });

        Test("主题推导：遮罩是半透明的，别的角色都不是", () =>
        {
            foreach (var theme in RenderedThemes())
            {
                var colors = theme.Colors;
                Assert.True(colors.Scrim.A < 0xFF, $"{theme.Id}：遮罩不透明，对话框背后会整片糊掉");
                Assert.True(colors.AccentMuted.A < 0xFF, $"{theme.Id}：半透明强调色不透明");
                Assert.Equal((byte)0xFF, colors.Surface.A);
                Assert.Equal((byte)0xFF, colors.Text.A);
                Assert.Equal((byte)0xFF, colors.Accent.A);
            }
        });
    }

    private static IEnumerable<UiTheme> RenderedThemes() => [.. UiThemes.All, UiThemes.System(false)];

    /// <summary>量一对颜色，不够就把是哪套主题、哪一对、差多少一起说出来。</summary>
    private static void Ratio(UiTheme theme, string what, ThemeColor front, ThemeColor back, double least)
    {
        var ratio = ThemeColor.Contrast(front, back);
        Assert.True(ratio >= least,
            $"{theme.Id}（{theme.Name}）{what}：{front.ToHex()} 压在 {back.ToHex()} 上只有 {ratio:0.00}:1，要 {least:0.0}:1");
    }
}
