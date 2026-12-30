using System.Globalization;
using System.Xml.Linq;
using Momoka.Shell;
using Momoka.Theming;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>编译链接真实输入角色表，并核对首帧资源与局部覆盖；真实像素另由设置探针验。</summary>
internal static class InputControlThemeTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string StylesFile = "src/Momoka.Shell/Theme/Styles.xaml";
    private const string SearchRadiusKey = "EgSearchCornerRadius";
    private const string SearchRadius = "{StaticResource EgSearchCornerRadius}";
    private const string ControlRadiusKey = "ControlCornerRadius";
    private const string OverlayRadiusKey = "OverlayCornerRadius";
    private const string CompactRadius = "{ThemeResource " + ControlRadiusKey + "}";
    private const string GlobalComboStyle = "{StaticResource EgComboBoxStyle}";
    private const string DetailPickerPage = "src/Momoka.Shell/Views/DetailPage.xaml";
    private static readonly (string Page, string Name)[] SearchTextInputs =
    [
        ("DanmakuPanel.xaml", "TitleBox"), ("FnNasMatchDialog.xaml", "KeywordBox"),
        ("IdentifyDialog.xaml", "NameBox"), ("MoviePilotDownloadDialog.xaml", "DownloadSearchText"),
        ("MoviePilotResourceFilterDialog.xaml", "FilterText"), ("MoviePilotSubscriptionEditor.xaml", "KeywordInput")
    ];
    private static readonly string[] SettingsInputPages =
    [
        "SettingsPage.xaml", "FnNasPasswordPage.xaml", "FnNasPreferencesPage.xaml",
        "FnNasLibrariesPage.xaml", "FnNasUsersPage.xaml", "FnNasSettingsPage.xaml"
    ];
    private static readonly string[] SettingsInputTypes =
        ["ComboBox", "TextBox", "PasswordBox", "NumberBox", "AutoSuggestBox"];
    private static readonly string[] TextBackgroundKeys =
    [
        "TextControlBackground", "TextControlBackgroundPointerOver",
        "TextControlBackgroundFocused", "TextControlBackgroundDisabled"
    ];
    private static readonly string[] ComboBackgroundKeys =
    [
        "ComboBoxBackground", "ComboBoxBackgroundPointerOver", "ComboBoxBackgroundPressed",
        "ComboBoxBackgroundFocused", "ComboBoxBackgroundUnfocused", "ComboBoxBackgroundDisabled"
    ];
    private static readonly string[] StrongBorderKeys =
    [
        "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused",
        "ComboBoxBackgroundBorderBrushFocused"
    ];
    private static readonly string[] BorderKeys = ["TextControlBorderBrush", "TextControlBorderBrushDisabled"];

    public static void Register()
    {
        Test("圆角分组：WinUI 控件从共享资源或模板取得圆角", () =>
        {
            var styles = Read(StylesFile).Root!;
            var radiusKeys = styles.Elements(Xaml + "CornerRadius").Select(radius => (string?)radius.Attribute(X + "Key")).ToArray();
            Assert.True(radiusKeys.All(key => !string.IsNullOrWhiteSpace(key)), "共享圆角须有资源键");
            var protectedKeys = radiusKeys.OfType<string>().ToHashSet(StringComparer.Ordinal);
            Assert.Equal(radiusKeys.Length, protectedKeys.Count, "共享圆角资源键不可重复");
            var offenders = ProductXaml().SelectMany(entry => FindLocalCornerRadii(entry.Path, entry.Document, protectedKeys)).ToArray();
            Assert.True(offenders.Length == 0, string.Join(Environment.NewLine, offenders));
        });

        Test("圆角分组：飞牛删除确认卡沿用共享卡片圆角，遮罩和卡片都不覆盖样式", () =>
        {
            foreach (var dialog in new[] { "FnNasLibraryFilesDialog.xaml", "FnNasManageEpisodesDialog.xaml" })
            {
                var panel = Named(Read("src/Momoka.Shell/Views/" + dialog), "ConfirmPanel");
                var card = panel.Elements(Xaml + "Border").Single();
                Assert.Equal("{StaticResource EgPanelSurfaceStyle}", (string?)card.Attribute("Style"), dialog);
                Assert.True(panel.Attribute("CornerRadius") is null && card.Attribute("CornerRadius") is null, dialog);
            }
        });

        Test("圆角分组：拒绝控件、样式和页面资源重新定义圆角", () =>
        {
            var page = XDocument.Parse("""
                <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                    <CornerRadius x:Key="EgLocalRadius">8</CornerRadius>
                    <Border CornerRadius="6" />
                    <Border CornerRadius="{StaticResource EgCardCornerRadius}" />
                    <Border CornerRadius="{TemplateBinding CornerRadius}" />
                    <Border CornerRadius="0" />
                    <Rectangle RadiusX="4" RadiusY="4" />
                    <Style TargetType="Button">
                        <Setter Property="CornerRadius" Value="4" />
                    </Style>
                </ResourceDictionary>
                """);
            Assert.Equal(3, FindLocalCornerRadii("Fixture.xaml", page).Count());
            Assert.Equal(4, FindLocalCornerRadii("Fixture.xaml", page, []).Count());
            Assert.Equal(2, FindLocalCornerRadii(StylesFile, page).Count());
            var shadowed = XDocument.Parse("""
                <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                    <StaticResource x:Key="ControlCornerRadius" ResourceKey="EgSearchCornerRadius" />
                </ResourceDictionary>
                """);
            Assert.Equal(1, FindLocalCornerRadii("Fixture.xaml", shadowed, new HashSet<string> { ControlRadiusKey }).Count());
        });

        Test("输入主题：真实角色表无重复或遗漏", () =>
        {
            var expected = TextBackgroundKeys.Concat(ComboBackgroundKeys).Concat(StrongBorderKeys)
                .Concat(BorderKeys).Append("EgInputGlassBrush").Append("EgPanelSelectionBrush")
                .Append("EgPanelInfoTextBrush").Append("EgPanelDangerTextBrush").Append("EgPanelDangerActionTextBrush").Order().ToArray();
            var actual = InputControlTheme.Brushes.Select(entry => entry.Key).Order().ToArray();
            Assert.Equal(string.Join('|', expected), string.Join('|', actual));
            Assert.Equal(actual.Length, actual.Distinct(StringComparer.Ordinal).Count());
        });
        Test("资源标签在所有色板下保持可读，同色相已经够清楚时不改色", () =>
        {
            foreach (var theme in UiThemes.All.Append(UiThemes.System(false)))
            {
                var colors = theme.Colors;
                foreach (var (key, original) in new[] { ("EgPanelInfoTextBrush", colors.Info), ("EgPanelDangerTextBrush", colors.Danger) })
                {
                    var ink = Pick(key, theme);
                    Assert.True(ThemeColor.Contrast(ink, colors.SurfaceAlt) >= 4.5, theme.Id + key);
                    if (ThemeColor.Contrast(original, colors.SurfaceAlt) >= 4.5) Assert.Equal(original, ink);
                    else Assert.True(Enumerable.Range(1, 99).Any(step => ink == original.Mix(
                        theme.IsDark ? ThemeColor.Rgb(255, 255, 255) : ThemeColor.Rgb(0, 0, 0), step / 100d)));
                }
                Assert.True(ThemeColor.Contrast(colors.Warning, colors.SurfaceAlt) >= 4.5);
                Assert.True(ThemeColor.Contrast(theme.IsDark ? colors.Accent : colors.AccentHover, colors.SurfaceAlt) >= 4.5);
            }
            var high = Palette().Descendants(Xaml + "ResourceDictionary").Single(d => (string?)d.Attribute(X + "Key") == "HighContrast");
            foreach (var key in new[] { "EgPanelInfoTextBrush", "EgPanelDangerTextBrush" })
            {
                Assert.Equal("{ThemeResource SystemColorWindowTextColor}", (string?)Resource(high, key).Attribute("Color"));
                foreach (var dictionary in Dictionaries())
                {
                    var theme = (string?)dictionary.Attribute(X + "Key") == "Dark" ? UiThemes.Default : UiThemes.System(false);
                    Assert.Equal(Pick(key, theme).ToHex(), InitialBrushColor(dictionary, key));
                }
            }
        });
        Test("危险按钮按实际按钮底与确认卡合成色选择红字，不改变图标或系统交互色", () =>
        {
            const string action = "EgPanelDangerActionTextBrush";
            var white = ThemeColor.Rgb(255, 255, 255);
            var black = ThemeColor.Rgb(0, 0, 0);
            var original = UiThemes.Default;
            // 文件确认的普通底和字幕确认的亚克力回退底不同。只按标签底面修过的红字仍不够清楚。
            var fallback = original.Colors.SurfaceAlt.Mix(white, 15 / 255d);
            Assert.True(ThemeColor.Contrast(original.Colors.Danger, original.Colors.Surface.Mix(white, 15 / 255d)) < 4.5);
            Assert.True(ThemeColor.Contrast(Pick("EgPanelDangerTextBrush", original), fallback) < 4.5);
            foreach (var theme in UiThemes.All.Append(UiThemes.System(false)))
            {
                var colors = theme.Colors;
                var opacity = (theme.IsDark ? 15 : 179) / 255d;
                var surfaces = new[] { colors.Surface.Mix(white, opacity), colors.SurfaceAlt.Mix(white, opacity) };
                var first = Enumerable.Range(0, 101).Select(i => colors.Danger.Mix(theme.IsDark ? white : black, i / 100d))
                    .First(c => surfaces.All(bg => ThemeColor.Contrast(c, bg) >= 4.5));
                Assert.Equal(first, Pick(action, theme), theme.Id);
                if (!theme.IsDark) Assert.Equal(colors.Danger, first);
            }
            foreach (var dictionary in Dictionaries())
            {
                var theme = (string?)dictionary.Attribute(X + "Key") == "Dark" ? original : UiThemes.System(false);
                Assert.Equal(Pick(action, theme).ToHex(), InitialBrushColor(dictionary, action));
            }
            var high = Palette().Descendants(Xaml + "ResourceDictionary").Single(d => (string?)d.Attribute(X + "Key") == "HighContrast");
            Assert.Equal("{ThemeResource SystemColorButtonTextColor}", (string?)Resource(high, action).Attribute("Color"));
            var host = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "ThemeHost.cs"));
            Assert.Contains("InputControlTheme.ControlFill(theme)", host);
        });
        Test("弹窗选区保留主题色相，路径文字和整段选区均可辨，系统高对比度保留原生选择色", () =>
        {
            const string key = "EgPanelSelectionBrush";
            var white = ThemeColor.Rgb(255, 255, 255);
            var lightInk = ThemeColor.Parse("#E9F1E9"); // 浅色可编辑下拉框实屏的选中字形。
            Assert.True(ThemeColor.Contrast(white, UiThemes.Default.Colors.Accent) < 2);
            Assert.True(ThemeColor.Contrast(lightInk, UiThemes.System(false).Colors.Accent) < 4.5);
            foreach (var theme in UiThemes.All.Append(UiThemes.System(false)))
            {
                var selection = Pick(key, theme);
                Assert.True(ThemeColor.Contrast(theme.IsDark ? white : lightInk, selection) >= 4.5, theme.Id + " 选中文字");
                Assert.True(ThemeColor.Contrast(theme.Colors.Window, selection) >= 3, theme.Id + " 选区边界");
                Assert.True(Enumerable.Range(0, 101).Any(i => selection == theme.Colors.Accent.Mix(ThemeColor.Rgb(0, 0, 0), i / 100d)));
            }
            var themes = Read("src/Momoka.Shell/Theme/DialogControls.xaml").Root!.Element(Xaml + "ResourceDictionary.ThemeDictionaries")!;
            const string sdk = "TextControlSelectionHighlightColor";
            foreach (var dictionary in Dictionaries())
            {
                var mode = (string)dictionary.Attribute(X + "Key")!;
                var theme = mode == "Dark" ? UiThemes.Default : UiThemes.System(false);
                Assert.Equal(theme.Colors.Accent.ToHex(), Resource(dictionary, "EgAccentColor").Value);
                Assert.Equal(Pick(key, theme).ToHex(), (string?)Resource(dictionary, key).Attribute("Color"));
                AssertAlias(Resource(themes, mode), sdk, key);
            }
            Assert.False(Resource(themes, "HighContrast").Elements().Any(e => (string?)e.Attribute(X + "Key") == sdk));
        });
        Test("动态重涂的系统强调色必须是可写 Color，别名会在首次切换主题时拒绝写入", () =>
        {
            foreach (var dictionary in Dictionaries())
            {
                var accent = Resource(dictionary, "SystemAccentColor");
                Assert.Equal(Resource(dictionary, "EgAccentColor").Value, accent.Value);
                foreach (var suffix in new[] { "", "Light1", "Light2", "Light3", "Dark1", "Dark2", "Dark3" })
                    Assert.Equal(Xaml + "Color", Resource(dictionary, "SystemAccentColor" + suffix).Name);
            }
        });
        Test("输入主题：文本输入沿用侧边栏底色，选择框使用输入玻璃", () =>
        {
            foreach (var theme in UiThemes.All.Append(UiThemes.System(false)))
            {
                foreach (var key in TextBackgroundKeys)
                    Assert.Equal(theme.Colors.Window, Pick(key, theme), $"{theme.Id}/{key}");
                foreach (var key in ComboBackgroundKeys)
                    Assert.Equal(InputControlTheme.Glass(theme), Pick(key, theme), $"{theme.Id}/{key}");
                Assert.Equal(InputControlTheme.Glass(theme), Pick("EgInputGlassBrush", theme), theme.Id);
            }
        });
        Test("输入主题：玻璃 tint 深色取悬停面、浅色取凹面", () =>
        {
            foreach (var theme in UiThemes.All.Append(UiThemes.System(false)))
                Assert.Equal(theme.IsDark ? theme.Colors.SurfaceHover : theme.Colors.SurfaceAlt,
                    InputControlTheme.Glass(theme), theme.Id);
        });
        Test("输入主题：聚焦和悬停只加强中性边线，不使用强调色", () =>
        {
            foreach (var theme in UiThemes.All.Append(UiThemes.System(false)))
            {
                foreach (var key in StrongBorderKeys)
                {
                    Assert.Equal(theme.Colors.BorderStrong, Pick(key, theme), $"{theme.Id}/{key}");
                    Assert.True(Pick(key, theme) != theme.Colors.Accent, $"{theme.Id}/{key} 仍包主题色");
                }
                foreach (var key in BorderKeys)
                    Assert.Equal(theme.Colors.Border, Pick(key, theme), $"{theme.Id}/{key}");
            }
        });
        Test("输入主题：Dark 与 Light 首帧资源和真实选色规则一致", () =>
        {
            foreach (var dictionary in Dictionaries())
            {
                foreach (var key in TextBackgroundKeys) AssertBrush(dictionary, key, "EgWindowColor");
                foreach (var key in ComboBackgroundKeys) AssertAlias(dictionary, key, "EgInputGlassBrush");
                foreach (var key in StrongBorderKeys) AssertBrush(dictionary, key, "EgBorderStrongColor");
                foreach (var key in BorderKeys) AssertBrush(dictionary, key, "EgBorderColor");

                var glass = Resource(dictionary, "EgInputGlassBrush");
                var themeName = dictionary.Attribute(X + "Key")?.Value;
                var glassRole = themeName == "Light" ? "EgSurfaceAltColor" : "EgSurfaceHoverColor";
                Assert.Equal("AcrylicBrush", glass.Name.LocalName);
                Assert.Equal($"{{StaticResource {glassRole}}}", (string?)glass.Attribute("TintColor"),
                    themeName + "/玻璃 tint");
                Assert.Equal($"{{StaticResource {glassRole}}}", (string?)glass.Attribute("FallbackColor"),
                    themeName + "/玻璃回退色");
            }
        });
        Test("输入主题：默认Dark中性边线与Accent派生字节和真实主题一致", () =>
        {
            var dark = Dictionaries().Single(dictionary => (string?)dictionary.Attribute(X + "Key") == "Dark");
            var colors = UiThemes.Default.Colors;
            Assert.Equal(colors.BorderStrong.ToHex(), Resource(dark, "EgBorderStrongColor").Value);
            Assert.Equal(colors.AccentSoft.ToHex(), Resource(dark, "EgAccentSoftColor").Value);
            Assert.Equal(colors.Surface.Mix(colors.Accent, 0.28).ToHex(),
                (string?)Resource(dark, "AccentFillColorDisabledBrush").Attribute("Color"));
        });
        Test("输入主题：普通主题焦点四边保持 1 DIP，高对比度不覆盖系统输入资源", () =>
        {
            foreach (var dictionary in Dictionaries())
                Assert.Equal("1", Resource(dictionary, "TextControlBorderThemeThicknessFocused").Value.Trim());
            var highContrast = Palette().Descendants(Xaml + "ResourceDictionary")
                .Single(dictionary => (string?)dictionary.Attribute(X + "Key") == "HighContrast");
            var overrides = highContrast.Elements().Select(element => (string?)element.Attribute(X + "Key")).ToArray();
            Assert.True(!overrides.Any(key => key is not null &&
                (key.StartsWith("TextControl", StringComparison.Ordinal) ||
                 key.StartsWith("ComboBoxBackground", StringComparison.Ordinal))), "高对比度输入资源被产品配色覆盖");
            var glass = Resource(highContrast, "EgInputGlassBrush");
            Assert.Equal("SolidColorBrush", glass.Name.LocalName);
            Assert.Equal("{ThemeResource SystemColorWindowColor}", (string?)glass.Attribute("Color"));
        });
        Test("选择栏：设置和表单复用原生左侧选中标记，不再叠加右勾", () =>
        {
            var settings = Read("src/Momoka.Shell/Views/SettingsPage.xaml");
            var combo = ImplicitStyle(settings, "ComboBox");
            Assert.Equal(GlobalComboStyle, (string?)combo.Attribute("BasedOn"));
            Assert.Equal("{StaticResource EgSelectionItemStyle}", ChoiceSetter(combo, "ItemContainerStyle"));
            Assert.False(settings.Descendants(Xaml + "ControlTemplate").Any(element =>
                (string?)element.Attribute("TargetType") == "ComboBoxItem"), "设置页仍有私有条目模板");
            var styles = Read(StylesFile).Root!;
            var item = Resource(styles, "EgSelectionItemStyle");
            Assert.Equal("{StaticResource DefaultComboBoxItemStyle}", (string?)item.Attribute("BasedOn"));
            Assert.False(item.Descendants(Xaml + "ControlTemplate").Any(), "原生条目选中、禁用和读屏状态不可被局部模板遮盖");
            Assert.Equal(CompactRadius, ChoiceSetter(item, "CornerRadius"));
            var category = Named(settings, "CompactCategoryNavigation");
            Assert.Equal("ms-appx:///Theme/FormInputs.xaml", (string?)category.Element(Xaml + "ComboBox.Resources")!
                .Elements(Xaml + "ResourceDictionary").Single().Attribute("Source"));
            Assert.Equal("{StaticResource EgSelectionItemStyle}", ChoiceSetter(Resource(styles, "EgPanelComboBoxStyle"), "ItemContainerStyle"));

            static string? ChoiceSetter(XElement style, string property) => (string?)style.Elements(Xaml + "Setter")
                .Single(setter => (string?)setter.Attribute("Property") == property).Attribute("Value");
        });
        Test("选择栏：设置卡片材质规则保留高对比度与透明关闭回退", () =>
        {
            Assert.Equal(SettingsCardPopupMaterialMode.Native,
                SettingsCardPopupMaterial.Resolve(highContrast: true, transparencyEnabled: true, micaSupported: true));
            Assert.Equal(SettingsCardPopupMaterialMode.Native,
                SettingsCardPopupMaterial.Resolve(highContrast: true, transparencyEnabled: false, micaSupported: false));
            Assert.Equal(SettingsCardPopupMaterialMode.SolidCardBrush,
                SettingsCardPopupMaterial.Resolve(highContrast: false, transparencyEnabled: false, micaSupported: true));
            Assert.Equal(SettingsCardPopupMaterialMode.MicaCardVeil,
                SettingsCardPopupMaterial.Resolve(highContrast: false, transparencyEnabled: true, micaSupported: true));
            Assert.Equal(SettingsCardPopupMaterialMode.CompositeFallback,
                SettingsCardPopupMaterial.Resolve(highContrast: false, transparencyEnabled: true, micaSupported: false));
            foreach (var theme in UiThemes.All.Append(UiThemes.System(false)))
            {
                var card = ThemeColor.Rgb(255, 255, 255).WithAlpha(theme.IsDark ? (byte)13 : (byte)179);
                var fallback = SettingsCardPopupMaterial.Over(theme.Colors.Window, card);
                Assert.Equal(0xFF, fallback.A, theme.Id + " 合成回退不是实色");
                Assert.True(ThemeColor.Contrast(theme.Colors.Text, fallback) >= 4.5, theme.Id + " 合成回退对比度不足");
                Assert.Equal(card, SettingsCardPopupMaterial.Over(default, card));
                Assert.Equal(theme.Colors.Window, SettingsCardPopupMaterial.Over(theme.Colors.Window, default));
                Assert.Equal(theme.Colors.SurfaceAlt, SettingsCardPopupMaterial.Over(card, theme.Colors.SurfaceAlt));
            }
        });
        Test("选择栏：设置卡片内三颗下拉接卡片材质，窄窗分类选择器不误接", () =>
        {
            var settings = Read("src/Momoka.Shell/Views/SettingsPage.xaml");
            var combo = ImplicitStyle(settings, "ComboBox");
            var setter = combo.Elements(Xaml + "Setter").Single(element =>
                (string?)element.Attribute("Property") == "local:ComboBoxPopupChrome.SettingsCardMaterial");
            Assert.Equal("True", (string?)setter.Attribute("Value"));
            var category = Named(settings, "CompactCategoryNavigation");
            Assert.Contains("True", (string?)combo.Elements(Xaml + "Setter").Single(element =>
                (string?)element.Attribute("Property") == "local:ComboBoxPopupChrome.SettingsCardMaterial").Attribute("Value"));
            Assert.Contains("local:ComboBoxPopupChrome.SettingsCardMaterial>False", File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "SettingsPage.xaml")));
            Assert.Equal("ms-appx:///Theme/FormInputs.xaml", (string?)category.Element(Xaml + "ComboBox.Resources")!
                .Elements(Xaml + "ResourceDictionary").Single().Attribute("Source"));
            var choices = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "FormInputs.xaml"));
            Assert.Contains("ResourceKey=" + (char)34 + "EgSurfaceHoverBrush" + (char)34, choices);
            Assert.Contains("ResourceKey=" + (char)34 + "EgSurfaceBrush" + (char)34, choices);
            Assert.Contains("SystemColorWindowColor", choices);
            var dialogs = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "DialogControls.xaml"));
            Assert.Contains("ms-appx:///Theme/FormInputs.xaml", dialogs);
            var chrome = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "ComboBoxPopupChrome.cs"));
            Assert.Contains("SettingsCardMaterialProperty", chrome);
            Assert.Contains("SettingsCardPopupMaterial.Resolve(", chrome);
            Assert.Contains("mode == SettingsCardPopupMaterialMode.MicaCardVeil", chrome);
            Assert.Contains("_backdropElement.SystemBackdrop = new MicaBackdrop", chrome);
            Assert.Contains("new SystemBackdropElement", chrome);
            Assert.Contains("_surface.Children.Add(_backdropElement)", chrome);
            Assert.Contains("frame.Child = _surface", chrome);
            Assert.Contains("_frame.Child = _content", chrome);
            Assert.Contains("SettingsCardPopupMaterial.WindowMicaKey", chrome);
            Assert.Contains("MicaController.IsSupported()", chrome);
            Assert.Contains("ThemeHost.TransparencyEnabled", chrome);
            Assert.Contains("new AccessibilitySettings().HighContrast", chrome);
            Assert.Contains("SettingsCardPopupMaterial.Over(fill, layers[i])", chrome);
            Assert.Contains("ThemeHost.Changed -= OnThemeChanged", chrome);
            Assert.DoesNotContain("_border.Background =", chrome);
            Assert.Contains("_backdropElement.SystemBackdrop = null", chrome);
            Assert.Contains("_popup = null", chrome);
            Assert.Contains("_combo.Unloaded += OnUnloaded", chrome);
            Assert.Contains("_combo.ActualThemeChanged += OnActualThemeChanged", chrome);
            Assert.Contains("_combo.DropDownOpened += OnDropDownOpening", chrome);
            Assert.Contains("ThemeHost.Changed += OnThemeChanged", chrome);
            Assert.DoesNotContain("DropShadow", chrome);
            Assert.DoesNotContain("Shadow =", chrome);
            Assert.DoesNotContain("Translation", chrome);
            Assert.DoesNotContain("new ThemeShadow", chrome);
        });
        Test("选择栏：材质说明与验收文档区分底材、叠层、阴影和模拟边界", () =>
        {
            string Text(string path) => File.ReadAllText(Path.Combine(Root(), path));
            var frontend = Text("docs/前端一致性.md");
            foreach (var term in new[] { "设置卡片内下拉展开列表", "SystemBackdropElement", "ThemeShadow", "窄窗分类选择器和普通表单" })
                Assert.Contains(term, frontend);
            var verification = Text("docs/开发与验证.md");
            foreach (var term in new[] { "backdropTarget", "backdropRect", "veil", "没有透出底层文字或箭头", "属性读数不是像素通过" })
                Assert.Contains(term, verification);
            var lifecycle = Text("tests/Momoka.MaterialLifecycleTests/README.md");
            foreach (var term in new[] { "同一 Popup 换边框", "订阅释放", "不能拿模拟高对比度充当系统实测" })
                Assert.Contains(term, lifecycle);
        });
        Test("选择栏：表单菜单使用同调实心面与细边，高对比度归系统，多选保留原底", () =>
        {
            var choices = Read("src/Momoka.Shell/Theme/FormInputs.xaml").Root!;
            foreach (var theme in new[] { "Dark", "Light", "HighContrast" })
            {
                var scope = Resource(choices.Element(Xaml + "ResourceDictionary.ThemeDictionaries")!, theme);
                foreach (var key in new[] { "ComboBoxDropDownBackground", "ComboBoxDropDownBorderBrush" })
                    Assert.Equal(1, scope.Elements().Count(e => (string?)e.Attribute(X + "Key") == key), $"{theme}/{key}");
                if (theme == "HighContrast")
                {
                    Assert.Equal("{ThemeResource SystemColorWindowColor}", (string?)Resource(scope, "ComboBoxDropDownBackground").Attribute("Color"));
                    Assert.Equal("{ThemeResource SystemColorWindowTextColor}", (string?)Resource(scope, "ComboBoxDropDownBorderBrush").Attribute("Color"));
                    continue;
                }
                var palette = Dictionaries().Single(element => (string?)element.Attribute(X + "Key") == theme);
                var surface = theme == "Dark" ? "EgSurfaceHoverBrush" : "EgSurfaceBrush";
                AssertAlias(scope, "ComboBoxDropDownBackground", surface);
                Assert.Equal(Xaml + "SolidColorBrush", Resource(palette, surface).Name);
                AssertAlias(scope, "ComboBoxItemPillFillBrush", theme == "Dark" ? "EgAccentBrush" : "EgAccentHoverBrush");
                AssertAlias(scope, "ComboBoxBorderBrush", "EgControlStrokeBrush");
                foreach (var state in new[] { "PointerOver", "Pressed" })
                    AssertAlias(scope, "ComboBoxBorderBrush" + state, "EgControlStrokeSecondaryBrush");
                AssertAlias(scope, "ComboBoxDropDownBorderBrush", "EgControlStrokeSecondaryBrush");
                Assert.Equal(Xaml + "AcrylicBrush", Resource(palette, "ComboBoxDropDownBackground").Name);
            }
            var filter = Read("src/Momoka.Shell/Views/FilterPanel.xaml");
            Assert.False(filter.Descendants(Xaml + "ResourceDictionary").Any(e => (string?)e.Attribute("Source") is
                "ms-appx:///Theme/FormInputs.xaml" or "ms-appx:///Theme/DialogControls.xaml"), "多选值浮层借到了单选表单资源");
        });
        Test("输入主题：更多表单不能用旧玻璃覆盖设置输入框的普通和悬停状态", () =>
        {
            var dialogs = Read("src/Momoka.Shell/Theme/DialogControls.xaml").Root!;
            var styles = Read(StylesFile).Root!;
            foreach (var key in new[] { "EgPanelTextBoxStyle", "EgPanelComboBoxStyle" })
                CheckInput(Resource(styles, key));
            foreach (var style in dialogs.Elements(Xaml + "Style").Where(element =>
                (string?)element.Attribute("TargetType") is "NumberBox" or "AutoSuggestBox" or "PasswordBox" or "TextBox" or "ComboBox"))
                CheckInput(style);
            foreach (var alias in dialogs.Descendants().Where(element =>
                (string?)element.Attribute(X + "Key") is "TextControlBackground" or "TextControlBackgroundPointerOver"))
                Assert.False((string?)alias.Attribute("ResourceKey") == "EgInputGlassBrush", alias.ToString());

            static void CheckInput(XElement style)
            {
                foreach (var setter in style.Elements(Xaml + "Setter").Where(element =>
                    (string?)element.Attribute("Property") is "Background" or "BorderBrush"))
                    Assert.False((string?)setter.Attribute("Value") is "{ThemeResource EgInputGlassBrush}" or "{ThemeResource EgBorderBrush}",
                        $"{style.Attribute("TargetType")} 仍用旧输入表面 {setter}");
            }
        });
        Test("输入主题：更多表单与设置卡片共享输入资源，聚焦和禁用保留原生状态", () =>
        {
            var settings = Read("src/Momoka.Shell/Views/SettingsPage.xaml");
            var scroll = settings.Descendants(Xaml + "ScrollViewer").Single(e => (string?)e.Attribute(X + "Name") == "SettingsScroll");
            var dialogs = Read("src/Momoka.Shell/Theme/DialogControls.xaml").Root!;
            const string source = "ms-appx:///Theme/FormInputs.xaml";
            foreach (var scope in new[] { scroll.Element(Xaml + "ScrollViewer.Resources")!, dialogs })
            {
                Assert.Equal(1, scope.Descendants(Xaml + "ResourceDictionary").Count(e => (string?)e.Attribute("Source") == source), scope.Name.LocalName);
                Assert.False(scope.Descendants().Any(e => (string?)e.Attribute(X + "Key") is
                    "TextControlBackground" or "TextControlBackgroundPointerOver" or "TextControlBorderBrush" or "TextControlBorderBrushPointerOver"
                    or "TextControlBackgroundFocused" or "TextControlBackgroundDisabled"), "局部资源盖住了公共输入状态");
            }
            Assert.False(Read("src/Momoka.Shell/App.xaml").Descendants().Any(e => (string?)e.Attribute("Source") == source),
                "表单输入面不可外溢到全局搜索和播放页");
        });
        Test("输入主题：表单普通和悬停状态跟随设置控件面，聚焦与禁用继续读全局文本状态", () =>
        {
            var resources = Read("src/Momoka.Shell/Theme/FormInputs.xaml").Root!;
            var text = Read("src/Momoka.Shell/Theme/TextInputs.xaml").Root!;
            Assert.Equal("ms-appx:///Theme/TextInputs.xaml", (string?)resources.Element(Xaml + "ResourceDictionary.MergedDictionaries")!
                .Elements(Xaml + "ResourceDictionary").Single().Attribute("Source"));
            var comboStates = new (string Key, string Resource)[]
            {
                ("ComboBoxBackground", "EgControlFillBrush"),
                ("ComboBoxBackgroundPointerOver", "EgControlFillSecondaryBrush"),
                ("ComboBoxBackgroundPressed", "EgControlFillTertiaryBrush"),
                ("ComboBoxBackgroundFocused", "EgControlFillBrush"),
                ("ComboBoxBackgroundUnfocused", "EgControlFillBrush"),
                ("ComboBoxBackgroundDisabled", "EgControlFillDisabledBrush")
            };
            foreach (var theme in new[] { "Dark", "Light" })
            {
                var dictionary = Themed(text, theme);
                AssertAlias(dictionary, "TextControlBackground", "EgControlFillBrush");
                AssertAlias(dictionary, "TextControlBackgroundPointerOver", "EgControlFillSecondaryBrush");
                AssertAlias(dictionary, "TextControlBorderBrush", "EgControlStrokeBrush");
                AssertAlias(dictionary, "TextControlBorderBrushPointerOver", "EgControlStrokeSecondaryBrush");
                foreach (var (key, resource) in comboStates) AssertAlias(Themed(resources, theme), key, resource);
            }
            var contrast = Themed(text, "HighContrast");
            foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver" })
                Assert.Equal("{ThemeResource SystemColorWindowColor}", (string?)Resource(contrast, key).Attribute("Color"));
            foreach (var (key, _) in comboStates)
                Assert.Equal("{ThemeResource SystemColorWindowColor}", (string?)Resource(Themed(resources, "HighContrast"), key).Attribute("Color"));
            foreach (var key in new[] { "TextControlBorderBrush", "TextControlBorderBrushPointerOver" })
                Assert.Equal("{ThemeResource SystemColorWindowTextColor}", (string?)Resource(contrast, key).Attribute("Color"));
            foreach (var theme in new[] { "Dark", "Light", "HighContrast" })
            {
                Assert.Equal(4, Themed(text, theme).Elements().Count(), theme);
                Assert.Equal(theme == "HighContrast" ? 8 : 12, Themed(resources, theme).Elements().Count(), theme);
            }

            static XElement Themed(XElement scope, string theme) =>
                Resource(scope.Element(Xaml + "ResourceDictionary.ThemeDictionaries")!, theme);
        });
        Test("输入主题：设置搜索在设置卡片的输入资源范围外", () =>
        {
            var page = Read("src/Momoka.Shell/Views/SettingsPage.xaml");
            var search = page.Descendants(Xaml + "AutoSuggestBox")
                .Single(element => (string?)element.Attribute(X + "Name") == "SettingsSearchBox");
            Assert.False(search.Ancestors().Any(e => (string?)e.Attribute(X + "Name") == "SettingsScroll"));
        });
        Test("输入主题：设置数字框保留隐藏微调键和垂直居中", () =>
        {
            var page = Read("src/Momoka.Shell/Views/SettingsPage.xaml");
            foreach (var number in page.Descendants(Xaml + "NumberBox"))
            {
                Assert.Equal("Hidden", (string?)number.Attribute("SpinButtonPlacementMode"));
                Assert.Equal("Center", (string?)number.Attribute("VerticalAlignment"));
            }
        });
        Test("输入主题：官方控件面六档就是 WinUI 主题字典的 ControlFillColor* / ControlStrokeColor* 数值", () =>
        {
            var expected = new[]
            {
                ("EgControlFillBrush", "#0FFFFFFF", "#B3FFFFFF"),
                ("EgControlFillSecondaryBrush", "#15FFFFFF", "#80F9F9F9"),
                ("EgControlFillTertiaryBrush", "#08FFFFFF", "#4DF9F9F9"),
                ("EgControlFillDisabledBrush", "#0BFFFFFF", "#4DF9F9F9"),
                ("EgControlStrokeBrush", "#12FFFFFF", "#0F000000"),
                ("EgControlStrokeSecondaryBrush", "#18FFFFFF", "#29000000")
            };
            foreach (var theme in new[] { "Dark", "Light" })
            {
                var dictionary = Dictionaries().Single(element => (string?)element.Attribute(X + "Key") == theme);
                foreach (var (key, dark, light) in expected)
                    Assert.Equal(theme == "Dark" ? dark : light, InitialBrushColor(dictionary, key),
                        $"{theme}/{key}");
            }
            var host = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "ThemeHost.cs"));
            foreach (var (key, _, _) in expected) Assert.Contains($"(\"{key}\", theme =>", host);
        });
        Test("输入主题：详情文件选项共用输入和选项圆角、保持按钮底色，集列表牌子不再挂下拉", () =>
        {
            var page = Read(DetailPickerPage);
            var pickerStyle = ImplicitStyle(page, "local:EgPicker");
            Assert.Equal(page.Root!.Element(Xaml + "Page.Resources"), pickerStyle.Parent);
            Assert.Equal(GlobalComboStyle, (string?)pickerStyle.Attribute("BasedOn"));
            Assert.Equal("{StaticResource EgSelectionItemStyle}", (string?)pickerStyle.Elements(Xaml + "Setter")
                .Single(setter => (string?)setter.Attribute("Property") == "ItemContainerStyle").Attribute("Value"));
            Assert.False(pickerStyle.Elements(Xaml + "Setter").Any(setter => (string?)setter.Attribute("Property") == "CornerRadius"),
                "详情选择框直接继承共享输入圆角");
            foreach (var name in new[] { "ColumnPickers", "PickerPanel" })
            {
                var panel = page.Descendants(Xaml + "StackPanel")
                    .Single(element => (string?)element.Attribute(X + "Name") == name);
                var resources = panel.Element(Xaml + "StackPanel.Resources")!;
                var themes = resources.Element(Xaml + "ResourceDictionary")!
                    .Element(Xaml + "ResourceDictionary.ThemeDictionaries")!;
                foreach (var themeKey in new[] { "Dark", "Light" })
                {
                    var dict = themes.Elements(Xaml + "ResourceDictionary")
                        .Single(element => (string?)element.Attribute(X + "Key") == themeKey);
                    foreach (var key in ComboBackgroundKeys)
                    {
                        var state = key["ComboBoxBackground".Length..];
                        var target = "ButtonBackground" + (state is "Focused" or "Unfocused" ? "" : state);
                        AssertAlias(dict, key, target);
                    }
                }
                Assert.NotNull(themes.Elements(Xaml + "ResourceDictionary")
                    .SingleOrDefault(element => (string?)element.Attribute(X + "Key") == "HighContrast"));
                Assert.False(resources.Descendants().Any(element =>
                    (string?)element.Attribute(X + "Key") == "ComboBoxDropDownBackground"), "弹层背景被局部覆盖");
                var pickers = panel.Descendants().Where(element => element.Name.LocalName == "EgPicker").ToArray();
                Assert.Equal(3, pickers.Length, name + " 的文件选项范围变了");
                foreach (var picker in pickers)
                {
                    Assert.Null(picker.Attribute("Background"),
                        "详情闭合框底色应由独立画刷持有，不能在换主题时重新绑定共享按钮背景");
                    Assert.Null(picker.Attribute("CornerRadius"));
                    Assert.Null(picker.Attribute("ItemContainerStyle"));
                }
            }

            // 集列表牌子右端那颗季选择栏 2026-11-02 按用户令删了，连同它把六个全局下拉底钉回窗口色
            // （EgWindowBrush）的那套局部资源 —— 这一条现在盯着「别再长回来」：牌子上再有下拉，就得重新复核
            // 它的底色（全局那一支是实心块，压在这一页的底色上就是「贴上去的一块」）。
            var shelf = page.Descendants()
                .Single(element => (string?)element.Attribute(X + "Name") == "EpisodeHead");
            Assert.Null(shelf.Element(shelf.Name.Namespace + "ShelfHead.Resources"), "集列表牌子又有了局部下拉资源");
            Assert.False(shelf.Descendants().Any(element => element.Name.LocalName is "EgPicker" or "ComboBox"),
                "集列表牌子的右端又长出了季选择栏");

            // 2026-11-08 用户令「不要这个季度列表菜单了」：牌子只剩季名 —— 没有折角（Glyph）、没有点击面
            // （Offer）、也没有把季列表弹出来的那条事件（Invoked）。这一条盯着它别再长回来。
            Assert.Null(shelf.Attribute("Offer"));
            Assert.Null(shelf.Attribute("Invoked"));
            Assert.Null(shelf.Attribute("Glyph"));
        });
        Test("输入主题：点空白处把焦点交给卡片区，输入框回到普通控件面", () =>
        {
            var page = Read("src/Momoka.Shell/Views/SettingsPage.xaml");
            Assert.Equal("OnSettingsPointerPressed", (string?)page.Root!.Attribute("PointerPressed"));
            var code = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "SettingsPage.xaml.cs"));
            Assert.Contains("OnSettingsPointerPressed(e.OriginalSource as DependencyObject)", code);
            Assert.Contains("if (!HandlesPointerFocus(source)) FocusSettingsCards();", code);
            var focusStart = code.IndexOf("private void FocusSettingsCards", StringComparison.Ordinal);
            Assert.True(focusStart >= 0, "缺少卡片滚动区落焦");
            var focusEnd = code.IndexOf("\n    }", focusStart, StringComparison.Ordinal);
            Assert.True(focusEnd > focusStart, "无法读出卡片滚动区落焦的边界");
            var focus = code[focusStart..focusEnd];
            Assert.Contains("SettingsScroll.IsTabStop = true", focus);
            Assert.Contains("SettingsScroll.Focus(FocusState.Pointer)", focus);
            Assert.Contains("SettingsScroll.IsTabStop = tabStop", focus);
            var start = code.IndexOf("internal static bool HandlesPointerFocus", StringComparison.Ordinal);
            Assert.True(start >= 0, "缺少按下落点判断");
            var end = code.IndexOf("\n    }", start, StringComparison.Ordinal);
            Assert.True(end > start, "无法读出按下落点判断的边界");
            var guard = code[start..end];
            foreach (var control in new[] { "TextBox", "PasswordBox", "NumberBox", "ComboBox", "AutoSuggestBox",
                "ButtonBase", "ToggleSwitch", "Slider", "ListView", "ListViewItem", "ScrollBar",
                "ShortcutCaptureBox" })
                Assert.Contains(control, guard);
        });
        Test("输入主题：设置卡片亚克力统一使用卡片主题色", () =>
        {
            foreach (var dictionary in Dictionaries())
            {
                var card = Resource(dictionary, "CardBackgroundFillColorDefaultBrush");
                var themeName = dictionary.Attribute(X + "Key")?.Value;
                var role = "EgSurfaceAltColor";
                Assert.Equal("AcrylicBrush", card.Name.LocalName);
                Assert.Equal($"{{StaticResource {role}}}", (string?)card.Attribute("TintColor"), themeName + "/卡片 tint");
                Assert.Equal($"{{StaticResource {role}}}", (string?)card.Attribute("FallbackColor"), themeName + "/卡片回退色");
            }
        });
        Test("输入主题：设置导航搜索与快捷键搜索共享控件面，拒绝私设底色、描边和尺寸", () =>
        {
            var page = Read("src/Momoka.Shell/Views/SettingsPage.xaml");
            var search = Named(page, "SettingsSearchBox");
            var shortcuts = Named(page, "ShortcutSearchBox");
            Assert.Equal("ms-appx:///Theme/TextInputs.xaml", (string?)search.Element(Xaml + "AutoSuggestBox.Resources")?
                .Element(Xaml + "ResourceDictionary")?.Attribute("Source"));
            Assert.True(shortcuts.Ancestors().Contains(Named(page, "SettingsScroll")));
            Assert.Null(shortcuts.Element(Xaml + "AutoSuggestBox.Resources"));
            foreach (var box in new[] { search, shortcuts })
            {
                AssertSearchSuggestBox("SettingsPage.xaml", box);
                foreach (var (key, value) in new[] { ("Background", "{ThemeResource EgWindowBrush}"),
                    ("BorderBrush", "Transparent"), ("MinHeight", "32"), ("TextBoxStyle", "{StaticResource SettingsSearchTextBox}") })
                {
                    var fork = new XElement(box);
                    fork.SetAttributeValue(key, value);
                    Assert.Throws<AssertionException>(() => AssertSearchSuggestBox("SettingsPage.xaml", fork));
                }
            }
        });
        Test("输入主题：播放器悬浮输入区仍沿用玻璃背景，不强制改成普通表单底色", () =>
        {
            var player = Read("src/Momoka.Shell/Views/PlayerPage.xaml");
            var input = player.Descendants(Xaml + "TextBox")
                .Single(element => (string?)element.Attribute(X + "Name") == "DanmakuInputBox");
            Assert.Equal("{StaticResource PlayerDanmakuInputBrush}", (string?)input.Attribute("Background"));
            var themes = input.Descendants(Xaml + "ResourceDictionary")
                .Where(dictionary => (string?)dictionary.Attribute(X + "Key") is "Dark" or "Light").ToArray();
            Assert.Equal(2, themes.Length);
            foreach (var dictionary in themes)
                foreach (var key in new[] { "TextControlBackgroundPointerOver", "TextControlBackgroundFocused" })
                    Assert.Equal("PlayerDanmakuInputBrush", (string?)Resource(dictionary, key).Attribute("ResourceKey"));
        });
        Test("输入主题：快捷键抓键框静止用官方控件面，抓键中回侧栏色和中性焦点", () =>
        {
            var capture = Read("src/Momoka.Shell/Views/ShortcutCaptureBox.xaml");
            var border = capture.Descendants(Xaml + "Border")
                .Single(element => (string?)element.Attribute(X + "Name") == "ComboBorder");
            Assert.Equal("{ThemeResource EgControlFillBrush}", (string?)border.Attribute("Background"));
            Assert.Equal("{ThemeResource EgControlStrokeBrush}", (string?)border.Attribute("BorderBrush"));
            var focus = capture.Descendants(Xaml + "Setter")
                .Single(element => (string?)element.Attribute("Target") == "ComboBorder.BorderBrush");
            Assert.Equal("{ThemeResource EgBorderStrongBrush}", (string?)focus.Attribute("Value"));
            var fill = capture.Descendants(Xaml + "Setter")
                .Single(element => (string?)element.Attribute("Target") == "ComboBorder.Background");
            Assert.Equal("{ThemeResource EgWindowBrush}", (string?)fill.Attribute("Value"));
        });
        Test("设置输入圆角：退役重复 SettingsInputs.xaml，设置与飞牛原生页复用全局输入圆角", () =>
        {
            Assert.False(File.Exists(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "SettingsInputs.xaml")),
                "SettingsInputs.xaml 已由 Styles.xaml 全局输入样式替代");
            foreach (var (relative, document) in ProductXaml())
            {
                Assert.False(document.Descendants().Attributes().Any(attribute =>
                    attribute.Value.Contains("SettingsInputs.xaml", StringComparison.Ordinal) ||
                    attribute.Value.Contains("EgSettingsInputCornerRadius", StringComparison.Ordinal) ||
                    attribute.Value.Contains("EgSettingsComboBoxStyle", StringComparison.Ordinal)),
                    relative + " 仍引用已退役的设置输入字典");
            }
            AssertGlobalInputStyles(Read(StylesFile));
        });
        Test("设置输入圆角：六页没有局部旧圆角或显式样式绕过，数字框直接接全局搜索圆角", () =>
        {
            foreach (var name in SettingsInputPages)
                AssertSettingsInputControls(name, Read("src/Momoka.Shell/Views/" + name));
            var libraries = Read("src/Momoka.Shell/Views/FnNasLibrariesPage.xaml");
            var number = Named(libraries, "FnNasMinimumFileSize");
            Assert.Equal(SearchRadius, (string?)number.Attribute("CornerRadius"));
            Assert.Equal("{x:Bind ViewModel.MinimumFileSize, Mode=TwoWay}", (string?)number.Attribute("Value"));
            Assert.Equal("{x:Bind ViewModel.MinimumSizeVisibility, Mode=OneWay}", (string?)number.Attribute("Visibility"));
        });
        Test("设置输入圆角：两处搜索共用快捷键页尺寸和原生输入模板", () =>
        {
            var page = Read("src/Momoka.Shell/Views/SettingsPage.xaml");
            var styles = Read(StylesFile).Root!;
            var outer = Resource(styles, "EgSearchBoxStyle");
            Assert.Equal("{StaticResource DefaultAutoSuggestBoxStyle}", (string?)outer.Attribute("BasedOn"));
            Assert.Equal(4, outer.Elements().Count());
            Assert.Equal("36", Resource(styles, "EgSearchMinHeight").Value);
            Assert.Equal("{StaticResource EgSearchMinHeight}", Value(outer, "MinHeight"));
            Assert.Equal("0", Value(outer, "MinWidth"));
            Assert.Equal(SearchRadius, Value(outer, "CornerRadius"));
            Assert.Equal("{StaticResource EgSearchLeadingTextBoxStyle}", Value(outer, "TextBoxStyle"));
            var inner = Resource(styles, "EgSearchLeadingTextBoxStyle");
            Assert.Equal("{StaticResource AutoSuggestBoxTextBoxStyle}", (string?)inner.Attribute("BasedOn"));
            Assert.Equal(2, inner.Elements().Count());
            Assert.Equal("32,6,8,6", Value(inner, "Padding"));
            Assert.Equal(SearchRadius, Value(inner, "CornerRadius"));
            var glyph = Resource(styles, "EgSearchGlyphStyle");
            Assert.Equal("\uE721", Value(glyph, "Glyph"));
            Assert.Equal("{StaticResource EgBodyFontSize}", Value(glyph, "FontSize"));
            Assert.Equal("{ThemeResource EgTextDimBrush}", Value(glyph, "Foreground"));
            Assert.Equal("32", Value(glyph, "Width"));
            var search = Named(page, "SettingsSearchBox");
            Assert.Equal("{x:Bind ViewModel.SettingsSearchQuery, Mode=TwoWay}", (string?)search.Attribute("Text"));
            var shortcuts = Named(page, "ShortcutSearchBox");
            var decoration = shortcuts.Parent!.Element(Xaml + "FontIcon")!;
            Assert.Equal("False", (string?)decoration.Attribute("IsHitTestVisible"));
            Assert.Equal("Raw", (string?)decoration.Attribute("AutomationProperties.AccessibilityView"));
            foreach (var icon in new[] { Named(page, "SettingsSearchButton").Element(Xaml + "FontIcon")!, decoration })
            {
                Assert.Equal("{StaticResource EgSearchGlyphStyle}", (string?)icon.Attribute("Style"));
                foreach (var key in new[] { "Glyph", "FontSize", "Foreground", "Width" }) Assert.Null(icon.Attribute(key));
            }
            static string? Value(XElement style, string property) => (string?)style.Elements(Xaml + "Setter")
                .Single(element => (string?)element.Attribute("Property") == property).Attribute("Value");
            Assert.Equal("OnClearShortcutFilters", (string?)Named(page, "ClearShortcutSearchButton").Attribute("Click"));
            Assert.Equal("{x:Bind ViewModel.ShortcutSearchQuery, Mode=TwoWay}", (string?)shortcuts.Attribute("Text"));
            var filters = Named(page, "ShortcutFilters");
            Assert.True(filters.Descendants().Any(element => element.Name.LocalName == "WrapRow"));
            var chip = filters.Descendants(Xaml + "RadioButton").Single();
            Assert.Equal("{StaticResource EgFilterChoiceStyle}", (string?)chip.Attribute("Style"));
            Assert.Equal("{x:Bind Checked, Mode=TwoWay}", (string?)chip.Attribute("IsChecked"));
            Assert.True(shortcuts.Attribute("Background") is null, "快捷键搜索不覆盖卡片区背景规则");
        });
        Test("设置圆角：语言下拉与普通输入同档，媒体库选项和设置选项同档", () =>
        {
            var page = Read("src/Momoka.Shell/Views/SettingsPage.xaml");
            var languagePicker = page.Descendants(Xaml + "DropDownButton").Single();
            Assert.Equal(SearchRadius, (string?)languagePicker.Attribute("CornerRadius"));

            var styles = Read("src/Momoka.Shell/Theme/Styles.xaml");
            AssertRadiusStyle(Resource(styles.Root!, "EgSelectionItemStyle"), "ComboBoxItem",
                "{StaticResource DefaultComboBoxItemStyle}", CompactRadius);

            var library = Read("src/Momoka.Shell/Views/LibrarySettingsPanel.xaml");
            var surface = Named(library, "LibraryDialogSurface");
            Assert.True(surface.Attribute("CornerRadius") is null);
            Assert.Equal("{StaticResource EgLibraryPanelSurfaceStyle}", (string?)surface.Attribute("Style"));
            Assert.Equal("{StaticResource EgPanelSurfaceStyle}", (string?)Resource(styles.Root!, "EgLibraryPanelSurfaceStyle").Attribute("BasedOn"));
            Assert.Equal("{StaticResource EgCardCornerRadius}", (string?)Resource(styles.Root!, "EgPanelSurfaceStyle")
                .Elements(Xaml + "Setter").Single(e => (string?)e.Attribute("Property") == "CornerRadius").Attribute("Value"));
            Assert.Equal("{StaticResource EgSelectionItemStyle}", (string?)Resource(styles.Root!, "EgPanelComboBoxStyle")
                .Elements(Xaml + "Setter").Single(e => (string?)e.Attribute("Property") == "ItemContainerStyle").Attribute("Value"));
            foreach (var name in new[] { "ViewCombo", "SizeCombo" })
            {
                var combo = Named(library, name);
                Assert.True(combo.Attribute("CornerRadius") is null, name + " 继承全局输入圆角");
                Assert.Equal("{StaticResource EgPanelComboBoxStyle}", (string?)combo.Attribute("Style"));
                Assert.True(combo.Attribute("ItemContainerStyle") is null);
            }
        });
        Test("设置圆角：主页栏目中的媒体库展开行复用输入圆角", () =>
        {
            var page = Read("src/Momoka.Shell/Views/SettingsPage.xaml");
            var expander = Named(page, "HomeLibraryEntriesExpander");
            Assert.Equal(Xaml + "Expander", expander.Name);
            Assert.Equal(SearchRadius, (string?)expander.Attribute("CornerRadius"));
        });
        Test("设置输入圆角：拒绝搜索恢复 8 DIP、输入框自设旧值和飞牛数字框漏接", () =>
        {
            var oldSearch = Read("src/Momoka.Shell/Views/SettingsPage.xaml");
            Named(oldSearch, "SettingsSearchBox").SetAttributeValue("CornerRadius", "8");
            Assert.Throws<AssertionException>(() => AssertSettingsInputControls("SettingsPage.xaml", oldSearch));
            var localText = Read("src/Momoka.Shell/Views/FnNasSettingsPage.xaml");
            Named(localText, "FnNasServerName").SetAttributeValue("CornerRadius", "4");
            Assert.Throws<AssertionException>(() => AssertSettingsInputControls("FnNasSettingsPage.xaml", localText));
            var missingNumber = Read("src/Momoka.Shell/Views/FnNasLibrariesPage.xaml");
            AssertSettingsInputControls("FnNasLibrariesPage.xaml", missingNumber);
            Named(missingNumber, "FnNasMinimumFileSize").Attribute("CornerRadius")!.Remove();
            Assert.Throws<AssertionException>(() => AssertSettingsInputControls("FnNasLibrariesPage.xaml", missingNumber));
        });
        Test("搜索输入圆角：应用级共享资源与设置同档，隐式样式只改圆角", () =>
        {
            var styles = Read("src/Momoka.Shell/Theme/Styles.xaml");
            AssertSearchDictionary(styles);
            var app = Read("src/Momoka.Shell/App.xaml");
            Assert.Equal(1, app.Root!.Element(Xaml + "Application.Resources")!
                .Descendants(Xaml + "ResourceDictionary").Count(element =>
                    (string?)element.Attribute("Source") == "ms-appx:///Theme/Styles.xaml"));
            var textStyle = Resource(styles.Root!, "EgSearchTextBoxStyle");
            Assert.Equal("{StaticResource AutoSuggestBoxTextBoxStyle}", (string?)textStyle.Attribute("BasedOn"));
            Assert.Equal(1, textStyle.Elements().Count(), "内层只改内边距，由外层 TemplateBinding 传入圆角");
            var padding = textStyle.Elements().Single();
            Assert.Equal("Padding", (string?)padding.Attribute("Property"));
            Assert.Equal("10,0,6,0", (string?)padding.Attribute("Value"));
        });
        Test("全站输入圆角：默认输入继承平台模板，专用选择框有独立的共享圆角", () =>
            AssertGlobalInputStyles(Read("src/Momoka.Shell/Theme/Styles.xaml")));
        Test("全站输入圆角：登录、弹窗、设置、播放器和显式样式没有旧值绕过", () =>
        {
            var shared = Read("src/Momoka.Shell/Theme/Styles.xaml");
            foreach (var (path, document) in ProductXaml()) AssertProductInputRadii(path, document, shared);
            var shortcut = Read("src/Momoka.Shell/Views/ShortcutCaptureBox.xaml");
            Assert.Equal(SearchRadius, (string?)Named(shortcut, "ComboBorder").Attribute("CornerRadius"));
            Assert.Equal(SearchRadius, (string?)Named(shortcut, "ClearButton").Attribute("CornerRadius"));
            foreach (var (page, name) in new[] { ("MoviePilotResourceFacetPicker.xaml", "OpenFacet"),
                ("MoviePilotSitePicker.xaml", "ChooseSites") })
            {
                var picker = Read("src/Momoka.Shell/Views/" + page);
                var button = Named(picker, name);
                Assert.True(button.Attribute("CornerRadius") is null);
                Assert.True(StyleHasSharedRadius((string?)button.Attribute("Style") ?? "", picker, shared, []), page + "/" + name);
            }
        });
        Test("全站输入圆角：拒绝漏接数字框、登录旧值和显式下拉恢复平台样式", () =>
        {
            var shared = Read("src/Momoka.Shell/Theme/Styles.xaml");
            var missingNumber = new XDocument(shared);
            ImplicitStyle(missingNumber, "NumberBox").Remove();
            Assert.Throws<AssertionException>(() => AssertGlobalInputStyles(missingNumber));
            const string playerPath = "src/Momoka.Shell/Views/PlayerPage.xaml";
            var player = Read(playerPath);
            var overlay = Named(player, "DanmakuInputBox");
            AssertProductInputRadii(playerPath, player, shared);
            Assert.Throws<AssertionException>(() => AssertProductInputRadii("SettingsPage.xaml", player, shared));
            overlay.SetAttributeValue(X + "Name", "OtherInput");
            Assert.Throws<AssertionException>(() => AssertProductInputRadii(playerPath, player, shared));
            overlay.SetAttributeValue(X + "Name", "DanmakuInputBox");
            overlay.SetAttributeValue("CornerRadius", SearchRadius);
            Assert.Throws<AssertionException>(() => AssertProductInputRadii(playerPath, player, shared));
            var login = Read("src/Momoka.Shell/Views/SignInPage.xaml");
            Named(login, "ServerBox").SetAttributeValue("CornerRadius", "8");
            Assert.Throws<AssertionException>(() => AssertProductInputRadii("SignInPage.xaml", login, shared));
            var editor = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionEditor.xaml");
            Named(editor, "QualityInput").SetAttributeValue("Style", "{StaticResource DefaultComboBoxStyle}");
            Assert.Throws<AssertionException>(() => AssertProductInputRadii("MoviePilotSubscriptionEditor.xaml", editor, shared));
            var download = Read("src/Momoka.Shell/Views/MoviePilotDownloadDialog.xaml");
            download.Descendants(Xaml + "ComboBox").First().SetAttributeValue("CornerRadius", "0");
            Assert.Throws<AssertionException>(() => AssertProductInputRadii("MoviePilotDownloadDialog.xaml", download, shared));
            var localImplicit = new XDocument(new XElement(Xaml + "Page",
                new XElement(Xaml + "Page.Resources", new XElement(Xaml + "Style",
                    new XAttribute("TargetType", "TextBox"), new XAttribute("BasedOn", "{StaticResource DefaultTextBoxStyle}")))));
            Assert.Throws<AssertionException>(() => AssertProductInputRadii("Page.xaml", localImplicit, shared));
        });
        Test("编辑订阅：优先级规则组复用订阅站点的就地展开字段", () =>
        {
            var editor = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionEditor.xaml");
            var picker = Named(editor, "FilterGroupsInput");
            var panel = Named(editor, "FilterGroupsPanel");
            Assert.Equal(Xaml + "ToggleButton", picker.Name);
            Assert.Equal("{StaticResource EgPanelTogglePickerStyle}", (string?)picker.Attribute("Style"));
            Assert.Equal("{x:Bind ViewModel.FilterGroupsExpanded, Mode=TwoWay}", (string?)picker.Attribute("IsChecked"));
            Assert.Equal("{x:Bind ViewModel.FilterSummary, Mode=OneWay}",
                (string?)picker.Descendants(Xaml + "TextBlock").Single().Attribute("Text"));
            Assert.Equal(Xaml + "Border", panel.Name);
            Assert.True(ReferenceEquals(picker.ElementsAfterSelf().FirstOrDefault(), panel), "规则组面板应紧接在字段下面");
            Assert.Equal("{x:Bind ViewModel.FilterGroupsPanelVisibility, Mode=OneWay}", (string?)panel.Attribute("Visibility"));
            Assert.True(panel.Attribute("Width") is null && panel.Attribute("MaxWidth") is null
                && (string?)panel.Attribute("HorizontalAlignment") is null or "Stretch", "规则组面板应随字段拉伸");
            Assert.False(picker.Parent!.Descendants().Any(element => element.Name.LocalName.Contains("Flyout", StringComparison.Ordinal)),
                "规则组又使用了浮层");
        });
        Test("编辑订阅：规则组展开后复用站点选项行并保留清空入口", () =>
        {
            var editor = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionEditor.xaml");
            var panel = Named(editor, "FilterGroupsPanel");
            var sitesPanel = Named(editor, "SubscriptionSitesPanel");
            Assert.Equal("{StaticResource EgPanelOptionsSurfaceStyle}", (string?)sitesPanel.Attribute("Style"));
            Assert.Equal((string?)sitesPanel.Attribute("Style"), (string?)panel.Attribute("Style"));
            foreach (var property in new[] { "Margin", "Background", "BorderBrush", "BorderThickness", "CornerRadius" })
                Assert.True(sitesPanel.Attribute(property) is null && panel.Attribute(property) is null, property);

            var list = panel.Descendants(Xaml + "ScrollViewer").Single();
            Assert.Equal("260", (string?)list.Attribute("MaxHeight"));
            Assert.Equal("Auto", (string?)list.Attribute("VerticalScrollBarVisibility"));
            var options = list.Descendants(Xaml + "ItemsControl").Single();
            Assert.Equal("{x:Bind ViewModel.FilterGroups, Mode=OneWay}", (string?)options.Attribute("ItemsSource"));
            Assert.Equal("{StaticResource EditorSiteOptionTemplate}", (string?)options.Attribute("ItemTemplate"));
            var clear = Named(editor, "ClearEditorFilters");
            Assert.True(clear.Ancestors().Contains(panel), "跟随系统入口应在规则组面板内");
            Assert.Equal("跟随系统", (string?)clear.Attribute("Content"));
            Assert.Equal("OnClearFilters", (string?)clear.Attribute("Click"));
        });
        Test("编辑订阅：站点和规则组的展开描边、选项整行高亮只作用于各自控件，高对比度交给系统", () =>
        {
            var editor = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionEditor.xaml");
            var pickers = LocalThemes("MoviePilotSubscriptionPicker.xaml", "SubscriptionSitesInput", "FilterGroupsInput");
            var options = LocalThemes("MoviePilotSubscriptionOptions.xaml", "SubscriptionSitesPanel", "FilterGroupsPanel");
            foreach (var theme in new[] { "Dark", "Light" })
            {
                var picker = Resource(pickers, theme);
                Assert.Equal(21, picker.Elements().Count(), theme);
                foreach (var role in new[] { "Background", "BorderBrush", "Foreground" })
                {
                    foreach (var state in new[] { "", "PointerOver", "Pressed", "Disabled" })
                        CheckAlias(role + state, "ComboBox" + role + state);
                    foreach (var state in new[] { "", "PointerOver", "Pressed" })
                        CheckAlias(role + "Checked" + state, role == "BorderBrush" ? "EgAccentBrush" : "ComboBox" + role + state);
                }

                var rows = Resource(options, theme);
                Assert.Equal(4, rows.Elements().Count(), theme);
                foreach (var state in new[] { "Checked", "Unchecked" })
                {
                    CheckRow(state + "PointerOver", "SubtleFillColorSecondary");
                    CheckRow(state + "Pressed", "SubtleFillColorTertiary");
                }

                void CheckAlias(string suffix, string target)
                {
                    var key = "ToggleButton" + suffix;
                    Assert.Equal(Xaml + "StaticResource", Resource(picker, key).Name, key);
                    AssertAlias(picker, key, target);
                }

                void CheckRow(string suffix, string color)
                {
                    var brush = Resource(rows, "CheckBoxBackground" + suffix);
                    Assert.Equal(Xaml + "SolidColorBrush", brush.Name, suffix);
                    Assert.Equal($"{{ThemeResource {color}}}", (string?)brush.Attribute("Color"), suffix);
                }
            }

            XElement LocalThemes(string file, params string[] names)
            {
                var source = "ms-appx:///Theme/" + file;
                foreach (var name in names)
                {
                    var owner = Named(editor, name);
                    var local = owner.Element(Xaml + (owner.Name.LocalName + ".Resources"))!.Elements().Single();
                    var merged = local.Elements().Single();
                    Assert.Equal(Xaml + "ResourceDictionary.MergedDictionaries", merged.Name, name);
                    Assert.Equal(source, (string?)merged.Elements().Single().Attribute("Source"), name);
                }
                Assert.Equal(names.Length, editor.Descendants().Count(node => (string?)node.Attribute("Source") == source));
                Assert.False(Read("src/Momoka.Shell/App.xaml").Descendants().Any(node => (string?)node.Attribute("Source") == source));
                var themes = Read("src/Momoka.Shell/Theme/" + file).Root!.Elements().Single();
                Assert.Equal(Xaml + "ResourceDictionary.ThemeDictionaries", themes.Name, file);
                Assert.Equal(3, themes.Elements().Count(), file);
                Assert.False(Resource(themes, "HighContrast").HasElements, file);
                return themes;
            }
        });
        Test("编辑订阅：订阅站点是与搜索周期同一套壳的就地展开字段", () =>
        {
            // 2026-11-20 用户先拿参考图要「54 高、缺口标签、地球图标」；实屏后改口「不能改成跟下面
            // 搜索周期一样的吗」，并确认列表仍就地展开。于是壳换回 ComboBox 那档，展开行为不变。
            var editor = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionEditor.xaml");
            var resources = editor.Root!.Element(Xaml + "UserControl.Resources")!.Element(Xaml + "ResourceDictionary")!;

            var shared = Read(StylesFile).Root!;
            var fieldStyle = Resource(shared, "EgPanelTogglePickerStyle");
            Assert.Equal("ToggleButton", (string?)fieldStyle.Attribute("TargetType"));
            Assert.Equal("{StaticResource DefaultToggleButtonStyle}", (string?)fieldStyle.Attribute("BasedOn"));
            var fieldSetters = fieldStyle.Elements(Xaml + "Setter").ToDictionary(
                setter => (string)setter.Attribute("Property")!, setter => (string?)setter.Attribute("Value"));
            // 与搜索周期的 ComboBox 同一档：32 高、10 圆角（EgSearchCornerRadius）、1 像素边、
            // 12,5,0,7 内边距、组合框的底与描边。
            Assert.Equal("{StaticResource EgPickerRowHeight}", fieldSetters["MinHeight"], "订阅站点字段没有跟搜索周期一样高");
            Assert.Equal("{StaticResource EgSearchCornerRadius}", fieldSetters["CornerRadius"]);
            Assert.Equal("{StaticResource EgCardBorderThickness}", fieldSetters["BorderThickness"]);
            Assert.Equal("12,5,0,7", fieldSetters["Padding"]);
            Assert.Equal("{ThemeResource ComboBoxBackground}", fieldSetters["Background"]);
            Assert.Equal("{ThemeResource TextControlBorderBrush}", fieldSetters["BorderBrush"]);
            Assert.Equal("Stretch", fieldSetters["HorizontalAlignment"]);
            Assert.Equal("Stretch", fieldSetters["HorizontalContentAlignment"]);

            var field = Named(editor, "SubscriptionSitesInput");
            Assert.Equal(Xaml + "ToggleButton", field.Name);
            Assert.Equal("{StaticResource EgPanelTogglePickerStyle}", (string?)field.Attribute("Style"));
            Assert.Equal("{x:Bind ViewModel.SitesExpanded, Mode=TwoWay}", (string?)field.Attribute("IsChecked"));
            Assert.Equal("订阅站点", (string?)field.Attribute("AutomationProperties.Name"));
            // 字段里：已选摘要 + 会翻面的箭头，地球图标跟缺口标签一起退役。
            Assert.False(field.Descendants(Xaml + "FontIcon").Any(icon => (string?)icon.Attribute("Glyph") == "\uE774"),
                "订阅站点字段又放回了地球图标");
            Assert.Equal("{x:Bind ViewModel.SitesSummary, Mode=OneWay}",
                (string?)field.Descendants(Xaml + "TextBlock").Single().Attribute("Text"));
            var chevron = field.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "SiteChevron");
            Assert.Equal("FontIcon", chevron.Name.LocalName);
            Assert.Equal("\uE70D", (string?)chevron.Attribute("Glyph"));
            Assert.Equal("38", (string?)field.Descendants(Xaml + "ColumnDefinition").Last().Attribute("Width"),
                "箭头列不是 ComboBox 那档 38");
            Assert.Equal("0,0,14,0", (string?)chevron.Attribute("Margin"));
            foreach (var picker in new[] { field, Named(editor, "FilterGroupsInput") })
            {
                var summary = picker.Descendants(Xaml + "TextBlock").Single();
                var icon = picker.Descendants(Xaml + "FontIcon").Single();
                Assert.Equal("{StaticResource EgBodyFontSize}", (string?)summary.Attribute("FontSize"));
                Assert.True(summary.Attribute("Foreground") is null && summary.Attribute("Style") is null
                    && icon.Attribute("Foreground") is null, "摘要和箭头须随选中、禁用和高对比度状态继承实际前景色");
            }
            var rotation = chevron.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "SiteChevronRotation");
            Assert.Equal("6", (string?)rotation.Attribute("CenterX"));
            Assert.Equal("6", (string?)rotation.Attribute("CenterY"));
            var code = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionEditor.xaml.cs"));
            Assert.True(code.Contains("SyncChoicePanel(ViewModel.SitesExpanded, SiteChevronRotation, SubscriptionSitesPanel)", StringComparison.Ordinal)
                && code.Contains("rotation.Angle = expanded ? 180 : 0", StringComparison.Ordinal),
                "展开时箭头没有翻上去");
            Assert.Contains("SyncChoicePanel(ViewModel.FilterGroupsExpanded, FilterGroupsChevronRotation, FilterGroupsPanel)", code);
            Assert.Contains("var from = rotation.Angle;", code);
            Assert.Contains("board.AddDouble(rotation, \"Angle\", from, to, duration", code);
            Assert.Contains("version == _siteChange && ViewModel.SitesExpanded", code);
            Assert.Contains("version == _filterChange && ViewModel.FilterGroupsExpanded", code);
            Assert.False(code.Contains("rotation.Angle == 180", StringComparison.Ordinal), "滚动不应等待装饰箭头转完");
            var probe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.SubscriptionEditor.cs"));
            Assert.Contains("CheckChoiceAsync(sites", probe);
            Assert.Contains("CheckChoiceAsync(filters", probe);
            Assert.Contains("IToggleProvider", probe);

            // 标签回到框上方，与「质量」「搜索周期」同级：复用字段标签的字色和留白。
            var siteFields = Named(editor, "SiteFields");
            Assert.True(siteFields.Attribute("Margin") is null, "订阅站点还在自己加字段组上边距");
            var label = Named(editor, "SubscriptionSitesLabel");
            Assert.Equal("订阅站点", (string?)label.Attribute("Text"));
            Assert.Equal("{StaticResource EgPanelFieldLabelStyle}", (string?)label.Attribute("Style"));
            Assert.True(label.Attribute("Margin") is null);
            Assert.False(editor.Descendants(Xaml + "Border").Any(border =>
                    (string?)border.Attribute(X + "Name") == "SubscriptionSitesLabelPlate"),
                "缺口标签的垫片又回来了");

            // 展开的列表是字段下面一块独立的面板，把内容往下推；不再有浮层，也没有「跟随系统」那一行。
            var panel = Named(editor, "SubscriptionSitesPanel");
            Assert.Equal(Xaml + "Border", panel.Name);
            Assert.Equal("{x:Bind ViewModel.SitesPanelVisibility, Mode=OneWay}", (string?)panel.Attribute("Visibility"));
            var surface = Resource(shared, "EgPanelOptionsSurfaceStyle").Elements(Xaml + "Setter")
                .ToDictionary(setter => (string)setter.Attribute("Property")!, setter => (string?)setter.Attribute("Value"));
            Assert.Equal("{StaticResource EgSearchCornerRadius}", surface["CornerRadius"]);
            Assert.Equal("{StaticResource EgCardBorderThickness}", surface["BorderThickness"]);
            Assert.Equal("0,2,0,0", surface["Margin"]);
            Assert.Equal("0,4", surface["Padding"]);
            var options = panel.Descendants(Xaml + "ItemsControl").Single();
            Assert.Equal("{x:Bind ViewModel.Sites, Mode=OneWay}", (string?)options.Attribute("ItemsSource"));
            Assert.Equal("{StaticResource EditorSiteOptionTemplate}", (string?)options.Attribute("ItemTemplate"));
            Assert.Equal("260", (string?)panel.Descendants(Xaml + "ScrollViewer").Single().Attribute("MaxHeight"));
            Assert.False(editor.Descendants(Xaml + "HyperlinkButton").Any(link => (string?)link.Attribute("Content") == "跟随系统"
                    && (string?)link.Attribute(X + "Name") == "ClearEditorSites"),
                "订阅站点又放回了「跟随系统」清空行");
            Assert.False(File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views",
                "MoviePilotSubscriptionEditor.xaml.cs")).Contains("OnClearSites", StringComparison.Ordinal),
                "订阅站点还留着清空站点的处理器");

            var optionStyle = Resource(shared, "EgPanelOptionStyle");
            var filterOptions = Resource(Read("src/Momoka.Shell/Views/FilterPanel.xaml").Root!
                .Element(Xaml + "UserControl.Resources")!.Element(Xaml + "ResourceDictionary")!, "EgFilterOptionStyle");
            Assert.Equal("{StaticResource EgPanelOptionStyle}", (string?)filterOptions.Attribute("BasedOn"));
            var optionSetters = optionStyle.Elements(Xaml + "Setter").ToDictionary(
                setter => (string)setter.Attribute("Property")!, setter => (string?)setter.Attribute("Value"));
            // 用户一句「展开的选项太大了」：从 48 高／24 内缩／16 号改成组合框下拉那一档。
            Assert.Equal("{StaticResource EgPickerRowHeight}", optionSetters["MinHeight"], "站点行没有跟组合框下拉一样高");
            Assert.Equal("0,1", optionSetters["Margin"]);
            Assert.Equal("11,5,11,5", optionSetters["Padding"]);
            var optionTemplate = Resource(resources, "EditorSiteOptionTemplate");
            Assert.Equal("{StaticResource EgBodyStyle}",
                (string?)optionTemplate.Descendants(Xaml + "TextBlock").Single().Attribute("Style"),
                "站点行的文字没有回到 14 号正文");
            Assert.Equal("{StaticResource EgPanelOptionStyle}",
                (string?)optionTemplate.Descendants(Xaml + "CheckBox").Single().Attribute("Style"));
        });
        Test("搜索输入圆角：所有产品 AutoSuggestBox 继承共享样式，无局部旧值或遮蔽", () =>
        {
            var count = 0;
            foreach (var (path, document) in ProductXaml())
            {
                foreach (var search in document.Descendants(Xaml + "AutoSuggestBox"))
                {
                    AssertSearchSuggestBox(path, search);
                    count++;
                }
                foreach (var style in document.Descendants(Xaml + "Style").Where(element =>
                    (string?)element.Attribute("TargetType") == "AutoSuggestBox"))
                {
                    Assert.True(path is "src/Momoka.Shell/Theme/Styles.xaml" or "src/Momoka.Shell/Theme/DialogControls.xaml", path);
                    Assert.Equal("{StaticResource DefaultAutoSuggestBoxStyle}", (string?)style.Attribute("BasedOn"));
                    Assert.Equal(SearchRadius, (string?)style.Elements(Xaml + "Setter").Single(e =>
                        (string?)e.Attribute("Property") == "CornerRadius").Attribute("Value"));
                }
                foreach (var radius in document.Descendants().Where(element =>
                    (string?)element.Attribute(X + "Key") == SearchRadiusKey))
                    Assert.True(path == "src/Momoka.Shell/Theme/Styles.xaml" && radius.Parent == document.Root,
                        path + " 不局部重定义共享搜索圆角");
            }
            Assert.Equal(11, count, "番剧、主搜索、标题搜索、版本、字幕弹窗、整理、剧集整理、音乐与两处设置搜索均纳入检查");
        });
        Test("搜索栏：标题、库、音乐、版本、字幕与剧资源沿用快捷键输入面，保留原生右侧提交和站点", () =>
        {
            foreach (var (page, name, submitted) in new[] { ("ShellPage.xaml", "TitleSearchBox", ""),
                ("LibraryPage.xaml", "SearchInput", "OnSearchSubmitted"), ("MusicLibraryPage.xaml", "MusicSearch", "OnSearch"),
                ("MoviePilotVersionsView.xaml", "SearchInput", "OnSearch"), ("MoviePilotSearchDialog.xaml", "SubtitleSearchInput", "OnSubtitleSearch"),
                ("MoviePilotSeriesReorganizeDialog.xaml", "ResourceSearch", "OnSearchSubmitted") })
            {
                var document = Read("src/Momoka.Shell/Views/" + page);
                var search = Named(document, name);
                AssertSearchSuggestBox(page, search);
                Assert.Equal(submitted, (string?)search.Attribute("QuerySubmitted") ?? "", page);
                if (page.StartsWith("MoviePilot", StringComparison.Ordinal))
                {
                    Assert.True(document.Descendants(Xaml + "ResourceDictionary").Any(d =>
                        (string?)d.Attribute("Source") == "ms-appx:///Theme/DialogControls.xaml"), page);
                    Assert.Null(search.Element(Xaml + "AutoSuggestBox.Resources"), page);
                }
                else Assert.Equal("ms-appx:///Theme/TextInputs.xaml", (string?)search.Element(Xaml + "AutoSuggestBox.Resources")?
                    .Element(Xaml + "ResourceDictionary")?.Attribute("Source"), page);
                foreach (var (property, value) in new[] { ("QueryIcon", ""), ("Style", ""), ("MinHeight", "40"),
                    ("Background", "{ThemeResource EgInputGlassBrush}"), ("TextBoxStyle", "{StaticResource EgSearchLeadingTextBoxStyle}") })
                {
                    var fork = new XElement(search);
                    fork.SetAttributeValue(property, value);
                    Assert.Throws<AssertionException>(() => AssertSearchSuggestBox(page, fork));
                }
            }
        });
        Test("表单检索：番剧和历史使用搜索面，混合媒体编号保留自动识别、建议与编辑", () =>
        {
            foreach (var (page, name, submitted) in new[] { ("AniBtSearchPanel.xaml", "AnimeSearchInput", "OnSearch"),
                ("MoviePilotReorganizeDialog.xaml", "HistoryQuery", "OnHistoryQuery"),
                ("MoviePilotReorganizeDialog.xaml", "MediaIdBox", "OnMediaIdQuery") })
            {
                var document = Read("src/Momoka.Shell/Views/" + page);
                var field = Named(document, name);
                AssertSearchSuggestBox(page, field);
                Assert.True(document.Descendants(Xaml + "ResourceDictionary").Any(d =>
                    (string?)d.Attribute("Source") == "ms-appx:///Theme/DialogControls.xaml"), page);
                Assert.Equal(submitted, (string?)field.Attribute("QuerySubmitted"));
                var mixed = name == "MediaIdBox";
                if (mixed)
                {
                    Assert.Equal("OnMediaIdChanged", (string?)field.Attribute("TextChanged"));
                    Assert.Equal("OnSuggestionChosen", (string?)field.Attribute("SuggestionChosen"));
                }
                if (name == "AnimeSearchInput")
                {
                    Assert.Equal("Collapsed", (string?)field.Attribute("Visibility"));
                    Assert.Equal("OnSearchTextChanged", (string?)field.Attribute("TextChanged"));
                }
                foreach (var (property, value) in new[] { ("Style", mixed ? "{StaticResource EgSearchBoxStyle}" : ""),
                    ("TextBoxStyle", "{StaticResource EgSearchTextBoxStyle}"), ("Header", ""), ("QueryIcon", ""), ("Height", "36") })
                {
                    var fork = new XElement(field);
                    fork.SetAttributeValue(property, value);
                    Assert.Throws<AssertionException>(() => AssertSearchSuggestBox(page, fork));
                }
            }
        });
        Test("带标签的关键词框：保留表单行高、独立查找和即时筛选", () =>
        {
            foreach (var (page, name) in SearchTextInputs.Where(item => item.Name is "KeywordBox" or "FilterText" or "DownloadSearchText"))
            {
                var document = Read("src/Momoka.Shell/Views/" + page);
                var field = Named(document, name);
                Assert.False(string.IsNullOrWhiteSpace((string?)field.Attribute("Header")), name);
                foreach (var property in new[] { "Style", "Height", "Background", "BorderBrush", "CornerRadius", "Template" })
                    Assert.Null(field.Attribute(property), page + "/" + property);
                Assert.Null(field.Element(Xaml + "TextBox.Resources"));
                if (name == "KeywordBox")
                {
                    Assert.Equal("OnKeywordKeyDown", (string?)field.Attribute("KeyDown"));
                    Assert.Equal("OnSearchClicked", (string?)Named(document, "SearchButton").Attribute("Click"));
                }
                else if (name == "DownloadSearchText")
                {
                    Assert.Equal("{x:Bind ViewModel.SearchText, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}", (string?)field.Attribute("Text"));
                    Assert.Equal("{x:Bind ViewModel.SearchCommand}", (string?)Named(document, "SubmitDownloadSearch").Attribute("Command"));
                }
                else Assert.Equal("{x:Bind ViewModel.Text, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}", (string?)field.Attribute("Text"));
            }
        });
        Test("订阅墙：名称筛选与快捷键搜索共享高度、图标和输入面，保留即时生效与清空", () =>
        {
            var styles = Read(StylesFile).Root!;
            var style = Resource(styles, "EgSearchFieldStyle");
            Assert.Equal("TextBox", (string?)style.Attribute("TargetType"));
            Assert.Equal("{StaticResource EgTextBoxStyle}", (string?)style.Attribute("BasedOn"));
            Assert.Equal(2, style.Elements().Count());
            Assert.Equal("{StaticResource EgSearchMinHeight}", (string?)style.Elements(Xaml + "Setter")
                .Single(e => (string?)e.Attribute("Property") == "MinHeight").Attribute("Value"));
            Assert.Equal("0", (string?)style.Elements(Xaml + "Setter")
                .Single(e => (string?)e.Attribute("Property") == "MinWidth").Attribute("Value"));
            var wall = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionWallView.xaml");
            var keyword = Named(wall, "WallKeywordBox");
            Assert.Equal("{StaticResource EgSearchFieldStyle}", (string?)keyword.Attribute("Style"));
            Assert.Equal("ms-appx:///Theme/TextInputs.xaml", (string?)keyword.Element(Xaml + "TextBox.Resources")?
                .Element(Xaml + "ResourceDictionary")?.Attribute("Source"));
            Assert.Equal("32,6,30,6", (string?)keyword.Attribute("Padding"));
            foreach (var property in new[] { "Height", "MinHeight", "Background", "BorderBrush", "CornerRadius" })
                Assert.Null(keyword.Attribute(property), property);
            Assert.Equal("{x:Bind ViewModel.WallKeyword, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}", (string?)keyword.Attribute("Text"));
            var icon = keyword.Parent!.Elements(Xaml + "FontIcon").Single();
            Assert.Equal("{StaticResource EgSearchGlyphStyle}", (string?)icon.Attribute("Style"));
            Assert.Equal("False", (string?)icon.Attribute("IsHitTestVisible"));
            Assert.Equal("Raw", (string?)icon.Attribute("AutomationProperties.AccessibilityView"));
            Assert.Equal("OnClearKeyword", (string?)Named(wall, "WallKeywordClear").Attribute("Click"));
            Assert.Equal("OnWallKeywordGotFocus", (string?)keyword.Attribute("GotFocus"));
            Assert.Equal("OnWallKeywordLostFocus", (string?)keyword.Attribute("LostFocus"));
            var wallCode = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionWallView.xaml.cs"));
            Assert.Contains("keyword.Length > 0 && !_wallKeywordFocused", wallCode);
            Assert.Contains("WallKeywordBox.Focus(FocusState.Keyboard);", wallCode);
        });
        Test("搜索输入圆角：六处普通关键词框继续接共享键", () =>
        {
            foreach (var (page, name) in SearchTextInputs)
            {
                var search = Named(Read("src/Momoka.Shell/Views/" + page), name);
                Assert.Equal(Xaml + "TextBox", search.Name);
                if (search.Attribute("CornerRadius") is not null)
                    Assert.Equal(SearchRadius, (string?)search.Attribute("CornerRadius"), page + "/" + name);
                else
                {
                    Assert.True(search.Document!.Descendants(Xaml + "ResourceDictionary").Any(e =>
                        (string?)e.Attribute("Source") == "ms-appx:///Theme/DialogControls.xaml"), page + "/" + name);
                    var controls = Read("src/Momoka.Shell/Theme/DialogControls.xaml");
                    var style = ImplicitStyle(controls, "TextBox");
                    Assert.True(StyleHasSharedRadius((string?)style.Attribute("BasedOn") ?? "", controls,
                        Read("src/Momoka.Shell/Theme/Styles.xaml"), []), page + "/" + name);
                }
            }
        });
        Test("搜索输入圆角：内存反例拒绝样式夹带颜色和搜索恢复旧 20 DIP", () =>
        {
            var extraColor = Read("src/Momoka.Shell/Theme/Styles.xaml");
            AssertSearchDictionary(extraColor);
            ImplicitStyle(extraColor, "AutoSuggestBox").Add(new XElement(Xaml + "Setter",
                new XAttribute("Property", "Background"), new XAttribute("Value", "Transparent")));
            Assert.Throws<AssertionException>(() => AssertSearchDictionary(extraColor));
            const string libraryPath = "src/Momoka.Shell/Views/LibraryPage.xaml";
            var oldRadius = Named(Read(libraryPath), "SearchInput");
            AssertSearchSuggestBox(libraryPath, oldRadius);
            oldRadius.SetAttributeValue("CornerRadius", "20");
            Assert.Throws<AssertionException>(() => AssertSearchSuggestBox(libraryPath, oldRadius));
        });
    }

    private static void AssertSearchDictionary(XDocument document)
    {
        AssertSharedRadius(document, SearchRadiusKey);
        var style = ImplicitStyle(document, "AutoSuggestBox");
        Assert.Equal(document.Root, style.Parent, "隐式搜索样式定义在共享字典顶层");
        AssertRadiusStyle(style, "AutoSuggestBox", "{StaticResource DefaultAutoSuggestBoxStyle}", SearchRadius);
    }

    private static void AssertGlobalInputStyles(XDocument document)
    {
        AssertSearchDictionary(document);
        AssertSharedRadius(document, "EgPickerCornerRadius");
        foreach (var type in new[] { "TextBox", "PasswordBox", "ComboBox" })
        {
            AssertRadiusStyle(Resource(document.Root!, "Eg" + type + "Style"), type,
                $"{{StaticResource Default{type}Style}}", SearchRadius, matchPopup: type == "ComboBox");
            var style = ImplicitStyle(document, type);
            Assert.Equal($"{{StaticResource Eg{type}Style}}", (string?)style.Attribute("BasedOn"));
            Assert.Equal(0, style.Elements().Count());
        }
        var number = ImplicitStyle(document, "NumberBox");
        Assert.True(number.Attribute("BasedOn") is null, "数字框保持类型默认模板，无命名默认样式可继承");
        Assert.Equal(SearchRadius, (string?)number.Elements(Xaml + "Setter").Single().Attribute("Value"));
        Assert.Equal("CornerRadius", (string?)number.Elements(Xaml + "Setter").Single().Attribute("Property"));
        Assert.Equal("{StaticResource EgComboBoxStyle}", (string?)ImplicitStyle(document, "local:EgPicker").Attribute("BasedOn"));
        foreach (var key in new[] { ControlRadiusKey, OverlayRadiusKey })
            AssertSharedRadius(document, key);
    }

    private static void AssertSharedRadius(XDocument document, string key)
    {
        var radius = document.Descendants().Single(element => (string?)element.Attribute(X + "Key") == key);
        Assert.Equal(Xaml + "CornerRadius", radius.Name);
        Assert.Equal(document.Root, radius.Parent, key + " 由应用共享字典统一提供");
        Assert.True(double.TryParse(radius.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) && value >= 0, key + " 须声明有效的统一半径");
    }

    private static void AssertProductInputRadii(string path, XDocument document, XDocument shared)
    {
        foreach (var control in document.Descendants().Where(element =>
            SettingsInputTypes.Contains(element.Name.LocalName, StringComparer.Ordinal)
                || element.Name.LocalName is "EgPicker"))
        {
            var radius = (string?)control.Attribute("CornerRadius");
            // 弹幕输入和发送键在画面上组成一组。仅该控件跟随播放器圆角，其他输入仍跟随表单。
            if (path == "src/Momoka.Shell/Views/PlayerPage.xaml" && control.Name == Xaml + "TextBox"
                && (string?)control.Attribute(X + "Name") == "DanmakuInputBox")
                Assert.Equal("{StaticResource EgPlayerControlCornerRadius}", radius, "弹幕输入应随发送键调整圆角");
            else
                Assert.True(radius is null || IsSharedRadius(radius), path + "/" + control.Name.LocalName + " 自设旧圆角");
            var style = (string?)control.Attribute("Style");
            if (style is not null) Assert.True(StyleHasSharedRadius(style, document, shared, []), path + "/" + style);
        }
        foreach (var style in document.Descendants(Xaml + "Style").Where(style =>
            SettingsInputTypes.Contains((string?)style.Attribute("TargetType") ?? "", StringComparer.Ordinal) ||
            (string?)style.Attribute("TargetType") == "local:EgPicker"))
        {
            if (style.Attribute(X + "Key") is null && path != "src/Momoka.Shell/Theme/Styles.xaml")
            {
                var radiusSetter = style.Elements(Xaml + "Setter").FirstOrDefault(setter =>
                    (string?)setter.Attribute("Property") == "CornerRadius");
                var inheritsRadius = (string?)style.Attribute("BasedOn") == GlobalComboStyle ||
                    StyleHasSharedRadius((string?)style.Attribute("BasedOn") ?? "", document, shared, []);
                Assert.True(radiusSetter is not null && IsSharedRadius((string?)radiusSetter.Attribute("Value")) || inheritsRadius,
                    path + " 局部隐式样式绕过全站圆角");
            }
            foreach (var setter in style.Elements(Xaml + "Setter").Where(setter =>
                (string?)setter.Attribute("Property") == "CornerRadius"))
                Assert.True(IsSharedRadius((string?)setter.Attribute("Value")), path + " 样式自设旧圆角");
        }
    }

    private static bool StyleHasSharedRadius(string reference, XDocument local, XDocument shared, HashSet<string> seen)
    {
        if (!reference.StartsWith("{StaticResource ", StringComparison.Ordinal) || !reference.EndsWith('}')) return false;
        var key = reference[16..^1];
        if (!seen.Add(key)) return false;
        var style = local.Descendants(Xaml + "Style").FirstOrDefault(element => (string?)element.Attribute(X + "Key") == key)
            ?? shared.Descendants(Xaml + "Style").FirstOrDefault(element => (string?)element.Attribute(X + "Key") == key);
        if (style is null) return false;
        var radius = style.Elements(Xaml + "Setter").FirstOrDefault(setter => (string?)setter.Attribute("Property") == "CornerRadius");
        if (radius is not null) return IsSharedRadius((string?)radius.Attribute("Value"));
        return StyleHasSharedRadius((string?)style.Attribute("BasedOn") ?? "", local, shared, seen);
    }

    private static bool IsSharedRadius(string? value) => value is SearchRadius or "{StaticResource EgPickerCornerRadius}";

    private static void AssertSearchSuggestBox(string path, XElement search)
    {
        var identity = path + "/" + (string?)search.Attribute(X + "Name");
        foreach (var property in new[] { "Style", "Template", "CornerRadius" })
            Assert.True(search.Element(Xaml + "AutoSuggestBox." + property) is null,
                identity + " 不用属性元素绕过共享圆角或平台模板");
        Assert.Null(search.Attribute("Template"), identity);
        if ((string?)search.Attribute(X + "Name") is "SettingsSearchBox" or "ShortcutSearchBox")
        {
            Assert.Equal("{StaticResource EgSearchBoxStyle}", (string?)search.Attribute("Style"), identity);
            foreach (var property in new[] { "Background", "BorderBrush", "BorderThickness", "MinHeight", "MinWidth",
                "Height", "CornerRadius", "TextBoxStyle", "Padding", "QueryIcon" })
            {
                Assert.Null(search.Attribute(property), identity + "/" + property);
                Assert.Null(search.Element(Xaml + "AutoSuggestBox." + property), identity + "/" + property);
            }
            Assert.False(search.Descendants().Attributes().Any(a => a.Value.Contains("EgAccentBrush", StringComparison.Ordinal)));
        }
        else if ((string?)search.Attribute(X + "Name") is "TitleSearchBox" or "SearchInput" or "MusicSearch" or "SubtitleSearchInput" or "ResourceSearch")
        {
            Assert.Equal("{StaticResource EgSearchBoxStyle}", (string?)search.Attribute("Style"), identity);
            Assert.Equal("{StaticResource EgSearchTextBoxStyle}", (string?)search.Attribute("TextBoxStyle"), identity);
            Assert.Equal("Find", (string?)search.Attribute("QueryIcon"), identity);
            // 整理清单与下方批量工具栏维持同高。其余原生提交框使用共享最小高度。
            if ((string?)search.Attribute(X + "Name") == "ResourceSearch")
                Assert.Equal("{StaticResource EgPickerRowHeight}", (string?)search.Attribute("MinHeight"), identity);
            else Assert.Null(search.Attribute("MinHeight"), identity);
            Assert.Null(search.Element(Xaml + "AutoSuggestBox.MinHeight"), identity);
            foreach (var property in new[] { "Background", "BorderBrush", "BorderThickness", "Height", "MinWidth", "CornerRadius", "Padding" })
            {
                Assert.Null(search.Attribute(property), identity + "/" + property);
                Assert.Null(search.Element(Xaml + "AutoSuggestBox." + property), identity + "/" + property);
            }
        }
        else if ((string?)search.Attribute(X + "Name") is "AnimeSearchInput" or "HistoryQuery" or "MediaIdBox")
        {
            if ((string?)search.Attribute(X + "Name") == "MediaIdBox") Assert.Null(search.Attribute("Style"), identity);
            else Assert.Equal("{StaticResource EgSearchBoxStyle}", (string?)search.Attribute("Style"), identity);
            Assert.Equal("{StaticResource EgPanelSuggestTextBoxStyle}", (string?)search.Attribute("TextBoxStyle"), identity);
            Assert.False(string.IsNullOrWhiteSpace((string?)search.Attribute("Header")), identity);
            Assert.Equal("Find", (string?)search.Attribute("QueryIcon"), identity);
            foreach (var property in new[] { "Background", "BorderBrush", "BorderThickness", "Height", "MinHeight", "MinWidth", "CornerRadius", "Padding", "Resources" })
            {
                Assert.Null(search.Attribute(property), identity + "/" + property);
                Assert.Null(search.Element(Xaml + "AutoSuggestBox." + property), identity + "/" + property);
            }
        }
        else Assert.Null(search.Attribute("Style"), identity);
        var radius = (string?)search.Attribute("CornerRadius");
        Assert.True(radius is null || radius == SearchRadius,
            identity + " 必须继承或显式引用全站统一输入圆角");
    }

    private static void AssertRadiusStyle(XElement style, string type, string basedOn, string radius = SearchRadius,
        bool matchPopup = false)
    {
        Assert.Equal(Xaml + "Style", style.Name);
        Assert.Equal(type, (string?)style.Attribute("TargetType"));
        Assert.Equal(basedOn, (string?)style.Attribute("BasedOn"));
        Assert.Equal(matchPopup ? 2 : 1, style.Elements().Count(), type + " 只处理圆角");
        var setter = style.Elements().Single(element => (string?)element.Attribute("Property") == "CornerRadius");
        Assert.Equal(Xaml + "Setter", setter.Name);
        Assert.Equal(radius, (string?)setter.Attribute("Value"));
        Assert.Equal(0, setter.Elements().Count());
        if (matchPopup)
        {
            var popup = style.Elements().Single(element => (string?)element.Attribute("Property") ==
                "local:ComboBoxPopupChrome.MatchControlCornerRadius");
            Assert.Equal(Xaml + "Setter", popup.Name);
            Assert.Equal("True", (string?)popup.Attribute("Value"));
            Assert.Equal(0, popup.Elements().Count());
        }
    }

    private static void AssertSettingsInputControls(string name, XDocument page)
    {
        Assert.False(page.Descendants().Any(element =>
            (string?)element.Attribute(X + "Key") is "EgSettingsInputCornerRadius" or "EgSettingsComboBoxStyle"),
            name + " 不保留已退役设置输入键");
        foreach (var control in page.Descendants().Where(element => element.Name.Namespace == Xaml &&
            SettingsInputTypes.Contains(element.Name.LocalName, StringComparer.Ordinal)))
        {
            var identity = name + "/" + ((string?)control.Attribute(X + "Name") ?? control.Name.LocalName);
            if (control.Name.LocalName == "AutoSuggestBox")
                AssertSearchSuggestBox(name, control);
            else Assert.Null(control.Attribute("Style"), identity + " 不绕过页面输入样式");
            var radius = (string?)control.Attribute("CornerRadius");
            Assert.True(radius is null || radius == SearchRadius, identity + " 自设旧圆角");
            // NumberBox 模板内 InputBox 显式使用 NumberBoxTextBoxStyle，并把自身圆角传给它。
            // 因而不能只靠局部 TextBox 隐式样式；数字框本身必须直接接入同一键。
            if (control.Name.LocalName == "NumberBox")
                Assert.Equal(SearchRadius, radius, identity);
        }
        var localInputStyles = page.Descendants(Xaml + "Style").Where(element =>
            SettingsInputTypes.Contains((string?)element.Attribute("TargetType") ?? "", StringComparer.Ordinal)).ToArray();
        Assert.Equal(name == "SettingsPage.xaml" ? 1 : 0, localInputStyles.Length,
            name + " 不能用页面内新输入样式盖掉全局字典");
    }

    private static XElement ImplicitStyle(XDocument document, string type)
    {
        var styles = document.Descendants(Xaml + "Style").Where(element =>
            (string?)element.Attribute("TargetType") == type && element.Attribute(X + "Key") is null).ToArray();
        Assert.Equal(1, styles.Length, type + " 隐式样式缺失或重复");
        return styles.Single();
    }

    private static XElement Named(XDocument document, string name) =>
        document.Descendants().Single(element => (string?)element.Attribute(X + "Name") == name);

    private static string InitialBrushColor(XElement dictionary, string key)
    {
        var value = (string)Resource(dictionary, key).Attribute("Color")!;
        return value.StartsWith("{StaticResource ", StringComparison.Ordinal)
            ? Resource(dictionary, value["{StaticResource ".Length..^1]).Value : value;
    }

    private static ThemeColor Pick(string key, UiTheme theme) =>
        InputControlTheme.Brushes.Single(entry => entry.Key == key).Pick(theme);

    private static void AssertBrush(XElement dictionary, string key, string color) =>
        Assert.Equal($"{{StaticResource {color}}}", (string?)Resource(dictionary, key).Attribute("Color"),
            $"{dictionary.Attribute(X + "Key")?.Value}/{key}");

    private static void AssertAlias(XElement dictionary, string key, string resource) =>
        Assert.Equal(resource, (string?)Resource(dictionary, key).Attribute("ResourceKey"),
            $"{dictionary.Attribute(X + "Key")?.Value}/{key}");

    private static XElement Resource(XElement dictionary, string key) =>
        dictionary.Elements().Single(element => (string?)element.Attribute(X + "Key") == key);

    private static IEnumerable<XElement> Dictionaries() => Palette().Descendants(Xaml + "ResourceDictionary")
        .Where(dictionary => (string?)dictionary.Attribute(X + "Key") is "Dark" or "Light");

    private static XDocument Palette() => Read("src/Momoka.Shell/Theme/Palette.xaml");

    private static XDocument Read(string relativePath) =>
        XDocument.Load(Path.Combine(Root(), relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private static IEnumerable<string> FindLocalCornerRadii(string path, XDocument document, HashSet<string>? protectedKeys = null)
    {
        foreach (var element in document.Descendants().Where(element => element.Name.Namespace == Xaml))
        {
            var key = (string?)element.Attribute(X + "Key");
            if (path == StylesFile && element.Parent == document.Root && element.Name == Xaml + "CornerRadius" && key is not null)
                continue;

            var line = ((System.Xml.IXmlLineInfo)element).LineNumber;
            if (key is not null && protectedKeys?.Contains(key) == true)
                yield return $"{path}:{line} 局部覆盖了共享圆角 {key}";

            var value = element.Attributes().FirstOrDefault(attribute => IsCornerRadius(attribute.Name.LocalName))?.Value;
            if (element.Name == Xaml + "Setter" &&
                (IsCornerRadius((string?)element.Attribute("Property")) || IsCornerRadius((string?)element.Attribute("Target"))))
                value = (string?)element.Attribute("Value");
            if (!element.HasElements && IsCornerRadius(element.Name.LocalName)) value = element.Value;

            var radius = value?.Trim();
            if (string.IsNullOrEmpty(radius) || radius == "0") continue;

            const string staticResource = "{StaticResource ";
            const string themeResource = "{ThemeResource ";
            var prefix = radius.StartsWith(staticResource, StringComparison.Ordinal) ? staticResource : themeResource;
            if (protectedKeys is not null && radius.StartsWith(prefix, StringComparison.Ordinal) && radius.EndsWith('}'))
            {
                var resource = radius[prefix.Length..^1];
                if (!protectedKeys.Contains(resource)) yield return $"{path}:{line} 引用了未集中声明的圆角 {resource}";
            }
            if (radius[0] == '{') continue;

            var owner = element.AncestorsAndSelf().Select(node => (string?)node.Attribute(X + "Name") ??
                (string?)node.Attribute(X + "Key")).FirstOrDefault(name => name is not null);
            yield return $"{path}:{line} {owner ?? element.Name.LocalName} 使用局部圆角 {radius}";
        }
    }

    private static bool IsCornerRadius(string? name) =>
        name == "CornerRadius" || name?.EndsWith(".CornerRadius", StringComparison.Ordinal) == true;

    private static IEnumerable<(string Path, XDocument Document)> ProductXaml()
    {
        foreach (var path in Directory.EnumerateFiles(Path.Combine(Root(), "src", "Momoka.Shell"),
            "*.xaml", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(Root(), path).Replace('\\', '/');
            if (relative.StartsWith("src/Momoka.Shell/bin/", StringComparison.Ordinal) ||
                relative.StartsWith("src/Momoka.Shell/obj/", StringComparison.Ordinal)) continue;
            yield return (relative, XDocument.Load(path, LoadOptions.SetLineInfo));
        }
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return directory!.FullName;
    }
}
