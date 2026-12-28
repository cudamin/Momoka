using System.Xml.Linq;
using Momoka.Shell.Views;

namespace Momoka.Tests;

/// <summary>设置页的可见结构契约；行为与实际几何另由离线 Shell 探针验证。</summary>
internal static class SettingsLayoutTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static void Register()
    {
        TestHarness.Test("设置布局：导航与托管页把剩余高度留给分类、日志、账号和内容", () =>
        {
            var settings = Page("SettingsPage.xaml");
            Assert.Equal("Auto,*", Rows(Named(settings, "SettingsLayout")));
            Assert.Equal("Auto,*", Rows(Named(settings, "SettingsBody")));
            Assert.Equal("Auto,Auto,Auto,*", Rows(Named(settings, "SettingsNavigation")));
            Assert.Equal("200", Named(settings, "SettingsNavColumn").Attribute("Width")?.Value);
            Assert.Equal("Auto,Auto,Auto,Auto,*", Rows(Named(Page("ServersPage.xaml"), "PageLayout")));
            Assert.Equal("Auto,Auto,*", Rows(Named(Page("DiagnosticsPage.xaml"), "PageLayout")));
            Assert.Equal("Auto,Auto,*", Rows(Named(Page("NotificationsPage.xaml"), "PageLayout")));
            Assert.Equal("Auto,*", Rows(Named(Page("DashboardPage.xaml"), "PageLayout")));

            static string Rows(XElement grid) => grid.Attribute("RowDefinitions")?.Value
                ?? string.Join(",", grid.Element(grid.Name.Namespace + "Grid.RowDefinitions")!.Elements()
                    .Select(row => row.Attribute("Height")!.Value));
        });
        TestHarness.Test("详情卡片排序表：弹簧拖拽有完整开始结束与卸载处理", () =>
        {
            var document = Page("SettingsPage.xaml");
            var list = Named(document, "CardOrderList");
            Assert.Equal("True", list.Attribute("CanReorderItems")?.Value);
            Assert.Equal("OnHomeRowDragStarting", list.Attribute("DragItemsStarting")?.Value);
            Assert.Equal("OnPriorityDragCompleted", list.Attribute("DragItemsCompleted")?.Value);
            Assert.Equal("OnHomeLayoutListLoaded", list.Attribute("Loaded")?.Value);
            Assert.Equal("OnPriorityListUnloaded", list.Attribute("Unloaded")?.Value);
            Assert.Equal("{x:Bind}", list.Attribute("Tag")?.Value);
            Assert.True(Named(document, "CardOrderRoot").Ancestors().Contains(list));
            Assert.True(Named(document, "CardOrderRoot").Elements().Any(element =>
                element.Name.LocalName == "Grid.RenderTransform" && element.Elements().Any(transform =>
                    transform.Name.LocalName == "TranslateTransform")), "弹簧需要模板根自身的位移变换");
        });
        TestHarness.Test("设置布局：左上搜索与原分类共用无卡片侧栏", () =>
        {
            var document = Page("SettingsPage.xaml");
            var navigation = Named(document, "SettingsNavigation");
            var search = Named(document, "SettingsSearchBox");
            var list = Named(document, "CategoryNavigation");
            Assert.True(search.Ancestors().Contains(navigation) && list.Ancestors().Contains(navigation));
            Assert.Equal("Transparent", list.Attribute("Background")?.Value);
            Assert.True(list.Attribute("CornerRadius") is null);
            var header = document.Descendants().Single(element => element.Attribute(Xaml + "Key")?.Value == "SettingsGroupHeader");
            Assert.False(header.Descendants().Any(element => element.Name.LocalName == "Rectangle"));
            Assert.True(header.Descendants().Any(element => element.Name.LocalName == "ControlTemplate"), "框架默认分组头仍会画一条细线");
            Assert.Equal("{x:Bind CategoryGroupsSource.View, Mode=OneWay}", list.Attribute("ItemsSource")?.Value);
            Assert.Equal("{x:Bind ViewModel.SettingsSearchResults, Mode=OneWay}", search.Attribute("ItemsSource")?.Value);
            Assert.Equal("{x:Bind ViewModel.SettingsSearchQuery, Mode=TwoWay}", search.Attribute("Text")?.Value);
            Assert.Equal("False", search.Attribute("UpdateTextOnSelect")?.Value);
            Assert.Equal("OnSettingsSearchSubmitted", search.Attribute("QuerySubmitted")?.Value);
            Assert.True(search.Attribute("QueryIcon") is null, "搜索图标已移到左侧，右侧不再重复显示");
            Assert.Equal("{StaticResource EgSearchBoxStyle}", search.Attribute("Style")?.Value);
            Assert.Equal("OnShortcutSearchLoaded", Named(document, "ShortcutSearchBox").Attribute("Loaded")?.Value);
            Assert.Equal("OnShortcutSearchUnloaded", Named(document, "ShortcutSearchBox").Attribute("Unloaded")?.Value);
            Assert.True(search.Parent?.Attribute("CornerRadius") is null, "搜索框圆角只绘制一层，不叠加外层裁剪");
            var searchButton = Named(document, "SettingsSearchButton");
            Assert.Equal("OnSettingsSearchClick", searchButton.Attribute("Click")?.Value);
            Assert.Equal("False", searchButton.Attribute("IsTabStop")?.Value);
            Assert.Equal("Center", searchButton.Attribute("VerticalAlignment")?.Value);
            Assert.Equal("32", searchButton.Attribute("Width")?.Value);
            Assert.Equal("32", searchButton.Attribute("Height")?.Value);
            Assert.Equal("Left", searchButton.Attribute("HorizontalAlignment")?.Value);
            Assert.Equal(search.Parent, searchButton.Parent);
            Assert.True(Named(document, "CompactCategoryNavigation").Ancestors().Contains(navigation));
        });
        TestHarness.Test("设置布局：大字号的分类名称和服务器分组在图标旁换行", () =>
        {
            var page = Page("SettingsPage.xaml");
            var navigation = Named(page, "CategoryNavigation");
            var entry = navigation.Descendants().Single(element => element.Attribute("Visibility")?.Value == "{x:Bind EntryVisibility}");
            Assert.Equal("Auto,*", entry.Attribute("ColumnDefinitions")?.Value);
            var label = entry.Elements().Single(e => e.Name.LocalName == "TextBlock");
            Assert.Equal("1", label.Attribute("Grid.Column")?.Value);
            Assert.Equal("Wrap", label.Attribute("TextWrapping")?.Value);
            var group = Named(page, "SettingsServerGroupToggle").Elements().Single();
            Assert.Equal("*,Auto", group.Attribute("ColumnDefinitions")?.Value);
            Assert.Equal("Wrap", group.Elements().First().Attribute("TextWrapping")?.Value);
            Assert.Equal("1", group.Elements().Last().Attribute("Grid.Column")?.Value);
        });
        TestHarness.Test("外观和快捷键：长标题与分类换行，字号和恢复按钮按可用宽度排列", () =>
        {
            var page = Page("SettingsPage.xaml");
            foreach (var uid in new[] { "SettingsPage_AppearanceTitle", "SettingsPage_ShortcutTitle" })
                Assert.Equal("Wrap", page.Descendants().Single(e => e.Attribute(Xaml + "Uid")?.Value == uid).Attribute("TextWrapping")?.Value, uid);
            Assert.Equal("Wrap", Named(page, "SettingsSectionTitle").Attribute("TextWrapping")?.Value);
            var search = Named(page, "ShortcutSearchBox");
            Assert.Equal("搜索快捷键", search.Attribute("AutomationProperties.Name")?.Value);
            Assert.True(search.Attribute("AutomationProperties.AutomationId") is null, "快捷键搜索使用 x:Name 作为唯一定位标识");
            var filter = Named(page, "ShortcutFilters").Descendants().Single(e => e.Name.LocalName == "RadioButton");
            Assert.Equal("{x:Bind Label}", filter.Attribute("Content")?.Value);
            Assert.Equal("Wrap", filter.Descendants().Single(e => e.Name.LocalName == "TextBlock").Attribute("TextWrapping")?.Value);
            var reset = page.Descendants().Single(e => e.Attribute(Xaml + "Uid")?.Value == "SettingsPage_ResetSize");
            Assert.Equal("WrapRow", reset.Parent?.Name.LocalName);
            Assert.True(reset.ElementsBeforeSelf().Any(e => e.Name.LocalName == "NumberBox"));
        });
        TestHarness.Test("快捷键：Tab 跳过纯布局容器，分类作为一组接收键盘焦点", () =>
        {
            var page = Page("SettingsPage.xaml");
            foreach (var name in new[] { "ShortcutFilters", "SettingsSections", "SettingsRowsList" })
                Assert.Equal("False", Named(page, name).Attribute("IsTabStop")?.Value, name);
            var filters = Named(page, "ShortcutFilters");
            Assert.Equal("Once", filters.Attribute("TabFocusNavigation")?.Value);
            Assert.Equal("OnShortcutFilterKeyDown", filters.Attribute("PreviewKeyDown")?.Value);
        });
        TestHarness.Test("界面字体：输入框和候选项共同处理焦点，跨列表失焦收起", () =>
        {
            var template = Page("SettingsPage.xaml").Descendants().Single(element =>
                element.Attribute(Xaml + "DataType")?.Value == "vm:SettingFontRow");
            var input = template.Descendants().Single(e => e.Name.LocalName == "TextBox");
            var list = template.Descendants().Single(e => e.Name.LocalName == "ListView");
            Assert.Equal(input.Parent, list.Parent);
            Assert.Equal("OnFontPickerLostFocus", input.Parent?.Attribute("LostFocus")?.Value);
            Assert.True(list.Attribute("Height") is null, "短名单随内容收缩，不能为两条结果保留整屏名单的空白");
            Assert.Equal("252", list.Attribute("MaxHeight")?.Value, "长名单仍在原高度内滚动");
            Assert.True(input.Attribute("LostFocus") is null);
            Assert.Equal("{x:Bind OpenList}", input.Attribute("GotFocus")?.Value);
        });
        TestHarness.Test("界面外观：原生单选预览有真实画刷和选中角标，高级沿用常驻分组及标准间距", () =>
        {
            var page = Page("SettingsPage.xaml");
            Assert.Equal("OnAppearanceThemeChanged", page.Root!.Attribute("ActualThemeChanged")?.Value);
            Assert.Equal("Level1", Named(page, "AppearanceTitle").Attribute("AutomationProperties.HeadingLevel")?.Value);
            var option = Template(page, "EgThemeTile").Elements().Single();
            Assert.Equal("RadioButton", option.Name.LocalName);
            Assert.Equal("AppearanceMode", option.Attribute("GroupName")?.Value);
            Assert.Equal("{x:Bind Checked, Mode=TwoWay}", option.Attribute("IsChecked")?.Value);
            Assert.Equal("{x:Bind DisplayName}", option.Attribute("AutomationProperties.Name")?.Value);
            Assert.True(option.Descendants().Any(e => e.Attribute("Visibility")?.Value == "{x:Bind CheckVisibility, Mode=OneWay}"));
            foreach (var half in new[] { "Left", "Right" })
                foreach (var role in new[] { "Window", "Surface", "Ink", "Accent" })
                    Assert.True(option.Descendants().Any(e => e.Attribute("Background")?.Value == $"{{x:Bind {half}.{role}, Mode=OneWay}}"));
            var card = Named(page, "SettingsSectionCard");
            Assert.True(card.Attribute(Xaml + "Load") is null, "分组统一使用常驻卡片");
            Assert.False(Named(page, "SettingsSection").Descendants().Any(e => e.Name.LocalName == "Expander"));
            Assert.Equal(card, Named(page, "SettingsRowsList").Parent);
            Assert.Equal("{StaticResource EgSettingRows}", Named(page, "SettingsRowsList").Attribute("ItemTemplateSelector")?.Value);
            Assert.False(page.Descendants().Any(e => e.Attribute("Padding")?.Value == "{x:Bind RowPadding}"));
            Assert.True(page.Descendants().Any(e => e.Attribute(Xaml + "Uid")?.Value == "SettingsPage_ResetSize"));
            var picker = Page("HtmlColorPicker.xaml");
            Assert.Equal("{Binding EffectiveLabel}", Named(picker, "AppearanceEffective").Attribute("Text")?.Value);
            var hex = Named(picker, "HexBox");
            Assert.True(hex.Attribute("Width") is null, "HEX 输入应使用预览条全宽");
            Assert.Equal(Named(picker, "PreviewBlock"), hex.ElementsBeforeSelf().Last());
            Assert.False(picker.Descendants().Any(e => e.Attribute(Xaml + "Uid")?.Value == "HtmlColorPicker_HashLabel"));
            foreach (var name in new[] { "Default", "Cancel", "Complete" })
                Assert.Equal("Button", Named(picker, "AppearanceColor" + name).Name.LocalName);
        });
        TestHarness.Test("设置布局：正文卡片标题、数量与分隔线规则", () =>
        {
            var document = Page("SettingsPage.xaml");
            var content = Named(document, "SettingsContent");
            Assert.False(content.Elements().Any(element => element.Name.LocalName == "TextBlock"), "正文顶部不再显示设置标题");
            Assert.False(content.Elements().Any(element => element.Name.LocalName == "Grid.RowDefinitions"), "标题移除后不保留空白行");
            foreach (var name in new[] { "SettingsScroll", "HostedFrame" })
            {
                var body = Named(document, name);
                Assert.True(body.Parent == content && body.Attribute("Grid.Row") is null, "卡片与内嵌页面均占满正文区域");
            }
            var section = Named(document, "SettingsSection");
            Assert.False(section.Descendants().Any(element => element.Name.LocalName == "ShelfHead"));
            Assert.False(section.Descendants().Any(element => element.Attribute("Text")?.Value == "{x:Bind Count, Mode=OneWay}"));
            var heading = Named(Page("SettingsPage.xaml"), "SettingsSectionTitle");
            Assert.True(heading.Attribute("Visibility") is null, "每张卡片都显示自己的标题，不再按分类名折叠");
            Assert.Equal("{x:Bind DisplayTitle, Mode=OneWay}", heading.Attribute("Text")?.Value);
            Assert.Equal("{StaticResource EgSettingsSectionTitle}", heading.Attribute("Style")?.Value);
            var list = section.Descendants().Single(element => element.Attribute(Xaml + "Name")?.Value == "SettingsRowsList");
            var panel = list.Descendants().Single(element => element.Name.LocalName == "StackPanel");
            Assert.Equal("0", panel.Attribute("Spacing")?.Value);
            Assert.True(panel.Attribute("Background") is null, "不得用底色和 1px 缝重新制造选项分隔线");
            Assert.Equal("{StaticResource EgCardBorderThickness}", list.Parent?.Attribute("BorderThickness")?.Value);
        });
        TestHarness.Test("设置布局：分区标题下不再显示说明，卡片只剩标题一行", () =>
        {
            var document = Page("SettingsPage.xaml");
            var section = Named(document, "SettingsSection");
            var header = section.Elements()
                .Single(element => element.Name.LocalName == "StackPanel"
                    && element.Elements().Any(child => child.Attribute(Xaml + "Name")?.Value == "SettingsSectionTitle"));
            Assert.Equal(1, header.Elements().Count(), "分区抬头只留标题一行");
            Assert.False(document.Descendants().Any(element => element.Attribute(Xaml + "Name")?.Value == "SettingsSectionDescription"),
                "2026-11-28 用户令：设置页面分区下面的说明不再上屏");
        });
        TestHarness.Test("设置材质：窗口不铺共用底，每张设置卡只用一层 Fluent 填充", () =>
        {
            var document = Page("SettingsPage.xaml");
            var section = Named(document, "SettingsSection");
            var cardSurfaces = section.Elements()
                .Where(element => element.Name.LocalName == "Border" && element.Attribute("Background") is not null)
                .ToArray();

            Assert.Equal(1, cardSurfaces.Length, "设置卡不能再叠加页面级或分组级背景");
            Assert.Equal("{ThemeResource EgSettingsCardBrush}",
                cardSurfaces[0].Attribute("Background")?.Value,
                "2026-11-28 用户令「修复卡片一点都不透」：设置卡改用白纱玻璃，不再用 65% 深面染色的卡片亚克力");
            Assert.True(section.Attribute("Background") is null, "设置分组根不应再铺共用背景");
            Assert.True(cardSurfaces[0].Elements().Any(element => element.Name.LocalName == "ItemsControl"),
                "设置卡的唯一表面应承载设置行列表");
        });
        TestHarness.Test("设置布局：说明收起时行顶画细线，首行不画", () =>
        {
            var document = Page("SettingsPage.xaml");

            // 线色由行样式一处给出，模板只管画不画；写进模板就会漂成十几种灰。
            foreach (var key in new[] { "EgSettingRowStyle", "EgSettingBlockStyle" })
            {
                var style = document.Descendants().Single(element => element.Attribute(Xaml + "Key")?.Value == key);
                Assert.True(style.Elements().Any(setter => setter.Attribute("Property")?.Value == "BorderBrush"
                        && setter.Attribute("Value")?.Value == "{ThemeResource EgBorderBrush}"),
                    $"{key} 没给出分隔线颜色");
            }

            var roots = document.Descendants()
                .Where(element => element.Attribute("Style")?.Value
                    is "{StaticResource EgSettingRowStyle}" or "{StaticResource EgSettingBlockStyle}")
                .ToArray();
            // 模板增减时同步这个数：这里是复核提醒，不是禁止重构 —— 少一条就是某一种行在精简模式下没有分隔线。
            Assert.Equal(18, roots.Length);
            Assert.True(roots.All(element => element.Attribute("BorderThickness")?.Value == "{x:Bind DividerThickness, Mode=OneWay}"),
                "行模板根要 OneWay 绑 DividerThickness：行会在原地增删，首行身份跟着换人");
        });
        TestHarness.Test("设置布局：卡片右侧保留独立滚动条槽位", () =>
        {
            var document = Page("SettingsPage.xaml");
            var scroll = Named(document, "SettingsScroll");
            Assert.Equal("16,8,0,16", Named(document, "SettingsLayout").Attribute("Margin")?.Value,
                "滚动器所在正文应贴右边，卡片自身留内侧间距");
            Assert.False(scroll.Descendants().Any(element => element.Attribute(Xaml + "Key")?.Value == "ScrollViewerScrollBarMargin"),
                "设置滚动条与媒体详情共用原生模板边距");
            Assert.Equal("ScrollViewer", scroll.Name.LocalName, "设置页不使用发布版位置钳制异常的合成滚动器");
            var cards = Named(document, "SettingsCardsContent");
            Assert.Equal("0,12,20,12", cards.Attribute("Margin")?.Value);
            Assert.True(cards.Ancestors().Contains(scroll));
            Assert.Equal("Auto", scroll.Attribute("VerticalScrollBarVisibility")?.Value);
            Assert.Equal("Disabled", scroll.Attribute("HorizontalScrollBarVisibility")?.Value,
                "横向滚动必须禁用并按视口约束内容宽度，Hidden仍会无限测量");
            Assert.Equal("Stretch", scroll.Attribute("HorizontalContentAlignment")?.Value);
            var sections = Named(document, "SettingsSections");
            Assert.Equal("Stretch", sections.Attribute("HorizontalAlignment")?.Value);
            Assert.Equal("Stretch", sections.Attribute("HorizontalContentAlignment")?.Value);
            Assert.True(sections.Attribute("MaxWidth") is null, "放大窗口时卡片应跟随可用宽度展开");
        });
        TestHarness.Test("服务器账号：每个账号是独立表面，服务器只负责分组", () =>
        {
            var document = Page("ServersPage.xaml");
            var account = Template(document, "AccountTemplate");
            var card = account.Elements().Single();
            Assert.Equal("Border", card.Name.LocalName);
            Assert.Equal("{x:Bind}", card.Attribute("Tag")?.Value);
            Assert.Equal("{StaticResource EgSettingsSubpageCardStyle}", card.Attribute("Style")?.Value);
            Assert.True(card.Descendants().Any(element => element.Attribute("Text")?.Value == "{x:Bind ServerName}"));
            Assert.True(card.Descendants().Any(element => element.Attribute("Text")?.Value == "{x:Bind Username}"));
            var group = Template(document, "ServerTemplate").Elements().Single();
            Assert.Equal("Grid", group.Name.LocalName);
            Assert.True(group.Attribute("Background") is null, "服务器分组不再画外层卡片");
            var accounts = group.Elements().Single(element => element.Name.LocalName == "ListView");
            Assert.Equal("{x:Bind Accounts}", accounts.Attribute("ItemsSource")?.Value);
            Assert.Equal("{StaticResource AccountTemplate}", accounts.Attribute("ItemTemplate")?.Value);
            Assert.Equal("True", accounts.Attribute("CanReorderItems")?.Value, "组内账号要能拖拽换位");
            Assert.Equal("OnAccountDragStarting", accounts.Attribute("DragItemsStarting")?.Value);
            Assert.Equal("OnAccountDragCompleted", accounts.Attribute("DragItemsCompleted")?.Value);
            Assert.False(document.Descendants().Any(element => element.Attribute("ItemsSource")?.Value == "{x:Bind Others}"));
        });
        TestHarness.Test("服务器账号：主操作明确绑定账号，整服删除只能通过右键菜单", () =>
        {
            var card = Template(Page("ServersPage.xaml"), "AccountTemplate").Elements().Single();
            foreach (var command in new[] { "LoginAccount", "TakeOffline", "DeleteAccount" })
            {
                var button = card.Descendants().Single(element => element.Name.LocalName == "Button"
                    && element.Attribute("Command")?.Value == $"{{x:Bind Owner.{command}Command}}");
                Assert.Equal("{x:Bind}", button.Attribute("CommandParameter")?.Value, "每个动作认卡片自己的账号");
            }
            Assert.False(card.Descendants().Any(element => element.Name.LocalName == "Button"
                && element.Attribute("Command")?.Value == "{x:Bind Owner.DeleteServerCommand}"));
            var deleteServer = card.Descendants().Single(element => element.Name.LocalName == "MenuFlyoutItem"
                && element.Attribute("Command")?.Value == "{x:Bind Owner.DeleteServerCommand}");
            Assert.Equal("{x:Bind ServerGroup}", deleteServer.Attribute("CommandParameter")?.Value);
            Assert.Equal("删除此服务器及全部账号", deleteServer.Attribute("Text")?.Value);
        });
        TestHarness.Test("服务器账号：没有保存账号时保留登录和删除服务器的入口", () =>
        {
            var group = Template(Page("ServersPage.xaml"), "ServerTemplate").Elements().Single();
            var empty = group.Elements().Single(element => element.Name.LocalName == "Border");
            Assert.Equal("{x:Bind EmptyVisibility}", empty.Attribute("Visibility")?.Value);
            Assert.True(empty.Descendants().Any(element => element.Attribute("Command")?.Value == "{x:Bind Owner.LoginServerCommand}"));
            Assert.True(empty.Descendants().Any(element => element.Attribute("Command")?.Value == "{x:Bind Owner.DeleteServerCommand}"));
        });
        TestHarness.Test("运行状态：标题与操作共行，状态摘要不再独立滚动", () =>
        {
            var document = Page("DiagnosticsPage.xaml");
            var toolbar = Named(document, "DiagnosticsToolbar");
            Assert.Equal("CommandBar", toolbar.Name.LocalName);
            Assert.True(toolbar.Elements().Any(element => element.Name.LocalName == "CommandBar.Content"));
            Assert.Equal(3, toolbar.Elements().Count(element => element.Name.LocalName == "AppBarButton"));
            var summaries = Named(document, "StatusCards");
            Assert.Equal("Grid", summaries.Name.LocalName);
            Assert.Equal(3, summaries.Elements().Count(element => element.Name.LocalName == "StackPanel"));
            Assert.False(summaries.Ancestors().Any(element => element.Name.LocalName is "ScrollView" or "ScrollViewer"));
            Assert.True(Named(document, "LogPanel").Attribute("Grid.Column") is null, "日志占完整宽度，不再放在侧栏旁边");
        });
        TestHarness.Test("运行状态：路径及启动参数移入详情，但功能和自动化入口保留", () =>
        {
            var document = Page("DiagnosticsPage.xaml");
            var details = Named(document, "DiagnosticsDetailsButton");
            Assert.True(details.Elements().Any(element => element.Name.LocalName == "Button.Flyout"));
            var launch = document.Descendants().Single(element =>
                element.Attribute("AutomationProperties.AutomationId")?.Value == "DiagnosticsLaunchOptionsBox");
            Assert.True(launch.Ancestors().Any(element => element.Name.LocalName == "Flyout"));
            Assert.Equal("{x:Bind ViewModel.LaunchVisibility, Mode=OneWay}", launch.Parent?.Attribute("Visibility")?.Value);
            Assert.Equal("True", launch.Attribute("IsReadOnly")?.Value);
            Assert.True(launch.Ancestors().Any(element => element.Name.LocalName == "ScrollView"), "详情内容过长时仍能滚动查看");
            var filters = Named(document, "DiagnosticsFilterBar");
            var follow = Named(document, "DiagnosticsFollowSwitch");
            Assert.True(follow.Ancestors().Contains(filters));
            Assert.Equal("{x:Bind ViewModel.Following, Mode=TwoWay}", follow.Attribute("IsOn")?.Value);
            Assert.Equal(2, filters.Descendants().Count(element => element.Name.LocalName == "ComboBox"));
        });
        TestHarness.Test("运行详情：换行按显示内容比较，兼容 TextBox 的 CR 归一化", () =>
        {
            const string expected = "vo = gpu-next\nao = wasapi";
            foreach (var actual in new[] { expected, "vo = gpu-next\rao = wasapi", "vo = gpu-next\r\nao = wasapi" })
                Assert.Equal(expected, actual.ReplaceLineEndings("\n"));
            Assert.False("vo = gpu-next\rao = null".ReplaceLineEndings("\n") == expected,
                "换行兼容不能掩盖参数内容不同");
        });
        TestHarness.Test("设置图标：诊断通知与控制台可区分", () =>
        {
            var converter = new SettingsCategoryGlyphConverter();
            var fallback = converter.Convert("未知分类", typeof(string), null!, "zh-CN");
            var categories = new[] { "诊断", "通知", "控制台", "字幕", "快捷键" };
            var glyphs = categories.Select(category => (string)converter.Convert(category, typeof(string), null!, "zh-CN")).ToArray();
            Assert.Equal(glyphs.Length, glyphs.Distinct(StringComparer.Ordinal).Count());
            foreach (var glyph in glyphs)
            {
                Assert.False(Equals(fallback, glyph));
                Assert.Equal(1, glyph.Length);
            }
            Assert.Equal(fallback, converter.Convert(null!, typeof(string), null!, "zh-CN"));
            var navigation = Named(Page("SettingsPage.xaml"), "CategoryNavigation");
            var icon = navigation.Descendants().Single(element => element.Name.LocalName == "FontIcon"
                && element.Attribute("Glyph")?.Value == "{x:Bind Label, Converter={StaticResource CategoryGlyph}}");
            Assert.Equal("Raw", icon.Parent?.Attribute("AutomationProperties.AccessibilityView")?.Value);
            Assert.True(icon.Attribute("Foreground") is null, "导航图标应继承选择和高对比度颜色");
        });
        TestHarness.Test("拾色器：150% 文字缩放时两列紧凑步进框均留够三位数字且能放进窄窗", () =>
        {
            var picker = Page("HtmlColorPicker.xaml");
            var grid = Named(picker, "RedBox").Parent!;
            var columns = grid.Attribute("ColumnDefinitions")!.Value.Split(',');
            foreach (var name in new[] { "RedBox", "GreenBox", "BlueBox", "HueBox", "SaturationBox", "ValueBox" })
            {
                var box = Named(picker, name);
                Assert.Equal(grid, box.Parent);
                Assert.Equal("Compact", box.Attribute("SpinButtonPlacementMode")?.Value);
                var width = int.Parse(columns[(int)box.Attribute("Grid.Column")!]);
                Assert.True(width >= 84, $"{name} 列宽 {width} 容不下三位数和步进按钮");
            }
            // Windows App SDK 2.7 的 FlyoutThemeMaxWidth 是 456。为 150% 下的两列字母留 28，另计两侧各 16 的留白和高对比度边框。
            var square = Named(picker, "SatValSquare");
            var outer = square.Parent!.Parent!;
            var total = (int)square.Attribute("Width")! + (int)Named(picker, "HueBar").Attribute("Width")!
                + (int)outer.Attribute("ColumnSpacing")! * 2 + (int)grid.Attribute("ColumnSpacing")! * 3
                + int.Parse(columns[1]) + int.Parse(columns[3]) + 28 + 32 + 4;
            Assert.True(total <= 456, $"拾色器需要 {total}，超过弹层最大宽度");
        });
        TestHarness.Test("设置拾色器：整个弹层避开 32 高的标题栏，首排色块不再重复留白", () =>
        {
            var flyout = Page("SettingsPage.xaml").Descendants().Single(e => e.Name.LocalName == "HtmlColorPicker").Parent!;
            Assert.True(flyout.Descendants().Any(e => e.Attribute("Property")?.Value == "Margin"
                && e.Attribute("Value")?.Value == "0,32,0,0"));
            Assert.True(Named(Page("HtmlColorPicker.xaml"), "AppearancePresets").Attribute("Margin") is null);
        });
    }

    private static XDocument Page(string file)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
                return XDocument.Load(Path.Combine(directory.FullName, "src", "Momoka.Shell", "Views", file));
        throw new DirectoryNotFoundException("未找到当前 Momoka 工作树");
    }

    private static XElement Template(XDocument document, string key) => document.Descendants().Single(element =>
        element.Name.LocalName == "DataTemplate" && element.Attribute(Xaml + "Key")?.Value == key);

    private static XElement Named(XDocument document, string name) => document.Descendants().Single(element =>
        element.Attribute(Xaml + "Name")?.Value == name);
}
