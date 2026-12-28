using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Interop;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;
using Momoka.Shell.Views;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;

namespace Momoka.Tests;

internal static partial class Program
{
    private static readonly List<(string Name, Func<Task> Run)> Cases = [];

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("实际LibraryPreview完整partial与PosterHoverDwell；时间/指针/UI/播放为惰性边界，HTTP仅内存匿名响应");
        TestAsync("预览详情、播放提示与空状态跟随语言，不翻译片名和库名", async () =>
        {
            var previous = UiText.Language;
            try
            {
                foreach (var locale in new[] { UiLanguages.Chinese, UiLanguages.English })
                {
                    UiText.Language = locale;
                    var english = locale == UiLanguages.English;
                    using var f = new AnonymousFixture();
                    const string title = "播放 {0} · 星河";
                    var s = f.Shell;
                    var anchor = f.Anchors.Movies;
                    anchor.Content = "搜索";
                    f.Http.Items["movies"][0].Name = title;
                    await s.Show(anchor);
                    Assert.Equal("搜索", s.LibraryPreviewTitle.Text);
                    Assert.Equal(english ? "Library preview: 搜索" : "媒体库预览：搜索", s.LibraryPreviewPanel.AutomationName);
                    var open = OpenButtons(s.LibraryPreviewCovers).First();
                    var play = PlayButtons(s.LibraryPreviewCovers).First();
                    Assert.Equal(english ? $"View details for {title}" : $"查看{title}详情", open.AutomationName);
                    Assert.Equal(english ? $"Play: {title}" : $"播放：{title}", play.AutomationName);
                    Assert.Equal(play.AutomationName, play.Tooltip as string);
                    var card = s.SubscriptionCover(new()
                    {
                        Id = 1, Data = default, Media = new() { Title = title, Type = "电视剧", Season = 3, Year = 2026 }
                    });
                    var caption = card.Children.OfType<TextBlock>().Single();
                    var expected = title + (english ? " (2026) · Season 3" : " (2026) · 第 3 季");
                    Assert.Equal(expected, caption.Text);
                    Assert.Equal(expected, caption.Tooltip as string);
                    Assert.Equal((english ? "Open subscription: " : "打开订阅：") + expected,
                        card.Children.OfType<Button>().Single().AutomationName);
                    var special = s.SubscriptionCover(new()
                    {
                        Id = 2, Data = default, Media = new() { Title = "搜索", Type = "电视剧", Season = 0 }
                    });
                    Assert.Equal(english ? "搜索 · Season 0" : "搜索 · 第 0 季", special.Children.OfType<TextBlock>().Single().Text);
                    s.HideNow();
                    f.Http.Items["series"] = [];
                    await s.Show(f.Anchors.Series);
                    Assert.Equal(english ? "No covers to preview in this library yet" : "这个库里还没有可预览的封面", s.LibraryPreviewEmpty.Text);
                    Assert.Equal(0, s.Played.Count);
                    Assert.Equal(0, s.Opened.Count);
                }
            }
            finally { UiText.Language = previous; }
        });
        RegisterInputTests();
        RegisterPlacementTests();
        RegisterArtworkTests();
        RegisterPlaybackTests();
        RegisterOwnershipTests();
        RegisterMotionTests();
        RegisterProbeTests();
        RegisterSubscriptionEntryProbeTests();
        RegisterWiringTests();
        RegisterHoverScrollTests();
        RegisterSubscriptionHoverTests();
        RegisterHoverMaskTests();
        RegisterCoverHoverSessionTests();
        var failures = 0;
        foreach (var (name, run) in Cases)
        {
            try { await run(); Console.WriteLine("  通过  " + name); }
            catch (Exception error) { failures++; Console.WriteLine("  失败  " + name + "\n" + error); }
        }
        Console.WriteLine($"共 {Cases.Count} 项，通过 {Cases.Count - failures}，失败 {failures}，跳过 0");
        return failures == 0 ? 0 : 1;
    }

    private static void Test(string name, Action action) => Cases.Add((name, () => { action(); return Task.CompletedTask; }));
    private static void TestAsync(string name, Func<Task> action) => Cases.Add((name, action));

    private static void RegisterInputTests()
    {
        Test("实际计时器接线：连续静止499ms不显示，500ms显示", () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies;
            s.At(a, 0); s.Enter(a); Assert.True(s.OpenTimer.IsRunning);
            Assert.Equal(500d, s.OpenTimer.Interval.TotalMilliseconds);
            s.At(a, 499); s.OpenTimer.Fire(); Assert.False(s.Visible);
            Assert.Equal(1d, s.OpenTimer.Interval.TotalMilliseconds);
            s.At(a, 500); s.OpenTimer.Fire(); Assert.True(s.Visible);
        });
        Test("真正移动重计时，同坐标事件保留剩余时间", () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies;
            s.At(a, 0); s.Enter(a);
            var starts = s.OpenTimer.Starts;
            s.At(a, 300); s.Move(a); Assert.Equal(starts, s.OpenTimer.Starts);
            s.At(a, 400, x: 21); s.Move(a); Assert.Equal(starts + 1, s.OpenTimer.Starts);
            s.At(a, 500, x: 21); s.OpenTimer.Fire(); Assert.False(s.Visible);
            Assert.Equal(400d, s.OpenTimer.Interval.TotalMilliseconds);
            s.At(a, 899, x: 21); s.OpenTimer.Fire(); Assert.False(s.Visible);
            s.At(a, 900, x: 21); s.OpenTimer.Fire(); Assert.True(s.Visible);
        });
        Test("旧tick读到尚未送达的鼠标移动后重新等半秒", () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies;
            s.At(a, 0); s.Enter(a);
            s.At(a, 500, x: 22); s.OpenTimer.Fire(); Assert.False(s.Visible);
            s.At(a, 999, x: 22); s.OpenTimer.Fire(); Assert.False(s.Visible);
            s.At(a, 1000, x: 22); s.OpenTimer.Fire(); Assert.True(s.Visible);
        });
        Test("触摸与笔不启动鼠标静止预览", () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies;
            s.At(a, 0); s.Enter(a, PointerDeviceType.Touch); s.Move(a, PointerDeviceType.Pen);
            Assert.False(s.OpenTimer.IsRunning); s.At(a, 1000); s.OpenTimer.Fire(); Assert.False(s.Visible);
        });
        Test("原生按下路由取消预览，后续Move与同位置Exit/Enter保持抑制", () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies;
            s.At(a, 0); s.Enter(a); s.At(a, 300); s.PressSidebar();
            Assert.True(s.Suppressed(a)); Assert.False(s.OpenTimer.IsRunning);
            s.Exit(a); s.Enter(a); s.At(a, 800, x: 21); s.Move(a); s.OpenTimer.Fire();
            Assert.True(s.Suppressed(a)); Assert.False(s.Visible);
        });
        Test("导航调用也抑制尚未Enter的库，真正离开重入才恢复500ms", () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies;
            s.At(a, 0); s.InvokeNavigation(a); s.Enter(a);
            s.At(a, 1000); s.OpenTimer.Fire(); Assert.False(s.Visible);
            Native.PointerPosition = new NativePoint { X = 100, Y = 100 }; s.Exit(a);
            Assert.False(s.Suppressed(a));
            s.At(a, 1100); s.Enter(a); s.At(a, 1599); s.OpenTimer.Fire(); Assert.False(s.Visible);
            s.At(a, 1600); s.OpenTimer.Fire(); Assert.True(s.Visible);
        });
        Test("鼠标在栏外的键盘导航不留下抑制，第一次Enter正常等500ms", () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies;
            Native.PointerPosition = new NativePoint { X = 200, Y = 200 };
            s.InvokeNavigation(a); Assert.False(s.Suppressed(a));
            s.At(a, 1000); s.Enter(a); s.At(a, 1499); s.OpenTimer.Fire(); Assert.False(s.Visible);
            s.At(a, 1500); s.OpenTimer.Fire(); Assert.True(s.Visible);
        });
        Test("按着鼠标移动只抑制，不重新启动静止计时", () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies;
            s.At(a, 0); s.Move(a, pressed: true); Assert.True(s.Suppressed(a));
            s.At(a, 500); s.Move(a); s.OpenTimer.Fire(); Assert.False(s.Visible);
        });
        Test("tick发现指针已离开、读指针失败或侧栏展开时取消", () =>
        {
            foreach (var reason in new[] { "leave", "unavailable", "expanded", "hidden", "covered" })
            {
                using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies;
                s.At(a, 0); s.Enter(a); PreviewClock.Now = 500;
                if (reason == "leave") Native.PointerPosition = new NativePoint { X = 100, Y = 100 };
                if (reason == "unavailable") Native.PointerAvailable = false;
                if (reason == "expanded") s.Sidebar.IsPaneOpen = true;
                if (reason == "hidden") s.SidebarShown = false;
                if (reason == "covered") s.ContentHostVisibility = Visibility.Collapsed;
                s.OpenTimer.Fire(); Assert.False(s.Visible, reason); Assert.False(s.OpenTimer.IsRunning, reason);
            }
        });
        TestAsync("跨库候选不改已显示tag，500ms后才换整块预览", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies; var b = f.Anchors.Series;
            await s.Show(a); Assert.Equal(a.Tag, s.DisplayedTag);
            s.At(b, 0); s.Enter(b);
            Assert.Equal(a.Tag, s.DisplayedTag); Assert.True(ReferenceEquals(a, s.DisplayedAnchor));
            s.At(b, 499); s.OpenTimer.Fire(); Assert.Equal(a.Tag, s.DisplayedTag);
            s.At(b, 500); s.OpenTimer.Fire(); Assert.Equal(b.Tag, s.DisplayedTag);
            Assert.Equal("匿名剧集库", s.LibraryPreviewTitle.Text);
        });
        TestAsync("查看更多使用当前显示库，悬停候选不会偷换目的地", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies; var b = f.Anchors.Series;
            await s.Show(a); s.At(b, 0); s.Enter(b); s.More();
            Assert.Equal((string)a.Tag!, s.Navigated.Single()); Assert.False(s.Visible);
            Assert.False(s.Suppressed(a)); Assert.True(s.Suppressed(b));
        });
        TestAsync("从图标经过缝隙进面板取消关闭，移出面板才收起", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies;
            await s.Show(a); Native.PointerPosition = new NativePoint { X = 60, Y = 100 }; s.Exit(a);
            Assert.True(s.CloseTimer.IsRunning); s.EnterPanel(); Assert.False(s.CloseTimer.IsRunning);
            s.ExitPanel(); Assert.True(s.CloseTimer.IsRunning); PreviewClock.Now += 160; s.CloseTimer.Fire(); Assert.False(s.Visible);
        });
        foreach (var step in new[] { "进面板", "回图标", "切换库", "再次移出" })
            TestAsync($"预览跨缝隙后{step}，已投递的关闭不能误收新画面", async () =>
            {
                using var f = new AnonymousFixture();
                var s = f.Shell;
                var anchor = f.Anchors.Movies;
                await s.Show(anchor);
                Native.PointerPosition = new NativePoint { X = 60, Y = 100 };
                s.Exit(anchor);
                var previous = s.CloseTimer;
                var posted = previous.CaptureTick();
                PreviewClock.Now = 150;
                if (step == "进面板") s.EnterPanel();
                if (step == "回图标") { s.At(anchor, 150); s.Enter(anchor); }
                if (step == "切换库") await s.Show(f.Anchors.Series);
                if (step == "再次移出") s.ExitPanel();
                var active = s.CurrentLoad;
                PreviewClock.Now = 160;
                posted();
                Assert.True(s.Visible && active is not null && ReferenceEquals(active, s.CurrentLoad), "迟到关闭撤掉了当前预览");
                if (step == "再次移出")
                {
                    Assert.Equal(TimeSpan.FromMilliseconds(150), s.CloseTimer.Interval);
                    PreviewClock.Now = 310;
                    s.CloseTimer.Fire();
                    Assert.False(s.Visible);
                }
                Assert.False(previous.IsRunning);
                Assert.Equal(0, previous.Handlers);
            });
        TestAsync("关闭时指针已抵达面板但进入事件仍在排队，保留当前预览", async () =>
        {
            using var f = new AnonymousFixture();
            var s = f.Shell;
            await s.Show(f.Anchors.Movies);
            Native.PointerPosition = new NativePoint { X = 60, Y = 100 };
            s.Exit(f.Anchors.Movies);
            var timer = s.CloseTimer;
            Native.PointerPosition = new NativePoint
            {
                X = (int)s.LibraryPreviewPanel.Margin.Left + 20,
                Y = (int)s.LibraryPreviewPanel.Margin.Top + 20
            };
            PreviewClock.Now = 160;
            timer.Fire();
            Assert.True(s.Visible);
            Assert.False(timer.IsRunning);
            Assert.Equal(0, timer.Handlers);
        });
        foreach (var sameRoot in new[] { true, false })
            TestAsync($"关闭到期时指针已回到图标，进入仍排队，只保留同一根下的预览：{sameRoot}", async () =>
            {
                using var f = new AnonymousFixture();
                var s = f.Shell;
                var anchor = f.Anchors.Movies;
                await s.Show(anchor);
                s.At(anchor, 0, x: 60);
                s.Exit(anchor);
                var timer = s.CloseTimer;
                s.At(anchor, 160);
                if (!sameRoot) anchor.XamlRoot = new();
                timer.Fire();
                Assert.Equal(sameRoot, s.Visible);
                Assert.False(timer.IsRunning);
                Assert.Equal(0, timer.Handlers);
            });
        TestAsync("面板按钮捕获生成的同坐标Exit不启动收起", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell;
            await s.Show(f.Anchors.Movies);
            Native.PointerPosition = new NativePoint
            {
                X = (int)s.LibraryPreviewPanel.Margin.Left + 20,
                Y = (int)s.LibraryPreviewPanel.Margin.Top + 20
            };
            s.ExitPanel(); Assert.False(s.CloseRunning); Assert.True(s.Visible);
        });
        Test("关闭及库重建后迟到tick不能复活旧预览", () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies;
            s.At(a, 0); s.Enter(a); s.Hide(); s.At(a, 500); s.OpenTimer.Fire(); Assert.False(s.Visible);
            s.At(a, 600); s.Enter(a); s.RebuildBoundary(); s.At(a, 1100); s.OpenTimer.Fire(); Assert.False(s.Visible);
        });
    }

    private static void RegisterPlacementTests()
    {
        TestAsync("第二次摆位不把上一次的顶边算进面板高度（栏底库项仍与预览同高）", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell;
            // 栏底那一项：top 520，面板 232 高，窗口 650 —— 上限 = 650 − 232 − 8 = 410。
            // 修好之前第二次摆位量到 232 + 410，上限塌到 56，面板跳到内容区最上面。
            var low = s.AddLibrary(f.Source.Bind(new EmbyItem
            {
                Id = "low",
                Name = "栏底库",
                CollectionType = "movies"
            }), 520);
            f.Http.Items["low"] = [AnonymousFixture.Media("low-a", EmbyItemType.Movie)];
            await s.Show(low);
            Assert.Equal(64d, s.LibraryPreviewPanel.Margin.Left);
            Assert.Equal(410d, s.LibraryPreviewPanel.Margin.Top);
        });
    }

    private static void RegisterArtworkTests()
    {
        foreach (var collectionType in new[] { "music", "MUSIC", "Music" })
            TestAsync("音乐预览两种封面容器均为正方形并在切库后恢复海报/" + collectionType, async () =>
            {
                using var f = new AnonymousFixture(); var s = f.Shell;
                var music = s.AddLibrary(f.Source.Bind(new EmbyItem
                {
                    Id = "music",
                    Name = "匿名音乐库",
                    CollectionType = collectionType
                }), 168);
                f.Http.Items["music"] = [AnonymousFixture.Media("track", EmbyItemType.Audio),
                    AnonymousFixture.Media("album", EmbyItemType.MusicAlbum),
                    AnonymousFixture.Media("button-branch", EmbyItemType.Movie)];
                f.Http.Items["movies"][0].PrimaryImageAspectRatio = 1;
                s.At(music, 0);
                await s.Show(music);
                // 音乐预览按 HomeLatest.MusicQuery 只列专辑：同一库里混着的音频与电影不得出现。
                var cells = s.LibraryPreviewCovers.Children.OfType<StackPanel>().ToArray();
                Assert.Equal(1, cells.Length);
                Assert.True(cells[0].Children[0] is Grid);
                Assert.Equal(1, OpenButtons(s.LibraryPreviewCovers).Count());
                Assert.Equal(0, PlayButtons(s.LibraryPreviewCovers).Count());
                foreach (var cell in cells)
                {
                    var frame = (FrameworkElement)cell.Children[0];
                    Assert.Equal(frame.Width, frame.Height);
                    Assert.Equal("\uE8D6", PreviewTree.Descendants(frame).OfType<FontIcon>().Single(icon => icon.Glyph is "\uE8B2" or "\uE8D6").Glyph);
                    Assert.True(cell.Children.OfType<TextBlock>().Single().Text.Length > 0);
                }
                await s.Show(f.Anchors.Movies);
                var movies = s.LibraryPreviewCovers.Children.OfType<StackPanel>().ToArray();
                Assert.Equal(3, movies.Length);
                foreach (var cell in movies)
                {
                    var frame = (FrameworkElement)cell.Children[0];
                    Assert.Equal(Math.Round(frame.Width * 1.5), frame.Height);
                    Assert.Equal("\uE8B2", PreviewTree.Descendants(frame).OfType<FontIcon>().Single(icon => icon.Glyph is "\uE8B2" or "\uE8D6").Glyph);
                }
                Assert.Equal(0, s.Played.Count);
            });
    }

    private static void RegisterPlaybackTests()
    {
        TestAsync("图标栏停驻到面板后晚图到达，播放键中断折返，再移出须撤销图源和两条反馈", async () =>
        {
            using var fixture = new AnonymousFixture();
            var shell = fixture.Shell;
            var anchor = fixture.Anchors.Movies;
            shell.At(anchor, 0);
            shell.Enter(anchor);
            shell.At(anchor, PosterHoverDwell.DelayMs);
            shell.OpenTimer.Fire();
            Assert.True(shell.Visible);
            Native.PointerPosition = new NativePoint { X = 120, Y = 170 };
            shell.Exit(anchor);
            shell.EnterPanel();
            Assert.False(shell.CloseTimer.IsRunning);
            var open = OpenButtons(shell.LibraryPreviewCovers).First();
            var content = (Grid)open.Content!;
            var image = content.Children.OfType<Image>().Single();
            var shade = content.Children.OfType<Border>().Single();
            Assert.True(image.Source is null && image.WatchingArrival, "须在空图位上树时就登记，临到赋图再挂 Loaded 会错过本次到图");
            var cover = (Grid)shell.LibraryPreviewCovers.Children.OfType<StackPanel>().First().Children.First();
            var play = PlayButtons(shell.LibraryPreviewCovers).First();
            await shell.LoadImage(image, content.Children.OfType<FontIcon>().Single(), (EmbyItem)open.Tag!,
                fixture.Source, shell.CurrentLoad!, fixture.Images());
            Assert.True(image.WatchedOnSet && image.WatchingArrival);
            var running = FeedbackMotion.Running;
            cover.Enter(PointerEvent());
            Assert.True(play.IsHitTestVisible && !play.IsTabStop && !shade.IsHitTestVisible);
            cover.Exit(PointerEvent(position: new(-3, 0)));
            Assert.False(play.IsHitTestVisible);
            cover.Enter(PointerEvent());
            Assert.Equal(HoverMask.ShadeOpacity, shade.Opacity);
            Assert.Equal(1d, play.Opacity);
            Assert.Equal(running + 2, FeedbackMotion.Running);
            Native.PointerPosition = new NativePoint { X = 1, Y = 1 };
            shell.ExitPanel();
            PreviewClock.Now += 160;
            shell.CloseTimer.Fire();
            Assert.False(shell.Visible);
            Assert.True(!play.IsHitTestVisible && play.Opacity == 0 && shade.Opacity == 0);
            Assert.False(HoverMask.TryGet(shade, out _));
            Assert.True(!image.WatchingArrival && image.Source is null);
            Assert.Equal(running, FeedbackMotion.Running);
            Assert.Equal(0, shell.Played.Count);
        });
        TestAsync("侧栏播放键与遮罩只在鼠标越界时接续，卸载和旧入口不再接管命中", async () =>
        {
            using var fixture = new AnonymousFixture();
            var shell = fixture.Shell;
            await shell.Show(fixture.Anchors.Movies);
            var cover = (Grid)shell.LibraryPreviewCovers.Children.OfType<StackPanel>().First().Children.First();
            var shade = PreviewTree.Descendants(cover).OfType<Border>().Single();
            var play = PlayButtons(shell.LibraryPreviewCovers).First();
            var started = FeedbackMotion.Started;
            var running = FeedbackMotion.Running;
            cover.Enter(PointerEvent(PointerDeviceType.Touch));
            Assert.Equal(started, FeedbackMotion.Started);
            cover.Enter(PointerEvent());
            cover.Enter(PointerEvent());
            cover.Exit(PointerEvent(position: new(1, 1)));
            Assert.Equal(started + 2, FeedbackMotion.Started);
            Assert.True(play.IsHitTestVisible && !play.IsTabStop);
            cover.Exit(PointerEvent(position: new(-1, 5)));
            Assert.False(play.IsHitTestVisible);
            cover.Enter(PointerEvent());
            Assert.Equal(started + 6, FeedbackMotion.Started);
            Assert.Equal(running + 2, FeedbackMotion.Running);
            cover.RaiseUnloaded();
            Assert.Equal(running, FeedbackMotion.Running);
            Assert.True(play.Opacity == 0 && shade.Opacity == 0 && !play.IsHitTestVisible);
            cover.Enter(PointerEvent());
            shell.Hide();
            cover.IsLoaded = true;
            cover.Enter(PointerEvent());
            Assert.Equal(started + 6, FeedbackMotion.Started);
            Assert.False(play.IsHitTestVisible);
        });
        foreach (var type in new[] { EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Season, EmbyItemType.Episode, EmbyItemType.Video })
        {
            TestAsync("封面Click交给OpenItem且先收起，不直接播放/" + type, async () =>
            {
                using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies;
                f.Http.Items["movies"] = [AnonymousFixture.Media("open", type)];
                s.At(a, 0);
                await s.Show(a);
                var details = OpenButtons(s.LibraryPreviewCovers).Single();
                Assert.Equal("SidebarLibraryPreviewOpen_0", details.AutomationId);
                Assert.Equal("查看匿名媒体 open详情", details.AutomationName);
                Assert.Equal(Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Control, details.AccessibilityView);
                var item = (EmbyItem)details.Tag!; details.Invoke();
                Assert.True(ReferenceEquals(item, s.Opened.Single())); Assert.Equal(type, s.Opened.Single().Type);
                Assert.True(ReferenceEquals(item.Source?.UserStateOwner, f.Source.UserStateOwner));
                Assert.Equal(0, s.Played.Count);
                Assert.True(s.PreviewWasClosedOnOpen); Assert.False(s.Visible); Assert.True(s.Suppressed(a));
            });
            TestAsync("鼠标悬停显示遮罩与兄弟播放键，播放不会连带打开详情/" + type, async () =>
            {
                using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies;
                f.Http.Items["movies"] = [AnonymousFixture.Media("play", type)];
                s.At(a, 0);
                await s.Show(a);
                var play = PlayButtons(s.LibraryPreviewCovers).Single();
                var details = OpenButtons(s.LibraryPreviewCovers).Single();
                var cover = (Grid)s.LibraryPreviewCovers.Children.OfType<StackPanel>().Single().Children.First();
                var shade = PreviewTree.Descendants(cover).OfType<Border>().Single();
                Assert.Equal("SidebarLibraryPreviewPlay_0", play.AutomationId);
                Assert.Equal("播放：匿名媒体 play", play.AutomationName);
                Assert.Equal(Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Control, play.AccessibilityView);
                Assert.False(play.IsTabStop); Assert.False(play.IsHitTestVisible);
                Assert.Equal(0d, shade.Opacity); Assert.Equal(0d, play.Opacity);
                Assert.True(cover.Children.Contains(details) && cover.Children.Contains(play));
                Assert.False(((Grid)details.Content!).Children.Contains(play));

                cover.Enter(PointerEvent());
                Assert.Equal(0.78, shade.Opacity); Assert.Equal(1d, play.Opacity); Assert.True(play.IsHitTestVisible);
                cover.Exit(PointerEvent(position: new Windows.Foundation.Point(10, 10)));
                Assert.Equal(1d, play.Opacity); Assert.True(play.IsHitTestVisible);
                cover.Exit(PointerEvent(position: new Windows.Foundation.Point(-1, -1)));
                Assert.Equal(0d, shade.Opacity); Assert.Equal(0d, play.Opacity); Assert.False(play.IsHitTestVisible);
                cover.Enter(PointerEvent(PointerDeviceType.Touch));
                Assert.Equal(0d, shade.Opacity); Assert.Equal(0d, play.Opacity);

                cover.Enter(PointerEvent());
                var item = (EmbyItem)play.Tag!; play.Invoke();
                Assert.True(ReferenceEquals(item, s.Played.Single())); Assert.Equal(type, s.Played.Single().Type);
                Assert.True(ReferenceEquals(item.Source?.UserStateOwner, f.Source.UserStateOwner));
                Assert.Equal(0, s.Opened.Count);
                Assert.True(s.PreviewWasClosedOnPlay); Assert.False(s.Visible); Assert.True(s.Suppressed(a));
            });
        }
        TestAsync("不可播放条目仍可打开，展示条目保留普通封面且不创建无效按钮", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies;
            var display = AnonymousFixture.Media("display", EmbyItemType.Movie); display.IsDisplayOnly = true;
            f.Http.Items["movies"] = [AnonymousFixture.Media("folder", EmbyItemType.Folder), AnonymousFixture.Media("person", EmbyItemType.Person), display];
            // IsDisplayOnly is local presentation state, not serialized by the server.
            await s.Show(a);
            Assert.Equal(3, s.LibraryPreviewCovers.Children.OfType<StackPanel>().Count());
            Assert.Equal(3, OpenButtons(s.LibraryPreviewCovers).Count());
            Assert.Equal(1, PlayButtons(s.LibraryPreviewCovers).Count());
            Assert.True(s.LibraryPreviewCovers.Children.OfType<StackPanel>().Take(2).All(cell => cell.Children.First() is Grid));
            var folderCover = (Grid)s.LibraryPreviewCovers.Children.OfType<StackPanel>().First().Children.First();
            var folderShade = PreviewTree.Descendants(folderCover).OfType<Border>().Single();
            folderCover.Enter(PointerEvent()); Assert.Equal(0.78, folderShade.Opacity);
            folderCover.Exit(PointerEvent(position: new Windows.Foundation.Point(-1, -1))); Assert.Equal(0d, folderShade.Opacity);
            var frame = s.Create(display, s.CurrentLoad!).Frame; Assert.True(frame is Border);
            OpenButtons(s.LibraryPreviewCovers).First().Invoke();
            Assert.Equal("folder", s.Opened.Single().Id); Assert.Equal(0, s.Played.Count);
        });
        foreach (var action in new[] { "open", "play" })
            TestAsync("切换默认来源后封面仍使用原账号，不回退当前账号/" + action, async () =>
            {
                using var f = new AnonymousFixture(); var s = f.Shell; var a = f.Anchors.Movies;
                await s.Show(a);
                var button = action == "open" ? OpenButtons(s.LibraryPreviewCovers).First() : PlayButtons(s.LibraryPreviewCovers).First();
                var other = f.AddSource("source-b"); Assert.True(f.Session.SelectSource(other));
                Assert.True(f.Source.IsAvailable); button.Invoke();
                var item = action == "open" ? s.Opened.Single() : s.Played.Single();
                Assert.True(ReferenceEquals(item.Source?.UserStateOwner, f.Source.UserStateOwner));
            });
        TestAsync("失效来源的详情与播放Button都禁止调用", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell;
            await s.Show(f.Anchors.Movies);
            var details = OpenButtons(s.LibraryPreviewCovers).First(); var play = PlayButtons(s.LibraryPreviewCovers).First();
            f.Session.SignOut(); Assert.False(f.Source.IsAvailable);
            details.Invoke(); play.Invoke(); Assert.Equal(0, s.Opened.Count); Assert.Equal(0, s.Played.Count);
        });
        TestAsync("关闭、替换库或移出Children后的旧Button不得打开或播放", async () =>
        {
            foreach (var action in new[] { "hide", "replace", "remove", "rebuild" })
            {
                using var f = new AnonymousFixture(); var s = f.Shell;
                await s.Show(f.Anchors.Movies);
                var details = OpenButtons(s.LibraryPreviewCovers).First(); var play = PlayButtons(s.LibraryPreviewCovers).First();
                if (action == "hide") s.Hide();
                if (action == "replace") await s.Show(f.Anchors.Series);
                if (action == "remove") ((Grid)((StackPanel)s.LibraryPreviewCovers.Children.First()).Children.First()).Children.Clear();
                if (action == "rebuild") s.RebuildBoundary();
                details.Invoke(); play.Invoke();
                Assert.Equal(0, s.Opened.Count, action); Assert.Equal(0, s.Played.Count, action);
            }
        });
    }

    private static void RegisterOwnershipTests()
    {
        TestAsync("查询在飞时关闭会取消load，晚返不能恢复封面", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell;
            var reply = new TaskCompletionSource<System.Net.Http.HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken requestToken = default;
            System.Net.Http.HttpRequestMessage? held = null;
            f.Http.Override = (request, token) => { held = request; requestToken = token; return reply.Task; };
            var showing = s.Show(f.Anchors.Movies); var load = s.CurrentLoad!;
            Assert.True(s.Visible); Assert.True(s.LibraryPreviewLoading.IsActive);
            s.Hide(); Assert.True(load.IsCancellationRequested); Assert.True(requestToken.IsCancellationRequested);
            reply.SetResult(f.Http.Reply(held!)); await showing;
            Assert.False(s.Visible); Assert.Equal(0, s.LibraryPreviewCovers.Children.Count);
        });
        TestAsync("旧库查询晚返不能覆盖新库标题、tag或封面", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell;
            var reply = new TaskCompletionSource<System.Net.Http.HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            System.Net.Http.HttpRequestMessage? held = null;
            f.Http.Override = (request, _) => { held = request; return reply.Task; };
            var old = s.Show(f.Anchors.Movies); var oldLoad = s.CurrentLoad!;
            f.Http.Override = null; await s.Show(f.Anchors.Series); Assert.True(oldLoad.IsCancellationRequested);
            reply.SetResult(f.Http.Reply(held!)); await old;
            Assert.Equal(f.Anchors.Series.Tag, s.DisplayedTag); Assert.Equal("匿名剧集库", s.LibraryPreviewTitle.Text);
            Assert.Equal(3, OpenButtons(s.LibraryPreviewCovers).Count());
            Assert.True(OpenButtons(s.LibraryPreviewCovers).All(button => ((EmbyItem)button.Tag!).Id != "movie-a"));
        });
        foreach (var subscription in new[] { false, true })
            foreach (var entering in new[] { false, true })
                TestAsync($"侧栏预览只淡入面板落定后到达的图片，换库即断开，订阅={subscription} 入场中={entering}", async () =>
                {
                    using var f = new AnonymousFixture(); var s = f.Shell;
                    await s.Show(f.Anchors.Movies);
                    s.Motion!.Entering = entering;
                    var button = OpenButtons(s.LibraryPreviewCovers).First();
                    var grid = (Grid)button.Content!;
                    var picture = grid.Children.OfType<Image>().Single();
                    var placeholder = grid.Children.OfType<FontIcon>().Single();
                    Assert.True(picture.WatchingArrival && picture.Source is null);
                    if (subscription) await s.LoadSubscription(picture, placeholder, Task.FromResult(new byte[] { 1 }));
                    else await s.LoadImage(picture, placeholder, (EmbyItem)button.Tag!, f.Source, s.CurrentLoad!, f.Images());
                    Assert.NotNull(picture.Source);
                    Assert.Equal(!entering, picture.WatchedOnSet);
                    Assert.Equal(Visibility.Visible, picture.Visibility);
                    Assert.Equal(Visibility.Collapsed, placeholder.Visibility);
                    s.Motion.Entering = false;
                    await s.Show(f.Anchors.Series);
                    Assert.False(picture.WatchingArrival);
                    Assert.Null(picture.Source);
                });
        TestAsync("订阅预览只请求绝对 HTTP 海报地址，传给图片代理前保留 URI 规范化", async () =>
        {
            using var f = new AnonymousFixture();
            await f.Shell.Show(f.Anchors.Movies);
            var requested = new List<string>();
            foreach (var address in new string?[]
            {
                null, "", "/poster", "file:///poster.png", "data:image/png;base64,QQ==",
                "HTTPS://FIXTURE.invalid/a b.png", "http://fixture.invalid/poster"
            })
            {
                var picture = new Image();
                await f.Shell.LoadSubscription(picture, new FontIcon(), address, (url, _) =>
                {
                    requested.Add(url);
                    return Task.FromResult(new byte[] { 1 });
                });
                Assert.Equal(address?.StartsWith("http", StringComparison.OrdinalIgnoreCase) == true, picture.Source is not null);
            }
            Assert.True(requested.SequenceEqual(new[] { "https://fixture.invalid/a%20b.png", "http://fixture.invalid/poster" }));
        });
        TestAsync("订阅预览关闭后返回的字节不进入解码，也不启动淡入", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell;
            await s.Show(f.Anchors.Movies);
            var picture = new Image();
            var bytes = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var decoded = 0;
            PosterLoader.Decode = (_, _) => { decoded++; return Task.FromResult<Bitmap?>(new()); };
            var pending = s.LoadSubscription(picture, new FontIcon(), bytes.Task);
            s.Hide();
            bytes.SetResult([1]);
            await pending;
            Assert.Equal(0, decoded);
            Assert.False(picture.WatchingArrival);
            Assert.Null(picture.Source);
        });
        TestAsync("图片解码在飞时关闭取消且晚返不会填回已释放Image", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell;
            await s.Show(f.Anchors.Movies); var button = OpenButtons(s.LibraryPreviewCovers).First();
            var grid = (Grid)button.Content!; var picture = grid.Children.OfType<Image>().Single();
            var placeholder = grid.Children.OfType<FontIcon>().Single(); var item = (EmbyItem)button.Tag!;
            var decode = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var decoding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            PosterLoader.Decode = (_, _) => { decoding.TrySetResult(); return decode.Task; };
            var load = s.CurrentLoad!; var loading = s.LoadImage(picture, placeholder, item, f.Source, load, f.Images());
            await decoding.Task.WaitAsync(TimeSpan.FromSeconds(5));
            s.Hide(); Assert.True(load.IsCancellationRequested); decode.SetResult(new()); await loading;
            Assert.Null(picture.Source); Assert.Equal(Visibility.Collapsed, picture.Visibility);
        });
        TestAsync("未取消但已换属主的图片返回也不能填回旧Image", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell;
            await s.Show(f.Anchors.Movies); var button = OpenButtons(s.LibraryPreviewCovers).First();
            var grid = (Grid)button.Content!; var picture = grid.Children.OfType<Image>().Single();
            var placeholder = grid.Children.OfType<FontIcon>().Single(); var item = (EmbyItem)button.Tag!;
            var decode = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var decoding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            PosterLoader.Decode = (_, _) => { decoding.TrySetResult(); return decode.Task; };
            using var old = new CancellationTokenSource(); s.ReplaceLoadBoundary(old);
            var loading = s.LoadImage(picture, placeholder, item, f.Source, old, f.Images());
            await decoding.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var current = new CancellationTokenSource(); s.ReplaceLoadBoundary(current);
            Assert.False(old.IsCancellationRequested); decode.SetResult(new()); await loading;
            Assert.Null(picture.Source); Assert.False(s.IsCurrent(old)); Assert.True(s.IsCurrent(current));
            s.Hide();
        });
    }

    private static void RegisterProbeTests()
    {
        TestAsync("实际探针检查原生封面按钮：正向通过且反例逐项拒绝", async () =>
        {
            foreach (var defect in new[] { "valid", "zero", "two", "name", "id", "tag", "invoke", "title", "missing-title" })
            {
                using var f = new AnonymousFixture(); var s = f.Shell;
                await s.Show(f.Anchors.Movies); var grid = s.LibraryPreviewCovers;
                var button = OpenButtons(grid).First();
                var cell = (StackPanel)grid.Children.First();
                if (defect == "zero") grid.Children.Clear();
                if (defect == "two") grid.Children.RemoveAt(2);
                if (defect == "name") button.AutomationName = "错误名称";
                if (defect == "id") button.AutomationId = "WrongId";
                if (defect == "tag") button.Tag = new object();
                if (defect == "invoke") button.InvokeAvailable = false;
                if (defect == "title") cell.Children.OfType<TextBlock>().Single().Text = "";
                if (defect == "missing-title") cell.Children.Remove(cell.Children.OfType<TextBlock>().Single());
                if (defect == "valid") PreviewProbeContract.Validate(grid);
                else Assert.Throws<InvalidOperationException>(() => PreviewProbeContract.Validate(grid), defect);
            }
        });
    }

    private static void RegisterSubscriptionEntryProbeTests()
    {
        foreach (var calendarShown in new[] { true, false })
            foreach (var libraryCount in new[] { 0, 2 })
                Test($"实际订阅入口探针：日历显示{calendarShown}与{libraryCount}座库仍只统计两条订阅", () =>
                {
                    var (nav, header, calendar) = Fixture(libraryCount);
                    calendar.Visibility = calendarShown ? Visibility.Visible : Visibility.Collapsed;
                    var rows = SidebarEntryProbeContract.Validate(nav, header, libraryCount);
                    Assert.Equal(libraryCount + 2, rows.Length);
                    Assert.False(rows.Contains(calendar));
                    Assert.True(nav.MenuItems.IndexOf(calendar) < nav.MenuItems.IndexOf(header));
                });

        foreach (var defect in new[] { "missing-movies", "missing-series", "duplicate-movies", "before-header", "swapped-subscriptions", "library-after-subscriptions" })
            Test($"实际订阅入口探针：仍拒绝{defect}", () =>
            {
                var (nav, header, _) = Fixture(1);
                NavigationViewItem Item(string tag) => nav.MenuItems.OfType<NavigationViewItem>()
                    .Single(item => item.Tag as string == tag);
                var movies = Item(HomeLayout.MoviePilotMovies);
                var series = Item(HomeLayout.MoviePilotSeries);
                switch (defect)
                {
                    case "missing-movies": nav.MenuItems.Remove(movies); break;
                    case "missing-series": nav.MenuItems.Remove(series); break;
                    case "duplicate-movies": nav.MenuItems.Add(new NavigationViewItem { Tag = HomeLayout.MoviePilotMovies }); break;
                    case "before-header":
                        nav.MenuItems.Remove(movies);
                        nav.MenuItems.Insert(nav.MenuItems.IndexOf(header), movies);
                        break;
                    case "swapped-subscriptions":
                        nav.MenuItems.Remove(series);
                        nav.MenuItems.Insert(nav.MenuItems.IndexOf(movies), series);
                        break;
                    case "library-after-subscriptions":
                        var library = Item("library:anonymous-0");
                        nav.MenuItems.Remove(library);
                        nav.MenuItems.Add(library);
                        break;
                }
                Assert.Throws<InvalidOperationException>(() => SidebarEntryProbeContract.Validate(nav, header, 1));
            });

        Test("订阅入口判据只认两把真实钥匙，日历和未知前缀不属于订阅排序", () =>
        {
            Assert.True(HomeLayout.IsMoviePilot(HomeLayout.MoviePilotMovies));
            Assert.True(HomeLayout.IsMoviePilot(HomeLayout.MoviePilotSeries));
            Assert.False(HomeLayout.IsMoviePilot("moviepilot:calendar"));
            Assert.False(HomeLayout.IsMoviePilot("moviepilot:unknown"));
        });

        static (NavigationView Nav, NavigationViewItemHeader Header, NavigationViewItem Calendar) Fixture(int libraries)
        {
            var nav = new NavigationView();
            var calendar = new NavigationViewItem { Tag = "moviepilot:calendar", Content = "日历" };
            var header = new NavigationViewItemHeader { Content = "媒体库" };
            nav.MenuItems.Add(new NavigationViewItem { Tag = "home" });
            nav.MenuItems.Add(calendar);
            nav.MenuItems.Add(header);
            for (var index = 0; index < libraries; index++)
                nav.MenuItems.Add(new NavigationViewItem { Tag = "library:anonymous-" + index });
            nav.MenuItems.Add(new NavigationViewItem { Tag = HomeLayout.MoviePilotMovies });
            nav.MenuItems.Add(new NavigationViewItem { Tag = HomeLayout.MoviePilotSeries });
            return (nav, header, calendar);
        }
    }

    private static void RegisterMotionTests()
    {
        TestAsync("进出沿图标栏横向：从栏边往右滑入，往左淡回栏边，途中不压栏", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell;
            await s.Show(f.Anchors.Movies);
            Assert.Null(s.LibraryPreviewPanel.RenderTransform, "外壳自己给面板装了拉伸变换，打开时字和封面会被压扁一瞬");
            var motion = MotionOf(s);
            Assert.True(motion.Horizontal, "预览面板没有沿图标栏横向进出");
            var left = s.LibraryPreviewPanel.Margin.Left;
            var enter = motion.Calls.Last();
            s.Hide();
            var exit = motion.Calls.Last();
            Assert.Equal(("Enter", SurfaceMotion.EnterMilliseconds), (enter.Kind, enter.Milliseconds));
            Assert.Equal(("Exit", SurfaceMotion.ExitMilliseconds), (exit.Kind, exit.Milliseconds));
            // 位移为负从左侧来、往左去；滑到起点或终点时左沿最多贴着栏边（栏宽 56，面板摆在 64）。
            foreach (var (kind, _, offset) in new[] { enter, exit })
            {
                Assert.True(offset < 0, $"{kind} 没有沿栏的方向往左");
                Assert.True(left + offset >= s.SidebarHost.ActualWidth,
                    $"{kind} 途中压进图标栏：左沿 {left}，位移 {offset}，栏宽 {s.SidebarHost.ActualWidth}");
            }
            Assert.False(s.Visible);
            Assert.Equal(0, s.LibraryPreviewCovers.Children.Count);
        });
        TestAsync("收起先淡出：面板留在屏上但不接指针，封面留到淡完；加载、锚点与计时当场作废", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell;
            await s.Show(f.Anchors.Movies);
            Assert.Equal(3, s.LibraryPreviewCovers.Children.Count);
            if (s.Motion is { } held) held.HoldExit = true;
            s.Hide();
            Assert.True(s.Visible, "收起时面板当场消失，没有淡出");
            Assert.False(s.LibraryPreviewPanel.IsHitTestVisible, "淡出途中的面板仍接指针");
            Assert.Equal(3, s.LibraryPreviewCovers.Children.Count);
            Assert.Null(s.CurrentLoad);
            Assert.Null(s.DisplayedTag);
            Assert.Null(s.DisplayedAnchor);
            Assert.False(s.OpenTimer.IsRunning);
            Assert.False(s.CloseRunning);

            MotionOf(s).Land();
            Assert.False(s.Visible);
            Assert.True(s.LibraryPreviewPanel.IsHitTestVisible, "收起后没有恢复命中，下次打开点不动");
            Assert.Equal(0, s.LibraryPreviewCovers.Children.Count);
        });
        TestAsync("淡出途中再收起、指针离开面板都不另起一段", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell;
            await s.Show(f.Anchors.Movies);
            var motion = MotionOf(s);
            motion.HoldExit = true;
            s.Hide();
            s.Hide();
            Native.PointerPosition = new NativePoint { X = 1, Y = 1 };
            s.ExitPanel();
            Assert.False(s.CloseRunning, "淡出途中又排了一次收起");
            Assert.Equal(1, motion.Calls.Count(call => call.Kind == "Exit"));
            Assert.True(motion.IsAnimating);

            motion.Land();
            Assert.False(s.Visible);
        });
        TestAsync("淡出途中打开另一个库：从当前帧接回，旧的落定不再收起新面板", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell;
            await s.Show(f.Anchors.Movies);
            var motion = MotionOf(s);
            motion.HoldExit = true;
            s.Hide();
            await s.Show(f.Anchors.Series);
            Assert.True(s.Visible);
            Assert.True(s.LibraryPreviewPanel.IsHitTestVisible, "接回显示后面板仍不接指针");
            Assert.True(motion.IsShown);
            Assert.False(motion.IsAnimating, "接回显示没有作废淡出的落定");
            // 淡出途中不先复位：显示从屏上此刻那一帧接回，不闪回透明再滑一遍。
            Assert.Equal("Enter Exit Enter", string.Join(' ', motion.Calls.Select(call => call.Kind)));

            motion.Land();
            Assert.True(s.Visible, "旧的退场落定把新打开的面板收掉了");
            Assert.Equal(f.Anchors.Series.Tag, s.DisplayedTag);
            Assert.Equal(3, s.LibraryPreviewCovers.Children.Count);
        });
        TestAsync("面板摆着时换库：内容当场换掉，整块从栏边重新滑入", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell;
            await s.Show(f.Anchors.Movies);
            var motion = MotionOf(s);
            await s.Show(f.Anchors.Series);
            Assert.Equal("Enter Collapse Enter", string.Join(' ', motion.Calls.Select(call => call.Kind)));
            Assert.Equal(motion.Calls[0], motion.Calls.Last(), "换库后的滑入与第一次打开不一样");
            Assert.True(s.Visible);
            Assert.Equal(f.Anchors.Series.Tag, s.DisplayedTag);
        });
        TestAsync("当场收起不等淡出，淡出途中改成当场收起也立即落定", async () =>
        {
            using var f = new AnonymousFixture(); var s = f.Shell;
            await s.Show(f.Anchors.Movies);
            var motion = MotionOf(s);
            motion.HoldExit = true;
            s.HideNow();
            Assert.False(s.Visible);
            Assert.False(motion.IsAnimating);
            Assert.Equal(0, s.LibraryPreviewCovers.Children.Count);

            await s.Show(f.Anchors.Movies);
            s.Hide();
            Assert.True(s.Visible);
            s.HideNow();
            Assert.False(s.Visible);
            Assert.False(motion.IsAnimating);
            Assert.True(s.LibraryPreviewPanel.IsHitTestVisible);
            Assert.Equal(0, s.LibraryPreviewCovers.Children.Count);
        });
        Test("外壳离树时预览当场收起，不留一段离树的淡出", () =>
        {
            var sidebar = ReadSource("Views/ShellPage.Sidebar.cs");
            var unloaded = Between(sidebar, "        Unloaded += (_, _) =>", "    private void OnSidebarPreferencesChanged(");
            Assert.Contains("HideLibraryPreviewNow();", unloaded);
        });
    }

    private static SurfaceMotion MotionOf(ShellPage shell)
    {
        var motion = shell.Motion;
        Assert.True(motion is not null, "预览面板的进出没有交给 SurfaceMotion");
        return motion!;
    }

    private static void RegisterWiringTests()
    {
        Test("图标栏实屏探针仅在允许鼠标的分区通过真实停驻、晚图、悬停和移出验收", () =>
        {
            Assert.Contains("SidebarPreviewPointerAsync, 45, section: ShellProbeSections.SidebarPointer, requiresPointer: true)",
                ReadSource("ShellNavigationProbe.cs"));
            var source = ReadSource("ShellNavigationProbe.Sidebar.cs");
            var pointer = Between(source, "    private async Task CheckSidebarPreviewPointerAsync(",
                "    private async Task InspectSubscriptionPreviewAsync(");
            Assert.Contains("new ShellProbePointer(", pointer);
            Assert.Contains("pointer.TryMove(", pointer);
            Assert.Contains("pointer.Pin(", pointer);
            Assert.Contains("pointer.CheckPosition()", pointer);
            Assert.Contains("VisualTreeHelper.FindElementsInHostCoordinates(", pointer);
            Assert.Contains("await CheckDelayedArtworkAsync(", pointer);
            Assert.Contains("HoldPreviewInput", pointer);
            var capture = ReadSource("ShellNavigationProbe.cs");
            var tips = Between(capture, "    private void CloseToolTipsAndParkPointer()", "    private static bool IsFocusVisualPopup(");
            var close = tips.IndexOf("tip.IsOpen = false;", StringComparison.Ordinal);
            var hold = tips.IndexOf("if (_heldCapturePointer is { } held)", StringComparison.Ordinal);
            var park = tips.IndexOf("pointer.Park(", StringComparison.Ordinal);
            Assert.True(close >= 0 && close < hold && hold < park);
            Assert.Contains("held.CheckPosition()", tips[hold..park]);
            Assert.Contains("return;", tips[hold..park]);
            var acquire = pointer.IndexOf("_heldCapturePointer = pointer;", StringComparison.Ordinal);
            var late = pointer.IndexOf("await CheckDelayedArtworkAsync(", StringComparison.Ordinal);
            var release = pointer.IndexOf("_heldCapturePointer = null;", StringComparison.Ordinal);
            Assert.True(acquire >= 0 && acquire < late && late < release);
            Assert.Contains("finally", pointer[late..release]);
            Assert.Contains("pointer.Dispose()", pointer[release..]);
            Assert.Contains("pointer.Owns(", pointer);
            var delivery = ReadSource("ShellNavigationProbe.EpisodeSearch.cs");
            Assert.Contains("verifyHost?.Invoke()", delivery);
            Assert.Contains("await SaveArtworkFrameAsync(", delivery);
            Assert.Contains("await FreezeAsync(entering: false)", pointer);
            Assert.Contains("await CaptureAsync(\"reverse\")", pointer);
            Assert.Contains("HomeMotion.ApplyPreference(false);", pointer);
            Assert.Contains("!HoverMask.TryGet(shade, out _)", pointer);
            Assert.Contains("sidebar-preview-pointer.json", pointer);
            Assert.DoesNotContain("ShowLibraryPreviewAsync", pointer);
            Assert.DoesNotContain("HideLibraryPreview", pointer);
            Assert.DoesNotContain(".Click()", pointer);
            Assert.DoesNotContain(".Invoke()", pointer);
        });
        Test("预览晚图和遮罩折返拍屏关闭提示但不移开光标，离开后恢复普通拍屏", () =>
        {
            var capture = ReadSource("ShellNavigationProbe.cs");
            var tips = Between(capture, "    private void CloseToolTipsAndParkPointer()", "    private static bool IsFocusVisualPopup(");
            var close = tips.IndexOf("popup.IsOpen = false;", StringComparison.Ordinal);
            var hold = tips.IndexOf("if (_heldCapturePointer is { } held)", StringComparison.Ordinal);
            var park = tips.IndexOf("pointer.Park(", StringComparison.Ordinal);
            Assert.True(close >= 0 && close < hold && hold < park);
            Assert.Contains("held.CheckPosition()", tips[hold..park]);
            Assert.Contains("return;", tips[hold..park]);
            var settle = Between(capture, "    private async Task SettleUnexpectedPopupsAsync(", "    private ProbePopup[] OpenProbePopups(");
            Assert.Contains("ProbeCaptureGuard.RequireOnlyPopups(open, allowed);", settle);
            Assert.Contains("CloseToolTipsAndParkPointer();", settle);

            var pointer = Between(ReadSource("ShellNavigationProbe.Sidebar.cs"), "    private async Task CheckSidebarPreviewPointerAsync(",
                "    private async Task InspectSubscriptionPreviewAsync(");
            var acquire = pointer.IndexOf("_heldCapturePointer = pointer;", StringComparison.Ordinal);
            var late = pointer.IndexOf("await CheckDelayedArtworkAsync(", StringComparison.Ordinal);
            var last = pointer.IndexOf("await CaptureAsync(\"disabled\")", StringComparison.Ordinal);
            var release = pointer.IndexOf("_heldCapturePointer = null;", StringComparison.Ordinal);
            Assert.True(acquire >= 0 && acquire < late && late < last && last < release);
            Assert.Contains("await CaptureAsync(\"reverse\")", pointer[late..last]);
            Assert.Contains("finally", pointer[last..release]);
            Assert.Contains("pointer.Dispose()", pointer[release..]);
            Assert.Contains("_heldCapturePointer?.CheckPosition();", pointer[..acquire]);
        });
        Test("侧栏库重建接线：已处理的Moved仍进入静止计时，每项都有独立状态", () =>
        {
            var preview = ReadSource("Views/ShellPage.LibraryPreview.cs");
            var initialize = Between(preview, "    private void InitializeLibraryPreview()", "    private void OnSidebarLibraryPointerEntered(");
            Assert.Contains("Sidebar.AddHandler(PointerPressedEvent, new PointerEventHandler(OnSidebarPreviewPointerPressed), true);", initialize);
            // 库项与两条订阅入口共用同一套接线（提示占位 + 三只指针事件），订阅项在初始化时也登记进计时表。
            var attach = Between(preview, "    private void AttachSidebarPreviewItem(", "    private void TrackPreviewItem(");
            Assert.Contains("item.AddHandler(PointerMovedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(OnSidebarLibraryPointerMoved), true);", attach);
            Assert.Contains("item.PointerEntered += OnSidebarLibraryPointerEntered;", attach);
            Assert.Contains("item.PointerExited += OnSidebarLibraryPointerExited;", attach);
            Assert.Contains("ToolTipService.SetToolTip(item", attach);
            Assert.Contains("AttachSidebarPreviewItem(item);", initialize);
            Assert.Contains("TrackPreviewItem(item);", initialize);
            var sidebar = ReadSource("Views/ShellPage.Sidebar.cs");
            var rebuild = Between(sidebar, "    private void RebuildSidebarLibraries()", "    private void OnSidebarItemInvoked(");
            Assert.Contains("AttachSidebarPreviewItem(item);", rebuild);
            Assert.Contains("TrackPreviewItem(item);", rebuild);
            Assert.True(rebuild.IndexOf("HideLibraryPreview();", StringComparison.Ordinal)
                < rebuild.IndexOf("_previewDwells.Clear();", StringComparison.Ordinal));
            // 订阅项不重建，清空计时表之后必须登记回来，否则它们从此不再响应悬停。
            Assert.True(rebuild.IndexOf("_previewDwells.Clear();", StringComparison.Ordinal)
                < rebuild.IndexOf("TrackPreviewItem(SidebarMoviePilotMovies);", StringComparison.Ordinal));
            Assert.True(rebuild.IndexOf("TrackPreviewItem(SidebarMoviePilotSeries);", StringComparison.Ordinal)
                < rebuild.IndexOf("foreach (var item in _sidebarLibraries.Values)", StringComparison.Ordinal));
            Assert.True(rebuild.IndexOf("TrackPreviewItem(item);", StringComparison.Ordinal)
                < rebuild.IndexOf("Sidebar.MenuItems.Insert(at++, item);", StringComparison.Ordinal));
        });
        Test("导航Invoke和SelectionChanged先抑制实际目标预览再切换目的地", () =>
        {
            var sidebar = ReadSource("Views/ShellPage.Sidebar.cs");
            var invoked = Between(sidebar, "    private void OnSidebarItemInvoked(", "    private void OnSidebarSelectionChanged(");
            Assert.Contains("SuppressLibraryPreview(args.InvokedItemContainer as NavigationViewItem);", invoked);
            Assert.True(invoked.IndexOf("SuppressLibraryPreview(", StringComparison.Ordinal)
                < invoked.IndexOf("GoToSidebarDestination(tag);", StringComparison.Ordinal));
            var selected = Between(sidebar, "    private void OnSidebarSelectionChanged(", "    private void GoToSidebarDestination(");
            Assert.Contains("SuppressLibraryPreview(args.SelectedItem as NavigationViewItem);", selected);
            Assert.True(selected.IndexOf("if (_syncingSidebar", StringComparison.Ordinal)
                < selected.IndexOf("SuppressLibraryPreview(", StringComparison.Ordinal));
            Assert.True(selected.IndexOf("SuppressLibraryPreview(", StringComparison.Ordinal)
                < selected.IndexOf("GoToSidebarDestination(tag);", StringComparison.Ordinal));
        });
        Test("独立预览探针显式属于Shell分区，宽窄检查共用唯一helper", () =>
        {
            var registration = ReadSource("ShellNavigationProbe.cs").Split('\n')
                .Single(line => line.Contains("SidebarLibraryPreviewAsync", StringComparison.Ordinal));
            Assert.Contains("await CaseAsync(\"侧边栏媒体库预览封面按钮与宽窄布局\", SidebarLibraryPreviewAsync, 30, section: ShellProbeSections.Shell);", registration);
            var probe = ReadSource("ShellNavigationProbe.Sidebar.cs");
            // 2026-12-21 沉浸模式退役：随显示模式切换的大探针 SidebarAsync 已移除，独立预览探针即唯一侧栏预览入口。
            Assert.DoesNotContain("private async Task SidebarAsync()", probe);
            var standalone = Between(probe, "    private async Task SidebarLibraryPreviewAsync()", "    private async Task InspectLibraryPreviewAsync(");
            Assert.DoesNotContain("EnableImmersive", standalone);
            Assert.DoesNotContain(".SidebarMode", standalone);
            Assert.Contains("fixture.Settings.Ui.SidebarExpanded = false;", standalone);
            Assert.DoesNotContain("navView.IsPaneOpen =", standalone);
            Assert.Contains("new[] { 760, 641 }", standalone);
            Assert.Contains("navView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftCompact", standalone);
            Assert.Contains("await InspectLibraryPreviewAsync(shell, fixture, tag, width);", standalone);
            var helper = Between(probe, "    private async Task InspectLibraryPreviewAsync(", "\n}\n");
            Assert.Contains("Call(shell, \"ShowLibraryPreviewAsync\", previewItem, moviesTag)", helper);
            Assert.Contains("Call(shell, \"HideLibraryPreview\");", helper);
            Assert.DoesNotContain("OnSidebarLibraryPointerEntered", helper);
            Assert.DoesNotContain("OnSidebarLibraryPointerExited", helper);
        });
    }

    private static IEnumerable<Button> OpenButtons(Grid covers) => PreviewTree.Descendants(covers).OfType<Button>()
        .Where(button => button.AutomationId?.StartsWith("SidebarLibraryPreviewOpen_", StringComparison.Ordinal) == true);

    private static IEnumerable<Button> PlayButtons(Grid covers) => PreviewTree.Descendants(covers).OfType<Button>()
        .Where(button => button.AutomationId?.StartsWith("SidebarLibraryPreviewPlay_", StringComparison.Ordinal) == true);

    private static PointerRoutedEventArgs PointerEvent(PointerDeviceType type = PointerDeviceType.Mouse,
        Windows.Foundation.Point? position = null)
    {
        var args = new PointerRoutedEventArgs();
        args.Pointer.PointerDeviceType = type;
        if (position is { } point) args.Point.Position = point;
        return args;
    }

    private static string ReadSource(string relative)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (!File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) continue;
            return File.ReadAllText(Path.Combine(directory.FullName, "src", "Momoka.Shell", relative)).Replace("\r\n", "\n");
        }
        throw new InvalidOperationException("Cannot find this fixture's repository root");
    }

    private static string Between(string source, string start, string end)
    {
        var first = source.IndexOf(start, StringComparison.Ordinal);
        if (first < 0 || source.IndexOf(start, first + start.Length, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException("Missing or ambiguous source-wiring start: " + start);
        var last = source.IndexOf(end, first + start.Length, StringComparison.Ordinal);
        if (last < 0 || source.IndexOf(end, last + end.Length, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException("Missing or ambiguous source-wiring end: " + end);
        return source[first..last];
    }
}
