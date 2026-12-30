using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>连播的菜单入口、重建与失效保护接线；真实菜单输入和持久状态由详情探针验证。</summary>
internal static class DetailContinueMenuTests
{
    internal static void Register()
    {
        Test("详情连播：更多菜单用原共享设置，电影隐藏且失效菜单不能写回", () =>
        {
            var page = Source("Views/DetailPage.xaml.cs");
            Assert.Contains("continuePlayback: CreateContinueMenuItem", page);
            var entry = page.Split("private MenuFlyoutItemBase? CreateContinueMenuItem()", StringSplitOptions.None);
            Assert.Equal(2, entry.Length);
            Assert.Contains("ViewModel.ContinueVisibility != Visibility.Visible", entry[1]);
            Assert.Contains("ItemCommands.ContinueMenuItem(\"DetailContinueMenuItem\", ViewModel.ContinuePlay)", entry[1]);
            Assert.Contains("_moreMenu?.Items.Contains(entry) == true", entry[1]);
            Assert.Contains("ViewModel.ContinueVisibility == Visibility.Visible", entry[1]);
            Assert.Contains("ViewModel.ContinuePlay = !ViewModel.ContinuePlay;", entry[1]);

            var presentation = Source("ViewModels/DetailViewModel.Presentation.cs");
            Assert.Contains("Settings.Playback.AutoPlayNextEpisode = value;", presentation);
            Assert.Contains("_settings!.Save();", presentation);
            Assert.DoesNotContain("StoreContinueVisibility", presentation);
            Assert.DoesNotContain("ColumnContinueVisibility", presentation);
        });

        Test("详情连播：初开和能力或队列重建均传递同一菜单工厂", () =>
        {
            var commands = Source("Views/ItemCommands.cs");
            Assert.Contains("Func<MenuFlyoutItemBase?>? continuePlayback = null", commands);
            Assert.Contains("var continueEntry = continuePlayback?.Invoke();", commands);
            var callers = commands.Split('\n').Where(line =>
                line.Contains("var menu = Build(", StringComparison.Ordinal)
                || line.Contains("var rows = Rows(", StringComparison.Ordinal)
                || line.Contains("Apply(menu, Rows(", StringComparison.Ordinal)).ToArray();
            Assert.True(callers.Length >= 5, "初开、Build、可用性、权限与队列重建路径未全部找到");
            foreach (var caller in callers)
                Assert.Contains("visible, continuePlayback)", caller);
            Assert.Contains("rows.Insert(insert++, continueEntry);", commands);
            Assert.DoesNotContain("DetailViewModel? continuePlayback", commands);
        });

        Test("详情连播探针：真实更多入口切换开关、重开读回且电影不改偏好", () =>
        {
            var probe = Source("ShellNavigationProbe.DetailCards.cs");
            Assert.Contains("new ButtonAutomationPeer(anchor)", probe);
            Assert.Contains("new MenuFlyoutItemAutomationPeer(row!).Invoke()", probe);
            Assert.Contains("foreach (var value in new[] { !before, before })", probe);
            Assert.Contains("await UntilAsync(() => page.ViewModel.ContinuePlay == value);", probe);
            Assert.Contains("RequireContinueMenuLayout(active, entry, page.ViewModel.ContinuePlay)", probe);
            Assert.Contains("check.TransformToVisual(entry)", probe);
            Assert.Contains("icon.TransformToVisual(command)", probe);
            Assert.Contains(".GetItemStatus()", probe);
            Assert.Contains("entries.Length == (expected ? 1 : 0)", probe);
            Assert.Contains("Require(page.ViewModel.ContinuePlay == before", probe);
            Assert.Contains("Get<ShelfHead>(page, \"EpisodeHead\").Trailing is null", probe);
            var shape = Source("ShellNavigationProbe.DetailShape.cs");
            Assert.Contains("new[] { 1280, 760 }", shape);
            Assert.Contains("detail-continue-menu-{scenario}-{width}-screen.png", shape);
        });
    }

    private static string Source(string relative) => File.ReadAllText(Path.Combine(
        FindRoot(), "src", "Momoka.Shell", relative.Replace('/', Path.DirectorySeparatorChar)));

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("找不到当前工作树");
    }
}
