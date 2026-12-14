using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ConnectedProbeSourceTests
{
    internal static void Register()
    {
        Test("海报关联动画：转场两端都移动带同一圆角的封面层", () =>
        {
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var (path, name) in new[]
            {
                ("src/Momoka.Shell/Views/PosterCard.xaml", "Poster"),
                ("src/Momoka.Shell/Views/DetailPage.xaml", "PosterImage")
            })
            {
                var page = XDocument.Load(Path.Combine(RepositoryRoot(), path));
                var image = page.Descendants().Single(element => (string?)element.Attribute(x + "Name") == name);
                var surface = image.Parent;
                Assert.NotNull(surface);
                Assert.Equal("Border", surface!.Name.LocalName);
                Assert.Equal("PosterSurface", (string?)surface.Attribute(x + "Name"));
                Assert.Equal("{StaticResource EgPosterCornerRadius}", (string?)surface.Attribute("CornerRadius"), name);
                // 平台只给「有圆角且有孩子」的元素建圆角裁剪层；这一层只装这张图，才不会把别的角标一起截进飞行。
                Assert.Equal(1, surface.Elements().Count(), name);
            }
            // 五处原生端点（前进准备、抢跑、Loaded 启动、返回准备、返回启动）都交给圆角表面，不交裸 Image。
            var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "Views", "CardDetailTransition.cs"));
            Assert.Contains("source.ConnectedPosterSurface);", source);
            Assert.Contains("page.ConnectedPosterSurface);", source);
            Assert.Equal(2, source.Split("TryStart(target.ConnectedPosterSurface)").Length - 1);
            Assert.Contains("TryStart(source.ConnectedPosterSurface)", source);
            Assert.DoesNotContain("source.ConnectedPoster);", source);
            Assert.DoesNotContain("page.ConnectedPoster);", source);
            Assert.DoesNotContain("TryStart(target.ConnectedPoster)", source);
            Assert.DoesNotContain("TryStart(source.ConnectedPoster)", source);
        });
        Test("悬停标题原生补验：真实预览点击与生产媒体库交接，不绕Prepare或Frame导航", () =>
        {
            var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.PreviewHeading.cs"));
            Assert.Contains("frame.Navigate(typeof(LibraryPage)", source);
            Assert.Contains("source.ShowPreviewForShot()", source);
            Assert.Contains("CaptureHeading(popup.HorizontalOffset, popup.VerticalOffset", source);
            Assert.Contains("source!.TakePreviewHeading() is null", source);
            Assert.Contains("fixture.Actions.CaptureOpen = opened =>", source);
            Assert.Contains("frame.Navigate(typeof(DetailPage)", source);
            Assert.Contains("new ButtonAutomationPeer(Get<Button>(preview, \"DetailsButton\"))", source);
            Assert.DoesNotContain("PreviewHeadingTransition.Prepare(", source);
            Assert.DoesNotContain("BeginPreviewHeadingMotion(", source);
            Assert.Contains("board.SeekAlignedToLastTick(TimeSpan.Zero)", source);
            Assert.Contains("TimeSpan.FromMilliseconds(160)", source);
            Assert.Equal(3, source.Split("RequireHeadingSettled(title, plate)").Length - 1);
            Assert.Contains("CheckHeadingRestState();", source);
            Assert.Contains("Require(HeadingAtRest(title)", source);
            Assert.Contains("Require(HeadingAtRest(plate)", source);
            Assert.Contains("element.Opacity == 1", source);
            Assert.Contains("element.ReadLocalValue(UIElement.RenderTransformProperty) is null", source);
            Assert.Contains("element.RenderTransform is null or MatrixTransform { Matrix.IsIdentity: true }", source);
            Assert.Contains("HomeMotion.ApplyPreference(false)", source);
            Assert.Contains("fixture.Actions.Plays == 0", source);
            Assert.Contains("preview-heading-navigation-failed.json", source);
            // 匿名对象的成员各占一行（editorconfig 的默认换行规则，dotnet format whitespace 会改），
            // 所以这里先把空白压平再核对两个字段的取值来源，不把排版当成契约的一部分。
            var flattened = System.Text.RegularExpressions.Regex.Replace(source, @"\s+", " ");
            Assert.Contains("openedBefore = opened, openedAfter = fixture.Actions.Opened", flattened);
            Assert.Contains("targetRoot = target?.XamlRoot is not null", source);
            Assert.Contains("phase = \"after-navigate\"", source);
            Assert.Contains("phase = \"freeze\"", source);
            Assert.Contains("throw new TimeoutException", source);
            var inspect = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.Inspect.cs"));
            Assert.Contains("\"InspectPreviewHeadingMotion\"", inspect);
        });
        Test("性能检查台：定向入口运行原详情滚动与长剧用例并保留截止", () =>
        {
            var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.Inspect.cs"));
            Assert.Contains("AddCheck(\"InspectDetailScrollPerformance\", \"详情竖滚帧节奏\", PerformanceDetailScrollAsync, ShellProbeSections.Performance, timeoutSeconds: 60);", source);
            Assert.Contains("AddCheck(\"InspectLongSeries\", \"长剧季跳与首尾焦点\", PerformanceLongSeriesAsync, ShellProbeSections.Performance, timeoutSeconds: 90);", source);
        });
        Test("长剧焦点探针：先等同一货架真实Loaded，失败保留活动与来源读数", () =>
        {
            var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.LongSeries.cs"));
            var ready = source.IndexOf("await UntilAsync(() => ReferenceEquals(Get<ShelfStrip>(series, \"EpisodeStrip\"), strip)", StringComparison.Ordinal);
            var invoke = source.IndexOf("Call(strip, \"FocusItem\", index)", ready, StringComparison.Ordinal);
            Assert.True(ready >= 0 && invoke > ready);
            Assert.Contains("strip.IsLoaded && strip.XamlRoot is not null && Get<bool>(strip, \"_live\")", source);
            foreach (var field in new[] { "stripLive =", "stripLoaded =", "stripParent =", "sameStrip =", "sourceCount =" }) Assert.Contains(field, source);
            Assert.Contains("FocusedLongIndex(series, repeater) == index", source);
            Assert.DoesNotContain("Call(strip, \"OnLoaded\"", source);
            Assert.DoesNotContain("Field(strip, \"_live\"", source);
        });
        Test("关联原生探针：现有XAML媒体库页正式导航并恢复原Page和原海报", () =>
        {
            var path = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.ConnectedAnimation.cs");
            var source = File.ReadAllText(path);
            Assert.Contains("frame.Navigate(typeof(LibraryPage), request", source);
            Assert.Contains("Descendants(wall).OfType<PosterCard>()", source);
            Assert.Contains("ReferenceEquals(frame.Content, sourcePage)", source);
            Assert.Contains("ReferenceEquals(poster, source)", source);
            Assert.Contains("frame.GoBack(new SuppressNavigationTransitionInfo())", source);
            Assert.Contains("receipt.Started && receipt.Completed", source);
            Assert.Contains("forward-artwork-changed", source);
            Assert.Contains("missing-return-source", source);
            Assert.Contains("fixture.Actions.Plays == 0", source);
            var evidence = source.IndexOf("await WritePerformanceEvidenceAsync(\"card-detail-connected.json\"", StringComparison.Ordinal);
            var screen = source.IndexOf("await SaveProbeScreenAsync(\"card-detail-connected-forward-screen.png\")", StringComparison.Ordinal);
            Assert.True(evidence >= 0 && screen > evidence, "原生回执应先落盘，再用临时置顶且还原的实屏截图路径");
            Assert.False(source.Contains("CompositionPlaybackProbe.SaveScreenAsync", StringComparison.Ordinal), "不能绕过统一截图路径的遮挡准备和还原");
            Assert.False(source.Contains("CardDetailConnectedSourcePage", StringComparison.Ordinal), "不能用未具XAML元数据的自定义Page激活");
            Assert.False(source.Contains("frame.Content = sourcePage", StringComparison.Ordinal), "直接替换Content不能证明GoBack");
        });
        Test("主页关联原生检查：生产竖海报Click经过真实Shell并保留启动回执", () =>
        {
            var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.ConnectedAnimation.cs"));
            Assert.Contains("await HomeCardDetailConnectedAnimationAsync()", source);
            Assert.Contains("var shell = DiscoveryShell(fixture)", source);
            Assert.Contains("fixture.Actions.CaptureOpen = shell.OpenItem", source);
            Assert.Contains("var frame = shell.Pages", source);
            Assert.Contains("frame.Navigate(typeof(HomePage)", source);
            Assert.Contains("new ButtonAutomationPeer(button!)", source);
            Assert.Contains("frame.Navigating += Navigating", source);
            Assert.Contains("CardDetailTransition.Observe(frame, receipts.Add)", source);
            Assert.Contains("home-card-detail-connected.json", source);
            Assert.Contains("fixture.Actions.Opened == 1 && fixture.Actions.Plays == 0", source);
            // 飞行中途的圆角判读：直边是红、角点不红；任何一帧直角都拒绝，且至少一帧中途帧判读过。
            Assert.Contains("Marker(pixels, left + 1, top + 1) || Marker(pixels, left + 1, bottom - 1)", source);
            Assert.Contains("Require(!markerBounds.Any(bounds => bounds.Square), \"封面飞行中途四角变直", source);
            Assert.Contains("中间帧全部为同一旧帧，BitBlt 无法采到 DWM 合成中间帧", source);
            Assert.Contains("\"BitBlt 未采到可判读圆角的飞行中间帧；飞行由目标封面矩形采样证明，圆角中途保持未验证\"", source);
        });
        Test("悬浮卡片原生探针：核对真实客户区与页面宽，拒绝VM目标宽冒充视口", () =>
        {
            var path = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.DetailStickyHeader.cs");
            var source = File.ReadAllText(path);
            var resize = source.IndexOf("await ResizeResponsiveAsync(page, width, 800);", StringComparison.Ordinal);
            var actual = source.IndexOf("Math.Abs(page.ActualWidth - width) < 1", resize, StringComparison.Ordinal);
            var capture = source.IndexOf("await SaveProbeScreenAsync", actual, StringComparison.Ordinal);
            Assert.True(resize >= 0 && actual > resize && capture > actual);
            Assert.Contains("_window!.ClientSize.Width / _root.XamlRoot.RasterizationScale - width", source);
            Assert.Contains("ClientWidth = _window!.ClientSize.Width / _root.XamlRoot.RasterizationScale", source);
            Assert.Contains("PageWidth = page.ActualWidth", source);
        });
    }

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "Momoka.sln"))) return folder.FullName;
        throw new AssertionException("未找到当前测试工作树");
    }
}
