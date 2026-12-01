using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Shell.Localization;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class UiLanguageTests
{
    internal static void Register()
    {
        Test("界面语言：默认跟随系统，中文地区回简中，其他语言回英语", () =>
        {
            Assert.Equal(UiLanguages.System, new UiSettings().Language);
            foreach (var language in new[] { "zh", "zh-CN", "zh-TW", "zh-Hant-HK", "ZH-sg" })
                Assert.Equal(UiLanguages.Chinese, UiLanguages.Resolve(UiLanguages.System, language));
            foreach (var language in new[] { "en-US", "en-GB", "ja-JP", "fr-FR", "", null })
                Assert.Equal(UiLanguages.English, UiLanguages.Resolve(UiLanguages.System, language));
            foreach (ushort languageId in new ushort[] { 0x0804, 0x0404, 0x0c04, 0x1004, 0x1404 })
                Assert.Equal(UiLanguages.Chinese, UiLanguages.ResolveWindowsDisplayLanguage(UiLanguages.System, languageId));
            foreach (ushort languageId in new ushort[] { 0x0409, 0x0411, 0x1400, 0x1000, 0 })
            {
                Assert.Equal(UiLanguages.English, UiLanguages.ResolveWindowsDisplayLanguage(UiLanguages.System, languageId));
                Assert.Equal(UiLanguages.Chinese, UiLanguages.ResolveWindowsDisplayLanguage(UiLanguages.Chinese, languageId));
                Assert.Equal(UiLanguages.English, UiLanguages.ResolveWindowsDisplayLanguage(UiLanguages.English, languageId));
            }
        });
        Test("界面语言：手动优先，大小写归一化，非法偏好回系统", () =>
        {
            Assert.Equal(UiLanguages.English, UiLanguages.Resolve(" en-gb ", "zh-CN"));
            Assert.Equal(UiLanguages.Chinese, UiLanguages.Resolve("ZH-hans", "en-US"));
            foreach (var value in new[] { "", "  ", "fr-FR", "english", null })
            {
                Assert.Equal(UiLanguages.System, UiLanguages.Normalize(value));
                Assert.Equal(UiLanguages.Chinese, UiLanguages.Resolve(value, "zh-CN"));
            }
        });
        Test("界面语言：旧配置、保存重读、偏好备份导入和恢复默认", () =>
        {
            var old = SettingsMigration.FromJson("{\"SchemaVersion\":1}", PassthroughSecretProtector.Instance);
            Assert.Equal(UiLanguages.System, old.Ui.Language);
            var source = new AppSettings();
            source.Ui.Language = "EN-us";
            var restored = SettingsMigration.FromJson(JsonSerializer.Serialize(source), PassthroughSecretProtector.Instance);
            Assert.Equal(UiLanguages.English, restored.Ui.Language);
            var live = new AppSettings();
            live.Ui.WindowWidth = 1500;
            SettingsPreferences.Apply(live, SettingsPreferences.ToBackupDocument(restored));
            Assert.Equal(UiLanguages.English, live.Ui.Language);
            Assert.Equal(1500d, live.Ui.WindowWidth);
            SettingsPreferences.Apply(live, new AppSettings());
            Assert.Equal(UiLanguages.System, live.Ui.Language);
            live.Ui.Language = "broken";
            SettingsMigration.Normalize(live);
            Assert.Equal(UiLanguages.System, live.Ui.Language);
        });
        Test("界面语言：中英资源键、非空译文与格式占位符一致", () =>
        {
            var root = Root();
            var chinese = Resources(Path.Combine(root, "src/Momoka.Shell/Strings/zh-Hans/Resources.resw"));
            var english = Resources(Path.Combine(root, "src/Momoka.Shell/Strings/en-US/Resources.resw"));
            Assert.True(chinese.Count > 1000);
            Assert.Equal(string.Join('\n', chinese.Keys.Order()), string.Join('\n', english.Keys.Order()));
            foreach (var entry in chinese)
            {
                Assert.True(!string.IsNullOrWhiteSpace(english[entry.Key]), entry.Key);
                Assert.False(Regex.IsMatch(english[entry.Key], "[\u4e00-\u9fff]"), entry.Key);
                Assert.Equal(Placeholders(entry.Value), Placeholders(english[entry.Key]));
                if (entry.Key.EndsWith(".OffContent", StringComparison.Ordinal) && entry.Value == "关闭")
                    Assert.Equal("Off", english[entry.Key]);
            }
        });
        Test("界面语言：英语标签、中文回退与外部数据保持原样", () =>
        {
            var original = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                Assert.Equal("Interface language", UiText.Translate("界面语言"));
                Assert.Equal("English", UiText.Translate("English"));
                Assert.Equal("用户自定义电影名称甲", UiText.Translate("用户自定义电影名称甲"));
                Assert.Equal("Interface language\nmpv-option=auto", UiText.Translate("界面语言\nmpv-option=auto"));
                Assert.Equal("Interface language (mpv: video-sync)", UiText.Translate("界面语言（mpv：video-sync）"));
                Assert.Equal("mpv: video-sync", UiText.Translate("mpv：video-sync"));
                Assert.Equal("Unknown 7", UiText.Format("Unknown {0}", 7));
                UiText.Language = UiLanguages.Chinese;
                Assert.Equal("界面语言", UiText.Translate("界面语言"));
            }
            finally { UiText.Language = original; }
        });
        Test("界面语言：播放器导航、队列选片与待播管理有英文文案", () =>
        {
            var original = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                Assert.Equal("Navigation", UiText.Translate("导航"));
                Assert.Equal("Session play queue", UiText.Translate("本次播放队列"));
                Assert.Equal("Search source", UiText.Translate("搜索来源"));
                Assert.Equal("Add to queue", UiText.Translate("加入本次队列"));
                Assert.Equal("Manage queued items…", UiText.Translate("管理待播项…"));
                Assert.Equal("No queued items", UiText.Translate("没有待播项"));
                Assert.Equal("Move up", UiText.Translate("上移"));
                Assert.Equal("Move down", UiText.Translate("下移"));
                Assert.Equal("Remove", UiText.Translate("移除"));
                UiText.Language = UiLanguages.Chinese;
                Assert.Equal("管理待播项…", UiText.Translate("管理待播项…"));
            }
            finally { UiText.Language = original; }
        });
        Test("界面语言：本地媒体分类栏与返回提示接入中英文资源", () =>
        {
            var root = Root();
            var chinese = Resources(Path.Combine(root, "src/Momoka.Shell/Strings/zh-Hans/Resources.resw"));
            var english = Resources(Path.Combine(root, "src/Momoka.Shell/Strings/en-US/Resources.resw"));
            var page = XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Views/LocalLibraryPage.xaml"));
            XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var (name, property, source, translated) in new[]
            {
                ("LocalLibraryTabs", "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name", "本地媒体库分类", "Local library categories"),
                ("LocalLibraryBrowseGroup", "[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip", "返回分类列表", "Back to categories")
            })
            {
                var element = page.Descendants().Single(value => (string?)value.Attribute(xaml + "Name") == name);
                var key = (string?)element.Attribute(xaml + "Uid") + "." + property;
                Assert.Equal(source, chinese[key]);
                Assert.Equal(translated, english[key]);
            }
        });
        Test("界面语言：本地媒体新增提示模板有英文且保留文件名和季集参数", () =>
        {
            var original = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                foreach (var source in new[]
                {
                    "操作失败", "请刷新媒体库后重试。", "目录中没有可处理的视频文件。",
                    "没有新的可识别视频；已跳过 {0} 个已有入库回执的文件。",
                    "扫描完成：{0} 个待处理文件，{1} 个可入库，跳过 {2} 个已有入库回执的文件。",
                    "扫描完成：{0} 个待处理文件，{1} 个可入库。请核对后确认。",
                    "扫描结束：{0} 个待处理文件，{1} 个可入库；{2} 个目录扫描失败：{3}。请检查目录是否在线及访问权限，再重新扫描。",
                    "已跳过 {0} 个已有入库回执的文件。",
                    "识别已停止，可单独重试", "尚未识别，可单独重试", "识别已停止", "等待识别", "正在识别…", "需要校正",
                    "扫描已停止；已完成的识别结果保留，当前文件可单独重试，其余文件尚未处理。未开始入库。",
                    "媒体库已移除，请重新扫描。",
                    "已重新识别 {0}；请核对预览后再确认入库。", "已停止识别 {0}；可再次重试。", "重新识别 {0} 失败：{1}",
                    "电视剧单集校验目前只支持有效的 TMDB 来源，请切换到可核验候选后校正。",
                    "已隐藏无法核对单集或身份无效的候选；请从有效 TMDB 来源结果中选择并核对季集。",
                    "已隐藏来源编号无效的候选；请从可核验的结果中选择。",
                    "无法重试识别，请检查识别服务配置后重试。", "重试本库未完成项",
                    "部分删除结果待核对，请刷新媒体库查看。", "{0} 个分类", "已解析：{0}",
                    "未匹配到媒体，需要校正", "第 {0} 季", "第 {0} 集", "特别篇"
                })
                {
                    var translated = UiText.Translate(source);
                    Assert.False(Regex.IsMatch(translated, "[\u4e00-\u9fff]"), source);
                    Assert.Equal(Placeholders(source), Placeholders(translated));
                }
                const string file = "用户影片{原名}.mkv";
                Assert.Equal("Recognized " + file + " again. Check the preview before confirming import.",
                    UiText.Format("已重新识别 {0}；请核对预览后再确认入库。", file));
                Assert.Equal("Failed to recognize " + file + " again: Recognition stopped",
                    UiText.Format("重新识别 {0} 失败：{1}", file, UiText.Translate("识别已停止")));
                Assert.Equal("4 categories", UiText.Format("{0} 个分类", 4));
                Assert.Equal("Season 2", UiText.Format("第 {0} 季", 2));
                Assert.Equal("Episode 7", UiText.Format("第 {0} 集", 7));
                UiText.Language = UiLanguages.Chinese;
                Assert.Equal("已重新识别 " + file + "；请核对预览后再确认入库。",
                    UiText.Format("已重新识别 {0}；请核对预览后再确认入库。", file));
            }
            finally { UiText.Language = original; }
        });
        Test("界面语言：动态词典没有空译文且格式占位符一致", () =>
        {
            var files = Directory.GetFiles(Path.Combine(Root(), "src/Momoka.Shell/Localization"), "*English.json");
            Assert.True(files.Length >= 2);
            var translations = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in files)
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in document.RootElement.EnumerateObject())
                {
                    Assert.True(keys.Add(entry.Name), "duplicate key in " + file);
                    var value = entry.Value.GetString()!;
                    Assert.True(!string.IsNullOrWhiteSpace(value), entry.Name);
                    Assert.False(Regex.IsMatch(value, "[\u4e00-\u9fff]"), entry.Name);
                    Assert.Equal(Placeholders(entry.Name), Placeholders(value));
                    if (translations.TryGetValue(entry.Name, out var previous)) Assert.Equal(previous, value);
                    else translations.Add(entry.Name, value);
                }
            }
        });
    }

    private static Dictionary<string, string> Resources(string path) => XDocument.Load(path).Descendants("data")
        .ToDictionary(element => (string)element.Attribute("name")!, element => (string)element.Element("value")!, StringComparer.Ordinal);

    private static string Placeholders(string value) => string.Join(',', Regex.Matches(value, @"(?<!\{)\{\d+(?:[^{}]*)?\}(?!\})")
        .Select(match => match.Value).Order(StringComparer.Ordinal));

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
