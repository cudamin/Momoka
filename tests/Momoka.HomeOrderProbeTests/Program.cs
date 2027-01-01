using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text;
using System.Windows.Input;
using Momoka.Emby;
using Momoka.Playback;
using Momoka.Shell;

namespace Momoka.Tests;

internal static class Program
{
    private static readonly List<(string Name, Func<Task> Run)> Cases = [];

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length is < 2 or > 3)
        {
            Console.Error.WriteLine("用法：Momoka.HomeOrderProbeTests <本树当前 Release Momoka.dll> <本树根目录> [legacy-red]");
            return 2;
        }
        try
        {
            _ = new ShellRuntime(args[0], args[1]);
            Console.WriteLine("HomeOrder：真实 HomeSections/Rows/MP 可用性＋源链接页面/共享探针入口；无UI/登录/凭据/网络");
            if (args.Length == 3)
            {
                Assert.Equal("legacy-red", args[2]);
                Test("旧探针直接 WatchMoviePilot 后等待两个 MP 项（应复现 Timeout）", async () =>
                {
                    using var f = new HomeOrderFixture();
                    f.Page.WatchMoviePilot(f.Service);
                    Assert.True(await f.Connect());
                    f.Drain();
                    Console.WriteLine($"  旧夹具证据：Available={f.Service.Available}；Rows={f.Rows.Count}；MP={f.MoviePilotCount}；队列={f.Page.DispatcherQueue.Count}");
                    await ShellNavigationProbe.UntilForFixture(() => f.MoviePilotCount == 2);
                });
            }
            else Register(args[1]);
            var failed = 0;
            foreach (var (name, run) in Cases)
            {
                try { await run(); Console.WriteLine("  通过  " + name); }
                catch (Exception error) { failed++; Console.WriteLine("  失败  " + name + "\n" + error); }
            }
            Console.WriteLine($"共 {Cases.Count} 项，通过 {Cases.Count - failed}，失败 {failed}，跳过 0");
            return failed == 0 ? 0 : 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void Test(string name, Func<Task> action) => Cases.Add((name, action));
    private static void Test(string name, Action action) => Test(name, () => { action(); return Task.CompletedTask; });

    private static void Register(string root)
    {
        Test("HomeOrder 实际几何判据接受贴合父表的连续行与展开媒体库行", () =>
        {
            Assert.True(HomeOrderProbeGeometry.Fits(3, 128, 4, 4, [(4, 40), (44, 40), (84, 40)]));
            Assert.True(HomeOrderProbeGeometry.Fits(3, 288, 4, 4, [(4, 200), (204, 40), (244, 40)]));
            Assert.True(HomeOrderProbeGeometry.Fits(3, 120, 0, 0, [(0, 40), (40, 40), (80, 40)]));
        });
        Test("HomeOrder 实际几何判据拒绝中间残留空行，即使总高度碰巧对齐", () =>
            Assert.False(HomeOrderProbeGeometry.Fits(3, 128, 4, 4, [(4, 40), (54, 30), (84, 40)])));
        Test("HomeOrder 实际几何判据拒绝底部留白及末行裁切", () =>
        {
            Assert.False(HomeOrderProbeGeometry.Fits(3, 168, 4, 4, [(4, 40), (44, 40), (84, 40)]));
            Assert.False(HomeOrderProbeGeometry.Fits(3, 108, 4, 4, [(4, 40), (44, 40), (84, 40)]));
        });
        Test("HomeOrder 实际几何判据拒绝缺容器、顶部留白、重叠及无效读数", () =>
        {
            Assert.False(HomeOrderProbeGeometry.Fits(3, 128, 4, 4, [(4, 40), (44, 40)]));
            Assert.False(HomeOrderProbeGeometry.Fits(3, 128, 4, 4, [(8, 36), (44, 40), (84, 40)]));
            Assert.False(HomeOrderProbeGeometry.Fits(3, 128, 4, 4, [(4, 40), (40, 44), (84, 40)]));
            Assert.False(HomeOrderProbeGeometry.Fits(3, double.NaN, 4, 4, [(4, 40), (44, 40), (84, 40)]));
            Assert.False(HomeOrderProbeGeometry.Fits(1, 48, 4, 4, [(4, double.NaN)]));
            Assert.False(HomeOrderProbeGeometry.Fits(1, 48, 4, 4, [(4, 0)]));
            Assert.False(HomeOrderProbeGeometry.Fits(0, 8, 4, 4, []));
        });
        foreach (var release in new[] { "ReleaseHosted", "Release" })
            Test($"HomeOrder {release}取消定位和两卡真实颜色草稿而保留主页表", () =>
            {
                using var f = new HomeOrderFixture();
                var colors = new AppearanceColorFixture(f.Vm);
                f.Page.PendingSearchForContract = true;
                if (release == "ReleaseHosted") f.Page.ReleaseHosted();
                else f.Page.Release();
                Assert.False(f.Page.PendingSearchForContract);
                colors.AssertCancelled();
                f.Page.ReleaseHosted();
                colors.AssertCancelled();
                f.Stable();
            });
        Test("HomeOrder 真实在线来源保留媒体库行，撤销来源只隐藏该行且偏好不丢", () =>
        {
            using var f = new HomeOrderFixture();
            Assert.True(f.Source.IsCurrent && f.Source.IsAvailable);
            Assert.Equal(1, f.Capabilities.Sources.Count);
            Assert.Equal(4, f.Rows.Count);
            Assert.True(f.Keys.Any(key => key.Contains(Uri.EscapeDataString(f.Source.Key), StringComparison.Ordinal)));
            Revoke(f.Source);
            HomeOrderFixture.Runtime.Invoke(f.Vm, "RefreshHomeRows");
            Assert.False(f.Source.IsAvailable);
            Assert.Equal(3, f.Rows.Count);
            f.Stable();
        });
        Test("HomeOrder 原case断言、截图和轮播阈值全部保留（源码契约，非像素）", () => CoverageContract(root));
        Test("HomeOrder 在同批货架量两条线，另验两档设置重载和混排行序", () =>
        {
            var source = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "ShellNavigationProbe.HomeOrder.cs"));
            var first = source.IndexOf("Call(home, \"MeasureCoversLine\")", StringComparison.Ordinal);
            var second = source.LastIndexOf("Call(home, \"MeasureCoversLine\")", StringComparison.Ordinal);
            Assert.True(first >= 0 && second > first, "保留下方和轮播内的两次真实量测");
            var transition = source[first..second];
            Assert.False(transition.Contains("ShellPrefs.Apply", StringComparison.Ordinal), "应用偏好会重建货架，旧基准失效");
            Assert.Contains("Call(home, \"UpdateLibraryOverlay\")", transition);
            Assert.Contains("ReferenceEquals(flowLibrary, home.ViewModel.LibraryShelf)", transition);
            Assert.Contains("home.HomeRows.SequenceEqual(flowRows, ReferenceEqualityComparer.Instance)", transition);
            Assert.Contains("ShellPrefs.Apply(fixture.Settings.Ui)", source[..first]);
            var reload = source[second..source.IndexOf("await HomeSubscriptionIdleAsync(home, server)", StringComparison.Ordinal)];
            Assert.Contains("ShellPrefs.Apply(fixture.Settings.Ui)", reload);
            Assert.Contains("await CheckPlacementAsync(true)", reload);
            Assert.Contains("ReferenceEquals(host.Content, home.ViewModel.LibraryShelf)", source);
            Assert.Contains("home.HomeRows.Select(RowKey).SequenceEqual(expected)", source);
        });
        Test("HomeOrder 换位和重载核对可见模板、横排与点击对象，保留虚拟化", () =>
        {
            var source = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "ShellNavigationProbe.HomeOrder.cs"));
            var begin = source.IndexOf("private void CheckMixedHomeRows(", StringComparison.Ordinal);
            var end = source.IndexOf("private SettingsPage CreateHomeSettings(", StringComparison.Ordinal);
            Assert.True(begin > 0 && end > begin);
            var check = source[begin..end];
            Assert.Contains("repeater.TryGetElement(index)", check);
            Assert.Contains("repeater.GetElementIndex(element) == index", check);
            Assert.Contains("ReferenceEquals(view?.Row, subscription)", check);
            Assert.Contains("ReferenceEquals(head?.Tag, shelf)", check);
            Assert.Contains("CheckShelf(host, library", check);
            Assert.Contains("ReferenceEquals(strip.ItemsSource, source)", check);
            Assert.Contains("cards.TryGetElement(slot)", check);
            Assert.Contains("ReferenceEquals(poster.Card, card)", check);
            Assert.Contains("ReferenceEquals(poster.Card, item)", check);
            Assert.Contains("poster.PosterHeight == card.PosterHeight", check);
            Assert.DoesNotContain("GetOrCreateElement", check);
            foreach (var stage in new[] { "below", "overlay", "overlay-reload", "refresh", "below-restored" })
                Assert.Contains($"CheckMixedHomeRows(home, \"{stage}\")", source);
        });
        Test("聚合主页缩窗先等滚动视口落位，触底时核对当前滚动范围", () =>
        {
            var source = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "ShellNavigationProbe.HomeRowsScroll.cs"));
            var ready = source.IndexOf("await UntilAsync(() => Math.Abs(scroller.ViewportWidth - widthDip) < 1", StringComparison.Ordinal);
            var measure = source.IndexOf("var height = scroller.ScrollableHeight;", StringComparison.Ordinal);
            var listen = source.IndexOf("fixture.Actions.HomeHeaderChanged =", StringComparison.Ordinal);
            Assert.True(ready > 0 && ready < measure && ready < listen);
            Assert.Contains("ResizeProbeClient(widthDip, heightDip);", source[..ready]);
            Assert.Contains("Math.Abs(scroller.ViewportHeight - heightDip) < 1", source[ready..measure]);
            Assert.Contains("Math.Abs(scroller.VerticalOffset - scroller.ScrollableHeight) < 1", source[measure..]);
            Assert.Contains("Require(headerUpdates == 0", source[listen..]);
        });
        Test("聚合主页关轮播时继续观看先于媒体库，回顶按实际行核对两排卡片", () =>
        {
            var regular = HomeLayout.Plan(null, null, librariesFirst: false);
            Assert.Equal(HomeLayout.Resume, regular[0].Key);
            Assert.Equal(HomeLayout.Libraries, regular[1].Key);
            var pinned = HomeLayout.Plan(null, null, librariesFirst: true);
            Assert.Equal(HomeLayout.Libraries, pinned[0].Key);
            Assert.Equal(HomeLayout.Resume, pinned[1].Key);

            var source = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "ShellNavigationProbe.HomeRowsScroll.cs"));
            Assert.DoesNotContain("var top = strips[0]", source);
            Assert.Contains("CheckReturnedShelf(HomeLayout.Resume, 3)", source);
            Assert.Contains("visible.Add(item.Item.IdentityKey)", source);
            Assert.Contains("visible.Count >= minimum", source);
            Assert.Contains("CheckReturnedShelf(HomeLayout.Libraries, 4)", source);
            Assert.Contains("strips[home.HomeRows.IndexOf(shelf)]", source);
            Assert.Contains("ReferenceEquals(strip.ItemsSource, shelf.Cards)", source);
            Assert.Contains("VisibleArea(card, home) > 0", source);
            Assert.Contains("aggregate-home-rows-return-screen.png", source);
        });
        Test("HomeOrder 实际CategoryGroups通知在活动期换绑定源，主页表与选择保持", async () =>
        {
            using var f = new HomeOrderFixture();
            await f.Open();
            var initial = f.Page.CategoryGroupsSource.Source;
            var writes = f.Page.CategoryGroupsSource.Writes;
            Assert.True(ReferenceEquals(initial, HomeOrderFixture.Runtime.Get<object>(f.Vm, "CategoryGroups")));
            // 相同目录现在按设计复用（见 SettingsViewModel.ReplaceCategories）；要验证通知与重绑，必须真的换一档目录：
            // 管理员那档会多出「通知」一行。
            HomeOrderFixture.Runtime.Invoke(f.Vm, "ApplyServerAdministration", true, MediaServerKind.Emby);
            var current = HomeOrderFixture.Runtime.Get<object>(f.Vm, "CategoryGroups");
            Assert.False(ReferenceEquals(initial, current), "必须是实际VM重新构造的分组，不是假通知");
            Assert.True(ReferenceEquals(current, f.Page.CategoryGroupsSource.Source), "必须执行真正UpdateCategoryGroups而非空stub");
            Assert.Equal(writes + 1, f.Page.CategoryGroupsSource.Writes);
            Assert.Equal("主页", HomeOrderFixture.Runtime.Get<string>(f.Vm, "SelectedCategory"));
            f.Page.UpdateCategoryGroupsForFixture();
            Assert.Equal(writes + 1, f.Page.CategoryGroupsSource.Writes, "相同分组源不可重复写绑定");
            f.Stable();
        });
        Test("HomeOrder 未活动新分组通知不能借构造器绑定借权", () =>
        {
            using var f = new HomeOrderFixture();
            var initial = f.Page.CategoryGroupsSource.Source;
            var writes = f.Page.CategoryGroupsSource.Writes;
            // 目录真的变了才会通知；未变化的目录按设计复用。
            HomeOrderFixture.Runtime.Invoke(f.Vm, "ApplyServerAdministration", true, MediaServerKind.Emby);
            Assert.False(ReferenceEquals(initial, HomeOrderFixture.Runtime.Get<object>(f.Vm, "CategoryGroups")));
            Assert.True(ReferenceEquals(initial, f.Page.CategoryGroupsSource.Source));
            Assert.Equal(writes, f.Page.CategoryGroupsSource.Writes);
            f.Stable();
        });
        Test("HomeOrder Release后分组通知失效，新活动期收到新表才重绑", async () =>
        {
            using var f = new HomeOrderFixture();
            await f.Open();
            // 用管理员档与普通档来回切出真实的目录变化；相同目录按设计复用，不再发通知。
            HomeOrderFixture.Runtime.Invoke(f.Vm, "ApplyServerAdministration", true, MediaServerKind.Emby);
            var active = f.Page.CategoryGroupsSource.Source;
            var writes = f.Page.CategoryGroupsSource.Writes;
            f.Page.Release();
            HomeOrderFixture.Runtime.Invoke(f.Vm, "ApplyServerAdministration", false, MediaServerKind.Emby);
            Assert.True(ReferenceEquals(active, f.Page.CategoryGroupsSource.Source));
            Assert.Equal(writes, f.Page.CategoryGroupsSource.Writes);
            await f.Open();
            HomeOrderFixture.Runtime.Invoke(f.Vm, "ApplyServerAdministration", true, MediaServerKind.Emby);
            Assert.True(ReferenceEquals(HomeOrderFixture.Runtime.Get<object>(f.Vm, "CategoryGroups"), f.Page.CategoryGroupsSource.Source));
            Assert.Equal(writes + 1, f.Page.CategoryGroupsSource.Writes);
            f.Stable();
        });
        Test("HomeOrder 真分组绑定赋值引起选择写回时立即保住原主页选择", () =>
        {
            using var f = new HomeOrderFixture();
            f.Page.CategoryGroupsSource.Source = null;
            var writes = f.Page.CategoryGroupsSource.Writes;
            f.Page.CategoryGroupsSource.SourceAssigned = () => HomeOrderFixture.Runtime.Set(f.Vm, "SelectedCategory", "视频");
            f.Page.UpdateCategoryGroupsForFixture();
            Assert.Equal(writes + 1, f.Page.CategoryGroupsSource.Writes);
            Assert.True(ReferenceEquals(HomeOrderFixture.Runtime.Get<object>(f.Vm, "CategoryGroups"), f.Page.CategoryGroupsSource.Source));
            Assert.Equal("主页", HomeOrderFixture.Runtime.Get<string>(f.Vm, "SelectedCategory"), "不能依靠ReplaceCategories尾部把丢失选择掩盖");
            f.Page.UpdateCategoryGroupsForFixture();
            Assert.Equal(writes + 1, f.Page.CategoryGroupsSource.Writes);
            f.Stable();
        });
        Test("HomeOrder 弹幕事件只在真实活动期订阅，重复Loaded不加倍且离树释放", async () =>
        {
            using var f = new HomeOrderFixture();
            var subscribers = ShellPrefs.DanmakuSubscribers;
            f.Page.RaiseLoaded();
            Assert.Equal(subscribers, ShellPrefs.DanmakuSubscribers);
            await f.Open();
            try
            {
                f.Page.RaiseLoaded();
                f.Page.RaiseLoaded();
                Assert.Equal(subscribers + 1, ShellPrefs.DanmakuSubscribers);
                // Native/full-page card construction is outside this fixture; the actual callback must
                // still be invoked and obey its unready guard, not be replaced by an inert VM method.
                HomeOrderFixture.Runtime.Set(f.Vm, "IsReady", false);
                ShellPrefs.RaiseDanmakuChanged();
                Assert.Equal(1, f.Page.ViewModel.DanmakuPreferenceCalls);
                f.Page.XamlRoot = new();
                f.Page.RaiseUnloaded();
                Assert.Equal(subscribers + 1, ShellPrefs.DanmakuSubscribers, "暂时Unloaded不能当真正离树");
            }
            finally
            {
                f.Page.XamlRoot = null;
                f.Page.RaiseUnloaded();
            }
            Assert.Equal(subscribers, ShellPrefs.DanmakuSubscribers);
            ShellPrefs.RaiseDanmakuChanged();
            Assert.Equal(1, f.Page.ViewModel.DanmakuPreferenceCalls);
        });
        Test("HomeOrder 实际排序行hook验证上下移、两端禁移和单次保存", () =>
        {
            var method = HomeOrderFixture.Runtime.Type("SettingHomeLayoutRow").GetMethod("Probe",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            var probe = ((bool Ok, string Detail))method.Invoke(null, null)!;
            Assert.True(probe.Ok, probe.Detail);
            Assert.Contains("写盘 2 次", probe.Detail);
        });
        foreach (var (table, saves, expected) in new[]
        {
            ("SettingLanguagesRow", 3, "末了存 英语"),
            ("SettingTitleRulesRow", 5, "拖拽中不写盘=True、最终排序=True、取消=True")
        })
        {
            Test($"排序行 {table} 箭头换位及编辑只保存完整结果", () =>
            {
                var method = HomeOrderFixture.Runtime.Type(table).GetMethod("Probe",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
                var probe = ((bool Ok, string Detail))method.Invoke(null, null)!;
                Assert.True(probe.Ok, probe.Detail);
                Assert.Contains(expected, probe.Detail);
                Assert.Contains($"写盘 {saves} 次", probe.Detail);
            });
        }
        Test("语言优先级拆插时更新端点，脱离列表的命令不写盘", () =>
        {
            var runtime = HomeOrderFixture.Runtime;
            var writes = new List<string>();
            var saves = 0;
            var table = runtime.New("SettingLanguagesRow", "语言", null, "无",
                (Func<List<string>>)(() => ["英语", "简体中文"]),
                (Action<List<string>>)(list => writes.Add(string.Join(",", list))), (Action)(() => saves++), null);
            var items = runtime.List(table, "Choices");
            var english = items[0]!;
            var down = runtime.Get<ICommand>(english, "DownCommand");
            runtime.Get<ICommand>(english, "UpCommand").Execute(null);
            runtime.Get<ICommand>(items[^1]!, "DownCommand").Execute(null);
            items.RemoveAt(0);
            down.Execute(null);
            Assert.False(runtime.Get<bool>(items[0]!, "CanUp"));
            Assert.Equal(0, saves);
            Assert.Equal(0, writes.Count);
            items.Insert(1, english);
            Assert.True(runtime.Get<bool>(english, "CanUp"));
            Assert.Equal("简体中文、英语", runtime.Get<string>(table, "Summary"));
            runtime.Get<ICommand>(english, "UpCommand").Execute(null);
            Assert.True(ReferenceEquals(down, runtime.Get<ICommand>(english, "DownCommand")));
            Assert.True(writes.SequenceEqual(["简体中文,英语", "英语,简体中文"]));
            Assert.Equal(2, saves);
        });
        Test("标题规则先更新序号再通知箭头，拖动时拒绝换位，清选择不改状态", () =>
        {
            var runtime = HomeOrderFixture.Runtime;
            var saves = 0;
            var writes = new List<string>();
            var table = runtime.New("SettingTitleRulesRow", "标题", null,
                (Func<List<KeywordRule>>)(() => [new("A", TitlePreference.Neutral), new("B", TitlePreference.Prefer)]),
                (Action<List<KeywordRule>>)(list => writes.Add(string.Join(",", list.Select(rule => rule.Term + rule.State)))),
                (Action)(() => saves++));
            var items = runtime.List(table, "Rules");
            var first = items[0]!;
            var changes = new List<string?>();
            ((INotifyPropertyChanged)first).PropertyChanged += (_, args) => changes.Add(args.PropertyName);
            var down = runtime.Get<ICommand>(first, "DownCommand");
            runtime.Invoke(table, "BeginReorder");
            down.Execute(null);
            runtime.Invoke(table, "EndReorder");
            Assert.True(ReferenceEquals(first, items[0]));
            Assert.Equal(0, changes.Count);
            down.Execute(null);
            Assert.True(changes.SequenceEqual(["Position", "CanUp", "CanDown"]));
            Assert.Equal(2, runtime.Get<int>(first, "Position"));
            var labels = runtime.Get<IReadOnlyList<string>>(first, "DisplayStateLabels");
            runtime.Set(first, "DisplaySelectedState", null);
            runtime.Set(first, "DisplaySelectedState", "invalid");
            Assert.Equal(labels[1], runtime.Get<string>(first, "DisplaySelectedState"));
            Assert.Equal(1, saves);
            runtime.Invoke(table, "BeginReorder");
            runtime.Set(first, "DisplaySelectedState", labels[2]);
            runtime.Get<ICommand>(first, "UpCommand").Execute(null);
            runtime.Invoke(table, "EndReorder");
            Assert.True(writes.SequenceEqual(["BPrefer,ANeutral", "BPrefer,AExclude", "AExclude,BPrefer"]));
            Assert.Equal(3, saves);
        });
        Test("HomeOrder 未导航直接Watch不能借VM Attach打开页面活动期", async () =>
        {
            using var f = new HomeOrderFixture();
            f.Page.WatchMoviePilot(f.Service);
            Assert.True(await f.Connect());
            f.Drain();
            Assert.True(f.Service.Available);
            Assert.Equal(4, f.Rows.Count);
            Assert.Equal(0, f.MoviePilotCount);
            Assert.Equal(0, f.Page.DispatcherQueue.Count);
            f.Stable();
        });
        Test("HomeOrder 共享探针入口恢复活动期，未连接隐藏而GET成功原表补齐两项", async () =>
        {
            using var f = new HomeOrderFixture();
            await f.Open();
            Assert.Equal("主页栏目顺序", HomeOrderFixture.Runtime.Get<string>(f.Table, "Label"));
            Assert.Equal(4, f.Rows.Count);
            f.Settings.Settings.MoviePilot.Enabled = true;
            f.Drain();
            Assert.False(f.Service.Available);
            Assert.Equal(0, f.MoviePilotCount);
            Assert.True(await f.Connect());
            Assert.Equal(4, f.Rows.Count, "后台通知只能排队，不能直接重填UI集合");
            f.Drain();
            await f.WaitRows(6);
            Assert.Equal(2, f.MoviePilotCount);
            Assert.Equal(1, f.Reads.Requests);
            Assert.True(double.IsNaN(HomeOrderFixture.Runtime.Get<double>(f.Table, "ListHeight")),
                "主页表按内容伸缩，要为展开的媒体库子项留出空间");
            f.Stable();
        });
        Test("HomeOrder 断线/连接恢复原地4→6，非默认次序与两个取消勾选不丢失", async () =>
        {
            using var f = new HomeOrderFixture();
            await f.Open();
            Assert.True(await f.Connect());
            f.Drain();
            f.Reads.Offline = true;
            Assert.False(await f.Service.RefreshAvailabilityAsync());
            f.Drain();
            await f.WaitRows(4);
            Assert.True(double.IsNaN(HomeOrderFixture.Runtime.Get<double>(f.Table, "ListHeight")),
                "断线后仍由父表按内容测量，不给隐藏的订阅项保留固定高度");
            Assert.Equal(0, f.MoviePilotCount);
            f.Stable();
            f.Reads.Offline = false;
            Assert.True(await f.Connect());
            f.Drain();
            await f.WaitRows(6);
            // 轮播图开着：固定的「媒体库」占第一位，存档里的非默认次序从第二位接上（这一份把订阅排放在最前）。
            Assert.Equal(HomeLayout.Libraries, f.Keys[0]);
            Assert.Equal(HomeLayout.MoviePilotSeries, f.Keys[1]);
            foreach (var row in f.Rows.Cast<object>().Where(row => HomeLayout.IsMoviePilot(HomeOrderFixture.Runtime.Get<string>(row, "Key"))))
                Assert.False(HomeOrderFixture.Runtime.Get<bool>(row, "Visible"));
            f.Stable();
        });
        Test("HomeOrder 聚合多账号时媒体库顺序表写账号用户名，勾选保存的仍是库名", () =>
        {
            using var f = new HomeOrderFixture(secondSource: true);
            Assert.Equal(2, f.Capabilities.Sources.Count);
            Assert.Equal(5, f.Rows.Count);

            var libraryRows = f.Rows.Cast<object>()
                .Where(row => HomeLayout.LibraryId(HomeOrderFixture.Runtime.Get<string>(row, "Key")) is not null)
                .ToArray();
            Assert.Equal(2, libraryRows.Length);
            Assert.Equal("anonymous-user · 最近添加 · 离线电影库",
                HomeOrderFixture.Runtime.Get<string>(libraryRows[0], "Caption"));
            Assert.Equal("second-user · 最近添加 · 离线电影库",
                HomeOrderFixture.Runtime.Get<string>(libraryRows[1], "Caption"));
            Assert.True(libraryRows.All(row => HomeOrderFixture.Runtime.Get<string>(row, "Title") == "最近添加 · 离线电影库"),
                "存档标题不能带账号用户名");

            // 勾一下会写盘：写出去的仍是干净库名，前缀只在屏上，关掉聚合模式后不会留下或叠一层。
            var writes = f.Settings.Writes;
            HomeOrderFixture.Runtime.Set(libraryRows[0], "Visible", false);
            Assert.Equal(writes + 1, f.Settings.Writes);
            Assert.True(f.Settings.Settings.Ui.HomeRows.Where(row => HomeLayout.LibraryId(row.Key) is not null)
                .All(row => row.Title == "最近添加 · 离线电影库"), "保存不能带上屏上的账号用户名");
        });
        Test("HomeOrder 子表用实际库名，媒体库入口与最近添加排分别保存", () =>
        {
            using var f = new HomeOrderFixture(secondSource: true, liveDirectory: true);
            var runtime = HomeOrderFixture.Runtime;
            var entries = runtime.List(LibraryEntries(f), "Rows");
            var keys = f.LibraryDirectory.Select(HomeLayout.LibraryKey).ToArray();
            Assert.True(keys.SequenceEqual(ChoiceKeys(entries)), "默认照目录次序，包括音乐库和另一来源的同 ID 库");
            Assert.Equal("anonymous-user · 离线电影库", runtime.Get<string>(entries[0]!, "Caption"));
            Assert.Equal("second-user · 离线电影库", runtime.Get<string>(entries[2]!, "Caption"));
            Assert.True(entries.Cast<object>().All(row => runtime.Get<bool>(row, "Visible")));
            Assert.Equal(0, f.Settings.Writes);

            runtime.Set(entries[0]!, "Visible", false);
            Assert.Equal(1, f.Settings.Writes);
            var ui = f.Settings.Settings.Ui;
            Assert.True(HomeLayout.Same(f.Saved, HomeLayout.Plan(ui.HomeRows, null)), "子表不能改最近添加排和父行的显示");
            Assert.True(ui.HomeLibraryEntries.Single(entry => entry.Key == keys[2]).Visible, "同 ID 的另一来源库不受影响");
            Assert.Equal("离线电影库", ui.HomeLibraryEntries.Single(entry => entry.Key == keys[0]).Title);
            Assert.False(ui.HomeLibraryEntries.Single(entry => entry.Key == keys[0]).Visible);

            var saved = ui.HomeLibraryEntries.Select(row => (row.Key, row.Title, row.Visible)).ToArray();
            runtime.Set(Choice(f, HomeLayout.Libraries), "Visible", false);
            runtime.Set(Choice(f, keys[1]), "Visible", false);
            Assert.Equal(3, f.Settings.Writes);
            Assert.True(saved.SequenceEqual(ui.HomeLibraryEntries.Select(row => (row.Key, row.Title, row.Visible))),
                "关闭父行及最近添加排后，重新开启时仍应恢复原子表偏好");
        });
        Test("HomeOrder 媒体库子项原生拖动拆插完成才保存，取消保留全表，箭头也能换位", () =>
        {
            using var f = new HomeOrderFixture(liveDirectory: true);
            var runtime = HomeOrderFixture.Runtime;
            var table = LibraryEntries(f);
            var entries = runtime.List(table, "Rows");
            var keys = ChoiceKeys(entries);
            var first = entries[0]!;
            runtime.Invoke(table, "BeginReorder");
            entries.RemoveAt(0);
            entries.Insert(1, first);
            Assert.Equal(0, f.Settings.Writes);
            CompleteReorder(table);
            Assert.Equal(1, f.Settings.Writes);
            Assert.True(keys.Reverse().SequenceEqual(f.Settings.Settings.Ui.HomeLibraryEntries.Select(row => row.Key)));

            runtime.Invoke(table, "BeginReorder");
            entries.RemoveAt(1);
            entries.Insert(0, first);
            runtime.Invoke(table, "CancelReorder");
            Assert.Equal(1, f.Settings.Writes);
            Assert.True(keys.Reverse().SequenceEqual(ChoiceKeys(entries)), "取消落位后恢复原次序");

            runtime.Invoke(table, "BeginReorder");
            entries.RemoveAt(1);
            CompleteReorder(table);
            Assert.Equal(1, f.Settings.Writes);
            Assert.True(keys.Reverse().SequenceEqual(ChoiceKeys(entries)), "拖动取消不丢选项");

            ((ICommand)runtime.Get<object>(first, "UpCommand")).Execute(null);
            Assert.Equal(2, f.Settings.Writes);
            Assert.True(keys.SequenceEqual(ChoiceKeys(entries)));
            Assert.True(keys.SequenceEqual(f.Settings.Settings.Ui.HomeLibraryEntries.Select(row => row.Key)));
            Assert.True(HomeLayout.Same(f.Saved, HomeLayout.Plan(f.Settings.Settings.Ui.HomeRows, null)));
        });
        Test("HomeOrder 刷新目录时维持子表身份，旧拖动不能恢复离线来源或覆盖偏好", () =>
        {
            using var f = new HomeOrderFixture(secondSource: true, liveDirectory: true);
            var runtime = HomeOrderFixture.Runtime;
            var table = LibraryEntries(f);
            var entries = runtime.List(table, "Rows");
            var keys = ChoiceKeys(entries);
            var leaving = entries[2]!;
            Assert.True(ReferenceEquals(table, runtime.Get<object>(Choice(f, HomeLayout.Libraries), "LibraryEntries")));
            Assert.False(runtime.Get<bool>(table, "IsExpanded"), "媒体库子表默认折叠");
            runtime.Set(table, "IsExpanded", true);
            runtime.Set(leaving, "Visible", false);

            runtime.Invoke(table, "BeginReorder");
            entries.RemoveAt(2);
            Revoke(f.SecondSource!);
            f.LibraryDirectory.RemoveAt(2);
            f.LibraryDirectory.Add(f.Source.Bind(new EmbyItem
            {
                Id = "new",
                Name = "新增剧集库",
                Type = EmbyItemType.CollectionFolder,
                CollectionType = "tvshows"
            }));
            runtime.Invoke(f.Vm, "RefreshHomeRows");
            CompleteReorder(table);
            Assert.True(ReferenceEquals(table, LibraryEntries(f)));
            Assert.True(ReferenceEquals(entries, runtime.List(table, "Rows")));
            Assert.True(ReferenceEquals(table, runtime.Get<object>(Choice(f, HomeLayout.Libraries), "LibraryEntries")));
            Assert.True(runtime.Get<bool>(table, "IsExpanded"), "重填父表后保留展开位置");
            Assert.True(f.LibraryDirectory.Select(HomeLayout.LibraryKey).SequenceEqual(ChoiceKeys(entries)));
            Assert.True(runtime.Get<bool>(entries[2]!, "Visible"), "新库默认显示");
            Assert.Equal(1, f.Settings.Writes, "来源切换或旧拖动结束不能保存");

            runtime.Set(leaving, "Visible", true);
            runtime.Set(entries[2]!, "Visible", false);
            Assert.Equal(2, f.Settings.Writes, "已离开的旧行不能提交，当前新行可以提交");
            Assert.False(f.Settings.Settings.Ui.HomeLibraryEntries.Single(row => row.Key == keys[2]).Visible,
                "编辑在线库时要保留离线库偏好");
        });
        Test("HomeOrder 订阅库随真实可用性进入媒体库子表，断线重连保留排序和勾选", async () =>
        {
            using var f = new HomeOrderFixture(liveDirectory: true);
            await f.Open();
            var runtime = HomeOrderFixture.Runtime;
            var subscriptionKey = HomeLibraryLayout.SubscriptionLibraryKey;

            Assert.False(f.LibraryKeys().Contains(subscriptionKey), "MoviePilot 未连接时不应显示订阅库入口");
            Assert.True(await f.Connect());
            f.Drain();
            await f.WaitLibraryEntries(3);

            var table = LibraryEntries(f);
            var rows = runtime.List(table, "Rows");
            var directoryKeys = f.LibraryDirectory.Select(HomeLayout.LibraryKey).ToArray();
            Assert.Equal(3, rows.Count);
            Assert.True(f.LibraryKeys().Contains(subscriptionKey));
            Assert.True(directoryKeys.All(key => f.LibraryKeys().Contains(key)));
            Assert.True(HomeLayout.Same(f.Saved, HomeLayout.Plan(f.Settings.Settings.Ui.HomeRows, null)),
                "新增订阅库入口不能改写父表最近添加排");

            var subscription = rows.Cast<object>().Single(row => runtime.Get<string>(row, "Key") == subscriptionKey);
            var firstLibrary = rows.Cast<object>().Single(row => runtime.Get<string>(row, "Key") == directoryKeys[0]);
            runtime.Invoke(table, "BeginReorder");
            rows.Remove(subscription);
            rows.Insert(0, subscription);
            CompleteReorder(table);
            runtime.Set(firstLibrary, "Visible", false);
            runtime.Set(subscription, "Visible", false);
            var writes = f.Settings.Writes;
            var saved = f.Settings.Settings.Ui.HomeLibraryEntries
                .Select(row => (row.Key, row.Title, row.Visible)).ToArray();
            Assert.Equal(3, writes);
            Assert.Equal(subscriptionKey, saved[0].Key);
            Assert.False(saved[0].Visible);
            Assert.False(saved.Single(row => row.Key == directoryKeys[0]).Visible);

            f.Reads.Offline = true;
            Assert.False(await f.Service.RefreshAvailabilityAsync());
            f.Drain();
            await f.WaitLibraryEntries(2);
            Assert.False(f.LibraryKeys().Contains(subscriptionKey));
            Assert.True(saved.SequenceEqual(f.Settings.Settings.Ui.HomeLibraryEntries
                .Select(row => (row.Key, row.Title, row.Visible))), "订阅库暂不可用时不能清除排序存档");
            Assert.True(HomeLayout.Same(f.Saved, HomeLayout.Plan(f.Settings.Settings.Ui.HomeRows, null)),
                "订阅库可用性不能改写父表");

            f.Reads.Offline = false;
            Assert.True(await f.Connect());
            f.Drain();
            await f.WaitLibraryEntries(3);
            Assert.True(f.LibraryKeys().SequenceEqual([subscriptionKey, directoryKeys[0], directoryKeys[1]]));
            var restored = runtime.List(LibraryEntries(f), "Rows").Cast<object>().ToArray();
            Assert.False(runtime.Get<bool>(restored[0], "Visible"), "订阅库隐藏偏好未恢复");
            Assert.False(runtime.Get<bool>(restored[1], "Visible"), "媒体库隐藏偏好未恢复");
            Assert.True(HomeLayout.Same(f.Saved, HomeLayout.Plan(f.Settings.Settings.Ui.HomeRows, null)),
                "订阅库恢复不能改变父表顺序或勾选");
        });
        Test("HomeOrder 开关轮播只移动媒体库，保留其他行与子表身份，不重存排序", () =>
        {
            using var f = new HomeOrderFixture(secondSource: true, liveDirectory: true);
            var runtime = HomeOrderFixture.Runtime;
            var toggle = ToggleRow(f);
            var original = f.Rows.Cast<object>().ToArray();
            var media = original[0];
            var entries = LibraryEntries(f);
            runtime.Set(entries, "IsExpanded", true);
            var nested = runtime.List(entries, "Rows").Cast<object>().ToArray();
            var edits = new List<NotifyCollectionChangedEventArgs>();
            var properties = new List<string?>();
            ((INotifyCollectionChanged)f.Rows).CollectionChanged += (_, args) => edits.Add(args);
            ((INotifyPropertyChanged)media).PropertyChanged += (_, args) => properties.Add(args.PropertyName);

            foreach (var pinned in new[] { false, true })
            {
                edits.Clear();
                properties.Clear();
                var writes = f.Settings.Writes;
                runtime.Set(toggle, "IsOn", pinned);
                Assert.Equal(writes + 1, f.Settings.Writes, "只保存一次轮播开关");
                Assert.True(HomeLayout.Same(f.Saved, HomeLayout.Plan(f.Settings.Settings.Ui.HomeRows, null)));
                Assert.Equal(1, edits.Count, "禁止 Reset 后逐项重建");
                Assert.Equal(NotifyCollectionChangedAction.Move, edits[0].Action);
                Assert.True(ReferenceEquals(media, edits[0].NewItems![0]));
                Assert.True(original.All(row => f.Rows.Contains(row)));
                Assert.True(ReferenceEquals(entries, runtime.Get<object>(media, "LibraryEntries")));
                Assert.True(runtime.Get<bool>(entries, "IsExpanded"));
                Assert.True(nested.SequenceEqual(runtime.List(entries, "Rows").Cast<object>()));
                Assert.Equal(pinned, runtime.Get<bool>(media, "Pinned"));
                Assert.Equal(pinned ? "\uE72E" : "\uE76F", runtime.Get<string>(media, "HandleGlyph"));
                Assert.Equal(1, properties.Count(name => name == "HandleGlyph"));
                Assert.Equal(!pinned, runtime.Get<bool>(media, "CanUp"));
                Assert.Equal(!pinned, runtime.Get<bool>(media, "CanDown"));
            }
        });
        Test("HomeOrder 解锁后拖媒体库到首行，锁定解锁不重建，也不吞后续编辑", () =>
        {
            using var f = new HomeOrderFixture();
            var runtime = HomeOrderFixture.Runtime;
            var toggle = ToggleRow(f);
            runtime.Set(toggle, "IsOn", false);
            var media = Choice(f, HomeLayout.Libraries);
            var resume = Choice(f, HomeLayout.Resume);
            var writes = f.Settings.Writes;
            runtime.Invoke(f.Table, "BeginReorder");
            f.Rows.Remove(media);
            f.Rows.Insert(0, media);
            Assert.Equal(writes, f.Settings.Writes);
            CompleteReorder(f.Table);
            Assert.Equal(++writes, f.Settings.Writes);
            var changes = 0;
            ((INotifyCollectionChanged)f.Rows).CollectionChanged += (_, _) => changes++;
            foreach (var pinned in new[] { true, false })
            {
                runtime.Set(toggle, "IsOn", pinned);
                Assert.Equal(++writes, f.Settings.Writes);
                Assert.Equal(0, changes);
                Assert.True(ReferenceEquals(media, f.Rows[0]));
                Assert.True(ReferenceEquals(resume, f.Rows[1]));
                Assert.Equal(!pinned, runtime.Get<bool>(media, "CanDown"));
                Assert.Equal(!pinned, runtime.Get<bool>(resume, "CanUp"));
            }
            runtime.Get<ICommand>(media, "DownCommand").Execute(null);
            Assert.Equal(++writes, f.Settings.Writes);
            Assert.Equal(HomeLayout.Resume, f.Keys[0]);
            runtime.Set(resume, "Visible", !runtime.Get<bool>(resume, "Visible"));
            Assert.Equal(++writes, f.Settings.Writes);
        });
        Test("HomeOrder 轮播切换遇到旧拖动和账号离线时解除旧项回调，迟到落位不覆盖偏好", () =>
        {
            using var f = new HomeOrderFixture(secondSource: true, liveDirectory: true);
            var runtime = HomeOrderFixture.Runtime;
            var toggle = ToggleRow(f);
            var departingKey = HomeLayout.LibraryKey(f.LibraryDirectory[^1]);
            var leaving = Choice(f, departingKey);
            var oldMedia = Choice(f, HomeLayout.Libraries);
            runtime.Invoke(f.Table, "BeginReorder");
            f.Rows.Remove(leaving);
            Revoke(f.SecondSource!);
            f.LibraryDirectory.RemoveAt(f.LibraryDirectory.Count - 1);
            runtime.Set(toggle, "IsOn", false);
            CompleteReorder(f.Table);
            Assert.False(f.Keys.Contains(departingKey));
            Assert.False(f.LibraryKeys().Contains(departingKey));
            Assert.False(ReferenceEquals(oldMedia, Choice(f, HomeLayout.Libraries)));
            runtime.Set(leaving, "Visible", false);
            runtime.Set(oldMedia, "Visible", false);
            runtime.Get<ICommand>(leaving, "UpCommand").Execute(null);
            Assert.Equal(1, f.Settings.Writes);
            Assert.True(HomeLayout.Same(f.Saved, HomeLayout.Plan(f.Settings.Settings.Ui.HomeRows, null)));
            runtime.Set(Choice(f, HomeLayout.Libraries), "Visible", false);
            Assert.Equal(2, f.Settings.Writes);
        });
        Test("HomeOrder 轮播开着时媒体库固定第一位，关掉放开再开回来", () =>
        {
            using var f = new HomeOrderFixture();
            Assert.True(f.Settings.Settings.Ui.ShowHomeBanner, "夹具默认轮播图开着");
            Assert.Equal(HomeLayout.Libraries, f.Keys[0]);
            var library = Choice(f, HomeLayout.Libraries);
            Assert.True(HomeOrderFixture.Runtime.Get<bool>(library, "Pinned"));
            Assert.False(HomeOrderFixture.Runtime.Get<bool>(library, "CanUp"));
            Assert.False(HomeOrderFixture.Runtime.Get<bool>(library, "CanDown"));

            // 第二排不能挪到固定项前面，按了也不动。
            var second = f.Rows[1]!;
            Assert.False(HomeOrderFixture.Runtime.Get<bool>(second, "CanUp"));
            ((ICommand)HomeOrderFixture.Runtime.Get<object>(second, "UpCommand")).Execute(null);
            Assert.Equal(HomeLayout.Libraries, f.Keys[0]);

            // 轮播关掉：固定放开，次序照存档（这一份把订阅排放在最前，断线时「继续观看」打头）。
            var toggle = ToggleRow(f);
            HomeOrderFixture.Runtime.Set(toggle, "IsOn", false);
            Assert.False(f.Settings.Settings.Ui.ShowHomeBanner);
            Assert.Equal(HomeLayout.Resume, f.Keys[0]);
            Assert.False(HomeOrderFixture.Runtime.Get<bool>(Choice(f, HomeLayout.Libraries), "Pinned"));

            HomeOrderFixture.Runtime.Set(toggle, "IsOn", true);
            Assert.True(f.Settings.Settings.Ui.ShowHomeBanner);
            Assert.Equal(HomeLayout.Libraries, f.Keys[0]);
            Assert.True(HomeOrderFixture.Runtime.Get<bool>(Choice(f, HomeLayout.Libraries), "Pinned"));
        });
        Test("HomeOrder 主页外层列表直接移除再插入，开关轮播后仍可拖动并保留勾选", () =>
        {
            using var f = new HomeOrderFixture();
            var runtime = HomeOrderFixture.Runtime;
            Assert.False(runtime.Get<bool>(f.Table, "EnableSpring"));
            var toggle = ToggleRow(f);
            var resume = Choice(f, HomeLayout.Resume);
            var media = Choice(f, HomeLayout.Libraries);
            runtime.Set(toggle, "IsOn", false);
            runtime.Set(resume, "Visible", false);
            Assert.True(ReferenceEquals(resume, f.Rows[0]));
            var writes = f.Settings.Writes;
            // 主页外层未启用详情优先级弹簧。直接走原生集合通知，不人为调用 BeginReorder / EndReorder。
            f.Rows.RemoveAt(0);
            Assert.Equal(writes, f.Settings.Writes);
            f.Rows.Insert(1, resume);
            Assert.Equal(writes + 1, f.Settings.Writes);
            Assert.True(ReferenceEquals(media, f.Rows[0]) && ReferenceEquals(resume, f.Rows[1]));
            runtime.Set(toggle, "IsOn", true);
            runtime.Set(toggle, "IsOn", false);
            Assert.True(ReferenceEquals(media, f.Rows[0]) && ReferenceEquals(resume, f.Rows[1]));
            Assert.False(runtime.Get<bool>(resume, "Visible"));
            var saved = f.Settings.Settings.Ui.HomeRows;
            Assert.False(saved.Single(row => row.Key == HomeLayout.Resume).Visible);
            Assert.True(saved.FindIndex(row => row.Key == HomeLayout.Libraries) < saved.FindIndex(row => row.Key == HomeLayout.Resume));
            Assert.Equal(writes + 3, f.Settings.Writes);
        });
        Test("HomeOrder 固定项被拖到后面自己落回第一位，别的排照常换位", () =>
        {
            using var f = new HomeOrderFixture();
            var library = Choice(f, HomeLayout.Libraries);
            var writes = f.Settings.Writes;

            // ListView 换位走 Remove ＋ Add 两下：插回来那一拍把固定项拉回第一位，只写一次盘。
            f.Rows.RemoveAt(0);
            f.Rows.Insert(2, library);
            Assert.Equal(HomeLayout.Libraries, f.Keys[0]);
            Assert.Equal(writes + 1, f.Settings.Writes);

            // 固定项下面照常能挪（那两行不归它管）。
            var next = Choice(f, HomeLayout.Resume);
            Assert.False(HomeOrderFixture.Runtime.Get<bool>(next, "CanUp"));
            Assert.True(HomeOrderFixture.Runtime.Get<bool>(next, "CanDown"));
            ((ICommand)HomeOrderFixture.Runtime.Get<object>(next, "DownCommand")).Execute(null);
            Assert.Equal(HomeLayout.Libraries, f.Keys[0]);
            Assert.Equal(HomeLayout.NextUp, f.Keys[1]);
        });
        Test("HomeOrder 重复进入只接收一次动画档位变化，离页不再更新", async () =>
        {
            using var f = new HomeOrderFixture();
            await f.Open();
            await f.Open();
            var updates = f.Page.MotionUpdates;
            Shell.Views.HomeMotion.Raise();
            Assert.Equal(updates + 1, f.Page.MotionUpdates);
            f.Page.ReleaseHosted();
            Shell.Views.HomeMotion.Raise();
            Assert.Equal(updates + 1, f.Page.MotionUpdates);
        });
        Test("HomeOrder Release后直接Watch仍拒绝，共享活动期重入才同步最新可用性", async () =>
        {
            using var f = new HomeOrderFixture();
            await f.Open();
            Assert.True(await f.Connect());
            f.Drain();
            f.Page.ReleaseHosted();
            f.Page.WatchMoviePilot(f.Service);
            f.Reads.Offline = true;
            Assert.False(await f.Service.RefreshAvailabilityAsync());
            Assert.Equal(0, f.Page.DispatcherQueue.Count);
            Assert.Equal(6, f.Rows.Count, "活动期结束不应让离树旧表偷偷更新");
            await f.Open();
            await f.WaitRows(4);
            f.Reads.Offline = false;
            Assert.True(await f.Connect());
            f.Drain();
            await f.WaitRows(6);
            f.Stable();
        });
        Test("HomeOrder MP关闭/恢复期间设置页离树；活动期重入4→6且Rows稳定", async () =>
        {
            using var f = new HomeOrderFixture();
            await f.Open();
            Assert.True(await f.Connect());
            f.Drain();
            f.Page.ReleaseHosted();
            f.Settings.Settings.MoviePilot.Enabled = false;
            Assert.Equal(6, f.Rows.Count);
            await f.Open();
            await f.WaitRows(4);
            f.Page.ReleaseHosted();
            Assert.True(await f.Connect());
            Assert.Equal(4, f.Rows.Count);
            await f.Open();
            await f.WaitRows(6);
            f.Stable();
        });
        Test("HomeOrder 旧活动期已排队连接回调不能穿过Release后重入", async () =>
        {
            using var f = new HomeOrderFixture();
            await f.Open();
            Assert.True(await f.Connect());
            Assert.True(f.Page.DispatcherQueue.Count > 0);
            f.Page.ReleaseHosted();
            f.Settings.Settings.MoviePilot.Enabled = false;
            await f.Open();
            await f.WaitRows(4);
            f.Drain();
            Assert.Equal(4, f.Rows.Count);
            Assert.False(f.Service.Available);
            f.Stable();
        });
        foreach (var category in new[] { "关于", "界面", "快捷键" })
            Test($"HomeOrder 停在{category}时保持当前分类，回主页才同步当前可用性", async () =>
            {
                using var f = new HomeOrderFixture();
                await f.Open();
                var runtime = HomeOrderFixture.Runtime;
                runtime.Set(f.Vm, "SelectedCategory", category);
                Assert.True(await f.Connect());
                f.Drain();
                Assert.Equal(4, f.Rows.Count);
                Assert.Equal(category, runtime.Get<string>(f.Vm, "SelectedCategory"));
                Assert.Equal(category == "界面" ? "Visible" : "Collapsed", runtime.Get<object>(f.Vm, "AppearanceHeaderVisibility").ToString());
                Assert.Equal(category == "快捷键" ? "Visible" : "Collapsed", runtime.Get<object>(f.Vm, "ShortcutSearchVisibility").ToString());
                runtime.Set(f.Vm, "SelectedCategory", "主页");
                await f.WaitRows(6);
                f.Stable();
            });
        Test("HomeOrder 原样缓存重入调用先开共享活动期，保留投影后的5项与真实表身份", async () =>
        {
            using var f = new HomeOrderFixture();
            // 与生产探针夹具一致：聚合模式开着，设置表不排「接下来看」（2026-11-03 起的行数口径）。
            f.Settings.Settings.AggregateMode = true;
            await f.Open();
            Assert.True(await f.Connect());
            f.Drain();
            await f.Reopen();
            Assert.Equal(5, f.Rows.Count);
            f.Reads.Offline = true;
            Assert.False(await f.Service.RefreshAvailabilityAsync());
            f.Drain();
            await f.WaitRows(3);
            f.Stable();
        });
        Test("HomeOrder 未开启活动期的错误等待仍实际UntilAsync超时，不延时洗绿", async () =>
        {
            using var f = new HomeOrderFixture();
            f.Page.WatchMoviePilot(f.Service);
            Assert.True(await f.Connect());
            f.Drain();
            try { await f.WaitRows(6); throw new AssertionException("错误夹具必须超时"); }
            catch (TimeoutException error) { Assert.Contains("未等到预期状态", error.Message); }
            Assert.Equal(4, f.Rows.Count);
            f.Stable();
        });
    }

    private static object Choice(HomeOrderFixture fixture, string key) =>
        fixture.Rows.Cast<object>().Single(row => HomeOrderFixture.Runtime.Get<string>(row, "Key") == key);

    private static object LibraryEntries(HomeOrderFixture fixture) =>
        HomeOrderFixture.Runtime.Get<object>(fixture.Table, "LibraryEntries")
            ?? throw new AssertionException("找不到媒体库的子排序表");

    private static string[] ChoiceKeys(IList rows) =>
        rows.Cast<object>().Select(row => HomeOrderFixture.Runtime.Get<string>(row, "Key")).ToArray();

    private static void CompleteReorder(object table) =>
        table.GetType().GetMethod("EndReorder",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            binder: null, types: Type.EmptyTypes, modifiers: null)!.Invoke(table, null);

    private static void Revoke(EmbySessionScope source)
    {
        var identity = typeof(EmbySessionScope).GetProperty("IdentityState",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(source)!;
        ((CancellationTokenSource)identity.GetType().GetProperty("Lifetime")!.GetValue(identity)!).Cancel();
    }

    /// <summary>「显示主页轮播大图」那一行的真对象 —— Shell 程序集只在运行时加载，这里按反射取。</summary>
    private static object ToggleRow(HomeOrderFixture fixture) =>
        ((IEnumerable)fixture.Sections).Cast<object>()
            .SelectMany(section => HomeOrderFixture.Runtime.List(section, "Rows").Cast<object>())
            .Single(row => HomeOrderFixture.Runtime.Get<string>(row, "Label") == "显示主页轮播大图");

    private static void CoverageContract(string root)
    {
        var source = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "ShellNavigationProbe.HomeOrder.cs"));
        var sources = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "ShellNavigationProbe.HomeSources.cs"));
        Assert.Contains("MeasureHomeOrderList(hiddenList)", source);
        Assert.Contains("MeasureHomeOrderList(list)", sources);
        Assert.Contains("list.ContainerFromIndex(index)", source);
        Assert.Contains("HomeOrderProbeGeometry.Fits(list.Items.Count, list.ActualHeight, topInset, bottomInset, rows)", source);
        Assert.False(source.Contains("ActualHeight - table.ListHeight", StringComparison.Ordinal));
        Assert.False(sources.Contains("ActualHeight - table.ListHeight", StringComparison.Ordinal));
        Assert.Equal(4, System.Text.RegularExpressions.Regex.Matches(source,
            @"BeginSettingsFixtureVisit\(settings\);\s+settings\.WatchMoviePilot\(service\);").Count,
            "初入、缓存重入和MP关/开恢复统一复用共享入口");
        Assert.False(source.Contains("private static void BeginSettingsFixtureVisit", StringComparison.Ordinal), "不能重复定义共享入口");
        Assert.Contains("settings.ReleaseHosted();\n            _root.Children.Remove(settings);", source);
        foreach (var assertion in new[]
        {
            "关闭时排序表仍有 MP 或标题未改", "未连接时排序表显示 MP", "排序表未实现订阅勾选控件",
            "电影订阅勾选未保存", "假断线没有撤销可用性", "断线后排序表没有收起整行或仍有空白",
            "断线后有效列表项仍有订阅控件", "假连接未恢复", "恢复连接丢失原次序或勾选",
            "缓存设置页重入未恢复订阅排序", "主页未采用排序表次序", "混排订阅命中了隐藏的标题或条带",
            "订阅标题与封面之间缺少间距", "订阅混排的轮播折叠阈值漂移", "取消电视剧勾选影响了电影排",
            "关闭后连接未恢复", "关闭后恢复丢失电视剧勾选", "主页排序触发了订阅写操作"
        }) Assert.Contains(assertion, source);
        foreach (var evidence in new[]
        {
            "new[] { 1100, 760 }", "settings-home-order-{width}.png", "settings-home-order-offline.png",
            "settings-home-order-restored.png", "home-subscription-order-{width}.png",
            "home-subscription-order-overlay.png", "home-subscription-order-disabled.png",
            "movieCheck.IsChecked = false", "while (series.CanUp)",
            "choices.Single(row => row.Key == HomeLayout.Resume).DownCommand.Execute(null)",
            "before.HasNext && after.HasNext && Math.Abs(before.Line - after.Line) < 2",
            "home.HomeRows.All(row => row is not MoviePilotHomeRow)", "await UntilAsync(() => choices.Count == 5)",
            "server.Writes.Count == 0"
        }) Assert.Contains(evidence, source);
    }
}
