using System.Text.Json;
using Momoka.Configuration;
using static Momoka.Tests.TestHarness;
using Momoka.Tests;

namespace DanmakuReview;

internal static class PrivacyTests
{
    internal static void Register()
    {
        Test("DM-008 中文官方说明覆盖编号、自动回退、手动改名和停用", () =>
        {
            var text = Paragraph("6. **弹弹play");
            ContainsAll(text, "TMDB", "集数", "不唯一", "季号不符", "回退", "改写", "输入标题", "没有启用");
            Assert.DoesNotContain("只有没有编号时才发送作品名称", text);
        });
        Test("DM-008 英文官方说明覆盖同一发送契约和停用", () =>
        {
            var text = Paragraph("An additional optional destination").ToLowerInvariant();
            ContainsAll(text, "tmdb", "episode", "not unique", "season mismatch", "fall back", "edits", "entered title", "disable");
        });
        Test("TMDB 手动输入的发送字段和二选一语义同步中英文隐私与操作说明", () =>
        {
            ContainsAll(Paragraph("6. **弹弹play"), "手动填写或修改 TMDB ID", "作品类型", "跟随正在播放的条目", "片名匹配", "TMDB ID 匹配", "输入标题");
            ContainsAll(Paragraph("An additional optional destination"), "manually enter or change the TMDB ID", "media type", "follows the playing item", "title matching", "TMDB ID matching", "entered title");
            var guide = File.ReadAllText(Path.Combine(Root(), "docs/弹幕与快捷键.md"));
            ContainsAll(guide, "片名匹配", "TMDB ID 匹配", "跟随正在播放的条目", "电影没有季和集数", "空编号不会回退标题", "danmu_api 隐藏匹配方式与 TMDB 输入");
            ContainsAll(guide, "切换搜索库", "各自的输入和结果", "一次显示一个库", "加载所选弹幕", "切换搜索库不改变合并偏好");
            ContainsAll(guide, "字体、描边与密度", "允许显示的类型", "独占菜单首层可调字号");
            ContainsAll(Paragraph("8. **你自己部署的 danmu_api"), "一次只搜索所选库", "自动匹配会查询可用的来源");
        });
        Test("TMDB 输入控件与校验提示同步中文英文资源", () =>
        {
            foreach (var language in new[] { "zh-Hans", "en-US" })
            {
                var resources = System.Xml.Linq.XDocument.Load(Path.Combine(Root(),
                    "src/Momoka.Shell/Strings", language, "Resources.resw"));
                var names = resources.Root!.Elements("data").Select(element => element.Attribute("name")!.Value).ToHashSet();
                foreach (var name in new[] { "DanmakuPanel_TmdbIdBox.Header", "DanmakuPanel_TmdbIdBox.PlaceholderText",
                    "DanmakuPanel_TmdbIdBox.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                    "DanmakuPanel_TmdbHint.Text",
                    "DanmakuPanel_MatchModeBox.Header", "DanmakuPanel_MatchByTitle.Content", "DanmakuPanel_MatchByTmdb.Content",
                    "DanmakuPanel_DandanSection.Text", "DanmakuPanel_CustomSection.Text",
                    "DanmakuPanel_DisplayTab.Text", "DanmakuPanel_MatchTab.Text", "DanmakuPanel_FilterTab.Text",
                    "DanmakuPanel_SettingsButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                    "DanmakuPanel_CustomTitleBox.Header", "DanmakuPanel_CustomTitleBox.PlaceholderText",
                    "DanmakuPanel_CustomTitleBox.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                    "DanmakuPanel_CustomEpisodeBox.Header", "DanmakuPanel_CustomEpisodeBox.PlaceholderText",
                    "DanmakuPanel_CustomEpisodeBox.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                    "DanmakuPanel_CustomSearchButton.Content",
                    "DanmakuPanel_CustomResults.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name" })
                    Assert.True(names.Contains(name), language + " 缺少 " + name);
                Assert.True(!names.Contains("DanmakuPanel_TmdbTypeBox.Header"), language + " 仍保留作品类型选择框");
            }
            using var translations = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(),
                "src/Momoka.Shell/Localization/ShellEnglish.json")));
            Assert.True(translations.RootElement.TryGetProperty("TMDB ID 请输入正整数，或切换到片名匹配。", out var warning));
            Assert.Contains("positive integer TMDB ID", warning.GetString()!);
        });
        foreach (var english in new[] { false, true })
            Test($"DM-008 自部署区分自动文件名与手动本地年份 english={english}", () =>
            {
                var text = Paragraph(english ? "Optional self-hosted danmu_api" : "8. **你自己部署的 danmu_api");
                ContainsAll(text, "fileName", "S02E06", "TMDB");
                if (english)
                {
                    ContainsAll(text, "automatic", "year", "season", "locally", "Disable",
                        "If automatic matching loads zero comments, the app also searches for alternative candidates by title and episode number.",
                        "without sending that date as a search field", "No TMDB ID is sent to danmu_api.",
                        "only the selected library", "starts blank", "Auto-fill", "manual-matches.json", "next playback");
                }
                else
                {
                    ContainsAll(text, "自动", "年份", "季集号", "本机", "关闭",
                        "自动匹配结果为零条弹幕时，还会按作品名和集数搜索其它同作品候选。",
                        "不作为搜索字段发送", "不发送 TMDB 编号。",
                        "一次只搜索所选库", "首播日期默认留空", "自动填充", "manual-matches.json", "下次播放");
                }
            });
        Test("DM-008 设置启用提示实际包含两来源发送字段与回退条件", () =>
        {
            var note = new SettingsRows(new AppSettings()).Note("启用弹幕");
            ContainsAll(note, "TMDB", "集号", "回退", "手动改名", "年份与季集号", "不上传视频");
        });
        Test("DM-008 英文设置词典覆盖当前完整提示", () =>
        {
            var note = new SettingsRows(new AppSettings()).Note("启用弹幕");
            using var translations = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(),
                "src/Momoka.Shell/Localization/SettingsEnglish.json")));
            Assert.True(translations.RootElement.TryGetProperty(note, out var entry), "当前提示缺英文翻译");
            ContainsAll(entry.GetString()!, "TMDB", "fall back", "edits", "year", "season", "episode");
        });
        Test("弹幕缩放说明覆盖各分辨率并同步英文翻译", () =>
        {
            var settings = new AppSettings();
            settings.Danmaku.Enabled = true;
            var note = new SettingsRows(settings).Note("弹幕随窗口缩放");
            ContainsAll(note, "1080p", "1440p", "4K", "自动适配", "极小窗口", "固定像素");
            Assert.DoesNotContain("以 2560×1440", note);
            using var translations = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(),
                "src/Momoka.Shell/Localization/SettingsEnglish.json")));
            Assert.True(translations.RootElement.TryGetProperty(note, out var entry), "弹幕缩放说明缺英文翻译");
            ContainsAll(entry.GetString()!, "1080p", "1440p", "4K", "proportionally", "fixed pixel");
            var guide = File.ReadAllText(Path.Combine(Root(), "docs/弹幕与快捷键.md"));
            ContainsAll(guide, "1080p、1440p、4K", "等比换算", "33 像素", "25 像素", "约 50 像素");
        });
        Test("弹幕维护说明保留匹配、关闭和共用行的修复契约", () =>
        {
            var root = Root();
            var guide = File.ReadAllText(Path.Combine(root, "docs/弹幕与快捷键.md"));
            ContainsAll(guide, "父剧名同样用于官方标题候选", "按顺序读取，直到找到有弹幕的库",
                "第一季拒绝明确标为其他季的候选", "候选不完整时不自动选取",
                "电影和季号、集号有效的剧集单集参与自动匹配", "第 0 季特别篇",
                "普通视频、音乐视频、预告片与音频", "放不下的评论直接丢弃", "同时间优先保留滚动弹幕",
                "只有用户手输或点旁边的「自动填充」", "默认全部留空");
            Assert.False(Directory.Exists(Path.Combine(root, ".agents", "skills")),
                "技能文档出现第二份副本：`.claude/skills` 才是唯一来源");
            var references = Path.Combine(root, ".claude", "skills/momoka-danmaku/references");
            var danmuApi = File.ReadAllText(Path.Combine(references, "danmu-api.md"));
            ContainsAll(danmuApi, "保留 `/match` 返回的有效候选", "不完整结果不会自动选择或读取候选",
                "检查完整目录", "必须读到明确集号", "`MatchAsync` 不缓存", "最多 16 份 JSON", "默认留空");
            Assert.DoesNotContain("面板打开时用", danmuApi);
            var protocol = File.ReadAllText(Path.Combine(references, "protocol.md"));
            ContainsAll(protocol, "结果完整、查询无错", "全剧目录", "结果不完整时不自动选取");
            var pitfalls = File.ReadAllText(Path.Combine(references, "pitfalls.md"));
            ContainsAll(pitfalls, "cadence-pending", "成功交给用户、失败归还 Lua", "yes/no", "测试使用不同文本",
                "真实 libass 字形边界通过不等于实屏验收");
        });
        Test("弹幕面板记录区分集成实窗、独占换片复测和菜单软件渲染", () =>
        {
            foreach (var path in new[] { "PROGRESS.md", "docs/待交付批次.md" })
            {
                var section = RecordSection(File.ReadAllText(Path.Combine(Root(), path)), "弹幕面板分页与独占菜单");
                ContainsAll(section, "f270766", "45397f9", "3d8b303", "606721c", "显示、匹配、屏蔽", "分库",
                    "实窗", "20261214-133149-playback", "11/11", "窗口位置变化", "published-standalone-24164.txt",
                    "同窗换片", "软件渲染", "真实鼠标");
                ContainsAll(section, "7675286", "浅色格纹标题", "1×", "1.25×", "92/92", "artifacts/uosc-menu/style-published/");
            }
            ContainsAll(File.ReadAllText(Path.Combine(Root(), "assets/mpv-ui/README.md")), "字幕、音频、章节", "浅色格纹标题");
            ContainsAll(File.ReadAllText(Path.Combine(Root(), "docs/前端一致性.md")), "独占弹幕设置", "章节菜单的尺寸、输入及根标题样式");
            ContainsAll(File.ReadAllText(Path.Combine(Root(), "THIRD-PARTY-NOTICES.md")), "章节菜单共用格纹标题风格");
        });
        Test("弹幕修复记录区分离线通过、分区红项与合并状态", () =>
        {
            foreach (var path in new[] { "PROGRESS.md", "docs/待交付批次.md" })
            {
                ValidateRepairRecord(RepairSection(File.ReadAllText(Path.Combine(Root(), path))));
            }
        });
        foreach (var boundary in new[] { "整次结果失败", "其余六红保留", "阻断统一交付" })
            Test($"弹幕修复记录拒绝丢失验收边界：{boundary}", () =>
            {
                var section = RepairSection(File.ReadAllText(Path.Combine(Root(), "PROGRESS.md")));
                ValidateRepairRecord(section);
                Assert.Throws<AssertionException>(() => ValidateRepairRecord(
                    section.Replace(boundary, "结果全部通过", StringComparison.Ordinal)));
            });
        Test("弹幕修复记录移到后面及更新合并状态仍核对本批", () =>
        {
            var section = RepairSection(File.ReadAllText(Path.Combine(Root(), "PROGRESS.md")));
            foreach (var status in new[] { "未合入 master", "已合入本地 master" })
            {
                var updated = section.Replace("未合入 master", status, StringComparison.Ordinal)
                    .Replace("已合入本地 master", status, StringComparison.Ordinal);
                var document = "## 后续其它批次\n\n其它记录。\n\n" + updated + "\n## 更早批次\n\n旧记录。";
                Assert.Equal(updated.TrimEnd(), RepairSection(document).TrimEnd());
                ValidateRepairRecord(RepairSection(document));
            }
        });
    }

    private static string RepairSection(string text) => RecordSection(text, "弹幕审查八项修复");

    private static string RecordSection(string text, string title)
    {
        var lines = text.Split('\n');
        var start = Array.FindIndex(lines, line => line.StartsWith('#')
            && line.Contains(title, StringComparison.Ordinal));
        Assert.True(start >= 0, "缺少记录：" + title);
        var end = Array.FindIndex(lines, start + 1, line => line.StartsWith('#'));
        return string.Join('\n', lines[start..(end < 0 ? lines.Length : end)]);
    }

    private static void ValidateRepairRecord(string section)
    {
        ContainsAll(section, "codex/danmaku-fixes-20261207", "DM-001", "DM-008",
            "200/200", "168/168", "8/10", "整次结果失败", "其余六红保留", "阻断统一交付", "不销账");
        Assert.True(section.Contains("未合入 master", StringComparison.Ordinal)
            || section.Contains("已合入本地 master", StringComparison.Ordinal), "缺少本批合并状态");
    }

    private static string Paragraph(string prefix) => File.ReadLines(Path.Combine(Root(), "PRIVACY.md"))
        .Single(line => line.StartsWith(prefix, StringComparison.Ordinal));

    private static void ContainsAll(string text, params string[] fragments)
    {
        foreach (var fragment in fragments) Assert.Contains(fragment, text);
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return directory!.FullName;
    }
}
