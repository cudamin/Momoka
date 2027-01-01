using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class DetailMenuTests
{
    internal static void Register()
    {
        Test("影视更多：卡片和详情均不注入连播，也不再改写自动下一集偏好", () =>
        {
            foreach (var code in new[] { Source("Views/DetailPage.xaml.cs"), Source("Views/ItemCommands.cs") })
            {
                Assert.DoesNotContain("ContinueMenuItem", code);
                Assert.DoesNotContain("continuePlayback", code);
                Assert.DoesNotContain("AutoPlayNextEpisode", code);
            }
            var presentation = Source("ViewModels/DetailViewModel.Presentation.cs");
            Assert.DoesNotContain("ContinueVisibility", presentation);
            Assert.DoesNotContain("AutoPlayNextEpisode", presentation);
            Assert.DoesNotContain("IContinuePlayback", Source("Presentation/IShellActions.cs"));
        });

        Test("详情更多：初开、可用性、权限和队列重建都保留从头开始与预告片", () =>
        {
            var commands = Source("Views/ItemCommands.cs");
            Assert.Contains("MenuFlyout Rebuild(MenuFlyout? target = null) => Build(session, shell, owner, card, siblings, changed, removed, watched,", commands);
            Assert.Contains("CanContinue, select, self, restart, trailer, refreshResume, playFromHere, visible, target, IsAnime());", commands);
            Assert.Contains("var menu = Rebuild();", commands);
            Assert.Contains("var menu = target ?? new MenuFlyout", commands);
            Assert.Contains("Apply(menu, rows);", commands);
            Assert.Equal(2, commands.Split("Rebuild(menu);").Length - 1);
            Assert.Contains("if (source.Key == card.Scope?.Key) QueueChanged(sender, EventArgs.Empty);", commands);
            Assert.Contains("if (CanContinue()) Rebuild(menu);", commands);
            Assert.Contains("Rebuild(menu);\n            ResolveGenre();", commands.ReplaceLineEndings("\n"));
            foreach (var eventName in new[] { "MoviePilotAvailabilityChanged", "PermissionsChanged", "VideoQueueChanged" })
            {
                Assert.Equal(2, commands.Split(eventName + " +=").Length);
                Assert.Equal(2, commands.Split(eventName + " -=").Length);
            }
        });

        Test("详情更多：探针从真实按钮打开，不改写偏好，集列表标题无连播占位", () =>
        {
            var probe = Source("ShellNavigationProbe.DetailCards.cs");
            Assert.Contains("CheckDetailMenuAsync(", probe);
            Assert.Contains("new ButtonAutomationPeer(anchor)", probe);
            Assert.Contains("RequireNoStandaloneContinue(page)", probe);
            Assert.Contains("RequireItemMenuGroups(active.Items)", probe);
            Assert.Contains("Get<ShelfHead>(page, \"EpisodeHead\").Trailing is null", probe);
            Assert.DoesNotContain("ViewModel.ContinuePlay", probe);
        });

        Test("更多入口：四页面持有可用性订阅，海报复用及退出选择重算入口", () =>
        {
            foreach (var name in new[] { "HomePage.xaml.cs", "LibraryPage.xaml.cs", "DetailPage.xaml.cs", "PersonPage.xaml.cs" })
            {
                var page = Source("Views/" + name);
                Assert.Contains("ItemMenuAvailability.Attach(this, _session, _actions", page);
                var attach = page.Split("ItemMenuAvailability.Attach(")[1].Split(");")[0];
                Assert.DoesNotContain("PlayFromHere(", attach);
                Assert.DoesNotContain("listContext:", attach);
                Assert.Contains("playFromHere:", page);
            }
            Assert.DoesNotContain("_listContext", Source("Views/ItemMenuAvailability.cs"));
            foreach (var name in new[] { "HomePage.xaml.cs", "LibraryPage.SearchLifecycle.cs", "DetailPage.xaml.cs", "PersonPage.xaml.cs" })
                Assert.Contains("ItemMenuAvailability.Detach(this)", Source("Views/" + name));
            var poster = Source("Views/PosterCard.xaml.cs");
            Assert.Contains("ItemMenuAvailability.Refresh(card)", poster);
            Assert.Contains("ItemMenuAvailability.Refresh(this)", poster);
            var selection = Source("Views/LibraryPage.Selection.cs");
            var endSelection = selection.IndexOf("private void EndSelection(bool animated)", StringComparison.Ordinal);
            var reset = selection.IndexOf("foreach (var card in _selectionCards) card.IsSelecting = false;", endSelection, StringComparison.Ordinal);
            var refresh = selection.IndexOf("ItemMenuAvailability.RefreshPage(this)", reset, StringComparison.Ordinal);
            Assert.True(endSelection >= 0 && reset > endSelection && refresh > reset, "退出多选应在恢复单卡模式后重算入口");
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
