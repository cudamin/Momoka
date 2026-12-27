using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows.Input;
using Momoka.AniBt;
using Momoka.Emby;
using static Momoka.Tests.LibraryResumePagingTests;

namespace Momoka.Tests;

internal static class LibrarySearchViewTests
{
    internal static void Register(ShellFixture shell)
    {
        Case("搜索真实VM：Jellyfin热门两路独立分页，无重复漏项，分组与来源保持", async () =>
        {
            const int movies = LibraryBrowse.ChunkSize + 3;
            const int peopleCount = 3;
            using var fixture = new Fixture(shell, 0, firstKind: MediaServerKind.Jellyfin);
            var requests = new List<Uri>();
            fixture.Transport.SearchReply = uri =>
            {
                requests.Add(uri);
                var people = uri.AbsolutePath.EndsWith("/Persons", StringComparison.Ordinal);
                return Task.FromResult(Reply(uri, people ? peopleCount : movies, people ? "Person" : "Movie"));
            };
            var vm = fixture.CreateSearchView("词");
            try
            {
                await (Task)shell.Invoke(vm, "LoadAsync", true)!;
                Assert.Equal(LibraryBrowse.ChunkSize + peopleCount, Cards(vm).Count);
                Assert.Equal($"共 {movies + peopleCount} 项", shell.Get<string>(vm, "TotalLabel"));
                Assert.Equal("Visible", shell.Get<object>(vm, "ExtendedSearchCategoriesVisibility").ToString());
                Assert.True(shell.Get<bool>(vm, "HasMore"));
                var groups = Sequence(shell.Get<object>(vm, "SearchGroups"));
                Assert.Equal("影片,人物", string.Join(',', groups.Select(group => shell.Get<string>(group, "Title"))));
                var cards = shell.Get<object>(vm, "Cards");
                await (Task)shell.Invoke(vm, "LoadAsync", false)!;
                Assert.True(ReferenceEquals(cards, shell.Get<object>(vm, "Cards")));
                Assert.Equal(movies + peopleCount, Cards(vm).Count);
                Assert.Equal(movies + peopleCount, Cards(vm).Select(card => shell.Get<EmbyItem>(card, "Item").IdentityKey).Distinct().Count());
                Assert.False(shell.Get<bool>(vm, "HasMore"));
                Assert.Equal($"0,{LibraryBrowse.ChunkSize}", string.Join(',', requests.Where(uri => uri.AbsolutePath.EndsWith("/Items", StringComparison.Ordinal))
                    .Select(uri => Query(uri)["StartIndex"])));
                Assert.Equal(1, requests.Count(uri => uri.AbsolutePath.EndsWith("/Persons", StringComparison.Ordinal)));
                Assert.True(Cards(vm).All(card => shell.Get<EmbyItem>(card, "Item").Source?.Key == fixture.Source("a").Key));
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        Case("搜索真实VM：人物分类只问有能力账号，跨源同ID仍独立，旧响应不回新词", async () =>
        {
            using var fixture = new Fixture(shell, 0, secondSource: true, firstKind: MediaServerKind.Jellyfin);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Transport.SearchReply = async uri =>
            {
                if (Query(uri).GetValueOrDefault("SearchTerm") == "旧")
                {
                    entered.TrySetResult();
                    await gate.Task;
                }
                return Reply(uri, 1, "Person", commonId: true);
            };
            var vm = fixture.CreateSearchView("旧");
            try
            {
                SetCategory(vm, "People");
                var old = (Task)shell.Invoke(vm, "LoadAsync", true)!;
                await entered.Task;
                shell.Invoke(vm, "PrepareSearch", "新");
                await (Task)shell.Invoke(vm, "LoadAsync", true)!;
                Assert.Equal(2, Cards(vm).Count);
                Assert.Equal(2, Cards(vm).Select(card => shell.Get<EmbyItem>(card, "Item").IdentityKey).Distinct().Count());
                gate.TrySetResult();
                await old;
                Assert.Equal(2, Cards(vm).Count);
                Assert.True(Cards(vm).All(card => shell.Get<EmbyItem>(card, "Item").Name == "新"));
                Assert.Equal("共 2 项", shell.Get<string>(vm, "TotalLabel"));
            }
            finally { gate.TrySetResult(); ((IDisposable)vm).Dispose(); }
        });

        Case("搜索真实VM：短页补位后丢弃删除前的旧分页，保留原卡并读完无遗漏", async () =>
        {
            using var fixture = new Fixture(shell, 0);
            var gate = new Gate(captureBefore: true);
            var offsets = new ConcurrentQueue<int>();
            var removed = false;
            fixture.Transport.SearchReply = async uri =>
            {
                var start = int.Parse(Query(uri)["StartIndex"], System.Globalization.CultureInfo.InvariantCulture);
                offsets.Enqueue(start);
                var response = Reply(uri, 60, "Movie", omitFirst: removed, pageSize: 20);
                if (!removed && start == 20)
                {
                    gate.Entered.TrySetResult();
                    await gate.Release.Task;
                }
                return response;
            };
            using var vm = (IDisposable)fixture.CreateSearchView("词");
            await (Task)shell.Invoke(vm, "ReloadAsync")!;
            var before = Cards(vm);
            Assert.Equal(20, before.Count);
            var query = shell.Get<CancellationToken>(vm, "QueryToken");
            var old = (Task)shell.Invoke(vm, "LoadAsync", false)!;
            try
            {
                await gate.Entered.Task;
                removed = true;
                Assert.True(await (Task<bool>)shell.Invoke(vm, "RemoveAsync", before[0], query, true)!);
            }
            finally { gate.Release.TrySetResult(); }
            await old;
            var current = Cards(vm);
            Assert.Equal(40, current.Count);
            Assert.Equal("0,20,0,20", string.Join(',', offsets));
            Assert.True(current.Take(19).SequenceEqual(before.Skip(1)));
            Assert.Equal("共 59 项", shell.Get<string>(vm, "TotalLabel"));
            Assert.False(shell.Get<bool>(vm, "Busy"));
            Assert.True(shell.Get<bool>(vm, "HasMore"));
            Assert.Equal(58, await (Task<int?>)shell.Invoke(vm, "LoadUntilAsync", 58)!);
            Assert.Equal("0,20,0,20,40", string.Join(',', offsets));
            Assert.True(Cards(vm).Select(card => shell.Get<EmbyItem>(card, "Item").Id)
                .SequenceEqual(Enumerable.Range(1, 59).Select(index => "Movie-" + index)));
            Assert.False(shell.Get<bool>(vm, "HasMore"));
        });

        Case("搜索真实VM：删除已读媒体后重新核对两路偏移，下一页不会遗漏末项", async () =>
        {
            using var fixture = new Fixture(shell, 0, firstKind: MediaServerKind.Jellyfin);
            var removed = false;
            fixture.Transport.SearchReply = uri => Task.FromResult(Reply(uri,
                uri.AbsolutePath.EndsWith("/Persons", StringComparison.Ordinal) ? 3 : 23,
                uri.AbsolutePath.EndsWith("/Persons", StringComparison.Ordinal) ? "Person" : "Movie", omitFirst: removed));
            var vm = fixture.CreateSearchView("词");
            try
            {
                await (Task)shell.Invoke(vm, "LoadAsync", true)!;
                var card = Cards(vm).Single(card => shell.Get<EmbyItem>(card, "Item").Id == "Movie-0");
                removed = true;
                await (Task<bool>)shell.Invoke(vm, "RemoveAsync", card, shell.Get<CancellationToken>(vm, "QueryToken"), true)!;
                await (Task)shell.Invoke(vm, "LoadAsync", false)!;
                Assert.Equal(25, Cards(vm).Count);
                Assert.True(Cards(vm).Any(card => shell.Get<EmbyItem>(card, "Item").Id == "Movie-22"));
                Assert.False(Cards(vm).Any(card => shell.Get<EmbyItem>(card, "Item").Id == "Movie-0"));
                Assert.False(shell.Get<bool>(vm, "HasMore"));
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        foreach (var kind in new[] { MediaServerKind.Plex, MediaServerKind.FnNas })
            Case($"搜索真实VM：纯{kind}收起扩展分类，旧不可用分类不发请求", async () =>
            {
                using var fixture = new Fixture(shell, 0, firstKind: kind);
                var vm = fixture.CreateSearchView("词");
                try
                {
                    Assert.Equal("Collapsed", shell.Get<object>(vm, "ExtendedSearchCategoriesVisibility").ToString());
                    await (Task)shell.Invoke(vm, "ChooseSearchCategoryAsync", Category("People"))!;
                    Assert.Equal(0, fixture.RequestCount);
                    SetCategory(vm, "People");
                    await (Task)shell.Invoke(vm, "LoadAsync", true)!;
                    Assert.Equal(0, fixture.RequestCount);
                    Assert.Equal(0, Cards(vm).Count);
                    Assert.False(shell.Get<bool>(vm, "HasMore"));
                }
                finally { ((IDisposable)vm).Dispose(); }
            });

        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin })
            Case($"搜索导航真实VM：{kind}播放列表用成员协议并收起无效排序筛选和字母", async () =>
            {
                using var fixture = new Fixture(shell, 0, firstKind: kind);
                var requests = new List<Uri>();
                fixture.Transport.SearchReply = uri =>
                {
                    requests.Add(uri);
                    return Task.FromResult(Reply(uri, 3, "Movie"));
                };
                var vm = fixture.CreateLibraryView(collectionType: null, parentType: EmbyItemType.Playlist);
                try
                {
                    await (Task)shell.Invoke(vm, "LoadAsync", true)!;
                    Assert.Equal(3, Cards(vm).Count);
                    Assert.Equal("Collapsed", shell.Get<object>(vm, "SortFilterVisibility").ToString());
                    Assert.Equal("Collapsed", shell.Get<object>(vm, "FilterVisibility").ToString());
                    Assert.Equal("Collapsed", shell.Get<object>(vm, "AlphaVisibility").ToString());
                    Assert.Equal(kind == MediaServerKind.Jellyfin ? "/emby/Playlists/library/Items" : "/emby/Users/fixture-user/Items", requests.Single().AbsolutePath);
                    if (kind == MediaServerKind.Emby) Assert.Equal("ListItemOrder", Query(requests.Single())["SortBy"]);
                }
                finally { ((IDisposable)vm).Dispose(); }
            });

        Case("页面复用：空搜索页切到收藏页，最近搜索与搜索专属区块跟着退场", async () =>
        {
            using var fixture = new Fixture(shell, 0);
            var vm = fixture.CreateSearchView("");
            try
            {
                Assert.Equal("Visible", shell.Get<object>(vm, "RecentSearchVisibility").ToString());
                Assert.Equal("Collapsed", shell.Get<object>(vm, "SearchResultsVisibility").ToString());

                var changed = new List<string?>();
                ((INotifyPropertyChanged)vm).PropertyChanged += (_, args) => changed.Add(args.PropertyName);

                // 同一个视图模型换成收藏请求：词前后都是空串，SearchText 的 setter 不会发通知。
                fixture.Reattach(vm, favorites: true);

                Assert.True(changed.Contains("RecentSearchVisibility"), "收藏页没有收到最近搜索的显隐通知，屏上会留着上一页那块");
                Assert.True(changed.Contains("SearchResultsVisibility"), "收藏页没有收到结果区的显隐通知，卡片墙会停在收起状态");
                Assert.Equal("Collapsed", shell.Get<object>(vm, "RecentSearchVisibility").ToString());
                Assert.Equal("Visible", shell.Get<object>(vm, "SearchResultsVisibility").ToString());

                changed.Clear();
                fixture.Reattach(vm, searchTerm: "");
                Assert.True(changed.Contains("RecentSearchVisibility"), "回到空搜索页没有恢复最近搜索的显隐");
                Assert.Equal("Visible", shell.Get<object>(vm, "RecentSearchVisibility").ToString());
                Assert.Equal("Collapsed", shell.Get<object>(vm, "SearchResultsVisibility").ToString());
            }
            finally { ((IDisposable)vm).Dispose(); }
        });

        Case("媒体库通知在行到达时重入多选，内外两轮显隐和命令都按序送达", () =>
        {
            using var fixture = new Fixture(shell, 0);
            var vm = fixture.Vm;
            var events = new List<string?>();
            ((INotifyPropertyChanged)vm).PropertyChanged += (_, args) =>
            {
                events.Add(args.PropertyName);
                if (args.PropertyName == "DirectPlayVisibility") shell.Set(vm, "SelectingItems", true);
            };
            shell.Get<ICommand>(vm, "PlayAllCommand").CanExecuteChanged += (_, _) => events.Add("PlayAll");
            shell.Get<ICommand>(vm, "PlayRandomCommand").CanExecuteChanged += (_, _) => events.Add("PlayRandom");

            shell.Invoke(vm, "RowsArrived");
            Assert.Equal("WindowStart,WindowEnd,HasPrevious,TotalLabel,DirectPlayVisibility," +
                "DirectPlayVisibility,PlayRandomVisibility,PlayAll,PlayRandom," +
                "PlayRandomVisibility,PlayAll,PlayRandom,AlphaVisibility,ExtendedSearchCategoriesVisibility", string.Join(',', events));
            return Task.CompletedTask;
        });

        Case("AniBT 切换番剧先收起简介，标题监听器重入年份筛选后继续通知详情和命令", () =>
        {
            var type = Type.GetType("Momoka.Shell.ViewModels.AniBtSearchViewModel, Momoka", throwOnError: true)!;
            using var vm = (IDisposable)Activator.CreateInstance(type)!;
            shell.Set(vm, "SummaryExpanded", true);
            var events = new List<string?>();
            ((INotifyPropertyChanged)vm).PropertyChanged += (_, args) =>
            {
                events.Add(args.PropertyName);
                if (args.PropertyName == "SelectedTitle") shell.Set(vm, "SelectedYear", "2025");
            };
            shell.Get<ICommand>(vm, "ReturnToResultsCommand").CanExecuteChanged += (_, _) => events.Add("Return");
            shell.Get<ICommand>(vm, "ReloadResourcesCommand").CanExecuteChanged += (_, _) => events.Add("Reload");

            shell.Set(vm, "SelectedAnime", new AniBtAnime("a", 1, "示例"));
            Assert.Equal("SummaryExpanded,SummaryLines,SummaryToggleText,SelectedTitle," +
                "ResultCountText,ResultCountVisibility,SearchFiltersVisibility,FormatFilterVisibility," +
                "StatusFilterVisibility,YearFilterVisibility,NoFilteredResultsVisibility,SelectedYear," +
                "SelectedOriginalTitle,SelectedOriginalVisibility,SelectedMeta,SelectedMetaVisibility," +
                "SelectedBgm,SelectedBgmVisibility,SelectedInitial,SelectedSummary,SummaryVisibility," +
                "SelectedTags,TagsVisibility,OfficialSiteVisibility,AniDbVisibility,AniListVisibility,MyAnimeListVisibility," +
                "SelectedAnime,ListVisibility,ResourcesVisibility,CanChooseAnime,Return,Reload", string.Join(',', events));
            return Task.CompletedTask;
        });

        List<object> Cards(object vm) => Sequence(shell.Get<object>(vm, "Cards"));
    }

    private static void Case(string name, Func<Task> body) => TestHarness.Test(name, () => SingleThread.Run(body));
    private static List<object> Sequence(object value) => ((IEnumerable)value).Cast<object>().ToList();
    private static LibrarySearchCategory Category(string value)
    {
        Assert.True(Enum.TryParse<LibrarySearchCategory>(value, out var category), "缺少搜索分类 " + value);
        return category;
    }
    private static void SetCategory(object vm, string category)
    {
        var request = vm.GetType().GetField("_request", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
        request.GetType().GetProperty("SearchCategory")!.SetValue(request, Category(category));
    }
    private static Dictionary<string, string> Query(Uri uri) => uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(value => value.Split('=', 2)).ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
    private static HttpResponseMessage Reply(Uri uri, int count, string type, bool commonId = false, bool omitFirst = false,
        int pageSize = int.MaxValue)
    {
        var query = Query(uri);
        var start = int.Parse(query.GetValueOrDefault("StartIndex") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
        var limit = int.Parse(query["Limit"], System.Globalization.CultureInfo.InvariantCulture);
        var rows = Enumerable.Range(0, count).Select(index => new EmbyItem
        { Id = commonId ? "same" : type + "-" + index, Name = query.GetValueOrDefault("SearchTerm") ?? "匿名", Type = type }).ToList();
        if (omitFirst && type == "Movie") rows.RemoveAt(0);
        var items = limit == 0 ? rows : rows.Skip(start).Take(Math.Min(limit, pageSize)).ToList();
        return new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(new ItemsResult { Items = items, TotalRecordCount = rows.Count }), Encoding.UTF8, "application/json") };
    }
}
