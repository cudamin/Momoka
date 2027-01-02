using System.Collections;
using System.Net;
using System.Reflection;
using System.Text.Json;
using Momoka.Emby;
using static Momoka.Tests.LibraryResumePagingTests;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>Actual Release LibraryViewModel and CardItem, with read-only anonymous HTTP and a UI queue.</summary>
internal static class LibraryDeepReturnTests
{
    public static int Run(string shellPath, string root)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var shell = new ShellFixture(shellPath, root);
        Case("媒体库缩放：四后端卡片与行高同轮更新，跨列保留集合、卡片和选择", () =>
        {
            foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
            {
                using var fixture = new Fixture(shell, 40, firstKind: kind);
                var vm = fixture.CreateLibraryView();
                try
                {
                    // 验证正式Attach后的几何链，不借只支持Emby分页的匿名HTTP响应模拟其它后端。
                    var collection = (IList)shell.Get<object>(vm, "Cards");
                    for (var index = 0; index < 12; index++)
                        collection.Add(shell.Invoke(vm, "NewCard", fixture.Source("a").Bind(Movie(index)))!);
                    var cards = Cards(vm).ToArray();
                    Assert.Equal(12, cards.Length, kind + " 正式VM必须接入测试卡片");
                    shell.Set(cards[0], "IsSelecting", true);
                    var changes = new HashSet<string>();
                    System.ComponentModel.PropertyChangedEventHandler changed = (_, args) => changes.Add(args.PropertyName ?? string.Empty);
                    ((System.ComponentModel.INotifyPropertyChanged)vm).PropertyChanged += changed;
                    foreach (var width in new[] { 734d, 730d, 633d, 635d, 1198d, 734d })
                    {
                        changes.Clear();
                        var previousColumns = shell.Get<int>(vm, "GridColumns");
                        shell.Invoke(vm, "ResizeGrid", width);
                        var cardWidth = shell.Get<int>(vm, "CardWidth");
                        Assert.Equal((double)cardWidth, shell.Get<double>(vm, "CellWidth"), kind + " 卡片和网格宽度必须同源");
                        Assert.True(Cards(vm).All(card => shell.Get<double>(card, "CardWidth") == cardWidth),
                            kind + " 拖动期间卡片不能等防抖才变宽");
                        Assert.Equal(LibraryCardMetrics.Height(LibraryView.Poster, cardWidth)
                            + Momoka.Infrastructure.CardSize.Chrome, shell.Get<double>(vm, "RowHeight"), kind + " 行高必须跟随卡片宽度");
                        if (previousColumns != shell.Get<int>(vm, "GridColumns"))
                            Assert.True(changes.Contains("GridColumns"), kind + " 原生布局必须收到列数变化通知");
                        shell.Invoke(vm, "RebuildGrid");
                        Assert.True(ReferenceEquals(collection, shell.Get<object>(vm, "Cards")), kind + " 绑定集合必须保留实例");
                        Assert.True(Cards(vm).SequenceEqual(cards), kind + " 缩放不能重建卡片");
                        Assert.True(shell.Get<bool>(cards[0], "IsSelecting"), kind + " 缩放不能清除选择状态");
                    }
                }
                finally { ((IDisposable)vm).Dispose(); }
            }
            return Task.CompletedTask;
        });
        Case("媒体库缩放：卡片、网格和重挂通知期间读到同一个宽度，换档只通知一次", () =>
        {
            using var fixture = new Fixture(shell, 0);
            using var vm = (IDisposable)fixture.CreateLibraryView();
            var cards = (IList)shell.Get<object>(vm, "Cards");
            var card = shell.Invoke(vm, "NewCard", fixture.Source("a").Bind(Movie(0)))!;
            cards.Add(card);
            var sizes = new List<(int Card, double Cell)>();
            var changes = new List<string>();
            ((System.ComponentModel.INotifyPropertyChanged)card).PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == "CardWidth") ReadSize();
            };
            ((System.ComponentModel.INotifyPropertyChanged)vm).PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is "CardWidth" or "CellWidth" or "RowHeight")
                {
                    changes.Add(args.PropertyName);
                    ReadSize();
                }
            };
            void ReadSize() => sizes.Add((shell.Get<int>(vm, "CardWidth"), shell.Get<double>(vm, "CellWidth")));

            Assert.True((bool)shell.Invoke(vm, "ResizeGrid", 635d)!);
            Assert.True(sizes.Count == 4, "一次卡片宽度和三次页面尺寸通知");
            Assert.True(sizes.All(size => size.Card == size.Cell), string.Join(", ", sizes));
            Assert.False((bool)shell.Invoke(vm, "ResizeGrid", 635d)!);
            Assert.Equal(4, sizes.Count);
            changes.Clear();
            var display = shell.Get<LibraryDisplay>(vm, "Display");
            display.CardSize = LibraryCardSize.ExtraLarge;
            shell.Invoke(vm, "ApplyDisplay", display, false, false);
            foreach (var property in new[] { "CardWidth", "CellWidth", "RowHeight" })
                Assert.Equal(1, changes.Count(name => name == property), property);
            sizes.Clear();
            fixture.Reattach(vm, searchTerm: "匿名");
            Assert.True(sizes.Count > 0);
            Assert.True(sizes.All(size => size.Card == size.Cell), string.Join(", ", sizes));
            Assert.Equal(0, fixture.RequestCount);
            return Task.CompletedTask;
        });
        Case("媒体库缩放：首张卡通知中再次缩放，旧尺寸不能覆盖剩余卡片", () =>
        {
            using var fixture = new Fixture(shell, 0);
            using var vm = (IDisposable)fixture.CreateLibraryView();
            var cards = (IList)shell.Get<object>(vm, "Cards");
            for (var index = 0; index < 12; index++)
                cards.Add(shell.Invoke(vm, "NewCard", fixture.Source("a").Bind(Movie(index)))!);

            var nested = false;
            ((System.ComponentModel.INotifyPropertyChanged)cards[0]!).PropertyChanged += (_, args) =>
            {
                if (nested || args.PropertyName != "CardWidth") return;
                nested = true;
                Assert.True((bool)shell.Invoke(vm, "ResizeGrid", 120d)!);
            };
            Assert.True((bool)shell.Invoke(vm, "ResizeGrid", 635d)!);
            Assert.True(nested);
            AssertWallFit(vm, 120, 1);
            Assert.True(Cards(vm).All(card => shell.Get<double>(card, "CardWidth") == 120));
            Assert.False((bool)shell.Invoke(vm, "ResizeGrid", 120d)!);
            Assert.Equal(0, fixture.RequestCount);
            return Task.CompletedTask;
        });
        Case("媒体库缩放：全局收藏不刷新搜索组，切入搜索后每种卡片立即使用当前尺寸", () =>
        {
            using var fixture = new Fixture(shell, 0);
            using var vm = (IDisposable)fixture.CreateSearchView("词");
            var cards = (IList)shell.Get<object>(vm, "Cards");
            var groups = (IList)shell.Get<object>(vm, "SearchGroups");
            void Fill()
            {
                foreach (var type in new[] { EmbyItemType.Movie, EmbyItemType.Episode })
                {
                    var item = fixture.Source("a").Bind(new EmbyItem { Id = type, Name = "匿名", Type = type });
                    cards.Add(shell.Invoke(vm, "NewCard", item)!);
                }
                Assert.Equal(2, groups.Count);
            }
            Fill();
            object[] original = [.. groups.Cast<object>()];
            var changes = 0;
            foreach (var group in original)
                ((System.ComponentModel.INotifyPropertyChanged)group).PropertyChanged += (_, _) => changes++;

            cards.Clear();
            fixture.Reattach(vm, favorites: true);
            changes = 0;
            shell.Invoke(vm, "ResizeGrid", 635d);
            Assert.Equal(0, changes, "全局收藏没有搜索行，无需触发布局");
            fixture.Reattach(vm, searchTerm: "新词");
            Fill();
            Assert.True(groups.Cast<object>().SequenceEqual(original, ReferenceEqualityComparer.Instance));
            foreach (var width in new[] { 635d, 1198d, 120d })
            {
                shell.Invoke(vm, "ResizeGrid", width);
                foreach (var group in original)
                {
                    var card = ((IList)shell.Get<object>(group, "Cards"))[0]!;
                    Assert.Equal(shell.Get<int>(vm, "CardWidth"), shell.Get<int>(group, "CardWidth"));
                    Assert.Equal(shell.Get<double>(card, "PosterHeight") + Momoka.Infrastructure.CardSize.Chrome,
                        shell.Get<double>(group, "RowHeight"));
                }
            }
            Assert.Equal(0, fixture.RequestCount);
            return Task.CompletedTask;
        });
        Case("媒体库缩放：从两侧经过换行边界时保持列数，拖远后正常换列", () =>
        {
            using var fixture = new Fixture(shell, 40);
            var vm = fixture.CreateLibraryView();
            try
            {
                foreach (var (width, columns) in new (double Width, int Columns)[]
                {
                    (600, 3), (633, 3), (635, 3), (633, 3), (635, 3),
                    (650.75, 3), (651, 4), (680, 4), (635, 4), (633, 4), (635, 4), (633, 4),
                    (619.25, 4), (619, 3), (600, 3), (1700, 9), (120, 1)
                })
                {
                    shell.Invoke(vm, "ResizeGrid", width);
                    AssertWallFit(vm, width, columns);
                }
            }
            finally { ((IDisposable)vm).Dispose(); }
            return Task.CompletedTask;
        });
        Case("媒体库缩放：同一宽度下切换封面档位会重新选列", () =>
        {
            using var fixture = new Fixture(shell, 40);
            var vm = fixture.CreateLibraryView();
            try
            {
                shell.Invoke(vm, "ResizeGrid", 600d);
                shell.Invoke(vm, "ResizeGrid", 635d);
                AssertWallFit(vm, 635, 3);

                var display = shell.Get<LibraryDisplay>(vm, "Display");
                display.CardSize = LibraryCardSize.ExtraLarge;
                shell.Invoke(vm, "ApplyDisplay", display, false, false);
                AssertWallFit(vm, 635, 2);

                display.CardSize = LibraryCardSize.Default;
                shell.Invoke(vm, "ApplyDisplay", display, false, false);
                AssertWallFit(vm, 635, 4);
            }
            finally { ((IDisposable)vm).Dispose(); }
            return Task.CompletedTask;
        });
        TestHarness.Test("媒体库缩放：原生布局不再二次Fill扩宽，列数与尺寸共用VM", () =>
        {
            var xaml = System.Xml.Linq.XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Views/LibraryPage.xaml"));
            var layout = xaml.Descendants().Single(node => node.Name.LocalName == "UniformGridLayout"
                && node.Attributes().Any(attribute => attribute.Name.LocalName == "Name" && attribute.Value == "CardLayout"));
            Assert.Equal("None", layout.Attribute("ItemsStretch")!.Value);
            Assert.Equal("{x:Bind ViewModel.GridColumns, Mode=OneWay}", layout.Attribute("MaximumRowsOrColumns")!.Value);
            Assert.Equal("{x:Bind ViewModel.CellWidth, Mode=OneWay}", layout.Attribute("MinItemWidth")!.Value);
            Assert.Equal("{x:Bind ViewModel.RowHeight, Mode=OneWay}", layout.Attribute("MinItemHeight")!.Value);
            var page = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/Views/LibraryPage.xaml.cs"));
            Assert.False(page.Contains("UniformGridLayoutItemsStretch.Fill", StringComparison.Ordinal),
                "ApplyView 不能覆盖静态None配置");
        });
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin })
            Case($"电视预告 {kind}：去重、删除和重试使用实际读取进度，日期页不写媒体库快照", async () =>
            {
                using var fixture = new Fixture(shell, 0, firstKind: kind);
                var store = new BrowseSnapshotStore();
                using var vm = (IDisposable)fixture.CreateLibraryView(store, collectionType: "tvshows",
                    section: LibrarySection.Upcoming);
                var reads = new List<int>();
                var fail = false;
                fixture.Transport.LibraryReply = (path, query) =>
                {
                    Assert.True(path.EndsWith("/Shows/Upcoming", StringComparison.Ordinal));
                    Assert.Equal("library", query["ParentId"]);
                    var start = int.Parse(query["StartIndex"], System.Globalization.CultureInfo.InvariantCulture);
                    reads.Add(start);
                    if (fail) return new HttpResponseMessage(HttpStatusCode.Forbidden);
                    int[] ids = start switch { 0 => [1, 2, 2], 2 => [2, 3], _ => [] };
                    return JsonReply(JsonSerializer.Serialize(new ItemsResult
                    {
                        Items = ids.Select(id => new EmbyItem
                        {
                            Id = "e" + id, Type = EmbyItemType.Episode, Name = "匿名剧集", PremiereDate = DateTimeOffset.UnixEpoch
                        }).ToList(),
                        TotalRecordCount = 8
                    }));
                };
                await Load(vm, true);
                Assert.True(Cards(vm).Select(Id).SequenceEqual(["e1", "e2"]));
                Assert.Equal(0, store.LibraryKeys.Count);
                var retained = Cards(vm)[1];
                var token = shell.Get<CancellationToken>(vm, "QueryToken");
                Assert.True(await (Task<bool>)shell.Invoke(vm, "RemoveAsync", Cards(vm)[0], token, true)!);
                Assert.True(ReferenceEquals(retained, Cards(vm).Single()));
                await Load(vm, false);
                Assert.True(Cards(vm).Select(Id).SequenceEqual(["e2", "e3"]));
                Assert.True(ReferenceEquals(retained, Cards(vm)[0]));
                await Load(vm, false);
                Assert.False(shell.Get<bool>(vm, "HasMore"));
                await Load(vm, false);
                Assert.True(reads.SequenceEqual([0, 2, 4]), string.Join(',', reads));
                fail = true;
                await Load(vm, true);
                Assert.Equal("Visible", shell.Get<object>(vm, "UpcomingErrorVisibility").ToString());
                Assert.Equal(0, Cards(vm).Count);
                fail = false;
                await Load(vm, true);
                Assert.True(Cards(vm).Select(Id).SequenceEqual(["e1", "e2"]));
                Assert.True(shell.Get<bool>(vm, "HasMore"));
                Assert.True(reads.SequenceEqual([0, 2, 4, 0, 0]), string.Join(',', reads));
                Assert.Equal(reads.Count, fixture.RequestCount);
                shell.Invoke(vm, "Cancel");
                Assert.Equal(0, store.LibraryKeys.Count);
            });
        foreach (var count in new[] { 0, 3 })
            Case($"暖缓存：读取失败后恢复 {count} 项，重试按钮收到收起通知且恢复不发请求", async () =>
            {
                using var fixture = new Fixture(shell, count);
                fixture.Transport.Rows["a"] = Enumerable.Range(0, count).Select(Movie).ToList();
                var store = new BrowseSnapshotStore();
                using var failed = (IDisposable)fixture.CreateLibraryView(store);
                fixture.Transport.LibraryFailure = HttpStatusCode.ServiceUnavailable;
                await Load(failed, true);
                Assert.Equal("Visible", shell.Get<object>(failed, "RetryVisibility").ToString());
                Assert.Equal(0, store.LibraryKeys.Count, "失败的首屏不能进入缓存");
                Assert.False((bool)shell.Invoke(failed, "RestoreSnapshot")!);
                fixture.Transport.LibraryFailure = null;
                using (var success = (IDisposable)fixture.CreateLibraryView(store))
                    await Load(success, true);
                Assert.Equal(1, store.LibraryKeys.Count);
                var before = fixture.RequestCount;
                var changes = new List<string>();
                ((System.ComponentModel.INotifyPropertyChanged)failed).PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == "RetryVisibility")
                        changes.Add(shell.Get<object>(failed, "RetryVisibility").ToString()!);
                };
                Assert.True((bool)shell.Invoke(failed, "RestoreSnapshot")!);
                Assert.Equal(count, Cards(failed).Count);
                Assert.Equal(count == 0, shell.Get<bool>(failed, "ShowEmptyNotice"));
                Assert.Equal<int?>(count, shell.Get<int?>(failed, "CachedLibraryTotal"));
                Assert.Equal(before, fixture.RequestCount);
                Assert.Equal("Collapsed", string.Join(',', changes));
            });

        foreach (var change in new[] { "revoked", "inactive", "permissions" })
            Case($"暖缓存：挂接后到首帧间来源或访问改变，拒绝旧内容 {change}", async () =>
            {
                using var fixture = new Fixture(shell, 2, secondSource: true);
                fixture.Transport.Rows["a"] = [Movie(1), Movie(2)];
                var store = new BrowseSnapshotStore();
                using (var first = (IDisposable)fixture.CreateLibraryView(store))
                    await Load(first, true);
                using var warm = (IDisposable)fixture.CreateLibraryView(store);
                Assert.Equal<int?>(2, shell.Get<int?>(warm, "CachedLibraryTotal"));
                var before = fixture.RequestCount;
                if (change == "revoked") fixture.RevokeHomeSource("a");
                if (change == "inactive") shell.Invoke(warm, "Cancel");
                if (change == "permissions")
                {
                    var source = fixture.Source("a");
                    fixture.Session.ReplaceClient(source, source.Connection with { IsAdministrator = false });
                }
                fixture.SelectDefault("b");
                Assert.False((bool)shell.Invoke(warm, "RestoreSnapshot")!);
                Assert.Null(shell.Get<int?>(warm, "CachedLibraryTotal"));
                Assert.False(shell.Get<bool>(warm, "RestoredFromCache"));
                Assert.Equal(0, Cards(warm).Count);
                Assert.Equal(before, fixture.RequestCount);
            });

        foreach (var count in new[] { 0, 2 })
            Case($"首屏封面占位：精确缓存 {count} 项，只供同一查询和账号读取", async () =>
            {
                using var fixture = new Fixture(shell, count, secondSource: true);
                fixture.Transport.Rows["a"] = Enumerable.Range(0, count).Select(Movie).ToList();
                var store = new BrowseSnapshotStore();
                var cold = fixture.CreateLibraryView(store);
                using var coldLifetime = (IDisposable)cold;
                Assert.Null(shell.Get<int?>(cold, "CachedLibraryTotal"), "冷库总数尚未知");
                Assert.Equal(0, fixture.RequestCount, "查询占位上限不应发 HTTP");

                await Load(cold, true);
                Assert.Equal(count, Cards(cold).Count);
                Assert.True(fixture.Transport.LibraryReads.Count > 0, "已使用匿名列表响应");
                shell.Invoke(cold, "Cancel");
                Assert.Null(shell.Get<int?>(cold, "CachedLibraryTotal"), "离页的 VM 不能再提供缓存总数");
                var before = fixture.RequestCount;

                var request = Request(cold);
                var warm = fixture.CreateLibraryView(store, request);
                using (var warmLifetime = (IDisposable)warm)
                {
                    Assert.Equal<int?>(count, shell.Get<int?>(warm, "CachedLibraryTotal"));
                    Assert.Equal(0, Cards(warm).Count, "读取占位上限不能提早回填真实卡片");
                }

                var changed = fixture.CreateLibraryView(store, parentType: EmbyItemType.Folder);
                using (var changedLifetime = (IDisposable)changed)
                    Assert.Null(shell.Get<int?>(changed, "CachedLibraryTotal"), "另一查询需要自己的总数");

                shell.Set(request, "Source", fixture.Source("b"));
                var other = fixture.CreateLibraryView(store, request);
                using var otherLifetime = (IDisposable)other;
                Assert.Null(shell.Get<int?>(other, "CachedLibraryTotal"), "同一库 ID 不能跨账号使用旧总数");
                Assert.Equal(before, fixture.RequestCount);
            });

        Case("首屏封面占位：Jellyfin 首字查询的总数与整库快照分开", async () =>
        {
            using var fixture = new Fixture(shell, 32, firstKind: MediaServerKind.Jellyfin);
            var movies = Enumerable.Range(0, 32).Select(Movie).ToList();
            movies[0].Name = "Beta";
            movies[1].Name = "Bravo";
            var requests = new List<Uri>();
            fixture.Transport.SearchReply = uri =>
            {
                requests.Add(uri);
                var rows = uri.Query.Contains("NameStartsWith=B", StringComparison.Ordinal)
                    ? movies.Take(2).ToList()
                    : movies;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new ItemsResult { Items = rows, TotalRecordCount = rows.Count }))
                });
            };
            var store = new BrowseSnapshotStore();
            var filtered = fixture.CreateLibraryView(store);
            using var filteredLifetime = (IDisposable)filtered;
            await Load(filtered, true);
            Assert.Equal<int?>(32, shell.Get<int?>(filtered, "CachedLibraryTotal"));

            var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Action onArrival = () => arrived.TrySetResult();
            var pageArrived = filtered.GetType().GetEvent("PageArrived", BindingFlags.Instance | BindingFlags.NonPublic)!;
            pageArrived.GetAddMethod(true)!.Invoke(filtered, [onArrival]);
            try
            {
                Assert.True((bool)shell.Invoke(filtered, "ChooseAlphaPrefix", "B")!);
                await arrived.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Assert.True(requests[^1].Query.Contains("NameStartsWith=B", StringComparison.Ordinal));
                Assert.Equal(2, Cards(filtered).Count);
                Assert.Equal<int?>(2, shell.Get<int?>(filtered, "CachedLibraryTotal"));
            }
            finally { pageArrived.GetRemoveMethod(true)!.Invoke(filtered, [onArrival]); }

            shell.Invoke(filtered, "CaptureAnchor", 1, -12d, 4);
            shell.Invoke(filtered, "Cancel");
            var before = requests.Count;
            var returned = fixture.CreateLibraryView(store, Request(filtered));
            using var returnedLifetime = (IDisposable)returned;
            Assert.Equal("B", shell.Get<string?>(returned, "AlphaPrefix"));
            Assert.True(shell.Get<bool>(returned, "HasSavedAnchor"));
            Assert.Equal<int?>(2, shell.Get<int?>(returned, "CachedLibraryTotal"));
            Assert.Equal(0, Cards(returned).Count);

            var reopened = fixture.CreateLibraryView(store);
            using var reopenedLifetime = (IDisposable)reopened;
            Assert.Null(shell.Get<string?>(reopened, "AlphaPrefix"));
            Assert.Equal<int?>(32, shell.Get<int?>(reopened, "CachedLibraryTotal"));
            Assert.Equal(0, Cards(reopened).Count);
            Assert.Equal(before, requests.Count);
        });

        Case("深返回：2000 项库在 1500 附近只恢复有限窗口且首个核对不读前缀", async () =>
        {
            using var fixture = Movies(shell);
            var store = new BrowseSnapshotStore();
            var first = fixture.CreateLibraryView(store);
            object request;
            try
            {
                await Load(first, true);
                Assert.Equal(LibraryBrowse.ChunkSize, Cards(first).Count, "普通库首次打开只加载当前一批");
                Assert.Equal(LibraryBrowse.ChunkSize, fixture.Transport.LibraryReads.First().Limit);
                var pages = (1600 + LibraryBrowse.ChunkSize - 1) / LibraryBrowse.ChunkSize;
                for (var page = 1; page < pages; page++) await Load(first, false);
                Assert.Equal(pages * LibraryBrowse.ChunkSize, Cards(first).Count, "按当前分页大小读到1600附近，保留1500锚点前后内容");
                Assert.Equal(1, store.LibraryKeys.Count, "深读后必须保留有限快照，不能因历史超过 400 清掉整个缓存");
                shell.Invoke(first, "CaptureAnchor", 1500, -19d, 6);
                request = Request(first);
            }
            finally { ((IDisposable)first).Dispose(); }
            Assert.True(store.TryGetLibrary(store.LibraryKeys.Single(), [SnapshotSource.Of(fixture.Source("a"))], out var snapshot));
            Assert.True(snapshot.Items.Count <= 400, "每份快照最多 400 项");
            var savedStart = (int)snapshot.GetType().GetProperty("StartIndex")!.GetValue(snapshot)!;
            Assert.True(savedStart is >= 1100 and <= 1500, "快照必须来自锚点附近");
            var second = fixture.CreateLibraryView(store, request);
            try
            {
                var before = fixture.Transport.LibraryReads.Count;
                Assert.True((bool)shell.Invoke(second, "RestoreSnapshot")!);
                Assert.Equal(before, fixture.Transport.LibraryReads.Count, "恢复窗口不能先读 HTTP");
                Assert.True(Cards(second).Any(card => Id(card) == "movie-1500"));
                Assert.Equal(savedStart, shell.Get<int>(second, "WindowStart"));
                Assert.Equal(savedStart + Cards(second).Count, shell.Get<int>(second, "LoadedCount"));
                var identities = Cards(second).ToArray();
                await (Task)shell.Invoke(second, "RevalidateAsync")!;
                Assert.Equal(before + 1, fixture.Transport.LibraryReads.Count, "相同窗口核对只需一个有限请求");
                Assert.Equal(savedStart, fixture.Transport.LibraryReads.ToArray()[before].Start);
                Assert.True(Cards(second).SequenceEqual(identities), "未变卡片必须保留实例");
            }
            finally { ((IDisposable)second).Dispose(); }
        });

        Case("深返回：远跳完成只发布一次窗口快照，落点和下一页都保留", async () =>
        {
            using var fixture = Movies(shell);
            var stamps = 0;
            var store = new BrowseSnapshotStore(clock: () => DateTimeOffset.UnixEpoch.AddSeconds(++stamps));
            using var vm = (IDisposable)fixture.CreateLibraryView(store);
            await Load(vm, true);
            Assert.Equal(1, stamps);
            var before = fixture.Transport.LibraryReads.Count;
            var local = await (Task<int?>)shell.Invoke(vm, "LoadUntilAsync", 1500)!;
            Assert.True(local.HasValue);
            Assert.Equal("movie-1500", Id(Cards(vm)[local.GetValueOrDefault()]));
            Assert.Equal(before + 1, fixture.Transport.LibraryReads.Count);
            Assert.Equal(2, stamps, "到页事件已写入快照，无需重复写");
            Assert.True(store.TryGetLibrary(store.LibraryKeys.Single(), [SnapshotSource.Of(fixture.Source("a"))], out var snapshot));
            Assert.Equal(1500, snapshot.StartIndex + local.GetValueOrDefault());
            Assert.Equal("movie-1500", snapshot.Items[local.GetValueOrDefault()].Id);
            var end = snapshot.StartIndex + snapshot.Items.Count;
            await Load(vm, false);
            Assert.Equal(end, fixture.Transport.LibraryReads.Last().Start);
            Assert.Equal(4, stamps, "读缓存和下一页到达各取一次时钟");
        });

        Case("深返回：跳到第 1500 项后整页前插，行首身份和局部位置保持一致", async () =>
        {
            using var fixture = Movies(shell);
            var vm = fixture.CreateLibraryView(new BrowseSnapshotStore());
            using var lifetime = (IDisposable)vm;
            await Load(vm, true);
            shell.Invoke(vm, "ResizeGrid", 1100d);
            await (Task)shell.Invoke(vm, "LoadUntilAsync", 1500)!;
            var index = 1500 - shell.Get<int>(vm, "WindowStart");
            var target = Cards(vm)[index];
            var columns = shell.Get<int>(vm, "GridColumns");
            Assert.Equal(0, index % columns);
            await (Task)shell.Invoke(vm, "LoadPreviousAsync")!;
            var moved = 1500 - shell.Get<int>(vm, "WindowStart");
            Assert.True(moved > index && moved % columns == 0 && ReferenceEquals(target, Cards(vm)[moved]));
            shell.Invoke(vm, "CaptureAnchor", moved, -17d, columns);
            Assert.Equal(1500, shell.Get<int>(Request(vm), "AnchorIndex"));
            Assert.Equal(-17d, shell.Get<double>(Request(vm), "AnchorY"));
        });

        Case("深返回：双向加载用绝对偏移且整行前插，不替换绑定集合", async () =>
        {
            using var fixture = Movies(shell);
            var (vm, _) = await Window(fixture, 1500);
            try
            {
                var collection = shell.Get<object>(vm, "Cards");
                var retained = Cards(vm).ToArray();
                shell.Invoke(vm, "ResizeGrid", 1100d);
                var start = shell.Get<int>(vm, "WindowStart");
                var columns = shell.Get<int>(vm, "GridColumns");
                var before = fixture.Transport.LibraryReads.Count;
                await (Task)shell.Invoke(vm, "LoadPreviousAsync")!;
                var inserted = start - shell.Get<int>(vm, "WindowStart");
                Assert.True(inserted > 0 && (start - inserted) % columns == 0, "换列数后先补齐余数，使新起点按当前列数对齐");
                if (start % columns == 0)
                    Assert.Equal(0, inserted % columns, "原起点已对齐时前插必须是当前列数的整行");
                Assert.Equal(start - inserted, fixture.Transport.LibraryReads.ToArray()[before].Start);
                Assert.True(ReferenceEquals(collection, shell.Get<object>(vm, "Cards")));
                Assert.True(Cards(vm).Skip(inserted).Take(retained.Length).SequenceEqual(retained));
                var end = shell.Get<int>(vm, "WindowEnd");
                await Load(vm, false);
                Assert.Equal(end, fixture.Transport.LibraryReads.ToArray()[before + 1].Start);
                Assert.True((bool)shell.Get<object>(vm, "HasPrevious"));
                Assert.Equal(Cards(vm).Count, Cards(vm).Select(Id).Distinct().Count());
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        Case("深返回：新打开同库无锚点不能误命中上一访问的中段快照", async () =>
        {
            using var fixture = Movies(shell);
            var (returned, store) = await Window(fixture, 1500);
            ((IDisposable)returned).Dispose();
            var fresh = fixture.CreateLibraryView(store);
            try
            {
                Assert.True(!(bool)shell.Invoke(fresh, "RestoreSnapshot")!, "新打开库应从第一页开始");
                var before = fixture.Transport.LibraryReads.Count;
                await (Task)shell.Invoke(fresh, "LoadForNavigationAsync")!;
                Assert.Equal(0, fixture.Transport.LibraryReads.ToArray()[before].Start);
                Assert.Equal("movie-0", Id(Cards(fresh)[0]));
            }
            finally { ((IDisposable)fresh).Dispose(); }
        });

        Case("深返回：快照过期返回仍按同查询锚点直读，来源换代或查询改变归零", async () =>
        {
            using var fixture = Movies(shell);
            var (first, store) = await Window(fixture, 1500);
            var request = Request(first);
            ((IDisposable)first).Dispose();
            store.Clear();
            var cold = fixture.CreateLibraryView(store, request);
            try
            {
                var before = fixture.Transport.LibraryReads.Count;
                Assert.True(!(bool)shell.Invoke(cold, "RestoreSnapshot")!);
                await (Task)shell.Invoke(cold, "LoadForNavigationAsync")!;
                Assert.True(fixture.Transport.LibraryReads.Count - before == 1);
                Assert.True(fixture.Transport.LibraryReads.ToArray()[before].Start >= 1400);
                Assert.True(Cards(cold).Any(card => Id(card) == "movie-1500"));
                shell.Set(request, "AnchorQueryKey", "different-query");
            }
            finally { ((IDisposable)cold).Dispose(); }
            var changed = fixture.CreateLibraryView(store, request);
            try
            {
                var before = fixture.Transport.LibraryReads.Count;
                await (Task)shell.Invoke(changed, "LoadForNavigationAsync")!;
                Assert.Equal(0, fixture.Transport.LibraryReads.ToArray()[before].Start);
                Assert.Equal(-1, shell.Get<int>(request, "AnchorIndex"));
            }
            finally { ((IDisposable)changed).Dispose(); }
        });

        Case("深返回：活动窗口右半段变化和锚点删除会更新内容并落在近邻", async () =>
        {
            using var fixture = Movies(shell);
            var (vm, _) = await Window(fixture, 1500);
            try
            {
                var anchor = Cards(vm).Single(card => Id(card) == "movie-1500");
                var last = shell.Get<EmbyItem>(Cards(vm)[^1], "Item");
                fixture.Transport.Rows["a"].Single(item => item.Id == last.Id).Name = "Changed at window end";
                await (Task)shell.Invoke(vm, "RevalidateAsync")!;
                Assert.Equal("Changed at window end", shell.Get<EmbyItem>(Cards(vm)[^1], "Item").Name);
                var absolute = shell.Get<int>(Request(vm), "AnchorIndex");
                fixture.Transport.Rows["a"].RemoveAll(item => item.Id == "movie-1500");
                await (Task)shell.Invoke(vm, "RevalidateAsync")!;
                Assert.True(Cards(vm).All(card => Id(card) != "movie-1500"));
                Assert.Equal(absolute, shell.Get<int>(Request(vm), "AnchorIndex"));
                Assert.Equal("movie-1501", Id(Cards(vm)[(int)shell.Invoke(vm, "AnchorLocalIndex")!]));
                Assert.True(Cards(vm).All(card => !ReferenceEquals(card, anchor)));
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        Case("深返回：单集异常结果保留窗口且刷新可退回完整单集路径", async () =>
        {
            using var fixture = Movies(shell);
            var (vm, _) = await Window(fixture, 1500);
            try
            {
                var kept = Cards(vm).ToArray();
                foreach (var item in fixture.Transport.Rows["a"]) item.Type = EmbyItemType.Episode;
                await (Task)shell.Invoke(vm, "RevalidateAsync")!;
                Assert.True(Cards(vm).SequenceEqual(kept));
                Assert.True(shell.Get<bool>(vm, "NoticeOpen"));
                var before = fixture.Transport.LibraryReads.Count;
                await (Task)shell.Invoke(vm, "ReloadAsync")!;
                Assert.Equal(0, fixture.Transport.LibraryReads.ToArray()[before].Start);
                Assert.Equal(0, shell.Get<int>(vm, "WindowStart"));
                Assert.True(!shell.Get<bool>(vm, "WindowEligible"));
                Assert.Equal("movie-0", Id(Cards(vm)[0]));
                Assert.True(shell.Invoke(vm, "Episodes") is not null);
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        Case("深返回：刷新选范围前捕获当前锚点，后续浏览不跳回上次返回点", async () =>
        {
            using var fixture = Movies(shell);
            var (vm, _) = await Window(fixture, 1500);
            try
            {
                while (shell.Get<int>(vm, "WindowEnd") <= 1910) await Load(vm, false);
                var notified = 0;
                Action capture = () =>
                {
                    notified++;
                    var index = Cards(vm).FindIndex(card => Id(card) == "movie-1900");
                    if (index >= 0) shell.Invoke(vm, "CaptureAnchor", index, -11d, 4);
                };
                var changing = vm.GetType().GetEvent("WindowAnchorRequested", BindingFlags.NonPublic | BindingFlags.Instance)!;
                changing.GetAddMethod(true)!.Invoke(vm, [capture]);
                try
                {
                    var before = fixture.Transport.LibraryReads.Count;
                    await (Task)shell.Invoke(vm, "ReloadAsync")!;
                    Assert.True(notified > 0);
                    Assert.True(fixture.Transport.LibraryReads.ToArray()[before].Start >= 1500);
                    Assert.True(Cards(vm).Any(card => Id(card) == "movie-1900"), "刷新窗口必须包含刚捕获的当前卡片");
                }
                finally { changing.GetRemoveMethod(true)!.Invoke(vm, [capture]); }
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        Case("深返回：二次HTTP期间A到B到C的最新锚点不被旧返回窗口覆盖", async () =>
        {
            using var fixture = Movies(shell);
            var (vm, _) = await Window(fixture, 1500);
            try
            {
                while (shell.Get<int>(vm, "WindowEnd") < 2000) await Load(vm, false);
                var retained = Cards(vm).ToArray();
                var originalStart = shell.Get<int>(vm, "WindowStart");
                var captures = 0;
                var first = fixture.Transport.LibraryGate = new Gate(true);
                var second = new Gate(true);
                var anchorRequested = vm.GetType().GetEvent("WindowAnchorRequested", BindingFlags.NonPublic | BindingFlags.Instance)!;
                Action capture = () =>
                {
                    captures++;
                    var id = captures == 1 ? "movie-1500" : captures == 2 ? "movie-1900" : "movie-1550";
                    var local = Cards(vm).FindIndex(card => Id(card) == id);
                    Assert.True(local >= 0, "三次锚点都必须来自当前实际已载卡片");
                    shell.Invoke(vm, "CaptureAnchor", local, -31d, 4);
                    if (captures == 2) fixture.Transport.LibraryGate = second;
                };
                anchorRequested.GetAddMethod(true)!.Invoke(vm, [capture]);
                var before = fixture.Transport.LibraryReads.Count;
                try
                {
                    var refresh = (Task)shell.Invoke(vm, "RevalidateAsync")!;
                    await first.Entered.Task;
                    first.Release.TrySetResult();
                    await second.Entered.Task;
                    Assert.Equal(2, captures, "二次请求必须按HTTP后新捕获的B锚点选择范围");
                    second.Release.TrySetResult();
                    await refresh;
                    Assert.Equal(3, captures, "二次HTTP后也要纯捕获当前C锚点");
                    Assert.True(Cards(vm).SequenceEqual(retained), "C在二次返回区间外，保留原卡片与当前位置");
                    Assert.Equal(originalStart, shell.Get<int>(vm, "WindowStart"));
                    Assert.Equal(1550, shell.Get<int>(Request(vm), "AnchorIndex"));
                    Assert.Equal(-31d, shell.Get<double>(Request(vm), "AnchorY"));
                    Assert.Equal(2, fixture.Transport.LibraryReads.Count - before, "最多重读一次，不继续追逐滚动请求");
                }
                finally
                {
                    first.Release.TrySetResult();
                    second.Release.TrySetResult();
                    anchorRequested.GetRemoveMethod(true)!.Invoke(vm, [capture]);
                }
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        Case("深返回：旧单集响应排队后换查询不污染新窗口的刷新路径", async () =>
        {
            using var fixture = Movies(shell);
            var (vm, _) = await Window(fixture, 1500);
            try
            {
                foreach (var item in fixture.Transport.Rows["a"]) item.Type = EmbyItemType.Episode;
                var gate = fixture.Transport.LibraryGate = new Gate(true);
                var refresh = (Task)shell.Invoke(vm, "RevalidateAsync")!;
                await gate.Entered.Task;
                gate.Release.TrySetResult();
                SingleThread.WaitForPosts(1);
                shell.Invoke(vm, "Cancel");
                shell.Invoke(vm, "Resume", false);
                await refresh;
                Assert.True(!(bool)vm.GetType().GetField("_windowNeedsPrefix", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm)!,
                    "旧查询的单集结果不得写入新查询的回退标记");
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        Case("深返回：大窗口下快照仍有 400 上限，返回分页起点不混用局部数量", async () =>
        {
            using var fixture = Movies(shell);
            var (vm, store) = await Window(fixture, 1500);
            try
            {
                Assert.True(store.TryGetLibrary(store.LibraryKeys.Single(), [SnapshotSource.Of(fixture.Source("a"))], out var snapshot));
                Assert.True(snapshot.Items.Count <= 400);
                var before = fixture.Transport.LibraryReads.Count;
                await (Task)shell.Invoke(vm, "RevalidateAsync")!;
                Assert.True(fixture.Transport.LibraryReads.ToArray()[before].Limit <= 400, "后台只核对快照范围");
                Assert.Equal(shell.Get<int>(vm, "WindowStart"), fixture.Transport.LibraryReads.ToArray()[before].Start);
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        Case("深返回：取消与账号退出拒绝迟到前页，并保留当前窗口", async () =>
        {
            foreach (var revoke in new[] { false, true })
            {
                using var fixture = Movies(shell);
                var (vm, _) = await Window(fixture, 1500);
                try
                {
                    var retained = Cards(vm).ToArray();
                    var start = shell.Get<int>(vm, "WindowStart");
                    var gate = fixture.Transport.LibraryGate = new Gate(true);
                    var pending = (Task)shell.Invoke(vm, "LoadPreviousAsync")!;
                    await gate.Entered.Task;
                    if (revoke) fixture.RevokeHomeSource("a");
                    else shell.Invoke(vm, "Cancel");
                    gate.Release.TrySetResult();
                    await pending;
                    Assert.Equal(start, shell.Get<int>(vm, "WindowStart"));
                    Assert.True(Cards(vm).SequenceEqual(retained), "旧页不能回填取消后的窗口");
                }
                finally { ((IDisposable)vm).Dispose(); }
            }
        });

        Case("深返回：窗口后台插入删除保留锚点和未变卡片，刷新浪费不随历史深度增长", async () =>
        {
            using var fixture = Movies(shell);
            var (vm, _) = await Window(fixture, 1500);
            try
            {
                var anchor = Cards(vm).Single(card => Id(card) == "movie-1500");
                shell.Invoke(vm, "CaptureAnchor", Cards(vm).IndexOf(anchor), -21d, 4);
                var before = fixture.Transport.LibraryReads.Count;
                fixture.Transport.Rows["a"].Insert(0, Movie(-1));
                await (Task)shell.Invoke(vm, "RevalidateAsync")!;
                Assert.True(fixture.Transport.LibraryReads.Count - before <= 3, "插入不重读第一页到第 1500 项");
                Assert.True(ReferenceEquals(anchor, Cards(vm).Single(card => Id(card) == "movie-1500")));
                Assert.Equal(1501, shell.Get<int>(Request(vm), "AnchorIndex"));
                var delete = Id(Cards(vm)[0]);
                fixture.Transport.Rows["a"].RemoveAll(item => item.Id == delete);
                before = fixture.Transport.LibraryReads.Count;
                await (Task)shell.Invoke(vm, "RevalidateAsync")!;
                Assert.True(Cards(vm).All(card => Id(card) != delete));
                Assert.True(ReferenceEquals(anchor, Cards(vm).Single(card => Id(card) == "movie-1500")));
                Assert.True(fixture.Transport.LibraryReads.Count - before <= 3);
                Assert.Equal(1500, shell.Get<int>(Request(vm), "AnchorIndex"));
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        Case("深返回：容器删除与手动刷新读当前窗口，尾部缩短会夹紧起点", async () =>
        {
            using var fixture = Movies(shell);
            var (vm, _) = await Window(fixture, 1850);
            try
            {
                var before = fixture.Transport.LibraryReads.Count;
                var card = Cards(vm)[0];
                shell.Get<EmbyItem>(card, "Item").Type = EmbyItemType.Series;
                fixture.Transport.Rows["a"].RemoveAll(item => item.Id == Id(card));
                Assert.True(await (Task<bool>)shell.Invoke(vm, "RemoveAsync", card, shell.Get<CancellationToken>(vm, "QueryToken"), true)!);
                Assert.True(fixture.Transport.LibraryReads.ToArray()[before].Start > 1000, "容器删除不能从第一页回填");
                Assert.True(fixture.Transport.LibraryReads.Count - before <= 3);
                fixture.Transport.Rows["a"].RemoveRange(1200, fixture.Transport.Rows["a"].Count - 1200);
                before = fixture.Transport.LibraryReads.Count;
                await (Task)shell.Invoke(vm, "ReloadAsync")!;
                Assert.True(fixture.Transport.LibraryReads.ToArray()[before].Start > 1000, "手动刷新仍从当前窗口起点开始");
                Assert.True(Cards(vm).Count > 0 && shell.Get<int>(vm, "WindowEnd") <= 1200);
                Assert.True(fixture.Transport.LibraryReads.Count - before <= 3, "夹紧起点不能串读全部历史");
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        Case("深返回：后台空库清空窗口，403 清空并反馈，普通失败保留可读内容", async () =>
        {
            foreach (var status in new[] { HttpStatusCode.Forbidden, HttpStatusCode.InternalServerError, (HttpStatusCode)0 })
            {
                using var fixture = Movies(shell);
                var (vm, _) = await Window(fixture, 1500);
                try
                {
                    var retained = Cards(vm).ToArray();
                    if (status == 0) fixture.Transport.Rows["a"].Clear();
                    else fixture.Transport.LibraryFailure = status;
                    await (Task)shell.Invoke(vm, "RevalidateAsync")!;
                    if (status == HttpStatusCode.InternalServerError)
                    {
                        Assert.True(Cards(vm).SequenceEqual(retained));
                        Assert.True(shell.Get<bool>(vm, "NoticeOpen"), "后台失败必须有反馈");
                    }
                    else
                    {
                        Assert.Equal(0, Cards(vm).Count);
                        Assert.Equal(0, shell.Get<int>(vm, "WindowStart"));
                        if (status != 0) Assert.True(shell.Get<bool>(vm, "NoticeOpen"));
                    }
                }
                finally { ((IDisposable)vm).Dispose(); }
            }
        });

        Case("深返回：完整播放清单从零读取，不把局部窗口作为前缀", async () =>
        {
            using var fixture = Movies(shell);
            var (vm, _) = await Window(fixture, 1500);
            try
            {
                var cards = Cards(vm).ToArray();
                var before = fixture.Transport.LibraryReads.Count;
                var (items, _) = await (Task<(List<EmbyItem>, CancellationToken)>)shell.Invoke(vm, "PlayableItemsAsync")!;
                Assert.Equal(2000, items.Count);
                Assert.Equal("movie-0", items[0].Id);
                Assert.Equal("movie-1999", items[^1].Id);
                Assert.Equal(0, fixture.Transport.LibraryReads.ToArray()[before].Start);
                Assert.True(Cards(vm).SequenceEqual(cards), "构造播放清单不能消费显示窗口");
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        Case("深返回：七列远跳在目标行前留出两整行，不在首次定位时立刻反向翻页", async () =>
        {
            using var fixture = Movies(shell);
            var vm = fixture.CreateLibraryView(new BrowseSnapshotStore());
            try
            {
                await Load(vm, true);
                shell.Invoke(vm, "ResizeGrid", 1260d);
                var columns = shell.Get<int>(vm, "GridColumns");
                Assert.Equal(7, columns);
                var before = fixture.Transport.LibraryReads.Count;
                await (Task)shell.Invoke(vm, "LoadUntilAsync", 1500)!;
                var first = shell.Get<int>(vm, "WindowStart");
                Assert.Equal(0, first % columns);
                Assert.True(1500 - first >= 2 * columns, "目标行距离开头不足两行");
                Assert.Equal("movie-1500", Id(Cards(vm)[1500 - first]));
                Assert.Equal(1, fixture.Transport.LibraryReads.Count - before);
                var limit = fixture.Transport.LibraryReads.Last().Limit;
                Assert.True(limit <= BrowseSnapshotStore.MaxItemsPerSnapshot);
                Assert.True(first + limit - (1500 - 1500 % columns) >= 5 * columns, "宽窗定位时下方不足两屏，立即追加导致跳行");
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        Case("深返回：远跳不把新窗口插到旧卡前面，重叠区仍保留相同卡片", async () =>
        {
            using var fixture = Movies(shell);
            var vm = fixture.CreateLibraryView(new BrowseSnapshotStore());
            try
            {
                await Load(vm, true);
                var collection = shell.Get<object>(vm, "Cards");
                var peak = Cards(vm).Count;
                ((System.Collections.Specialized.INotifyCollectionChanged)collection).CollectionChanged +=
                    (_, _) => peak = Math.Max(peak, Cards(vm).Count);
                await (Task)shell.Invoke(vm, "LoadUntilAsync", 1500)!;
                Assert.True(ReferenceEquals(collection, shell.Get<object>(vm, "Cards")));
                Assert.Equal(fixture.Transport.LibraryReads.Last().Limit, peak, "远跳曾把两批卡同时挂在滚动器上");
                var last = Cards(vm)[^1];
                var end = shell.Get<int>(vm, "WindowEnd");
                await (Task)shell.Invoke(vm, "LoadUntilAsync", end)!;
                Assert.True(Cards(vm).Contains(last), "相邻窗口丢失了重叠卡");
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        Case("深返回：字母跳转按绝对索引读附近窗口，再返回局部滚动索引", async () =>
        {
            using var fixture = Movies(shell);
            for (var index = 0; index < 2000; index++) fixture.Transport.Rows["a"][index].Name = index < 1500 ? "A" + index : "M" + index;
            var vm = fixture.CreateLibraryView(new BrowseSnapshotStore());
            try
            {
                await Load(vm, true);
                var before = fixture.Transport.LibraryReads.Count;
                var jump = await (Task<(int Index, string Letter)?>)shell.Invoke(vm, "JumpToAsync", "M")!;
                Assert.True(jump is not null);
                Assert.Equal("movie-1500", Id(Cards(vm)[jump!.Value.Index]));
                Assert.True(fixture.Transport.LibraryReads.Count - before <= 3, "字母跳转只需两次计数与一次窗口请求");
                Assert.True(fixture.Transport.LibraryReads.ToArray().Skip(before).Where(read => read.Limit > 0).All(read => read.Start >= 1400));
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        foreach (var (section, grouped) in new[]
        {
            (LibrarySection.Items, true), (LibrarySection.Items, false), (LibrarySection.Trailers, false),
            (LibrarySection.Genres, false), (LibrarySection.Studios, false)
        })
        {
            Case($"Emby 字母跳转：{section} 分组 {grouped} 时按列表条件落到第一条 M", async () =>
            {
                using var fixture = new Fixture(shell, 0);
                var requests = new List<(string Path, IReadOnlyDictionary<string, string> Query)>();
                fixture.Transport.LibraryReply = (path, query) =>
                {
                    requests.Add((path, query));
                    // 同一批影片，合集折叠后 M 的起点提前。省略开关时服务器使用自己的默认值。
                    var count = query.GetValueOrDefault("GroupItemsIntoCollections") switch
                    {
                        "true" => 12,
                        "false" => 23,
                        _ => 18
                    };
                    var rows = AlphaRows(count);
                    if (query.TryGetValue("NameStartsWithOrGreater", out var from))
                        rows.RemoveAll(item => string.CompareOrdinal(item.Name, from) < 0);
                    var start = int.Parse(query["StartIndex"], System.Globalization.CultureInfo.InvariantCulture);
                    var limit = int.Parse(query["Limit"], System.Globalization.CultureInfo.InvariantCulture);
                    return JsonReply(JsonSerializer.Serialize(new ItemsResult
                    {
                        Items = rows.Skip(start).Take(limit).ToList(),
                        TotalRecordCount = rows.Count
                    }));
                };
                var vm = fixture.CreateLibraryView(collectionType: section == LibrarySection.Studios ? "tvshows" : "movies", section: section);
                using var view = (IDisposable)vm;
                shell.Invoke(vm, "ApplyDisplay", new LibraryDisplay { GroupIntoCollections = grouped }, false, false);
                shell.Get<ItemFilters>(vm, "Filters").Toggles.Add("played");
                await Load(vm, true);
                var jump = await Jump(vm, "M");
                Assert.NotNull(jump);
                Assert.Equal("mid-0", Id(Cards(vm)[jump!.Value.Index]));
                Assert.Equal("M", jump.Value.Letter);

                const string Items = "/emby/Users/fixture-user/Items";
                var index = section is LibrarySection.Genres or LibrarySection.Studios;
                var (listPath, list) = requests[0];
                // Emby 的预告片签走全域 Items 查询（videos/trailers.js TrailsTab.isGlobalQuery，审计 D6），不带 ParentId。
                Assert.Equal(section is LibrarySection.Items or LibrarySection.Trailers ? Items : "/emby/" + section, listPath);
                Assert.Equal(grouped ? "true" : "false", list["GroupItemsIntoCollections"]);
                if (!index) Assert.Equal("IsPlayed", list["Filters"]);
                if (section == LibrarySection.Trailers)
                {
                    Assert.Equal("Trailer", list["IncludeItemTypes"]);
                    Assert.False(list.ContainsKey("ParentId"), "预告片签不该带 ParentId");
                    Assert.True(list.ContainsKey("MinPremiereDate"), "预告片签要带近 180 天截止");
                }
                var counts = requests.Where(read => read.Query["Limit"] == "0").ToArray();
                Assert.Equal(2, counts.Length);
                for (var i = 0; i < counts.Length; i++)
                {
                    var (path, query) = counts[i];
                    Assert.Equal(index ? listPath : Items, path);
                    var expected = new Dictionary<string, string>(list) { ["Fields"] = "", ["StartIndex"] = "0", ["Limit"] = "0" };
                    // MinPremiereDate 由每次查询按当前时间取近 180 天，两次请求的毫秒会差几毫秒，单独按时刻核对。
                    if (section == LibrarySection.Trailers)
                        Assert.True(list.ContainsKey("MinPremiereDate") && query.TryGetValue("MinPremiereDate", out var cutoff) &&
                            DateTimeOffset.TryParse(cutoff, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal, out var at) &&
                            Math.Abs((DateTimeOffset.UtcNow - at).TotalDays - 180) < 0.01, "预告片截止应在近 180 天");
                    if (i == 1) expected.Add("NameStartsWithOrGreater", "M");
                    Assert.Equal(expected.Count, query.Count);
                    foreach (var (key, value) in expected)
                    {
                        if (key == "MinPremiereDate" && section == LibrarySection.Trailers) continue;
                        Assert.Equal(value, query.GetValueOrDefault(key), key);
                    }
                }
            });
        }

        var countFailures = new[]
        {
            ("总数缺失", 1, "{}"), ("范围计数缺失", 2, "{}"),
            ("总数为负", 1, """{"TotalRecordCount":-1}"""), ("范围计数为负", 2, """{"TotalRecordCount":-1}"""),
            ("HTTP 502", 1, null)
        };
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin })
        {
            foreach (var (failure, attempt, body) in countFailures)
            {
                Case($"{kind} 字母跳转：{failure} 时保留卡片，提示失败并允许重试", async () =>
                {
                    using var fixture = new Fixture(shell, 0, firstKind: kind);
                    fixture.Transport.Rows["a"] = AlphaRows(60);
                    // Jellyfin 从详情页点类型进入跨库列表，普通库页的字母按钮走精准筛选。
                    var request = kind == MediaServerKind.Jellyfin ? shell.GenreRequest(fixture.Source("a")) : null;
                    var vm = fixture.CreateLibraryView(savedRequest: request);
                    using var view = (IDisposable)vm;
                    if (kind == MediaServerKind.Emby) ChooseName(vm);
                    await Load(vm, true);
                    Assert.Equal("Visible", shell.Get<object>(vm, "AlphaVisibility").ToString());
                    Assert.False((bool)shell.Invoke(vm, "ChooseAlphaPrefix", "M")!);
                    var retained = Cards(vm);
                    var counts = 0;
                    fixture.Transport.LibraryReply = (_, query) =>
                    {
                        if (query["Limit"] != "0" || ++counts != attempt) return null;
                        return body is null ? new HttpResponseMessage(HttpStatusCode.BadGateway) : JsonReply(body);
                    };
                    Assert.Null(await Jump(vm, "M"));
                    Assert.Equal(attempt, counts);
                    Assert.True(shell.Get<bool>(vm, "NoticeOpen"));
                    Assert.Equal("字母跳转失败", shell.Get<string>(vm, "NoticeTitle"));
                    if (body is not null) Assert.Contains("条目总数", shell.Get<string>(vm, "NoticeMessage"));
                    Assert.Equal(0, shell.Get<int>(vm, "WindowStart"));
                    Assert.True(Cards(vm).SequenceEqual(retained));
                    fixture.Transport.LibraryReply = null;
                    var retry = await Jump(vm, "M");
                    Assert.Equal("mid-0", Id(Cards(vm)[retry!.Value.Index]));
                    Assert.False(shell.Get<bool>(vm, "NoticeOpen"), "重试成功后仍显示跳转失败");
                });
            }
        }

        Case("Emby 字母跳转：深窗口中返回无效范围时保留已定位的卡片和窗口", async () =>
        {
            using var fixture = new Fixture(shell, 0);
            fixture.Transport.Rows["a"] = AlphaRows(60);
            var vm = fixture.CreateLibraryView();
            using var view = (IDisposable)vm;
            ChooseName(vm);
            await Load(vm, true);
            Assert.NotNull(await Jump(vm, "M"));
            var start = shell.Get<int>(vm, "WindowStart");
            Assert.True(start > 0);
            var retained = Cards(vm);
            fixture.Transport.LibraryReply = (_, query) => query.ContainsKey("NameStartsWithOrGreater")
                ? JsonReply("""{"TotalRecordCount":-1}""") : null;
            Assert.Null(await Jump(vm, "A"));
            Assert.Equal(start, shell.Get<int>(vm, "WindowStart"));
            Assert.True(Cards(vm).SequenceEqual(retained));
            Assert.Equal("字母跳转失败", shell.Get<string>(vm, "NoticeTitle"));
        });

        Case("Emby 字母跳转：英文界面在总数缺失或为负时翻译标题和详情", async () =>
        {
            using var fixture = new Fixture(shell, 0);
            fixture.Transport.Rows["a"] = AlphaRows(23);
            var vm = fixture.CreateLibraryView();
            using var view = (IDisposable)vm;
            await Load(vm, true);
            fixture.Transport.LibraryReply = (_, _) => JsonReply("{}");
            var language = vm.GetType().Assembly.GetType("Momoka.Shell.Localization.UiText", throwOnError: true)!
                .GetProperty("Language", BindingFlags.Static | BindingFlags.Public)!;
            var original = language.GetValue(null);
            try
            {
                language.SetValue(null, Momoka.Configuration.UiLanguages.English);
                Assert.Null(await Jump(vm, "M"));
                Assert.Equal("Could not jump to this letter", shell.Get<string>(vm, "NoticeTitle"));
                Assert.Equal("The server did not return the item count. Try again.", shell.Get<string>(vm, "NoticeMessage"));
                fixture.Transport.LibraryReply = (_, _) => JsonReply("""{"TotalRecordCount":-1}""");
                Assert.Null(await Jump(vm, "M"));
                Assert.Equal("The server returned an invalid item count. Try again.", shell.Get<string>(vm, "NoticeMessage"));
            }
            finally { language.SetValue(null, original); }
        });

        Case("Emby 字母跳转：跳过空组，范围为零落在末条，井号回到开头", async () =>
        {
            using var fixture = new Fixture(shell, 0);
            fixture.Transport.Rows["a"] = AlphaRows(23);
            var vm = fixture.CreateLibraryView();
            using var view = (IDisposable)vm;
            await Load(vm, true);
            foreach (var (letter, id, actual) in new[] { ("G", "mid-0", "M"), ("Z", "mid-19", "M"), ("#", "a-0", "A") })
            {
                var jump = await Jump(vm, letter);
                Assert.NotNull(jump);
                Assert.Equal(id, Id(Cards(vm)[jump!.Value.Index]));
                Assert.Equal(actual, jump.Value.Letter);
                Assert.False(shell.Get<bool>(vm, "NoticeOpen"));
            }
        });

        foreach (var remaining in new[] { 99, 53, 0 })
        {
            Case($"Emby 字母跳转：计数后从 100 条缩短为 {remaining} 条，只落到实际末条", async () =>
            {
                using var fixture = new Fixture(shell, 0);
                var rows = fixture.Transport.Rows["a"] = AlphaRows(80);
                rows[^1].Name = "Y";
                var vm = fixture.CreateLibraryView();
                using var view = (IDisposable)vm;
                shell.Invoke(vm, "ResizeGrid", 1000d);
                ChooseName(vm);
                await Load(vm, true);
                var reads = 0;
                fixture.Transport.LibraryReply = (_, query) =>
                {
                    if (query["Limit"] != "0" && ++reads == 1) rows.RemoveRange(remaining, rows.Count - remaining);
                    return null;
                };
                var jump = await Jump(vm, "Y");
                Assert.Equal(remaining, shell.Get<int>(vm, "TotalCount"));
                Assert.Equal(remaining, shell.Get<int>(vm, "WindowEnd"));
                Assert.True(reads is 1 or 2);
                if (remaining == 0) Assert.Null(jump);
                else
                {
                    Assert.NotNull(jump);
                    Assert.Equal(rows[^1].Id, Id(Cards(vm)[jump!.Value.Index]));
                    Assert.Equal(rows[^1].Name[..1], jump.Value.Letter);
                }
            });
        }

        foreach (var outcome in new[] { "读取失败", "窗口不全", "离页取消" })
        {
            Case($"Emby 字母跳转：{outcome} 不把可见末卡当成新末条", async () =>
            {
                using var fixture = new Fixture(shell, 0);
                var rows = fixture.Transport.Rows["a"] = AlphaRows(80);
                var vm = fixture.CreateLibraryView();
                using var view = (IDisposable)vm;
                ChooseName(vm);
                await Load(vm, true);
                var original = Cards(vm);
                var gate = new Gate(captureBefore: true);
                fixture.Transport.LibraryReply = (_, query) =>
                {
                    if (query["Limit"] == "0") return null;
                    if (outcome == "读取失败") return new HttpResponseMessage(HttpStatusCode.BadGateway);
                    if (outcome == "窗口不全")
                    {
                        var start = int.Parse(query["StartIndex"], System.Globalization.CultureInfo.InvariantCulture);
                        return JsonReply(JsonSerializer.Serialize(new ItemsResult { Items = [rows[start]], TotalRecordCount = 99 }));
                    }
                    fixture.Transport.LibraryGate = gate;
                    return null;
                };
                var pending = Jump(vm, "Z");
                if (outcome == "离页取消")
                {
                    try
                    {
                        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                        shell.Invoke(vm, "Cancel");
                    }
                    finally { gate.Release.TrySetResult(); }
                }
                Assert.Null(await pending);
                if (outcome != "窗口不全") Assert.True(Cards(vm).SequenceEqual(original));
                if (outcome == "读取失败") Assert.Contains("读取媒体库位置失败", shell.Get<string>(vm, "NoticeTitle"));
            });
        }

        foreach (var windowed in new[] { true, false })
        {
            Case($"字母跳转：{(windowed ? "换窗口" : "逐页追加")} 保留后台刷新警告，普通刷新仍能清除", async () =>
            {
                using var fixture = new Fixture(shell, 0);
                fixture.Transport.Rows["a"] = AlphaRows(60);
                var store = new BrowseSnapshotStore();
                var request = windowed ? null : shell.GenreRequest(fixture.Source("a"));
                var first = fixture.CreateLibraryView(store, request);
                using ((IDisposable)first)
                {
                    ChooseName(first);
                    await Load(first, true);
                    request = Request(first);
                }
                var vm = fixture.CreateLibraryView(store, request);
                using var view = (IDisposable)vm;
                Assert.True((bool)shell.Invoke(vm, "RestoreSnapshot")!);
                Assert.Equal(windowed, shell.Get<bool>(vm, "WindowEligible"));
                Assert.Equal("Visible", shell.Get<object>(vm, "AlphaVisibility").ToString());
                fixture.Transport.LibraryFailure = HttpStatusCode.BadGateway;
                await (Task)shell.Invoke(vm, "RevalidateAsync")!;
                fixture.Transport.LibraryFailure = null;
                var warning = shell.Get<string>(vm, "NoticeMessage");
                Assert.Contains("后台刷新失败", warning);
                foreach (var (letter, id) in new[] { ("A", "a-0"), ("M", "mid-0") })
                {
                    var jump = await Jump(vm, letter);
                    Assert.Equal(id, Id(Cards(vm)[jump!.Value.Index]));
                    Assert.True(shell.Get<bool>(vm, "NoticeOpen"), letter + " 跳转清除了警告");
                    Assert.Equal(warning, shell.Get<string>(vm, "NoticeMessage"));
                }
                await Load(vm, true);
                Assert.False(shell.Get<bool>(vm, "NoticeOpen"));
            });
        }

        Case("字母跳转：跨窗口后通知按钮仍能调用，用户关闭后不再恢复", async () =>
        {
            using var fixture = new Fixture(shell, 0);
            fixture.Transport.Rows["a"] = AlphaRows(60);
            var vm = fixture.CreateLibraryView();
            using var view = (IDisposable)vm;
            ChooseName(vm);
            await Load(vm, true);
            var calls = 0;
            shell.Invoke(vm, "NotifyTrailerSignInRequired", (Action)(() => calls++));
            var label = shell.Get<string>(vm, "NoticeActionLabel");
            Assert.NotNull(await Jump(vm, "M"));
            Assert.Equal(label, shell.Get<string>(vm, "NoticeActionLabel"));
            shell.Invoke(vm, "InvokeNoticeAction");
            Assert.Equal(1, calls);
            shell.Invoke(vm, "DismissNotice");
            Assert.NotNull(await Jump(vm, "A"));
            Assert.False(shell.Get<bool>(vm, "NoticeOpen"));
            shell.Invoke(vm, "InvokeNoticeAction");
            Assert.Equal(1, calls);
        });

        Case("Emby 字母跳转：列表已空时明确零条，不报错也不再问范围", async () =>
        {
            using var fixture = new Fixture(shell, 0);
            fixture.Transport.Rows["a"] = AlphaRows(23);
            var vm = fixture.CreateLibraryView();
            using var view = (IDisposable)vm;
            await Load(vm, true);
            var counts = 0;
            fixture.Transport.LibraryReply = (_, _) =>
            {
                counts++;
                return JsonReply("""{"TotalRecordCount":0}""");
            };
            Assert.Null(await Jump(vm, "M"));
            Assert.Equal(1, counts);
            Assert.False(shell.Get<bool>(vm, "NoticeOpen"));
        });

        Case("飞牛影视：四十项的库不显示字母栏，也不发 Emby 计数请求", async () =>
        {
            using var fixture = new Fixture(shell, 0, firstKind: MediaServerKind.FnNas);
            var videos = Enumerable.Range(0, 40).Select(i => new { guid = "video-" + i, title = "A" + i, type = "Video" });
            fixture.Transport.FnNasHomeReply = uri => Task.FromResult(JsonReply(uri.AbsolutePath.EndsWith("/item/list", StringComparison.Ordinal)
                ? JsonSerializer.Serialize(new { code = 0, data = new { total = 40, list = videos } })
                : """{"code":0,"data":[]}"""));
            var vm = fixture.CreateLibraryView();
            using var view = (IDisposable)vm;
            await Load(vm, true);
            Assert.Equal(40, shell.Get<int>(vm, "TotalCount"));
            Assert.Equal("Collapsed", shell.Get<object>(vm, "AlphaVisibility").ToString());
            var before = fixture.Transport.Requests.Count;
            Assert.Null(await Jump(vm, "M"));
            Assert.Equal(before, fixture.Transport.Requests.Count);
            Assert.False(shell.Get<bool>(vm, "NoticeOpen"));
        });

        Case("Emby 字母跳转：新跳转完成后旧计数失败不会抢回落点或报错", async () =>
        {
            using var fixture = new Fixture(shell, 0);
            fixture.Transport.Rows["a"] = AlphaRows(23);
            var vm = fixture.CreateLibraryView();
            using var view = (IDisposable)vm;
            await Load(vm, true);
            var gate = fixture.Transport.LibraryGate = new Gate(captureBefore: false);
            var old = Jump(vm, "G");
            try
            {
                await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                fixture.Transport.LibraryGate = null;
                var current = await Jump(vm, "M");
                Assert.Equal("mid-0", Id(Cards(vm)[current!.Value.Index]));
                fixture.Transport.LibraryFailure = HttpStatusCode.BadGateway;
            }
            finally { gate.Release.TrySetResult(); }
            Assert.Null(await old);
            Assert.False(shell.Get<bool>(vm, "NoticeOpen"));
        });

        Case("深返回：窗口能力排除 Resume、NextUp、搜索、单集与 Random 查询", async () =>
        {
            using var fixture = Movies(shell);
            Assert.True(!shell.Get<bool>(fixture.Vm, "WindowEligible"));
            var search = fixture.CreateSearchView("fixture");
            var episodes = fixture.CreateLibraryView(collectionType: "tvshows", section: LibrarySection.Episodes);
            var season = fixture.CreateLibraryView(collectionType: null, parentType: EmbyItemType.Season);
            try
            {
                Assert.True(!shell.Get<bool>(search, "WindowEligible"));
                Assert.True(!shell.Get<bool>(episodes, "WindowEligible"));
                Assert.True(!shell.Get<bool>(season, "WindowEligible"));
                await Load(episodes, true);
                Assert.Equal(0, shell.Get<int>(episodes, "WindowStart"));
            }
            finally
            {
                ((IDisposable)search).Dispose();
                ((IDisposable)episodes).Dispose();
                ((IDisposable)season).Dispose();
            }
        });

        Case("暖页复用：同一普通根请求保留卡片、窗口和新查询归属", async () =>
        {
            using var fixture = Movies(shell);
            var (vm, _) = await Window(fixture, 1500);
            try
            {
                var cards = Cards(vm).ToArray();
                var collection = shell.Get<object>(vm, "Cards");
                var start = shell.Get<int>(vm, "WindowStart");
                var oldQuery = shell.Get<CancellationToken>(vm, "QueryToken");
                shell.Invoke(vm, "Cancel");
                Assert.True((bool)shell.Invoke(vm, "TryResumeNavigation", Request(vm), fixture.Settings)!, "成功根页面应直接恢复访问");
                Assert.True(ReferenceEquals(collection, shell.Get<object>(vm, "Cards")));
                Assert.True(Cards(vm).SequenceEqual(cards), "恢复不重建每一张卡");
                Assert.Equal(start, shell.Get<int>(vm, "WindowStart"));
                Assert.False((bool)shell.Invoke(vm, "QueryCurrent", oldQuery)!);
                Assert.True((bool)shell.Invoke(vm, "QueryCurrent", shell.Get<CancellationToken>(vm, "QueryToken"))!);
                var reads = fixture.Transport.LibraryReads.Count;
                await (Task)shell.Invoke(vm, "RevalidateAsync")!;
                Assert.Equal(reads + 1, fixture.Transport.LibraryReads.Count, "恢复后只读当前有限窗口");
                Assert.True(Cards(vm).SequenceEqual(cards));
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        Case("暖页复用：新请求、可变分区和设置改变拒绝旧内容", async () =>
        {
            foreach (var change in new[] { "request", "section", "display", "source", "permissions" })
            {
                using var fixture = Movies(shell);
                var vm = fixture.CreateLibraryView(new BrowseSnapshotStore());
                try
                {
                    await Load(vm, true);
                    var request = Request(vm);
                    shell.Invoke(vm, "Cancel");
                    if (change == "request")
                    {
                        var other = fixture.CreateLibraryView();
                        request = Request(other);
                        ((IDisposable)other).Dispose();
                    }
                    if (change == "section") shell.Set(request, "Section", LibrarySection.Genres);
                    if (change == "display") fixture.Settings.Settings.Ui.Display[BrowsingPreferences.LibraryKey(fixture.Source("a").Connection, "library")]
                        = new LibraryDisplay { View = LibraryView.List };
                    if (change == "source") fixture.RevokeHomeSource("a");
                    if (change == "permissions")
                    {
                        var source = fixture.Source("a");
                        fixture.Session.ReplaceClient(source, source.Connection with { IsAdministrator = false });
                    }
                    Assert.False((bool)shell.Invoke(vm, "TryResumeNavigation", request, fixture.Settings)!, change);
                }
                finally { ((IDisposable)vm).Dispose(); }
            }
        });

        Case("暖页复用：旧响应与旧finally不能影响新访问", async () =>
        {
            using var fixture = Movies(shell);
            var (vm, _) = await Window(fixture, 1500);
            try
            {
                var cards = Cards(vm).ToArray();
                var gate = fixture.Transport.LibraryGate = new Gate(true);
                var old = (Task)shell.Invoke(vm, "RevalidateAsync")!;
                await gate.Entered.Task;
                shell.Invoke(vm, "Cancel");
                Assert.True((bool)shell.Invoke(vm, "TryResumeNavigation", Request(vm), fixture.Settings)!);
                gate.Release.TrySetResult();
                await old;
                Assert.True(Cards(vm).SequenceEqual(cards));
                Assert.True(shell.Get<bool>(vm, "IsReady"));
                Assert.False(shell.Get<bool>(vm, "Busy"));
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        Case("暖页复用：换请求清除旧根内容和窗口后才可读新数据", async () =>
        {
            using var fixture = Movies(shell);
            var (vm, _) = await Window(fixture, 1500);
            try
            {
                shell.Invoke(vm, "ClearNavigationContent");
                Assert.Equal(0, Cards(vm).Count);
                Assert.Equal(0, shell.Get<int>(vm, "WindowStart"));
                Assert.False(shell.Get<bool>(vm, "IsReady"));
                Assert.False((bool)shell.Invoke(vm, "TryResumeNavigation", Request(vm), fixture.Settings)!);
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin })
            Case($"{kind} 媒体库：生效筛选不铺标签行，只保留筛选按钮徽标与提示", async () =>
            {
                using var fixture = new Fixture(shell, 40, firstKind: kind);
                var vm = fixture.CreateLibraryView();
                try
                {
                    await Load(vm, true);
                    shell.Get<ItemFilters>(vm, "Filters").Toggles.Add("unplayed");
                    shell.Invoke(vm, "ApplyFilters");
                    await Load(vm, true);
                    Assert.Equal(1, shell.Get<int>(vm, "FilterCount"));
                    Assert.Equal("未播放", shell.Get<string>(vm, "FilterTooltip"));
                    Assert.Equal(0, ((IEnumerable)shell.Get<object>(vm, "FilterChips")).Cast<object>().Count());
                    Assert.Equal("Collapsed", shell.Get<object>(vm, "FilterChipsVisibility").ToString());
                    Assert.Equal("Visible", shell.Get<object>(vm, "FilterBadgeVisibility").ToString());
                    Assert.True(shell.Get<double>(vm, "FilterButtonWidth") > 32, "生效筛选的按钮仍需保留数字徽标宽度");

                    shell.Invoke(vm, "ClearFilters");
                    await Load(vm, true);
                    Assert.Equal(0, shell.Get<int>(vm, "FilterCount"));
                    Assert.Equal("Collapsed", shell.Get<object>(vm, "FilterChipsVisibility").ToString());
                    Assert.Equal("Collapsed", shell.Get<object>(vm, "FilterBadgeVisibility").ToString());
                }
                finally { ((IDisposable)vm).Dispose(); }
            });

        return TestHarness.Run();

        Fixture Movies(ShellFixture owner)
        {
            var fixture = new Fixture(owner, 2000);
            fixture.Transport.Rows["a"] = Enumerable.Range(0, 2000).Select(Movie).ToList();
            return fixture;
        }

        void AssertWallFit(object vm, double width, int expectedColumns)
        {
            var columns = shell.Get<int>(vm, "GridColumns");
            var cell = shell.Get<double>(vm, "CellWidth");
            var usedWidth = columns * cell + (columns - 1) * LibraryCardMetrics.ColumnSpacing;
            Assert.Equal(expectedColumns, columns, $"可用宽度 {width} DIP 时的列数");
            Assert.True(cell > 0 && usedWidth <= width && width - usedWidth < columns,
                $"可用宽度 {width} DIP，{columns} 列各 {cell} DIP 应填满整行");
        }

        async Task<(object Vm, BrowseSnapshotStore Store)> Window(Fixture fixture, int absoluteIndex)
        {
            var store = new BrowseSnapshotStore();
            var first = fixture.CreateLibraryView(store);
            object request;
            try
            {
                await Load(first, true);
                await (Task)shell.Invoke(first, "LoadUntilAsync", absoluteIndex)!;
                var local = absoluteIndex - shell.Get<int>(first, "WindowStart");
                shell.Invoke(first, "CaptureAnchor", local, -17d, 4);
                request = Request(first);
            }
            finally { ((IDisposable)first).Dispose(); }
            var vm = fixture.CreateLibraryView(store, request);
            Assert.True((bool)shell.Invoke(vm, "RestoreSnapshot")!, "前次离开应产生窗口快照");
            return (vm, store);
        }

        static List<EmbyItem> AlphaRows(int first) =>
        [
            .. Enumerable.Range(0, first).Select(i => new EmbyItem { Id = "a-" + i, Name = "A" + i, Type = EmbyItemType.Movie }),
            .. Enumerable.Range(0, 20).Select(i => new EmbyItem { Id = "mid-" + i, Name = "M" + i, Type = EmbyItemType.Movie })
        ];

        static HttpResponseMessage JsonReply(string json) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };

        void ChooseName(object vm) =>
            shell.Invoke(vm, "ChooseSort", new EmbySortOption { Value = EmbySortBy.Name, Label = "名称" });

        Task<(int Index, string Letter)?> Jump(object vm, string letter) =>
            (Task<(int Index, string Letter)?>)shell.Invoke(vm, "JumpToAsync", letter)!;

        Task Load(object vm, bool reset) => (Task)shell.Invoke(vm, "LoadAsync", reset)!;
        List<object> Cards(object vm) => ((IEnumerable)shell.Get<object>(vm, "Cards")).Cast<object>().ToList();
        string Id(object card) => shell.Get<EmbyItem>(card, "Item").Id;
        static object Request(object vm) => vm.GetType().GetField("_request", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
    }

    private static void Case(string name, Func<Task> test) => TestHarness.Test(name, () => SingleThread.Run(test));

    private static EmbyItem Movie(int index) => new()
    {
        Id = "movie-" + index,
        Name = "Movie " + index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture),
        Type = EmbyItemType.Movie,
        UserData = new EmbyUserData()
    };
}
