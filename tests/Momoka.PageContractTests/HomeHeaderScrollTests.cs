using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class HomeHeaderScrollTests
{
    internal static void Register()
    {
        Test("固定标题栏：原六组方向、停顿和无效偏移都接到首页真实滚动回调", () =>
        {
            var root = Path.Combine(Root(), "tests", "Momoka.HomeFoldCompletionTests");
            var cases = File.ReadAllText(Path.Combine(root, "Program.cs"));
            var boundary = File.ReadAllText(Path.Combine(root, "PageBoundary.cs"));
            var readme = File.ReadAllText(Path.Combine(root, "README.md"));
            Assert.Contains("六组滚动序列", readme);
            Assert.Contains("播放标题栏交接", readme);
            foreach (var scenario in new[] { "down-stop-up", "jitter", "horizontal", "deep-return",
                "change-direction", "outside-and-invalid" })
                Assert.Contains($"(\"{scenario}\", [", cases);
            Assert.Contains("double.NaN, double.PositiveInfinity, 0.25, -8", cases);
            Assert.Contains("OnHeaderViewChanged(Scroller, new object())", boundary);
            Assert.Contains("Equal(paints, page.TitlePaints", cases);
            Assert.Contains("Equal(0, page.Scroller.Requests.Count", cases);
        });
        Test("固定标题栏：滚动只影响货架入场和位置恢复，不重画标题或抢输入焦点", () =>
        {
            var header = Source("Views/HomePage.Header.cs");
            var changed = header.Split("private void OnHeaderViewChanged(")[1].Split("private void OnHeaderScrollCompleted(")[0];
            Assert.Contains("HomeMotion.StopEnter(ShelfRepeater)", changed);
            Assert.Contains("if (_headerRestoreTarget.HasValue) RestoreHeaderScroll();", changed);
            Assert.DoesNotContain("PaintInk()", changed);
            Assert.DoesNotContain("Focus(", changed);
            Assert.DoesNotContain("RefreshHomeHeader", Source("Presentation/IShellActions.cs"));
        });
        Test("固定标题栏：窗口探针切换接管后既验证系统按钮命中，也验证浏览弹窗的留白", () =>
        {
            var probe = Source("ShellNavigationProbe.HomeHeaderChrome.cs");
            Assert.Contains("var buttons = ShellSelfCheck.SystemButtons(window);", probe);
            Assert.Contains("!Has(NonClientRegionKind.Minimize) && !Has(NonClientRegionKind.Maximize)", probe);
            Assert.Contains("!Has(NonClientRegionKind.Caption) && Has(NonClientRegionKind.Passthrough)", probe);
            Assert.Contains("BrowseTitleBarHeight(shell.XamlRoot) == 0", probe);
            Assert.Contains("BrowseTitleBarHeight(shell.XamlRoot) == 48", probe);
            Assert.Contains("Read(\"restored\")", probe);
            Assert.Contains("Require(ShellSelfCheck.ReadInk(shell, window).Ok", probe);
        });
        Test("固定标题栏：仅恢复活动页，用户操作立即接管", () =>
        {
            var header = Source("Views/HomePage.Header.cs");
            Assert.Contains("_headerRestoreTarget = null;", header);
            Assert.Contains("Scroller.State == ScrollingInteractionState.Interaction", header);
            foreach (var name in new[] { "PointerPressedEvent", "PointerWheelChangedEvent", "KeyDownEvent" })
            {
                Assert.Contains("Scroller.AddHandler(" + name, header);
                Assert.Contains("Scroller.RemoveHandler(" + name, header);
            }
            Assert.DoesNotContain("_restoringHeaderScroll", header);
        });
        Test("固定标题栏：还原普通墨色，错误标题档与高对比度均有明确判据", () =>
        {
            var ink = Source("ShellSelfCheck.Reads.cs");
            Assert.Contains("const TitleStrip expectedStrip = TitleStrip.Plain", ink);
            Assert.Contains("system.HighContrast ? system.Foreground : ThemeHost.ToColor(ThemeHost.Current.Colors.Text)", ink);
            Assert.Contains("shell.TitleStripNow == expectedStrip", ink);
            Assert.Contains("glyph.A == expected.A && glyph.R == expected.R && glyph.G == expected.G && glyph.B == expected.B", ink);
        });
        Test("固定标题栏：外壳统一同步账号和点击区，首页没有第二个隐藏入口", () =>
        {
            var sidebar = Source("Views/ShellPage.Sidebar.cs");
            Assert.Contains("AccountCluster.Visibility = Chrome.Visibility == Visibility.Visible && AccountButton.Visibility == Visibility.Visible", sidebar);
            Assert.Contains("TitleBarBackground.Visibility = shown ? Visibility.Visible : Visibility.Collapsed", sidebar);
            Assert.Contains("ApplySidebarLayout();", sidebar);
            Assert.Contains("ReportTitleBarHoles();", sidebar);
            Assert.DoesNotContain("SyncHomeHeaderChrome", sidebar);
            Assert.DoesNotContain("RefreshHomeHeader", Source("Views/HomePage.xaml.cs"));
        });

        Test("固定标题栏：唯一侧栏同色背景为全宽 48 DIP，不拦截输入", () =>
        {
            var xaml = XDocument.Load(Path.Combine(Root(), "src/Momoka.Shell/Views/ShellPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            Assert.False(xaml.Descendants().Any(node => node.Attribute(x + "Name")?.Value == "HomeHeaderBackground"));
            var background = xaml.Descendants().Single(node => node.Attribute(x + "Name")?.Value == "TitleBarBackground");
            Assert.Equal("Chrome", background.Parent?.Attribute(x + "Name")?.Value);
            Assert.Equal("48", background.Attribute("Height")?.Value);
            Assert.Equal("{ThemeResource EgSidebarBrush}", background.Attribute("Background")?.Value);
            Assert.Equal("False", background.Attribute("IsHitTestVisible")?.Value);
            Assert.Equal("Collapsed", background.Attribute("Visibility")?.Value);
            Assert.True(background.Attribute("Margin") is null && background.Attribute("Width") is null);
            Assert.True(background.ElementsBeforeSelf().All(node => node.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal)));
        });

        Test("固定标题栏：订阅、恢复完成、焦点与离页清理都接到当前页面", () =>
        {
            var page = Source("Views/HomePage.xaml.cs");
            Assert.Contains("Scroller.ViewChanged += OnHeaderViewChanged", page);
            Assert.Contains("Scroller.ScrollCompleted += OnHeaderScrollCompleted", page);
            var release = page[page.IndexOf("public void Release()", StringComparison.Ordinal)..];
            Assert.Contains("StopHeaderScrollRestore();", release);
            Assert.Contains("_actions?.SetTitleStrip(TitleStrip.Plain)", release);
            var header = Source("Views/HomePage.Header.cs");
            Assert.Contains("if (_released) return", header);
            Assert.Contains("args.CorrelationId != _headerRestoreCorrelation", header);
            Assert.Contains("_headerRestoreTarget is null || args.CorrelationId", header);
            Assert.DoesNotContain("_reflowingHeader", header);
            Assert.Contains("homePage.FocusHeaderScroll();", Source("Views/ShellPage.xaml.cs"));
            Assert.Contains("FocusHeaderScroll();", Source("Views/HomePage.Removal.cs"));
            Assert.Contains("Scroller.IsTabStop = true", header);
            Assert.Contains("finally { Scroller.IsTabStop = tabStop; }", header);
        });

        Test("固定标题栏：仅播放接管时释放系统三键并保留顶部输入", () =>
        {
            var window = Source("Windowing/HostWindow.cs");
            Assert.DoesNotContain("BrowseTitleBarHidden", window);
            Assert.DoesNotContain("_browseTitleBarHidden", window);
            Assert.Equal(2, window.Split("titleBar.PreferredHeightOption = _playbackTitleBar").Length - 1);
            Assert.Contains("var dragRight = Math.Max(0, width - systemInset)", window);
            Assert.Contains("var holes = _playbackTitleBar ? []", window);
            Assert.Contains("var (minimise, maximise, close) = _playbackTitleBar", window);
            Assert.Contains("_playbackTitleBar ? [strip] : holes", window);
            Assert.Contains("_playbackTitleBar ? [Empty] : CaptionAround(holes, dragRight, height)", window);
            var shell = Source("Views/ShellPage.xaml.cs");
            Assert.Contains("if (Starting)", shell);
            Assert.DoesNotContain("_homeHeaderHidden", shell);
            Assert.Contains("_window.SetTitleBarHoles()", shell);
        });
    }

    private static string Source(string file) => File.ReadAllText(Path.Combine(Root(), "src/Momoka.Shell", file));

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("本树源码缺失");
    }
}
