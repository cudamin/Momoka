using System.Text.Json;
using System.Xml.Linq;
using Momoka.Configuration;
using Momoka.MoviePilot;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 热门订阅（<c>subscribe/popular</c>）的离线测试：查询串逐项对着网页端
/// <c>SubscribePopularView.vue</c>（MoviePilot-Frontend 1da0317）的 <c>filterParams</c> 钉住，
/// 热度字段按 <c>media_info.popularity</c> 读。不读网络，传输层全是假的。
/// </summary>
internal static class MoviePilotPopularTests
{
    internal static void Register()
    {
        Test("热门订阅封面：流光跟随加载状态并位于封面按钮上方", () =>
        {
            var root = FindRoot();
            var view = XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Views/MoviePilotSubscriptionPopularView.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var template = view.Descendants().Single(element => (string?)element.Attribute(x + "Key") == "PopularCardTemplate");
            var shimmer = template.Descendants().Single(element => element.Name.LocalName == "Shimmer");
            var cover = template.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "OpenCard");
            Assert.True(ReferenceEquals(cover.Parent, shimmer.Parent), "流光必须留在同一张封面内");
            Assert.True(cover.ElementsAfterSelf().Contains(shimmer), "按钮底色不能盖住流光");
            Assert.Equal("{x:Bind ImagePending, Mode=OneWay}", (string?)shimmer.Attribute("IsActive"));
            Assert.Equal("{StaticResource EgPosterCornerRadius}", (string?)shimmer.Attribute("CornerRadius"));
            var guide = File.ReadAllText(Path.Combine(root, "docs/前端一致性.md"));
            Assert.Contains("热门订阅封面加载", guide);
            Assert.Contains("MoviePilotPosterCard.ImagePending", guide);
        });

        Test("MoviePilot 封面：热门加载与订阅库详情分区的关联范围保持可查", () =>
        {
            var root = FindRoot();
            var guide = File.ReadAllText(Path.Combine(root, "docs/前端一致性.md"));
            var motion = File.ReadAllText(Path.Combine(root, "docs/封面关联动画.md"));
            Assert.Contains("MoviePilotPosterTransition", guide);
            Assert.Contains("订阅库「详情」", motion);
            Assert.DoesNotContain("### 热门订阅进入 MoviePilot 详情", motion);
            Assert.Contains("MoviePilotPosterCard.ImagePending", motion);
            Assert.Contains("连接戳、媒体身份与封面地址", motion);
            Assert.Contains("本入口只接前进", motion);
            Assert.Contains("moviepilot", motion);
            var map = File.ReadAllText(Path.Combine(root, "docs/源码结构.md"));
            Assert.Contains("MoviePilotPosterTransition.cs", map);
            Assert.Contains("ConnectedMotionTicket.cs", map);
        });

        Test("订阅封面落位修复文档：同图契约代价与用户手验边界一致", () =>
        {
            var root = FindRoot();
            foreach (var relative in new[] { "docs/封面关联动画.md",
                ".claude/skills/momoka-verification/features/detail-view.md" })
            {
                var document = File.ReadAllText(Path.Combine(root, relative));
                foreach (var contract in new[] { "UseConnectedPoster", "首载正文和封面均为空",
                    "本次详情停留一直保留来源位图", "不取图、不解码、不替换", "保持来源解码尺寸", "封面更新需重新进入详情",
                    "本次未运行探针、Doctor 或 prove", "未实屏确认视觉根因与效果" })
                    Assert.Contains(contract, document);
            }
            var archive = Path.Combine(root, "docs/archive/progress/PROGRESS-2026-12.md");
            var progress = File.ReadAllText(File.Exists(archive) ? archive : Path.Combine(root, "PROGRESS.md"));
            var record = progress.Split("\n# ", StringSplitOptions.None).Single(section =>
                section.StartsWith("2026-12-30 电影订阅封面落位闪烁修复（用户手验待回传）", StringComparison.Ordinal));
            foreach (var boundary in new[] { "同地址关联封面保留同一位图", "同地址原地换图需重新进入详情",
                "本次未运行探针、Doctor 或 prove", "这些结果不代替原生动画与实屏验收" })
                Assert.Contains(boundary, record);
            var roles = File.ReadAllText(Path.Combine(root, "docs/前端一致性.md"));
            Assert.Contains("本次详情停留一直保留来源位图", roles);
            Assert.Contains("普通入口和背景图仍正常加载", roles);
            var page = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/Views/MoviePilotSubscriptionPage.xaml.cs"));
            Assert.Contains("MediaViewModel.HasConnectedPoster || MediaViewModel.Detail is null", page);
        });

        Test("热门订阅风格：列表打开后定位勾选行，只有点击才提交筛选", () =>
        {
            var view = XDocument.Load(Path.Combine(FindRoot(), "src/Momoka.Shell/Views/MoviePilotSubscriptionPopularView.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var menu = view.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "GenreMenu");
            var list = menu.Elements().Single(element => (string?)element.Attribute(x + "Name") == "GenreList");
            Assert.Equal("OnGenreMenuOpened", (string?)menu.Attribute("Opened"));
            var itemsPanel = list.Descendants().SingleOrDefault(element => element.Name.LocalName == "ItemsPanelTemplate");
            Assert.Equal("StackPanel", itemsPanel?.Elements().Single().Name.LocalName);
            Assert.Equal("None", (string?)list.Attribute("SelectionMode"));
            Assert.Equal("OnChoiceClick", (string?)list.Attribute("ItemClick"));
        });

        Test("热门订阅风格探针：勾选行可见后才取证，两次重开都保留截图", () =>
        {
            var probe = File.ReadAllText(Path.Combine(FindRoot(), "src/Momoka.Shell/ShellNavigationProbe.SubscriptionPopular.cs"));
            var ready = probe.IndexOf("await UntilAsync(CurrentChoiceVisible)", StringComparison.Ordinal);
            var capture = probe.LastIndexOf("await SaveProbeScreenAsync(screenshot, OpenMenuPopup())", StringComparison.Ordinal);
            var verify = probe.IndexOf("Require(CurrentChoiceVisible()", StringComparison.Ordinal);
            Assert.True(ready >= 0 && ready < capture && capture < verify, "先等实际状态，截图后复查");
            Assert.Contains("mp-popular-series-reopened-screen.png", probe);
            Assert.Contains("mp-popular-series-selected-screen.png", probe);
            Assert.Contains("row.FocusState != FocusState.Unfocused", probe);
            Assert.Contains("first.Focus(FocusState.Keyboard)", probe);
            Assert.Contains("first.FocusState != FocusState.Unfocused", probe);
            Assert.Contains("Bounds(last, list).Top >= list.ActualHeight", probe);
            Assert.DoesNotContain("list.ScrollIntoView(selected", probe);
        });

        Test("热门订阅风格：重开只定位本轮菜单，晚到的焦点请求不影响下一轮", () =>
        {
            var source = File.ReadAllText(Path.Combine(FindRoot(), "src/Momoka.Shell/Views/MoviePilotSubscriptionPopularView.xaml.cs"));
            var opened = source.IndexOf("private void OnGenreMenuOpened(", StringComparison.Ordinal);
            var queued = source.IndexOf("DispatcherQueue.TryEnqueue(", opened, StringComparison.Ordinal);
            Assert.True(queued > opened, "应等弹层完成初次焦点交接再定位");
            var body = source[queued..];
            var focus = body.IndexOf("row.Focus(", StringComparison.Ordinal);
            Assert.True(focus > 0, "打开后勾选行应得到焦点");
            Assert.Contains("GenreMenu.IsOpen", body[..focus]);
            Assert.Contains("ReferenceEquals(GenreList.ItemsSource, choices)", body[..focus]);
            Assert.Contains("disableAnimation: true", body);
        });

        Test("热门订阅封面：保留流光与普通打开，不准备详情关联票据", () =>
        {
            var root = FindRoot();
            var source = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/Views/MoviePilotSubscriptionPopularView.xaml.cs"));
            Assert.Contains("ViewModel.OpenAsync(card)", source);
            Assert.DoesNotContain("MoviePilotPosterTransition", source);
            var view = XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Views/MoviePilotSubscriptionPopularView.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var template = view.Descendants().Single(element => (string?)element.Attribute(x + "Key") == "PopularCardTemplate");
            Assert.True(template.Descendants().Any(element => element.Name.LocalName == "Grid"
                && element.Elements().Any(child => child.Name.LocalName == "Grid.Background"
                    && child.Elements().Any(brush => brush.Name.LocalName == "ImageBrush"
                        && (string?)brush.Attribute("ImageSource") == "{x:Bind Poster, Mode=OneWay}"))),
                "热门封面恢复普通图片层，加载流光仍由独立 Shimmer 展示");
        });

        Test("订阅库详情分区：只有海报墙普通封面入口准备前进关联", () =>
        {
            var root = FindRoot();
            var source = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/Views/MoviePilotSubscriptionPosterWallView.xaml.cs"));
            var start = source.IndexOf("private void OnPosterOpen(", StringComparison.Ordinal);
            var end = source.IndexOf("private void OnPosterRequested(", start, StringComparison.Ordinal);
            Assert.True(start >= 0 && end > start, "详情分区缺少普通封面入口");
            var open = source[start..end];
            Assert.Contains("ViewModel.Owns(card)", open);
            Assert.Contains("_open", open);
            Assert.Contains("MoviePilotPosterTransition.Navigate(", open);
            Assert.Contains("poster.ConnectedPosterSurface", open);
            Assert.Contains("poster.ConnectedPosterBrush", open);
            Assert.Contains("card.Subscription.Media", open);
            Assert.Contains("() => Open(card)", open);
            Assert.DoesNotContain("MoviePilotPosterTransition", source[..start] + source[end..],
                "预览详情、编辑和菜单入口继续原有导航");
            var view = XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Views/MoviePilotSubscriptionPosterWallView.xaml"));
            var poster = view.Descendants().Single(element => element.Name.LocalName == "MoviePilotSubscriptionPoster");
            Assert.Equal("OnPosterOpen", (string?)poster.Attribute("OpenRequested"));
            Assert.Equal("OnPosterDetailsRequested", (string?)poster.Attribute("DetailsRequested"));
        });

        Test("主页订阅：普通封面入口复用关联导航并保留来源与连接守卫", () =>
        {
            var root = FindRoot();
            var source = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/Views/MoviePilotSubscriptionsView.xaml.cs"));
            var start = source.IndexOf("private void OnPosterOpen(", StringComparison.Ordinal);
            var end = source.IndexOf("private void OnLibraryRequested(", start, StringComparison.Ordinal);
            Assert.True(start >= 0 && end > start, "主页订阅缺少普通封面入口");
            var open = source[start..end];
            Assert.Contains("Row?.Owner is not { } source", open);
            Assert.Contains("!source.ViewModel.Owns(card)", open);
            Assert.True(open.IndexOf("source.ViewModel.Owns(card)", StringComparison.Ordinal)
                < open.IndexOf("MoviePilotPosterTransition.Navigate(", StringComparison.Ordinal),
                "只有当前来源且连接有效的封面才能准备关联");
            Assert.Contains("if (page is null) { source.Open(card); return; }", open);
            Assert.Contains("MoviePilotPosterTransition.Navigate(", open);
            Assert.Contains("poster.ConnectedPosterSurface", open);
            Assert.Contains("poster.ConnectedPosterBrush", open);
            Assert.Contains("card.Subscription.Media", open);
            Assert.Contains("() => source.Open(card)", open);
            Assert.DoesNotContain("MoviePilotPosterTransition", source[..start] + source[end..],
                "悬停预览详情、编辑与菜单入口保持普通导航");
            Assert.Contains("Row?.Owner.Open(card);", source[end..]);
            Assert.Contains("MoviePilotSubscriptionMenu.Create(this, source.ViewModel, card, () => source.Open(card), source.Service)", source[end..]);
            var view = XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Views/MoviePilotSubscriptionsView.xaml"));
            var poster = view.Descendants().Single(element => element.Name.LocalName == "MoviePilotSubscriptionPoster");
            Assert.Equal("OnPosterOpen", (string?)poster.Attribute("OpenRequested"));
            Assert.Equal("OnPosterDetailsRequested", (string?)poster.Attribute("DetailsRequested"));
        });

        Test("订阅库详情分区：关联端点只包含带圆角的封面图片", () =>
        {
            var root = FindRoot();
            var view = XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Views/MoviePilotSubscriptionPoster.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var picture = view.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "Picture");
            Assert.Equal("Border", picture.Name.LocalName);
            Assert.Equal("{StaticResource EgPosterCornerRadius}", (string?)picture.Attribute("CornerRadius"));
            var brush = picture.Elements().Single(element => element.Name.LocalName == "Border.Background").Elements().Single();
            Assert.Equal("ImageBrush", brush.Name.LocalName);
            Assert.Equal("{x:Bind Card.Poster, Mode=OneWay}", (string?)brush.Attribute("ImageSource"));
            var child = picture.Elements().Single(element => element.Name.LocalName != "Border.Background");
            Assert.Equal("Grid", child.Name.LocalName);
            Assert.False(child.HasElements, "圆角快照的孩子保持空白，不携带文字、头像或操作层");
            var source = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/Views/MoviePilotSubscriptionPoster.xaml.cs"));
            Assert.Contains("ConnectedPosterSurface => Picture", source);
            Assert.Contains("ConnectedPosterBrush => Picture.Background as ImageBrush", source);
        });

        Test("MoviePilot 封面探针：真实热门与详情入口各验导航，只有详情分区期待关联", () =>
        {
            var source = File.ReadAllText(Path.Combine(FindRoot(), "src/Momoka.Shell/ShellNavigationProbe.SubscriptionPopular.cs"));
            var entryEnd = source.IndexOf("private async Task CheckPopularLoadingAsync(", StringComparison.Ordinal);
            Assert.True(entryEnd > 0, "热门加载探针入口缺失");
            var entry = source[..entryEnd];
            Assert.Contains("await CheckPopularNavigationAsync();", entry);
            Assert.Contains("await CheckSubscriptionPosterConnectedAsync();", entry);
            Assert.Contains("private Task CheckPopularNavigationAsync() => CheckMoviePilotPosterNavigationAsync(subscription: false);", source);
            Assert.Contains("private Task CheckSubscriptionPosterConnectedAsync() => CheckMoviePilotPosterNavigationAsync(subscription: true);", source);
            var start = source.IndexOf("private async Task CheckMoviePilotPosterNavigationAsync(bool subscription)", StringComparison.Ordinal);
            var end = source.IndexOf("private sealed class PosterNavigationDetailServer", start, StringComparison.Ordinal);
            Assert.True(start > 0 && end > start, "双入口必须执行同一真实导航探针");
            var navigation = source[start..end];
            Assert.Contains("new ToggleButtonAutomationPeer(Get<ToggleButton>(page, subscription ? \"DetailTabButton\" : \"PopularTabButton\"))", navigation);
            Assert.Contains(".GetPattern(PatternInterface.Toggle)).Toggle();", navigation);
            Assert.Contains("button = Get<Button>(poster, \"SubscriptionCover\");", navigation);
            Assert.Contains("value.Name == \"OpenCard\" && ReferenceEquals(value.Tag, card)", navigation);
            Assert.Contains("InvokeSubscriptionButton(button);", navigation);
            Assert.Contains("connected = subscription && hasPoster && HomeMotion.ConnectedAnimationsEnabled;", navigation);
            Assert.Contains("Require(prepared == connected && frame.CanGoBack && transport.DetailReads == 1,", navigation);
            Assert.Contains("Require(receipts.All(receipt => !receipt.Started),", navigation);
            Assert.Contains("Require(opened == 1 && server.Writes.Count == 0,", navigation);
            Assert.Contains("receipts.Count(receipt => receipt.Terminal) == 1", navigation);
            Assert.Contains("Completed: true, TimedOut: false, Reason: ConnectedMotionReason.None", navigation);
            Assert.Contains("if (hasPoster && !connected)\n                    await UntilAsync(() => Volatile.Read(ref server.GatedPortraitRequestCount) >= 1);", navigation);
            var release = navigation.IndexOf("imageGate.TrySetResult(true);", StringComparison.Ordinal);
            var retained = navigation.IndexOf("if (connected)", release, StringComparison.Ordinal);
            var frames = navigation.IndexOf("await WaitForDiagnosticsFrameAsync();", retained, StringComparison.Ordinal);
            var samePoster = navigation.IndexOf("Require(ReferenceEquals(detail.MediaViewModel.Poster, sourceImage)", frames, StringComparison.Ordinal);
            var sameBrush = navigation.IndexOf("ReferenceEquals(targetBrush.ImageSource, sourceImage) && !detail.MediaViewModel.PosterPending", samePoster, StringComparison.Ordinal);
            var ordinary = navigation.IndexOf("else if (hasPoster)", sameBrush, StringComparison.Ordinal);
            var replacement = navigation.IndexOf("!ReferenceEquals(replacement, sourceImage) && ReferenceEquals(targetBrush.ImageSource, replacement)", ordinary, StringComparison.Ordinal);
            Assert.True(release >= 0 && retained > release && frames > retained && samePoster > frames
                && sameBrush > samePoster && ordinary > sameBrush && replacement > ordinary,
                "关联入口放行后须跨帧保留同一海报，普通入口仍须等待真实新图");
        });

        Test("订阅封面连续性探针：真实Shell双入口在点击前采样并验至同图落定之后", () =>
        {
            var root = FindRoot();
            var path = Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.SubscriptionConnected.cs");
            Assert.True(File.Exists(path), "缺少从真实Shell执行的订阅封面连续性探针");
            var source = File.ReadAllText(path);
            var runner = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.cs"));
            Assert.Contains("SubscriptionConnectedShellAsync, 60, ShellProbeSections.MoviePilot)", runner);
            var controls = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.Subscriptions.cs"));
            var invokeHelper = controls.IndexOf("private static void InvokeSubscriptionButton(Button button)", StringComparison.Ordinal);
            Assert.True(invokeHelper >= 0, "控件点击入口缺失");
            Assert.Contains("new ButtonAutomationPeer(button)", controls[invokeHelper..]);
            Assert.Contains("peer.GetPattern(PatternInterface.Invoke)).Invoke()", controls[invokeHelper..]);
            foreach (var entry in new[] { "foreach (var home in new[] { false, true })",
                "CheckAsync(home, UiAnimationLevel.Full, hasPoster: true)",
                "CheckAsync(home, UiAnimationLevel.Full, hasPoster: true, arriving: true)",
                "CheckAsync(home, UiAnimationLevel.Off, hasPoster: true)",
                "CheckAsync(home, UiAnimationLevel.Full, hasPoster: false)",
                "var shell = DiscoveryShell(fixture);", "var frame = shell.Pages;",
                "Field(shell, \"_moviePilotService\", service);", "connected = ConnectedPosterContinuity.RequireAnimationEnabled(level == UiAnimationLevel.Full,",
                "Call(shell, \"OpenSubscription\", subscription)", "frame.Navigate(typeof(HomePage)",
                "frame.Navigate(typeof(MoviePilotSubscriptionsPage)", "\"DetailTabButton\"",
                "Get<Button>(poster, \"SubscriptionCover\")" })
                Assert.Contains(entry, source);
            var sampling = source.IndexOf("sampler = MotionScreenSampler.RunAsync(", StringComparison.Ordinal);
            var beforeClick = source.IndexOf("Volatile.Read(ref captured) >= 3", StringComparison.Ordinal);
            var invoke = source.IndexOf("InvokeSubscriptionButton(button);", StringComparison.Ordinal);
            var release = source.IndexOf("imageGate.TrySetResult(true);", invoke, StringComparison.Ordinal);
            var retained = source.IndexOf("if (connected) Require(ReferenceEquals(detail!.MediaViewModel.Poster, sourceImage)", release, StringComparison.Ordinal);
            var ordinary = source.IndexOf("else if (hasPoster) await UntilAsync(", retained, StringComparison.Ordinal);
            var replacement = source.IndexOf("!ReferenceEquals(replacement, sourceImage)", ordinary, StringComparison.Ordinal);
            var frame = source.IndexOf("await WaitForDiagnosticsFrameAsync();", replacement, StringComparison.Ordinal);
            var settled = source.IndexOf("coverageUntil = settledAt;", replacement, StringComparison.Ordinal);
            var collected = source.IndexOf("await sampler;", settled, StringComparison.Ordinal);
            var readings = source.IndexOf("pixels.Select(sample => ReadSubscriptionMarker(sample.Timing, sample.Frame, region!.Area)).ToArray()", collected, StringComparison.Ordinal);
            var evaluate = source.IndexOf("ConnectedPosterContinuity.Evaluate(readings,", readings, StringComparison.Ordinal);
            var retainedAfterSampling = source.IndexOf("if (connected) Require(ReferenceEquals(detail!.MediaViewModel.Poster, sourceImage)", evaluate, StringComparison.Ordinal);
            Assert.True(sampling >= 0 && beforeClick > sampling && invoke > beforeClick && release > invoke
                && retained > release && ordinary > retained && replacement > ordinary && frame > replacement
                && settled > frame && collected > settled && readings > collected && evaluate > readings && retainedAfterSampling > evaluate,
                "采样须先于控件点击，关联入口持续保留同图、普通入口实际到图后继续采样并收齐全部帧，不能只验精选截图");
            foreach (var guard in new[] { "ReferenceEquals(detail.MediaViewModel.Poster, sourceImage)",
                "sourceRetainedAfterNavigation && reusedImmediately", "receipts.Single(value => value.Terminal)",
                "Started: true, Completed: true, TimedOut: false, Reason: ConnectedMotionReason.None",
                "ReferenceEquals(detail!.MediaViewModel.Poster, sourceImage)",
                "ReferenceEquals(targetBrush.ImageSource, sourceImage) && !imageGate.Task.IsCompleted",
                "关联海报落定后没有持续保留来源位图",
                "transport.DetailReads == 1 && server.Writes.Count == 0",
                "!prepared && !reusedImmediately && receipts.All(value => !value.Started)",
                "arrivalRunningAtClick && sourceSurface.Opacity is >= 0 and < 1",
                "if (arriving) Require(arrivalStoppedByPreparation",
                "sourceBounds = SubscriptionMarkerBounds(sourceSurface);",
                "targetBounds = SubscriptionMarkerBounds(detail!.ConnectedPosterSurface);",
                "sourceBounds, targetBounds, invokeAt, settledAt",
                "ConnectedPosterContinuity.ProjectMarker(bounds.Left, bounds.Top, bounds.Width, bounds.Height",
                "Require(decision.Outcome == \"passed\"" })
                Assert.Contains(guard, source);
            Assert.Contains("timing.StartMs, timing.EndMs", source);
            Assert.Contains("TotalMilliseconds, 250, 1, stopping.Token", source,
                "专用采屏线程保持连续捕获，不能因等待系统定时器丢失交接帧");
            Assert.DoesNotContain("MoviePilotPosterTransition.Prepare(", source, "真实入口探针不能直接准备票据代替点击");
        });

        Test("订阅封面连续性探针：八态共用匿名图且原位采屏后统一延后编码", () =>
        {
            var source = File.ReadAllText(Path.Combine(FindRoot(), "src/Momoka.Shell/ShellNavigationProbe.SubscriptionConnected.cs"));
            var queue = source.IndexOf("var imageWrites = new MotionImageWrites();", StringComparison.Ordinal);
            var marker = source.IndexOf("png = await CoverMarkedImageAsync(260, 375);", StringComparison.Ordinal);
            var scenarios = source.IndexOf("foreach (var home in new[] { false, true })", StringComparison.Ordinal);
            var check = source.IndexOf("async Task CheckAsync(", StringComparison.Ordinal);
            var flush = source.IndexOf("await imageWrites.FlushAsync();", StringComparison.Ordinal);
            Assert.True(queue >= 0 && marker > queue && scenarios > marker && flush > scenarios && check > flush,
                "两入口八态之前只生成一次匿名图，全部场景退出之后才能刷新截图队列");
            var passes = source[scenarios..flush].Split("foreach (var home in new[] { false, true })");
            Assert.Equal(3, passes.Length, "先连续采集两个入口，再运行其余六个场景，避免中间堆积整窗截图");
            Assert.Equal(1, passes[1].Split("await CheckAsync(").Length - 1);
            Assert.Contains("await CheckAsync(home, UiAnimationLevel.Full, hasPoster: true);", passes[1]);
            Assert.Equal(3, passes[2].Split("await CheckAsync(").Length - 1);
            Assert.Equal(1, source.Split("CoverMarkedImageAsync(260, 375)").Length - 1);
            Assert.Equal(1, source.Split("imageWrites.FlushAsync()").Length - 1);
            var scenes = source[check..];
            Assert.Contains("new SubscriptionProbeServer { Poster = png }", scenes);
            Assert.Contains("if (!arriving) await SaveProbeScreenAsync(prefix + \"-source-screen.png\", deferred: imageWrites);", scenes);
            Assert.Contains("await SaveProbeScreenAsync(prefix + \"-final-screen.png\", deferred: imageWrites);", scenes);
            Assert.DoesNotContain("CompositionPlaybackProbe.SaveScreenAsync", scenes, "原位采屏仍须经过统一弹层、主屏和岛尺寸守卫");
            Assert.DoesNotContain("await retained.SaveAsync", scenes);
            Assert.DoesNotContain("await pixels[index].Frame.SaveAsync", scenes);
            Assert.DoesNotContain("FlushAsync", scenes, "八态内部不能刷新PNG写入");
            var retain = scenes.IndexOf("void RetainFlightImages()", StringComparison.Ordinal);
            Assert.True(retain >= 0);
            var retained = scenes[retain..];
            Assert.Contains("if (flightImagesRetained || sampler is null) return;", retained);
            Assert.Contains("index % 6 == 0 || index == pixels.Count - 1", retained, "展示图片沿用原每六帧及末帧选择");
            Assert.Contains("var retained = pixels[index].Frame;", retained);
            Assert.Contains("$\"{prefix}-flight-{index:000}-screen.png\"", retained);
            Assert.Contains("imageWrites.Add(() => retained.SaveAsync(path));", retained, "队列须持有已捕获的原帧，不能在写入时重新采屏");
        });

        Test("订阅封面连续性探针：停止采样后保留失败截图并独立尝试JSON和全部PNG", () =>
        {
            var source = File.ReadAllText(Path.Combine(FindRoot(), "src/Momoka.Shell/ShellNavigationProbe.SubscriptionConnected.cs"));
            var check = source.IndexOf("async Task CheckAsync(", StringComparison.Ordinal);
            Assert.True(check >= 0);
            var outer = source[..check];
            var json = outer.IndexOf("await WritePerformanceEvidenceAsync(\"mp-subscription-shell-connected.json\", evidence);", StringComparison.Ordinal);
            var flush = outer.IndexOf("await imageWrites.FlushAsync();", StringComparison.Ordinal);
            var heldWall = outer.IndexOf("GC.KeepAlive(wallBuffers);", StringComparison.Ordinal);
            var heldHome = outer.IndexOf("GC.KeepAlive(homeBuffers);", StringComparison.Ordinal);
            Assert.True(json >= 0 && flush > json && heldWall > flush && heldHome > heldWall);
            Assert.Contains("catch (Exception error) { RememberFailure(error); }", outer[..json], "原检查失败须先保留，再进入最终证据写出");
            Assert.Contains("finally", outer[json..flush], "JSON失败也要尝试已保留截图的全部写入");
            Assert.Contains("catch (Exception error) { RememberFailure(error); }", outer[json..flush]);
            Assert.Contains("finally", outer[flush..heldWall], "PNG失败仍须强保留两个独立像素池到退出");
            Assert.Contains("if (failures.Count == 1) failures[0].Throw();", outer, "单个原异常须保留实例和原始堆栈");
            Assert.Contains("failures.Select(failure => failure.SourceException)", outer, "多错误按记录顺序聚合，原检查失败须为首项");
            Assert.Contains("ReferenceEquals(failure.SourceException, error)", outer, "重复等待同一采样失败不能重复收录原异常");
            Assert.Contains("failures.Add(ExceptionDispatchInfo.Capture(error));", outer);
            var scenes = source[check..];
            var caught = scenes.IndexOf("catch (Exception error) { RememberFailure(error); }", StringComparison.Ordinal);
            var cancel = scenes.IndexOf("try { stopping.Cancel(); }", StringComparison.Ordinal);
            var stopped = scenes.IndexOf("try { if (sampler is not null) await sampler; }", StringComparison.Ordinal);
            var retained = scenes.IndexOf("try { RetainFlightImages(); }", stopped, StringComparison.Ordinal);
            var release = scenes.IndexOf("Call(shell, \"ReleaseContent\");", retained, StringComparison.Ordinal);
            var rethrow = scenes.IndexOf("if (failures.Count > 0) failures[0].Throw();", release, StringComparison.Ordinal);
            Assert.True(caught >= 0 && cancel > caught && stopped > cancel && retained > stopped && release > retained && rethrow > release,
                "先保留主错误，取消并等待采样退出，再保留已捕获原帧及释放页面，最后回传主错误");
            Assert.Contains("catch (Exception error) { RememberFailure(error); }", scenes[stopped..retained],
                "停止等待中的采样失败不得覆盖先前的连续性错误或阻断保留截图");
        });

        Test("订阅封面连续性探针：逐帧保留原始采屏边界且全帧使用25ms门槛", () =>
        {
            var root = FindRoot();
            var source = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.SubscriptionConnected.cs"));
            Assert.Contains("MotionCaptureBounds Bounds", source, "每次原生捕获须保留当帧实际采屏边界");
            Assert.Contains("CompositionPlaybackProbe.MotionCaptureDiagnostic? Diagnostic", source,
                "每次原生捕获须保留完整采屏诊断");
            Assert.Contains("pixels.Add((timing, sample.Pixels, sample.Bounds, sample.Diagnostic));", source,
                "原始时间、像素、边界和诊断必须成组保留，不能事后重建采屏位置");
            var readings = source.IndexOf("var readings = pixels.Select(sample => ReadSubscriptionMarker(", StringComparison.Ordinal);
            Assert.True(readings >= 0, "缺少全部原始采样的标记读数");
            var screenshots = source.IndexOf("RetainFlightImages();", readings, StringComparison.Ordinal);
            Assert.True(screenshots > readings, "完整采样须先判断和写诊断，再抽取展示截图");
            var diagnostic = source[readings..screenshots];
            var compact = string.Concat(diagnostic.Where(character => !char.IsWhiteSpace(character)));
            Assert.Contains("ConnectedPosterContinuity.Evaluate(readings,sourceBounds,targetBounds,invokeAt,settledAt);", compact,
                "连续性判断必须使用全部原始读数，并沿用默认门槛");
            Assert.Contains("frames=readings", compact, "诊断须包含全部原始标记读数");
            Assert.Contains("timings=pixels.Select(sample=>sample.Timing)", compact, "诊断须包含全部原始采样时间");
            Assert.Contains("captures=pixels.Select(sample=>new{sample.Timing,sample.Bounds,sample.Diagnostic})", compact,
                "诊断须逐帧输出未经筛选的原始时间、边界和采屏诊断");
            var write = source.IndexOf("await WritePerformanceEvidenceAsync(prefix + \"-continuity.json\"", readings, StringComparison.Ordinal);
            var require = source.IndexOf("Require(decision.Outcome == \"passed\"", readings, StringComparison.Ordinal);
            Assert.True(write > readings && write < screenshots && require > write,
                "判定失败也须先落盘完整原始诊断");
            foreach (var filter in new[] { ".Where(", ".Skip(", ".SkipLast(", ".Take(", ".TakeLast(", ".Distinct(", ".OrderBy(", ".OrderByDescending(", ".Reverse(" })
                Assert.DoesNotContain(filter, diagnostic, "判断和诊断不能过滤、截断或重排原始帧");
            var evaluator = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ConnectedPosterContinuityProbe.cs"));
            Assert.Contains("double maxFrameGapMs = 25", evaluator, "不得放宽25ms原生采样门槛");
        });

        Test("热门订阅查询：默认按热度、全部风格、评分不限", () =>
        {
            var query = new MoviePilotPopularFilter().Query("电影", 1, 30);

            Assert.Equal("stype=%E7%94%B5%E5%BD%B1&page=1&count=30&sort_type=count", query);
            Assert.DoesNotContain("genre_id", query, "「全部」不发送风格");
            Assert.DoesNotContain("min_rating", query, "评分不限不发送下限");
        });

        Test("热门订阅查询：风格、评分与排序照网页端拼", () =>
        {
            var query = new MoviePilotPopularFilter
            {
                SortType = MoviePilotPopularFilter.SortRating,
                GenreId = "18",
                MinRating = 7
            }.Query("电视剧", 3, 30);

            Assert.Contains("stype=%E7%94%B5%E8%A7%86%E5%89%A7", query);
            Assert.Contains("page=3", query);
            Assert.Contains("count=30", query);
            Assert.Contains("sort_type=rating", query);
            Assert.Contains("genre_id=18", query);
            Assert.Contains("min_rating=7", query);
        });

        Test("热门订阅查询：未知排序回热度，页数与条数夹在可用区间", () =>
        {
            Assert.Equal(MoviePilotPopularFilter.SortCount, MoviePilotPopularFilter.NormalizeSort("unknown"));
            Assert.Equal(MoviePilotPopularFilter.SortTime, MoviePilotPopularFilter.NormalizeSort("time"));
            Assert.Equal(MoviePilotPopularFilter.SortRating, MoviePilotPopularFilter.NormalizeSort("rating"));

            var query = new MoviePilotPopularFilter { SortType = "unknown" }.Query("电影", 0, 500);
            Assert.Contains("page=1", query);
            Assert.Contains("count=100", query);
            Assert.Contains("sort_type=count", query);
        });

        Test("热门订阅风格：电影与电视剧各一套，未知类型按电影", () =>
        {
            var movies = MoviePilotPopularGenres.For(MoviePilotTransferRequest.TypeMovie);
            var series = MoviePilotPopularGenres.For(MoviePilotTransferRequest.TypeSeries);

            Assert.True(movies.Any(genre => genre is { Id: "28", Label: "动作" }));
            Assert.True(series.Any(genre => genre is { Id: "10759", Label: "动作冒险" }));
            Assert.False(movies.Any(genre => genre.Id == "10759"), "电视剧的动作冒险不属于电影表");
            Assert.Equal(movies, MoviePilotPopularGenres.For("未知类型"));
        });

        Test("热门订阅解析：popularity 只认正数，0 与缺失都不显示", () =>
        {
            var media = MoviePilotMediaParser.Parse(Json("""
                [{"title":"甲","type":"电影","media_source":"themoviedb","media_id":"1","popularity":8.7},
                 {"title":"乙","type":"电影","media_source":"themoviedb","media_id":"2","popularity":0},
                 {"title":"丙","type":"电影","media_source":"themoviedb","media_id":"3"}]
                """));

            Assert.Equal(3, media.Count);
            Assert.Equal<double?>(8.7, media[0].Popularity);
            Assert.Null(media[1].Popularity);
            Assert.Null(media[2].Popularity);
        });

        Test("热门订阅请求：GET subscribe/popular，并把热度带回媒体", () =>
        {
            var transport = new StubTransport()
                .Answer("login/access-token", """{"access_token":"jwt","super_user":true,"user_name":"docuser","user_id":1}""")
                .Answer("subscribe/popular", """
                    [{"title":"热门片","type":"电影","media_source":"themoviedb","media_id":"42","popularity":12.5,"vote_average":8.2}]
                    """);

            var filter = new MoviePilotPopularFilter
            {
                SortType = MoviePilotPopularFilter.SortRating,
                GenreId = "18",
                MinRating = 7
            };
            var list = ServiceOn(transport).PopularAsync(MoviePilotTransferRequest.TypeMovie, 2, 30, filter, CancellationToken.None)
                .GetAwaiter().GetResult();

            Assert.Equal(1, list.Count);
            Assert.Equal("热门片", list[0].Title);
            Assert.Equal(12.5, list[0].Popularity);
            Assert.Equal<double?>(8.2, list[0].Rating);
            Assert.NotNull(list[0].ConnectionStamp, "迟到回话必须带当前连接戳");

            var sent = transport.Only("subscribe/popular");
            Assert.Equal("GET", sent.Method);
            Assert.Contains("subscribe/popular?", sent.Url);
            Assert.Contains("stype=%E7%94%B5%E5%BD%B1", sent.Url);
            Assert.Contains("page=2", sent.Url);
            Assert.Contains("count=30", sent.Url);
            Assert.Contains("sort_type=rating", sent.Url);
            Assert.Contains("genre_id=18", sent.Url);
            Assert.Contains("min_rating=7", sent.Url);
        });

        Test("热门订阅请求：没有媒体类型就直接拒绝，不发请求", () =>
        {
            var transport = new StubTransport();
            var error = Assert.Catch<MoviePilotException>(() =>
                ServiceOn(transport).PopularAsync(" ", 1, 30, new MoviePilotPopularFilter(), CancellationToken.None)
                    .GetAwaiter().GetResult());

            Assert.Contains("媒体类型", error.Message);
            Assert.Equal(0, transport.Total);
        });

        Test("汇总库墙排序：只留最后更新与添加时间", () =>
        {
            var options = MoviePilotSubscriptionWall.MixedSortOptions;
            Assert.Equal(2, options.Count);
            Assert.Equal(MoviePilotSubscriptionSort.LastUpdate, options[0]);
            Assert.Equal(MoviePilotSubscriptionSort.AddTime, options[1]);
            Assert.Equal(MoviePilotSubscriptionSort.LastUpdate,
                MoviePilotSubscriptionWall.NormalizeMixedSort(MoviePilotSubscriptionSort.LastUpdate));
            Assert.Equal(MoviePilotSubscriptionSort.AddTime,
                MoviePilotSubscriptionWall.NormalizeMixedSort(MoviePilotSubscriptionSort.Custom));
            Assert.Equal(MoviePilotSubscriptionSort.AddTime,
                MoviePilotSubscriptionWall.NormalizeMixedSort(MoviePilotSubscriptionSort.LackEpisode));
        });
    }

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("未找到当前 Momoka 工作树");
    }

    /// <summary>一台配好地址账号密码、启用了的 MoviePilot 连接服务，接在给定的假传输层上。</summary>
    private static MoviePilotService ServiceOn(StubTransport transport)
    {
        var settings = new AppSettings();
        settings.MoviePilot.Enabled = true;
        settings.MoviePilot.Url = "192.0.2.10:3001";
        settings.MoviePilot.Username = "docuser";

        var credentials = new MoviePilotCredentials(PassthroughSecretProtector.Instance);
        credentials.SetPassword(settings.MoviePilot, "docpass.1");

        return new MoviePilotService(new MoviePilotClient(transport), credentials, settings);
    }
}
