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

/// <summary>执行正式本地库 VM 的分类、题材与访问归属；不连接服务器或创建 WinUI 窗口。</summary>
internal static class BrowseTests
{
    public static void Register()
    {
        Test("本地库分类：全部、电影、剧集与我的最爱按作品计数", () =>
        {
            var service = Service();
            using var vm = Attached(service);
            Assert.Equal(3, vm.Groups.Count);
            Assert.Equal("3 部作品 · 4 个文件", vm.CountText);
            Assert.False(vm.Groups.SelectMany(group => group.Entries).Any(entry => entry.Id is "failed" or "other"));
            vm.CategoryIndex = 1;
            Assert.Equal(2, vm.Groups.Count);
            Assert.True(vm.Groups.All(group => group.IsMovie));
            Assert.Equal("2 部作品 · 2 个文件（共 4 个文件）", vm.CountText);
            vm.CategoryIndex = 2;
            Assert.Equal(1, vm.Groups.Count);
            Assert.True(vm.Groups.Single().IsSeries);
            Assert.Equal("1 部作品 · 2 个文件（共 4 个文件）", vm.CountText);
            vm.CategoryIndex = 3;
            Assert.Equal(2, vm.Groups.Count);
            Assert.True(vm.Groups.All(group => group.Favorite));
            Assert.Equal("2 部作品 · 3 个文件（共 4 个文件）", vm.CountText);
        });
        Test("本地库分类：分类与题材取交集，单集命中仍保留整部剧", () =>
        {
            var service = Service();
            using var vm = Attached(service);
            var genres = vm.Genres.ToArray();
            Assert.Equal("", genres[0].Value);
            Assert.Equal(5, genres.Length);
            Assert.False(genres.Any(genre => genre.Value is "鬼片" or "纪录"));
            vm.SelectedGenre = vm.Genres.Single(genre => genre.Value == "动画");
            Assert.Equal(2, vm.Groups.Count);
            vm.CategoryIndex = 1;
            Assert.Equal("animation", vm.Groups.Single().Id);
            Assert.Equal("1 部作品 · 1 个文件（共 4 个文件）", vm.CountText);
            vm.CategoryIndex = 2;
            Assert.Equal("episode-one,episode-two", string.Join(',', vm.Groups.Single().Entries.Select(entry => entry.Id)));
            Assert.Equal("1 部作品 · 2 个文件（共 4 个文件）", vm.CountText);
            vm.CategoryIndex = 3;
            Assert.True(vm.Groups.Single().IsSeries);
            Assert.Equal(2, vm.Groups.Single().Entries.Count);
            Assert.True(genres.SequenceEqual(vm.Genres));
            Assert.True(genres.Zip(vm.Genres).All(pair => ReferenceEquals(pair.First, pair.Second)));
        });
        Test("本地库分类：重复刷新保留集合、卡片、题材对象和当前选择", () =>
        {
            var service = Service();
            using var vm = Attached(service);
            vm.SelectedGenre = vm.Genres.Single(genre => genre.Value == "动画");
            var groups = vm.Groups;
            var cards = groups.ToArray();
            var genres = vm.Genres;
            var choices = genres.ToArray();
            var selected = vm.SelectedGenre;
            var changes = 0;
            groups.CollectionChanged += (_, _) => changes++;
            genres.CollectionChanged += (_, _) => changes++;
            service.RaiseChanged();
            var refresh = vm.ReloadAsync();
            Assert.True(refresh.IsCompletedSuccessfully);
            Assert.True(ReferenceEquals(groups, vm.Groups) && ReferenceEquals(genres, vm.Genres));
            Assert.True(cards.Zip(vm.Groups).All(pair => ReferenceEquals(pair.First, pair.Second)));
            Assert.True(choices.Zip(vm.Genres).All(pair => ReferenceEquals(pair.First, pair.Second)));
            Assert.True(ReferenceEquals(selected, vm.SelectedGenre));
            Assert.Equal(0, changes);
        });
        Test("本地库分类：选中题材从索引消失后保留条件与空结果", () =>
        {
            var service = Service();
            using var vm = Attached(service);
            var selected = vm.Genres.Single(genre => genre.Value == "动画");
            vm.SelectedGenre = selected;
            for (var index = 0; index < service.Entries.Count; index++)
            {
                var entry = service.Entries[index];
                service.Entries[index] = entry with { Metadata = entry.Metadata with { Genres = [] } };
            }
            service.RaiseChanged();
            Assert.True(ReferenceEquals(selected, vm.SelectedGenre));
            Assert.True(vm.Genres.Any(genre => ReferenceEquals(genre, selected)));
            Assert.True(vm.Empty);
            Assert.Equal(0, vm.Groups.Count);
            Assert.Equal("0 部作品 · 0 个文件（共 4 个文件）", vm.CountText);
            Assert.Contains("没有符合当前分类和题材的作品", vm.EmptyText);
            Assert.Equal(Visibility.Visible, vm.GenreVisibility);
            service.Entries.Clear();
            service.RaiseChanged();
            Assert.True(ReferenceEquals(selected, vm.SelectedGenre));
            Assert.Equal(0, vm.Groups.Count);
        });
        Test("本地库分类：控件瞬时无选择与外来题材不能扩大当前范围", () =>
        {
            using var vm = Attached(Service());
            vm.CategoryIndex = 1;
            var selected = vm.Genres.Single(genre => genre.Value == "动画");
            vm.SelectedGenre = selected;
            vm.CategoryIndex = -1;
            vm.SelectedGenre = null;
            Assert.Equal(1, vm.CategoryIndex);
            Assert.True(ReferenceEquals(selected, vm.SelectedGenre));
            Assert.Equal("animation", vm.Groups.Single().Id);
            vm.SelectedGenre = new LocalLibraryGenre("外来题材", "外来题材");
            Assert.True(ReferenceEquals(selected, vm.SelectedGenre));
            Assert.Equal("animation", vm.Groups.Single().Id);
            vm.SelectedGenre = vm.Genres[0];
            Assert.Equal(2, vm.Groups.Count);
        });
        Test("本地库分类：空库与筛选无结果分别解释，题材按数据即时显隐", () =>
        {
            var service = Service();
            service.Entries.Clear();
            using var vm = Attached(service);
            Assert.True(vm.Empty);
            Assert.Contains("还没有已入库的影视文件", vm.EmptyText);
            Assert.Equal(Visibility.Collapsed, vm.GenreVisibility);
            service.Entries.Add(Entry("plain", "one", "Plain", LocalMediaType.Movie, "plain"));
            service.RaiseChanged();
            Assert.False(vm.Empty);
            Assert.Equal(Visibility.Collapsed, vm.GenreVisibility);
            vm.CategoryIndex = 2;
            Assert.True(vm.Empty);
            Assert.Contains("没有符合当前分类和题材的作品", vm.EmptyText);
            service.Entries[0] = service.Entries[0] with { Metadata = service.Entries[0].Metadata with { Genres = ["冒险"] } };
            service.RaiseChanged();
            Assert.Equal(Visibility.Visible, vm.GenreVisibility);
            Assert.True(vm.Genres.Any(genre => genre.Value == "冒险"));
            service.Configurations.RemoveAll(library => library.Id == "one");
            service.RaiseChanged();
            Assert.False(vm.Available);
            Assert.Equal(Visibility.Collapsed, LocalLibraryPage.Show(vm.Available));
            Assert.Equal(Visibility.Collapsed, vm.GenreVisibility);
            Assert.True(vm.Empty);
            Assert.Contains("已移除", vm.EmptyText);
        });
        Test("本地库分类：取消收藏立即移出我的最爱，拒写仍保留作品", () =>
        {
            var service = Service();
            using var vm = Attached(service);
            vm.CategoryIndex = 3;
            vm.SelectedGenre = vm.Genres.Single(genre => genre.Value == "动画");
            var group = vm.Groups.Single();
            var writes = 0;
            service.SetUserState = (library, key, watched, favorite) =>
            {
                writes++;
                Assert.Equal("one", library);
                Assert.Equal(LocalMediaEntryArtwork.GroupKey(group.Entries[0]), key);
                Assert.True(watched is null && favorite == false);
                return false;
            };
            Assert.True(vm.ToggleFavoriteAsync(group).IsCompletedSuccessfully);
            Assert.True(ReferenceEquals(group, vm.Groups.Single()) && group.Favorite);
            service.SetUserState = (_, _, _, _) => { writes++; return true; };
            Assert.True(vm.ToggleFavoriteAsync(group).IsCompletedSuccessfully);
            Assert.Equal(2, writes);
            Assert.False(group.Favorite);
            Assert.True(vm.Empty);
            Assert.Equal("0 部作品 · 0 个文件（共 4 个文件）", vm.CountText);
        });
        Test("本地库分类：收藏写入期间换库，旧回执不改新库作品与计数", () =>
        {
            var service = Service();
            using var vm = Attached(service);
            vm.CategoryIndex = 3;
            var old = vm.Groups.First();
            service.SetUserState = (_, _, _, _) =>
            {
                vm.Attach(service, "two", new Launcher(), Dispatch);
                return true;
            };
            Assert.True(vm.ToggleFavoriteAsync(old).IsCompletedSuccessfully);
            Assert.Equal("库二", vm.Title);
            Assert.Equal("other", vm.Groups.Single().Id);
            Assert.Equal("1 部作品 · 1 个文件", vm.CountText);
            Assert.False(vm.Empty);
            Assert.Equal(0, vm.CategoryIndex);
        });
        Test("本地库分类：换库清条件，旧通知和离页后通知均不改新范围", () =>
        {
            var service = Service();
            var queue = new Queue<Action>();
            using var vm = new LocalLibraryViewModel();
            vm.Attach(service, "one", new Launcher(), action => { queue.Enqueue(action); return true; });
            vm.CategoryIndex = 2;
            vm.SelectedGenre = vm.Genres.Single(genre => genre.Value == "动画");
            service.RaiseChanged();
            vm.Attach(service, "two", new Launcher(), action => { queue.Enqueue(action); return true; });
            Assert.Equal(0, vm.CategoryIndex);
            Assert.Equal("", vm.SelectedGenre!.Value);
            Assert.True(vm.Genres.Any(genre => genre.Value == "纪录"));
            Assert.False(vm.Genres.Any(genre => genre.Value == "动画"));
            service.Configurations[1].Name = "迟到";
            queue.Dequeue()();
            Assert.Equal("库二", vm.Title);
            service.RaiseChanged();
            vm.Cancel();
            queue.Dequeue()();
            Assert.Equal("库二", vm.Title);
            Assert.Equal(0, service.Subscribers);
        });
        Test("本地库分类：题材集合通知重入另一库，旧同步不继续铺旧题材", () =>
        {
            var service = Service();
            using var vm = new LocalLibraryViewModel();
            var reentered = false;
            vm.Genres.CollectionChanged += (_, _) =>
            {
                if (reentered) return;
                reentered = true;
                vm.Attach(service, "two", new Launcher(), Dispatch);
            };
            vm.Attach(service, "one", new Launcher(), Dispatch);
            Assert.True(reentered);
            Assert.Equal("库二", vm.Title);
            Assert.Equal("other", vm.Groups.Single().Id);
            Assert.Equal("1 部作品 · 1 个文件", vm.CountText);
            Assert.Equal("", vm.SelectedGenre!.Value);
            Assert.Equal(",纪录", string.Join(',', vm.Genres.Select(genre => genre.Value)));
            Assert.Equal(1, service.Subscribers);
        });
        Test("本地库分类：计数通知重入切分类，旧筛选不能覆盖新结果", () =>
        {
            using var vm = Attached(Service());
            var reentered = false;
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(vm.CountText) || reentered) return;
                reentered = true;
                vm.CategoryIndex = 2;
            };
            vm.CategoryIndex = 1;
            Assert.True(reentered);
            Assert.Equal(2, vm.CategoryIndex);
            Assert.True(vm.Groups.Single().IsSeries);
            Assert.Equal("1 部作品 · 2 个文件（共 4 个文件）", vm.CountText);
        });
        Test("本地库分类：选中题材大小写或变音代表名变化不产生等价重复项", () =>
        {
            foreach (var (original, changed) in new[] { ("Drama", "DRAMA"), ("Café", "CAFE\u0301") })
            {
                var service = Service();
                service.Entries.Clear();
                service.Entries.Add(Entry("one", "one", "Film", LocalMediaType.Movie, "101", [original]));
                using var vm = Attached(service);
                var selected = vm.Genres.Single(genre => genre.Value == original);
                vm.SelectedGenre = selected;
                service.Entries[0] = service.Entries[0] with
                {
                    Metadata = service.Entries[0].Metadata with { Genres = [changed] }
                };
                service.RaiseChanged();
                Assert.Equal(2, vm.Genres.Count, "全部题材之外同一题材只保留一项");
                Assert.True(ReferenceEquals(selected, vm.SelectedGenre));
                Assert.True(ReferenceEquals(selected, vm.Genres[1]));
                Assert.Equal(1, vm.Groups.Count);
                Assert.Equal("1 部作品 · 1 个文件（共 1 个文件）", vm.CountText);
            }
        });
        Test("本地库分类：取消收藏空态通知切回全部，旧分类不能覆盖新计数", () =>
        {
            var service = Service();
            service.Entries.RemoveAll(entry => entry.LibraryId == "one" && entry.Id != "action");
            using var vm = Attached(service);
            vm.CategoryIndex = 3;
            var group = vm.Groups.Single();
            service.SetUserState = (_, _, _, favorite) =>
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
                vm.CategoryIndex = 0;
            };
            Assert.True(vm.ToggleFavoriteAsync(group).IsCompletedSuccessfully);
            Assert.True(reentered);
            Assert.Equal(0, vm.CategoryIndex);
            Assert.False(vm.Empty);
            Assert.Equal("action", vm.Groups.Single().Id);
            Assert.Equal("1 部作品 · 1 个文件", vm.CountText);
        });
        Test("本地库分类：原生选择框双向接入，移除库收起整组，空态跟随条件", () =>
        {
            var xml = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "LocalLibraryPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            XElement Named(string name) => xml.Descendants().Single(element => (string?)element.Attribute(x + "Name") == name);
            var category = Named("LocalLibraryCategory");
            var genre = Named("LocalLibraryGenre");
            Assert.Equal("ComboBox", category.Name.LocalName);
            Assert.Equal("ComboBox", genre.Name.LocalName);
            Assert.Equal("{x:Bind ViewModel.CategoryIndex, Mode=TwoWay}", (string?)category.Attribute("SelectedIndex"));
            Assert.Equal("{x:Bind ViewModel.SelectedGenre, Mode=TwoWay}", (string?)genre.Attribute("SelectedItem"));
            Assert.Contains("ViewModel.Categories", (string?)category.Attribute("ItemsSource"));
            Assert.Contains("ViewModel.Genres", (string?)genre.Attribute("ItemsSource"));
            Assert.Equal("Label", (string?)genre.Attribute("DisplayMemberPath"));
            Assert.Equal("{x:Bind ViewModel.GenreVisibility, Mode=OneWay}", (string?)genre.Attribute("Visibility"));
            Assert.True(ReferenceEquals(category.Parent, genre.Parent));
            Assert.Equal("{x:Bind local:LocalLibraryPage.Show(ViewModel.Available), Mode=OneWay}", (string?)category.Parent!.Attribute("Visibility"));
            foreach (var control in new[] { category, genre })
                Assert.False(string.IsNullOrWhiteSpace((string?)control.Attribute("AutomationProperties.Name")));
            Assert.True(xml.Descendants().Any(element => (string?)element.Attribute("Text") == "{x:Bind ViewModel.EmptyText, Mode=OneWay}"));
        });
    }

    private static LocalLibraryViewModel Attached(LocalLibraryCoordinator service)
    {
        var vm = new LocalLibraryViewModel();
        vm.Attach(service, "one", new Launcher(), Dispatch);
        return vm;
    }

    private static bool Dispatch(Action action) { action(); return true; }

    private static LocalLibraryCoordinator Service()
    {
        var service = new LocalLibraryCoordinator();
        service.Configurations.Add(new LocalMediaLibrarySettings { Id = "one", Name = "库一", SourceDirectory = @"C:\anonymous-library-one" });
        service.Configurations.Add(new LocalMediaLibrarySettings { Id = "two", Name = "库二", SourceDirectory = @"C:\anonymous-library-two" });
        service.Entries.Add(Entry("action", "one", "Action", LocalMediaType.Movie, "101", ["动作", "剧情"]) with { Favorite = true });
        service.Entries.Add(Entry("animation", "one", "Animation", LocalMediaType.Movie, "102", ["动画"]));
        service.Entries.Add(Entry("episode-one", "one", "Series", LocalMediaType.Episode, "201", [], 1));
        service.Entries.Add(Entry("episode-two", "one", "Series", LocalMediaType.Episode, "201", ["动画", "科幻"], 2) with { Favorite = true });
        service.Entries.Add(Entry("failed", "one", "Failed", LocalMediaType.Movie, "301", ["鬼片"]) with { IsInLibrary = false });
        service.Entries.Add(Entry("other", "two", "Other", LocalMediaType.Movie, "302", ["纪录"]));
        return service;
    }

    private static LocalMediaLibraryEntry Entry(string id, string library, string title, LocalMediaType type,
        string mediaId, string[]? genres = null, int? episode = null)
    {
        var path = Path.Combine(@"C:\anonymous-library", id + ".mkv");
        return new LocalMediaLibraryEntry(id, library, new LocalMediaSource(path, 1, DateTime.UnixEpoch), path,
            new LocalMediaMetadata(title, 2026, type, "tmdb", mediaId)
            { Genres = genres ?? [], Season = episode.HasValue ? 1 : null, Episode = episode },
            [], DateTimeOffset.UnixEpoch, true, true);
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("当前测试不在 Momoka 工作树内");
    }

    private sealed class Launcher : ISystemLauncher
    {
        public void OpenFolder(string path) => throw new InvalidOperationException("分类不应打开目录");
        public void OpenUrl(string url) => throw new InvalidOperationException("分类不应打开 URL");
    }
}
