using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Services;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class Program
{
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("源链接音乐页面与Shell导航；Frame/ViewModel是边界，无窗口、登录或媒体请求");
        RegisterPanelShots();
        RegisterProbeFrames();
        foreach (var mode in new[] { NavigationMode.New, NavigationMode.Back, NavigationMode.Forward })
        {
            Test("音乐根页实际导航恢复目的地/" + mode, () =>
            {
                using var fixture = new Fixture(); var page = new MusicLibraryPage();
                var request = fixture.MusicRequest("library:music-root");
                page.VisitForTest(request, mode);
                Assert.False(fixture.SettingsRequested, "打开音乐库列表无需读取播放模式偏好");
                Assert.Equal(request.Tag, page.Tag as string); Assert.True(ReferenceEquals(request, page.RequestForTest));
                Assert.Equal(1, page.ViewModel.Attaches); Assert.Equal(1, page.ViewModel.Reloads); Assert.False(page.ReleasedForTest);
            });
        }
        Test("音乐根页先等首帧，离页时仍在等待的加载不会触发", () =>
        {
            using var queue = new UiQueue();
            queue.Run(async () =>
            {
                using var fixture = new Fixture();
                var oldFrame = new TaskCompletionSource();
                var currentFrame = new TaskCompletionSource();
                var page = new MusicLibraryPage { FirstFrameForTest = oldFrame.Task };
                page.VisitForTest(fixture.MusicRequest("library:music-a"));
                Assert.Equal(0, page.ViewModel.Reloads);
                page.LeaveForTest();

                page.FirstFrameForTest = currentFrame.Task;
                page.VisitForTest(fixture.MusicRequest("library:music-b"));
                oldFrame.SetResult();
                await Task.Yield();
                Assert.Equal("library:music-b", page.Tag as string);
                Assert.Equal(0, page.ViewModel.Reloads);

                currentFrame.SetResult();
                await queue.IdleAsync();
                Assert.Equal(1, page.ViewModel.Reloads);
            });
        });
        Test("音乐Release保留历史Tag，重入容器清掉旧根页Tag", () =>
        {
            using var fixture = new Fixture(); var page = new MusicLibraryPage();
            page.VisitForTest(fixture.MusicRequest("library:music-root"));
            page.LeaveForTest(); Assert.True(page.ReleasedForTest); Assert.Null(page.RequestForTest);
            Assert.Equal("library:music-root", page.Tag as string);
            page.VisitForTest(fixture.MusicRequest(""), NavigationMode.Forward);
            Assert.Equal("", page.Tag as string); Assert.False(page.ReleasedForTest);
        });
        Test("音乐导航离页每次结束墙与曲目图片需求，返回历史重新附加不重建", () =>
        {
            using var fixture = new Fixture();
            var shell = fixture.Shell;
            var request = fixture.MusicRequest("library:music-root");
            shell.AddLibraryForTest(request);
            shell.GoTo(request.Tag);
            var page = (MusicLibraryPage)shell.ContentFrame.Content!;
            Assert.Equal(0, page.ArtworkDetachesForTest);
            Assert.Equal(0, page.TrackArtworkStopsForTest);
            Assert.Equal((0, 0), (page.WallHost.Stops, page.TrackView.Stops));
            shell.GoTo("home");
            Assert.Equal(1, page.ArtworkDetachesForTest);
            Assert.Equal(1, page.TrackArtworkStopsForTest);
            Assert.Equal((1, 1), (page.WallHost.Stops, page.TrackView.Stops));
            Assert.Equal(1, page.ViewModel.Releases);
            shell.BackForTest();
            Assert.True(ReferenceEquals(page, shell.ContentFrame.Content));
            Assert.False(page.ReleasedForTest);
            Assert.Equal(request.Tag, page.Tag as string);
            shell.GoTo("home");
            Assert.Equal(2, page.ArtworkDetachesForTest);
            Assert.Equal(2, page.TrackArtworkStopsForTest);
            Assert.Equal((2, 2), (page.WallHost.Stops, page.TrackView.Stops));
            Assert.Equal(2, page.ViewModel.Releases);
        });
        Test("无有效导航参数不覆盖旧目的地/music", () =>
        {
            using var fixture = new Fixture(); Page page = new MusicLibraryPage();
            page.Tag = "existing"; page.VisitForTest(null); Assert.Equal("existing", page.Tag as string);
        });
        Test("音乐根页真实Shell返回后再次GoTo不重建", () =>
        {
            using var fixture = new Fixture(); var shell = fixture.Shell;
            var request = fixture.MusicRequest("library:music-root"); shell.AddLibraryForTest(request);
            shell.GoTo(request.Tag); var music = (MusicLibraryPage)shell.ContentFrame.Content!;
            shell.LeaveForHomeForTest(); shell.BackForTest();
            Assert.Equal(request.Tag, shell.CurrentForTest);
            var navigations = shell.ContentFrame.Navigations; var backs = shell.ContentFrame.BackStack.Count;
            var forwards = shell.ContentFrame.ForwardStack.Count; var reloads = music.ViewModel.Reloads;
            shell.GoTo(request.Tag);
            Assert.True(ReferenceEquals(music, shell.ContentFrame.Content));
            Assert.Equal(navigations, shell.ContentFrame.Navigations); Assert.Equal(backs, shell.ContentFrame.BackStack.Count);
            Assert.Equal(forwards, shell.ContentFrame.ForwardStack.Count); Assert.Equal(reloads, music.ViewModel.Reloads);
        });
        Test("音乐根页前进恢复后再次GoTo不重建", () =>
        {
            using var fixture = new Fixture(); var shell = fixture.Shell;
            var request = fixture.MusicRequest("library:music-root"); shell.AddLibraryForTest(request);
            shell.GoTo("home"); shell.GoTo(request.Tag); var music = shell.ContentFrame.Content;
            shell.BackForTest(); shell.ForwardForTest(); var count = shell.ContentFrame.Navigations;
            Assert.Equal(request.Tag, shell.CurrentForTest); shell.GoTo(request.Tag);
            Assert.Equal(count, shell.ContentFrame.Navigations); Assert.True(ReferenceEquals(music, shell.ContentFrame.Content));
        });
        Test("音乐容器真实Shell入口仍下钻，返回/前进不冒充根页", () =>
        {
            using var fixture = new Fixture(); var shell = fixture.Shell;
            var request = fixture.MusicRequest("library:music-root"); shell.AddLibraryForTest(request);
            shell.GoTo(request.Tag); var rootPage = shell.ContentFrame.Content;
            shell.OpenMusicContainer(new EmbyItem { Id = "album", Name = "专辑", Type = EmbyItemType.MusicAlbum }, "music-root");
            var childPage = shell.ContentFrame.Content; shell.BackForTest();
            Assert.Equal(request.Tag, shell.CurrentForTest); Assert.True(ReferenceEquals(rootPage, shell.ContentFrame.Content));
            shell.ForwardForTest(); Assert.Null(shell.CurrentForTest); Assert.True(ReferenceEquals(childPage, shell.ContentFrame.Content));
            var count = shell.ContentFrame.Navigations; shell.GoTo(request.Tag);
            Assert.Equal(count + 1, shell.ContentFrame.Navigations);
            Assert.Equal(request.Tag, shell.CurrentForTest);
        });
        Test("Frame返回或前进抛错时外壳不崩且保留当前页", () =>
        {
            using var fixture = new Fixture(); var shell = fixture.Shell;
            var request = fixture.MusicRequest("library:music-root"); shell.AddLibraryForTest(request);
            shell.GoTo("home"); shell.GoTo(request.Tag);
            var current = shell.ContentFrame.Content;
            var tag = shell.CurrentForTest;
            shell.ContentFrame.FailNextBack = true;
            shell.BackForTest();
            Assert.True(ReferenceEquals(current, shell.ContentFrame.Content));
            Assert.Equal(tag, shell.CurrentForTest);
            Assert.Equal(1, shell.ContentFrame.BackStack.Count);
            Assert.Equal(0, shell.ContentFrame.ForwardStack.Count);
            shell.BackForTest();
            Assert.Equal(1, shell.ContentFrame.ForwardStack.Count);
            var home = shell.ContentFrame.Content;
            var homeTag = shell.CurrentForTest;
            shell.ContentFrame.FailNextForward = true;
            shell.ForwardForTest();
            Assert.True(ReferenceEquals(home, shell.ContentFrame.Content));
            Assert.Equal(homeTag, shell.CurrentForTest);
            Assert.Equal(1, shell.ContentFrame.ForwardStack.Count);
            shell.ForwardForTest();
            Assert.Equal(request.Tag, shell.CurrentForTest);
            Assert.True(ReferenceEquals(current, shell.ContentFrame.Content));
        });
        Test("Shell实际AdoptContentTag仅接受非空字符串Tag", () =>
        {
            using var fixture = new Fixture(); var shell = fixture.Shell;
            shell.GoTo("home");
            foreach (var tag in new object?[] { null, "", 3 })
            { shell.ContentFrame.Content!.Tag = tag; shell.AdoptForTest(); Assert.Null(shell.CurrentForTest); }
        });
        return TestHarness.Run();
    }

    private static void RegisterProbeFrames()
    {
        foreach (var gpu in new[] { false, true })
            Test($"导航探针异常退出也恢复精简档与兼容值 {gpu}，提前恢复后再更改也不丢失原值", () =>
            {
                using var prior = new ShellNavigationProbe.ProbeMotionScope();
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, gpu);
                var failure = new InvalidOperationException("fixture");
                var observed = Assert.Catch<InvalidOperationException>(() =>
                {
                    using var scope = new ShellNavigationProbe.ProbeMotionScope();
                    HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, !gpu);
                    Assert.False(scope.IsCurrent);
                    scope.Restore();
                    Assert.True(scope.IsCurrent);
                    HomeMotion.ApplyPreference(UiAnimationLevel.Full, gpu);
                    Assert.False(scope.IsCurrent);
                    throw failure;
                });
                Assert.True(ReferenceEquals(failure, observed));
                Assert.Equal(UiAnimationLevel.Reduced, HomeMotion.PreferenceLevel);
                Assert.Equal(gpu, HomeMotion.GpuPreferenceEnabled);
            });
        Test("匿名库页导航保留请求对象、服务、分类和返回位置", () =>
        {
            using var fixture = new Fixture();
            var library = new ShellNavigationProbe.LibraryFixture(fixture);
            var root = library.LibraryRoot("电视节目", "library-a", "tvshows");
            Assert.Equal(LibrarySection.Items, root.Section);
            var request = root with { Section = LibrarySection.Favorites };
            Assert.Equal(new LibraryRequest
            {
                Services = fixture,
                Title = "电视节目",
                ParentId = "library-a",
                CollectionType = "tvshows",
                Section = LibrarySection.Favorites
            }, request);
            var frame = new Frame();
            Assert.True(ReferenceEquals(ShellNavigationProbe.Open(frame, request), frame.Content));
            request.ScrollOffset = 230;
            ShellNavigationProbe.Open(frame, request);
            Assert.True(ReferenceEquals(request, frame.Request) && ReferenceEquals(request, frame.BackStack.Single().Request));
            Assert.Equal(230d, ((LibraryRequest)frame.Request!).ScrollOffset);
        });
        foreach (var mode in new[] { "未接手", "旧页", "当前页", "释放失败", "清空失败" })
            Test("探针卸载只释放指定页，按需清历史，保留故障/" + mode, () =>
            {
                var probe = new ShellNavigationProbe();
                var frame = probe.Start();
                frame.Navigate(typeof(DetailPage), new object());
                var old = (DetailPage)frame.Content!;
                frame.Navigate(typeof(DetailPage), new object());
                var current = (DetailPage)frame.Content!;
                var owner = mode switch { "未接手" => null, "旧页" => old, _ => current };
                var failure = new InvalidOperationException(mode);
                var clearHistory = mode != "旧页";
                current.Releasing = old.Releasing = () =>
                {
                    Assert.True(probe.Children.Single() == frame && frame.Content == current);
                    if (mode == "释放失败") throw failure;
                };
                frame.Clearing = () =>
                {
                    Assert.True(probe.Children.Single() == frame && frame.BackStack.Count == 1);
                    Assert.True(owner is null || owner.Releases == 1);
                    if (mode == "清空失败") throw failure;
                };
                if (mode is "释放失败" or "清空失败")
                {
                    Assert.Equal(failure, Assert.Catch<InvalidOperationException>(() => probe.Clear(frame, owner, clearHistory)));
                    Assert.True(probe.Children.Single() == frame && frame.Content == current && frame.BackStack.Count == 1);
                }
                else
                {
                    probe.Clear(frame, owner, clearHistory);
                    Assert.True(frame.Content is null && probe.Children.Count == 0);
                    Assert.Equal(clearHistory ? 0 : 1, frame.BackStack.Count);
                }
                Assert.Equal(mode == "旧页" ? 1 : 0, old.Releases);
                Assert.Equal(mode is "当前页" or "清空失败" ? 1 : 0, current.Releases);
                Assert.Equal(0, probe.Sizes.Count);
            });
        Test("探针按夹具建立独立目录，重复进入保留读数并上报路径冲突", () =>
        {
            var probe = new ShellNavigationProbe();
            var paths = probe.Paths("settings");
            Assert.Equal(Path.Combine(Path.GetDirectoryName(probe.Reports)!, "settings"), paths.Root);
            Assert.True(new[] { paths.ImageCacheDirectory, paths.ShaderCacheDirectory, paths.LogDirectory, paths.ScreenshotDirectory }.All(Directory.Exists));
            File.WriteAllText(Path.Combine(paths.Root, "used"), "匿名读数");
            Assert.Equal("匿名读数", File.ReadAllText(Path.Combine(probe.Paths("settings").Root, "used")));
            Assert.Throws<IOException>(() => probe.Paths(Path.Combine("settings", "used")));
        });
        foreach (var fail in new[] { false, true })
        {
            Test("独立探针释放后卸载，恢复偏好后才复位窗口/" + (fail ? "异常" : "正常"), () =>
            {
                var probe = new ShellNavigationProbe();
                var error = new InvalidOperationException("匿名页面检查失败");
                var page = new DetailPage();
                page.Releasing = () => Assert.True(probe.Children.Single() == page && probe.Sizes.Count == 0);
                using (probe.Mount(page, false)) Assert.Equal(0, page.Releases);
                Assert.True(page.Releases == 1 && probe.Children.Count == 0 && probe.Sizes.Count == 0);
                var restored = 0;
                try
                {
                    using var visit = probe.Mount(page, true, () =>
                    {
                        Assert.True(page.Releases == 2 && probe.Children.Count == 0 && probe.Sizes.Count == 0);
                        restored++;
                    });
                    Assert.True(probe.Children.Single() == page && page.Releases == 1);
                    if (fail) throw error;
                }
                catch (InvalidOperationException ex) when (ReferenceEquals(ex, error)) { Assert.True(fail); }
                Assert.True(restored == 1 && probe.Sizes.Single() == (1420, 980, 0));
            });
            Test("详情探针在原框换到特别篇后先释放当前页再卸载/" + (fail ? "异常" : "正常"), () =>
            {
                using var fixture = new Fixture();
                var probe = new ShellNavigationProbe();
                var error = new InvalidOperationException("匿名检查失败");
                var pages = new List<DetailPage>();
                var check = probe.CheckAsync(async frame =>
                {
                    foreach (var id in new[] { "sp-s1-e1", "sp-s0-e1" })
                    {
                        if (pages.Count > 0) pages.Single().Release();
                        var item = new EmbyItem { Id = id };
                        var pending = probe.DetailAsync(frame, fixture, item);
                        var page = (DetailPage)frame.Content!;
                        pages.Add(page);
                        page.Releasing = () => Assert.True(probe.Children.Single() == frame);
                        Assert.Equal(new DetailRequest { Services = fixture, Item = item }, page.NavigationRequest);
                        Assert.False(pending.IsCompleted);
                        page.IsReady = true;
                        Assert.True(ReferenceEquals(page, await pending));
                        Assert.Equal(0, page.Releases);
                    }
                    if (fail) throw error;
                }, restore: fail);
                try { check.GetAwaiter().GetResult(); Assert.False(fail); }
                catch (InvalidOperationException ex) when (ReferenceEquals(ex, error)) { Assert.True(fail); }
                Assert.Equal(2, pages.Count);
                Assert.True(pages.All(p => p.Releases == 1));
                Assert.Equal(0, probe.Children.Count);
                Assert.True(fail ? probe.Sizes.Single() == (1420, 980, 0) : probe.Sizes.Count == 0);
            });
            Test("详情探针写读数后释放当前页面并恢复外框/" + (fail ? "目录缺失" : "正常"), () =>
            {
                var probe = new ShellNavigationProbe();
                var frame = probe.Start();
                frame.Navigate(typeof(DetailPage), new object());
                var page = (DetailPage)frame.Content!;
                const string name = "detail.txt";
                var path = Path.Combine(probe.Reports, name);
                List<string> rows = ["宽窗", "窄窗"];
                if (!fail) Directory.CreateDirectory(probe.Reports);
                page.Releasing = () =>
                {
                    Assert.True(probe.Children.Single() == frame && probe.Sizes.Count == 0);
                    if (!fail) Assert.True(File.ReadAllLines(path).SequenceEqual(rows));
                };
                if (fail) Assert.Throws<DirectoryNotFoundException>(() => probe.Finish(frame, name, rows));
                else probe.Finish(frame, name, rows);
                Assert.Equal(1, page.Releases);
                Assert.True(probe.Sizes.Single() == (1420, 980, 0));
            });
        }
    }

    private static void RegisterPanelShots()
    {
        Test("主页展示：菜单和预览各自选卡，保留无卡提示和成功日志", () =>
        {
            using var fixture = new Fixture();
            var shell = fixture.Shell;
            shell.GoTo("home");
            var home = (HomePage)shell.ContentFrame.Content!;
            var logs = new RingBufferLogSink();
            Log.UseSink(logs);
            try
            {
                foreach (var title in new[] { null, "匿名卡" })
                {
                    home.Title = title;
                    shell.ShowCardMenuAsync().GetAwaiter().GetResult();
                    shell.ShowCardPreviewAsync().GetAwaiter().GetResult();
                }
                Assert.True(home.Shots.SequenceEqual(["menu", "preview", "menu", "preview"]));
                Assert.True(logs.Snapshot().Select(e => e.Message).SequenceEqual([
                    "--show-menu：主页上还没有渲染出卡片", "--show-preview：主页上还没有可预览的卡片",
                    "--show-menu：已弹开「匿名卡」的更多菜单", "--show-preview：已摆出「匿名卡」的封面预览"]));
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });

        foreach (var (flag, show, command, failure) in new (string, Func<ShellPage, Task>, ItemCommand, string)[]
        {
            ("cover", s => s.ShowCoverAsync(), ItemCommand.ChangeCover, "详情页上的面板弹不出来"),
            ("missing", s => s.ShowMissingAsync(), ItemCommand.ViewMissingEpisodes, "这一页上没有「查看遗漏集」"),
            ("identify", s => s.ShowIdentifyAsync(), ItemCommand.Identify, "这一页上没有「识别」"),
            ("refresh", s => s.ShowRefreshAsync(), ItemCommand.RefreshMetadata, "这一页上的刷新表弹不出来")
        })
        {
            Test("详情面板展示：等待导航、失败提示和条目资格/" + flag, () =>
            {
                using var fixture = new Fixture();
                var shell = fixture.Shell;
                var logs = new RingBufferLogSink();
                Log.UseSink(logs);
                try
                {
                    show(shell).GetAwaiter().GetResult();
                    var ready = new TaskCompletionSource();
                    shell.DetailReady = ready.Task;
                    var pending = show(shell);
                    Assert.False(pending.IsCompleted);
                    shell.ContentFrame.Navigate(typeof(DetailPage), new object());
                    var page = (DetailPage)shell.ContentFrame.Content!;
                    ready.SetResult();
                    pending.GetAwaiter().GetResult();
                    Assert.True(logs.Snapshot().Select(e => e.Message).SequenceEqual([
                        $"--show-{flag}：这一刻框里不是详情页", $"--show-{flag}：{failure}"]));
                    page._session = (EmbySession)fixture.GetService(typeof(EmbySession))!;
                    page._images = (EmbyImageStore)fixture.GetService(typeof(EmbyImageStore))!;
                    page._actions = (IShellActions)fixture.GetService(typeof(IShellActions))!;
                    show(shell).GetAwaiter().GetResult();
                    Assert.Equal(0, page.Panels.Count);
                    foreach (var type in new[] { EmbyItemType.Series, EmbyItemType.Season, EmbyItemType.Movie, EmbyItemType.Episode })
                    {
                        page.CurrentItem = new EmbyItem { Id = "anonymous", Type = type };
                        var allowed = command switch
                        {
                            ItemCommand.ViewMissingEpisodes => type is EmbyItemType.Series or EmbyItemType.Season,
                            ItemCommand.Identify => type is EmbyItemType.Movie or EmbyItemType.Series,
                            _ => true
                        };
                        var before = logs.Snapshot().Count;
                        show(shell).GetAwaiter().GetResult();
                        Assert.Equal(before + (allowed ? 0 : 1), logs.Snapshot().Count);
                        Assert.Equal(allowed ? 1 : 0, page.Panels.Count);
                        if (!allowed) continue;
                        var panel = page.Panels.Single();
                        Assert.Equal(command, panel.Command);
                        Assert.True(ReferenceEquals(page.CurrentItem, panel.Card.Item));
                        Assert.Equal(CardSize.PosterWidth, panel.Card.Width);
                        Assert.Equal(command != ItemCommand.ChangeCover, panel.Card.AllowResumeRemoval);
                        page.Panels.Clear();
                    }
                    Assert.True(shell.DetailVisits.SequenceEqual(Enumerable.Repeat(false, 7)));
                    Assert.Equal(0, page.Reloads);
                }
                finally { Log.UseSink(NullLogSink.Instance); }
            });
        }
    }

    private sealed class Fixture : IServiceProvider, IDisposable
    {
        private readonly SettingsStore _store;
        private readonly EmbySession _session;
        private readonly EmbyImageStore _images;
        private readonly ActionsBoundary _actions = new();
        internal ShellPage Shell { get; }
        internal Fixture()
        {
            var path = new AppPaths(Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N")));
            var settings = new AppSettings(); settings.Servers.Clear();
            _store = new SettingsStore(path, PassthroughSecretProtector.Instance);
            var constructor = typeof(EmbySession).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null,
                [typeof(AppSettings), typeof(SettingsStore), typeof(CredentialVault), typeof(DeviceIdentity), typeof(HttpMessageHandler)], null)
                ?? throw new InvalidOperationException("Missing anonymous HTTP session boundary");
            _session = (EmbySession)constructor.Invoke([settings, _store, new CredentialVault(PassthroughSecretProtector.Instance),
                DeviceIdentity.Create("navigation-fixture", "test"), new RejectNetwork()]);
            _images = new EmbyImageStore(_session, Path.Combine(path.Root, "images"));
            Shell = new ShellPage(this, _session);
        }
        internal LibraryRequest MusicRequest(string tag) => new() { Services = this, Title = "匿名音乐库", ParentId = "music-root", CollectionType = "music", Tag = tag };
        public bool SettingsRequested { get; private set; }
        public object? GetService(Type type)
        {
            if (type == typeof(ISettingsService)) SettingsRequested = true;
            return type == typeof(EmbySession) ? _session : type == typeof(EmbyImageStore) ? _images
                : type == typeof(IShellActions) ? _actions : null;
        }
        public void Dispose() => _session.Dispose();
        private sealed class ActionsBoundary : IShellActions { public void SetTitleStrip(TitleStrip strip) { } }
        private sealed class RejectNetwork : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
                throw new InvalidOperationException("Navigation state fixture refuses every HTTP request");
        }
    }
}
