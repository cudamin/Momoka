using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 详情页的预告片入口（2026-11-19 用户令「把沉浸模式中的预告片按钮收进更多按钮中」）。这里钉住三件接线：
/// 两套操作排不再单独给预告片留一颗键、更多菜单里留一行且判据仍是 TrailerButtonVisibility、按下去仍回到
/// 原来那份预告菜单。真正弹出、读取与失败重试由 Shell 原生探针的详情预告分区核对。
/// </summary>
internal static class DetailTrailerMenuTests
{
    internal static void Register()
    {
        Test("详情预告片：宽窗与紧凑的操作排都不再单独占一颗键", () =>
        {
            var xaml = Source("Views/DetailPage.xaml");
            Assert.DoesNotContain("ColumnTrailerButton", xaml);
            Assert.DoesNotContain("CompactTrailerButton", xaml);
            // 预告片那颗从前挂在 OnTrailersClick 上；入口收进菜单后这个处理器只该留在历史里。
            Assert.DoesNotContain("OnTrailersClick", xaml);
        });

        Test("详情更多：菜单里按同一判据摆一行预告片，按下回到原来的预告菜单", () =>
        {
            var page = Source("Views/DetailPage.xaml.cs");
            Assert.Contains("showAtAnchor: DialogControls.ShowAtMenuAnchor", page);
            Assert.Contains("trailer: ViewModel.TrailerButtonVisibility == Visibility.Visible", page);
            Assert.Contains("DispatcherQueue.TryEnqueue(() => _ = ShowTrailersAsync(anchor))", page);
            // 菜单实例留给自检读行；关闭时只清自己那一张。
            Assert.Contains("private MenuFlyout? _moreMenu;", page);
            Assert.Contains("if (ReferenceEquals(_moreMenu, menu)) _moreMenu = null;", page);

            var commands = Source("Views/ItemCommands.cs");
            Assert.Contains("Action? trailer = null", commands);
            Assert.Contains("Entry(UiText.Translate(\"预告片\"), \"DetailTrailerMenuItem\", \"\\uE786\", trailer, canContinue)", commands);
            Assert.Contains("AutomationProperties.SetAutomationId(entry, id);", commands);
            Assert.Contains("if (canContinue?.Invoke() != false) invoke();", commands);
            // 菜单是自己搭的，自检抓不到实例就只能翻浮层模板；Show 交回一张。
            Assert.Contains("public static MenuFlyout Show(", commands);
        });

        Test("详情预告片：入口只剩菜单一行，旧的点击处理器退役", () =>
        {
            var trailers = Source("Views/DetailPage.Trailers.cs");
            Assert.DoesNotContain("OnTrailersClick", trailers);
            Assert.Contains("internal async Task ShowTrailersAsync(Button anchor)", trailers);
            Assert.Contains("EgPanelMenuPresenterStyle", trailers);
            Assert.Contains("DialogControls.MenuItem(", trailers);
            foreach (var code in new[] { trailers, Source("Views/MoviePilotSubscriptionPage.Trailer.cs") })
            {
                Assert.Contains("menu.ShowAtMenuAnchor(anchor);", code);
                Assert.DoesNotContain("menu.ShowAt(anchor);", code);
            }
            var probe = Source("ShellNavigationProbe.Trailers.cs");
            Assert.Contains("page.ViewModel.StoreMode && page.ViewModel.TrailerButtonVisibility == Visibility.Collapsed", probe);
            Assert.Contains("movie.Type = EmbyItemType.Video", probe);
            Assert.Contains("new ButtonAutomationPeer(more)", probe);
            Assert.Contains("RequirePosterMenu(inFrame: true);", probe);
            Assert.Contains("new[] { 1280, 760 }", probe);
            var more = probe.Split("var moreMenu = Get<MenuFlyout>(page,")[1].Split("new MenuFlyoutItemAutomationPeer(entry).Invoke();")[0];
            var frames = more.Split("detail-trailers-more-{width}-screen.png");
            Assert.Equal(2, frames.Length);
            foreach (var side in frames)
            {
                Assert.Contains("TrailerMenuVisible(moreMenu)", side);
                Assert.Contains("RequirePosterMenu(inFrame: true, expectDetail: true);", side);
            }
        });

        Test("预告菜单拍屏前后都核对同一个已展开浮层，关闭后必须拒绝取证", () =>
        {
            var probe = Source("ShellNavigationProbe.Trailers.cs");
            Assert.True(probe.IndexOf("_window.TopMost = true;", StringComparison.Ordinal) < probe.IndexOf("await MoreRowsAsync", StringComparison.Ordinal));
            Assert.Contains("_window.TopMost = topMost;", probe.Split("finally")[1]);
            Assert.Contains("await SaveTrailerMenuAsync(menu,", probe);
            Assert.Contains("await SaveTrailerMenuAsync(failed,", probe);
            var capture = probe.Split("private async Task SaveTrailerMenuAsync")[1].Split("private void RequireTrailerMenu")[0];
            var pair = capture.Split("await SaveProbeScreenAsync(name, OpenMenuPopup());");
            Assert.Equal(2, pair.Length);
            foreach (var side in pair) Assert.Contains("RequireTrailerMenu(menu);", side);
            Assert.Contains("menu.IsOpen && OpenMenuPopups().Length == 1", probe);
            Assert.Contains("menu.Items.OfType<MenuFlyoutItem>().All(PanelVisible)", probe);
            Assert.Contains("try { RequireTrailerMenu(stale); }", probe);
            Assert.Contains("!menu.IsOpen && OpenMenuPopups().Length == 0", probe);
            Assert.Contains("await HideTrailerMenuAsync(recovered);", probe);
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
