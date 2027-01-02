using System.Collections;
using System.Collections.Specialized;
using Momoka.Emby;
using static Momoka.Tests.LibraryResumePagingTests;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class HomePerformanceTests
{
    public static int Run(string shellPath, string root)
    {
        var shell = new ShellFixture(shellPath, root);
        HomeReactivationTests.Register(shell);
        HomePushRefreshTests.Register(shell, root);
        HomeFnNasTaskTests.Register(shell);
        HomePlexLatestTests.Register(shell);
        Case("聚合主页：库总数和后台检查挂起不阻塞内容可用", async () =>
        {
            using var fixture = new Fixture(shell, 2, secondSource: true);
            fixture.Transport.HomeTotals = new Gate(true);
            fixture.Transport.HomeWatch = new Gate(true);
            var home = fixture.CreateLoadingHome();
            var load = (Task)shell.Invoke(home, "ReloadAsync")!;
            bool ready;
            try
            {
                await fixture.Transport.HomeTotals.Entered.Task;
                await fixture.Transport.HomeWatch.Entered.Task;
                await Task.WhenAny(load, Task.Delay(1000));
                ready = load.IsCompletedSuccessfully && shell.Get<bool>(home, "IsReady")
                    && shell.Get<int>(home, "LoadedCount") == 6;
            }
            finally
            {
                fixture.Transport.HomeTotals.Release.TrySetResult();
                fixture.Transport.HomeWatch.Release.TrySetResult();
                await load;
                await Supplement(home);
                ((IDisposable)home).Dispose();
            }
            Assert.True(ready, "辅助请求仍阻塞可用的继续观看和最近添加");
        });
        Case("聚合主页：刷新保留货架行且不重置集合", async () =>
        {
            foreach (var overlay in new[] { false, true })
            {
                using var fixture = new Fixture(shell, 2, secondSource: true);
                // 压上分支需要实际开启整宽轮播；关闭轮播时 SetLibraryOverlay 必须拒绝上移。
                var home = fixture.CreateLoadingHome(banner: true);
                try
                {
                    await (Task)shell.Invoke(home, "ReloadAsync")!;
                    await Supplement(home);
                    if (overlay) shell.Invoke(home, "SetLibraryOverlay", true);
                    var shelves = shell.Get<object>(home, "Shelves");
                    var before = ((IEnumerable)shelves).Cast<object>().ToArray();
                    var changes = new List<NotifyCollectionChangedAction>();
                    ((INotifyCollectionChanged)shelves).CollectionChanged += (_, args) => changes.Add(args.Action);
                    await (Task)shell.Invoke(home, "ReloadAsync")!;
                    await Supplement(home);
                    Assert.True(before.SequenceEqual(((IEnumerable)shelves).Cast<object>()));
                    Assert.Equal(0, changes.Count, "内容刷新不应移除、重建相同货架行");
                    Assert.Equal(overlay, shell.Get<bool>(home, "LibraryOnBanner"));
                }
                finally { await Supplement(home); ((IDisposable)home).Dispose(); }
            }
        });
        Case("聚合主页：商店和关闭轮播的刷新归还媒体库，切回保留整宽偏好", async () =>
        {
            foreach (var store in new[] { false, true })
            {
                using var fixture = new Fixture(shell, 2, secondSource: true);
                fixture.Settings.Settings.Ui.HomeLibraryPlacement = HomeLibraryPlacement.OnCarousel;
                var home = fixture.CreateLoadingHome(banner: true);
                try
                {
                    await fixture.LoadHome(home);
                    await Supplement(home);
                    var library = shell.Get<object>(home, "LibraryShelf");
                    shell.Invoke(home, "SetLibraryOverlay", true);
                    Assert.True(shell.Get<bool>(home, "LibraryOnBanner"));
                    var shelves = shell.Get<INotifyCollectionChanged>(home, "Shelves");
                    var changes = new List<NotifyCollectionChangedEventArgs>();
                    shelves.CollectionChanged += (_, args) => changes.Add(args);
                    var slow = fixture.Transport.HomeResumeGates["b"] = new Gate(true);
                    var refresh = (Task)shell.Invoke(home, "ReloadAsync")!;
                    try
                    {
                        await slow.Entered.Task;
                        fixture.Settings.Settings.Ui.CarouselLayout = store ? CarouselLayout.Store : CarouselLayout.Full;
                        fixture.Settings.Settings.Ui.ShowHomeBanner = store;
                        // 不调用页面回调：真实刷新挂起后切版，迟到发布也必须把媒体库归还横排。
                        Assert.False(refresh.IsCompleted);
                    }
                    finally { slow.Release.TrySetResult(); await refresh; }
                    await Supplement(home);
                    Assert.False(shell.Get<bool>(home, "LibraryOnBanner"));
                    Assert.Equal(1, Rows(home).Count(row => ReferenceEquals(row, library)));
                    var restored = changes.Single();
                    Assert.Equal(NotifyCollectionChangedAction.Add, restored.Action);
                    Assert.Equal(shell.Get<int>(home, "LibraryFlowIndex"), restored.NewStartingIndex);
                    Assert.True(ReferenceEquals(library, restored.NewItems![0]));
                    shell.Invoke(home, "SetLibraryOverlay", true);
                    Assert.False(shell.Get<bool>(home, "LibraryOnBanner"), "失效的压上请求不能绕过有效版式");
                    Assert.Equal(HomeLibraryPlacement.OnCarousel, fixture.Settings.Settings.Ui.HomeLibraryPlacement);
                    fixture.Settings.Settings.Ui.CarouselLayout = CarouselLayout.Full;
                    fixture.Settings.Settings.Ui.ShowHomeBanner = true;
                    shell.Invoke(home, "SetLibraryOverlay", true);
                    Assert.True(shell.Get<bool>(home, "LibraryOnBanner"));
                    Assert.Equal(0, Rows(home).Count(row => ReferenceEquals(row, library)));
                }
                finally { await Supplement(home); ((IDisposable)home).Dispose(); }
            }
        });
        Case("聚合主页：辅助读数完成更新原货架且保留来源", async () =>
        {
            using var fixture = new Fixture(shell, 2, secondSource: true);
            fixture.Transport.HomeTotals = new Gate(true);
            var home = fixture.CreateLoadingHome();
            try
            {
                await (Task)shell.Invoke(home, "ReloadAsync")!;
                var rows = Rows(home).Where(row => shell.Get<string?>(row, "LibraryId") is not null).ToArray();
                Assert.Equal(2, rows.Length);
                Assert.True(rows.All(row => shell.Get<string>(row, "Note") == "1 项"));
                fixture.Transport.HomeTotals.Release.TrySetResult();
                await Supplement(home);
                Assert.True(rows.All(row => shell.Get<string>(row, "Note") == "125 项"));
                Assert.Equal(2, rows.Select(row => shell.Get<Momoka.Emby.EmbySessionScope>(row, "Source").Key).Distinct().Count());
            }
            finally
            {
                fixture.Transport.HomeTotals.Release.TrySetResult();
                await Supplement(home);
                ((IDisposable)home).Dispose();
            }
        });
        Case("聚合主页：新加载和离页均拒绝旧辅助回填", async () =>
        {
            foreach (var cancel in new[] { false, true })
            {
                using var fixture = new Fixture(shell, 2, secondSource: true);
                var gate = fixture.Transport.HomeTotals = new Gate(true);
                var home = fixture.CreateLoadingHome();
                try
                {
                    await (Task)shell.Invoke(home, "ReloadAsync")!;
                    var old = Supplement(home);
                    var rows = Rows(home).ToArray();
                    if (cancel) shell.Invoke(home, "Cancel");
                    else
                    {
                        fixture.Transport.HomeTotals = null;
                        await (Task)shell.Invoke(home, "ReloadAsync")!;
                        await Supplement(home);
                    }
                    var notes = rows.Select(row => shell.Get<string>(row, "Note")).ToArray();
                    var changed = 0;
                    foreach (var row in rows)
                        ((System.ComponentModel.INotifyPropertyChanged)row).PropertyChanged += (_, _) => changed++;
                    gate.Release.TrySetResult();
                    await old;
                    Assert.True(notes.SequenceEqual(rows.Select(row => shell.Get<string>(row, "Note"))));
                    Assert.Equal(0, changed, "旧响应不能通知已离页或新代次货架");
                }
                finally
                {
                    gate.Release.TrySetResult();
                    await Supplement(home);
                    ((IDisposable)home).Dispose();
                }
            }
        });
        Case("聚合主页：最近全部轮播复用每来源前24项指纹", async () =>
        {
            using var fixture = new Fixture(shell, 2, secondSource: true);
            fixture.Transport.HomeLatestCount = 30;
            var home = fixture.CreateLoadingHome(banner: true);
            try
            {
                await (Task)shell.Invoke(home, "ReloadAsync")!;
                await Supplement(home);
                Assert.Equal(2, fixture.Transport.HomeLatestRequests.Count(request => request.Parent is null),
                    "每账号应只读取一份轮播列表，省掉重复的全服最近添加");
                Assert.True(fixture.Transport.HomeLatestRequests.Where(request => request.Parent is null).All(request => request.Limit == 30));
                await (Task)shell.Invoke(home, "AutoRefreshAsync")!;
                Assert.Equal(4, fixture.Transport.HomeLatestRequests.Count(request => request.Parent is null),
                    "30项候选只取前24项作为基线，否则定时检查会误判并重载");
                Assert.True(fixture.Transport.HomeLatestRequests.Where(request => request.Parent is null).All(request => request.Limit == 30),
                    "轮播和定时检查必须使用相同Limit以避免服务器分组差异");
                Assert.Equal(2, fixture.Transport.HomeLatestRequests.Count(request => request.Parent is not null),
                    "无入库变化不应再次读取库货架");
            }
            finally { await Supplement(home); ((IDisposable)home).Dispose(); }
        });
        Case("主页混合影视和音乐：最近添加只返回专辑时仍显示影视轮播，新专辑仍触发刷新", async () =>
        {
            using var fixture = new Fixture(shell, 1);
            var album = new EmbyItem { Id = "album-1", Type = EmbyItemType.MusicAlbum };
            var movie = new EmbyItem { Id = "film", Type = EmbyItemType.Movie, BackdropImageTags = ["wide"] };
            var shelfReads = 0;
            fixture.Transport.LatestReply = uri =>
            {
                var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
                var shelf = query["ParentId"] is not null;
                if (shelf) shelfReads++;
                var item = shelf || query["IncludeItemTypes"] == "Movie,Series,Episode" ? movie : album;
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = System.Net.Http.Json.JsonContent.Create(new[] { item })
                };
            };
            var home = fixture.CreateLoadingHome(banner: true, includeMusic: true);
            try
            {
                await fixture.LoadHome(home);
                await Supplement(home);
                var slide = ((IEnumerable)shell.Get<object>(home, "Slides")).Cast<object>().Single();
                Assert.Equal(movie.Id, shell.Get<EmbyItem>(slide, "Item").Id);
                var loaded = shelfReads;
                await (Task)shell.Invoke(home, "AutoRefreshAsync")!;
                Assert.Equal(loaded, shelfReads, "同一批数据不应重读货架");
                album.Id = "album-2";
                await (Task)shell.Invoke(home, "AutoRefreshAsync")!;
                Assert.Equal(loaded + 1, shelfReads, "只新增音乐也应重读货架");
            }
            finally { await Supplement(home); ((IDisposable)home).Dispose(); }
        });
        Case("聚合主页：轮播类型筛选仍单独检查全部最新入库", async () =>
        {
            using var fixture = new Fixture(shell, 2, secondSource: true);
            fixture.Settings.Settings.Ui.CarouselMedia = Momoka.Emby.CarouselMediaType.Movies;
            var home = fixture.CreateLoadingHome(banner: true);
            try
            {
                await (Task)shell.Invoke(home, "ReloadAsync")!;
                await Supplement(home);
                Assert.Equal(4, fixture.Transport.HomeLatestRequests.Count(request => request.Parent is null));
                Assert.Equal(2, fixture.Transport.HomeLatestRequests.Count(request => request.Parent is null && request.Limit == 24));
                Assert.Equal(2, fixture.Transport.HomeLatestRequests.Count(request => request.Parent is null && request.Limit == 30));
            }
            finally { await Supplement(home); ((IDisposable)home).Dispose(); }
        });
        Case("聚合主页：快来源总数独立回填且慢总数不阻塞入库核对", async () =>
        {
            using var fixture = new Fixture(shell, 2, secondSource: true);
            var slow = fixture.Transport.HomeTotalGates["b"] = new Gate(true);
            var home = fixture.CreateLoadingHome();
            try
            {
                await (Task)shell.Invoke(home, "ReloadAsync")!;
                await Task.WhenAny(Supplement(home), Task.Delay(100));
                var rows = Rows(home).Where(row => shell.Get<string?>(row, "LibraryId") is not null).ToArray();
                var first = rows.Single(row => shell.Get<Momoka.Emby.EmbySessionScope>(row, "Source").ServerProfileId == "server-a");
                var second = rows.Single(row => shell.Get<Momoka.Emby.EmbySessionScope>(row, "Source").ServerProfileId == "server-b");
                Assert.Equal("125 项", shell.Get<string>(first, "Note"), "已返回的总数不应等另一来源");
                Assert.Equal("1 项", shell.Get<string>(second, "Note"));
                var requests = fixture.Transport.HomeLatestRequests.Count;
                await (Task)shell.Invoke(home, "AutoRefreshAsync")!;
                Assert.Equal(requests + 2, fixture.Transport.HomeLatestRequests.Count,
                    "慢总数不应阻止已建立基线后的轻量入库核对");
            }
            finally
            {
                slow.Release.TrySetResult();
                await Supplement(home);
                ((IDisposable)home).Dispose();
            }
        });
        Case("聚合主页：来源退出后的迟到总数不回填", async () =>
        {
            using var fixture = new Fixture(shell, 2, secondSource: true);
            var gate = fixture.Transport.HomeTotals = new Gate(true);
            var home = fixture.CreateLoadingHome();
            try
            {
                await (Task)shell.Invoke(home, "ReloadAsync")!;
                var rows = Rows(home).Where(row => shell.Get<string?>(row, "LibraryId") is not null).ToArray();
                fixture.RevokeHomeSource("b");
                gate.Release.TrySetResult();
                await Supplement(home);
                Assert.Equal("125 项", shell.Get<string>(rows.Single(row => shell.Get<Momoka.Emby.EmbySessionScope>(row, "Source").IsAvailable), "Note"));
                Assert.Equal("1 项", shell.Get<string>(rows.Single(row => !shell.Get<Momoka.Emby.EmbySessionScope>(row, "Source").IsAvailable), "Note"));
            }
            finally { gate.Release.TrySetResult(); await Supplement(home); ((IDisposable)home).Dispose(); }
        });
        Case("聚合主页：库总数失败仍保留内容并回退卡片数", async () =>
        {
            using var fixture = new Fixture(shell, 2, secondSource: true);
            fixture.Transport.FailHomeTotals = true;
            var home = fixture.CreateLoadingHome();
            try
            {
                await (Task)shell.Invoke(home, "ReloadAsync")!;
                await Supplement(home);
                Assert.True(shell.Get<bool>(home, "IsReady"));
                Assert.False(shell.Get<bool>(home, "NoticeOpen"), "辅助失败不应抢占内容错误提示");
                Assert.True(Rows(home).Where(row => shell.Get<string?>(row, "LibraryId") is not null)
                    .All(row => shell.Get<string>(row, "Note") == "1 项"));
            }
            finally { await Supplement(home); ((IDisposable)home).Dispose(); }
        });
        foreach (var change in new[] { "revoked", "permissions", "changed-before-attach" })
            Case($"主页暖缓存：一个来源失效后其余来源仍在线，不能把旧聚合内容还给页面 {change}", async () =>
            {
                using var fixture = new Fixture(shell, 2, secondSource: true);
                var store = new BrowseSnapshotStore();
                using (var first = (IDisposable)fixture.CreateLoadingHome(snapshots: store))
                {
                    await fixture.LoadHome(first);
                    await Supplement(first);
                    Assert.Equal(1, store.HomeKeys.Count);
                }

                var source = fixture.Source("b");
                void ChangePermissions() => fixture.Session.ReplaceClient(source, source.Connection with { IsAdministrator = false });
                if (change == "changed-before-attach") ChangePermissions();
                using var second = (IDisposable)fixture.CreateLoadingHome(snapshots: store);
                var before = fixture.RequestCount;
                if (change == "revoked") fixture.RevokeHomeSource("b");
                if (change == "permissions") ChangePermissions();
                Assert.True(fixture.Source("a").IsAvailable);
                Assert.False((bool)shell.Invoke(second, "RestoreSnapshot")!);
                Assert.False(shell.Get<bool>(second, "RestoredFromCache"));
                Assert.Equal(before, fixture.RequestCount);
            });

        foreach (var banner in new[] { true, false })
            Case($"主页暖缓存：开关 {banner} 只命中对应版式，恢复轮播条目不重读", async () =>
            {
                using var fixture = new Fixture(shell, 3);
                var store = new BrowseSnapshotStore();
                using var first = (IDisposable)fixture.CreateLoadingHome(banner, store);
                await fixture.LoadHome(first);
                await Supplement(first);
                string[] Slides(object home) => ((IEnumerable)shell.Get<object>(home, "Slides")).Cast<object>()
                    .Select(slide => shell.Get<EmbyItem>(slide, "Item").IdentityKey).ToArray();
                var expected = Slides(first);
                Assert.Equal(banner, expected.Length > 0);
                shell.Invoke(first, "Cancel");
                var before = fixture.RequestCount;
                using var changed = (IDisposable)fixture.CreateLoadingHome(!banner, store);
                Assert.False((bool)shell.Invoke(changed, "RestoreSnapshot")!);
                shell.Invoke(changed, "Cancel");
                using var matched = (IDisposable)fixture.CreateLoadingHome(banner, store);
                Assert.True((bool)shell.Invoke(matched, "RestoreSnapshot")!);
                Assert.True(expected.SequenceEqual(Slides(matched)));
                Assert.Equal(before, fixture.RequestCount);
            });

        Case("主页暖缓存：同身份版面恢复不联网，后台相同内容不重建货架", async () =>
        {
            using var fixture = new Fixture(shell, 2, secondSource: true);
            var store = new BrowseSnapshotStore();
            var first = fixture.CreateLoadingHome(snapshots: store);
            try
            {
                await (Task)shell.Invoke(first, "ReloadAsync")!;
                await Supplement(first);
                Assert.Equal(1, store.HomeKeys.Count, "整页读取成功后应写入快照");
            }
            finally { ((IDisposable)first).Dispose(); }

            var before = fixture.RequestCount;
            var second = fixture.CreateLoadingHome(snapshots: store);
            try
            {
                using (var timing = new BrowseTimingCapture())
                {
                    Assert.True((bool)shell.Invoke(second, "RestoreSnapshot")!, "同一身份和版面应命中暖缓存");
                    var restoredRows = Rows(second).ToArray();
                    var restoredCards = restoredRows.Sum(row => ((ICollection)shell.Get<object>(row, "Cards")).Count);
                    timing.RequireSpan("home-restore", restoredCards);
                    timing.RequireSpan("home-cards", restoredCards);
                    timing.RequireSpan("home-shelves", restoredRows.Length);
                }
                Assert.Equal(before, fixture.RequestCount, "暖恢复不能先联网");

                var rowsBefore = Rows(second).ToArray();
                var cardsBefore = rowsBefore.SelectMany(row =>
                    ((IEnumerable)shell.Get<object>(row, "Cards")).Cast<object>()).ToArray();
                var changes = 0;
                ((INotifyCollectionChanged)shell.Get<object>(second, "Shelves")).CollectionChanged += (_, _) => changes++;

                await (Task)shell.Invoke(second, "BackgroundRefreshAsync")!;
                await Supplement(second);

                Assert.True(fixture.RequestCount > before, "后台核对仍要问一次服务器");
                Assert.Equal(0, changes, "内容没变时不重建货架");
                Assert.True(rowsBefore.SequenceEqual(Rows(second).ToArray()), "货架对象应保持不变");
                var cardsAfter = Rows(second).SelectMany(row =>
                    ((IEnumerable)shell.Get<object>(row, "Cards")).Cast<object>()).ToArray();
                Assert.True(cardsBefore.SequenceEqual(cardsAfter), "内容没变时不应替换卡片对象");
            }
            finally { ((IDisposable)second).Dispose(); }
        });
        Case("聚合主页：快来源先出继续观看，慢来源到达后按轮取合并", async () =>
        {
            using var fixture = new Fixture(shell, 3, secondSource: true);
            var slow = fixture.Transport.HomeResumeGates["b"] = new Gate(true);
            var home = fixture.CreateLoadingHome();
            var load = fixture.LoadHome(home);
            try
            {
                await UntilAsync(() => HasRow(fixture, home, "继续观看") && RowIds(fixture, home, "继续观看").Length == 3,
                    "A 来源的继续观看应先上屏");
                Assert.True(RowIds(fixture, home, "继续观看").All(id => id.StartsWith("a-", StringComparison.Ordinal)),
                    "慢来源到达前只应有 A 的条目");
                Assert.False(load.IsCompleted, "慢来源还没回来时整页读取不应结束");

                slow.Release.TrySetResult();
                await load;

                Assert.Equal("a-0,b-0,a-1,b-1,a-2,b-2", string.Join(',', RowIds(fixture, home, "继续观看")));
            }
            finally
            {
                slow.Release.TrySetResult();
                await load;
                ((IDisposable)home).Dispose();
            }
        });
        Case("聚合主页：慢来源失败保留快来源内容并提示", async () =>
        {
            using var fixture = new Fixture(shell, 3, secondSource: true);
            fixture.Transport.FailHomeResumeHosts.Add("b");
            var home = fixture.CreateLoadingHome();
            try
            {
                await fixture.LoadHome(home);

                Assert.Equal("a-0,a-1,a-2", string.Join(',', RowIds(fixture, home, "继续观看")));
                Assert.True(shell.Get<bool>(home, "NoticeOpen"), "慢来源失败应留下提示条");
                Assert.Equal("继续观看", shell.Get<string>(home, "NoticeTitle"));
            }
            finally { ((IDisposable)home).Dispose(); }
        });
        Case("聚合主页：离页后慢来源迟到结果不落屏", async () =>
        {
            using var fixture = new Fixture(shell, 3, secondSource: true);
            var slow = fixture.Transport.HomeResumeGates["b"] = new Gate(true);
            var home = fixture.CreateLoadingHome();
            var load = fixture.LoadHome(home);
            try
            {
                await UntilAsync(() => HasRow(fixture, home, "继续观看") && RowIds(fixture, home, "继续观看").Length == 3,
                    "A 来源的继续观看应先上屏");
                var before = RowIds(fixture, home, "继续观看");

                shell.Invoke(home, "Cancel");
                slow.Release.TrySetResult();
                await load;

                Assert.True(before.SequenceEqual(RowIds(fixture, home, "继续观看")), "离页后迟到的来源结果不能补进来");
            }
            finally
            {
                slow.Release.TrySetResult();
                await load;
                ((IDisposable)home).Dispose();
            }
        });
        Case("聚合主页：来源退出后迟到结果不回填", async () =>
        {
            using var fixture = new Fixture(shell, 3, secondSource: true);
            var slow = fixture.Transport.HomeResumeGates["b"] = new Gate(true);
            var home = fixture.CreateLoadingHome();
            var load = fixture.LoadHome(home);
            try
            {
                await UntilAsync(() => HasRow(fixture, home, "继续观看") && RowIds(fixture, home, "继续观看").Length == 3,
                    "A 来源的继续观看应先上屏");
                fixture.RevokeHomeSource("b");
                slow.Release.TrySetResult();
                await load;

                Assert.Equal("a-0,a-1,a-2", string.Join(',', RowIds(fixture, home, "继续观看")));
            }
            finally
            {
                slow.Release.TrySetResult();
                await load;
                ((IDisposable)home).Dispose();
            }
        });
        Case("聚合主页：轮播清单先于慢排发布", async () =>
        {
            using var fixture = new Fixture(shell, 2, secondSource: true);
            var slow = fixture.Transport.HomeResumeGates["b"] = new Gate(true);
            var home = fixture.CreateLoadingHome(banner: true);
            var load = fixture.LoadHome(home);
            try
            {
                await UntilAsync(() => Slides(home).Any(), "轮播清单应在慢排之前发布");
                Assert.False(load.IsCompleted, "慢来源还没回来时整页读取不应结束");

                slow.Release.TrySetResult();
                await load;

                Assert.True(Slides(home).Any(), "全部完成后轮播清单仍在");
            }
            finally
            {
                slow.Release.TrySetResult();
                await load;
                ((IDisposable)home).Dispose();
            }
        });
        Case("聚合主页：接下来看按来源先出，慢来源到达后合并总数", async () =>
        {
            using var fixture = new Fixture(shell, 2, secondSource: true);
            fixture.Settings.Settings.AggregateMode = false;
            fixture.Transport.NextUpRows["a"] = [ResumeItem("a-n0"), ResumeItem("a-n1")];
            fixture.Transport.NextUpRows["b"] = [ResumeItem("b-n0"), ResumeItem("b-n1")];
            var slow = fixture.Transport.HomeNextUpGates["b"] = new Gate(true);
            var home = fixture.CreateLoadingHome();
            var load = fixture.LoadHome(home);
            try
            {
                await UntilAsync(() => HasRow(fixture, home, "接下来看") && RowIds(fixture, home, "接下来看").Length == 2,
                    "A 来源的接下来看应先上屏");
                Assert.Equal("a-n0,a-n1", string.Join(',', RowIds(fixture, home, "接下来看")));
                Assert.Equal("2 项", shell.Get<string>(fixture.HomeShelf(home, "接下来看"), "Note"));
                Assert.False(load.IsCompleted);

                slow.Release.TrySetResult();
                await load;

                Assert.Equal("a-n0,b-n0,a-n1,b-n1", string.Join(',', RowIds(fixture, home, "接下来看")));
                Assert.Equal("4 项", shell.Get<string>(fixture.HomeShelf(home, "接下来看"), "Note"));
            }
            finally
            {
                slow.Release.TrySetResult();
                await load;
                ((IDisposable)home).Dispose();
            }
        });
        Case("聚合主页：后台核对等全部来源成功才发布", async () =>
        {
            using var fixture = new Fixture(shell, 2, secondSource: true);
            var store = new BrowseSnapshotStore();
            var first = fixture.CreateLoadingHome(snapshots: store);
            try
            {
                await fixture.LoadHome(first);
                await Supplement(first);
            }
            finally { ((IDisposable)first).Dispose(); }

            fixture.Transport.Rows["a"].Add(ResumeItem("a-extra"));
            var second = fixture.CreateLoadingHome(snapshots: store);
            try
            {
                Assert.True((bool)shell.Invoke(second, "RestoreSnapshot")!);
                var oldIds = RowIds(fixture, second, "继续观看");
                var slow = fixture.Transport.HomeResumeGates["b"] = new Gate(true);
                var refresh = (Task)shell.Invoke(second, "BackgroundRefreshAsync")!;
                try
                {
                    await slow.Entered.Task;
                    await Task.Delay(100);
                    Assert.True(oldIds.SequenceEqual(RowIds(fixture, second, "继续观看")), "慢来源未回时不能发布部分结果");

                    slow.Release.TrySetResult();
                    await refresh;

                    Assert.True(RowIds(fixture, second, "继续观看").Contains("a-extra"), "全部成功后才发布新内容");
                }
                finally
                {
                    slow.Release.TrySetResult();
                    await refresh;
                }
            }
            finally { ((IDisposable)second).Dispose(); }
        });
        Case("聚合主页：后台核对失败保留暖缓存内容", async () =>
        {
            using var fixture = new Fixture(shell, 2, secondSource: true);
            var store = new BrowseSnapshotStore();
            var first = fixture.CreateLoadingHome(snapshots: store);
            try
            {
                await fixture.LoadHome(first);
                await Supplement(first);
            }
            finally { ((IDisposable)first).Dispose(); }

            var second = fixture.CreateLoadingHome(snapshots: store);
            try
            {
                Assert.True((bool)shell.Invoke(second, "RestoreSnapshot")!);
                var oldIds = RowIds(fixture, second, "继续观看");
                fixture.Transport.FailHomeResumeHosts.Add("b");

                await (Task)shell.Invoke(second, "BackgroundRefreshAsync")!;

                Assert.True(oldIds.SequenceEqual(RowIds(fixture, second, "继续观看")), "失败时保留暖缓存内容");
                Assert.True(shell.Get<bool>(second, "NoticeOpen"), "后台失败应提示");
                Assert.Equal("继续观看", shell.Get<string>(second, "NoticeTitle"));
            }
            finally { ((IDisposable)second).Dispose(); }
        });

        Case("主页删除：本次运行已删的条目在重读后仍藏着，对照条目照旧", async () =>
        {
            using var fixture = new Fixture(shell, 2, secondSource: true);
            var home = fixture.CreateLoadingHome();
            var removed = new RemovedMedia();
            home.GetType().GetField("_removed", System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.NonPublic)!.SetValue(home, removed);
            try
            {
                await (Task)shell.Invoke(home, "ReloadAsync")!;
                await Supplement(home);
                var cards = Rows(home)
                    .SelectMany(row => ((IEnumerable)shell.Get<object>(row, "Cards")).Cast<object>()).ToArray();
                var target = cards.First(card => ItemOf(card).Id == "a-0");
                var item = ItemOf(target);

                var matched = ((IEnumerable)shell.Invoke(home, "CardsOf", item)!).Cast<object>().ToArray();
                Assert.True(matched.Any(card => ReferenceEquals(card, target)), "离场动画拿不到这一件的卡");

                // 页面在动画之前就把这一件记进 RemovedMedia；这里直接照做，再让服务器（仍带着它）回答一次重读。
                removed.Remember(item);
                await (Task)shell.Invoke(home, "ReloadAsync")!;
                await Supplement(home);
                var after = Rows(home)
                    .SelectMany(row => ((IEnumerable)shell.Get<object>(row, "Cards")).Cast<object>()).ToArray();
                Assert.False(after.Any(card => ItemOf(card).Id == "a-0"), "重读把已删条目又带回了主页");
                Assert.True(after.Length > 0, "重读把整页内容清空了");
            }
            finally { await Supplement(home); ((IDisposable)home).Dispose(); }

            static EmbyItem ItemOf(object card) =>
                (EmbyItem)card.GetType().GetProperty("Item")!.GetValue(card)!;
        });
        Case("主页最近添加：服务器重复返回同一媒体时只保留一张卡", async () =>
        {
            using var fixture = new Fixture(shell, 2);
            fixture.Transport.LatestReply = uri =>
            {
                var host = uri.Host.Split('.')[0];
                var items = new[]
                {
                    new EmbyItem { Id = host + "-latest-0", Name = "战栗杀机", Type = EmbyItemType.Series },
                    new EmbyItem { Id = host + "-latest-0", Name = "战栗杀机", Type = EmbyItemType.Series },
                    new EmbyItem { Id = host + "-latest-1", Name = "另一部剧", Type = EmbyItemType.Series }
                };
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(items),
                        System.Text.Encoding.UTF8, "application/json")
                };
            };
            var home = fixture.CreateLoadingHome();
            try
            {
                const string title = "最近添加 · 电影";
                for (var load = 0; load < 2; load++)
                {
                    await fixture.LoadHome(home);
                    await Supplement(home);
                    Assert.Equal("a-latest-0,a-latest-1", string.Join(',', RowIds(fixture, home, title)),
                        load == 0 ? "首次读取不能把同一媒体摆成两张卡" : "增量刷新也不能带回重复卡");
                }
            }
            finally { await Supplement(home); ((IDisposable)home).Dispose(); }
        });
        Case("主页最近添加：标记已看后当场撤下，重读与重建主页都不再带回来", async () =>
        {
            using var fixture = new Fixture(shell, 2);
            fixture.Transport.HomeLatestCount = 2;
            var hidden = new HiddenWatchedMedia();
            var home = fixture.CreateLoadingHome();
            shell.Invoke(home, "UseWatchedHidden", hidden);
            try
            {
                await fixture.LoadHome(home);
                await Supplement(home);
                const string title = "最近添加 · 电影";
                Assert.True(HasRow(fixture, home, title), "夹具没有媒体库那一排最近添加");
                var cards = RowCards(fixture, home, title);
                var target = cards.First(card => ItemOf(card).Id == "a-latest-0");

                // 用户从右键菜单或悬浮层按「标记为已观看」：先按服务器结果发布，再喊主页这一声。
                fixture.ConfirmWatched(target, true);
                await fixture.HomeWatch(home, target);

                Assert.False(RowIds(fixture, home, title).Contains("a-latest-0"), "标记已看后那一张没有撤下");
                Assert.True(RowIds(fixture, home, title).Contains("a-latest-1"), "同排别的卡被误伤");
                Assert.True(RowIds(fixture, home, "继续观看").Length > 0, "继续观看那一排被误清");

                // 服务器仍会把它发回来：重读一次，本次运行里它仍不该出现。
                await fixture.LoadHome(home);
                await Supplement(home);
                Assert.False(RowIds(fixture, home, title).Contains("a-latest-0"), "重读把标成已看的条目又带回了最近添加");
                Assert.True(RowIds(fixture, home, title).Contains("a-latest-1"), "重读误伤了同排别的卡");

                // 页面被缓存回收后重建：同一份会话账本交给新视图模型，结果不变。
                var rebuilt = fixture.CreateLoadingHome();
                shell.Invoke(rebuilt, "UseWatchedHidden", hidden);
                try
                {
                    await fixture.LoadHome(rebuilt);
                    await Supplement(rebuilt);
                    Assert.False(RowIds(fixture, rebuilt, title).Contains("a-latest-0"), "重建主页后隐藏失效");
                    Assert.True(RowIds(fixture, rebuilt, title).Contains("a-latest-1"), "重建主页误伤了同排别的卡");
                }
                finally { await Supplement(rebuilt); ((IDisposable)rebuilt).Dispose(); }
            }
            finally { await Supplement(home); ((IDisposable)home).Dispose(); }

            static EmbyItem ItemOf(object card) =>
                (EmbyItem)card.GetType().GetProperty("Item")!.GetValue(card)!;
        });
        return TestHarness.Run();

        IEnumerable<object> Rows(object home) => ((IEnumerable)shell.Get<object>(home, "Shelves")).Cast<object>();
        Task Supplement(object home) => (Task)home.GetType().GetField("_supplement",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(home)!;
        bool HasRow(Fixture fixture, object home, string title) => fixture.HomeShelfTitles(home).Contains(title);
        string[] RowIds(Fixture fixture, object home, string title) =>
            ((IEnumerable)shell.Get<object>(fixture.HomeShelf(home, title), "Cards")).Cast<object>()
                .Select(card => shell.Get<EmbyItem>(card, "Item").Id).ToArray();
        object[] RowCards(Fixture fixture, object home, string title) =>
            ((IEnumerable)shell.Get<object>(fixture.HomeShelf(home, title), "Cards")).Cast<object>().ToArray();
        IEnumerable<object> Slides(object home) =>
            ((IEnumerable)shell.Get<object>(home, "Slides")).Cast<object>();
        EmbyItem ResumeItem(string id) => new()
        {
            Id = id,
            Name = id,
            Type = EmbyItemType.Episode,
            SeriesId = "series-" + id,
            IndexNumber = 1,
            ParentIndexNumber = 1,
            RunTimeTicks = TimeSpan.FromMinutes(20).Ticks,
            UserData = new EmbyUserData { PlaybackPositionTicks = TimeSpan.FromMinutes(5).Ticks }
        };
        async Task UntilAsync(Func<bool> condition, string message)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!condition())
            {
                if (clock.Elapsed > TimeSpan.FromSeconds(15)) throw new AssertionException(message);
                await Task.Delay(5);
            }
        }
    }

    private static void Case(string name, Func<Task> body) => Test(name, () => SingleThread.Run(body));
}
