using System.Xml.Linq;
using Momoka.Infrastructure;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ConnectedProbeSourceTests
{
    internal static void Register()
    {
        Test("首页 MP 库卡窄窗只能保证目标卡完整，定位末张会裁掉电影卡", () =>
        {
            const int cardWidth = CardSize.LibraryWidth, pitch = cardWidth + 18, movie = 2, series = 3;
            foreach (var viewport in new[] { 386, 660, 960 })
            {
                var extent = series * pitch + cardWidth;
                var scrollable = Math.Max(0, extent - viewport);
                var left = movie * pitch - CardStrip.OffsetFor(movie, pitch, viewport, scrollable);
                Assert.True(left >= 0 && left + cardWidth <= viewport);
                if (viewport == 386)
                    Assert.Equal(-48d, movie * pitch - CardStrip.OffsetFor(series, pitch, viewport, scrollable));
            }
        });
        Test("首页 MP 探针定位待打开的电影卡，滚动到位后核对完整边界再截图", () =>
        {
            var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.HomeMoviePilotLibrary.cs"));
            var last = source.IndexOf("strip.FocusOn(home.ViewModel.LibraryShelf!.Cards.Count - 1)", StringComparison.Ordinal);
            var fits = source.IndexOf("var fitsPair = scroll.ViewportWidth + 1 >= navigation.Sum(item => item.CardWidth) + strip.ItemSpacing;", StringComparison.Ordinal);
            var focus = source.IndexOf("strip.FocusOn(movieIndex);", StringComparison.Ordinal);
            var settled = source.IndexOf("scroll.State == ScrollingInteractionState.Idle", focus, StringComparison.Ordinal);
            var bounds = source.IndexOf("CheckEntry(card);", StringComparison.Ordinal);
            var capture = source.IndexOf("mp-library-{placement}-{width}-screen.png", StringComparison.Ordinal);
            Assert.True(last >= 0 && fits > last && focus > fits && settled > focus && bounds > settled && capture > bounds);
            Assert.Contains("if (!fitsPair && ReferenceEquals(entry, card)) continue;", source[fits..focus]);
            Assert.Contains("CheckEntry(entry);", source[fits..focus]);
            Assert.Contains("var movieIndex = home.ViewModel.LibraryShelf!.Cards.IndexOf(card);", source);
            Assert.Contains("Math.Abs(scroll.HorizontalOffset - strip.Requested) < 1", source[settled..bounds]);
            Assert.Contains("rect.Left >= -1 && rect.Right <= strip.ActualWidth + 1", source);
            Assert.Contains("new[] { 1280, 760 }", source);
            Assert.Contains("Math.Min(660, Get<HomeBanner>", source);
        });
        Test("人物转场探针保留失败回执，早退不能替代实际启动和唯一完成", () =>
        {
            var probe = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.Person.cs"));
            var terminal = probe.IndexOf("await UntilAsync(() => receipts.Any(receipt => receipt.Terminal)", StringComparison.Ordinal);
            var started = probe.IndexOf("Require(receipts.Any(receipt => receipt.Started && !receipt.Terminal)", StringComparison.Ordinal);
            var complete = probe.IndexOf("receipts.Count(receipt => receipt.Terminal) == 1 && receipts.Any(receipt => receipt.Completed)", StringComparison.Ordinal);
            var failure = probe.IndexOf("person-transition-failure.json", StringComparison.Ordinal);
            var cleanup = probe.LastIndexOf("PersonTransition.Cancel(frame)", StringComparison.Ordinal);
            Assert.True(terminal >= 0 && started > terminal && complete > started && failure > complete && cleanup > failure);
            foreach (var field in new[] { "receipts,", "adopted =", "imageLoaded =", "showing =", "throw;" })
                Assert.Contains(field, probe[failure..cleanup]);
        });
        Test("音乐音量静音前后用打开的同一原生浮层实屏，失焦或图形不一致不能留作通过证据", () =>
        {
            var probe = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.MusicModes.cs"));
            var before = probe.IndexOf("await CapturePanelAsync(muted: false);", StringComparison.Ordinal);
            var press = probe.IndexOf("Invoke(mute);", StringComparison.Ordinal);
            var after = probe.IndexOf("await CapturePanelAsync(muted: true);", StringComparison.Ordinal);
            Assert.True(before >= 0 && press > before && after > press);
            var open = probe.IndexOf("var popup = PopupContaining(panel);", StringComparison.Ordinal);
            var capture = probe.IndexOf("await SaveProbeScreenAsync($\"music-volume-{name}{step}-screen.png\", popup);", StringComparison.Ordinal);
            var verify = probe.IndexOf("Require(Current() && ReferenceEquals(PopupContaining(panel).Single(), popup[0])", StringComparison.Ordinal);
            Assert.True(open > after && capture > open && verify > capture);
            foreach (var guard in new[] { "popup[0].IsOpen", "button.Flyout.IsOpen", "panel.IsLoaded", "vm.Muted == muted",
                "muteGlyph.IsAlternate == muted", "volumeGlyph.IsAlternate == muted", "Require(Current()," })
                Assert.Contains(guard, probe[open..capture]);
            Assert.DoesNotContain("SaveSettledFrameAsync(content, $\"music-volume-", probe);
        });
        Test("首页返回正对照先结束旧批次再入场，同时检验真时钟与返回后的稳定画面", () =>
        {
            foreach (var name in new[] { "PlaybackReturn", "HomeReturn" })
            {
                var probe = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", $"ShellNavigationProbe.{name}.cs"));
                var stop = probe.IndexOf("HomeMotion.StopEnter(repeater);", StringComparison.Ordinal);
                var enter = probe.IndexOf("HomeMotion.Enter(home, repeater,", StringComparison.Ordinal);
                var active = probe.IndexOf("HomeMotion.CurrentBoard(target)", StringComparison.Ordinal);
                var settled = probe.IndexOf("AssertShelvesSettled(repeater)", StringComparison.Ordinal);
                Assert.True(stop >= 0 && enter > stop && active > enter && settled > active);
            }
        });
        Test("播放返回正对照先确认主页仍在树上，失败保留具体前件", () =>
        {
            var probe = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.PlaybackReturn.cs"));
            var record = probe.IndexOf("RecordHomeReturnPrerequisites(\"playback-before-entrance\"", StringComparison.Ordinal);
            var attached = probe.IndexOf("Require(ReferenceEquals(frame.Content, home) && home.XamlRoot is not null && home.IsLoaded,", StringComparison.Ordinal);
            var enter = probe.IndexOf("HomeMotion.Enter(home, repeater,", StringComparison.Ordinal);
            Assert.True(record >= 0 && attached > record && enter > attached);
            Assert.Contains("主页在入场正对照前离树：", probe[attached..enter]);
            Assert.Contains("RecordHomeReturnPrerequisites(\"playback-after-entrance\"", probe[enter..]);
        });
        Test("导航返回先等原生和页面尺寸落定，再切自动档且保留原阈值断言", () =>
        {
            var probe = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.HomeReturn.cs"));
            var resize = probe.IndexOf("await LayoutAtClientSizeAsync(home, width, requestedHeight);", StringComparison.Ordinal);
            var wait = probe.IndexOf("await UntilAsync(() =>", resize, StringComparison.Ordinal);
            var auto = probe.IndexOf("fixture.Settings.Ui.HomeLibraryPlacement = HomeLibraryPlacement.Auto;", wait, StringComparison.Ordinal);
            var threshold = probe.IndexOf("Require(!home.ViewModel.LibraryOnBanner && scroller.ActualHeight > line,", auto, StringComparison.Ordinal);
            Assert.True(resize >= 0 && wait > resize && auto > wait && threshold > auto);
            foreach (var guard in new[] { "GetClientRect(_window!.Handle, out var client)",
                "Math.Abs(client.Width - Math.Round(width * scale)) <= 1",
                "Math.Abs(client.Height - Math.Round(requestedHeight * scale)) <= 1",
                "Math.Abs(_root.ActualHeight - requestedHeight) < 1",
                "Math.Abs(scroller.ActualHeight - requestedScrollerHeight) < 1" })
                Assert.Contains(guard, probe[wait..auto]);
            Assert.Contains("RecordHomeReturnPrerequisites(\"navigation-resize-failed\"", probe[wait..auto]);
            Assert.Contains("File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, \"home-return-prerequisites.txt\"),", probe);
            foreach (var reading in new[] { "frame.Content?.GetType().Name", "ReferenceEquals(frame.Content, home)",
                "home.XamlRoot is not null", "home.IsLoaded", "client.Width", "client.Height",
                "_root.ActualWidth", "_root.ActualHeight", "scroller.ActualHeight",
                "Get<long>(home, \"_foldPlacedAt\")", "ShelfTargets(repeater).Count()" })
                Assert.Contains(reading, probe);
        });
        Test("Plex 先等实际卡片加载，再独立断言初始状态并点击已看", () =>
        {
            var probe = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.PlexState.cs"));
            var loaded = probe.IndexOf("await UntilAsync(() => poster.IsLoaded && poster.ActualWidth > 0 && poster.ActualHeight > 0);", StringComparison.Ordinal);
            var state = probe.IndexOf("Require(card.Watched == !played,", StringComparison.Ordinal);
            var layer = probe.IndexOf("poster.EnsureActionLayer();", StringComparison.Ordinal);
            var click = probe.IndexOf("Call(poster, \"OnWatchedClicked\"", StringComparison.Ordinal);
            Assert.True(loaded >= 0 && state > loaded && layer > state && click > layer);
        });
        Test("分区先量连续切库和原生过渡，避免先前大量实窗和截图干扰采样", () =>
        {
            var probe = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.cs"));
            var motion = probe.IndexOf("motionOnly.Contains(ShellProbeSections.Motion)", StringComparison.Ordinal);
            var performance = probe.IndexOf("PerformanceSidebarLibraryNavigationAsync, 30, section: ShellProbeSections.Performance", StringComparison.Ordinal);
            Assert.True(motion >= 0 && performance > motion);
            var group = probe[motion..probe.IndexOf("return;", motion, StringComparison.Ordinal)];
            Assert.Equal(10, group.Split("await CaseAsync(").Length - 1);
            Assert.Contains("ShelfMotionAsync, 60, ShellProbeSections.Motion", group);
            Assert.Contains("FormStepMotionAsync, 60, ShellProbeSections.Motion", group);
            Assert.Contains("HistoryButtonsMotionAsync, 60, ShellProbeSections.Motion", group);
            Assert.Contains("HomeInteractionMotionAsync, 90, ShellProbeSections.Motion", group.Split("await CaseAsync(")[^1]);
            Assert.Contains("MotionPageTransitionsAsync, 90, ShellProbeSections.Motion", group.Split("await CaseAsync(")[1]);
            var combined = probe[probe.IndexOf("if (SearchPreviewRequested)", motion, StringComparison.Ordinal)..];
            var firstMicro = combined.IndexOf("SearchMotionAsync, 60,", StringComparison.Ordinal);
            var entrance = combined.IndexOf("MotionPageTransitionsAsync, 90,", StringComparison.Ordinal);
            var poster = combined.IndexOf("CardDetailConnectedAnimationAsync, 120,", StringComparison.Ordinal);
            Assert.True(entrance >= 0 && poster > entrance && firstMicro > poster);
            foreach (var check in new[] { "MotionPageTransitionsAsync", "CardDetailConnectedAnimationAsync", "ShelfMotionAsync",
                "FormStepMotionAsync", "HistoryButtonsMotionAsync", "HomeInteractionMotionAsync" })
                Assert.Equal(1, combined.Split(check + ",").Length - 1);
            Assert.True(performance < probe.IndexOf("PerformanceDeepLibraryReturnAsync, 90,", StringComparison.Ordinal));
            Assert.Equal(13, probe.Split("section: ShellProbeSections.Performance").Length - 1);
        });
        Test("详情艺术图使用商店图层，重入从当前页面排版，保留第三列留白", () =>
        {
            var root = RepositoryRoot();
            var views = Path.Combine(root, "src", "Momoka.Shell", "Views");
            var shell = File.ReadAllText(Path.Combine(views, "ShellPage.xaml.cs"));
            var page = File.ReadAllText(Path.Combine(views, "DetailPage.xaml.cs"));
            var layout = XDocument.Load(Path.Combine(views, "DetailPage.xaml"));
            var names = layout.Descendants().SelectMany(element => element.Attributes())
                .Where(attr => attr.Name.LocalName == "Name").ToDictionary(attr => attr.Value, attr => attr.Parent!);
            var scope = shell[shell.IndexOf("ContentFrame.Navigated +=", StringComparison.Ordinal)..];
            Assert.Contains("if (ContentFrame.Content is DetailPage detail) detail.SettleShowcase();", scope);
            Assert.DoesNotContain("GeometryChanged", page);
            Assert.DoesNotContain("HostWindow", page);
            Assert.Equal("Auto,*,Auto", names["HeroContent"].Attribute("ColumnDefinitions")?.Value);
            Assert.Equal("0,2,0,0", names["OverviewPanel"].Attribute("Padding")?.Value);
            Assert.Equal("10", names["BodySheet"].Attribute("Spacing")?.Value);
            Assert.Equal(5, layout.Descendants().Count(item => item.Attribute("ShowLines")?.Value == "True"));
            Assert.True(names.ContainsKey("StoreArt") && !names.ContainsKey("CornerArt"));
            var architecture = File.ReadAllText(Path.Combine(root, "docs", "架构总览.md"));
            Assert.Contains("右上角艺术图由 [StoreArt]", architecture);
            Assert.Contains("头部与内层网格都绑定 `HeroHeight`", architecture);
        });
        Test("详情类型更正后核对更多菜单、旧面板隐藏和单集紧凑断点", () =>
        {
            var probe = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.DetailShape.cs"));
            var widths = probe.IndexOf("foreach (var width in new[] { 1280, 760 })", StringComparison.Ordinal);
            var resize = probe.IndexOf("await ResizeResponsiveAsync(page, width, 900);", StringComparison.Ordinal);
            var binding = probe.IndexOf("hero.Visibility == page.ViewModel.ScrimVisibility", StringComparison.Ordinal);
            var breakpoint = probe.IndexOf("episode && width < DetailHero.CompactFloor", StringComparison.Ordinal);
            Assert.True(widths >= 0 && resize > widths && binding > resize && breakpoint > binding);
            Assert.Contains("hero.Visibility == Visibility.Visible", probe);
            Assert.Contains("page.FindName(\"HeroCardTop\") is null", probe);
            Assert.Contains("page.FindName(\"HeroCardBottom\") is null", probe);
            Assert.DoesNotContain("StoreContinueEntry", probe);
            Assert.Contains("await CheckDetailMenuAsync(page,", probe);
            Assert.Contains("detail-menu-{scenario}-{width}-screen.png", probe);
            Assert.Contains("detail-menu.txt", probe);
        });
        Test("性能探针校验清理前命中、迟到写回、原图复用及不放大时的实际参数", () =>
        {
            var shell = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell");
            var cache = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.HeroCache.cs"));
            var hit = cache.IndexOf("cache.TryGetPicture(oldTicket, pixels, 0, out var picture)", StringComparison.Ordinal);
            var clear = cache.IndexOf("await (Task)clear.Invoke", StringComparison.Ordinal);
            var late = cache.IndexOf("cache.RememberPicture(oldTicket, pixels, 0, picture)", StringComparison.Ordinal);
            var miss = cache.IndexOf("!cache.TryGetPicture(oldTicket, pixels, 0, out _)", StringComparison.Ordinal);
            Assert.True(hit >= 0 && clear > hit && late > clear && miss > late);
            var compactCache = string.Join(' ', cache.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            Assert.Contains("Require(ReferenceEquals(changed.ViewModel.HeroImage, picture) && ReferenceEquals(changed.ViewModel.BackdropPixels, pixels) && cache.Bytes == 0 && BackdropRequests() == requests,", compactCache);
            Assert.Contains("await LayoutAtClientSizeAsync(changed, width, 900);", cache);
            var sidebar = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.SidebarLibraryNavigation.cs"));
            Assert.Equal(4, sidebar.Split("Call(poster, \"AnimateCard\");").Length - 1);
            Assert.Contains("ReferenceEquals(first, feedback.Current)", sidebar);
            Assert.Contains("Math.Abs(hover.Opacity - middle) < .001", sidebar);
            Assert.Contains("main.RenderTransform is null or MatrixTransform { Matrix.IsIdentity: true }", sidebar);
            Assert.Contains("Math.Abs(shown.Width - main.ActualWidth) < 0.01", sidebar);
            Assert.Contains("Math.Abs(shown.Height - main.ActualHeight) < 0.01", sidebar);
            Assert.Contains("MeasurePlaceholdersAsync(\"宽矮\", 1280, 580)", sidebar);
            Assert.Contains("Math.Abs(_root.ActualWidth - width) < 1 && Math.Abs(_root.ActualHeight - height) < 1", sidebar);
        });
        Test("详情回收探针检查离树后计时器清空，重挂只接受新实例启动", () =>
        {
            var probe = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.Lifetime.cs"));
            var start = probe.IndexOf("var movie = await NavigateDetailAsync(", StringComparison.Ordinal);
            Assert.True(start >= 0);
            var end = probe.IndexOf("page = movie;", start, StringComparison.Ordinal);
            Assert.True(end > start);
            var visit = probe[start..end];
            Assert.DoesNotContain("movie.IsLoaded && timer.IsRunning", visit);
            var remove = visit.IndexOf("_root.Children.Remove(frame);", StringComparison.Ordinal);
            var add = visit.IndexOf("_root.Children.Add(frame);", StringComparison.Ordinal);
            Assert.True(remove >= 0 && add > remove);
            Assert.Contains("Require(timer.IsRunning,", visit[..remove]);
            Assert.Contains("!movie.IsLoaded && !timer.IsRunning", visit[remove..add]);
            Assert.Contains("Get<object?>(movie, \"_appearanceSystemTimer\") is null", visit[remove..add]);
            Assert.Contains("movie.IsLoaded && !timer.IsRunning", visit[add..]);
            Assert.Contains("(movie, \"_appearanceSystemTimer\") is { IsRunning: true } current", visit[add..]);
            Assert.Contains("!ReferenceEquals(timer, current)", visit[add..]);
        });
        Test("导航性能场景离树前释放缓存与双向历史，连续七次零缓存切库独立计时", () =>
        {
            var shell = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell");
            foreach (var (scene, method) in new[]
            {
                ("Performance", "NavigationTiming"), ("Performance", "SearchVisits"),
                ("DeepReturn", "DeepLibraryReturn"), ("LibraryCache", "LibraryCache")
            })
            {
                var probe = File.ReadAllText(Path.Combine(shell, $"ShellNavigationProbe.{scene}.cs"));
                var start = probe.IndexOf($"Task Performance{method}Async()", StringComparison.Ordinal);
                Assert.True(start >= 0, $"找不到性能场景 {method}");
                var removal = probe.IndexOf("_root.Children.Remove(frame);", start, StringComparison.Ordinal);
                Assert.True(removal >= 0, $"{method} 缺少 Frame 离树清理");
                var cleanup = probe.LastIndexOf("finally", removal, StringComparison.Ordinal);
                Assert.True(cleanup >= start, $"{method} 缺少 finally 清理");
                var teardown = probe[cleanup..removal];
                Assert.Contains("frame.CacheSize = 0;", teardown);
                Assert.Contains("frame.BackStack.Clear();", teardown);
                Assert.Contains("frame.ForwardStack.Clear();", teardown);
            }
            var sidebar = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.SidebarLibraryNavigation.cs"));
            Assert.Contains("shell.Pages.CacheSize = 0;", sidebar);
            Assert.Contains("visit < 7", sidebar);
            Assert.Contains("deadline.CancelAfter(TimeSpan.FromSeconds(3));", sidebar);
            Assert.DoesNotContain("GC.Collect(", sidebar);
        });
        Test("外壳离树释放标题主题订阅，首帧探针核对实际订阅数量", () =>
        {
            var shell = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell");
            var page = File.ReadAllText(Path.Combine(shell, "Views", "ShellPage.xaml.cs"));
            Assert.Contains("Unloaded += (_, _) => ThemeHost.Changed -= OnTitleThemeChanged;", page);
            var probe = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.BrowsePresentation.cs"));
            Assert.Contains("ShellThemeSubscriptions() == 1", probe);
            Assert.Contains("Call(shell, \"StopMoviePilotMonitoring\");", probe);
            Assert.Contains("shell.Unloaded += OnShellUnloaded;", probe);
            var subscribed = probe.IndexOf("shell.Unloaded += OnShellUnloaded;", StringComparison.Ordinal);
            var removed = probe.IndexOf("RemoveProbeShell(shell);", StringComparison.Ordinal);
            Assert.True(removed > subscribed && removed < probe.IndexOf("await unloaded.Task.WaitAsync", StringComparison.Ordinal));
            Assert.Contains("if (completed) await unloaded.Task.WaitAsync(TimeSpan.FromSeconds(3));", probe);
            Assert.Contains("finally { shell.Unloaded -= OnShellUnloaded; }", probe);
            Assert.Contains("!shell.IsLoaded && ShellThemeSubscriptions() == 0", probe);
        });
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
            var metrics = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.DetailScrollPerformance.cs"));
            Assert.Contains("slowFrameIntervalsMs = measured.Where(value => value > 33.4).ToArray()", metrics);
            Assert.Contains("sampledDurationMs = clock.Elapsed.TotalMilliseconds", metrics);
            Assert.Contains("if (scroll.VerticalOffset <= 0.5 && direction == 1) cycles++;", metrics);
            Assert.Contains("PerformanceProbeRules.Travel(offsets, 300, target, finalOffset)", metrics);
            Assert.Contains("using var resources = new ScrollProbeResources();", metrics);
            Assert.Contains("CompositionTarget.Rendering -= OnRendering;", metrics);
            Assert.Contains("Require(evidence.frameP95Ms < 40,", metrics);
        });
        Test("长剧计时探针在重新读取前停止并关闭文件写入", () =>
        {
            var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.LongSeries.cs"));
            var stop = source.IndexOf("NavigationTiming.Stop();", StringComparison.Ordinal);
            var flush = source.IndexOf("sink.Flush();", stop, StringComparison.Ordinal);
            var dispose = source.IndexOf("sink.Dispose();", flush, StringComparison.Ordinal);
            var read = source.IndexOf("File.ReadAllLines(timingPath)", dispose, StringComparison.Ordinal);
            Assert.True(stop >= 0 && flush > stop && dispose > flush && read > dispose,
                "必须先停止计时、刷新并关闭写入句柄，再打开文件检查运行回执");
        });
        Test("长季导航在布局提交期间观察两帧且保留等待上限", () =>
        {
            var root = RepositoryRoot();
            var source = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "ShellNavigationProbe.LongSeries.cs"));
            var enter = source.IndexOf("async Task<DetailPage> Enter(EmbyItem item)", StringComparison.Ordinal);
            Assert.True(enter >= 0, "缺少长季导航入口");
            var resize = source.IndexOf("phase = $\"enter-long-season-{width}\";", StringComparison.Ordinal);
            var host = source.IndexOf("await UntilAsync(() => Math.Abs(frame.ActualWidth - width) < 1", StringComparison.Ordinal);
            var season = source.IndexOf("var seasonPage = await Enter(longSeason);", StringComparison.Ordinal);
            Assert.True(resize >= 0 && host > resize && season > host, "长季导航前先等真实宿主宽高就绪");
            var ready = source.IndexOf("await UntilAsync(() => page.IsReady);", enter, StringComparison.Ordinal);
            Assert.True(ready > enter, "导航必须先等真实页面就绪");
            var subscribe = source.IndexOf("var frameWait = WaitForDiagnosticsFrameAsync();", ready, StringComparison.Ordinal);
            Assert.True(subscribe > ready, "页面就绪后必须开始观察实际渲染帧");
            var layout = source.IndexOf("await Task.WhenAll(frameWait, LayoutAsync(page));", subscribe, StringComparison.Ordinal);
            Assert.True(layout > subscribe, "先订阅渲染，布局和两帧观察都须完成");
            var elapsed = source.IndexOf("layoutAndFrameWaitMs = Stopwatch.GetElapsedTime(layoutFrameStarted).TotalMilliseconds", layout, StringComparison.Ordinal);
            var capture = source.IndexOf("await SaveProbeScreenAsync(", layout, StringComparison.Ordinal);
            Assert.True(elapsed > layout && capture > elapsed, "等待时长不能包含失败截图耗时");
            var diagnostics = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "ShellNavigationProbe.Diagnostics.cs"));
            Assert.Contains("frames >= 2", diagnostics);
            // 两帧等待只用于画面落定；整机被外部任务占满时单帧可超一秒，上限放到 8 秒仍能识别卡死的界面线程。
            Assert.Contains("ready.Task.WaitAsync(TimeSpan.FromSeconds(8))", diagnostics);
        });
        Test("飞牛匹配关闭探针等待可见状态并保存失败画面", () =>
        {
            var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.Performance.cs"));
            var opened = source.IndexOf("await opened.Task.WaitAsync(TimeSpan.FromSeconds(3));", StringComparison.Ordinal);
            Assert.True(opened >= 0, "关闭探针必须先确认对话框已打开");
            var prepare = source.IndexOf("private async Task PerformanceMatchCloseAsync()", StringComparison.Ordinal);
            var host = source.IndexOf("await WaitForDiagnosticsFrameAsync();", prepare, StringComparison.Ordinal);
            var show = source.IndexOf("shown = ShowPerformanceDialogAsync(dialog);", prepare, StringComparison.Ordinal);
            Assert.True(prepare >= 0 && host > prepare && host < show && show < opened, "等待上一页离树和宿主尺寸提交后再开窗");
            Assert.Contains("await reopened.Task.WaitAsync(TimeSpan.FromSeconds(3));", source);
            Assert.Contains("activeAtFailure = Get<bool>(dialog, \"_active\")", source);
            Assert.Contains("openedAtFailure = openTimes.Count", source);
            var layout = source.IndexOf("await LayoutAsync(dialog);", opened, StringComparison.Ordinal);
            var search = source.IndexOf("readA = (Task)Call(dialog, \"SearchAsync\")!", layout, StringComparison.Ordinal);
            var frame = source.IndexOf("await WaitForDiagnosticsFrameAsync();", search, StringComparison.Ordinal);
            var hide = source.IndexOf("dialog.Hide();", frame, StringComparison.Ordinal);
            Assert.True(layout > opened && search > layout && frame > search && hide > frame,
                "先呈现实际搜索忙碌状态，再验证关闭取消路径");
            Assert.Contains("performance-match-close-failure-screen.png", source);
            Assert.Contains("performance-match-close-failure.json", source);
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
            Assert.True(evidence >= 0 && screen > evidence, "原生回执应先落盘，再沿统一实屏截图路径检查画面归属");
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
            Assert.Contains("Direction: \"forward\", Started: true, Terminal: false", source);
            Assert.Contains("captureFlight = MotionScreenSampler.RunAsync(", source);
            Assert.Contains("markerBounds.Count >= 17", source);
            Assert.Contains("framePixels[middle].Frame.SaveAsync", source);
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
