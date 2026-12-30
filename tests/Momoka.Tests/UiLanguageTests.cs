using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Playback;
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
                Assert.Equal("Convert", UiText.Translate("转换…").TrimEnd('…'));
                Assert.Equal("Convert…", UiText.Translate("转换…"));
                Assert.Equal("Transcoding", UiText.Translate("转码"));
                Assert.Equal("Select bitrate", UiText.Translate("选择码率"));
                Assert.Equal("Original quality", UiText.Translate("原画直放"));
                Assert.Equal("This version cannot be transcoded. Playback continues at the current bitrate.",
                    UiText.Translate("当前版本不支持转码，已保留当前播放。"));
                Assert.Equal("The server denied transcoding. Check your playback permissions.",
                    UiText.Translate("服务器拒绝转码，请检查播放权限。"));
                Assert.Equal("The bitrate change timed out. Check your connection and try again.",
                    UiText.Translate("切换码率超时，请检查网络后重试。"));
                Assert.Equal("Playback continues at the current bitrate. Try again or select another bitrate.",
                    UiText.Translate("无法切换码率，已保留当前播放。请重试或选择其他码率。"));
                Assert.Equal("Pure black comments use a white outline. Other colors use a black outline.",
                    UiText.Translate("纯黑弹幕使用白边，其余颜色使用黑边。"));
                Assert.Equal("English", UiText.Translate("English"));
                Assert.Equal("用户自定义电影名称甲", UiText.Translate("用户自定义电影名称甲"));
                Assert.Equal("Interface language\nmpv-option=auto", UiText.Translate("界面语言\nmpv-option=auto"));
                Assert.Equal("Interface language (mpv: video-sync)", UiText.Translate("界面语言（mpv：video-sync）"));
                Assert.Equal("mpv: video-sync", UiText.Translate("mpv：video-sync"));
                Assert.Equal("Unknown 7", UiText.Format("Unknown {0}", 7));
                UiText.Language = UiLanguages.Chinese;
                Assert.Equal("界面语言", UiText.Translate("界面语言"));
                Assert.Equal("选择码率", UiText.Translate("选择码率"));
                Assert.Equal("原画直放", UiText.Translate("原画直放"));
            }
            finally { UiText.Language = original; }
        });
        Test("快捷键搜索：两种语言下完整显示名和现行按键可查，改绑或清除后旧组合不再命中", () =>
        {
            var original = UiText.Language;
            var strokes = from code in Enumerable.Range(1, 255)
                          from extended in new[] { false, true }
                          let token = ShortcutKeyCatalog.Token(code, extended)!
                          from mask in Enumerable.Range(0, 8)
                          select ShortcutKeyCatalog.Stroke(token, (mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0);
            try
            {
                foreach (var language in new[] { UiLanguages.Chinese, UiLanguages.English })
                {
                    UiText.Language = language;
                    foreach (var action in ShortcutCatalog.Actions)
                    {
                        foreach (var query in new[] { UiText.Translate(action.Label), ShortcutCatalog.Format(action.Default, UiText.Translate) })
                            Assert.True(ShortcutCatalog.MatchesSearch(query, action.Label, action.Default, UiText.Translate), query);
                    }
                    foreach (var stroke in strokes.Distinct())
                    {
                        var query = ShortcutCatalog.Format(stroke, UiText.Translate);
                        bool Matches(KeyStroke current) => ShortcutCatalog.MatchesSearch(query, "播放 / 暂停", current, UiText.Translate);
                        Assert.True(Matches(stroke), query);
                        if (!stroke.Ctrl && !stroke.Alt && !stroke.Shift) continue;
                        // Ctrl + 2 和 Ctrl + F2 等旧组合不能误命中新绑定 Ctrl + F24。
                        Assert.False(Matches(stroke with { Key = stroke.Key == "F24" ? "F22" : "F24" }), query);
                        Assert.False(Matches(KeyStroke.None), query);
                    }
                }
            }
            finally { UiText.Language = original; }
        });
        Test("界面语言：两套动态媒体库封面在英语下有明确译文", () =>
        {
            var original = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                Assert.Equal("Animated · Film drift", UiText.Translate("动态 · 胶片流影"));
                Assert.Equal("Animated · Aurora", UiText.Translate("动态 · 极光山海"));
            }
            finally { UiText.Language = original; }
        });
        Test("界面语言：弹幕来源和外观选项在英语下有明确译文", () =>
        {
            var original = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                Assert.Equal("DandanPlay", UiText.Translate("弹弹play"));
                Assert.Equal("Merge both", UiText.Translate("两者合并"));
                Assert.Equal("Normal", UiText.Translate("正常"));
                Assert.Equal("More", UiText.Translate("较多"));
                Assert.Equal("Allow overlap", UiText.Translate("重叠"));
                Assert.Equal("Outline", UiText.Translate("描边"));
                Assert.Equal("Heavy outline", UiText.Translate("重墨"));
                Assert.Equal("45° shadow", UiText.Translate("45° 投影"));
                Assert.Equal("Could not load danmaku. Try again.", UiText.Translate("加载弹幕失败，请重试。"));
                Assert.Equal("No air date is available. Enter it manually.", UiText.Translate("当前条目没有可用的首播日期，请手动填写。"));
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
                Assert.Equal("Inactive window: clicking the video cannot play / pause",
                    UiText.Translate("非前台窗口无法点击画面播放/暂停"));
                Assert.Equal("Show real-time download speed", UiText.Translate("显示实时网速"));
                Assert.Equal("Show file information", UiText.Translate("显示文件信息"));
                Assert.Equal("Toggle real-time download speed", UiText.Translate("实时网速显示开关"));
                Assert.Equal("Toggle file information", UiText.Translate("文件信息显示开关"));
                // 整窗音乐播放页的窗口键：关闭键走独立的「关闭窗口」，不能撞上开关语义的「关闭 = Off」。
                Assert.Equal("Minimize", UiText.Translate("最小化"));
                Assert.Equal("Maximize", UiText.Translate("最大化"));
                Assert.Equal("Restore", UiText.Translate("还原"));
                Assert.Equal("Close window", UiText.Translate("关闭窗口"));
                Assert.Equal("Off", UiText.Translate("关闭"));
                UiText.Language = UiLanguages.Chinese;
                Assert.Equal("显示实时网速", UiText.Translate("显示实时网速"));
                Assert.Equal("显示文件信息", UiText.Translate("显示文件信息"));
                Assert.Equal("实时网速显示开关", UiText.Translate("实时网速显示开关"));
                Assert.Equal("文件信息显示开关", UiText.Translate("文件信息显示开关"));
                Assert.Equal("关闭", UiText.Translate("关闭"));
                Assert.Equal("关闭窗口", UiText.Translate("关闭窗口"));
                Assert.Equal("管理待播项…", UiText.Translate("管理待播项…"));
            }
            finally { UiText.Language = original; }
        });
        Test("海报弹窗的图标名称、季集标签和部分成功提示匹配界面语言，保留动态参数", () =>
        {
            var original = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                foreach (var (source, expected) in new[]
                {
                    ("更多", "More"), ("标记删除", "Mark for deletion"), ("撤销删除标记", "Unmark for deletion"),
                    ("季", "Season"), ("集", "Episode"), ("未知", "Unknown"), ("复制这一块", "Copy this section")
                }) Assert.Equal(expected, UiText.Translate(source));
                Assert.Equal("Remove these files from the library (2)?", UiText.Format("移出 {0} 个文件？", 2));
                Assert.Equal("This season has no metadata ID. Season and episode numbers could not be saved.",
                    UiText.Translate("这一季没有刮削标识，无法提交季/集号修改"));
                var removed = UiText.Format("已移出 {0} 个文件", 2);
                Assert.Equal("Files removed from the library: 2", removed);
                Assert.Equal("Files removed from the library and deleted from disk: 1", UiText.Format("已移出并删除 {0} 个文件", 1));
                var updated = UiText.Format("已更新 {0} 个文件的季/集号", 3);
                Assert.Equal("Files removed from the library: 2, Files with updated season or episode numbers: 3", UiText.Format("{0}，{1}", removed, updated));
                Assert.Equal("Operation failed. 测试信息", UiText.Format("操作失败：{0}", "测试信息"));
                Assert.Equal("Files removed from the library: 2. Operation failed. 测试信息", UiText.Format("{0}。操作失败：{1}", removed, "测试信息"));
                UiText.Language = UiLanguages.Chinese;
                Assert.Equal("季", UiText.Translate("季"));
                Assert.Equal("移出 2 个文件？", UiText.Format("移出 {0} 个文件？", 2));
                Assert.Equal("已移出 2 个文件。操作失败：测试信息", UiText.Format("{0}。操作失败：{1}", UiText.Format("已移出 {0} 个文件", 2), "测试信息"));
            }
            finally { UiText.Language = original; }
        });
        Test("界面语言：服务器转换栏目与媒体转换操作分别使用名词和动词", () =>
        {
            var original = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                Assert.Equal("Conversions", UiText.Translate("转换"));
                Assert.Equal("Convert…", UiText.Translate("转换…"));
                UiText.Language = UiLanguages.Chinese;
                Assert.Equal("转换", UiText.Translate("转换"));
                Assert.Equal("转换…", UiText.Translate("转换…"));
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
