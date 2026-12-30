using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>Template/resource contracts only; the Shell probe checks actual binding and UIA output.</summary>
internal static class SettingsControlNameTests
{
    internal static void Register()
    {
        foreach (var editor in new[] { ("FnNasLibrariesPage.xaml", "FnNasLibraryEditorScroll"),
            ("FnNasUsersPage.xaml", "FnNasUserEditorScroll"), ("FnNasSettingsPage.xaml", "FnNasSettingsScroll") })
            Test("R15-002：原生管理保存期间正文不可编辑 " + editor.Item1, () =>
            {
                var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", editor.Item1));
                var body = page.Descendants().Single(element => (string?)element.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == editor.Item2);
                Assert.Equal("{x:Bind ViewModel.CanUse, Mode=OneWay}", (string?)body.Attribute("IsEnabled"));
            });
        Test("R15-006：四处功能说明消费统一NotesVisibility", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "SettingsPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var notes = page.Descendants().Where(element => element.Name.LocalName == "TextBlock"
                && ((string?)element.Attribute("Text") is { } text && ((string?)element.Attribute(x + "Uid") == "SettingsPage_Localization3"
                    || text.StartsWith("搜索时默认使用的站点", StringComparison.Ordinal) || text == "{x:Bind PriorityHint}"
                    || element.Ancestors().Any(parent => parent.Name.LocalName == "DataTemplate" && ((string?)parent.Attribute(XName.Get("DataType", "http://schemas.microsoft.com/winfx/2006/xaml"))) == "vm:SettingSubtitlePreviewRow") && text == "{x:Bind DisplayNote}"))).ToList();
            Assert.Equal(4, notes.Count);
            foreach (var note in notes) Assert.Equal("{x:Bind SupportingNotesVisibility, Mode=OneWay}", (string?)note.Attribute("Visibility"));
        });
        Test("R15-007：自动数值隐藏手动框并保留恢复开关", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "SettingsPage.xaml"));
            var manual = page.Descendants().Single(element => element.Name.LocalName == "NumberBox" &&
                (string?)element.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == "ManualValue");
            Assert.Equal("{x:Bind InputVisibility, Mode=OneWay}", (string?)manual.Attribute("Visibility"));
        });
        foreach (var shape in new[] { "Slider", "Color" })
            Test("设置具体名称：" + shape + " 模板与资源不丢失当前行标签", () =>
            {
                var root = FindRoot();
                var page = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Views", "SettingsPage.xaml"));
                var resources = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Strings", "zh-Hans", "Resources.resw"));
                var template = page.Descendants().Single(element => element.Name.LocalName == "SettingRowTemplates." + shape);
                var control = template.Descendants().Single(element => shape == "Slider"
                    ? element.Name.LocalName == "Slider"
                    : element.Name.LocalName == "Button" && element.Elements().Any(child => child.Name.LocalName == "Button.Flyout"));
                Assert.True(BindsRowName(control, resources), "控件必须绑定当前行 DisplayLabel，且不能被通用 x:Uid 名称盖回去");
                var oldName = new XElement(control);
                oldName.SetAttributeValue("AutomationProperties.Name", "通用控件");
                Assert.False(BindsRowName(oldName, resources), "负向：统一名称必须被拒绝");
                var resourceOverride = new XDocument(resources);
                var withUid = new XElement(control);
                XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
                withUid.SetAttributeValue(xaml + "Uid", "InjectedName");
                resourceOverride.Root!.Add(new XElement("data",
                    new XAttribute("name", "InjectedName.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name"),
                    new XElement("value", "通用控件")));
                Assert.False(BindsRowName(withUid, resourceOverride), "负向：资源覆盖具体名称必须被拒绝");
            });
        Test("主题预设色样：原生下拉保留选择与名称绑定，圆形 Aa 和四段配色条仅装饰主题选项", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "SettingsPage.xaml"));
            var choice = page.Descendants().Single(element => element.Name.LocalName == "SettingRowTemplates.Choice");
            Assert.True(PresetSwatchContract(choice), "下拉保持原生选择、行名称与可选的非交互 Aa 色样");
            var swatch = Named(choice, "PresetSwatch");
            var styles = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Theme", "Styles.xaml"));
            XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
            var radius = styles.Descendants().Single(element => element.Attribute(xaml + "Key")?.Value == "EgPickerCornerRadius");
            Assert.Equal(swatch.Attribute("Width")?.Value, swatch.Attribute("Height")?.Value, "色样宽高一致");
            Assert.Equal("{StaticResource EgPickerCornerRadius}", swatch.Attribute("CornerRadius")?.Value);
            Assert.Equal(double.Parse(swatch.Attribute("Width")!.Value, System.Globalization.CultureInfo.InvariantCulture),
                double.Parse(radius.Value, System.Globalization.CultureInfo.InvariantCulture) * 2, "色样圆角为直径的一半");
            var nameLost = new XElement(choice);
            nameLost.Descendants().Single(element => element.Name.LocalName == "ComboBox")
                .SetAttributeValue("AutomationProperties.Name", "主题");
            Assert.False(PresetSwatchContract(nameLost), "负向：通用名称不能覆盖当前设置行");
            var alwaysVisible = new XElement(choice);
            Named(alwaysVisible, "PresetSwatch").SetAttributeValue("Visibility", "Visible");
            Assert.False(PresetSwatchContract(alwaysVisible), "负向：普通下拉选项不能强制显示色样");
            var interactive = new XElement(choice);
            Named(interactive, "PresetSwatch").SetAttributeValue("IsHitTestVisible", "True");
            Assert.False(PresetSwatchContract(interactive), "负向：装饰不能截获原生下拉的点击");
            var readableDecoration = new XElement(choice);
            Named(readableDecoration, "PresetSwatch").SetAttributeValue("AutomationProperties.AccessibilityView", "Content");
            Assert.False(PresetSwatchContract(readableDecoration), "负向：Aa 装饰不能成为独立读屏内容");
            var alwaysVisiblePalette = new XElement(choice);
            Named(alwaysVisiblePalette, "PresetPalette").SetAttributeValue("Visibility", "Visible");
            Assert.False(PresetSwatchContract(alwaysVisiblePalette), "负向：普通下拉选项不能出现配色条");
            var wrongRole = new XElement(choice);
            Named(wrongRole, "PresetPalette").Elements().Single(element => element.Name.LocalName == "Border"
                && element.Attribute("Grid.Column")?.Value == "2").SetAttributeValue("Background", "{x:Bind SwatchForeground}");
            Assert.False(PresetSwatchContract(wrongRole), "负向：正文色不能错误重复强调色");
            var overlaidColors = new XElement(choice);
            Named(overlaidColors, "PresetPalette").Elements().Single(element => element.Name.LocalName == "Border"
                && element.Attribute("Grid.Column")?.Value == "3").SetAttributeValue("Grid.Column", "0");
            Assert.False(PresetSwatchContract(overlaidColors), "负向：配色段不能叠在同一列");
        });

        Test("设置 AniBT 开关：留在 MoviePilot 卡且可独立控制番剧日历", () =>
        {
            var root = FindRoot();
            var page = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Views", "SettingsPage.xaml"));
            var toggle = page.Descendants().Single(element => element.Name.LocalName == "ToggleSwitch"
                && element.Attribute("AutomationProperties.Name")?.Value == "显示 AniBT 入口");
            Assert.Equal("{x:Bind AniBtEnabled, Mode=TwoWay}", toggle.Attribute("IsOn")?.Value);
            Assert.Equal("MoviePilotAniBtToggle", toggle.Attribute("AutomationProperties.AutomationId")?.Value);
            Assert.True(toggle.Ancestors().TakeWhile(element => element.Name.LocalName != "DataTemplate")
                .All(element => element.Attribute("Visibility") is null));
            var row = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "ViewModels", "SettingMoviePilotRow.cs"));
            Assert.Contains("_writeAniBt(value);", row);
            var viewModel = TestHarness.ViewModelSource(root, "SettingsViewModel.cs");
            Assert.Contains("value => moviePilot.AniBtEnabled = value", viewModel);
        });

        Test("设置 AniBT 下载：独立卡片使用标准下载器与目录行，只对 AniBT 资源预选", () =>
        {
            var root = FindRoot();
            var viewModel = TestHarness.ViewModelSource(root, "SettingsViewModel.cs");
            var registration = viewModel.IndexOf("(MoviePilotCategory, static vm =>", StringComparison.Ordinal);
            Assert.True(registration >= 0, "找不到 MoviePilot 分类建卡入口");
            var registrationEnd = viewModel.IndexOf("}),", registration, StringComparison.Ordinal);
            Assert.True(registrationEnd > registration, "找不到 MoviePilot 分类建卡入口的结尾");
            Assert.Contains("Sections.Add(vm.AniBtDownloadCard());", viewModel[registration..registrationEnd]);
            Assert.Contains("private SettingSection AniBtDownloadCard()", viewModel);
            Assert.Contains("\"AniBT 下载\"", viewModel);
            Assert.Contains("\"默认下载器\"", viewModel);
            Assert.Contains("\"下载目录\"", viewModel);
            Assert.Contains("Settings.MoviePilot.AniBtEnabled", viewModel);
            Assert.Contains("moviePilot.SetAniBtDownloadPreference", viewModel);

            var dialog = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "ViewModels", "MoviePilotDownloadViewModel.cs"));
            Assert.Contains("resource.IsAniBt ? service.AniBtDownloadPreference() : new()", dialog);
            Assert.Contains("ApplyAniBtDefaults(choices);", dialog);
            Assert.Contains("if (_resource is not { IsAniBt: true }", dialog);

            var core = File.ReadAllText(Path.Combine(root, "src", "Momoka.Core", "MoviePilot", "MoviePilotService.AniBtDownload.cs"));
            Assert.Contains("\"anibt-download\"", core);
            Assert.Contains("AniBtDownloadPreferences", core);
        });

        Test("输入主题探针：按业务行定位并等待视口、真实焦点和Focused模板", () =>
        {
            var source = File.ReadAllText(Path.Combine(FindRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.InputTheme.cs"));
            Assert.True(source.Contains("AutomationProperties.GetName(control) == \"轮播图用什么媒体\"", StringComparison.Ordinal));
            Assert.True(source.Contains("AutomationProperties.GetName(control) == \"轮播图张数\"", StringComparison.Ordinal));
            var focusStart = source.IndexOf("async Task FocusAsync(", StringComparison.Ordinal);
            var focusEnd = source.IndexOf("bool TextFocusSettled(", focusStart, StringComparison.Ordinal);
            var focus = source[focusStart..focusEnd];
            var viewport = focus.IndexOf("await UntilAsync(() => InViewport(control, scroll))", StringComparison.Ordinal);
            var request = focus.IndexOf("control.Focus(FocusState.Keyboard)", StringComparison.Ordinal);
            Assert.True(viewport >= 0 && request > viewport, "先等待可见区域，再请求焦点");
            Assert.True(focus.Contains("parent.Visibility == Visibility.Visible", StringComparison.Ordinal));
            var settledEnd = source.IndexOf("static Border TextFrame", focusEnd, StringComparison.Ordinal);
            var settled = source[focusEnd..settledEnd];
            Assert.True(settled.Contains("FocusManager.GetFocusedElement", StringComparison.Ordinal));
            Assert.True(settled.Contains("TextState(control) == \"Focused\"", StringComparison.Ordinal));
            Assert.True(settled.Contains("line.Color == border", StringComparison.Ordinal));
            Assert.True(settled.Contains("frame.BorderThickness == new Thickness(1)", StringComparison.Ordinal));
            Assert.False(source.Contains("VisualStateManager.GoToState", StringComparison.Ordinal), "探针不可手动制造焦点样式");
            Assert.True(source.Contains("Require(!TextFocusSettled(searchInput", StringComparison.Ordinal), "保留实际离焦负向路径");
            Assert.True(source.Contains("finally\n        {\n            File.WriteAllText", StringComparison.Ordinal), "失败时也保留本轮诊断读数");
        });
    }

    private static bool BindsRowName(XElement control, XDocument resources)
    {
        if (control.Attribute("AutomationProperties.Name")?.Value != "{x:Bind DisplayLabel}") return false;
        var uid = control.Attribute(XName.Get("Uid", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value;
        return uid is null || !resources.Descendants("data").Any(entry =>
            entry.Attribute("name")?.Value == uid + ".[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name");
    }

    private static bool PresetSwatchContract(XElement choice)
    {
        var controls = choice.Descendants().Where(element => element.Name.LocalName == "ComboBox").ToArray();
        if (controls.Length != 1) return false;
        var control = controls[0];
        if (control.Attribute("AutomationProperties.Name")?.Value != "{x:Bind DisplayLabel}"
            || control.Attribute("ItemsSource")?.Value != "{x:Bind Choices, Mode=OneWay}"
            || control.Attribute("SelectedItem")?.Value != "{x:Bind Selected, Mode=TwoWay}"
            || control.Attribute("DisplayMemberPath") is not null) return false;
        var content = control.Elements().SingleOrDefault(element => element.Name.LocalName == "ComboBox.ItemTemplate");
        if (content is null) return false;
        var swatch = Named(content, "PresetSwatch");
        var letters = Named(content, "PresetSwatchText");
        var palette = Named(content, "PresetPalette");
        var segments = palette.Elements().Where(element => element.Name.LocalName == "Border").ToArray();
        string[] roles = ["SwatchBackground", "SwatchSurface", "SwatchText", "SwatchForeground"];
        if (palette.Name.LocalName != "Grid" || !Binds(palette, "Visibility", "SwatchVisibility")
            || palette.Attribute("IsHitTestVisible")?.Value != "False"
            || palette.Attribute("AutomationProperties.AccessibilityView")?.Value != "Raw"
            || segments.Length != roles.Length) return false;
        for (var column = 0; column < roles.Length; column++)
        {
            var matches = segments.Where(element => element.Attribute("Grid.Column")?.Value
                == column.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            if (matches.Length != 1 || !Binds(matches[0], "Background", roles[column])) return false;
        }
        return swatch.Name.LocalName == "Border"
            && Binds(swatch, "Visibility", "SwatchVisibility") && Binds(swatch, "Background", "SwatchBackground")
            && swatch.Attribute("IsHitTestVisible")?.Value == "False"
            && swatch.Attribute("AutomationProperties.AccessibilityView")?.Value == "Raw"
            && letters.Name.LocalName == "TextBlock" && letters.Attribute("Text")?.Value == "Aa"
            && letters.Attribute("AutomationProperties.AccessibilityView")?.Value == "Raw"
            && Binds(letters, "Foreground", "SwatchForeground")
            && content.Descendants().Any(element => element.Name.LocalName == "TextBlock" && Binds(element, "Text", "DisplayLabel"))
            && !content.Descendants().Any(element => element.Name.LocalName is "Button" or "ToggleButton" or "RadioButton");

        static bool Binds(XElement element, string property, string source) =>
            element.Attribute(property)?.Value.StartsWith("{x:Bind " + source, StringComparison.Ordinal) == true;
    }

    private static XElement Named(XElement root, string name) => root.Descendants().Single(element =>
        element.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value == name);

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new AssertionException("找不到本次编译所属的工作树");
    }
}
