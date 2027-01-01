using System.Xml.Linq;
using Momoka.Theming;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 媒体库详情页控件外观统一（2026-12-24）的源码契约：工具栏五个菜单浮层、四后端筛选界面与多选值浮层、视图设置面板。
/// 这里只钉「共享角色收在哪、页面接没接、旧的局部样式有没有留」；渲染结果由匿名实窗探针验
/// （ShellNavigationProbe 的 FnNasToolbar / JellyfinLibrary / JellyfinFilterPanel / FilterValues / LibraryDialogChrome / LibraryDiscoveryFilters）。
/// </summary>
internal static class LibraryControlsUnifyTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static void Register()
    {
        Test("搜索、日历与资源结果直接使用 Toolkit 分段栏，共用原生横排与单选", () =>
        {
            XNamespace toolkit = "using:CommunityToolkit.WinUI.Controls";
            var pages = new[] { "LibraryPage.xaml", "MoviePilotCalendarPage.xaml", "AniBtResourceBrowser.xaml" };
            var tabs = pages.SelectMany(name => XDocument.Load(Path.Combine(Root(), "src/Momoka.Shell/Views", name))
                .Descendants().Where(item => item.Attribute("Style")?.Value == "{StaticResource EgSegmentedTabsStyle}")).ToArray();
            Assert.Equal(4, tabs.Length);
            foreach (var tab in tabs)
            {
                Assert.Equal(toolkit + "Segmented", tab.Name);
                Assert.Null(tab.Attribute("ItemsPanel"));
                Assert.Null(tab.Attribute("Height"));
            }
            var guide = File.ReadAllText(Path.Combine(Root(), "docs/前端一致性.md"));
            Assert.Contains("搜索、日历和 AniBT 共用 Toolkit 的 `Segmented`", guide);
            Assert.DoesNotContain("SearchSourceTabs", guide);
        });

        Test("文字切页与搜索来源同款，所有页面共用轨道、选项尺寸和选中颜色", () =>
        {
            var styles = Theme("Styles");
            foreach (var (key, value) in new[] { ("EgPageTabTrackPadding", "4"), ("EgPageTabHeight", "24"),
                ("EgPageTabPadding", "8,2"), ("EgLibraryHeaderMargin", "20,32,20,0"), ("EgLibraryToolbarGap", "12") })
                Assert.Equal(value, styles.Root!.Elements().Single(item => item.Attribute(Xaml + "Key")?.Value == key).Value, key);

            foreach (var (file, key) in new[] { (styles, "EgPageTabTrackStyle"), (styles, "EgPageSelectorStyle"),
                (Theme("SegmentedTabs"), "EgSegmentedTabsStyle") })
            {
                var track = Setters(Style(file, key));
                Assert.Equal("{StaticResource EgPageTabTrackPadding}", track["Padding"], key);
                Assert.Equal("{StaticResource EgSegmentedTrackCornerRadius}", track["CornerRadius"], key);
                Assert.Equal("{ThemeResource CardBackgroundFillColorDefaultBrush}", track["Background"], key);
            }
            foreach (var (file, key) in new[] { (styles, "EgPageTabItemBaseStyle"), (Theme("SegmentedTabs"), "EgSegmentedTabItemStyle") })
            {
                var tab = Setters(Style(file, key));
                Assert.Equal("{StaticResource EgPageTabHeight}", tab["Height"], key);
                Assert.Equal("{StaticResource EgPageTabPadding}", tab["Padding"], key);
                Assert.Equal("{StaticResource EgSegmentedItemCornerRadius}", tab["CornerRadius"], key);
                Assert.Equal("{StaticResource EgCaptionFontSize}", tab["FontSize"], key);
                Assert.Equal("SemiBold", tab["FontWeight"], key);
            }
            foreach (var key in new[] { "EgPageTabStyle", "EgPageSelectorItemStyle" })
            {
                var style = Style(styles, key);
                Assert.Equal("{StaticResource EgPageTabItemBaseStyle}", style.Attribute("BasedOn")?.Value);
                Assert.Contains("{ThemeResource EgPageTabSelectedBackground}", style.ToString());
                Assert.Contains("{ThemeResource EgPageTabSelectedForeground}", style.ToString());
            }
            Assert.Null(Style(styles, "EgPageSelectorStyle").Attribute("BasedOn"), "默认 SelectorBar 模板由系统提供，不能从应用字典读取 SDK 私有键");
            foreach (var (control, key) in new[] { ("SelectorBar", "EgPageSelectorStyle"), ("SelectorBarItem", "EgPageSelectorItemStyle") })
            {
                var implicitStyle = styles.Root!.Elements().Single(item => item.Attribute("TargetType")?.Value == control
                    && item.Attribute(Xaml + "Key") is null);
                Assert.Equal("{StaticResource " + key + "}", implicitStyle.Attribute("BasedOn")?.Value, control);
            }
            foreach (var mode in new[] { "Dark", "Light", "HighContrast" })
            {
                var palette = Theme("Palette").Descendants().Single(element => element.Attribute(Xaml + "Key")?.Value == mode);
                string? Role(string key) => palette.Elements().Single(element => element.Attribute(Xaml + "Key")?.Value == key).Attribute("ResourceKey")?.Value;
                Assert.Equal(mode == "HighContrast" ? "EgAccentBrush" : "EgAccentSoftBrush", Role("EgPageTabSelectedBackground"));
                Assert.Equal(mode == "HighContrast" ? "EgTextOnAccentBrush" : "AccentTextFillColorPrimaryBrush", Role("EgPageTabSelectedForeground"));
            }
        });

        Test("页签接线覆盖媒体库、音乐、订阅、管理剧集及全部文字分段栏，禁止页面单独改样式", () =>
        {
            foreach (var (view, name, count) in new[] { ("LibraryPage", "LibrarySectionsSurface", 0),
                ("MusicLibraryPage", "SectionSurface", 5), ("MoviePilotSubscriptionsPage", "TabSurface", 4),
                ("FnNasManageEpisodesDialog", "EpisodeTabs", 4) })
            {
                var track = Named(View(view), name);
                Assert.Equal("{StaticResource EgPageTabTrackStyle}", track.Attribute("Style")?.Value, view);
                XNamespace views = "using:Momoka.Shell.Views";
                Assert.Equal(count == 0 ? null : "True", track.Attribute(views + "PageTabMotion.IsEnabled")?.Value, view);
                var grid = track.Elements().Single();
                Assert.Equal("Grid", grid.Name.LocalName, view);
                var layers = grid.Elements().ToArray();
                Assert.Equal(2, layers.Length, view);
                Assert.Equal("Canvas", layers[0].Name.LocalName, view);
                Assert.Equal("False", layers[0].Attribute("IsHitTestVisible")?.Value, view);
                var pill = layers[0].Elements().Single();
                Assert.Equal("Border", pill.Name.LocalName, view);
                Assert.Equal("SectionPill", pill.Attribute(Xaml + "Name")?.Value, view);
                Assert.Equal("False", pill.Attribute("IsHitTestVisible")?.Value, view);
                Assert.Equal("Collapsed", pill.Attribute("Visibility")?.Value, view);
                Assert.Equal("0.5,0.5", pill.Attribute("RenderTransformOrigin")?.Value, view);
                Assert.Equal("{ThemeResource EgPageTabSelectedBackground}", pill.Attribute("Background")?.Value, view);
                Assert.Equal("{StaticResource EgSegmentedItemCornerRadius}", pill.Attribute("CornerRadius")?.Value, view);
                Assert.Equal(views + "WrapRow", layers[1].Name, view);
                Assert.Equal(count, layers[1].Elements().Count(), view);
                var buttons = track.Descendants().Where(element => element.Name.LocalName == "ToggleButton").ToArray();
                Assert.Equal(count, buttons.Length, view);
                foreach (var button in buttons) Assert.Equal("{StaticResource EgPageTabStyle}", button.Attribute("Style")?.Value, view);
            }
            var library = File.ReadAllText(Path.Combine(Root(), "src/Momoka.Shell/Views/LibraryPage.xaml.cs"));
            Assert.Contains("Resources[\"EgPageTabStyle\"]", library);
            Assert.DoesNotContain("ToggleButtonBackgroundChecked", library);
            foreach (var path in SourceFiles("*.xaml").Where(path => Path.GetFileName(Path.GetDirectoryName(path)) == "Views"))
            {
                foreach (var element in XDocument.Load(path).Descendants())
                {
                    var name = element.Attribute(Xaml + "Name")?.Value;
                    if (element.Name.LocalName == "Segmented" && name != "SeasonModes")
                    {
                        Assert.Equal("{StaticResource EgSegmentedTabsStyle}", element.Attribute("Style")?.Value, path);
                        Assert.Equal("{StaticResource EgSegmentedTabItemStyle}", element.Attribute("ItemContainerStyle")?.Value, path);
                        Assert.True(element.Descendants().Any(item => item.Attribute("Source")?.Value == "ms-appx:///Theme/SegmentedTabColors.xaml"), path);
                    }
                    if (element.Name.LocalName is "SelectorBar" or "SelectorBarItem")
                        Assert.Null(element.Attribute("Style"), path + " 应使用共享的隐式样式");
                }
            }
            var guide = File.ReadAllText(Path.Combine(Root(), "docs/前端一致性.md"));
            foreach (var key in new[] { "EgPageTabStyle", "EgPageSelectorStyle", "EgSegmentedTabsStyle", "EgLibraryHeaderMargin" })
                Assert.Contains(key, guide);
        });

        Test("媒体库共享角色：菜单外壳、筛选胶囊、面板正文节奏都收在 Styles.xaml", () =>
        {
            var styles = Theme("Styles");

            Assert.Equal("6", styles.Descendants().Single(e => (string?)e.Attribute(Xaml + "Key") == "EgMenuPadding").Value);
            var presenter = Style(styles, "EgMenuFlyoutPresenterStyle");
            Assert.Equal("{StaticResource DefaultFlyoutPresenterStyle}", presenter.Attribute("BasedOn")?.Value);
            foreach (var (property, expected) in new[]
            {
                ("Padding", "{StaticResource EgMenuPadding}"), ("MinWidth", "0"), ("MaxWidth", "280"),
                ("ScrollViewer.HorizontalScrollMode", "Disabled"), ("ScrollViewer.HorizontalScrollBarVisibility", "Disabled")
            })
                Assert.Equal(expected, Setters(presenter).GetValueOrDefault(property), "EgMenuFlyoutPresenterStyle." + property);

            var row = Setters(Style(styles, "EgMenuRowStyle"));
            foreach (var (property, expected) in new[]
            {
                ("MinHeight", "36"), ("Padding", "10,0"), ("CornerRadius", "{StaticResource EgSmallSurfaceCornerRadius}"),
                ("HorizontalContentAlignment", "Stretch"), ("UseSystemFocusVisuals", "True")
            })
                Assert.Equal(expected, row.GetValueOrDefault(property), "EgMenuRowStyle." + property);

            var check = Setters(Style(styles, "EgMenuCheckIconStyle"));
            Assert.Equal("{ThemeResource EgAccentBrush}", check.GetValueOrDefault("Foreground"), "菜单勾一律强调色");
            Assert.Equal("{StaticResource EgCaptionFontSize}", check.GetValueOrDefault("FontSize"), "EgMenuCheckIconStyle.FontSize");

            var header = Style(styles, "EgMenuSectionHeaderStyle");
            Assert.Equal("{StaticResource EgCaptionStyle}", header.Attribute("BasedOn")?.Value);
            Assert.Equal("10,6,10,2", Setters(header).GetValueOrDefault("Margin"), "EgMenuSectionHeaderStyle.Margin");

            var divider = Setters(Style(styles, "EgMenuDividerStyle"));
            foreach (var (property, expected) in new[]
            {
                ("Height", "1"), ("Margin", "4,3,4,4"), ("Background", "{ThemeResource EgBorderBrush}")
            })
                Assert.Equal(expected, divider.GetValueOrDefault(property), "EgMenuDividerStyle." + property);

            var choice = Setters(Style(styles, "EgFilterChoiceStyle"));
            foreach (var (property, expected) in new[]
            {
                ("Height", "36"), ("MinHeight", "36"), ("MinWidth", "0"), ("Padding", "14,0"),
                ("CornerRadius", "{StaticResource EgPill36CornerRadius}"), ("BorderThickness", "1"),
                ("Background", "Transparent"), ("BorderBrush", "{ThemeResource EgBorderBrush}"),
                ("Foreground", "{ThemeResource EgTextBrush}"), ("FontSize", "{StaticResource EgBodyFontSize}"),
                ("UseSystemFocusVisuals", "True")
            })
                Assert.Equal(expected, choice.GetValueOrDefault(property), "EgFilterChoiceStyle." + property);
            Assert.False(choice.Keys.Any(key => key.StartsWith("ToggleButton", StringComparison.Ordinal)),
                "选中态不在样式里：它按主题给，见 Theme/OptionSelection.xaml");

            var padding = styles.Descendants().Single(element => element.Name.LocalName == "Thickness"
                && element.Attribute(Xaml + "Key")?.Value == "EgPanelBodyPadding");
            Assert.Equal("24,20,24,20", padding.Value, "EgPanelBodyPadding");

            var close = Setters(Style(styles, "EgPanelCloseButtonStyle"));
            foreach (var (property, expected) in new[]
            {
                ("Width", "{StaticResource EgSpace2XL}"), ("Height", "{StaticResource EgSpace2XL}"),
                ("MinWidth", "0"), ("Padding", "0"),
                ("Background", "Transparent"), ("BorderThickness", "0"),
                ("HorizontalContentAlignment", "Center"), ("VerticalContentAlignment", "Center")
            })
                Assert.Equal(expected, close.GetValueOrDefault(property), "EgPanelCloseButtonStyle." + property);

            var label = Style(styles, "EgPanelFieldLabelStyle");
            Assert.Equal("{StaticResource EgCaptionStyle}", label.Attribute("BasedOn")?.Value);
            Assert.Equal("2,0,0,6", Setters(label).Single().Value);
            Assert.Equal("Margin", Setters(label).Single().Key);
            var caption = Style(styles, "EgCaptionStyle");
            Assert.Equal("{StaticResource EgBodyStyle}", caption.Attribute("BasedOn")?.Value);
            Assert.Equal("{StaticResource EgCaptionFontSize}", Setters(caption)["FontSize"]);
            Assert.Equal("{ThemeResource EgTextDimBrush}", Setters(caption)["Foreground"]);
            Assert.Equal("True", Setters(Style(styles, "EgBodyStyle"))["theme:InterfaceTypography.Enabled"]);

            var heading = Style(styles, "EgPanelGroupHeadingStyle");
            Assert.Equal("{StaticResource EgSubheadStyle}", heading.Attribute("BasedOn")?.Value);
            Assert.Equal("2,16,0,2", Setters(heading).GetValueOrDefault("Margin"), "EgPanelGroupHeadingStyle.Margin");
        });

        Test("工具栏五个菜单浮层：全接同一套外壳，勾一律强调色，旧局部样式不再存在", () =>
        {
            var page = View("LibraryPage");
            foreach (var name in new[] { "SortMenu", "FnNasLayoutMenu", "JellyfinLayoutMenu", "JellyfinMoreMenu", "FavoriteAccountMenu" })
                Assert.Equal("{StaticResource EgMenuFlyoutPresenterStyle}", Named(page, name).Attribute("FlyoutPresenterStyle")?.Value, name);
            foreach (var name in new[] { "SortList", "FnNasLayoutList", "JellyfinLayoutList", "JellyfinImageTypeList", "FavoriteAccountList" })
                Assert.Equal("{StaticResource EgMenuRowStyle}", Named(page, name).Attribute("ItemContainerStyle")?.Value, name);

            // 勾图标只走共享样式：模板里不再各自写 Glyph / 前景色（排序、飞牛布局、收藏账号三处）。
            var glyph = ((char)0xE73E).ToString();
            Assert.Equal(0, page.Descendants().Count(element => element.Name.LocalName == "FontIcon"
                && element.Attribute("Glyph")?.Value == glyph), "勾图标应改接 EgMenuCheckIconStyle");
            Assert.Equal(3, page.Descendants().Count(element => element.Name.LocalName == "FontIcon"
                && element.Attribute("Style")?.Value == "{StaticResource EgMenuCheckIconStyle}"), "三处模板的勾图标");

            // Jellyfin 更多：分组标题 → 弱化小字角色，图片类型与显示标题之间一根发丝线。
            var children = Named(page, "JellyfinMoreMenu").Elements().Single(element => element.Name.LocalName == "StackPanel").Elements().ToArray();
            Assert.Equal(4, children.Length, "Jellyfin 更多菜单的构成");
            Assert.Equal("{StaticResource EgMenuSectionHeaderStyle}", children[0].Attribute("Style")?.Value);
            Assert.Equal("ListView", children[1].Name.LocalName);
            Assert.Equal("{StaticResource EgMenuDividerStyle}", children[2].Attribute("Style")?.Value);
            Assert.Equal("CheckBox", children[3].Name.LocalName);

            foreach (var file in SourceFiles("*.xaml"))
            {
                var text = File.ReadAllText(file);
                foreach (var removed in new[] { "FnNasMenuFlyoutPresenterStyle", "FnNasMenuRowStyle", "FnNasFilterChoiceStyle" })
                    Assert.DoesNotContain(removed, text, Path.GetFileName(file) + " 还留着旧的局部样式 " + removed);
            }
        });

        Test("筛选选中态：三处面板合入同一份 OptionSelection 字典，页面里不再各写一份", () =>
        {
            var dictionary = Theme("OptionSelection");
            var themes = dictionary.Descendants().Where(element => element.Name.LocalName == "ResourceDictionary"
                && element.Attribute(Xaml + "Key") is not null)
                .ToDictionary(element => element.Attribute(Xaml + "Key")!.Value, element => element);
            Assert.Equal(3, themes.Count, "Dark / Light / HighContrast 三套");

            var expected = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ToggleButtonBackgroundChecked"] = "EgAccentSoftBrush",
                ["ToggleButtonBackgroundCheckedPointerOver"] = "EgAccentSoftBrush",
                ["ToggleButtonBackgroundCheckedPressed"] = "EgAccentMutedBrush",
                ["ToggleButtonBorderBrushChecked"] = "EgAccentMutedBrush",
                ["ToggleButtonBorderBrushCheckedPointerOver"] = "EgAccentBrush",
                ["ToggleButtonBorderBrushCheckedPressed"] = "EgAccentBrush",
                ["ToggleButtonForegroundChecked"] = "EgPanelAccentTextBrush",
                ["ToggleButtonForegroundCheckedPointerOver"] = "EgPanelAccentTextBrush",
                ["ToggleButtonForegroundCheckedPressed"] = "EgTextBrush",
                ["CheckBoxCheckBackgroundFillChecked"] = "EgAccentSoftBrush",
                ["CheckBoxCheckBackgroundFillCheckedPointerOver"] = "EgAccentSoftBrush",
                ["CheckBoxCheckBackgroundFillCheckedPressed"] = "EgAccentMutedBrush",
                ["CheckBoxCheckBackgroundStrokeChecked"] = "EgAccentMutedBrush",
                ["CheckBoxCheckBackgroundStrokeCheckedPointerOver"] = "EgAccentBrush",
                ["CheckBoxCheckBackgroundStrokeCheckedPressed"] = "EgAccentBrush",
                ["CheckBoxCheckGlyphForegroundChecked"] = "EgAccentBrush",
                ["CheckBoxCheckGlyphForegroundCheckedPointerOver"] = "EgAccentBrush",
                ["CheckBoxCheckGlyphForegroundCheckedPressed"] = "EgAccentBrush"
            };
            foreach (var theme in new[] { "Dark", "Light" })
            {
                var entries = themes[theme].Elements().ToDictionary(element => element.Attribute(Xaml + "Key")!.Value,
                    element => element.Attribute("ResourceKey")?.Value);
                foreach (var (key, target) in expected)
                    Assert.Equal(target, entries.GetValueOrDefault(key), theme + "/" + key);
                Assert.Equal(theme == "Dark" ? "EgAccentBrush" : "EgAccentHoverBrush", entries["EgPanelAccentTextBrush"]);
                Assert.False(entries.ContainsKey("ToggleButtonBackground"), theme + "：静止态由 EgFilterChoiceStyle 自己给");
            }
            var contrast = themes["HighContrast"].Elements().ToDictionary(element => element.Attribute(Xaml + "Key")!.Value, element => element);
            Assert.Equal("EgTextBrush", (string?)contrast["EgPanelAccentTextBrush"].Attribute("ResourceKey"));
            Assert.Equal("{ThemeResource SystemColorHighlightColor}", contrast["ToggleButtonBackgroundChecked"].Attribute("Color")?.Value);
            foreach (var state in new[] { "", "PointerOver", "Pressed" })
                Assert.Equal("{ThemeResource SystemColorHighlightTextColor}", contrast["ToggleButtonForegroundChecked" + state].Attribute("Color")?.Value);
            Assert.False(contrast.Keys.Any(key => key.StartsWith("CheckBox", StringComparison.Ordinal)), "复选框在高对比度下沿用平台默认");

            var filter = View("FilterPanel");
            var page = View("LibraryPage");
            foreach (var scope in new[] { filter.Root!, Named(filter, "FilterValuesSurface"), Named(page, "FnNasFilterPanel") })
                Assert.Equal(1, MergedSelectionDictionaries(scope), scope.Name.LocalName + " 必须合入 OptionSelection.xaml");

            foreach (var document in new[] { filter, page })
                Assert.Equal(0, document.Descendants().Count(element => element.Attribute(Xaml + "Key")?.Value is { } key
                    && (key.StartsWith("ToggleButton", StringComparison.Ordinal) || key.StartsWith("CheckBoxCheck", StringComparison.Ordinal))),
                    "页面里不再各自写一份选中态主题键");
        });

        Test("七套有效配色中的选项小字在柔光底、标签底和按下底均达到 4.5 比 1", () =>
        {
            var light = UiThemes.System(false).Colors;
            Assert.True(ThemeColor.Contrast(light.Accent, light.AccentSoft) < 4.5, "浅色旧选中字色应能复现对比度不足");
            var options = Theme("OptionSelection");
            var themes = UiThemes.All.Append(UiThemes.System(false)).ToArray();
            Assert.Equal(7, themes.Length);
            foreach (var theme in themes)
            {
                var mode = theme.IsDark ? "Dark" : "Light";
                var colors = theme.Colors;
                var roles = options.Descendants().Single(e => (string?)e.Attribute(Xaml + "Key") == mode).Elements()
                    .ToDictionary(e => (string)e.Attribute(Xaml + "Key")!, e => (string)e.Attribute("ResourceKey")!);
                var ink = roles["EgPanelAccentTextBrush"] switch
                {
                    "EgAccentBrush" => colors.Accent,
                    "EgAccentHoverBrush" => colors.AccentHover,
                    _ => throw new InvalidOperationException("未知选项文字角色")
                };
                foreach (var state in new[] { "Checked", "CheckedPointerOver" })
                {
                    Assert.Equal("EgPanelAccentTextBrush", roles["ToggleButtonForeground" + state]);
                    Assert.Equal("EgAccentSoftBrush", roles["ToggleButtonBackground" + state]);
                    Check(ink, colors.AccentSoft, state);
                }
                Check(ink, colors.SurfaceAlt, "资源标签");
                Check(colors.Text, colors.SurfaceHover, "未选悬停");
                Assert.Equal("EgTextBrush", roles["ToggleButtonForegroundCheckedPressed"]);
                Assert.Equal("EgAccentMutedBrush", roles["ToggleButtonBackgroundCheckedPressed"]);
                foreach (var background in new[] { colors.Window, colors.Surface, colors.SurfaceAlt })
                {
                    var pressed = background.Mix(colors.AccentMuted, colors.AccentMuted.A / 255d);
                    Check(colors.Text, pressed, "选中按下");
                }

                void Check(ThemeColor foreground, ThemeColor background, string state)
                {
                    var contrast = ThemeColor.Contrast(foreground, background);
                    Assert.True(contrast >= 4.5, $"{theme.Id}/{mode}/{state} {foreground} 叠在 {background} 上仅 {contrast:F3} 比 1");
                }
            }
        });

        Test("多选值浮层与可勾选下拉：接 ComboBox 的展开面与圆角，全选上方有发丝线", () =>
        {
            var filter = View("FilterPanel");
            var flyout = Setters(Style(filter, "EgFilterFlyoutStyle"));
            Assert.Equal("{ThemeResource ComboBoxDropDownBackground}", flyout.GetValueOrDefault("Background"), "浮层不再接 LayerFill");
            Assert.Equal("{ThemeResource ComboBoxDropDownBorderBrush}", flyout.GetValueOrDefault("BorderBrush"));
            Assert.Equal("{StaticResource EgSearchCornerRadius}", flyout.GetValueOrDefault("CornerRadius"));

            var local = Style(filter, "EgFilterPickerStyle");
            Assert.Equal("{StaticResource EgPanelPickerButtonStyle}", (string?)local.Attribute("BasedOn"));
            var picker = Setters(local);
            var styles = Theme("Styles");
            var shared = Style(styles, "EgPanelPickerButtonStyle");
            var comboSetters = Setters(Style(styles, "EgPanelComboBoxStyle"));
            Assert.Equal("{StaticResource EgPanelToolbarButtonStyle}", (string?)shared.Attribute("BasedOn"));
            Assert.Equal("{StaticResource EgSearchCornerRadius}", Setters(Style(styles, "EgPanelToolbarButtonStyle"))["CornerRadius"]);
            foreach (var key in new[] { "Background", "BorderBrush", "BorderThickness" })
            {
                Assert.False(picker.ContainsKey(key), "可勾选下拉局部覆盖 " + key);
                Assert.Equal(comboSetters[key], Setters(shared)[key], "可勾选下拉与 ComboBox 的 " + key);
            }
            Assert.False(picker.ContainsKey("CornerRadius"));
            foreach (var key in new[] { "HorizontalAlignment", "HorizontalContentAlignment" })
                Assert.Equal("Stretch", picker[key]);
            Assert.False(picker.ContainsKey("FontSize"), "字号跟 ComboBox 同档，不另设");
            Assert.False(picker.ContainsKey("Height"), "高度由行给（PickerHeight / ControlHeight）");

            // 入口键的悬停与按下指到 ComboBox 的同几个键，只接在这颗键上。
            var button = filter.Descendants().Single(element => element.Name.LocalName == "Button"
                && element.Attribute("Height")?.Value == "{x:Bind PickerHeight}");
            var aliases = button.Descendants().Where(element => element.Name.LocalName == "ResourceDictionary"
                && element.Attribute(Xaml + "Key") is not null).ToArray();
            Assert.Equal(3, aliases.Length, "Dark / Light / HighContrast（后者留空）");
            foreach (var theme in aliases.Where(alias => alias.Attribute(Xaml + "Key")?.Value != "HighContrast"))
            {
                var entries = theme.Elements().ToDictionary(element => element.Attribute(Xaml + "Key")!.Value,
                    element => element.Attribute("ResourceKey")?.Value);
                foreach (var (key, target) in new[]
                {
                    ("ButtonBackgroundPointerOver", "ComboBoxBackgroundPointerOver"), ("ButtonBackgroundPressed", "ComboBoxBackgroundPressed"),
                    ("ButtonBorderBrushPointerOver", "ComboBoxBorderBrushPointerOver"), ("ButtonBorderBrushPressed", "ComboBoxBorderBrushPressed")
                })
                    Assert.Equal(target, entries.GetValueOrDefault(key), theme.Attribute(Xaml + "Key")?.Value + "/" + key);
            }

            var rule = Named(filter, "FilterValuesSelectAll").Parent!;
            Assert.Equal("Border", rule.Name.LocalName, "「全选」外面应有一层 Border 画发丝线");
            Assert.Equal("0,1,0,0", rule.Attribute("BorderThickness")?.Value);
            Assert.Equal("{ThemeResource EgBorderBrush}", rule.Attribute("BorderBrush")?.Value);

            Assert.Equal("{StaticResource EgScrollBarLane}", Named(filter, "FilterValuesScroll").Attribute("Padding")?.Value);
            Assert.Equal("{StaticResource EgPanelBodyPadding}", Named(filter, "FilterScroll").Attribute("Padding")?.Value);
            Assert.Equal("{StaticResource EgPanelCloseButtonStyle}", Named(filter, "FilterCloseButton").Attribute("Style")?.Value);

            var combo = filter.Descendants().Single(element => element.Name.LocalName == "ComboBox"
                && element.Attribute("ItemsSource")?.Value == "{x:Bind Choices}");
            Assert.Equal("{x:Bind ControlHeight}", combo.Attribute("Height")?.Value, "下拉与可勾选下拉同高");
            Assert.Equal("{StaticResource EgPanelComboBoxStyle}", combo.Attribute("Style")?.Value);
            Assert.True(combo.Attribute("ItemContainerStyle") is null, "继承共享下拉项");

            var text = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "FilterPanel.xaml"));
            foreach (var removed in new[] { "EgFilterLabelStyle", "EgFilterHeadingStyle", "EgFilterPillStyle", "EgFilterValueTextStyle" })
                Assert.DoesNotContain(removed, text, "FilterPanel.xaml 还留着 " + removed);
            Assert.False(filter.Descendants().SelectMany(element => element.Attributes())
                .Any(attribute => attribute.Value.Contains("LayerFillColorDefaultBrush", StringComparison.Ordinal)),
                "多选值浮层又接回 LayerFillColorDefaultBrush");
        });

        Test("视图设置面板与筛选面板：同一套正文内边距、关闭键热区与标签角色", () =>
        {
            var settings = View("LibrarySettingsPanel");
            Assert.Equal("{StaticResource EgPanelSwitchStyle}", Named(settings, "GroupSwitch").Attribute("Style")?.Value);
            var fields = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "LibrarySettingsPanel.xaml.cs"));
            Assert.Contains("""Style = (Style)Application.Current.Resources["EgPanelSwitchStyle"]""", fields);
            Assert.Equal("{StaticResource EgPanelBodyPadding}", Named(settings, "SettingsScroll").Attribute("Padding")?.Value);
            Assert.Equal("{StaticResource EgPanelCloseButtonStyle}", Named(settings, "SettingsCloseButton").Attribute("Style")?.Value);
            Assert.Equal(2, settings.Descendants().Count(element => element.Name.LocalName == "TextBlock"
                && element.Attribute("Style")?.Value == "{StaticResource EgPanelFieldLabelStyle}"), "视图、图像大小两个字段标签");
            var heading = settings.Descendants().Single(element => element.Name.LocalName == "TextBlock"
                && element.Attribute("Style")?.Value == "{StaticResource EgPanelGroupHeadingStyle}");
            Assert.Equal("显示字段", heading.Attribute("Text")?.Value);
            foreach (var name in new[] { "ViewCombo", "SizeCombo" })
            {
                var combo = Named(settings, name);
                Assert.Equal("{StaticResource EgPanelComboBoxStyle}", combo.Attribute("Style")?.Value, name);
                Assert.True(combo.Attribute("ItemContainerStyle") is null, name + " 继承共享下拉项");
                Assert.True(combo.Attribute("CornerRadius") is null, name + " 不写圆角");
            }
        });

        Test("行内筛选面板：飞牛与 Plex 同一套外框，控件接同一套样式", () =>
        {
            var page = View("LibraryPage");
            foreach (var name in new[] { "FnNasFilterPanel", "PlexFilterPanel" })
            {
                var panel = Named(page, name);
                foreach (var (property, expected) in new[]
                {
                    ("Padding", "20,16"), ("CornerRadius", "{StaticResource EgPickerCornerRadius}"),
                    ("Background", "{ThemeResource CardBackgroundFillColorDefaultBrush}"),
                    ("BorderBrush", "{ThemeResource EgBorderBrush}"), ("BorderThickness", "1"), ("HorizontalAlignment", "Center")
                })
                    Assert.Equal(expected, panel.Attribute(property)?.Value, name + "." + property);
            }
            Assert.Equal(1, page.Descendants().Count(element => element.Name.LocalName == "ToggleButton"
                && element.Attribute("Style")?.Value == "{StaticResource EgFilterChoiceStyle}"), "飞牛行内选项接共享胶囊");
            foreach (var name in new[] { "PlexTypePicker", "PlexFilterPicker" })
                Assert.Equal("{StaticResource EgSelectionItemStyle}", Named(page, name).Attribute("ItemContainerStyle")?.Value, name);

            var header = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "LibraryPage.Header.cs"));
            Assert.Contains("FnNasFilterPanel.Width = PlexFilterPanel.Width = Math.Min(InlineFilterPanelMaxWidth, width);", header);
            Assert.Contains("FnNasFilterPanel.Margin = PlexFilterPanel.Margin = headerByMargin ? new Thickness(0, 16, 0, 4) : new Thickness(0, 0, 0, 4);", header);
            Assert.DoesNotContain("FnNasFilterPanelMaxWidth", header);

            // 飞牛排序键右边的方向键：圆角收进共享键，不再在页面上写局部值。
            Assert.Equal("{StaticResource EgSegmentedTailCornerRadius}", Named(page, "FnNasSortDirectionButton").Attribute("CornerRadius")?.Value);
            var tail = Theme("Styles").Descendants().Single(element => element.Name.LocalName == "CornerRadius"
                && element.Attribute(Xaml + "Key")?.Value == "EgSegmentedTailCornerRadius");
            Assert.Equal("0,16,16,0", tail.Value);
        });

        Test("热门订阅筛选：排序和风格菜单与媒体库排序使用相同的按钮、浮层、菜单行和对勾", () =>
        {
            var view = View("MoviePilotSubscriptionPopularView");
            var library = View("LibraryPage");
            var toolbar = Named(view, "PopularFilters");
            var sort = Named(library, "SortButton");
            Assert.Equal(3, toolbar.Elements().Count());
            foreach (var key in new[] { "Sort", "Genre" })
            {
                var button = Named(view, key + "Button");
                Assert.True(button.Parent == toolbar);
                Assert.Equal(sort.Attribute("Style")?.Value, button.Attribute("Style")?.Value);
                Assert.Equal("MoviePilotSubscriptionPopularView_" + key + "Button", button.Attribute(Xaml + "Uid")?.Value);
                Assert.True(Named(view, key + "ButtonText").Ancestors().Contains(button));
                Assert.True(Named(view, key + "Chevron").Ancestors().Contains(button));
                var menu = Named(view, key + "Menu");
                Assert.True(menu.Ancestors().Contains(button));
                Assert.Equal("Bottom", menu.Attribute("Placement")?.Value);
                Assert.Equal(Named(library, "SortMenu").Attribute("FlyoutPresenterStyle")?.Value, menu.Attribute("FlyoutPresenterStyle")?.Value);
                var list = Named(view, key + "List");
                Assert.Equal(menu, list.Parent);
                foreach (var attribute in new[] { "ItemContainerStyle", "Width", "IsItemClickEnabled", "SelectionMode" })
                    Assert.Equal(Named(library, "SortList").Attribute(attribute)?.Value, list.Attribute(attribute)?.Value, key + attribute);
                Assert.Equal("{StaticResource PopularChoiceTemplate}", list.Attribute("ItemTemplate")?.Value);
            }
            var template = view.Descendants().Single(element => element.Attribute(Xaml + "Key")?.Value == "PopularChoiceTemplate");
            var check = template.Descendants().Single(element => element.Name.LocalName == "FontIcon");
            Assert.Equal("{StaticResource EgMenuCheckIconStyle}", check.Attribute("Style")?.Value);
            Assert.Equal("{x:Bind CheckVisibility}", check.Attribute("Visibility")?.Value);
        });

        Test("热门订阅筛选：评分常驻圆角条，保留星标、实时读数和可操作的原生滑块", () =>
        {
            var view = View("MoviePilotSubscriptionPopularView");
            var pill = Named(view, "RatingPill");
            Assert.Equal("32", Named(view, "RatingFilter").Attribute("Height")?.Value);
            Assert.Equal("{StaticResource EgSegmentedTrackCornerRadius}", pill.Attribute("CornerRadius")?.Value);
            var styles = XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "Styles.xaml"));
            var pillStyle = styles.Descendants().Single(element => element.Attribute(Xaml + "Key")?.Value == "EgLibraryPillStyle");
            Assert.Equal(pillStyle.Elements().Single(node => node.Attribute("Property")?.Value == "Background").Attribute("Value")?.Value,
                pill.Attribute("Background")?.Value);
            var star = pill.Descendants().Single(node => node.Name.LocalName == "FontIcon");
            Assert.Equal("{ThemeResource EgAccentBrush}", star.Attribute("Foreground")?.Value);
            Assert.True(Named(view, "RatingReadout").Ancestors().Contains(pill));
            var rating = Named(view, "RatingSlider");
            Assert.True(rating.Ancestors().Contains(pill));
            Assert.Equal("Slider", rating.Name.LocalName);
            Assert.Equal("{ThemeResource EgAccentBrush}", rating.Attribute("Foreground")?.Value);
            Assert.Equal("{ThemeResource EgAccentMutedBrush}", rating.Attribute("Background")?.Value);
            foreach (var key in new[] { "SliderThumbBackground", "SliderTrackValueFill" })
                Assert.Equal("EgAccentBrush", rating.Descendants().Single(node => node.Attribute(Xaml + "Key")?.Value == key).Attribute("ResourceKey")?.Value);
            Assert.Equal("PopularRating", rating.Attribute("AutomationProperties.AutomationId")?.Value);
            Assert.Equal("0", rating.Attribute("Minimum")?.Value);
            Assert.Equal("10", rating.Attribute("Maximum")?.Value);
            Assert.Equal("1", rating.Attribute("StepFrequency")?.Value);
            Assert.Equal("OnRatingChanged", rating.Attribute("ValueChanged")?.Value);
        });
    }

    private static XDocument View(string name) => XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Views", name + ".xaml"));

    private static XDocument Theme(string name) => XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", name + ".xaml"));

    private static XElement Style(XDocument document, string key) => document.Descendants().Single(element => element.Name.LocalName == "Style"
        && element.Attribute(Xaml + "Key")?.Value == key);

    private static XElement Named(XDocument document, string name) => document.Descendants().Single(element => element.Attribute(Xaml + "Name")?.Value == name);

    /// <summary>只数这一层自己的 <c>&lt;X.Resources&gt; → ResourceDictionary → MergedDictionaries</c> 里合入的那份选中态字典。</summary>
    private static int MergedSelectionDictionaries(XElement scope)
    {
        var resources = scope.Elements().SingleOrDefault(element => element.Name.LocalName == scope.Name.LocalName + ".Resources");
        var dictionary = resources?.Elements().SingleOrDefault(element => element.Name.LocalName == "ResourceDictionary");
        var merged = dictionary?.Elements().SingleOrDefault(element => element.Name.LocalName == "ResourceDictionary.MergedDictionaries");
        return merged?.Elements().Count(element => element.Name.LocalName == "ResourceDictionary"
            && element.Attribute("Source")?.Value == "ms-appx:///Theme/OptionSelection.xaml") ?? 0;
    }

    private static Dictionary<string, string?> Setters(XElement style) => style.Elements().Where(element => element.Name.LocalName == "Setter")
        .ToDictionary(element => element.Attribute("Property")!.Value, element => element.Attribute("Value")?.Value, StringComparer.Ordinal);

    private static IEnumerable<string> SourceFiles(string pattern) => Directory.GetFiles(Path.Combine(Root(), "src", "Momoka.Shell"), pattern, SearchOption.AllDirectories)
        .Where(file => !Path.GetRelativePath(Root(), file).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"));

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("本树源码缺失");
    }
}
