using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 暖缓存的两块地基：卡片指纹只对展示内容敏感，快照仓库只对同一登录代次、同一来源集合和未过期的查询命中。
/// 这里用匿名 DTO 和显式时钟覆盖命中、过期、淘汰、来源换代与超限，不启动页面或网络。
/// </summary>
internal static class BrowseSnapshotTests
{
    public static void Register()
    {
        Test("快照指纹：身份相同、展示字段不同即视为需要换卡", () =>
        {
            var item = Item("movie-1");
            var copy = Item("movie-1");
            Assert.True(ItemFingerprint.Same(item, copy), "同样内容的两份条目不应被判成变化");

            copy.UserData = new EmbyUserData { Played = true, PlaybackPositionTicks = 42 };
            Assert.True(!ItemFingerprint.Same(item, copy), "观看状态变化必须换卡");

            var retagged = Item("movie-1");
            retagged.PrimaryImageTag = "new-poster";
            Assert.True(!ItemFingerprint.Same(item, retagged), "封面标签变化必须换卡");

            var resized = Item("movie-1");
            resized.MediaSources[0].Size = 9_999;
            Assert.True(!ItemFingerprint.Same(item, resized), "文件大小变化必须换卡");
        });

        Test("快照指纹：身份不同不会冒充同一条", () =>
        {
            var left = Item("a");
            var right = Item("b");
            Assert.True(!ItemFingerprint.Same(left, right), "条目编号不同不能按内容相同处理");
        });

        Test("快照仓库：写入后调用方改动原集合与游标不污染恢复内容，连续恢复独立消费", () =>
        {
            var store = new BrowseSnapshotStore();
            var source = new SnapshotSource("a", new object());
            var sources = new List<SnapshotSource> { source };
            var items = new List<EmbyItem> { Item("a") };
            var resume = new HashSet<string> { "a" };
            var cursor = new AggregateQueryCursor(["a"]);
            cursor.ReadAsync((_, _, _) => Task.FromResult(new ItemsResult
            {
                Items = items,
                TotalRecordCount = 3
            }), CancellationToken.None).GetAwaiter().GetResult();
            var rows = new List<HomeRowSnapshot> { new("resume", items, "说明") };
            var slides = new List<EmbyItem> { Item("slide") };
            store.StoreHome("home", sources, new HomeSnapshot
            {
                Rows = rows, SlideItems = slides, LoadedCount = 1, Subheading = "一项"
            });
            store.StoreLibrary("library", sources, new LibrarySnapshot
            {
                Items = items, StartIndex = 2, Total = 3, ResumeRead = resume, Cursor = cursor
            });
            cursor.RemoveConsumed("a");
            items.Clear();
            sources.Clear();
            resume.Clear();
            rows.Clear();
            slides.Clear();
            Assert.True(store.TryGetHome("home", [source], out var home));
            Assert.Equal("说明", home.Rows.Single().Note);
            Assert.Equal("a", home.Rows.Single().Items.Single().Id);
            Assert.Equal("slide", home.SlideItems.Single().Id);
            Assert.Equal("一项", home.Subheading);
            Assert.Equal(1, home.LoadedCount);
            Assert.True(store.TryGetLibrary("library", [source], out var library));
            Assert.Equal("a", library.Items.Single().Id);
            Assert.Equal(2, library.StartIndex);
            Assert.Equal(3, library.Total);
            Assert.Equal("a", library.ResumeRead.Single());
            var copy = library.Cursor!.Copy();
            copy.RemoveConsumed("a");
            Assert.Equal(0, copy.ConsumedCount);
            Assert.True(store.TryGetLibrary("library", [source], out var again));
            Assert.Equal(1, again.Cursor!.ConsumedCount);
            Assert.True(again.Cursor.HasMore);
        });

        Test("快照仓库：主页条数包含轮播图，负窗口起点与越界首页都清掉旧值", () =>
        {
            var store = new BrowseSnapshotStore();
            var sources = new[] { new SnapshotSource("a", new object()) };
            var items = Enumerable.Range(0, BrowseSnapshotStore.MaxItemsPerSnapshot)
                .Select(index => Item(index.ToString())).ToArray();
            store.StoreHome("home", sources, Home(items));
            Assert.True(store.TryGetHome("home", sources, out var home));
            Assert.Equal(items.Length, home.ItemCount);
            store.StoreHome("home", sources, new HomeSnapshot
            {
                Rows = home.Rows, SlideItems = [Item("one-more")], LoadedCount = items.Length, Subheading = null
            });
            Assert.False(store.TryGetHome("home", sources, out _));
            store.StoreLibrary("library", sources, Library(items));
            Assert.True(store.TryGetLibrary("library", sources, out _));
            store.StoreLibrary("library", sources, new LibrarySnapshot
            {
                Items = items, StartIndex = -1, Total = items.Length, ResumeRead = [], Cursor = null
            });
            Assert.False(store.TryGetLibrary("library", sources, out _));
        });

        Test("快照仓库：同一登录代次的媒体库快照可命中，来源换代即失效", () =>
        {
            var store = new BrowseSnapshotStore();
            var login = new Version(1, 0);
            var sources = new[] { new SnapshotSource("server:account", login) };
            var snapshot = Library(new[] { Item("a-1"), Item("a-2") });

            store.StoreLibrary("movies", sources, snapshot);
            Assert.True(store.TryGetLibrary("movies", sources, out var hit), "同一登录代次应命中");
            Assert.Equal(2, hit.Items.Count);
            Assert.True(!ReferenceEquals(snapshot.Items, hit.Items), "仓库持有自己的列表副本");

            var relogin = new[] { new SnapshotSource("server:account", new Version(1, 0)) };
            Assert.False(store.TryGetLibrary("movies", relogin, out var stale), "登录对象即使值相等也不能命中上一代内容");
            Assert.Null(stale);
            Assert.Equal(0, store.LibraryKeys.Count, "失效项应立即移除");
        });

        Test("快照仓库：来源换序可命中，增删不命中", () =>
        {
            var store = new BrowseSnapshotStore();
            var a = new SnapshotSource("a", new object());
            var b = new SnapshotSource("b", new object());
            store.StoreHome("home", [a], Home([Item("a-1")]));

            Assert.False(store.TryGetHome("home", [a, b], out _), "多出一个在线来源时旧快照不能冒充当前聚合");
            Assert.Equal(0, store.HomeKeys.Count);
            store.StoreHome("home", [a, b], Home([Item("a-1")]));
            Assert.True(store.TryGetHome("home", [b, a], out _));
            Assert.False(store.TryGetHome("home", [], out _), "来源全部离线时不能命中");
        });

        Test("快照仓库：来源权限变化后同一登录也不能命中，换序仍逐来源核对", () =>
        {
            var store = new BrowseSnapshotStore();
            var a = new SnapshotSource("a", new object());
            var b = new SnapshotSource("b", new object());
            store.StoreLibrary("movies", [a, b], Library([Item("movie")]));
            Assert.True(store.TryGetLibrary("movies", [b, a], out _));
            Assert.False(store.TryGetLibrary("movies", [b, a with { PermissionRevision = 1 }], out _));
            Assert.Equal(0, store.LibraryKeys.Count);
            store.StoreHome("home", [a, b], Home([Item("movie")]));
            Assert.False(store.TryGetHome("home", [b with { PermissionRevision = 1 }, a], out _));
            Assert.Equal(0, store.HomeKeys.Count);
        });

        Test("快照仓库：同键主页与媒体库独立过期，主页按最近使用淘汰", () =>
        {
            var now = new DateTimeOffset(2026, 11, 3, 12, 0, 0, TimeSpan.Zero);
            var store = new BrowseSnapshotStore(homeCapacity: 2, lifetime: TimeSpan.FromMinutes(5), clock: () => now);
            var sources = new[] { new SnapshotSource("a", new object()) };

            store.StoreHome("one", sources, Home([Item("1")]));
            store.StoreLibrary("two", sources, Library([Item("movie")]));
            now += TimeSpan.FromMinutes(4);
            store.StoreHome("two", sources, Home([Item("2")]));
            store.StoreHome("three", sources, Home([Item("3")]));

            Assert.True(!store.TryGetHome("one", sources, out _), "超过容量应淘汰最久未用的一份");
            Assert.True(store.TryGetHome("two", sources, out _), "较新的一份应保留");

            Assert.True(store.TryGetLibrary("two", sources, out var library));
            Assert.Equal("movie", library.Items[0].Id);
            now += TimeSpan.FromMinutes(1);
            Assert.False(store.TryGetLibrary("two", sources, out var expired), "命中不能延长原始期限");
            Assert.Null(expired);
            Assert.Equal(0, store.LibraryKeys.Count);
            Assert.True(store.TryGetHome("two", sources, out var home));
            Assert.Equal("2", home.Rows[0].Items[0].Id);

            now += TimeSpan.FromMinutes(4);
            Assert.True(!store.TryGetHome("two", sources, out _), "过期快照不能继续命中");
            Assert.True(!store.HomeKeys.Contains("two"), "被核对到的过期项应立即移除");
            Assert.True(!store.TryGetHome("three", sources, out _), "同一时刻的另一份也已过期");
            Assert.Equal(0, store.HomeKeys.Count, "过期项都不再可命中");
        });

        Test("快照仓库：超过条目上限不写入，并清掉同键旧快照", () =>
        {
            var store = new BrowseSnapshotStore();
            var sources = new[] { new SnapshotSource("a", new object()) };
            store.StoreLibrary("big", sources, Library([Item("old")]));

            var tooMany = Enumerable.Range(0, BrowseSnapshotStore.MaxItemsPerSnapshot + 1)
                .Select(index => Item($"item-{index}")).ToArray();
            store.StoreLibrary("big", sources, Library(tooMany));

            Assert.True(!store.TryGetLibrary("big", sources, out _), "超限内容不能截断后冒充完整一页");
            Assert.Equal(0, store.LibraryKeys.Count);
        });

        Test("快照仓库：显式失效只丢对应查询", () =>
        {
            var store = new BrowseSnapshotStore();
            var sources = new[] { new SnapshotSource("a", new object()) };
            store.StoreLibrary("movies", sources, Library([Item("m")]));
            store.StoreLibrary("shows", sources, Library([Item("s")]));

            store.InvalidateLibrary("movies");

            Assert.True(!store.TryGetLibrary("movies", sources, out _));
            Assert.True(store.TryGetLibrary("shows", sources, out _), "无关查询的缓存不能被一起清掉");
        });

        Test("LRU：删除指定项不影响其他项与顺序", () =>
        {
            var cache = new Momoka.Infrastructure.LruCache<string, int>(3);
            cache.Set("a", 1);
            cache.Set("b", 2);
            cache.Set("c", 3);

            Assert.True(cache.Remove("b"), "已存在的键应能删除");
            Assert.True(!cache.Remove("b"), "重复删除应返回 false");
            Assert.True(cache.Keys.SequenceEqual(["c", "a"]), "删除不应打乱其余最近使用顺序");
        });
    }

    private static EmbyItem Item(string id)
    {
        var item = new EmbyItem
        {
            Id = id,
            Name = $"条目 {id}",
            Type = EmbyItemType.Movie,
            PrimaryImageTag = "poster",
            ProductionYear = 2024,
            RunTimeTicks = 7_200_000_000,
            UserData = new EmbyUserData { Played = false }
        };
        item.MediaSources.Add(new MediaSource { Id = "source", Size = 1_000, Container = "mkv" });
        return item;
    }

    private static LibrarySnapshot Library(IReadOnlyList<EmbyItem> items) => new()
    {
        Items = items,
        Total = items.Count,
        ResumeRead = [],
        Cursor = null
    };

    private static HomeSnapshot Home(IReadOnlyList<EmbyItem> items) => new()
    {
        Rows = [new HomeRowSnapshot("resume", items, null)],
        SlideItems = [],
        LoadedCount = items.Count,
        Subheading = null
    };
}
