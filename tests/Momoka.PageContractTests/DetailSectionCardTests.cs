using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class DetailSectionCardTests
{
    internal static void Register()
    {
        Test("详情等距探针按各分区实际描边量标题、货架和信息表，拒绝单侧错位", () =>
        {
            var shell = Path.Combine(FindRoot(), "src/Momoka.Shell");
            var source = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.DetailCoverGap.cs"));
            var styles = XDocument.Load(Path.Combine(shell, "Theme/Styles.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            Assert.Equal("1", styles.Descendants().Single(e => (string?)e.Attribute(x + "Key") == "EgCardBorderThickness").Value);
            Assert.Contains("await LayoutAtClientSizeAsync(shell, width, 900)", source);
            Assert.Contains("content.Left - border.Left - box.Left - 24) < 1", source);
            Assert.Contains("sheetRight - content.Right - border.Right - sheet.Padding.Right - 24) < 1", source);
            foreach (var pair in new[] { "bodyPanel, bodyHead", "bodyPanel, row", "infoPanel, infoTable", "episodePanel, head", "episodePanel, strip" })
                Assert.Contains($"Aligned({pair})", source);
            Assert.Contains("!Aligned(episodePanel, head)", source);
            Assert.Contains("Get<Grid>(shell, \"TrailBar\").Visibility == Visibility.Collapsed", source);
            Assert.Contains("rect.Top - origin.Top - DetailHero.StoreHeroInsetTop", source);
            Assert.Contains("!CoverAligned(Bounds(cover, shell))", source);
            var related = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.Subscriptions.cs"));
            var shelfEvidence = File.ReadAllText(Path.Combine(shell, "SubscriptionShelfProbeEvidence.cs"));
            Assert.Contains("var padding = content!.Padding;", related);
            Assert.Contains("var innerWidth = panel.ActualWidth - padding.Left - padding.Right;", related);
            Assert.Contains("Math.Abs(ViewportWidth - InnerWidth) <= 1", shelfEvidence);
            Assert.Contains("right >= ViewportWidth - 1", shelfEvidence);
        });
        Test("详情连续缩放逐步等目标宽高、两端等提交帧，保留双向全程和停止后稳定检查", () =>
        {
            var shell = Path.Combine(FindRoot(), "src/Momoka.Shell");
            var source = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.DetailResize.cs"));
            var suite = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.cs"));
            var stress = suite.IndexOf("DetailResizeAsync, 120,", StringComparison.Ordinal);
            Assert.True(stress >= 0 && stress < suite.IndexOf("LibraryWallResizeAsync, 30,", StringComparison.Ordinal));
            Assert.Contains("round < 2", source);
            Assert.Contains("step <= 64", source);
            var begin = source.IndexOf("using (BeginProbeResize())", StringComparison.Ordinal);
            var end = source.IndexOf("ShellSelfCheck.SystemButtons(_window)", StringComparison.Ordinal);
            Assert.True(begin >= 0 && begin < source.IndexOf("for (var round", StringComparison.Ordinal)
                && end > source.IndexOf("elapsed.Stop();", StringComparison.Ordinal));
            Assert.Contains("Interop.Native.WmEnterSizeMove", source);
            Assert.Contains("Interop.Native.WmExitSizeMove", source);
            Assert.Contains("Require(buttons.Ok", source);
            Assert.Contains("settle < 12", source);
            Assert.Contains("view.PageWidth < DetailHero.StoreWideFloor", source);
            Assert.Contains("view.PageWidth >= DetailHero.StoreWideFloor", source);
            Assert.Contains("Math.Abs(actual.Left - inset) < 1 && Math.Abs(actual.Right - inset) < 1", source);
            Assert.Contains("tail.SizeChanged +=", source);
            Assert.Contains("Measure() => new(changes, tail.ActualHeight,", source);
            Assert.Contains("children.Sum(child => child.DesiredSize.Height)", source);
            Assert.Contains("StoreDetailTailProbeEvidence.RequireStable(settled, Measure())", source);
            foreach (var probe in new[] { source, File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.DetailArtwork.cs")) })
                Assert.Contains("StoreDetailTailProbeEvidence.RequireSpacing(tail.Spacing, pickers.Padding.Top, pickers.Padding.Bottom)", probe);
            Assert.Contains("RequireDisabledStoreTail(page)", source);
            var page = XDocument.Load(Path.Combine(shell, "Views/DetailPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var tail = page.Descendants().Single(node => (string?)node.Attribute(x + "Name") == "TailContent");
            Assert.Null(tail.Attribute("SizeChanged"));
            Assert.Null(tail.Attribute("Margin"));
            Assert.Equal("{x:Bind ViewModel.TailInset, Mode=OneWay}", tail.Attribute("Padding")!.Value);
            Assert.Equal("{x:Bind ViewModel.TailSpacing, Mode=OneWay}", tail.Attribute("Spacing")!.Value);
            var resize = source.IndexOf("ResizeProbeClient(width, height, discardOldPixels: true);", StringComparison.Ordinal);
            var sync = source.IndexOf("_window.SynchronizeContentLayout();", StringComparison.Ordinal);
            var yield = source.IndexOf("if (step % 4 == 0", StringComparison.Ordinal);
            var check = source.IndexOf("Require(AtTarget()", StringComparison.Ordinal);
            var count = source.IndexOf("measured++;", StringComparison.Ordinal);
            Assert.True(resize >= 0 && sync > resize && yield > sync && check > yield && count > check);
            Assert.Contains("discardOldPixels ? Interop.Native.SwpNoCopyBits : 0", suite);
            Assert.Contains("attempt < 3 && Environment.TickCount64 - started < 3000", source);
            Assert.Contains("Math.Abs(client.Width / scale - width) < 1 && Math.Abs(client.Height / scale - height) < 1", source);
            Assert.Contains("_window.ClientSize", source);
            Assert.Contains("await Task.Yield();", source);
            var pending = source.IndexOf("page.LayoutUpdated += OnLayout;", StringComparison.Ordinal);
            Assert.True(pending > sync && pending < check);
            Assert.Contains("if (AtTarget()) ready.TrySetResult();", source[resize..check]);
            Assert.Contains("await ready.Task.WaitAsync(", source[pending..check]);
            Assert.Contains("finally { page.LayoutUpdated -= OnLayout; }", source[pending..check]);
            Assert.False(source[resize..check].Contains("Task.Delay(16)", StringComparison.Ordinal));
            Assert.Contains("AtTarget() && Environment.TickCount64 - started < 3000", source);
            Assert.Contains("if (step is 0 or 64) await WaitForDiagnosticsFrameAsync();", source);
            Assert.Contains("page.Release();", source);
            Assert.Contains("measured == 130 && narrowSeen && wideSeen", source);
            Assert.Contains("Math.Abs(page.ViewModel.PageWidth - width) < 1", source);
            Assert.Contains("Math.Abs(_root.ActualHeight - height) < 1", source);
        });
        Test("详情背景已退役：背景渐变探针只剩商店版式收起检查", () =>
        {
            var source = File.ReadAllText(Path.Combine(FindRoot(), "src/Momoka.Shell/ShellNavigationProbe.BackdropFade.cs"));
            Assert.DoesNotContain("EnableImmersive", source);
            Assert.DoesNotContain("BackdropFadeAsync", source);
            Assert.DoesNotContain("Showcase", source);
            Assert.Contains("Require(!Descendants(page).OfType<FrameworkElement>().Any", source);
            Assert.Contains("or \"BackdropFade\" or \"BackdropEdgeFade\" or \"BackdropShade\" or \"TitleWash\"", source);
            Assert.Contains("!NativePanelContrast && !page.StoreTrailer.CoversBackdrop", source);
            Assert.Contains("store.ActualHeight - page.ViewModel.StoreBackdropHeight", source);
            Assert.Contains("store.ActualWidth - page.ViewModel.StoreBackdropWidth", source);
        });
        Test("九张卡片用真实页面检查缩放、换色、对象身份、主题替换与失败恢复", () =>
        {
            var root = Path.Combine(FindRoot(), "src", "Momoka.Shell");
            var probe = File.ReadAllText(Path.Combine(root, "ShellNavigationProbe.DetailCards.cs"));
            var suite = File.ReadAllText(Path.Combine(root, "ShellNavigationProbe.cs"));
            Assert.Equal(2, suite.Split("DetailCardLifetimeAsync, 60, section: ShellProbeSections.DetailCards").Length - 1);
            Assert.Equal(2, suite.Split("StoreDetailCardsAsync, 90, section: ShellProbeSections.DetailCards, requiresPointer: true").Length - 1);
            Assert.Contains("await CheckAsync(page,", probe);
            Assert.Contains("await CheckAsync(mp,", probe);
            Assert.Contains("panels.SequenceEqual(names.Select", probe);
            Assert.Contains("items.SequenceEqual(panels.SelectMany", probe);
            Assert.Contains("contents.SequenceEqual(panels.SelectMany", probe);
            Assert.Contains("info.Visible = visible;", probe);
            Assert.Contains("ThemeHost.Apply(", probe);
            Assert.Contains("source.Background = new SolidColorBrush", probe);
            Assert.Contains("CheckFailure(owner, names);", probe);
            Assert.Contains("panel.Background = null;", probe);
            Assert.Contains("header.Padding = new Thickness(1);", probe);
            Assert.Contains("Require(requests() == before", probe);
            Assert.Contains("await SaveRenderAsync(owner,", probe);
            Assert.False(File.Exists(Path.Combine(root, "Views", "DetailSectionCard.cs")));
        });
        Test("商店卡片不改变普通标题的默认线条和首页单独隐藏通栏线的约定", () =>
        {
            var views = Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views");
            foreach (var file in new[] { "HomePage.xaml", "LibraryPage.xaml", "PersonPage.xaml",
                "MoviePilotSubscriptionPosterWallView.xaml", "MoviePilotSubscriptionsView.xaml" })
            {
                var heads = XDocument.Load(Path.Combine(views, file)).Descendants().Where(e => e.Name.LocalName == "ShelfHead").ToList();
                Assert.True(heads.Count > 0 && heads.All(head => head.Attribute("StoreCard") is null), file);
                if (file == "HomePage.xaml") Assert.Equal("False", heads.Single().Attribute("ShowRule")?.Value);
            }
            var source = File.ReadAllText(Path.Combine(views, "ShelfHead.xaml.cs"));
            Assert.Contains("new PropertyMetadata(false, OnStoreCardChanged)", source);
            Assert.Contains("new PropertyMetadata(true, OnShowRuleChanged)", source);
            Assert.Contains("ShowRule && !StoreCard", source);
            Assert.DoesNotContain("ShowLinesProperty", source);
        });
        foreach (var page in new[] { ("DetailPage.xaml", new[] { "EpisodePanel", "InfoPanel", "SeasonPanel", "CastPanel", "SimilarPanel" }),
            ("MoviePilotSubscriptionPage.xaml", new[] { "SeasonPanel", "PeoplePanel", "RecommendationsPanel", "SimilarPanel" }) })
            Test("商店详情卡：卡头与内容随同一分区隐藏和重排 " + page.Item1, () =>
            {
                var xml = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", page.Item1));
                XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
                foreach (var name in page.Item2)
                {
                    var panel = xml.Descendants().Single(element => (string?)element.Attribute(x + "Name") == name);
                    Assert.True(HasCardStructure(panel), name);
                    Assert.True(panel.Attribute("Visibility") is not null);
                    Assert.True(panel.Attribute("Padding") is null && panel.Attribute("Spacing") is null,
                        "外层留白只由卡片样式提供，避免写入后覆盖");
                    Assert.Equal("{StaticResource EgStoreDetailCardStyle}", panel.Attribute("Style")?.Value);
                    Assert.Equal("{x:Bind StoreCardMaterialSource.Background, Mode=OneWay}", panel.Attribute("Background")?.Value);
                    var header = panel.Elements().First();
                    var content = panel.Elements().Last();
                    var head = header.Elements().Single();
                    Assert.Equal("{StaticResource EgStoreDetailCardHeaderStyle}", header.Attribute("Style")?.Value);
                    Assert.Equal("{StaticResource EgStoreDetailCardContentStyle}", content.Attribute("Style")?.Value);
                    Assert.Equal("True", head.Attribute("StoreCard")?.Value);
                    Assert.Equal("Center", head.Attribute("VerticalAlignment")?.Value);
                    Assert.Null(head.Attribute("ShowLines"));
                    Assert.Equal(name == "SeasonPanel" && page.Item1 == "MoviePilotSubscriptionPage.xaml" ? "16" : null,
                        content.Attribute("Spacing")?.Value);
                    var movedHead = new XElement(panel);
                    movedHead.Elements().First().Remove();
                    Assert.False(HasCardStructure(movedHead), "反例：标题移出可隐藏根必须被拒绝");
                }
            });
        Test("商店详情卡：两页共用主题表面、标题分隔与内容样式", () =>
        {
            var xml = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Theme", "Styles.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var styles = xml.Root!.Elements().Where(element => element.Name.LocalName == "Style" && element.Attribute(x + "Key") is not null)
                .ToDictionary(element => (string)element.Attribute(x + "Key")!);
            Assert.Equal("{ThemeResource EgCardFillBrush}", Setter(styles["EgStoreDetailCardStyle"], "Background"));
            foreach (var key in new[] { "BorderThickness", "Padding", "Spacing" })
                Assert.Equal("0", Setter(styles["EgStoreDetailCardStyle"], key));
            Assert.Equal("10", Setter(styles["EgStoreDetailCardContentStyle"], "Spacing"));
            Assert.Equal("48", Setter(styles["EgStoreDetailCardHeaderStyle"], "MinHeight"));
            Assert.Equal("24,10", Setter(styles["EgStoreDetailCardHeaderStyle"], "Padding"));
            Assert.Equal("0,0,0,1", Setter(styles["EgStoreDetailCardHeaderStyle"], "BorderThickness"));
            Assert.Equal("{ThemeResource DividerStrokeColorDefaultBrush}", Setter(styles["EgStoreDetailCardHeaderStyle"], "BorderBrush"));
            Assert.Equal("24", Setter(styles["EgStoreDetailCardContentStyle"], "Padding"));
            var guide = File.ReadAllText(Path.Combine(FindRoot(), "docs", "前端一致性.md"));
            Assert.Contains("九个分区直接引用共享样式", guide);
            Assert.Contains("订阅季列表 Spacing 16", guide);
            Assert.DoesNotContain("`DetailSectionCard`", guide);
        });
    }

    private static bool HasCardStructure(XElement panel) => panel.Elements().Select(element => element.Name.LocalName)
        .SequenceEqual(new[] { "Border", "StackPanel" })
        && panel.Elements().First().Elements().SingleOrDefault()?.Name.LocalName == "ShelfHead"
        && !panel.Descendants().Any(element => element.Name.LocalName is "ScrollViewer" or "ScrollView");

    private static string? Setter(XElement style, string property) => style.Elements()
        .Single(element => (string?)element.Attribute("Property") == property).Attribute("Value")?.Value;

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("找不到当前工作树");
    }
}
