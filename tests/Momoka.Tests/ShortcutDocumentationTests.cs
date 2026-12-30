using Momoka.Configuration;
using Momoka.Playback;
using Momoka.Shell.Localization;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ShortcutDocumentationTests
{
    public static void Register()
    {
        Test("快捷键说明：浏览与播放入口的文档默认键与生产目录相同，并写明作用域和菜单所有权", () =>
        {
            var root = Root();
            var documentation = File.ReadAllText(Path.Combine(root, "docs/弹幕与快捷键.md"));
            var start = documentation.IndexOf("### 浏览导航与菜单快捷键（2026-12-30）", StringComparison.Ordinal);
            Assert.True(start >= 0, "缺少本批快捷键说明");
            var end = documentation.IndexOf("### 播放辅助信息快捷键", start, StringComparison.Ordinal);
            Assert.True(end > start, "缺少后续快捷键说明分界");
            var section = documentation[start..end];
            foreach (var (id, token, displayed) in new[]
            {
                (ShortcutCatalog.BrowseSearch, "Ctrl+K", "Ctrl + K"),
                (ShortcutCatalog.BrowseSettings, "Ctrl+Comma", "Ctrl + ,"),
                ("open-subtitle-menu", "Ctrl+J", "Ctrl + J"),
                ("open-episode-menu", "Ctrl+P", "Ctrl + P"),
                ("open-audio-menu", "Ctrl+A", "Ctrl + A"),
                ("open-chapter-menu", "C", "C"),
                ("open-version-menu", "Ctrl+B", "Ctrl + B"),
                ("open-danmaku-menu", "Ctrl+M", "Ctrl + M"),
                ("open-queue-menu", "Ctrl+Q", "Ctrl + Q"),
                ("open-speed-menu", "Ctrl+E", "Ctrl + E"),
                ("open-shortcuts", "F1", "F1"),
                ("browse-play", "Ctrl+Enter", "Ctrl + Enter"),
                ("browse-home", "Alt+Home", "Alt + Home"),
                ("browse-filter", "Ctrl+Shift+F", "Ctrl + Shift + F"),
                ("browse-refresh", "F5", "F5"),
                ("browse-music", "Ctrl+Shift+M", "Ctrl + Shift + M"),
                ("browse-shortcuts", "F1", "F1")
            })
            {
                var action = ShortcutCatalog.Actions.Single(item => item.Id == id);
                Assert.True(ShortcutCatalog.TryParse(token, out var stroke));
                Assert.Equal(action.Default, stroke);
                Assert.Contains($"| {displayed} | {action.Label} |", section);
            }
            foreach (var contract in new[] { "改绑或解绑", "可以共用按键", "输入框、菜单与弹窗优先处理按键", "外部 mpv" })
                Assert.Contains(contract, section);
            var consistency = File.ReadAllText(Path.Combine(root, "docs/前端一致性.md"));
            Assert.Contains("| 快捷键作用域 |", consistency);
            Assert.Contains("弹幕与快捷键.md#浏览导航与菜单快捷键2026-12-30", consistency);
        });

        Test("快捷键验证地图：浏览入口与播放菜单配方可定位并保留证据边界", () =>
        {
            var root = Root();
            string Read(string path) => File.ReadAllText(Path.Combine(root, path));
            const string features = ".claude/skills/momoka-verification/features/";
            var index = Read(features + "README.md");
            Assert.Contains("settings-search.md#浏览导航快捷键", index);
            Assert.Contains("`InspectBrowseShortcuts`", index);
            Assert.Contains("`shortcuts`", index);
            var browse = Read(features + "settings-search.md");
            Assert.Contains("### 浏览导航快捷键", browse);
            Assert.Contains("AutomationId: `InspectBrowseShortcuts`", browse);
            Assert.Contains("browse-shortcuts.json", browse);
            Assert.Contains("players.md#字幕与选集菜单快捷键", browse);
            var player = Read(features + "players.md");
            Assert.Contains("### 字幕与选集菜单快捷键", player);
            Assert.Contains("player-selection-menu-shortcuts-evidence.txt", player);
            Assert.Contains("只证明宿主路由", player);
            Assert.Contains("不证明真实 libmpv/uosc 窗口", player);
            Assert.Contains("AddCheck(\"InspectBrowseShortcuts\"", Read("src/Momoka.Shell/ShellNavigationProbe.Inspect.cs"));
            var structure = Read("docs/源码结构.md");
            foreach (var path in new[]
            {
                "src/Momoka.Core/Playback/BrowseShortcutSession.cs",
                "src/Momoka.Shell/Views/BrowseShortcutInput.cs"
            })
            {
                Assert.Contains($"](../{path})", structure);
                Assert.True(File.Exists(Path.Combine(root, path)), "源码结构链接目标不存在：" + path);
            }
        });

        Test("快捷键本地化：新增动作与浏览分组使用当前语言，用户输入不翻译", () =>
        {
            var previous = UiText.Language;
            try
            {
                foreach (var (chinese, english) in new[]
                {
                    ("打开搜索", "Open search"),
                    ("打开设置", "Open settings"),
                    ("打开字幕选择", "Open subtitle picker"),
                    ("打开选集列表", "Open episode list"),
                    ("浏览导航", "Browse navigation"),
                    ("浏览时可导航、刷新、筛选或开始播放。输入框与弹窗优先处理按键，浏览和播放可以共用按键。", "Navigate, refresh, filter or start playback while browsing. Text inputs and dialogs handle keys first. Browsing and playback can share the same keys."),
                    ("浏览快捷键速查", "Browsing shortcuts"),
                    ("播放快捷键速查", "Playback shortcuts"),
                    ("搜索操作或按键", "Search actions or keys"),
                    ("没有匹配的快捷键", "No matching shortcuts"),
                    ("此键仅在浏览界面生效。", "This key works only while browsing.")
                })
                {
                    UiText.Language = UiLanguages.Chinese;
                    Assert.Equal(chinese, UiText.Translate(chinese));
                    UiText.Language = UiLanguages.English;
                    Assert.Equal(english, UiText.Translate(chinese));
                }
                foreach (var action in ShortcutCatalog.Actions.Where(action =>
                    action.Id.StartsWith("browse-", StringComparison.Ordinal) || action.Id.StartsWith("open-", StringComparison.Ordinal)))
                    Assert.False(UiText.Translate(action.Label) == action.Label, "快捷键缺少翻译 " + action.Id);
                Assert.Equal("测试片名 Open search", UiText.Translate("测试片名 Open search"));
            }
            finally { UiText.Language = previous; }
        });
    }

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
