using System.Xml.Linq;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class LocalMediaLayoutTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static void Register()
    {
        Test("本地媒体库分类：分类列表在有限正文视口中独立滚动", () =>
        {
            var page = Page("LocalLibraryPage.xaml");
            var facets = Named(page, "LocalLibraryFacets");
            var scroll = facets.Parent!;
            Assert.Equal("ScrollViewer", scroll.Name.LocalName, "分类列表不能在 Auto 页头无限增高");
            Assert.Equal("LocalLibraryFacetScroll", scroll.Attribute(Xaml + "Name")?.Value);
            Assert.Equal("3", scroll.Attribute("Grid.Row")?.Value);
            Assert.Equal("Disabled", scroll.Attribute("HorizontalScrollMode")?.Value);
            Assert.Equal("Auto", scroll.Attribute("VerticalScrollBarVisibility")?.Value);
            Assert.Equal("Auto", scroll.Attribute("VerticalScrollMode")?.Value);
            Assert.Equal("{x:Bind ViewModel.FacetVisibility, Mode=OneWay}", scroll.Attribute("Visibility")?.Value);
            Assert.Equal("{x:Bind ViewModel.BrowseFacetOptions, Mode=OneWay}", facets.Attribute("ItemsSource")?.Value);
            Assert.Equal("{x:Bind ViewModel.ItemsVisibility, Mode=OneWay}", Named(page, "LocalLibraryGroups").Attribute("Visibility")?.Value);
            var rows = scroll.Parent!.Elements().Single(element => element.Name.LocalName == "Grid.RowDefinitions").Elements().ToArray();
            Assert.Equal("*", rows[3].Attribute("Height")?.Value);
            Assert.False(scroll.Ancestors().Any(element => element.Name.LocalName == "StackPanel"));
        });
        Test("本机整理页面：新库内容类型三选一双向保存，固定库隐藏校正类型切换", () =>
        {
            var page = Page("LocalMediaPage.xaml");
            var picker = Named(page, "LibraryContentType");
            Assert.Equal("{x:Bind ContentTypeIndex, Mode=TwoWay}", picker.Attribute("SelectedIndex")?.Value);
            Assert.Equal("{x:Bind Editable, Mode=OneWay}", picker.Attribute("IsEnabled")?.Value);
            Assert.Equal("请选择内容类型", picker.Attribute("PlaceholderText")?.Value);
            Assert.Equal("媒体库内容类型", picker.Attribute("AutomationProperties.Name")?.Value);
            Assert.Equal("电影|电视剧|混合内容", string.Join('|', picker.Elements().Select(item => item.Attribute("Content")?.Value)));
            Assert.Equal("{x:Bind local:LocalMediaPage.Show(ViewModel.CanChooseSearchType), Mode=OneWay}",
                Named(Page("LocalMediaManageDialog.xaml"), "LocalMediaSearchType").Attribute("Visibility")?.Value);
        });
        Test("本机整理页面：取消卡片分区，目录列表置顶", () =>
        {
            var page = Page("LocalMediaPage.xaml");
            Assert.False(page.Descendants().Any(element => element.Attribute(Xaml + "Key")?.Value == "LocalMediaCardStyle"),
                "本机整理不应再声明卡片分区样式");
            var surface = Named(page, "LocalMediaSurface");
            Assert.Equal("Border", surface.Name.LocalName);
            Assert.Equal("{StaticResource EgSettingsSubpageCardStyle}", surface.Attribute("Style")?.Value);
            Assert.True(surface.Descendants().Any(element => element.Attribute(Xaml + "Name")?.Value == "LocalMediaProvider"),
                "背景卡片没有包住识别区域");
            foreach (var removed in new[] { "LocalLibraryCard", "LocalMediaRecognitionCard", "LocalMediaDirectoriesCard", "LocalLibraryAutomationCard",
                "LocalLibraryPicker", "LocalMediaMethod", "LocalMediaTarget", "LocalMediaPickTarget", "LocalMediaTargetRow" })
                Assert.False(page.Descendants().Any(element => element.Attribute(Xaml + "Name")?.Value == removed), "旧分区控件仍在：" + removed);
            var names = page.Descendants().Select(element => element.Attribute(Xaml + "Name")?.Value).Where(name => name is not null).ToArray();
            Assert.True(Array.IndexOf(names, "LocalMediaLibraryNew") < Array.IndexOf(names, "LocalMediaProvider"), "添加目录没有排在识别之前");
            Assert.True(Array.IndexOf(names, "LocalMediaLibraryList") < Array.IndexOf(names, "LocalMediaProvider"), "目录列表没有排在识别之前");
            Assert.True(Array.IndexOf(names, "LocalMediaProvider") < Array.IndexOf(names, "LocalMediaMetadataDirectory"), "元数据目录没有排在识别之后");
            var add = Named(page, "LocalMediaLibraryNew");
            Assert.Equal("OnNewLibrary", add.Attribute("Click")?.Value);
            Assert.Equal("{x:Bind ViewModel.Libraries, Mode=OneWay}", Named(page, "LocalMediaLibraryList").Attribute("ItemsSource")?.Value);
        });
        Test("本机整理页面：目录行逐行保存名称、目录与监控", () =>
        {
            var page = Page("LocalMediaPage.xaml");
            var template = page.Descendants().Single(element => element.Attribute(Xaml + "Key")?.Value == "LocalLibraryTemplate");
            foreach (var name in new[] { "LibraryNameBox", "LibraryDirectoryBox", "LibraryPick", "LibraryRecursive", "LibraryMonitor", "LibrarySave", "LibraryRemove", "LibraryStatus" })
                Assert.True(template.Descendants().Any(element => element.Attribute(Xaml + "Name")?.Value == name), "目录行缺少控件：" + name);
            var nameBox = template.Descendants().Single(element => element.Attribute(Xaml + "Name")?.Value == "LibraryNameBox");
            Assert.Equal("媒体库名称", nameBox.Attribute("Header")?.Value);
            Assert.Equal("{x:Bind Name, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}", nameBox.Attribute("Text")?.Value);
            var directory = template.Descendants().Single(element => element.Attribute(Xaml + "Name")?.Value == "LibraryDirectoryBox");
            Assert.Equal("{x:Bind Directory, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}", directory.Attribute("Text")?.Value);
            Assert.Equal("OnSaveLibraryRow", template.Descendants().Single(element => element.Attribute(Xaml + "Name")?.Value == "LibrarySave").Attribute("Click")?.Value);
            Assert.Equal("OnRemoveLibraryRow", template.Descendants().Single(element => element.Attribute(Xaml + "Name")?.Value == "LibraryRemove").Attribute("Click")?.Value);
            Assert.Equal("OnPickLibraryDirectory", template.Descendants().Single(element => element.Attribute(Xaml + "Name")?.Value == "LibraryPick").Attribute("Click")?.Value);
            Assert.Equal("{x:Bind MonitorEnabled, Mode=TwoWay}", template.Descendants().Single(element => element.Attribute(Xaml + "Name")?.Value == "LibraryMonitor").Attribute("IsOn")?.Value);
        });
        Test("本机整理页面：API 读访问令牌采用中文名，元数据目录可自定义", () =>
        {
            var page = Page("LocalMediaPage.xaml");
            Assert.Equal("API 读访问令牌", Named(page, "LocalMediaToken").Attribute("Header")?.Value);
            Assert.Equal("{x:Bind ViewModel.MetadataDirectory, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}", Named(page, "LocalMediaMetadataDirectory").Attribute("Text")?.Value);
            Assert.Equal("OnSaveMetadataDirectory", Named(page, "LocalMediaMetadataSave").Attribute("Click")?.Value);
            Assert.Equal("OnResetMetadataDirectory", Named(page, "LocalMediaMetadataReset").Attribute("Click")?.Value);
            Assert.Equal("OnPickMetadataDirectory", Named(page, "LocalMediaMetadataPick").Attribute("Click")?.Value);
            Assert.Equal("{x:Bind ViewModel.DefaultMetadataDirectory, Mode=OneWay}", Named(page, "LocalMediaMetadataDefault").Attribute("Text")?.Value);
        });
        Test("本机整理页面：从属区域整组收起，文件管理在独立弹窗内虚拟滚动", () =>
        {
            var page = Page("LocalMediaPage.xaml");
            var dialog = Page("LocalMediaManageDialog.xaml");
            Assert.Equal("{x:Bind local:LocalMediaPage.Show(ViewModel.IsMomoka), Mode=OneWay}", Named(page, "LocalMediaTmdbCredentials").Attribute("Visibility")?.Value);
            Assert.Equal("{x:Bind local:LocalMediaPage.Show(ViewModel.IsMoviePilot), Mode=OneWay}", Named(page, "LocalMediaMpNotice").Attribute("Visibility")?.Value);
            Assert.Equal("OnManageFiles", Named(page, "LocalMediaManage").Attribute("Click")?.Value);
            Assert.False(page.Descendants().Any(element => element.Attribute(Xaml + "Name")?.Value == "LocalMediaFiles"));
            Assert.Equal(1, page.Descendants().Count(element => element.Name.LocalName == "ScrollViewer"));
            Assert.Equal("ContentDialog", dialog.Root?.Name.LocalName);
            Assert.Equal("{x:Bind local:LocalMediaPage.Show(ViewModel.ShowCorrection), Mode=OneWay}",
                Named(dialog, "LocalMediaCorrection").Attribute("Visibility")?.Value);
            Assert.Equal("{x:Bind local:LocalMediaPage.Show(ViewModel.CanApply), Mode=OneWay}",
                Named(dialog, "LocalMediaApply").Attribute("Visibility")?.Value);
            var files = Named(dialog, "LocalMediaFiles");
            Assert.Equal("ListView", files.Name.LocalName);
            Assert.Equal("{x:Bind ViewModel.VisibleRows, Mode=OneWay}", files.Attribute("ItemsSource")?.Value);
            Assert.True(files.Descendants().Any(element => element.Name.LocalName == "ItemsStackPanel"));
            Assert.False(files.Ancestors().Any(element => element.Name.LocalName is "ScrollViewer" or "StackPanel"),
                "外层滚动容器会破坏结果列表的虚拟化");
            Assert.Equal("{x:Bind ViewModel.AttentionOnly, Mode=TwoWay}",
                Named(dialog, "LocalMediaAttentionOnly").Attribute("IsChecked")?.Value);
            Assert.Equal("Collapsed", Named(dialog, "ConfirmationBody").Attribute("Visibility")?.Value);
        });
        Test("本地库播放接线：ShellPage 把条目交给本机播放路径", () =>
        {
            var source = Source("src/Momoka.Shell/Views/ShellPage.xaml.cs");
            Assert.Contains("entry => PlayLocalLibraryEntryAsync(entry)", source);
            Assert.Contains("IsLocal = true", source);
            Assert.Contains("Path = path", source);
            Assert.Contains("await PlayAsync(item)", source);
            var transport = Source("src/Momoka.Shell/ViewModels/PlayerViewModel.Transport.cs");
            Assert.Contains("if (item.IsLocal)", transport);
            Assert.Contains("StartLocalPlaybackAsync", transport);
            Assert.Contains("LocalPlaybackTicket", transport);
            Assert.Contains("_playback.PlayLocalAsync(ticket", transport);
        });
        Test("本机库生命周期接线：注册、普通启动守卫、关窗停止与打开入口均保留", () =>
        {
            var services = Source("src/Momoka.Shell/Composition/ShellServices.cs");
            Assert.Contains("AddSingleton<Momoka.Shell.Services.LocalLibraryCoordinator>()", services);
            var app = Source("src/Momoka.Shell/App.xaml.cs");
            Assert.Contains("if (!_options.Tooling && !_options.SelfCheck)", app);
            Assert.Contains("StartLocalLibrariesAsync(services.GetRequiredService<Services.LocalLibraryCoordinator>())", app);
            Assert.Contains("await libraries.StopAsync()", app);
            Assert.Contains("await settings.FlushAsync()", app);
            var shell = Source("src/Momoka.Shell/Views/ShellPage.xaml.cs");
            Assert.Contains("if (item.IsLocal)", shell);
            Assert.Contains("OpenLocalItem(item)", shell);
            Assert.Contains("new LocalLibraryRequest(service", shell);
            var home = Source("src/Momoka.Shell/Views/HomePage.xaml.cs");
            Assert.Contains("Subscriptions.UseLibrary(request.OpenSubscriptionLibrary)", home);
        });
        Test("设置图标：本机整理有专属语义、诊断通知与控制台可区分", () =>
        {
            var converter = new SettingsCategoryGlyphConverter();
            var fallback = converter.Convert("未知分类", typeof(string), null!, "zh-CN");
            var categories = new[] { "本机整理", "诊断", "通知", "控制台", "字幕", "快捷键" };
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
            Assert.Equal("{x:Bind Label, Converter={StaticResource CategoryGlyph}}", icon.Attribute("Glyph")?.Value);
            Assert.Equal("Raw", icon.Parent?.Attribute("AutomationProperties.AccessibilityView")?.Value);
            Assert.True(icon.Attribute("Foreground") is null, "导航图标应继承选择和高对比度颜色");
        });
    }

    private static XDocument Page(string file)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
                return XDocument.Load(Path.Combine(directory.FullName, "src", "Momoka.Shell", "Views", file));
        throw new DirectoryNotFoundException("未找到当前 Momoka 工作树");
    }

    private static string Source(string relative)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
                return File.ReadAllText(Path.Combine(directory.FullName, relative.Replace('/', Path.DirectorySeparatorChar)));
        throw new DirectoryNotFoundException("未找到当前 Momoka 工作树");
    }

    private static XElement Named(XDocument document, string name) => document.Descendants().Single(element =>
        element.Attribute(Xaml + "Name")?.Value == name);
}
