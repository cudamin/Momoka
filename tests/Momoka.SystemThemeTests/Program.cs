using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Shell;
using Momoka.Theming;
using Windows.UI;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class Program
{
    private static int Main()
    {
        var palette = new ResourceDictionary { Source = new Uri("ms-appx:///Theme/Palette.xaml") };
        foreach (var name in new[] { "Dark", "Light", "HighContrast" })
            palette.ThemeDictionaries[name] = new ResourceDictionary
            {
                ["EgWindowBrush"] = new SolidColorBrush(Color.FromArgb(255, 1, 2, 3)),
                ["EgScrimBrush"] = new SolidColorBrush(Color.FromArgb(255, 4, 5, 6)),
                ["EgMediaScrimBrush"] = new SolidColorBrush(Color.FromArgb(255, 7, 8, 9)),
                ["EgMediaRatingForegroundBrush"] = new SolidColorBrush(Color.FromArgb(255, 9, 8, 7)),
                ["EgMediaInfoBrush"] = new SolidColorBrush(Color.FromArgb(255, 11, 12, 13)),
                ["EgMediaAccentBrush"] = new SolidColorBrush(Color.FromArgb(255, 11, 12, 13)),
                ["EgMediaDangerBrush"] = new SolidColorBrush(Color.FromArgb(255, 11, 12, 13)),
                ["EgMediaWarningBrush"] = new SolidColorBrush(Color.FromArgb(255, 11, 12, 13)),
                ["EgPosterWatchedBrush"] = new SolidColorBrush(Color.FromArgb(255, 11, 12, 13)),
                ["EgPosterFavoriteBrush"] = new SolidColorBrush(Color.FromArgb(255, 11, 12, 13)),
                ["EgTextOnWarningBrush"] = new SolidColorBrush(Color.FromArgb(255, 11, 12, 13)),
                // 「透明效果」关掉时这两支要落成实色；首帧浓度与 ThemeHost 的常量成对。
                ["EgCanvasBrush"] = new SolidColorBrush(Color.FromArgb(0x99, 1, 2, 3)),
                ["EgSidebarBrush"] = new SolidColorBrush(Color.FromArgb(0xD9, 1, 2, 3)),
                ["EgFrostBrush"] = new AcrylicBrush()
            };
        foreach (var (key, role, _) in MediaRoleSamples.Captions)
        {
            var shared = new SolidColorBrush(Color.FromArgb(255, 11, 12, 13));
            palette[key] = shared;
            foreach (var name in new[] { "Light", "Dark" })
                ((ResourceDictionary)palette.ThemeDictionaries[name])[role] = shared;
        }
        Application.Current.Resources.MergedDictionaries.Add(palette);
        Test("媒体色首帧按目标字典解析，拒绝错误键，运行时回切不丢弃画刷", () =>
        {
            Reset(false);
            foreach (var theme in new[] { "Light", "Dark", "Light" })
            {
                var dark = theme == "Dark";
                ThemeHost.Apply(new UiSettings { AppearanceMode = dark ? UiThemes.ModeLight : UiThemes.ModeDark });
                var entries = (ResourceDictionary)palette.ThemeDictionaries[theme];
                foreach (var (key, role, expected) in MediaRoleSamples.Captions)
                {
                    var color = (Color)new PaletteRoleExtension { Theme = theme, Role = role }.Evaluate();
                    Assert.Equal(expected, Hex(color), key);
                    Assert.True(ReferenceEquals(palette[key], entries[role]));
                    Assert.Equal(expected, Hex(((SolidColorBrush)entries[role]).Color));
                }
                var old = MediaRoleSamples.Colors.ToDictionary(item => item.Key, item => entries[item.Key]);
                foreach (var (key, night, day) in MediaRoleSamples.Colors)
                {
                    var color = (Color)new PaletteRoleExtension { Theme = theme, Role = key }.Evaluate();
                    Assert.Equal(dark ? night : day, Hex(color), key);
                }
                ThemeHost.Apply(new UiSettings { AppearanceMode = dark ? UiThemes.ModeDark : UiThemes.ModeLight });
                foreach (var (key, night, day) in MediaRoleSamples.Colors)
                {
                    Assert.True(ReferenceEquals(old[key], entries[key]), key);
                    Assert.Equal(dark ? night : day, Hex(((SolidColorBrush)entries[key]).Color), key);
                }
            }
            foreach (var theme in new[] { "", "HighContrast", "light" })
                Assert.Throws<ArgumentException>(() => new PaletteRoleExtension { Theme = theme, Role = "EgMediaScrimBrush" }.Evaluate());
            foreach (var key in new[] { "", "EgMediaUnknownBrush", "EgMediaScrimColor" })
                Assert.Throws<ArgumentException>(() => new PaletteRoleExtension { Theme = "Dark", Role = key }.Evaluate());

            static string Hex(Color color) => $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
        });
        Test("媒体遮罩：切换与恢复配色保持海报对比，页面遮罩仍切档，高对比度不覆盖", () =>
        {
            Reset(false);
            var settings = new UiSettings { AppearanceMode = UiThemes.ModeSystem, TransparencyEffects = false };
            ThemeHost.Apply(settings);
            Check(false);
            var restore = ThemeHost.Capture();
            ThemeHost.Apply("midnight");
            Check(true);
            restore();
            Check(false);
            SetDark(true);
            ThemeHost.RefreshSystemTheme();
            Check(true);
            ThemeHost.Apply(new UiSettings
            {
                AppearanceMode = UiThemes.ModeLight,
                Appearance = new() { Shared = new() { Background = "#FDFBF4" } },
                TransparencyEffects = true
            });
            Check(false);

            void Check(bool dark)
            {
                Assert.Equal(dark, ThemeHost.Current.IsDark);
                foreach (var name in new[] { "Dark", "Light" })
                {
                    var roles = (ResourceDictionary)palette.ThemeDictionaries[name];
                    Assert.False(ReferenceEquals(roles["EgScrimBrush"], roles["EgMediaScrimBrush"]));
                    Assert.Equal(ThemeHost.ToColor(UiThemes.System(dark).Colors.Scrim), ThemeHost.ColorOf(name, "EgScrimBrush"));
                    Assert.Equal(ThemeHost.ToColor(UiThemes.System(true).Colors.Scrim), ThemeHost.ColorOf(name, "EgMediaScrimBrush"));
                    Assert.Equal(Color.FromArgb(255, 0xFF, 0xCD, 0x60), ThemeHost.ColorOf(name, "EgMediaRatingForegroundBrush"));
                }
                Assert.Equal(Color.FromArgb(255, 4, 5, 6), ThemeHost.ColorOf("HighContrast", "EgScrimBrush"));
                Assert.Equal(Color.FromArgb(255, 7, 8, 9), ThemeHost.ColorOf("HighContrast", "EgMediaScrimBrush"));
                Assert.Equal(Color.FromArgb(255, 9, 8, 7), ThemeHost.ColorOf("HighContrast", "EgMediaRatingForegroundBrush"));
            }
        });
        Test("媒体执行色随主题与强调色实时更新，保持实心洗版图标与系统角色", () =>
        {
            Reset(false);
            var names = new[] { "EgMediaInfoBrush", "EgMediaAccentBrush", "EgMediaDangerBrush", "EgMediaWarningBrush", "EgTextOnWarningBrush" };
            var retained = ((ResourceDictionary)palette.ThemeDictionaries["Dark"])["EgMediaAccentBrush"];
            var white = ThemeColor.Parse("#FFFFFF");
            var dark = ThemeColor.Parse("#000000");
            var reference = white.Mix(ThemeColor.Parse("#0C0E11"), 180d / 255);
            ThemeHost.Apply(new UiSettings { AppearanceMode = UiThemes.ModeDark });
            Check();
            var restore = ThemeHost.Capture();
            foreach (var mode in new[] { UiThemes.ModeLight, UiThemes.ModeDark })
                foreach (var accent in new[] { "", "#111111", "#33FF66", "#FFFFFF", "#3169B7", "#AA1188" })
                {
                    ThemeHost.Apply(new UiSettings { AppearanceMode = mode, Appearance = new() { Shared = new() { Accent = accent } } });
                    Check();
                }
            restore();
            Check();

            void Check()
            {
                Assert.True(ReferenceEquals(retained, ((ResourceDictionary)palette.ThemeDictionaries["Dark"])["EgMediaAccentBrush"]));
                var colors = ThemeHost.Current.Colors;
                var inputs = new[] { colors.Info, colors.Accent, colors.Danger, colors.Warning };
                foreach (var key in names)
                {
                    Assert.Equal(Color.FromArgb(255, 11, 12, 13), ThemeHost.ColorOf("HighContrast", key));
                    var value = ThemeHost.ColorOf("Dark", key) ?? throw new InvalidOperationException(key);
                    Assert.Equal(value, ThemeHost.ColorOf("Light", key));
                    Assert.Equal((byte)255, value.A);
                    var ink = ThemeColor.Rgb(value.R, value.G, value.B);
                    if (key == "EgTextOnWarningBrush")
                    {
                        Assert.True(ThemeColor.Contrast(ink, colors.Warning) >= 4.5);
                        continue;
                    }
                    Assert.True(ThemeColor.Contrast(ink, reference) >= 4.8 && ThemeColor.Contrast(ink, dark) >= 4.8);
                    var input = inputs[Array.IndexOf(names, key)];
                    if (ThemeColor.Contrast(input, reference) >= 4.8) Assert.Equal(input, ink);
                    else Assert.True(ink.R >= input.R && ink.G >= input.G && ink.B >= input.B && ink != white);
                }
            }
        });
        Test("已看和收藏选中图标随自定义主题更新，在黑白海报上都可读，保留系统窗口文字色", () =>
        {
            Reset(false);
            var bright = ThemeColor.Parse("#797A7C");
            var dim = ThemeColor.Parse("#060709");
            var black = ThemeColor.Parse("#000000");
            Assert.True(ThemeColor.Contrast(black, bright) >= 3 && ThemeColor.Contrast(black, dim) < 3);
            foreach (var mode in new[] { UiThemes.ModeLight, UiThemes.ModeDark })
                foreach (var accent in new[] { "#000000", "#3169B7", "#FFFFFF", "#AA1188" })
                {
                    ThemeHost.Apply(new UiSettings { AppearanceMode = mode, Appearance = new() { Shared = new() { Accent = accent } } });
                    foreach (var key in new[] { "EgPosterWatchedBrush", "EgPosterFavoriteBrush" })
                    {
                        var value = ThemeHost.ColorOf("Dark", key) ?? throw new InvalidOperationException(key);
                        Assert.Equal(value, ThemeHost.ColorOf("Light", key));
                        Assert.Equal(Color.FromArgb(255, 11, 12, 13), ThemeHost.ColorOf("HighContrast", key));
                        Assert.Equal((byte)255, value.A);
                        var ink = ThemeColor.Rgb(value.R, value.G, value.B);
                        Assert.True(ThemeColor.Contrast(ink, bright) >= 3 && ThemeColor.Contrast(ink, dim) >= 3, key);
                        if (key == "EgPosterWatchedBrush" && mode == UiThemes.ModeLight && accent == "#000000")
                            Assert.Equal("#DFDFDF", ink.ToRgbHex());
                        if (key == "EgPosterWatchedBrush" && mode == UiThemes.ModeDark && accent == "#FFFFFF")
                            Assert.Equal("#FFFFFF", ink.ToRgbHex());
                    }
                }
        });
        Test("主题：原生开关和列表选中指示复用常驻画刷，高对比度跟随系统", () =>
        {
            var file = Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "Palette.xaml");
            System.Xml.Linq.XName key = "{http://schemas.microsoft.com/winfx/2006/xaml}Key";
            var dictionaries = System.Xml.Linq.XDocument.Load(file).Descendants()
                .Where(node => node.Name.LocalName == "ResourceDictionary" && node.Attribute(key) is not null)
                .ToDictionary(node => node.Attribute(key)!.Value);
            foreach (var theme in new[] { "Dark", "Light", "HighContrast" })
            {
                var entries = dictionaries[theme].Elements().ToDictionary(item => item.Attribute(key)!.Value);
                foreach (var (state, role) in new[] { ("", "Default"), ("PointerOver", "Secondary"),
                    ("Pressed", "Tertiary"), ("Disabled", "Disabled") })
                {
                    Alias($"ToggleSwitchFillOn{state}", $"AccentFillColor{role}Brush");
                    Alias($"ToggleSwitchStrokeOn{state}", $"AccentFillColor{role}Brush");
                    if (state != "Disabled") Alias($"ToggleSwitchKnobFillOn{state}", "TextOnAccentFillColorPrimaryBrush");
                    Alias($"ListViewItemSelectionIndicator{state}Brush",
                        state == "Disabled" ? "AccentFillColorDisabledBrush" : "AccentFillColorDefaultBrush");
                }

                void Alias(string name, string target)
                {
                    if (theme == "HighContrast")
                    {
                        Assert.False(entries.ContainsKey(name), name);
                        return;
                    }
                    Assert.True(entries.TryGetValue(name, out var alias), $"{theme}/{name}");
                    Assert.Equal("StaticResource", alias!.Name.LocalName, name);
                    Assert.Equal(target, (string?)alias.Attribute("ResourceKey"), name);
                    Assert.True(alias.ElementsBeforeSelf().Contains(entries[target]), target);
                    Assert.True(ThemeHost.BrushKeys.Contains(target), target);
                }
            }
        });
        Test("主题：调色板每个 Eg 画刷角色都由 ThemeHost 涂色或明确系统管理", () =>
        {
            var file = Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "Palette.xaml");
            System.Xml.Linq.XName key = "{http://schemas.microsoft.com/winfx/2006/xaml}Key";
            var dictionaries = System.Xml.Linq.XDocument.Load(file).Descendants()
                .Where(node => node.Name.LocalName == "ResourceDictionary" && node.Attribute(key) is not null)
                .ToDictionary(node => node.Attribute(key)!.Value);
            var painted = ThemeHost.BrushKeys.ToHashSet(StringComparer.Ordinal);
            bool SystemManaged(string name) => name == "EgDetailContentLayerBrush"
                && new[] { "Dark", "Light", "HighContrast" }.All(theme =>
                    dictionaries.TryGetValue(theme, out var dictionary)
                    && dictionary.Elements().FirstOrDefault(item => (string?)item.Attribute(key) == name) is { } brush
                    && brush.Name.LocalName == "SolidColorBrush"
                    && ((string?)brush.Attribute("Color") ?? "").StartsWith("{ThemeResource ", StringComparison.Ordinal));
            foreach (var theme in new[] { "Dark", "Light" })
            {
                var keys = dictionaries[theme].Elements().Select(item => item.Attribute(key)!.Value).ToHashSet(StringComparer.Ordinal);
                var unpainted = keys.Where(name => name.StartsWith("Eg", StringComparison.Ordinal)
                        && name.EndsWith("Brush", StringComparison.Ordinal)
                        && !painted.Contains(name) && !SystemManaged(name))
                    .Order().ToArray();
                Assert.True(unpainted.Length == 0, $"{theme} 调色板有 ThemeHost 不涂的角色：{string.Join("、", unpainted)}");
                var absent = painted.Where(name => !keys.Contains(name)).Order().ToArray();
                Assert.True(absent.Length == 0, $"{theme} 调色板缺 ThemeHost 要涂的键：{string.Join("、", absent)}");
            }
        });
        Test("透明效果：关掉时画布与侧栏落成实色、亚克力走回退；重新打开恢复浓度", () =>
        {
            Reset(true);
            var dark = (ResourceDictionary)palette.ThemeDictionaries["Dark"];
            var frosted = (AcrylicBrush)dark["EgFrostBrush"];

            ThemeHost.Apply(new Momoka.Configuration.UiSettings { TransparencyEffects = false });
            Assert.Equal(255, ThemeHost.ColorOf("Dark", "EgCanvasBrush")!.Value.A);
            Assert.Equal(255, ThemeHost.ColorOf("Dark", "EgSidebarBrush")!.Value.A);
            Assert.True(frosted.AlwaysUseFallback, "亚克力没有走回退色");

            ThemeHost.Apply(new Momoka.Configuration.UiSettings());
            Assert.Equal(0x99, ThemeHost.ColorOf("Dark", "EgCanvasBrush")!.Value.A);
            Assert.Equal(0xD9, ThemeHost.ColorOf("Dark", "EgSidebarBrush")!.Value.A);
            Assert.False(frosted.AlwaysUseFallback, "透明效果重新打开后亚克力仍停回退色");
        });
        Test("系统主题：启动读取当前模式，稳定ID同步所有根与两份角色，高对比度不覆盖", () =>
        {
            Reset(false);
            var first = new FrameworkElement();
            var second = new FrameworkElement();
            ThemeHost.Register(first);
            ThemeHost.Register(second);
            var darkBrush = ThemeHost.ColorOf("HighContrast", "EgWindowBrush");
            ThemeHost.Apply("SYSTEM");
            Assert.Equal(UiThemes.SystemId, ThemeHost.Current.Id);
            Assert.False(ThemeHost.Current.IsDark);
            Assert.Equal(ElementTheme.Light, first.RequestedTheme);
            Assert.Equal(ElementTheme.Light, second.RequestedTheme);
            Assert.Equal(ThemeHost.ToColor(UiThemes.System(false).Colors.Window), ThemeHost.ColorOf("Dark", "EgWindowBrush"));
            Assert.Equal(ThemeHost.ColorOf("Dark", "EgWindowBrush"), ThemeHost.ColorOf("Light", "EgWindowBrush"));
            Assert.Equal(darkBrush, ThemeHost.ColorOf("HighContrast", "EgWindowBrush"));
            var late = new FrameworkElement();
            ThemeHost.Register(late);
            Assert.Equal(ElementTheme.Light, late.RequestedTheme);
        });
        Test("系统主题：后台突发通知只排一次，UI执行时读取最新模式并同步云母通知", () =>
        {
            Reset(true);
            ThemeHost.Apply(UiThemes.SystemId);
            var changed = 0;
            void OnChanged(UiTheme theme) => changed++;
            ThemeHost.Changed += OnChanged;
            try
            {
                var reads = UISettings.Reads;
                var worker = new Thread(() => { SetDark(false); UISettings.Notify(); UISettings.Notify(); });
                worker.Start();
                worker.Join();
                Assert.True(ThemeHost.Current.IsDark);
                Assert.Equal(reads, UISettings.Reads);
                Assert.Equal(1, DispatcherQueue.Current.Pending);
                DispatcherQueue.Current.Drain();
                Assert.False(ThemeHost.Current.IsDark);
                Assert.Equal(1, changed);
                UISettings.Notify();
                DispatcherQueue.Current.Drain();
                Assert.Equal(1, changed);
                SetDark(true);
                UISettings.Notify();
                SetDark(false);
                DispatcherQueue.Current.Drain();
                Assert.False(ThemeHost.Current.IsDark);
                Assert.Equal(1, changed);
            }
            finally { ThemeHost.Changed -= OnChanged; }
        });
        Test("系统主题：切回固定主题撤销观察及旧队列，重选系统读取最新值", () =>
        {
            Reset(true);
            ThemeHost.Apply(UiThemes.SystemId);
            SetDark(false);
            UISettings.Notify();
            ThemeHost.Apply("midnight");
            DispatcherQueue.Current.Drain();
            Assert.Equal("midnight", ThemeHost.Current.Id);
            Assert.Equal(0, UISettings.Instances.Sum(instance => instance.Subscribers));
            UISettings.Notify();
            Assert.Equal(0, DispatcherQueue.Current.Pending);
            ThemeHost.Apply(UiThemes.SystemId);
            Assert.False(ThemeHost.Current.IsDark);
            Assert.Equal(1, UISettings.Instances.Sum(instance => instance.Subscribers));
        });
        Test("系统主题：拒绝或抛错的队列可在下次通知重试，停止后旧回调无效", () =>
        {
            Reset(true);
            ThemeHost.Apply(UiThemes.SystemId);
            SetDark(false);
            DispatcherQueue.Current.Reject = true;
            UISettings.Notify();
            DispatcherQueue.Current.Reject = false;
            DispatcherQueue.Current.Throw = true;
            UISettings.Notify();
            DispatcherQueue.Current.Throw = false;
            UISettings.Notify();
            Assert.Equal(1, DispatcherQueue.Current.Pending);
            DispatcherQueue.Current.Drain();
            Assert.False(ThemeHost.Current.IsDark);
            SetDark(true);
            UISettings.Notify();
            ThemeHost.StopSystemWatch();
            ThemeHost.StopSystemWatch();
            DispatcherQueue.Current.Drain();
            Assert.False(ThemeHost.Current.IsDark);
            Assert.Equal(0, UISettings.Instances.Sum(instance => instance.Subscribers));
        });
        Test("系统主题：读取失败保留最近配色，恢复读取可继续切换，订阅失败不阻塞选择", () =>
        {
            Reset(false);
            ThemeHost.Apply(UiThemes.SystemId);
            UISettings.FailRead = true;
            SetDark(true);
            UISettings.Notify();
            DispatcherQueue.Current.Drain();
            Assert.False(ThemeHost.Current.IsDark);
            UISettings.FailRead = false;
            UISettings.Notify();
            DispatcherQueue.Current.Drain();
            Assert.True(ThemeHost.Current.IsDark);
            Reset(false);
            UISettings.FailSubscribe = true;
            ThemeHost.Apply(UiThemes.SystemId);
            Assert.False(ThemeHost.Current.IsDark);
        });
        Test("主题：嵌套弹窗轮色后按当前系统恢复独立配色和字体，固定色板恢复透明度", () =>
        {
            Reset(false);
            var ui = new UiSettings
            {
                AppearanceMode = UiThemes.ModeSystem,
                TransparencyEffects = false,
                Appearance = new()
                {
                    SeparateModes = true,
                    Dark = new() { Background = "#19182C", FontSize = 20 },
                    Light = new() { Background = "#FFFAFA", FontSize = 12 }
                }
            };
            var text = new TextBlock();
            InterfaceTypography.SetEnabled(text, true);
            text.Load();
            ThemeHost.Apply(ui);
            Assert.Equal(12d, text.FontSize);
            var restore = ThemeHost.Capture();
            ThemeHost.Apply(UiThemes.Default, true);
            var restoreInner = ThemeHost.Capture();
            ThemeHost.Apply(new UiSettings { AppearanceMode = UiThemes.ModeLight, TransparencyEffects = false });
            SetDark(true);
            restoreInner();
            Assert.True(ThemeHost.TransparencyEnabled);
            Assert.Equal(UiThemes.Default, ThemeHost.Current);
            Assert.Equal(14d, text.FontSize);
            restore();
            Assert.False(ThemeHost.TransparencyEnabled);
            Assert.Equal(20d, text.FontSize);
            Assert.Equal("#19182C", ThemeHost.Current.Colors.Window.ToRgbHex());
            SetDark(false);
            ThemeHost.RefreshSystemTheme();
            Assert.Equal(12d, text.FontSize);
            Assert.Equal("#FFFAFA", ThemeHost.Current.Colors.Window.ToRgbHex());
            text.Unload();
        });
        Test("系统主题：订阅失败时窗口消息补齐深浅分档切换，固定模式与重复消息不重绘", () =>
        {
            Reset(false);
            UISettings.FailSubscribe = true;
            var ui = new UiSettings
            {
                AppearanceMode = UiThemes.ModeSystem,
                Appearance = new()
                {
                    SeparateModes = true,
                    Dark = new() { Background = "#19182C", FontSize = 20 },
                    Light = new() { Background = "#FFFAFA", FontSize = 12 }
                }
            };
            var text = new TextBlock();
            InterfaceTypography.SetEnabled(text, true);
            text.Load();
            ThemeHost.Apply(ui);
            Assert.Equal(0, UISettings.Instances.Sum(instance => instance.Subscribers));
            Assert.False(ThemeHost.Current.IsDark);
            Assert.Equal(12d, text.FontSize);

            var changed = 0;
            void OnChanged(UiTheme _) => changed++;
            ThemeHost.Changed += OnChanged;
            try
            {
                SetDark(true);
                UISettings.Notify();
                DispatcherQueue.Current.Drain();
                UISettings.FailRead = true;
                ThemeHost.RefreshSystemTheme();
                Assert.False(ThemeHost.Current.IsDark);
                Assert.Equal(0, changed);
                UISettings.FailRead = false;
                ThemeHost.RefreshSystemTheme();
                Assert.True(ThemeHost.Current.IsDark, "Windows 已切至深色，应用仍然显示浅色");
                Assert.Equal("#19182C", ThemeHost.Current.Colors.Window.ToRgbHex());
                Assert.Equal(20d, text.FontSize);
                Assert.Equal(1, changed);
                ThemeHost.RefreshSystemTheme();
                Assert.Equal(1, changed);

                SetDark(false);
                ThemeHost.RefreshSystemTheme();
                Assert.False(ThemeHost.Current.IsDark);
                Assert.Equal("#FFFAFA", ThemeHost.Current.Colors.Window.ToRgbHex());
                Assert.Equal(12d, text.FontSize);
                Assert.Equal(2, changed);

                ui.AppearanceMode = UiThemes.ModeLight;
                ThemeHost.Apply(ui);
                var reads = UISettings.Reads;
                SetDark(true);
                ThemeHost.RefreshSystemTheme();
                Assert.Equal(reads, UISettings.Reads);
                Assert.False(ThemeHost.Current.IsDark);
                Assert.Equal(12d, text.FontSize);
                Assert.Equal(3, changed);
            }
            finally
            {
                ThemeHost.Changed -= OnChanged;
                text.Unload();
            }
        });
        Test("系统主题：同一切换的窗口广播和已排队的系统事件只应用一次", () =>
        {
            Reset(true);
            ThemeHost.Apply(new UiSettings { AppearanceMode = UiThemes.ModeSystem });
            var changed = 0;
            void OnChanged(UiTheme _) => changed++;
            ThemeHost.Changed += OnChanged;
            try
            {
                SetDark(false);
                UISettings.Notify();
                ThemeHost.RefreshSystemTheme();
                Assert.False(ThemeHost.Current.IsDark);
                DispatcherQueue.Current.Drain();
                Assert.Equal(1, changed);
                ThemeHost.StopSystemWatch();
                SetDark(true);
                ThemeHost.RefreshSystemTheme();
                Assert.False(ThemeHost.Current.IsDark);
                Assert.Equal(1, changed);
            }
            finally { ThemeHost.Changed -= OnChanged; }
        });
        Test("系统主题：弹窗附加注册随系统同步，播放信息可局部退出", () =>
        {
            Reset(true);
            var dialog = new FrameworkElement();
            ThemeHost.SetFollowChanges(dialog, true);
            ThemeHost.Apply(UiThemes.SystemId);
            SetDark(false);
            UISettings.Notify();
            DispatcherQueue.Current.Drain();
            Assert.Equal(ElementTheme.Light, dialog.RequestedTheme);
            ThemeHost.KeepDark(dialog);
            ThemeHost.Apply(UiThemes.SystemId);
            Assert.Equal(ElementTheme.Dark, dialog.RequestedTheme);
            var local = (ResourceDictionary)dialog.Resources.ThemeDictionaries["Dark"];
            Assert.Equal(ThemeHost.ToColor(UiThemes.Default.Colors.Surface), ((SolidColorBrush)local["EgSurfaceBrush"]).Color);
            Assert.Equal(ThemeHost.ToColor(UiThemes.Default.Colors.Text), ((SolidColorBrush)local["EgTextBrush"]).Color);
            Assert.True(ReferenceEquals(local["EgSurfaceBrush"], local["ContentDialogTopOverlay"]));
            Assert.True(ReferenceEquals(local["EgCardStrokeBrush"], local["ContentDialogSeparatorBorderBrush"]));
            Assert.False(dialog.Resources.ThemeDictionaries.ContainsKey("HighContrast"));
            ThemeHost.Apply("midnight");
            var midnight = new FrameworkElement();
            ThemeHost.KeepDark(midnight);
            var midnightRoles = (ResourceDictionary)midnight.Resources.ThemeDictionaries["Dark"];
            Assert.Equal(ThemeHost.ToColor(UiThemes.Resolve("midnight").Colors.Surface),
                ((SolidColorBrush)midnightRoles["EgSurfaceBrush"]).Color);
        });
        Test("系统主题：普通及下载弹窗继承主题登记，播放信息显式保留局部深色", () =>
        {
            var styles = System.Xml.Linq.XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "Styles.xaml"));
            var x = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
            var dialogStyles = styles.Descendants().Where(element => element.Name.LocalName == "Style"
                && ((string?)element.Attribute(x + "Key") == "EgDialogSurfaceStyle"
                    || (string?)element.Attribute("TargetType") == "local:MoviePilotDownloadDialog")).ToArray();
            Assert.Equal(2, dialogStyles.Length);
            Assert.Equal(1, dialogStyles.Count(style => (string?)style.Attribute(x + "Key") == "EgDialogSurfaceStyle"));
            Assert.Equal(1, dialogStyles.Count(style => (string?)style.Attribute("TargetType") == "local:MoviePilotDownloadDialog"));
            var keyed = styles.Descendants().Where(element => element.Name.LocalName == "Style" && element.Attribute(x + "Key") is not null)
                .ToDictionary(element => element.Attribute(x + "Key")!.Value, element => element);
            foreach (var style in dialogStyles)
            {
                var seen = new HashSet<System.Xml.Linq.XElement>();
                var current = style;
                string? follows = null;
                while (seen.Add(current))
                {
                    var setter = current.Elements().LastOrDefault(element => (string?)element.Attribute("Property") == "theme:ThemeHost.FollowChanges");
                    if (setter is not null) { follows = (string?)setter.Attribute("Value"); break; }
                    var parent = (string?)current.Attribute("BasedOn");
                    if (parent is null || !parent.StartsWith("{StaticResource ", StringComparison.Ordinal) || !parent.EndsWith('}')
                        || !keyed.TryGetValue(parent["{StaticResource ".Length..^1], out current!)) break;
                }
                Assert.Equal("True", follows);
            }
            var source = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "MediaInfoDialog.cs"));
            Assert.Contains("ThemeHost.KeepDark(dialog)", source);
        });
        Test("分档外观：系统切换实时应用两档配色及文字，高对比度字典由 Windows 管理", () =>
        {
            Reset(true);
            var ui = new UiSettings
            {
                AppearanceMode = UiThemes.ModeSystem,
                Appearance = new UiAppearance
                {
                    SeparateModes = true,
                    Dark = new() { Background = "#19182C", FontFamily = "Missing UI", FontWeight = UiAppearanceProfile.SemiBold, FontSize = 20 },
                    Light = new() { Background = "#FFFAFA", FontSize = 12 }
                }
            };
            var highContrast = ThemeHost.ColorOf("HighContrast", "EgWindowBrush");
            var text = new TextBlock { LineHeight = 21 };
            var title = new TextBlock { FontSize = 28, FontWeight = new() { Weight = 700 }, FontFamily = new("Bahnschrift SemiCondensed, Microsoft YaHei UI") };
            text.Load();
            InterfaceTypography.SetEnabled(text, true);
            InterfaceTypography.SetEnabled(title, true);
            ThemeHost.Apply(ui);
            Assert.Equal(20d, text.FontSize);
            Assert.Equal(30d, text.LineHeight);
            Assert.Equal(600, text.FontWeight.Weight);
            Assert.Equal("Missing UI, Microsoft YaHei UI, Segoe UI", text.FontFamily.Source);
            Assert.Equal(28d, title.FontSize);
            title.Load();
            Assert.Equal(40d, title.FontSize);
            Assert.Equal(700, title.FontWeight.Weight);
            foreach (var dark in new[] { false, true, true, false })
            {
                SetDark(dark);
                UISettings.Notify();
                DispatcherQueue.Current.Drain();
                Assert.Equal(dark, ThemeHost.Current.IsDark);
                Assert.Equal(dark ? "#19182C" : "#FFFAFA", ThemeHost.Current.Colors.Window.ToRgbHex());
                Assert.Equal(highContrast, ThemeHost.ColorOf("HighContrast", "EgWindowBrush"));
                Assert.Equal(dark ? 20d : 12d, text.FontSize);
                Assert.Equal(dark ? 30d : 18d, text.LineHeight);
                Assert.Equal(dark ? 600 : 400, text.FontWeight.Weight);
                Assert.Equal(text.FontSize * 2, title.FontSize);
            }
            Assert.Equal(UiAppearanceProfile.DefaultFamily, text.FontFamily.Source);
            text.Unload();
            Assert.Equal(14d, text.FontSize);
            Assert.Equal(21d, text.LineHeight);
            text.Load();
            Assert.Equal(12d, text.FontSize);
            InterfaceTypography.SetEnabled(text, false);
            Assert.Equal(14d, text.FontSize);
            ThemeHost.Apply(UiThemes.DefaultId);
            Assert.Equal(28d, title.FontSize);
            title.Unload();
        });
        Test("界面字号：只有模板事件持有的标签仍跟随字号，离树后可回收", () =>
        {
            Reset(true);
            var (reference, template) = LoadTemplateLabel();
            Collect();
            UpdateAndUnload(reference);
            Assert.Equal(0, template.Listeners);
            Collect();
            Assert.False(reference.TryGetTarget(out _), "关窗后仍有外部引用持有文字");
            GC.KeepAlive(template);

            [MethodImpl(MethodImplOptions.NoInlining)]
            static (WeakReference<TextBlock>, TemplateEvents) LoadTemplateLabel()
            {
                var text = new TextBlock { Style = new(12, UiAppearanceProfile.DefaultFamily, 16) };
                InterfaceTypography.SetEnabled(text, true);
                text.Load();
                return (new(text), text.Template);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            static void UpdateAndUnload(WeakReference<TextBlock> reference)
            {
                if (!reference.TryGetTarget(out var text)) throw new InvalidOperationException("可见模板文字的登记已丢失");
                foreach (var size in new[] { 20, 12, 14, 20 })
                {
                    InterfaceTypography.Apply(new() { FontSize = size });
                    Assert.Equal(12d * size / 14, text.FontSize);
                    Assert.Equal(16d * size / 14, text.LineHeight);
                }
                text.Unload();
                Assert.Equal(12d, text.FontSize);
                Assert.Equal(16d, text.LineHeight);
            }

            static void Collect()
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
        });
        Test("界面字号：加载、重用、改样式和停用只登记当前可见的文字角色一次", () =>
        {
            Reset(true);
            var caption = new Style(12, UiAppearanceProfile.DefaultFamily, 16);
            var body = new Style(14, UiAppearanceProfile.DefaultFamily, 20);
            var data = new Style(12, "Consolas");
            var text = new TextBlock { Style = caption };
            InterfaceTypography.SetEnabled(text, true);
            Assert.Equal(0, text.Template.Listeners);
            InterfaceTypography.Apply(new() { FontSize = 20 });
            for (var index = 0; index < 3; index++)
            {
                text.Load();
                text.Load();
                Assert.Equal(1, text.LoadListeners);
                Assert.Equal(1, text.Template.Listeners);
                Assert.Equal(12d * 20 / 14, text.FontSize);
                var late = text.Template.Snapshot();
                InterfaceTypography.SetBaseSize(text, 13, 17);
                Assert.Equal(13d * 20 / 14, text.FontSize);
                InterfaceTypography.ChangeStyle(text, body);
                InterfaceTypography.ChangeStyle(text, body);
                late?.Invoke(text, new());
                Assert.Equal(20d, text.FontSize);
                Assert.Equal(1, text.Template.Listeners);
                InterfaceTypography.ChangeStyle(text, data);
                Assert.Equal(0, text.Template.Listeners);
                Assert.Equal(12d, text.FontSize);
                InterfaceTypography.ChangeStyle(text, caption);
                Assert.Equal(1, text.Template.Listeners);
                InterfaceTypography.SetEnabled(text, false);
                Assert.Equal(0, text.LoadListeners);
                Assert.Equal(0, text.Template.Listeners);
                Assert.Equal(12d, text.FontSize);
                InterfaceTypography.SetEnabled(text, true);
                Assert.Equal(1, text.Template.Listeners);
                text.Unload();
                Assert.Equal(0, text.Template.Listeners);
                Assert.Equal(12d, text.FontSize);
            }
        });
        Test("界面字号：离屏测量只取一次当前排版，不重复缩放或跟踪测量副本", () =>
        {
            Reset(true);
            var style = new Style(12, UiAppearanceProfile.DefaultFamily, 16);
            var live = new TextBlock { Style = style };
            InterfaceTypography.SetEnabled(live, true);
            live.Load();
            var profile = new UiAppearanceProfile { FontSize = 20, FontFamily = "Segoe UI", FontWeight = UiAppearanceProfile.SemiBold };
            ThemeHost.Apply(new UiSettings { Appearance = new() { Shared = profile } });
            var revision = InterfaceTypography.Revision;
            var measured = InterfaceTypography.ForMeasurement(style);
            Assert.Equal(live.FontSize, measured.FontSize, "测量标签使用了未缩放的字号");
            Assert.Equal(live.LineHeight, measured.LineHeight);
            Assert.Equal(live.FontWeight.Weight, measured.FontWeight.Weight);
            Assert.Equal(live.FontFamily.Source, measured.FontFamily.Source);
            Assert.Equal(live.FontSize, InterfaceTypography.ForMeasurement(style).FontSize);
            var data = InterfaceTypography.ForMeasurement(new Style(12, "Cascadia Mono, Consolas, Microsoft YaHei UI"));
            Assert.Equal(12d, data.FontSize);
            Assert.Equal(400, data.FontWeight.Weight);
            ThemeHost.Apply(new UiSettings { Appearance = new() { Shared = profile with { Accent = "#4876D1" } } });
            Assert.Equal(revision, InterfaceTypography.Revision, "只切换颜色时无需重测");
            ThemeHost.Apply(new UiSettings());
            Assert.Equal(revision + 1, InterfaceTypography.Revision);
            Assert.Equal(12d, InterfaceTypography.ForMeasurement(style).FontSize);
            Assert.Equal(12d * 20 / 14, measured.FontSize, "离屏副本不应进入已加载文字集合");
            live.Unload();
        });
        Test("预览首测：上树前按当前字号测量，重复打开不叠加缩放，退场后恢复基准", () =>
        {
            Reset(true);
            var label = new TextBlock { Style = new Style(12, UiAppearanceProfile.DefaultFamily, 16) };
            var data = new TextBlock { Style = new Style(12, "Cascadia Mono, Consolas, Microsoft YaHei UI") };
            var plain = new TextBlock();
            InterfaceTypography.SetEnabled(label, true);
            InterfaceTypography.SetEnabled(data, true);
            var profile = new UiAppearanceProfile { FontSize = 20, FontFamily = "Segoe UI", FontWeight = UiAppearanceProfile.SemiBold };
            ThemeHost.Apply(new UiSettings { Appearance = new() { Shared = profile } });
            try
            {
                for (var i = 0; i < 2; i++)
                {
                    InterfaceTypography.PrepareForMeasurement(label, data, plain);
                    Assert.Equal(profile.Scale(12), label.FontSize);
                    Assert.Equal(profile.Scale(16), label.LineHeight);
                    Assert.Equal(600, label.FontWeight.Weight);
                    Assert.Equal(12d, data.FontSize);
                    Assert.Equal(14d, plain.FontSize);
                    label.Load();
                    InterfaceTypography.PrepareForMeasurement(label);
                    Assert.Equal(profile.Scale(12), label.FontSize);
                    label.Unload();
                    Assert.Equal(12d, label.FontSize);
                    Assert.Equal(16d, label.LineHeight);
                }
                ThemeHost.Apply(new UiSettings { Appearance = new() { Shared = profile with { FontSize = 18 } } });
                Assert.Equal(12d, label.FontSize);
            }
            finally { Reset(true); }
        });
        Test("界面字号：图标、等宽数据、局部字体和未登记的字幕文字不跟随", () =>
        {
            Reset(true);
            var sample = new[] { "Segoe Fluent Icons", "Cascadia Mono, Consolas, Microsoft YaHei UI", "Custom", UiAppearanceProfile.DefaultFamily };
            var blocks = sample.Select(source => new TextBlock { FontFamily = new(source) }).ToArray();
            for (var i = 0; i < blocks.Length; i++)
            {
                if (i < blocks.Length - 1) InterfaceTypography.SetEnabled(blocks[i], true);
                blocks[i].Load();
            }
            ThemeHost.Apply(new UiSettings { Appearance = new() { Shared = new() { FontSize = 18, FontFamily = "Arial" } } });
            Assert.True(blocks.All(text => text.FontSize == 14));
            Assert.True(blocks.Select(text => text.FontFamily.Source).SequenceEqual(sample));
            Reset(true);
        });
        Test("界面字号：动态布局更新基准后仍叠加用户字号", () =>
        {
            Reset(true);
            var title = new TextBlock { FontFamily = new("Bahnschrift SemiCondensed, Microsoft YaHei UI") };
            InterfaceTypography.SetEnabled(title, true);
            ThemeHost.Apply(new UiSettings { Appearance = new() { Shared = new() { FontSize = 18 } } });
            InterfaceTypography.SetBaseSize(title, 36, 42);
            Assert.Equal(36d, title.FontSize);
            Assert.Equal(42d, title.LineHeight);
            title.Load();
            Assert.Equal(36d * 18 / 14, title.FontSize);
            Assert.Equal(42d * 18 / 14, title.LineHeight);

            InterfaceTypography.SetBaseSize(title, 20, 24);
            InterfaceTypography.SetBaseSize(title, 20, 23);
            InterfaceTypography.SetBaseSize(title, 20, 23);
            Assert.Equal(20d * 18 / 14, title.FontSize, "进入窄窗后订阅详情标题遗漏界面字号偏好");
            Assert.Equal(23d * 18 / 14, title.LineHeight);
            ThemeHost.Apply(new UiSettings { Appearance = new() { Shared = new() { FontSize = 12 } } });
            Assert.Equal(20d * 12 / 14, title.FontSize);
            Assert.Equal(23d * 12 / 14, title.LineHeight);
            title.Unload();
            Assert.Equal(20d, title.FontSize);
            Assert.Equal(23d, title.LineHeight);
            title.Load();
            Assert.Equal(20d * 12 / 14, title.FontSize);
            Assert.Equal(23d * 12 / 14, title.LineHeight);
            InterfaceTypography.SetBaseSize(title, 36, 42);
            Assert.Equal(36d * 12 / 14, title.FontSize);
            Assert.Equal(42d * 12 / 14, title.LineHeight);
            ThemeHost.Apply(new UiSettings());
            Assert.Equal(36d, title.FontSize);
            Assert.Equal(42d, title.LineHeight);
            title.Unload();
        });
        Test("界面字号：商店轮播和普通轮播标题换样式后使用新的字号与行高", () =>
        {
            Reset(true);
            const string family = "Bahnschrift SemiCondensed, Microsoft YaHei UI";
            var store = new Style(26, family, 33, 600);
            var full = new Style(52, family, 0, 600);
            var title = new TextBlock { Style = store };
            InterfaceTypography.SetEnabled(title, true);
            title.Load();
            ThemeHost.Apply(new UiSettings { Appearance = new() { Shared = new() { FontSize = 18 } } });
            Assert.Equal(26d * 18 / 14, title.FontSize);
            Assert.Equal(33d * 18 / 14, title.LineHeight);
            InterfaceTypography.ChangeStyle(title, full);
            InterfaceTypography.ChangeStyle(title, full);
            Assert.Equal(52d * 18 / 14, title.FontSize);
            Assert.Equal(0d, title.LineHeight);
            InterfaceTypography.ChangeStyle(title, store);
            Assert.Equal(26d * 18 / 14, title.FontSize);
            Assert.Equal(33d * 18 / 14, title.LineHeight);
            ThemeHost.Apply(new UiSettings());
            Assert.Equal(26d, title.FontSize);
            Assert.Equal(33d, title.LineHeight);
            title.Unload();
            InterfaceTypography.ChangeStyle(title, full);
            title.Load();
            Assert.Equal(52d, title.FontSize);
            Assert.Equal(0d, title.LineHeight);
            title.Unload();
        });
        Test("界面字号：海报副行复用为等宽读数后释放旧字号、字重和字体", () =>
        {
            Reset(true);
            var caption = new Style(12, UiAppearanceProfile.DefaultFamily);
            var data = new Style(12, "Cascadia Mono, Consolas, Microsoft YaHei UI");
            var line = new TextBlock { Style = caption };
            InterfaceTypography.SetEnabled(line, true);
            line.Load();
            ThemeHost.Apply(new UiSettings
            {
                Appearance = new()
                {
                    Shared = new()
                    { FontSize = 18, FontFamily = "Arial", FontWeight = UiAppearanceProfile.SemiBold }
                }
            });
            Assert.Equal(600, line.FontWeight.Weight);
            InterfaceTypography.SetEnabled(line, false);
            InterfaceTypography.ChangeStyle(line, data);
            Assert.Equal(data.Family, line.FontFamily.Source);
            Assert.Equal(12d, line.FontSize);
            Assert.Equal(400, line.FontWeight.Weight);
            InterfaceTypography.ChangeStyle(line, caption);
            InterfaceTypography.SetEnabled(line, true);
            Assert.Equal(600, line.FontWeight.Weight);
            Assert.Equal(12d * 18 / 14, line.FontSize);
            Assert.Equal("Arial, Microsoft YaHei UI, Segoe UI", line.FontFamily.Source);
            line.Unload();
        });
        Test("自检外观：同名主题也需要比对生效配色，命令行临时主题不回写偏好", () =>
        {
            Reset(true);
            var ui = new UiSettings
            {
                AppearanceMode = UiThemes.ModeDark,
                Appearance = new() { Shared = new() { Accent = "#EEDDAA" } }
            };
            ThemeHost.Apply(ui);
            var expected = AppearancePalette.Resolve(ui, true);
            Assert.Equal(expected.Colors, ThemeHost.Current.Colors);
            ThemeHost.Apply(UiThemes.DefaultId);
            Assert.Equal(expected.Id, ThemeHost.Current.Id);
            Assert.False(expected.Colors == ThemeHost.Current.Colors);
            Assert.Equal("#EEDDAA", ui.Appearance.Shared.Accent);
            var check = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellSelfCheck.Theme.cs"));
            Assert.Contains("askedTheme ?? AppearancePalette.Resolve(ui, theme.IsDark)", check);
            Assert.Contains("theme.Colors == expectedTheme.Colors", check);
            Assert.Contains("实际显示色", check);
        });
        Test("系统消息与订阅详情尺寸入口均使用动态外观更新", () =>
        {
            var shell = Path.Combine(Root(), "src", "Momoka.Shell");
            var host = File.ReadAllText(Path.Combine(shell, "Windowing", "HostWindow.cs"));
            var message = host.IndexOf("case Native.WmSettingChange:", StringComparison.Ordinal);
            var branch = host[message..host.IndexOf("break;", message, StringComparison.Ordinal)];
            Assert.Contains("case Native.WmThemeChanged:", branch);
            Assert.Contains("ThemeHost.RefreshSystemTheme()", branch);
            var page = File.ReadAllText(Path.Combine(shell, "Views", "MoviePilotSubscriptionPage.xaml.cs"));
            Assert.Contains("InterfaceTypography.SetBaseSize(MediaTitle,", page);
            Assert.DoesNotContain("MediaTitle.FontSize =", page);
            Assert.DoesNotContain("MediaTitle.LineHeight =", page);
            foreach (var (file, field) in new[] { ("HomeBanner.xaml.cs", "TitleText"), ("PosterCard.Caption.cs", "SubLine"),
                ("ShelfHead.xaml.cs", "head.TitleText") })
            {
                var source = File.ReadAllText(Path.Combine(shell, "Views", file));
                Assert.Contains($"InterfaceTypography.ChangeStyle({field},", source);
                Assert.DoesNotContain($"{field}.Style =", source);
            }
        });
        var result = Run();
        Reset(true);
        return result;
    }

    private static void SetDark(bool dark) => UISettings.Foreground = Color.FromArgb(255, dark ? (byte)255 : (byte)0,
        dark ? (byte)255 : (byte)0, dark ? (byte)255 : (byte)0);

    private static void Reset(bool dark)
    {
        ThemeHost.Apply(UiThemes.DefaultId);
        DispatcherQueue.Current.Reject = false;
        DispatcherQueue.Current.Throw = false;
        DispatcherQueue.Current.Drain();
        UISettings.Instances.Clear();
        UISettings.FailRead = false;
        UISettings.FailSubscribe = false;
        SetDark(dark);
    }

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("未找到当前工作树");
    }
}
