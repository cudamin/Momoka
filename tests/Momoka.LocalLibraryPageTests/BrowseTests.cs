using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.LocalMedia;
using Momoka.Shell.Platform;
using Momoka.Shell.Services;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>执行正式本地库 VM 的分类、下钻与访问归属；不连接服务器或创建 WinUI 窗口。</summary>
internal static class BrowseTests
{
    public static void Register()
    {
        Test("本地库分类：三种内容类型提供对应的 Jellyfin 风格分类顺序", () =>
        {
            var service = Service();
            // A library can change from Series to Movies while old index rows remain.
            service.Entries.Add(Entry("stale-favorite-episode", "one", "Old Favorite Series",
                LocalMediaType.Episode, "901", ["剧情"], 1, episodeTitle: "Old Episode") with
            { Favorite = true });
            using var vm = Attached(service, "one");
            Assert.True(vm.BrowseTabs.Select(tab => tab.Key).SequenceEqual(["movies", "recommended", "favorites", "genres"]));
            Assert.Equal(LocalMediaLibraryType.Movies, vm.ContentType);
            Assert.Equal("movies", vm.SelectedBrowseTabKey);
            Assert.Equal(LocalLibraryBrowseMode.Content, vm.BrowseMode);
            Assert.True(vm.Groups.Select(group => group.Id).Order(StringComparer.Ordinal).SequenceEqual(["action", "animation"]));
            Assert.Equal("2 部作品 · 2 个文件", vm.CountText, "电影库计数不得计入改库前残留的剧集索引");
            Assert.False(vm.Groups.SelectMany(group => group.Entries).Any(entry => entry.Id is "failed" or "other"));

            vm.SelectBrowseTab("favorites");
            Assert.Equal(1, vm.Groups.Count);
            Assert.Equal("action", vm.Groups.Single().Id);
            Assert.True(vm.Groups.Single().Favorite);
            Assert.False(vm.Groups.Any(group => group.IsSeries), "电影库的收藏分类不得混入改库前保留的剧集索引");

            vm.Attach(service, "two", new Launcher(), Dispatch);
            Assert.True(vm.BrowseTabs.Select(tab => tab.Key).SequenceEqual(["shows", "recommended", "genres", "studios", "episodes"]));
            Assert.Equal(LocalMediaLibraryType.Series, vm.ContentType);
            Assert.Equal("shows", vm.SelectedBrowseTabKey);
            Assert.Equal(1, vm.Groups.Count);
            Assert.True(vm.Groups.Single().IsSeries);
            Assert.Equal(2, vm.Groups.Single().Entries.Count);
            Assert.Equal("1 部作品 · 2 个文件", vm.CountText, "剧集库计数不得计入异类电影索引");

            service.Configurations.Add(new LocalMediaLibrarySettings
            { Id = "mixed", Name = "混合库", SourceDirectory = @"C:\anonymous-mixed-library", ContentType = LocalMediaLibraryType.Mixed });
            service.Entries.Add(Entry("mixed-movie", "mixed", "Mixed Movie", LocalMediaType.Movie, "401", ["冒险"], studios: ["Mixed Studio"]));
            service.RaiseChanged();
            vm.Attach(service, "mixed", new Launcher(), Dispatch);
            Assert.Equal(LocalMediaLibraryType.Mixed, vm.ContentType);
            Assert.Equal(0, vm.BrowseTabs.Count);
            Assert.Equal("", vm.SelectedBrowseTabKey);
            Assert.Equal(LocalLibraryBrowseMode.Content, vm.BrowseMode);
            Assert.Equal(1, vm.Groups.Count);
            Assert.Equal("mixed-movie", vm.Groups.Single().Id);
        });

        Test("本地库分类：电影收藏与题材、系列制片发行商列表下钻和返回", () =>
        {
            var service = Service();
            using var vm = Attached(service, "one");

            vm.SelectBrowseTab("genres");
            Assert.Equal(LocalLibraryBrowseMode.Genres, vm.BrowseMode);
            Assert.True(vm.BrowseFacetOptions.Select(option => option.Value).Order(StringComparer.CurrentCulture)
                .SequenceEqual(new[] { "动画", "动作", "剧情" }.Order(StringComparer.CurrentCulture)), string.Join(",", vm.BrowseFacetOptions.Select(option => option.Value)));
            vm.ChooseBrowseFacet(Facet(vm, "动画"));
            Assert.Equal(LocalLibraryBrowseMode.GenreItems, vm.BrowseMode);
            Assert.Equal("动画", vm.BrowseGroupLabel);
            Assert.Equal(Visibility.Visible, vm.BrowseGroupVisibility);
            Assert.Equal("animation", vm.Groups.Single().Id, $"genre groups={string.Join(",", vm.Groups.Select(g => g.Id))}");
            vm.LeaveBrowseGroup();
            Assert.Equal(LocalLibraryBrowseMode.Genres, vm.BrowseMode);
            Assert.Equal(Visibility.Collapsed, vm.BrowseGroupVisibility);
            Assert.Equal(0, vm.Groups.Count, $"返回后 Groups={vm.Groups.Count}, mode={vm.BrowseMode}");

            vm.SelectBrowseTab("favorites");
            Assert.Equal(1, vm.Groups.Count, $"收藏 Groups={vm.Groups.Count}, mode={vm.BrowseMode}");
            Assert.Equal("action", vm.Groups.Single().Id);
            Assert.True(vm.Groups.Single().Favorite, $"favorite={vm.Groups.Single().Favorite}, id={vm.Groups.Single().Id}");

            vm.Attach(service, "two", new Launcher(), Dispatch);
            vm.SelectBrowseTab("studios");
            Assert.Equal(LocalLibraryBrowseMode.Studios, vm.BrowseMode);
            Assert.True(vm.BrowseFacetOptions.Select(option => option.Value).SequenceEqual(new[] { "Stream Studio" }));
            vm.ChooseBrowseFacet(Facet(vm, "Stream Studio"));
            Assert.Equal(LocalLibraryBrowseMode.StudioItems, vm.BrowseMode);
            Assert.Equal("Stream Studio", vm.BrowseGroupLabel);
            Assert.Equal("episode-one,episode-two", string.Join(',', vm.Groups.Single().Entries.Select(entry => entry.Id)));
            vm.LeaveBrowseGroup();
            Assert.Equal(LocalLibraryBrowseMode.Studios, vm.BrowseMode);
            Assert.Equal(Visibility.Collapsed, vm.BrowseGroupVisibility);
            Assert.Equal(0, vm.Groups.Count);
        });

        Test("本地库分类：系列节目聚合完整剧集，题材与制片发行商按作品筛选", () =>
        {
            var service = Service();
            using var vm = Attached(service, "two");
            Assert.True(vm.BrowseTabs.Select(tab => tab.Key).SequenceEqual(["shows", "recommended", "genres", "studios", "episodes"]));

            vm.SelectBrowseTab("shows");
            Assert.Equal(1, vm.Groups.Count);
            Assert.Equal("episode-one,episode-two", string.Join(',', vm.Groups.Single().Entries.Select(entry => entry.Id)));

            vm.SelectBrowseTab("genres");
            vm.ChooseBrowseFacet(Facet(vm, "动画"));
            Assert.Equal(1, vm.Groups.Count);
            Assert.Equal("episode-one,episode-two", string.Join(',', vm.Groups.Single().Entries.Select(entry => entry.Id)));
            vm.LeaveBrowseGroup();

            vm.SelectBrowseTab("studios");
            vm.ChooseBrowseFacet(Facet(vm, "Stream Studio"));
            Assert.Equal(1, vm.Groups.Count);
            Assert.True(vm.Groups.Single().IsSeries);
            Assert.Equal(2, vm.Groups.Single().Entries.Count);
            vm.LeaveBrowseGroup();

            vm.SelectBrowseTab("episodes");
            Assert.Equal(LocalLibraryBrowseMode.Episodes, vm.BrowseMode);
            Assert.Equal(2, vm.Groups.Count);
            Assert.True(vm.Groups.All(group => group.IsEpisodeItem && group.IsSeries && group.Entries.Count == 1));
            Assert.True(vm.Groups.SelectMany(group => group.Entries).Select(entry => entry.Id).Order(StringComparer.Ordinal)
                .SequenceEqual(["episode-one", "episode-two"]));
            Assert.True(vm.Groups.Select(group => group.Title).SequenceEqual(["Episode 1", "Episode 2"]));
        });

        Test("本地库分类：剧集独立卡打开详情与播放仅传入该集", () =>
        {
            var service = Service();
            var opened = new List<LocalLibraryGroup>();
            var played = new List<LocalMediaLibraryEntry>();
            using var vm = new LocalLibraryViewModel();
            vm.Attach(service, "two", new Launcher(), Dispatch, entry => { played.Add(entry); return Task.CompletedTask; },
                group => { opened.Add(group); return Task.CompletedTask; });
            vm.SelectBrowseTab("episodes");
            var second = vm.Groups.Single(group => group.Entries.Single().Id == "episode-two");
            vm.OpenAsync(second).GetAwaiter().GetResult();
            vm.PlayAsync(second).GetAwaiter().GetResult();
            Assert.Equal(1, opened.Count);
            Assert.True(ReferenceEquals(second, opened[0]));
            Assert.Equal("episode-two", opened[0].Entries.Single().Id);
            Assert.Equal("episode-two", played.Single().Id);
        });

        foreach (var startWithEpisode in new[] { false, true })
            foreach (var delete in new[] { false, true })
            {
                var direction = startWithEpisode ? "剧集切回节目" : "节目切到剧集";
                var action = delete ? "删除文件" : "移出媒体库";
                Test($"本地库分类：只有一集时{direction}更新标题、详情和{action}范围", () =>
                    AssertSingleEpisodeSwitch(startWithEpisode, delete));
            }

        Test("本地库分类：单集已看收藏传入该集身份，其他集状态不变", () =>
        {
            var service = Service();
            using var vm = Attached(service, "two");
            vm.SelectBrowseTab("episodes");
            var first = vm.Groups.Single(group => group.Entries.Single().Id == "episode-one");
            var second = vm.Groups.Single(group => group.Entries.Single().Id == "episode-two");
            var writes = 0;
            service.SetUserState = (library, key, watched, favorite, episodeEntryId) =>
            {
                Assert.Equal("two", library);
                Assert.Equal("episode-two", episodeEntryId);
                Assert.Equal(LocalMediaEntryArtwork.GroupKey(second.Entries[0]), key);
                writes++;
                return true;
            };
            vm.ToggleWatchedAsync(second).GetAwaiter().GetResult();
            vm.ToggleFavoriteAsync(second).GetAwaiter().GetResult();
            Assert.Equal(2, writes);
            Assert.True(second.Watched);
            Assert.False(second.Favorite);
            Assert.False(first.Watched || first.Favorite);
        });

        Test("本地库分类：换库清空下钻条件并选择新库首个分类", () =>
        {
            var service = Service();
            using var vm = Attached(service, "one");
            vm.SelectBrowseTab("genres");
            vm.ChooseBrowseFacet(Facet(vm, "动画"));
            Assert.Equal("动画", vm.BrowseGroupLabel);

            vm.Attach(service, "two", new Launcher(), Dispatch);
            Assert.Equal("shows", vm.SelectedBrowseTabKey);
            Assert.Equal(LocalLibraryBrowseMode.Content, vm.BrowseMode);
            Assert.Null(vm.SelectedBrowseFacet);
            Assert.Equal(Visibility.Collapsed, vm.BrowseGroupVisibility);
            Assert.Equal(1, vm.Groups.Count);
            Assert.True(vm.Groups.Single().IsSeries);
            Assert.Equal(2, vm.Groups.Single().Entries.Count);
        });

        Test("本地库分类：收藏写入失败保留作品，成功后立即离开收藏结果", () =>
        {
            var service = Service();
            using var vm = Attached(service, "one");
            vm.SelectBrowseTab("favorites");
            var group = vm.Groups.Single();
            var writes = 0;
            service.SetUserState = (library, key, watched, favorite, episodeEntryId) =>
            {
                writes++;
                Assert.Equal("one", library);
                Assert.Equal(LocalMediaEntryArtwork.GroupKey(group.Entries[0]), key);
                Assert.True(watched is null && favorite == false);
                return false;
            };
            vm.ToggleFavoriteAsync(group).GetAwaiter().GetResult();
            Assert.True(ReferenceEquals(group, vm.Groups.Single()) && group.Favorite);
            service.SetUserState = (_, _, _, _, _) => { writes++; return true; };
            vm.ToggleFavoriteAsync(group).GetAwaiter().GetResult();
            Assert.Equal(2, writes);
            Assert.Equal(0, vm.Groups.Count);
            Assert.True(vm.Empty);
        });

        Test("本地库分类：混合库无顶栏且展示本机索引中的全部类型", () =>
        {
            var service = Service();
            service.Configurations.Add(new LocalMediaLibrarySettings
            { Id = "mixed", Name = "混合库", SourceDirectory = @"C:\anonymous-mixed-library", ContentType = LocalMediaLibraryType.Mixed });
            service.Entries.Add(Entry("mixed-movie", "mixed", "Mixed Movie", LocalMediaType.Movie, "401", studios: ["Mixed Studio"]));
            service.Entries.Add(Entry("mixed-episode", "mixed", "Mixed Show", LocalMediaType.Episode, "402", episode: 1, studios: ["Mixed Studio"]));
            using var vm = Attached(service, "mixed");
            Assert.Equal(0, vm.BrowseTabs.Count);
            Assert.Equal(LocalLibraryBrowseMode.Content, vm.BrowseMode);
            Assert.Equal(2, vm.Groups.Count);
            Assert.True(vm.Groups.Any(group => group.IsMovie));
            Assert.True(vm.Groups.Any(group => group.IsSeries));
        });

        foreach (var tab in new[] { "genres", "studios" })
        {
            var facetTab = tab;
            Test($"本地库分类：{facetTab}下钻重复刷新保留集合、卡片、分类对象和当前选择", () =>
            {
                var service = Service();
                using var vm = Attached(service, "two");
                vm.SelectBrowseTab(facetTab);
                vm.ChooseBrowseFacet(Facet(vm, facetTab == "genres" ? "动画" : "Stream Studio"));
                var groups = vm.Groups;
                var cards = groups.ToArray();
                var facets = facetTab == "genres" ? vm.Genres : vm.Studios;
                var choices = facets.ToArray();
                var selected = vm.SelectedBrowseFacet;
                var changes = 0;
                groups.CollectionChanged += (_, _) => changes++;
                facets.CollectionChanged += (_, _) => changes++;
                service.RaiseChanged();
                Assert.True(vm.ReloadAsync().IsCompletedSuccessfully);
                Assert.True(ReferenceEquals(groups, vm.Groups));
                Assert.True(ReferenceEquals(facets, facetTab == "genres" ? vm.Genres : vm.Studios));
                Assert.Equal(cards.Length, vm.Groups.Count);
                Assert.True(cards.Zip(vm.Groups).All(pair => ReferenceEquals(pair.First, pair.Second)));
                Assert.Equal(choices.Length, facets.Count);
                Assert.True(choices.Zip(facets).All(pair => ReferenceEquals(pair.First, pair.Second)));
                Assert.True(ReferenceEquals(selected, vm.SelectedBrowseFacet));
                Assert.Equal(0, changes);
            });

            Test($"本地库分类：{facetTab}选中项从索引消失后保留条件与空结果", () =>
            {
                var service = Service();
                using var vm = Attached(service, "two");
                vm.SelectBrowseTab(facetTab);
                var selected = Facet(vm, facetTab == "genres" ? "动画" : "Stream Studio");
                vm.ChooseBrowseFacet(selected);
                for (var index = 0; index < service.Entries.Count; index++)
                {
                    var entry = service.Entries[index];
                    service.Entries[index] = entry with
                    {
                        Metadata = facetTab == "genres" ? entry.Metadata with { Genres = [] } : entry.Metadata with { Studios = [] }
                    };
                }
                service.RaiseChanged();
                Assert.True(ReferenceEquals(selected, vm.SelectedBrowseFacet));
                Assert.True(vm.BrowseFacetOptions.Any(option => ReferenceEquals(option, selected)));
                Assert.True(vm.Empty);
                Assert.Equal(0, vm.Groups.Count);
                Assert.Equal("0 部作品 · 0 个文件（共 3 个文件）", vm.CountText);
                Assert.Contains("没有符合当前分类的作品", vm.EmptyText);
                Assert.Equal(Visibility.Visible, vm.BrowseGroupVisibility);
                Assert.Equal(Visibility.Collapsed, vm.FacetVisibility);
                service.Entries.Clear();
                service.RaiseChanged();
                Assert.True(ReferenceEquals(selected, vm.SelectedBrowseFacet));
                Assert.Equal(0, vm.Groups.Count);
                Assert.Contains("还没有已入库的影视文件", vm.EmptyText);
            });
        }

        Test("本地库分类：未知栏目、瞬时无选择与外来分类不能扩大当前范围", () =>
        {
            using var vm = Attached(Service(), "one");
            vm.SelectBrowseTab("genres");
            var original = vm.BrowseFacetOptions.ToArray();
            vm.ChooseBrowseFacet(null!);
            vm.ChooseBrowseFacet(new LocalLibraryGenre("外来题材", "外来题材"));
            vm.SelectBrowseTab("");
            vm.SelectBrowseTab("unknown");
            Assert.Equal("genres", vm.SelectedBrowseTabKey);
            Assert.Equal(LocalLibraryBrowseMode.Genres, vm.BrowseMode);
            Assert.Null(vm.SelectedBrowseFacet);
            Assert.Equal(0, vm.Groups.Count);
            Assert.True(original.SequenceEqual(vm.BrowseFacetOptions));
            var selected = Facet(vm, "动画");
            vm.ChooseBrowseFacet(selected);
            var card = vm.Groups.Single();
            vm.ChooseBrowseFacet(null!);
            vm.ChooseBrowseFacet(new LocalLibraryGenre("外来题材", "外来题材"));
            vm.SelectBrowseTab("unknown");
            Assert.Equal("genres", vm.SelectedBrowseTabKey);
            Assert.Equal(LocalLibraryBrowseMode.GenreItems, vm.BrowseMode);
            Assert.True(ReferenceEquals(selected, vm.SelectedBrowseFacet));
            Assert.True(ReferenceEquals(card, vm.Groups.Single()));
            Assert.Equal("animation", card.Id);
        });

        Test("本地库分类：空库与分类无结果分别解释，分类按数据即时显隐", () =>
        {
            var service = Service();
            service.Entries.Clear();
            using var vm = Attached(service, "one");
            Assert.True(vm.Empty);
            Assert.Contains("还没有已入库的影视文件", vm.EmptyText);
            Assert.Equal(Visibility.Collapsed, vm.FacetVisibility);
            service.Entries.Add(Entry("plain", "one", "Plain", LocalMediaType.Movie, "plain"));
            service.RaiseChanged();
            Assert.False(vm.Empty);
            vm.SelectBrowseTab("favorites");
            Assert.True(vm.Empty);
            Assert.Contains("没有符合当前分类的作品", vm.EmptyText);
            vm.SelectBrowseTab("genres");
            Assert.True(vm.Empty);
            Assert.False(vm.HasBrowseFacets);
            Assert.Contains("当前媒体库没有可用分类", vm.EmptyText);
            service.Entries[0] = service.Entries[0] with { Metadata = service.Entries[0].Metadata with { Genres = ["冒险"] } };
            service.RaiseChanged();
            Assert.False(vm.Empty);
            Assert.True(vm.HasBrowseFacets);
            Assert.Equal(Visibility.Visible, vm.FacetVisibility);
            Assert.Equal("冒险", vm.BrowseFacetOptions.Single().Value);
            Assert.Equal("1 个分类", vm.CountText);
        });

        Test("本地库分类：收藏写入期间换库，旧回执不改新库作品与计数", () =>
        {
            var service = Service();
            using var vm = Attached(service, "one");
            vm.SelectBrowseTab("favorites");
            var old = vm.Groups.Single();
            var writes = 0;
            service.SetUserState = (_, _, _, _, _) =>
            {
                writes++;
                vm.Attach(service, "two", new Launcher(), Dispatch);
                return true;
            };
            Assert.True(vm.ToggleFavoriteAsync(old).IsCompletedSuccessfully);
            Assert.Equal(1, writes);
            Assert.Equal("剧集库", vm.Title);
            Assert.Equal("episode-one,episode-two", string.Join(',', vm.Groups.Single().Entries.Select(entry => entry.Id)));
            Assert.Equal("1 部作品 · 2 个文件", vm.CountText);
            Assert.False(vm.Empty);
            Assert.Equal("shows", vm.SelectedBrowseTabKey);
            Assert.Null(vm.SelectedBrowseFacet);
        });

        Test("本地库分类：换库清下钻条件，旧通知与离页后排队通知均不改新范围", () =>
        {
            var service = Service();
            var queue = new Queue<Action>();
            using var vm = new LocalLibraryViewModel();
            bool DispatchQueued(Action action) { queue.Enqueue(action); return true; }
            vm.Attach(service, "one", new Launcher(), DispatchQueued);
            vm.SelectBrowseTab("genres");
            vm.ChooseBrowseFacet(Facet(vm, "动作"));
            service.RaiseChanged();
            vm.Attach(service, "two", new Launcher(), DispatchQueued);
            Assert.Equal("shows", vm.SelectedBrowseTabKey);
            Assert.Null(vm.SelectedBrowseFacet);
            Assert.True(vm.Genres.Any(genre => genre.Value == "科幻"));
            Assert.False(vm.Genres.Any(genre => genre.Value == "动作"));
            var card = vm.Groups.Single();
            service.Configurations[1].Name = "迟到";
            Assert.Equal(1, queue.Count);
            queue.Dequeue()();
            Assert.Equal("剧集库", vm.Title);
            Assert.True(ReferenceEquals(card, vm.Groups.Single()));
            service.RaiseChanged();
            Assert.Equal(1, queue.Count);
            vm.Cancel();
            queue.Dequeue()();
            Assert.Equal("剧集库", vm.Title);
            Assert.True(ReferenceEquals(card, vm.Groups.Single()));
            Assert.Equal(0, service.Subscribers);
        });

        foreach (var tab in new[] { "genres", "studios" })
        {
            var facetTab = tab;
            Test($"本地库分类：{facetTab}集合通知重入另一库，旧同步不继续覆盖新范围", () =>
            {
                var service = Service();
                using var vm = new LocalLibraryViewModel();
                var reentered = false;
                var facets = facetTab == "genres" ? vm.Genres : vm.Studios;
                facets.CollectionChanged += (_, _) =>
                {
                    if (reentered) return;
                    reentered = true;
                    vm.Attach(service, "two", new Launcher(), Dispatch);
                };
                vm.Attach(service, "one", new Launcher(), Dispatch);
                Assert.True(reentered);
                Assert.Equal("剧集库", vm.Title);
                Assert.Equal("episode-one,episode-two", string.Join(',', vm.Groups.Single().Entries.Select(entry => entry.Id)));
                Assert.Equal("1 部作品 · 2 个文件", vm.CountText);
                Assert.Equal("shows", vm.SelectedBrowseTabKey);
                Assert.Null(vm.SelectedBrowseFacet);
                Assert.True(vm.Genres.Select(option => option.Value).Order(StringComparer.Ordinal)
                    .SequenceEqual(new[] { "剧情", "动画", "科幻" }.Order(StringComparer.Ordinal)));
                Assert.Equal("Stream Studio", vm.Studios.Single().Value);
                Assert.Equal(1, service.Subscribers);
            });
        }

        Test("本地库分类：计数通知重入切栏目，旧筛选不能覆盖新结果", () =>
        {
            using var vm = Attached(Service(), "one");
            var reentered = false;
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(vm.CountText) || reentered) return;
                reentered = true;
                vm.SelectBrowseTab("favorites");
            };
            vm.SelectBrowseTab("genres");
            Assert.True(reentered);
            Assert.Equal("favorites", vm.SelectedBrowseTabKey);
            Assert.Equal(LocalLibraryBrowseMode.Content, vm.BrowseMode);
            Assert.Equal("action", vm.Groups.Single().Id);
            Assert.True(vm.Groups.Single().Favorite);
            Assert.False(vm.Empty);
            Assert.Equal("1 部作品 · 1 个文件（共 2 个文件）", vm.CountText);
        });

        Test("本地库分类：选中分类大小写或变音代表名变化不产生等价重复项", () =>
        {
            foreach (var tab in new[] { "genres", "studios" })
                foreach (var (original, changed) in new[] { ("Drama", "DRAMA"), ("Café", "CAFE\u0301") })
                {
                    var service = Service();
                    service.Entries.Clear();
                    service.Entries.Add(Entry("episode", "two", "Show", LocalMediaType.Episode, "101", [original], 1, [original]));
                    using var vm = Attached(service, "two");
                    vm.SelectBrowseTab(tab);
                    var selected = Facet(vm, original);
                    vm.ChooseBrowseFacet(selected);
                    var card = vm.Groups.Single();
                    service.Entries[0] = service.Entries[0] with
                    {
                        Metadata = service.Entries[0].Metadata with { Genres = [changed], Studios = [changed] }
                    };
                    service.RaiseChanged();
                    Assert.Equal(1, vm.BrowseFacetOptions.Count(), "等价分类名称只保留一项");
                    Assert.True(ReferenceEquals(selected, vm.SelectedBrowseFacet));
                    Assert.True(ReferenceEquals(selected, vm.BrowseFacetOptions.Single()));
                    Assert.True(ReferenceEquals(card, vm.Groups.Single()));
                    Assert.Equal("1 部作品 · 1 个文件（共 1 个文件）", vm.CountText);
                }
        });

        Test("本地库分类：取消收藏空态通知切回电影，旧分类不能覆盖新计数", () =>
        {
            var service = Service();
            service.Entries.RemoveAll(entry => entry.LibraryId == "one" && entry.Id != "action");
            using var vm = Attached(service, "one");
            vm.SelectBrowseTab("favorites");
            var group = vm.Groups.Single();
            service.SetUserState = (_, _, _, favorite, _) =>
            {
                var index = service.Entries.FindIndex(entry => entry.Id == "action");
                service.Entries[index] = service.Entries[index] with { Favorite = favorite!.Value };
                return true;
            };
            var reentered = false;
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(vm.Empty) || !vm.Empty || reentered) return;
                reentered = true;
                vm.SelectBrowseTab("movies");
            };
            Assert.True(vm.ToggleFavoriteAsync(group).IsCompletedSuccessfully);
            Assert.True(reentered);
            Assert.Equal("movies", vm.SelectedBrowseTabKey);
            Assert.False(vm.Empty);
            Assert.Equal("action", vm.Groups.Single().Id);
            Assert.False(vm.Groups.Single().Favorite);
            Assert.Equal("1 部作品 · 1 个文件", vm.CountText);
        });

        Test("本地库分类：原生栏目、分类下钻与空态保持正式页面接线", () =>
        {
            var xml = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "LocalLibraryPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            XElement Named(string name) => xml.Descendants().Single(element => (string?)element.Attribute(x + "Name") == name);
            var tabs = Named("LocalLibraryTabs");
            Assert.Equal("WrapRow", tabs.Name.LocalName);
            Assert.Equal("True", (string?)tabs.Attribute("CenterRows"));
            Assert.Equal("{x:Bind ViewModel.BrowseTabsVisibility, Mode=OneWay}", (string?)tabs.Parent!.Attribute("Visibility"));
            Assert.False(string.IsNullOrWhiteSpace((string?)tabs.Attribute("AutomationProperties.Name")));
            var facets = Named("LocalLibraryFacets");
            Assert.Equal("{x:Bind ViewModel.BrowseFacetOptions, Mode=OneWay}", (string?)facets.Attribute("ItemsSource"));
            Assert.Equal("{x:Bind ViewModel.FacetVisibility, Mode=OneWay}", (string?)facets.Parent!.Attribute("Visibility"));
            var facet = facets.Descendants().Single(element => element.Name.LocalName == "Button");
            Assert.Equal("{x:Bind}", (string?)facet.Attribute("Tag"));
            Assert.Equal("OnBrowseFacet", (string?)facet.Attribute("Click"));
            Assert.Equal("{x:Bind Label}", (string?)facet.Attribute("AutomationProperties.Name"));
            var back = Named("LocalLibraryBrowseGroup");
            Assert.Equal("OnBrowseGroupBack", (string?)back.Attribute("Click"));
            Assert.Equal("{x:Bind ViewModel.BrowseGroupVisibility, Mode=OneWay}", (string?)back.Attribute("Visibility"));
            Assert.True(xml.Descendants().Any(element => (string?)element.Attribute("Text") == "{x:Bind ViewModel.EmptyText, Mode=OneWay}"));
        });

        Test("本地媒体库：移除配置收起页面内容，空态提示归因明确", () =>
        {
            var service = Service();
            using var vm = Attached(service, "one");
            vm.SelectBrowseTab("genres");
            vm.ChooseBrowseFacet(Facet(vm, "动画"));
            var configuration = service.Configurations.Single(library => library.Id == "one");
            var boundTabsVisibility = vm.BrowseTabsVisibility;
            var boundGroupVisibility = vm.BrowseGroupVisibility;
            var tabsVisibilityNotifications = 0;
            var groupVisibilityNotifications = 0;
            Assert.Equal(Visibility.Visible, boundTabsVisibility);
            Assert.Equal(Visibility.Visible, boundGroupVisibility);
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(vm.BrowseTabsVisibility))
                {
                    boundTabsVisibility = vm.BrowseTabsVisibility;
                    tabsVisibilityNotifications++;
                }
                if (args.PropertyName == nameof(vm.BrowseGroupVisibility))
                {
                    boundGroupVisibility = vm.BrowseGroupVisibility;
                    groupVisibilityNotifications++;
                }
            };
            service.Configurations.RemoveAll(library => library.Id == "one");
            service.RaiseChanged();
            Assert.False(vm.Available);
            Assert.Equal(Visibility.Collapsed, LocalLibraryPage.Show(vm.Available));
            Assert.Equal(Visibility.Collapsed, boundTabsVisibility);
            Assert.Equal(1, tabsVisibilityNotifications);
            Assert.Equal(Visibility.Collapsed, boundGroupVisibility);
            Assert.Equal(1, groupVisibilityNotifications);
            Assert.True(vm.Empty);
            Assert.Contains("已移除", vm.EmptyText);
            Assert.Equal(0, vm.Groups.Count);

            service.Configurations.Add(configuration);
            service.RaiseChanged();
            Assert.True(vm.Available);
            Assert.Equal(Visibility.Visible, boundTabsVisibility);
            Assert.Equal(2, tabsVisibilityNotifications);
            Assert.Equal(Visibility.Visible, boundGroupVisibility);
            Assert.Equal(2, groupVisibilityNotifications);
            Assert.False(vm.Empty);
            Assert.Equal("animation", vm.Groups.Single().Id);
            Assert.Equal("动画", vm.SelectedBrowseFacet!.Value);
        });
    }

    private static LocalLibraryGenre Facet(LocalLibraryViewModel vm, string value) =>
        vm.BrowseFacetOptions.Single(option => option.Value == value);

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("当前测试不在 Momoka 工作树内");
    }

    private static void AssertSingleEpisodeSwitch(bool startWithEpisode, bool delete)
    {
        var service = Service();
        var entry = service.Entries.Single(item => item.Id == "episode-one");
        service.Entries.RemoveAll(item => item.LibraryId == "two");
        var opened = new List<LocalLibraryGroup>();
        using var vm = new LocalLibraryViewModel();
        vm.Attach(service, "two", new Launcher(), Dispatch, null,
            group => { opened.Add(group); return Task.CompletedTask; });
        // 先在空列表选择起始分类，再加入唯一一集，让两个方向都从正确类型的旧卡开始。
        vm.SelectBrowseTab(startWithEpisode ? "episodes" : "shows");
        service.Entries.Add(entry);
        service.RaiseChanged();
        var before = vm.Groups.Single();
        Assert.Equal(startWithEpisode, before.IsEpisodeItem);
        vm.SelectBrowseTab(startWithEpisode ? "shows" : "episodes");
        var after = vm.Groups.Single();
        vm.OpenAsync(after).GetAwaiter().GetResult();

        LocalMediaRemovalRequest? prepared = null;
        LocalMediaRemovalRequest? executed = null;
        service.PrepareRemovalHandler = (id, entries, deleteFiles, scope) =>
            prepared = RemovalRequest(id, entries, deleteFiles, scope);
        service.RemoveHandler = (request, _) =>
        {
            executed = request;
            service.Entries.RemoveAll(item => request.Entries.Any(selected => selected.Id == item.Id));
            return Task.FromResult(new LocalMediaRemovalResult([new(entry.Id, entry.Source.Path, true, "")]));
        };
        service.DeleteHandler = (request, _) =>
        {
            executed = request;
            service.Entries.RemoveAll(item => request.Entries.Any(selected => selected.Id == item.Id));
            return Task.FromResult(new LocalMediaFileDeletionResult([new(entry.Id, entry.Source.Path, true, true, "")]));
        };
        var confirmations = 0;
        vm.UseConfirm((_, _, _) => { confirmations++; return Task.FromResult(true); });
        if (delete) vm.DeleteGroupFilesAsync(after).GetAwaiter().GetResult();
        else vm.RemoveGroupAsync(after).GetAwaiter().GetResult();

        Assert.Equal(1, confirmations);
        Assert.True(prepared is not null && ReferenceEquals(prepared, executed));
        Assert.Equal(startWithEpisode ? LocalMediaRemovalScope.Work : LocalMediaRemovalScope.Episode, executed!.Scope);
        Assert.Equal(delete, executed.DeleteSourceFiles);
        Assert.Equal("episode-one", executed.Entries.Single().Id);
        Assert.Equal(0, vm.Groups.Count);
        Assert.False(ReferenceEquals(before, after));
        Assert.Equal(!startWithEpisode, after.IsEpisodeItem);
        Assert.Equal(startWithEpisode ? "Series" : "Episode 1", after.Title);
        Assert.True(ReferenceEquals(after, opened.Single()));
        Assert.Equal(!startWithEpisode, opened.Single().IsEpisodeItem);
    }

    private static LocalMediaRemovalRequest RemovalRequest(string libraryId, IReadOnlyList<LocalMediaLibraryEntry> entries,
        bool deleteSourceFiles, LocalMediaRemovalScope scope)
    {
        var snapshotType = typeof(LocalMediaRemovalRequest).Assembly.GetType("Momoka.LocalMedia.LocalMediaRemovalSnapshot", throwOnError: true)!;
        var constructorFlags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var snapshots = Array.CreateInstance(snapshotType, entries.Count);
        for (var index = 0; index < entries.Count; index++)
            snapshots.SetValue(Activator.CreateInstance(snapshotType, constructorFlags, null,
                [entries[index].Id, entries[index].Source.Path, entries[index].Source.RootPath], null), index);
        return (LocalMediaRemovalRequest)Activator.CreateInstance(typeof(LocalMediaRemovalRequest), constructorFlags, null,
            [libraryId, entries, snapshots, deleteSourceFiles, scope], null)!;
    }

    private static LocalLibraryViewModel Attached(LocalLibraryCoordinator service, string libraryId)
    {
        var vm = new LocalLibraryViewModel();
        vm.Attach(service, libraryId, new Launcher(), Dispatch);
        return vm;
    }

    private static bool Dispatch(Action action) { action(); return true; }

    private static LocalLibraryCoordinator Service()
    {
        var service = new LocalLibraryCoordinator();
        service.Configurations.Add(new LocalMediaLibrarySettings
        { Id = "one", Name = "电影库", SourceDirectory = @"C:\anonymous-library-one", ContentType = LocalMediaLibraryType.Movies });
        service.Configurations.Add(new LocalMediaLibrarySettings
        { Id = "two", Name = "剧集库", SourceDirectory = @"C:\anonymous-library-two", ContentType = LocalMediaLibraryType.Series });
        service.Entries.Add(Entry("action", "one", "Action", LocalMediaType.Movie, "101", ["动作", "剧情"], studios: ["North Studio"]) with { Favorite = true });
        service.Entries.Add(Entry("animation", "one", "Animation", LocalMediaType.Movie, "102", ["动画"], studios: ["Eastern Studio"]));
        service.Entries.Add(Entry("episode-one", "two", "Series", LocalMediaType.Episode, "201", ["剧情"], 1, ["Stream Studio"], "Episode 1"));
        service.Entries.Add(Entry("episode-two", "two", "Series", LocalMediaType.Episode, "201", ["动画", "科幻"], 2, ["Stream Studio"], "Episode 2") with { Favorite = true });
        service.Entries.Add(Entry("wrong-movie", "two", "Wrong Movie", LocalMediaType.Movie, "202", ["动作"], studios: ["Wrong Studio"]));
        service.Entries.Add(Entry("failed", "one", "Failed", LocalMediaType.Movie, "301", ["鬼片"], studios: ["Unavailable Studio"]) with { IsInLibrary = false });
        return service;
    }

    private static LocalMediaLibraryEntry Entry(string id, string library, string title, LocalMediaType type,
        string mediaId, string[]? genres = null, int? episode = null, string[]? studios = null, string episodeTitle = "")
    {
        var path = Path.Combine(@"C:\anonymous-library", id + ".mkv");
        return new LocalMediaLibraryEntry(id, library, new LocalMediaSource(path, 1, DateTime.UnixEpoch), path,
            new LocalMediaMetadata(title, 2026, type, "tmdb", mediaId)
            { Genres = genres ?? [], Studios = studios ?? [], Season = episode.HasValue ? 1 : null, Episode = episode, EpisodeTitle = episodeTitle },
            [], DateTimeOffset.UnixEpoch, true, true);
    }

    private sealed class Launcher : ISystemLauncher
    {
        public void OpenFolder(string path) => throw new InvalidOperationException("分类不应打开目录");
        public void OpenUrl(string url) => throw new InvalidOperationException("分类不应打开 URL");
    }
}
