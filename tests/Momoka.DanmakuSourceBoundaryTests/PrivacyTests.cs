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
        foreach (var english in new[] { false, true })
            Test($"DM-008 自部署区分自动文件名与手动本地年份 english={english}", () =>
            {
                var text = Paragraph(english ? "Optional self-hosted danmu_api" : "8. **你自己部署的 danmu_api");
                ContainsAll(text, "fileName", "S02E06", "TMDB");
                if (english)
                    ContainsAll(text, "automatic", "year", "season", "locally", "Disable",
                        "If automatic matching loads zero comments, the app also searches for alternative candidates by title and episode number.",
                        "without sending that year as a search field", "No TMDB ID is sent to danmu_api.");
                else
                    ContainsAll(text, "自动", "年份", "季集号", "本机", "关闭",
                        "自动匹配结果为零条弹幕时，还会按作品名和集数搜索其它同作品候选。",
                        "不作为手动搜索字段发送", "不发送 TMDB 编号。");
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
        Test("弹幕维护说明保留匹配、关闭和共用行的修复契约", () =>
        {
            var guide = File.ReadAllText(Path.Combine(Root(), "docs/弹幕与快捷键.md"));
            ContainsAll(guide, "父剧名同样用于官方标题候选", "两阶段都随关闭取消并等待退出",
                "第一季不能接受明确的其它季", "放不下的评论直接丢弃", "同时间优先保留滚动弹幕");
            var skill = File.ReadAllText(Path.Combine(Root(), ".claude/skills/momoka-danmaku/SKILL.md"));
            ContainsAll(skill, "有效父剧名须贯穿", "每次 HTTP 仍分别使用现有 30 秒预算",
                "未过期缓存回退保留", "测试使用不同文本", "真实 libass 字形边界通过不等于实屏验收");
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

    private static string RepairSection(string text)
    {
        var lines = text.Split('\n');
        var start = Array.FindIndex(lines, line => line.StartsWith('#')
            && line.Contains("弹幕审查八项修复", StringComparison.Ordinal));
        Assert.True(start >= 0, "缺少弹幕修复记录");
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
