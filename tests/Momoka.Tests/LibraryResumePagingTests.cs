using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Services;

namespace Momoka.Tests;

/// <summary>
/// Runs the actual LibraryViewModel, ResumeSlot and CardItem against an injected HTTP handler.
/// Sources are installed in fixture memory, without sign-in/restore, secret IO, WinUI activation or playback.
/// The single-thread pump models dispatch ordering, not a real WinUI window or its bindings.
/// </summary>
internal static class LibraryResumePagingTests
{
    // Keep the requested full page and an unread tail even when the virtual chunk size changes.
    private const int Page = LibraryBrowse.ChunkSize;

    internal static int Run(string shellAssemblyPath, string sourceRoot)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine("继续观看真实 VM 分页回归（假 HTTP／单线程调度；无登录、窗口或播放）");
        try
        {
            var shell = new ShellFixture(shellAssemblyPath, sourceRoot);
            LibrarySearchViewTests.Register(shell);
            Case("R09-008 删除主体记忆过滤后续旧索引及跨来源同ID", async () =>
            {
                using var f = new Fixture(shell, Page + 5);
                foreach (var row in f.Transport.Rows["a"]) row.Type = EmbyItemType.Movie;
                var vm = f.CreateLibraryView();
                try
                {
                    await (Task)shell.Invoke(vm, "LoadAsync", true)!;
                    var cards = ((System.Collections.IEnumerable)shell.Get<object>(vm, "Cards")).Cast<object>().ToArray();
                    var removed = shell.Get<EmbyItem>(cards[0], "Item");
                    var method = vm.GetType().GetMethod("RememberRemoved", BindingFlags.Instance | BindingFlags.NonPublic);
                    method?.Invoke(vm, [removed]);
                    await (Task)shell.Invoke(vm, "ReloadAsync")!;
                    var current = ((System.Collections.IEnumerable)shell.Get<object>(vm, "Cards")).Cast<object>().ToArray();
                    Assert.True(current.All(card => shell.Get<EmbyItem>(card, "Item").Id != removed.Id));
                    Assert.Equal(Page - 1, current.Length);
                    await (Task)shell.Invoke(vm, "LoadAsync", false)!;
                    current = ((System.Collections.IEnumerable)shell.Get<object>(vm, "Cards")).Cast<object>().ToArray();
                    Assert.Equal(Page + 4, current.Length);
                    Assert.Equal(Page + 4, current.Select(card => shell.Get<EmbyItem>(card, "Item").IdentityKey).Distinct().Count());
                    Assert.False(shell.Get<bool>(vm, "HasMore"), "隐藏行仍计入服务器原始消费量");
                }
                finally { ((IDisposable)vm).Dispose(); }
            });
            Register(shell);
            return TestHarness.Run();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void Register(ShellFixture shell)
    {
        foreach (var shuffle in new[] { false, true })
            Case($"普通库播放命令：补齐下一页、一次交接、选择中途加入拒绝起播，随机={shuffle}", async () =>
            {
                using var fixture = new Fixture(shell, Page + 5);
                var rows = fixture.Transport.Rows["a"];
                foreach (var item in rows) item.Type = EmbyItemType.Movie;
                var vm = fixture.CreateLibraryView();
                try
                {
                    var actions = (LibraryResumeActionsProxy)vm.GetType().GetField("_actions",
                        BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm)!;
                    var plays = new List<(EmbyItem Item, UserPlaybackQueue Queue)>();
                    actions.Play = (item, queue) => plays.Add((item, queue));
                    await (Task)shell.Invoke(vm, "LoadAsync", true)!;
                    var original = CardObjects(vm).ToArray();
                    var command = shell.Get<object>(vm, shuffle ? "PlayRandomCommand" : "PlayAllCommand");
                    var button = (System.Windows.Input.ICommand)command;
                    Assert.True(button.CanExecute(null));
                    var gate = fixture.Transport.LibraryGate = new Gate(captureBefore: true);
                    button.Execute(null);
                    await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    var pending = shell.Get<Task>(command, "ExecutionTask");
                    Assert.False(button.CanExecute(null));
                    shell.Set(vm, "SelectingItems", true);
                    gate.Release.TrySetResult();
                    await pending;
                    Assert.Equal(0, plays.Count);
                    shell.Set(vm, "SelectingItems", false);
                    Assert.True(button.CanExecute(null));
                    button.Execute(null);
                    await shell.Get<Task>(command, "ExecutionTask");
                    var (item, queue) = plays.Single();
                    Assert.True(ReferenceEquals(queue[0], item));
                    Assert.Equal(-1, queue.CurrentIndex);
                    Assert.Equal(rows.Count, queue.Count);
                    var expected = rows.Select(row => row.Id).ToArray();
                    Assert.True(expected.Order().SequenceEqual(queue.Select(row => row.Id).Order()));
                    if (!shuffle) Assert.True(expected.SequenceEqual(queue.Select(row => row.Id)));
                    Assert.True(CardObjects(vm).SequenceEqual(original));
                    Assert.True(fixture.Transport.LibraryReads.Select(read => read.Start).SequenceEqual([0, Page, Page]));
                }
                finally { ((IDisposable)vm).Dispose(); }
            });
        Case("继续观看夹具释放后收回本轮图片目录", async () =>
        {
            string output;
            using (var fixture = new Fixture(shell, 1))
            {
                await fixture.Load();
                output = fixture.OutputDirectory;
                Assert.True(Directory.Exists(Path.Combine(output, "images")));
            }
            Assert.False(Directory.Exists(output), "继续观看夹具未收回本轮目录");
        });
        TestHarness.Test("继续观看调度被打断时，外层仍收回未释放的目录", () =>
        {
            Fixture? fixture = null;
            var expected = new InvalidOperationException("模拟回调中断");
            try
            {
                var error = Assert.Catch<InvalidOperationException>(() => SingleThread.Run(() =>
                {
                    fixture = new Fixture(shell, 1);
                    Assert.True(Directory.Exists(fixture.OutputDirectory));
                    SynchronizationContext.Current!.Post(_ => throw expected, null);
                    return new TaskCompletionSource().Task;
                }));
                Assert.True(ReferenceEquals(expected, error));
                Assert.False(Directory.Exists(fixture!.OutputDirectory), fixture.OutputDirectory);
            }
            finally { fixture?.Dispose(); }
        });
        Case("批量删除：页面释放后的成功回执仍保留删除事实", async () =>
        {
            using var fixture = new Fixture(shell, 25);
            foreach (var item in fixture.Transport.Rows["a"]) item.Type = EmbyItemType.Movie;
            var vm = fixture.CreateLibraryView();
            await (Task)shell.Invoke(vm, "LoadAsync", true)!;
            var cards = CardObjects(vm).ToArray();
            var deleted = shell.Get<EmbyItem>(cards[0], "Item");
            ((IDisposable)vm).Dispose();
            shell.Invoke(vm, "ConfirmBatchDeletion", deleted);
            var remembered = (RemovedMedia)vm.GetType().GetField("_removed", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
            Assert.True(remembered.Hides(deleted));
            Assert.Equal(1, remembered.Count);
            shell.Invoke(vm, "ConfirmBatchDeletion", deleted);
            Assert.Equal(1, remembered.Count, "迟到回执不能重复记录删除事实");
        });
        Case("批量删除：深窗保留锚点前缀，继续分页不跳过条目", async () =>
        {
            using var fixture = new Fixture(shell, 180);
            foreach (var item in fixture.Transport.Rows["a"]) item.Type = EmbyItemType.Movie;
            var vm = fixture.CreateLibraryView();
            try
            {
                await (Task)shell.Invoke(vm, "LoadAsync", true)!;
                await (Task)shell.Invoke(vm, "LoadWindowAtAsync", 80)!;
                Assert.True(shell.Get<int>(vm, "WindowStart") > 0);
                var cards = CardObjects(vm).ToArray();
                var deleted = shell.Get<EmbyItem>(cards[0], "Item");
                var anchor = shell.Get<EmbyItem>(cards[2], "Item").IdentityKey;
                var query = shell.Get<CancellationToken>(vm, "QueryToken");
                var removed = await (Task<bool>)shell.Invoke(vm, "RemoveBatchAsync", new[] { deleted }, query)!;
                Assert.True(removed);
                Assert.Equal(0, shell.Get<int>(vm, "WindowStart"));
                var remaining = CardObjects(vm).Select(card => shell.Get<EmbyItem>(card, "Item")).ToArray();
                Assert.True(remaining.Any(item => item.IdentityKey == anchor), "删除后的前缀必须包含原视口锚点");
                Assert.False(remaining.Any(item => item.IdentityKey == deleted.IdentityKey));
                var reads = fixture.Transport.LibraryReads.ToArray();
                var next = reads[^1].Start + Math.Min(reads[^1].Limit, 180 - reads[^1].Start);
                await (Task)shell.Invoke(vm, "LoadAsync", false)!;
                Assert.Equal(next, fixture.Transport.LibraryReads.Last().Start);
                remaining = CardObjects(vm).Select(card => shell.Get<EmbyItem>(card, "Item")).ToArray();
                Assert.Equal(remaining.Length, remaining.Select(item => item.IdentityKey).Distinct().Count());
                Assert.True(remaining.Any(item => item.Id == "a-" + next), "下一页不能跳过刷新前缀后的第一个条目");
            }
            finally { ((IDisposable)vm).Dispose(); }
        });
        Case("批量删除：刷新失败仍摘卡，重试保留查询和原始分页账", async () =>
        {
            using var fixture = new Fixture(shell, 180);
            foreach (var item in fixture.Transport.Rows["a"]) item.Type = EmbyItemType.Movie;
            var vm = fixture.CreateLibraryView();
            try
            {
                await (Task)shell.Invoke(vm, "LoadAsync", true)!;
                await (Task)shell.Invoke(vm, "LoadWindowAtAsync", 80)!;
                var cards = CardObjects(vm).ToArray();
                var deleted = shell.Get<EmbyItem>(cards[0], "Item");
                var query = shell.Get<CancellationToken>(vm, "QueryToken");
                fixture.Transport.LibraryFailure = System.Net.HttpStatusCode.ServiceUnavailable;
                Assert.False(await (Task<bool>)shell.Invoke(vm, "RemoveBatchAsync", new[] { deleted }, query)!);
                Assert.Equal(query, shell.Get<CancellationToken>(vm, "QueryToken"));
                Assert.False(CardObjects(vm).Any(card => shell.Get<EmbyItem>(card, "Item").IdentityKey == deleted.IdentityKey));
                fixture.Transport.LibraryFailure = null;
                Assert.True(await (Task<bool>)shell.Invoke(vm, "RemoveBatchAsync", new[] { deleted }, query)!);
                Assert.Equal(0, shell.Get<int>(vm, "WindowStart"));
                var reads = fixture.Transport.LibraryReads.ToArray();
                var next = reads[^1].Start + Math.Min(reads[^1].Limit, 180 - reads[^1].Start);
                await (Task)shell.Invoke(vm, "LoadAsync", false)!;
                Assert.Equal(next, fixture.Transport.LibraryReads.Last().Start);
                Assert.False(CardObjects(vm).Any(card => shell.Get<EmbyItem>(card, "Item").IdentityKey == deleted.IdentityKey));
            }
            finally { ((IDisposable)vm).Dispose(); }
        });
        Case("合集多选：确认移除只调整成员和分页，其他来源与离页拒绝", async () =>
        {
            using var fixture = new Fixture(shell, Page + 5, secondSource: true);
            var vm = fixture.CreateLibraryView(collectionType: null, parentType: EmbyItemType.BoxSet);
            try
            {
                await (Task)shell.Invoke(vm, "LoadAsync", true)!;
                shell.Invoke(vm, "PrepareCollectionMembers");
                var cards = CardObjects(vm).ToArray();
                shell.Set(vm, "SelectingItems", true);
                Assert.Equal("Collapsed", shell.Get<object>(vm, "DirectPlayVisibility").ToString());
                Assert.Equal("Collapsed", shell.Get<object>(vm, "PlayRandomVisibility").ToString());
                await (Task)shell.Invoke(vm, "PlayAllAsync")!;
                await (Task)shell.Invoke(vm, "PlayRandomAsync")!;
                shell.Set(vm, "SelectingItems", false);
                var query = shell.Get<CancellationToken>(vm, "QueryToken");
                var gate = new Gate(captureBefore: true);
                fixture.Transport.LibraryGate = gate;
                var next = (Task)shell.Invoke(vm, "LoadAsync", false)!;
                await gate.Entered.Task;
                Assert.False(shell.Get<bool>(vm, "IsReady"));
                shell.Invoke(vm, "ForgetCollectionMember", cards[0], query);
                gate.Release.TrySetResult();
                await next;
                Assert.True(shell.Get<bool>(vm, "IsReady"));
                shell.Invoke(vm, "ForgetCollectionMember", cards[1], query);
                Assert.Equal(cards.Length - 2, CardObjects(vm).Count);
                Assert.True(shell.Get<bool>(vm, "HasMore"));
                Assert.False(CardObjects(vm).Contains(cards[0]));
                var count = CardObjects(vm).Count;
                shell.Invoke(vm, "Cancel");
                shell.Invoke(vm, "ForgetCollectionMember", cards[2], query);
                Assert.Equal(count, CardObjects(vm).Count);
            }
            finally { ((IDisposable)vm).Dispose(); }
        });
        Case("合集页：真实VM只给当前账号当前成员生成关系，离页和下钻立即失效", async () =>
        {
            using var fixture = new Fixture(shell, 3, secondSource: true);
            var vm = fixture.CreateLibraryView(collectionType: null, parentType: EmbyItemType.BoxSet);
            try
            {
                await (Task)shell.Invoke(vm, "LoadAsync", true)!;
                shell.Invoke(vm, "PrepareCollectionMembers");
                var cards = CardObjects(vm);
                Assert.Equal(3, cards.Count);
                foreach (var card in cards)
                {
                    var membership = shell.Get<CollectionMembership>(card, "CollectionMembership");
                    Assert.Equal("library", membership.CollectionId);
                    Assert.True(membership.Matches(shell.Get<EmbyItem>(card, "Item")));
                }
                fixture.SelectDefault("b");
                shell.Invoke(vm, "PrepareCollectionMembers");
                Assert.True(cards.All(card => shell.Get<CollectionMembership>(card, "CollectionMembership").Source.Key == fixture.Source("a").Key),
                    "切默认账号不能改变页面来源");
                var captured = shell.Get<CollectionMembership>(cards[0], "CollectionMembership");
                shell.Invoke(vm, "Cancel");
                Assert.False(captured.Matches(shell.Get<EmbyItem>(cards[0], "Item")));
                shell.Invoke(vm, "PrepareCollectionMembers");
                Assert.True(cards.All(card => shell.Get<object?>(card, "CollectionMembership") is null));
            }
            finally { ((IDisposable)vm).Dispose(); }

            var folder = fixture.CreateLibraryView(collectionType: null, parentType: EmbyItemType.Folder);
            try
            {
                await (Task)shell.Invoke(folder, "LoadAsync", true)!;
                shell.Invoke(folder, "PrepareCollectionMembers");
                Assert.True(CardObjects(folder).All(card => shell.Get<object?>(card, "CollectionMembership") is null),
                    "下钻到媒体文件夹不能继承上层合集关系");
            }
            finally { ((IDisposable)folder).Dispose(); }
        });

        Case("首页继续观看文案：真实货架 Fill、换集与重新填充保持各自格式", async () =>
        {
            using var fixture = new Fixture(shell, 1);
            await fixture.Load();
            var home = fixture.CreateHome(fixture.Cards[0]);
            var shelf = ((System.Collections.IEnumerable)shell.Get<object>(home, "Shelves")).Cast<object>().Single();
            try
            {
                var first = Item("caption-first");
                first.Name = "父亲";
                first.SeriesName = "死亡笔记";
                first.IndexNumber = 29;
                Fill([first], HomeResumeText.Subtitle, HomeResumeText.Title);
                var card = ((System.Collections.IEnumerable)shell.Get<object>(shelf, "Cards")).Cast<object>().Single();
                Assert.Equal("死亡笔记", shell.Get<string>(card, "Title"));
                Assert.Equal("S01E29 - 父亲", shell.Get<string>(card, "Subtitle"));

                var next = Item("caption-next", resumable: false);
                next.Name = "正义";
                next.SeriesName = "死亡笔记";
                next.IndexNumber = 30;
                var replacement = shell.Invoke(shelf, "NewCard", next)!;
                Assert.Equal("死亡笔记", shell.Get<string>(replacement, "Title"));
                Assert.Equal("S01E30 - 正义", shell.Get<string>(replacement, "Subtitle"));

                // Reusing the shelf for ordinary cards must not retain the resume selectors.
                Fill([next], null, null);
                replacement = shell.Invoke(shelf, "NewCard", next)!;
                Assert.Equal("正义", shell.Get<string>(replacement, "Title"));
                Assert.Equal(next.CardSubtitle, shell.Get<string>(replacement, "Subtitle"));

                Fill([first], HomeResumeText.Subtitle, HomeResumeText.Title);
                shell.Invoke(shelf, "Clear");
                replacement = shell.Invoke(shelf, "NewCard", next)!;
                Assert.Equal("正义", shell.Get<string>(replacement, "Title"));
                Assert.Equal(next.CardSubtitle, shell.Get<string>(replacement, "Subtitle"));
            }
            finally { ((IDisposable)home).Dispose(); }

            void Fill(IEnumerable<EmbyItem> items, Func<EmbyItem, string?>? subtitle, Func<EmbyItem, string?>? title) =>
                shelf.GetType().GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
                    .Single(method => method.Name == "Fill" && method.GetParameters().Length == 3)
                    .Invoke(shelf, [items, subtitle, title]);
        });

        Case("搜索分组：真实 VM 按类型分组、空组不占位、单集用 16:9 且带区分框", async () =>
        {
            using var fixture = new Fixture(shell, 3);
            fixture.Transport.Rows["a"] =
            [
                new EmbyItem { Id = "search-show", Name = "搜索剧集", Type = EmbyItemType.Series },
                new EmbyItem { Id = "search-movie", Name = "搜索电影", Type = EmbyItemType.Movie },
                new EmbyItem { Id = "search-ep-1", Name = "搜索单集 1", Type = EmbyItemType.Episode, SeriesId = "search-show", IndexNumber = 1 },
                new EmbyItem { Id = "search-ep-2", Name = "搜索单集 2", Type = EmbyItemType.Episode, SeriesId = "search-show", IndexNumber = 2 }
            ];
            var vm = fixture.CreateSearchView();
            try
            {
                await (Task)shell.Invoke(vm, "SearchAsync", "搜索", false)!;
                var groups = ((System.Collections.IEnumerable)shell.Get<object>(vm, "SearchGroups")).Cast<object>().ToArray();
                Assert.True(groups.Select(group => shell.Get<string>(group, "Title"))
                    .SequenceEqual(["节目", "影片", "单集"]), "搜索分组标题或次序不对");
                Assert.True(groups.Select(group => ((System.Collections.IEnumerable)shell.Get<object>(group, "Cards"))
                        .Cast<object>().Count()).SequenceEqual([1, 1, 2]), "搜索分组条数不对");

                var cards = ((System.Collections.IEnumerable)shell.Get<object>(vm, "Cards")).Cast<object>().ToArray();
                foreach (var group in groups)
                    Assert.True(((System.Collections.IEnumerable)shell.Get<object>(group, "Cards")).Cast<object>()
                        .All(cards.Contains), "分组里的卡片不是同一批对象");

                var episode = cards.First(card => shell.Get<EmbyItem>(card, "Item").Type == EmbyItemType.Episode);
                Assert.True(shell.Get<bool>(episode, "EpisodeFrame"), "单集卡没有走区分框线");
                var width = shell.Get<double>(episode, "CardWidth");
                var height = shell.Get<double>(episode, "PosterHeight");
                Assert.Equal(Math.Round(width * 9.0 / 16.0), height, "单集封面不是 16:9");

                // 删掉唯一的电影：影片组要跟着从清单里消失，而不是留一个没有卡片的标题。
                var movie = cards.Single(card => shell.Get<EmbyItem>(card, "Item").Type == EmbyItemType.Movie);
                fixture.Transport.Rows["a"].RemoveAll(item => item.Id == "search-movie");
                var removed = await (Task<bool>)shell.Invoke(vm, "RemoveAsync", movie,
                    shell.Get<CancellationToken>(vm, "QueryToken"), true)!;
                Assert.True(removed, "搜索页删除电影失败");
                groups = ((System.Collections.IEnumerable)shell.Get<object>(vm, "SearchGroups")).Cast<object>().ToArray();
                Assert.True(groups.Select(group => shell.Get<string>(group, "Title")).SequenceEqual(["节目", "单集"]),
                    "删除后空的影片组仍占着位置");
            }
            finally
            {
                ((IDisposable)vm).Dispose();
            }
        });

        Case("最近搜索：只有实际展示的空搜索页加载海报", async () =>
        {
            using var fixture = new Fixture(shell, 2, beforeAttach: seeded =>
            {
                seeded.Transport.RecentPosterRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var key = BrowsingPreferences.IdentityKey(seeded.Source("a").Connection);
                seeded.Settings.Settings.Ui.RecentSearches[key] =
                [
                    new RecentSearchEntry
                    {
                        Term = "旧搜索",
                        ItemId = "a-0",
                        Name = "旧搜索条目",
                        Type = "Movie",
                        PrimaryImageTag = "poster"
                    }
                ];
            });

            Assert.Equal(0, Fixture.RecentSearchCount(fixture.Vm, shell), "普通媒体库 Attach 不能构造隐藏的最近搜索行");
            var normal = fixture.CreateNormalView();
            try
            {
                Assert.Equal(0, Fixture.RecentSearchCount(normal, shell), "重新进入普通媒体库仍不能构造最近搜索行");
                await Task.Delay(120);
                Assert.Equal(0, fixture.RequestCount, "普通媒体库不能为隐藏的最近搜索请求海报");
            }
            finally { ((IDisposable)normal).Dispose(); }

            var withTerm = fixture.CreateSearchView("有词");
            try
            {
                Assert.Equal(0, Fixture.RecentSearchCount(withTerm, shell), "有词搜索页不能加载隐藏的最近搜索");
            }
            finally { ((IDisposable)withTerm).Dispose(); }

            // Attach 就会发起异步海报读取，先取样再构造页面；线程池可能在 Attach 返回前已进入 HTTP。
            var beforeSearch = fixture.RequestCount;
            var empty = fixture.CreateSearchView("");
            try
            {
                Assert.True(Fixture.RecentSearchCount(empty, shell) > 0, "空搜索页要加载最近搜索");
                var poster = await fixture.Transport.RecentPosterRequested!.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Assert.Equal("/emby/Items/a-0/Images/Primary", poster.AbsolutePath);
                Assert.True(fixture.RequestCount > beforeSearch, "空搜索页要为最近搜索请求海报");
            }
            finally { ((IDisposable)empty).Dispose(); }

            var gated = fixture.CreateSearchView("有词");
            try
            {
                var before = fixture.RequestCount;
                shell.Invoke(gated, "SetEmbySourceActive", false);
                await (Task)shell.Invoke(gated, "SearchAsync", "", false)!;
                Assert.Equal(0, Fixture.RecentSearchCount(gated, shell), "非媒体库来源不能加载最近搜索");
                await Task.Delay(120);
                Assert.Equal(before, fixture.RequestCount, "非媒体库来源不能请求最近搜索海报");

                shell.Invoke(gated, "SetEmbySourceActive", true);
                var loaded = Fixture.RecentSearchCount(gated, shell);
                Assert.True(loaded > 0, "切回媒体库来源后要恢复最近搜索");
                shell.Invoke(gated, "SetEmbySourceActive", true);
                Assert.Equal(loaded, Fixture.RecentSearchCount(gated, shell), "重复按需加载不能重复构造最近搜索");
            }
            finally { ((IDisposable)gated).Dispose(); }
        });

        foreach (var playedAgain in new[] { false, true })
            Case($"主页已看回填：同屏副本改未看{(playedAgain ? "再已看" : "")}后只应用最新NextUp", async () =>
            {
                using var fixture = new Fixture(shell, 21);
                await fixture.Load();
                var card = fixture.Cards[0];
                var home = fixture.CreateHome(card);
                try
                {
                    fixture.ConfirmWatched(card, true);
                    var oldGate = fixture.Transport.HoldNext();
                    fixture.SetNext(card, "stale-next");
                    var old = fixture.HomeWatch(home, card);
                    await oldGate.Entered.Task;
                    var duplicate = fixture.NewCopy(card);
                    fixture.ConfirmWatched(duplicate, false);
                    Task? newer = null;
                    Gate? newGate = null;
                    if (playedAgain)
                    {
                        fixture.ConfirmWatched(duplicate, true);
                        fixture.SetNext(card, "current-next");
                        newGate = fixture.Transport.HoldNext();
                        newer = fixture.HomeWatch(home, duplicate);
                        await newGate.Entered.Task;
                    }
                    oldGate.Release.TrySetResult();
                    await old;
                    Assert.True(fixture.HomeIds(home).Contains("a-0"));
                    Assert.False(fixture.HomeIds(home).Contains("stale-next"));
                    if (newer is not null)
                    {
                        newGate!.Release.TrySetResult();
                        await newer;
                        Assert.True(fixture.HomeIds(home).SequenceEqual(new[] { "current-next" }));
                    }
                }
                finally { ((IDisposable)home).Dispose(); }
            });

        foreach (var playedAgain in new[] { false, true })
            Case($"已看回填：NextUp挂起时改未看{(playedAgain ? "再已看" : "")}，旧结果不撤换原卡", async () =>
            {
                using var fixture = new Fixture(shell, 21);
                await fixture.Load();
                var card = fixture.Cards[0];
                var gate = fixture.Transport.HoldNext();
                var marked = fixture.Watch("a-0", "stale-next");
                await gate.Entered.Task;
                fixture.ConfirmWatched(card, false);
                if (playedAgain) fixture.ConfirmWatched(card, true);
                gate.Release.TrySetResult();
                await marked;
                Assert.True(fixture.Cards.Contains(card));
                Assert.False(fixture.Ids().Contains("stale-next"));
                Assert.Equal(playedAgain, fixture.Read<EmbyItem>(card, "Item").UserData!.Played);
            });

        Case("续播刷新：首屏在飞时再次刷新只接收新页面，下一页从新游标开始", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1);
            var firstGate = fixture.Transport.HoldResume(captureBefore: true);
            var first = fixture.Load();
            await firstGate.Entered.Task;
            Assert.True(fixture.HasMore);
            fixture.Transport.Rows["a"].RemoveAt(0);
            fixture.Transport.Rows["a"].Add(Item("fresh-tail"));
            var nextGate = fixture.Transport.HoldResume(captureBefore: true);
            var next = fixture.Load();
            await nextGate.Entered.Task;
            nextGate.Release.TrySetResult();
            await next;
            firstGate.Release.TrySetResult();
            await first;
            Assert.Equal("a-1", fixture.Ids()[0]);
            Assert.True(fixture.HasMore);
            Assert.Equal(Page, fixture.CursorConsumed);
            await fixture.Load(reset: false);
            Assert.Equal($"a:0,a:0,a:{Page}", fixture.Transport.Asked());
            Assert.Equal("fresh-tail", fixture.Ids()[^1]);
            Assert.False(fixture.HasMore);
        });

        Case("R-013 刚好两整页，按服务器原顺序读完且不再发空请求", async () =>
        {
            using var fixture = new Fixture(shell, 2 * Page);
            await fixture.Load();
            Assert.True(fixture.HasMore);
            Assert.Equal(Page, fixture.CursorConsumed);
            await fixture.Load(reset: false);
            Assert.False(fixture.HasMore);
            await fixture.Load(reset: false);
            Assert.Equal($"a:0,a:{Page}", fixture.Transport.Asked());
            Assert.True(fixture.Ids().SequenceEqual(Enumerable.Range(0, 2 * Page).Select(index => $"a-{index}")));
        });
        Case("R-013 首页仍使用 Resume 路由，首块后仍有一项待加载", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1);
            await fixture.Load();
            Assert.Equal(Page, fixture.Cards.Count);
            Assert.True(fixture.HasMore);
            Assert.Equal($"共 {Page + 1} 项", fixture.TotalLabel);
            Assert.Equal("a:0", fixture.Transport.Asked());
        });
        Case("R-013 补入无续播下一集后，按已消费量回退一项读取原未读尾项", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1);
            await fixture.Load();
            await fixture.Watch("a-0", "synthetic-1");
            Assert.Equal(Page, fixture.Cards.Count);
            Assert.Equal($"共 {Page} 项", fixture.TotalLabel);
            Assert.True(fixture.HasMore);
            await fixture.Load(reset: false);
            Assert.True(fixture.Ids().Contains($"a-{Page}"));
            Assert.True(fixture.Ids().Contains("synthetic-1"));
            Assert.Equal($"a:0,a:{Page - 1}", fixture.Transport.Asked());
            Assert.False(fixture.HasMore);
        });
        Case("R-013 已读完的整页补下一集，不伪造服务器总数或多读", async () =>
        {
            using var fixture = new Fixture(shell, Page);
            await fixture.Load();
            await fixture.Watch("a-0", "synthetic-1");
            Assert.Equal(Page, fixture.Cards.Count);
            Assert.Equal($"共 {Page - 1} 项", fixture.TotalLabel);
            Assert.False(fixture.HasMore);
            await fixture.Load(reset: false);
            Assert.Equal("a:0", fixture.Transport.Asked());
        });
        foreach (var kind in new[] { "movie", "no-next", "existing-next" })
            Case($"R-013 {kind} 撤格后原未读尾项仍可读取", async () =>
            {
                using var fixture = new Fixture(shell, Page + 1);
                if (kind == "movie") fixture.Transport.Rows["a"][0].Type = EmbyItemType.Movie;
                await fixture.Load();
                await fixture.Watch("a-0", kind == "existing-next" ? "a-1" : null);
                Assert.Equal(Page - 1, fixture.Cards.Count);
                Assert.Equal($"共 {Page} 项", fixture.TotalLabel);
                await fixture.Load(reset: false);
                Assert.True(fixture.Ids().Contains($"a-{Page}"));
                Assert.Equal($"a:0,a:{Page - 1}", fixture.Transport.Asked());
                Assert.Equal(Page, fixture.Ids().Distinct(StringComparer.Ordinal).Count());
            });
        Case("R-013 合成下一集再次已看，不再次回退服务器游标", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1);
            await fixture.Load();
            await fixture.Watch("a-0", "synthetic-1");
            await fixture.Watch("synthetic-1", "synthetic-2");
            Assert.Equal($"共 {Page} 项", fixture.TotalLabel);
            await fixture.Load(reset: false);
            Assert.True(fixture.Ids().Contains($"a-{Page}"));
            Assert.True(fixture.Ids().Contains("synthetic-2"));
            Assert.Equal($"a:0,a:{Page - 1}", fixture.Transport.Asked());
        });
        Case("R-013 已存在的原始下一集再次已看，只回退各自原记录", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1);
            await fixture.Load();
            await fixture.Watch("a-0", "a-1");
            await fixture.Watch("a-1", "synthetic-2");
            Assert.Equal($"共 {Page - 1} 项", fixture.TotalLabel);
            await fixture.Load(reset: false);
            Assert.True(fixture.Ids().Contains($"a-{Page}"));
            Assert.Equal($"a:0,a:{Page - 2}", fixture.Transport.Asked());
        });
        foreach (var captureBefore in new[] { true, false })
            Case($"R-013 追加在飞时已看，拒绝{(captureBefore ? "旧快照" : "移位空页")}并按回退后的游标重读", async () =>
            {
                using var fixture = new Fixture(shell, Page + 1);
                await fixture.Load();
                var gate = fixture.Transport.HoldResume(captureBefore);
                var append = fixture.Load(reset: false);
                await gate.Entered.Task;
                await fixture.Watch("a-0", "synthetic-1");
                gate.Release.TrySetResult();
                await append;
                Assert.False(fixture.Ids().Contains($"a-{Page}"), "作废页不得发布任何条目");
                Assert.True(fixture.HasMore, "作废空页不能耗尽有效游标");
                Assert.False(fixture.Get<bool>("Busy"));
                await fixture.Load(reset: false);
                Assert.True(fixture.Ids().Contains($"a-{Page}"));
                Assert.Equal($"a:0,a:{Page},a:{Page - 1}", fixture.Transport.Asked());
            });
        Case("R-013 HTTP已完成但UI尚未发布时已看，不消费排队的旧分页", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1);
            await fixture.Load();
            var gate = fixture.Transport.HoldResume(captureBefore: true);
            var append = fixture.Load(reset: false);
            await gate.Entered.Task;
            gate.Release.TrySetResult();
            // 暂留在同一调度回调内：网络线程可以完成，VM发布回调只能排队，不能先执行。
            SingleThread.RunOnePost();
            SingleThread.WaitForPosts(1);
            Assert.Equal(Page, fixture.CursorConsumed, "未发布旧页不能提前消费游标");
            await fixture.Watch("a-0", "synthetic-1");
            await append;
            Assert.False(fixture.Ids().Contains($"a-{Page}"));
            Assert.True(fixture.HasMore, "未发布旧页不能提前消费游标");
            await fixture.Load(reset: false);
            Assert.True(fixture.Ids().Contains($"a-{Page}"));
            Assert.Equal($"a:0,a:{Page},a:{Page - 1}", fixture.Transport.Asked());
        });
        Case("R-013 下一集补读挂起期间，续播分页已经回退一项", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1);
            await fixture.Load();
            var gate = fixture.Transport.HoldNext();
            var marked = fixture.Watch("a-0", "synthetic-1");
            await gate.Entered.Task;
            await fixture.Load(reset: false);
            Assert.Equal($"a:0,a:{Page - 1}", fixture.Transport.Asked());
            Assert.True(fixture.Ids().Contains($"a-{Page}"));
            gate.Release.TrySetResult();
            await marked;
            Assert.True(fixture.Ids().Contains("synthetic-1"));
            Assert.Equal($"共 {Page} 项", fixture.TotalLabel);
        });
        Case("R-013 下一集与在飞分页尾项相同，不插重复卡也不重复扣总数", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1);
            await fixture.Load();
            var gate = fixture.Transport.HoldNext();
            var marked = fixture.Watch("a-0", $"a-{Page}");
            await gate.Entered.Task;
            await fixture.Load(reset: false);
            gate.Release.TrySetResult();
            await marked;
            Assert.Equal(1, fixture.Ids().Count(id => id == $"a-{Page}"));
            Assert.Equal(Page, fixture.Cards.Count);
            Assert.Equal($"共 {Page} 项", fixture.TotalLabel);
            Assert.False(fixture.HasMore);
        });
        Case("R-013 合成下一集后来进入服务器续播页，消费记录但不重复显示", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1);
            await fixture.Load();
            await fixture.Watch("a-0", "synthetic-1");
            fixture.Transport.Rows["a"].Add(Item("synthetic-1"));
            await fixture.Load(reset: false);
            Assert.Equal(1, fixture.Ids().Count(id => id == "synthetic-1"));
            Assert.Equal($"共 {Page + 1} 项", fixture.TotalLabel);
            Assert.False(fixture.HasMore);
            await fixture.Watch("synthetic-1", "synthetic-2");
            Assert.Equal($"共 {Page} 项", fixture.TotalLabel);
            Assert.False(fixture.HasMore);
        });
        Case("R-013 删除原始续播卡回退游标，删除合成槽不回退", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1);
            await fixture.Load();
            await fixture.Watch("a-0", "synthetic-1");
            await fixture.Remove("synthetic-1");
            Assert.Equal($"共 {Page} 项", fixture.TotalLabel);
            await fixture.Remove("a-1");
            Assert.Equal($"共 {Page - 1} 项", fixture.TotalLabel);
            await fixture.Load(reset: false);
            Assert.True(fixture.Ids().Contains($"a-{Page}"));
            Assert.Equal($"a:0,a:{Page - 2}", fixture.Transport.Asked());
            Assert.False(fixture.HasMore);
        });
        Case("R-013 删除原始卡取消旧分页，迟到页不消费新偏移", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1);
            await fixture.Load();
            var gate = fixture.Transport.HoldResume(captureBefore: true);
            var append = fixture.Load(reset: false);
            await gate.Entered.Task;
            await fixture.Remove("a-0");
            gate.Release.TrySetResult();
            await append;
            Assert.False(fixture.Ids().Contains($"a-{Page}"));
            await fixture.Load(reset: false);
            Assert.True(fixture.Ids().Contains($"a-{Page}"));
            Assert.Equal($"a:0,a:{Page},a:{Page - 1}", fixture.Transport.Asked());
        });
        Case("R-013 单来源读取失败保留失败提示，刷新能重新读取", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1);
            fixture.Transport.FailNextResume = true;
            await fixture.Load();
            Assert.True(fixture.Get<bool>("NoticeOpen"));
            Assert.False(fixture.Get<bool>("Busy"));
            Assert.True(fixture.HasMore, "读取失败不得当作已读空页");
            await fixture.Load();
            Assert.Equal(Page, fixture.Cards.Count);
            Assert.True(fixture.HasMore);
            Assert.Equal("a:0,a:0", fixture.Transport.Asked());
        });
        Case("库页加载失败出现重试，重试成功后收起", async () =>
        {
            using var fixture = new Fixture(shell, 3);
            fixture.Transport.FailNextResume = true;
            await fixture.Load();
            Assert.Equal("加载失败", fixture.TotalLabel);
            Assert.Equal("Visible", fixture.Retry);
            await fixture.Load();
            Assert.Equal("Collapsed", fixture.Retry);
            Assert.True(fixture.Cards.Count > 0);
        });
        Case("R-013 刷新重建服务器消费账，不把旧合成槽当原始记录", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1);
            await fixture.Load();
            await fixture.Watch("a-0", "synthetic-1");
            await fixture.Load();
            Assert.False(fixture.Ids().Contains("synthetic-1"));
            Assert.True(fixture.Ids().Contains($"a-{Page}"));
            Assert.Equal($"共 {Page} 项", fixture.TotalLabel);
            Assert.False(fixture.HasMore);
            Assert.Equal("a:0,a:0", fixture.Transport.Asked());
        });
        Case("R-013 刷新取代旧下一集补读，不把旧槽插入新查询", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1);
            await fixture.Load();
            var gate = fixture.Transport.HoldNext();
            var marked = fixture.Watch("a-0", "synthetic-1");
            await gate.Entered.Task;
            await fixture.Load();
            gate.Release.TrySetResult();
            await marked;
            Assert.False(fixture.Ids().Contains("synthetic-1"));
            Assert.True(fixture.Ids().Contains($"a-{Page}"));
            Assert.Equal($"共 {Page} 项", fixture.TotalLabel);
        });
        Case("R-013 离页取消后，迟到下一集不改变卡片", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1);
            await fixture.Load();
            var gate = fixture.Transport.HoldNext();
            var marked = fixture.Watch("a-0", "synthetic-1");
            await gate.Entered.Task;
            fixture.Invoke("Cancel");
            var before = fixture.Ids();
            gate.Release.TrySetResult();
            await marked;
            Assert.Equal(string.Join(',', before), string.Join(',', fixture.Ids()));
            Assert.False(fixture.Get<bool>("Busy"));
        });
        Case("R-013 来源撤销后不接受补读，不改用默认来源", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1, secondSource: true, aggregate: false);
            await fixture.Load();
            var gate = fixture.Transport.HoldNext();
            var marked = fixture.Watch("a-0", "synthetic-1");
            await gate.Entered.Task;
            fixture.Source("a").IdentityState.Lifetime.Cancel();
            fixture.SelectDefault("b");
            gate.Release.TrySetResult();
            await marked;
            Assert.False(fixture.Ids().Contains("synthetic-1"));
            Assert.Equal("a:0", fixture.Transport.Asked());
            Assert.False(fixture.HasMore && fixture.Get<bool>("Busy"));
        });
        Case("R-013 只换默认账号不撤销原来源，仍分页原账号", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1, secondSource: true, aggregate: false);
            await fixture.Load();
            fixture.SelectDefault("b");
            await fixture.Watch("a-0", "synthetic-1");
            await fixture.Load(reset: false);
            Assert.Equal($"a:0,a:{Page - 1}", fixture.Transport.Asked());
            Assert.True(fixture.Ids().Contains($"a-{Page}"));
            Assert.False(fixture.Ids().Any(id => id.StartsWith("b-", StringComparison.Ordinal)));
        });
        Case("R-013 多来源只回退原条目所属来源，合成槽不占任一游标", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1, secondSource: true, aggregate: true);
            await fixture.Load();
            await fixture.Watch("a-0", "synthetic-1");
            Assert.Equal($"共 {2 * Page + 1} 项", fixture.TotalLabel);
            await fixture.Load(reset: false);
            Assert.True(fixture.Ids().Contains($"a-{Page}"));
            Assert.True(fixture.Ids().Contains($"b-{Page}"));
            Assert.Equal($"a:0,b:0,a:{Page - 1},b:{Page}", fixture.Transport.Asked());
            Assert.False(fixture.HasMore);
        });
        Case("R-013 多来源追加取消不消费另一个来源的未发布页", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1, secondSource: true, aggregate: true);
            await fixture.Load();
            var gate = fixture.Transport.HoldResume(captureBefore: true);
            var append = fixture.Load(reset: false);
            await gate.Entered.Task;
            await fixture.Watch("a-0", "synthetic-1");
            gate.Release.TrySetResult();
            await append;
            Assert.False(fixture.Ids().Contains($"a-{Page}"));
            Assert.False(fixture.Ids().Contains($"b-{Page}"));
            await fixture.Load(reset: false);
            Assert.Equal($"a:0,b:0,a:{Page},b:{Page},a:{Page - 1},b:{Page}", fixture.Transport.Asked());
            Assert.True(fixture.Ids().Contains($"a-{Page}"));
            Assert.True(fixture.Ids().Contains($"b-{Page}"));
        });
        Case("R-013 补齐播放清单也按原始消费量请求，不执行播放命令", async () =>
        {
            using var fixture = new Fixture(shell, Page + 1);
            await fixture.Load();
            await fixture.Watch("a-0", "synthetic-1");
            var task = (Task)fixture.Invoke("PlayableItemsAsync")!;
            await task;
            var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
            var items = (List<EmbyItem>)result.GetType().GetField("Item1")!.GetValue(result)!;
            Assert.True(items.Any(item => item.Id == $"a-{Page}"));
            Assert.True(items.Any(item => item.Id == "synthetic-1"));
            Assert.Equal($"a:0,a:{Page - 1}", fixture.Transport.Asked());
            Assert.Equal(Page, fixture.Cards.Count, "只收集清单，不改变已显示页或游标");
            Assert.True(fixture.HasMore);
        });

        Case("Jellyfin 接下来看页：问 Shows/NextUp 分页列下一集，排序筛选随机与字母条收起", async () =>
        {
            const int total = 2 * Page + 5;
            using var fixture = new Fixture(shell, total, firstKind: MediaServerKind.Jellyfin,
                row: HomeLayout.HomeRowTarget.NextUp);
            fixture.Transport.NextUpRows["a"] = Enumerable.Range(0, total).Select(index => Item("next-" + index)).ToList();

            await fixture.Load();

            // 不再走通用查询「一集都没看过的剧集」：这一页与网页端 list.html?type=nextup 同源，逐集列下一集。
            Assert.True(fixture.Ids().SequenceEqual(Enumerable.Range(0, Page).Select(index => "next-" + index)),
                "第一页应为服务器给的下一集，而不是剧集清单");
            Assert.Equal($"共 {total} 项", fixture.TotalLabel);
            Assert.True(fixture.HasMore);
            Assert.Equal("a:0", string.Join(',', fixture.Transport.NextUpReads));

            // 网页端 nextup 页：排序、筛选、随机播放、字母条都不在；播放全部在。
            Assert.Equal("Collapsed", fixture.Visibility("SortFilterVisibility"));
            Assert.Equal("Collapsed", fixture.Visibility("FilterVisibility"));
            Assert.Equal("Collapsed", fixture.Visibility("PlayRandomVisibility"));
            Assert.Equal("Collapsed", fixture.Visibility("AlphaVisibility"));
            Assert.Equal("Visible", fixture.Visibility("DirectPlayVisibility"));

            await fixture.Load(reset: false);

            Assert.Equal(2 * Page, fixture.Cards.Count);
            Assert.True(fixture.HasMore);
            Assert.Equal($"a:0,a:{Page}", string.Join(',', fixture.Transport.NextUpReads));

            await fixture.Load(reset: false);

            Assert.Equal(total, fixture.Cards.Count, "第三页应补齐所有尾项");
            Assert.True(fixture.Ids().SequenceEqual(Enumerable.Range(0, total).Select(index => "next-" + index)));
            Assert.False(fixture.HasMore);
            Assert.Equal($"a:0,a:{Page},a:{2 * Page}", string.Join(',', fixture.Transport.NextUpReads));
        });

        Case("主页聚合模式：接下来看整排不排，也不向服务器请求", async () =>
        {
            using var fixture = new Fixture(shell, 3, firstKind: MediaServerKind.Jellyfin);
            fixture.Transport.NextUpRows["a"] = [Item("next-0")];
            fixture.Settings.Settings.AggregateMode = true;
            var home = fixture.CreateLoadingHome();
            try
            {
                await fixture.LoadHome(home);

                Assert.False(fixture.HomeShelfTitles(home).Contains("接下来看"), "聚合模式开着时不该排这一排");
                Assert.Equal(0, fixture.Transport.NextUpReads.Count);
                Assert.False(fixture.Transport.Requests.Any(path => path.EndsWith("/Shows/NextUp", StringComparison.Ordinal)),
                    "隐藏的行不联网：这一排收着就不该问 NextUp");
                Assert.True(fixture.HomeShelfTitles(home).Contains("继续观看"),
                    "别的排照常；实际：" + string.Join('、', fixture.HomeShelfTitles(home)));
            }
            finally { ((IDisposable)home).Dispose(); }
        });

        Case("主页接下来看角标：写服务器总数，不写 12 张预览", async () =>
        {
            using var fixture = new Fixture(shell, 3, firstKind: MediaServerKind.Jellyfin);
            fixture.Transport.NextUpRows["a"] = Enumerable.Range(0, 25).Select(index => Item("next-" + index)).ToList();
            var home = fixture.CreateLoadingHome();
            try
            {
                await fixture.LoadHome(home);

                var shelf = fixture.HomeShelf(home, "接下来看");
                Assert.Equal("25 项", fixture.Read<string>(shelf, "Note"));
                Assert.Equal(12, ((System.Collections.IEnumerable)fixture.Read<object>(shelf, "Cards")).Cast<object>().Count(),
                    "横排仍只摆预览张数");
                Assert.Equal("a:0", string.Join(',', fixture.Transport.NextUpReads));
            }
            finally { ((IDisposable)home).Dispose(); }
        });
        Case("主页接下来看：Jellyfin 照网页端关 resumable、带 365 天起点", async () =>
        {
            // 2026-11-28 用户报「接下来那一栏 Momoka 和网页端显示的不一致」：网页端把正在看的那一集
            // （继续观看里的 JoJos S6E4）从接下来里剔掉，Momoka 没发 EnableResumable，服务器默认 true，
            // 于是同一集同时占两栏；网页端这一排又是「剧名在上、SxxExx - 集名在下」，Momoka 原先反过来。
            // 这里走真实 HomeViewModel 的 LoadAsync，钉住首页那一趟请求和卡片文案。
            using var fixture = new Fixture(shell, 3, firstKind: MediaServerKind.Jellyfin);
            var next = Item("next-0");
            next.Name = "Blade.Runner";
            next.SeriesName = "Blade Runner 2099";
            fixture.Transport.NextUpRows["a"] = [next];
            var home = fixture.CreateLoadingHome();
            try
            {
                await fixture.LoadHome(home);

                var query = fixture.Transport.HomeNextUpQueries.Single();
                Assert.Contains("EnableResumable=false", query, "首页接下来不能收正在看的那一集");
                Assert.Contains("NextUpDateCutoff=", query, "网页端首页的 365 天起点也要带");
                Assert.Contains("Limit=12", query, "这一排仍只取预览张数");
                Assert.Contains("EnableTotalRecordCount=true", query, "角标仍要服务器总数");

                var card = ((System.Collections.IEnumerable)fixture.Read<object>(
                    fixture.HomeShelf(home, "接下来看"), "Cards")).Cast<object>().Single();
                Assert.Equal("Blade Runner 2099", fixture.Read<string>(card, "Title"),
                    "接下来看的标题应写剧名");
                Assert.Equal("S01E01 - Blade.Runner", fixture.Read<string>(card, "Subtitle"),
                    "第二行应是 SxxExx - 集名，与网页端一致");
            }
            finally { ((IDisposable)home).Dispose(); }
        });
        Case("媒体库暖缓存：同查询恢复不发请求，后台核对相同内容只读一页且保留卡片对象", async () =>
        {
            using var fixture = new Fixture(shell, 45);
            var store = new BrowseSnapshotStore();
            var first = fixture.CreateNormalView(store);
            try
            {
                await (Task)shell.Invoke(first, "LoadAsync", true)!;
                await (Task)shell.Invoke(first, "LoadAsync", false)!;
                await (Task)shell.Invoke(first, "LoadAsync", false)!;
                Assert.Equal(45, CardObjects(first).Count);
                Assert.Equal(1, store.LibraryKeys.Count, "读取成功后应写入一份快照");
            }
            finally { ((IDisposable)first).Dispose(); }

            var before = fixture.RequestCount;
            var second = fixture.CreateNormalView(store);
            try
            {
                using (var timing = new BrowseTimingCapture())
                {
                    Assert.True((bool)shell.Invoke(second, "RestoreSnapshot")!, "同一身份和查询应命中暖缓存");
                    timing.RequireSpan("library-restore", 45);
                    timing.RequireSpan("library-cards", 45);
                }
                Assert.Equal(45, CardObjects(second).Count);
                Assert.Equal(before, fixture.RequestCount, "暖恢复不能先发 GET");

                var kept = CardObjects(second);
                await (Task)shell.Invoke(second, "RevalidateAsync")!;
                Assert.Equal(before + 1, fixture.RequestCount, "首屏与总数相同只核对一页");
                Assert.True(kept.SequenceEqual(CardObjects(second)), "内容没变时不能换卡片对象");
            }
            finally { ((IDisposable)second).Dispose(); }
        });

        Case("媒体库暖缓存：服务器增删后局部更新并保留未变卡片", async () =>
        {
            using var fixture = new Fixture(shell, 45);
            var store = new BrowseSnapshotStore();
            var first = fixture.CreateNormalView(store);
            try
            {
                await (Task)shell.Invoke(first, "LoadAsync", true)!;
                await (Task)shell.Invoke(first, "LoadAsync", false)!;
                await (Task)shell.Invoke(first, "LoadAsync", false)!;
            }
            finally { ((IDisposable)first).Dispose(); }

            var second = fixture.CreateNormalView(store);
            try
            {
                Assert.True((bool)shell.Invoke(second, "RestoreSnapshot")!, "同一身份和查询应命中暖缓存");
                var kept = CardObjects(second).Single(card => IdOf(card) == "a-10");

                fixture.Transport.Rows["a"].Insert(0, Item("a-new"));
                await (Task)shell.Invoke(second, "RevalidateAsync")!;
                var updated = CardObjects(second);
                Assert.Equal(46, updated.Count, "新增一项后要把原来那段读全");
                Assert.Equal("a-new", IdOf(updated[0]));
                Assert.True(ReferenceEquals(kept, updated.Single(card => IdOf(card) == "a-10")),
                    "未变的卡片必须保留同一个对象");

                fixture.Transport.Rows["a"].RemoveAll(item => item.Id == "a-5");
                await (Task)shell.Invoke(second, "RevalidateAsync")!;
                updated = CardObjects(second);
                Assert.Equal(45, updated.Count, "删除一项后不能留着旧卡");
                Assert.True(updated.All(card => IdOf(card) != "a-5"), "已删除条目不能继续显示");
                Assert.True(ReferenceEquals(kept, updated.Single(card => IdOf(card) == "a-10")),
                    "删除别的条目不应重建仍在的卡片");

                var collection = shell.Get<INotifyCollectionChanged>(second, "Cards");
                var changes = new List<NotifyCollectionChangedAction>();
                collection.CollectionChanged += (_, args) => changes.Add(args.Action);
                var rows = fixture.Transport.Rows["a"];
                (rows[0], rows[1]) = (rows[1], rows[0]);
                await (Task)shell.Invoke(second, "RevalidateAsync")!;
                Assert.True(ReferenceEquals(collection, shell.Get<object>(second, "Cards")));
                Assert.True(ReferenceEquals(updated[1], CardObjects(second)[0]));
                Assert.True(changes.SequenceEqual([NotifyCollectionChangedAction.Move]),
                    "交换相邻两项只应通知一次原生 Move");
            }
            finally { ((IDisposable)second).Dispose(); }

            string IdOf(object card) => shell.Get<EmbyItem>(card, "Item").Id;
        });

        List<object> CardObjects(object vm) =>
            ((System.Collections.IEnumerable)shell.Get<object>(vm, "Cards")).Cast<object>().ToList();
    }

    private static void Case(string name, Func<Task> body) => TestHarness.Test(name, () => SingleThread.Run(body));

    internal sealed class ShellFixture
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly Type _viewModel;
        private readonly Type _request;
        private readonly Type _actions;
        public string Root { get; }

        public ShellFixture(string shellAssemblyPath, string sourceRoot)
        {
            Root = Path.GetFullPath(sourceRoot);
            var path = Path.GetFullPath(shellAssemblyPath);
            var releaseRoot = Path.Combine(Root, "src", "Momoka.Shell", "bin", "x64", "Release") + Path.DirectorySeparatorChar;
            if (!File.Exists(Path.Combine(Root, "Momoka.sln")) || !File.Exists(path)
                || !path.StartsWith(releaseRoot, StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(path) != "Momoka.dll")
                throw new InvalidOperationException("必须提供指定工作树当前 x64 Release Shell DLL");
            var directory = Path.GetDirectoryName(path)!;
            AssemblyLoadContext.Default.Resolving += (context, name) =>
            {
                var candidate = Path.Combine(directory, name.Name + ".dll");
                return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
            };
            var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
            _viewModel = assembly.GetType("Momoka.Shell.ViewModels.LibraryViewModel", throwOnError: true)!;
            _request = assembly.GetType("Momoka.Shell.Presentation.LibraryRequest", throwOnError: true)!;
            _actions = assembly.GetType("Momoka.Shell.Presentation.IShellActions", throwOnError: true)!;
        }

        public object Create(EmbySession session, EmbyImageStore images, ISettingsService settings, EmbySessionScope? source,
            bool favorites = false, HomeLayout.HomeRowTarget row = HomeLayout.HomeRowTarget.Resume,
            BrowseSnapshotStore? snapshots = null)
        {
            var vm = Activator.CreateInstance(_viewModel)!;
            var request = favorites
                ? _request.GetMethod("Favorites")!.Invoke(null, [new NoServices()])!
                : _request.GetMethod("ForRow")!.Invoke(null, [new NoServices(), row, source])!;
            if (favorites) _request.GetProperty("FavoriteAccountKey")!.SetValue(request, source?.Key);
            var actions = DispatchProxy.Create(_actions, typeof(LibraryResumeActionsProxy));
            if (snapshots is not null) Invoke(vm, "UseSnapshots", snapshots);
            Invoke(vm, "Attach", request, actions, settings, session, images, new ServerCapabilities(session), null);
            return vm;
        }

        public object CreateSearch(EmbySession session, EmbyImageStore images, ISettingsService settings,
            EmbySessionScope source, string term = "")
        {
            var vm = Activator.CreateInstance(_viewModel)!;
            var request = _request.GetMethod("Search")!.Invoke(null, [new NoServices(), term])!;
            var actions = DispatchProxy.Create(_actions, typeof(LibraryResumeActionsProxy));
            Invoke(vm, "Attach", request, actions, settings, session, images, new ServerCapabilities(session), null);
            return vm;
        }

        public object GenreRequest(EmbySessionScope source) =>
            _request.GetMethod("ForGenre")!.Invoke(null, [new NoServices(), "剧情", source])!;

        public object CreateLibrary(EmbySession session, EmbyImageStore images, ISettingsService settings,
            EmbySessionScope source, BrowseSnapshotStore? snapshots, object? savedRequest,
            string? collectionType, string? parentType, LibrarySection section)
        {
            var vm = Activator.CreateInstance(_viewModel)!;
            var request = savedRequest ?? Activator.CreateInstance(_request)!;
            if (savedRequest is null)
            {
                Set(request, "Services", new NoServices());
                Set(request, "Title", "匿名媒体库");
                Set(request, "Source", source);
                Set(request, "ParentId", "library");
                if (collectionType is not null) Set(request, "CollectionType", collectionType);
                if (parentType is not null) Set(request, "ParentType", parentType);
                Set(request, "Section", section);
            }
            if (snapshots is not null) Invoke(vm, "UseSnapshots", snapshots);
            var actions = DispatchProxy.Create(_actions, typeof(LibraryResumeActionsProxy));
            Invoke(vm, "Attach", request, actions, settings, session, images, new ServerCapabilities(session), null);
            return vm;
        }

        /// <summary>
        /// 同一个视图模型再接一个新请求 —— Frame 缓存 <c>LibraryPage</c> 后换目的地走的就是这条路：
        /// 页面和它的绑定都不重建，上一页的显隐只能靠 <c>Attach</c> 里的重算改过来。
        /// </summary>
        public void Reattach(object vm, EmbySession session, EmbyImageStore images, ISettingsService settings,
            EmbySessionScope? source, bool favorites = false, string? searchTerm = null)
        {
            var request = searchTerm is not null
                ? _request.GetMethod("Search")!.Invoke(null, [new NoServices(), searchTerm])!
                : favorites
                    ? _request.GetMethod("Favorites")!.Invoke(null, [new NoServices()])!
                    : _request.GetMethod("ForRow")!.Invoke(null, [new NoServices(), HomeLayout.HomeRowTarget.Resume, source])!;
            if (favorites && source is not null) _request.GetProperty("FavoriteAccountKey")!.SetValue(request, source.Key);
            var actions = DispatchProxy.Create(_actions, typeof(LibraryResumeActionsProxy));
            Invoke(vm, "Attach", request, actions, settings, session, images, new ServerCapabilities(session), null);
        }

        public object CreateLoadingHome(EmbySession session, EmbyImageStore images, ISettingsService settings,
            IReadOnlyList<EmbyItem> libraries, BrowseSnapshotStore? snapshots = null)
        {
            var type = _viewModel.Assembly.GetType("Momoka.Shell.ViewModels.HomeViewModel", true)!;
            var home = Activator.CreateInstance(type)!;
            // Install only in-memory dependencies: Attach would open the real-time transport.
            foreach (var (name, value) in new (string, object?)[]
            {
                ("_active", true), ("_session", session), ("_images", images), ("_settings", settings),
                ("_scope", session.Capture()), ("_sources", session.Sources.ToArray()), ("_libraryViews", libraries),
                ("_actions", DispatchProxy.Create(_actions, typeof(LibraryResumeActionsProxy))),
                ("_snapshots", snapshots),
                ("_sourceTokens", session.Sources.Where(source => source.IsAvailable).Select(SnapshotSource.Of).ToArray())
            }) type.GetField(name, Members)!.SetValue(home, value);
            settings.Settings.Ui.HomeRows = HomeLayout.Save(HomeLayout.Plan([], libraries, settings.Settings.Ui.ShowHomeBanner));
            Invoke(home, "BuildShelves");
            return home;
        }

        public object? Invoke(object target, string name, params object?[] arguments)
        {
            var method = target.GetType().GetMethod(name, Members)
                ?? throw new AssertionException($"真实 {target.GetType().Name} 缺少入口 {name}");
            // 反射不会像 C# 调用点那样补上末尾的可选参数。沿用生产声明的默认值。
            var parameters = method.GetParameters();
            if (parameters.Length == arguments.Length + 1 && parameters[^1].IsOptional)
                arguments = [.. arguments, Type.Missing];
            try { return method.Invoke(target, arguments); }
            catch (TargetInvocationException error) when (error.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                throw;
            }
        }
        public T Get<T>(object target, string name) => (T)target.GetType().GetProperty(name, Members)!.GetValue(target)!;
        public void Set(object target, string name, object value) => target.GetType().GetProperty(name, Members)!.SetValue(target, value);
    }

    internal sealed class Fixture : IDisposable
    {
        private readonly ShellFixture _shell;
        private readonly EmbySession _session;
        private readonly EmbyImageStore _images;
        private readonly Dictionary<string, EmbySessionScope> _sources = new(StringComparer.Ordinal);
        private readonly object _vm;
        private bool _viewDisposed;
        private readonly FixtureDirectory _output;
        internal string OutputDirectory => _output.FullName;
        public ResumeTransport Transport { get; } = new();
        public FakeSettings Settings { get; } = new();
        public object Vm => _vm;
        internal EmbySession Session => _session;
        internal EmbyImageStore Images => _images;
        public object Request => _vm.GetType().GetField("_request", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_vm)!;
        public List<object> Cards => ((System.Collections.IEnumerable)Get<object>("Cards")).Cast<object>().ToList();
        public bool HasMore => Get<bool>("HasMore");
        public string TotalLabel => Get<string>("TotalLabel");
        public string Retry => Get<object>("RetryVisibility").ToString()!;

        public Fixture(ShellFixture shell, int count, bool secondSource = false, bool aggregate = false,
            bool favorites = false, MediaServerKind secondKind = MediaServerKind.Emby, bool thirdSource = false,
            MediaServerKind firstKind = MediaServerKind.Emby, HomeLayout.HomeRowTarget row = HomeLayout.HomeRowTarget.Resume,
            Action<Fixture>? beforeAttach = null, string? firstVersion = null)
        {
            _shell = shell;
            var settings = Settings;
            settings.Settings.AggregateMode = secondSource;
            _output = SingleThread.CreateDirectory(Path.Combine(shell.Root, "artifacts", "staged-repair", "batch02", "resume-fixtures"));
            try
            {
                var paths = new AppPaths(Path.Combine(OutputDirectory, "no-settings|IO-forbidden"));
                var device = new DeviceIdentity("fixture", "fixture", "fixture", "0");
                _session = new EmbySession(settings.Settings, new SettingsStore(paths, new NoSecrets()),
                    new CredentialVault(new NoSecrets()), device, Transport);
                AddSource("a", count, device, firstKind, firstVersion);
                if (secondSource) AddSource("b", count, device, secondKind);
                if (thirdSource) AddSource("c", count, device, MediaServerKind.FnNas);
                SelectDefault("a");
                _images = new EmbyImageStore(_session, Path.Combine(OutputDirectory, "images"));
                beforeAttach?.Invoke(this);
                _vm = shell.Create(_session, _images, settings, aggregate ? null : Source("a"), favorites, row);
                Assert.Equal(0, Transport.Requests.Count, "Attach 不能登录、读取目录或保存配置");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void AddSource(string host, int count, DeviceIdentity device, MediaServerKind kind = MediaServerKind.Emby,
            string? version = null)
        {
            var server = new ServerProfile
            {
                Id = "server-" + host,
                Name = "fixture-" + host,
                Url = "https://" + host + ".invalid",
                ServerKind = kind
            };
            var account = new AccountProfile { Id = "account-" + host, Username = "fixture" };
            var connection = new EmbyConnection(new Uri("https://" + host + ".invalid/" + (kind == MediaServerKind.FnNas ? "v/" : "emby/")),
                "placeholder-only", "fixture-user", "fixture", server.Name, device)
            { ServerKind = kind, ServerVersion = version };
            var http = (EmbyHttp)typeof(EmbySession).GetField("_http", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_session)!;
            var identity = new EmbySessionScope.Identity(new EmbyClient(http, connection), server, account);
            var scope = new EmbySessionScope(_session, identity);
            var registered = (Dictionary<string, EmbySessionScope>)typeof(EmbySession).GetField("_sources", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_session)!;
            registered.Add(scope.Key, scope);
            _sources.Add(host, scope);
            Transport.Rows[host] = Enumerable.Range(0, count).Select(index => Item(host + "-" + index)).ToList();
        }

        public EmbySessionScope Source(string host) => _sources[host];
        public void SelectDefault(string host) => typeof(EmbySession).GetField("_current", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(_session, Source(host));
        public void RevokeHomeSource(string host)
        {
            var source = Source(host);
            var registered = (Dictionary<string, EmbySessionScope>)typeof(EmbySession)
                .GetField("_sources", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_session)!;
            registered.Remove(source.Key);
            var identity = typeof(EmbySessionScope).GetProperty("IdentityState", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(source)!;
            ((CancellationTokenSource)identity.GetType().GetProperty("Lifetime")!.GetValue(identity)!).Cancel();
        }
        public T Get<T>(string name) => _shell.Get<T>(_vm, name);
        public int CursorConsumed => ((AggregateQueryCursor)_vm.GetType()
            .GetField("_cursor", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_vm)!).ConsumedCount;
        public object? Invoke(string name, params object?[] args) => _shell.Invoke(_vm, name, args);
        public void Set(string name, object value) => _shell.Set(_vm, name, value);
        public T Read<T>(object target, string name) => _shell.Get<T>(target, name);
        public ItemQuery Query() => (ItemQuery)Invoke("BuildQuery", 0)!;
        public Task<bool> Choose(string? key) => (Task<bool>)Invoke("ChooseFavoriteAccountAsync", key)!;
        public Task Load(bool reset = true) => (Task)Invoke("LoadAsync", reset)!;
        public string[] Ids() => Cards.Select(card => _shell.Get<EmbyItem>(card, "Item").Id).ToArray();

        /// <summary>同一套匿名来源上再建一页搜索；页面自己的 Cards 与分组从空开始，不借用继续观看那页的状态。</summary>
        public object CreateSearchView(string term = "") =>
            _shell.CreateSearch(_session, _images, Settings, Source("a"), term);

        /// <summary>同一套匿名来源上再建一页普通媒体库；用来核对隐藏的最近搜索不参与这一页。</summary>
        public object CreateNormalView(BrowseSnapshotStore? snapshots = null) =>
            _shell.Create(_session, _images, Settings, Source("a"), snapshots: snapshots);

        /// <summary>同一个页面实例换一个请求；返回栈与 Frame 缓存下就是这样换页的。</summary>
        public void Reattach(object vm, bool favorites = false, string? searchTerm = null) =>
            _shell.Reattach(vm, _session, _images, Settings, Source("a"), favorites, searchTerm);

        public object CreateLibraryView(BrowseSnapshotStore? snapshots = null, object? savedRequest = null,
            string? collectionType = "movies", string? parentType = null, LibrarySection section = LibrarySection.Items) =>
            _shell.CreateLibrary(_session, _images, Settings, Source("a"), snapshots, savedRequest,
                collectionType, parentType, section);

        public int RequestCount => Transport.Requests.Count;

        public static int RecentSearchCount(object vm, ShellFixture shell) =>
            ((System.Collections.IEnumerable)shell.Get<object>(vm, "RecentSearches")).Cast<object>().Count();

        public async Task Remove(string id)
        {
            var card = Cards.Single(card => _shell.Get<EmbyItem>(card, "Item").Id == id);
            var removed = _shell.Get<EmbyItem>(card, "Item");
            var host = removed.Source!.Connection.ApiBase.Host.Split('.')[0];
            Transport.Rows[host].RemoveAll(item => item.Id == id);
            var result = await (Task<bool>)Invoke("RemoveAsync", card, Get<CancellationToken>("QueryToken"), true)!;
            Assert.True(result);
        }

        public Task Watch(string id, string? nextId)
        {
            var card = Cards.Single(card => _shell.Get<EmbyItem>(card, "Item").Id == id);
            var watched = _shell.Get<EmbyItem>(card, "Item");
            var host = watched.Source!.Connection.ApiBase.Host.Split('.')[0];
            Transport.Rows[host].RemoveAll(item => item.Id == id);
            watched.UserData ??= new EmbyUserData();
            watched.UserData.Played = true;
            Transport.Next[(host, watched.SeriesId!)] = nextId is null ? null : Item(nextId, resumable: false);
            return (Task)Invoke("AfterWatchedAsync", card)!;
        }

        public void ConfirmWatched(object card, bool played)
        {
            var order = _shell.Get<ItemUserStateOrder>(card, "UserStateOrder");
            var item = _shell.Get<EmbyItem>(card, "Item");
            var change = order.BeginWatched(played);
            var state = order.Apply(change, item.UserData, null)!;
            _shell.Invoke(card, "ApplyUserState", state, true);
            order.Complete(change);
        }

        public object NewCopy(object original)
        {
            var item = _shell.Get<EmbyItem>(original, "Item");
            var copy = item.Source!.Bind(Item(item.Id));
            return Invoke("NewCard", copy)!;
        }

        public void SetNext(object card, string id)
        {
            var item = _shell.Get<EmbyItem>(card, "Item");
            Transport.Next[("a", item.SeriesId!)] = Item(id, resumable: false);
        }

        public object CreateHome(object card)
        {
            var assembly = _vm.GetType().Assembly;
            var type = assembly.GetType("Momoka.Shell.ViewModels.HomeViewModel", true)!;
            var home = Activator.CreateInstance(type)!;
            var shelfType = assembly.GetType("Momoka.Shell.ViewModels.CardShelf", true)!;
            var shelf = Activator.CreateInstance(shelfType, BindingFlags.Instance | BindingFlags.NonPublic,
                null, ["继续观看", _images, 170, true, true, null, HomeLayout.HomeRowTarget.Resume, false, false, null, false], null)!;
            ((System.Collections.IList)_shell.Get<object>(shelf, "Cards")).Add(card);
            // Only inject the already-loaded presentation state. Calling Attach would start the
            // real-time channel; the actual AfterWatched/ResumeSlot/CardShelf methods remain intact.
            type.GetField("_active", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(home, true);
            type.GetField("_sources", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(home, new[] { Source("a") });
            var all = type.GetField("_all", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var entryType = all.FieldType.GetElementType()!;
            var entries = Array.CreateInstance(entryType, 1);
            entries.SetValue(Activator.CreateInstance(entryType, new HomeRowPlan(HomeLayout.Resume, "继续观看", true), shelf), 0);
            all.SetValue(home, entries);
            ((System.Collections.IList)_shell.Get<object>(home, "Shelves")).Add(shelf);
            return home;
        }

        public object CreateLoadingHome(bool banner = false, BrowseSnapshotStore? snapshots = null, bool includeMusic = false)
        {
            Settings.Settings.Ui.ShowHomeBanner = banner;
            Transport.HomeReads = true;
            var libraries = _sources.Values.Select(source => source.Bind(new EmbyItem
            {
                Id = "library",
                Name = "电影",
                CollectionType = "movies",
                Type = EmbyItemType.CollectionFolder
            })).ToList();
            if (includeMusic) libraries.Add(Source("a").Bind(new EmbyItem
            {
                Id = "music",
                Name = "音乐",
                CollectionType = "music",
                Type = EmbyItemType.CollectionFolder
            }));
            return _shell.CreateLoadingHome(_session, _images, Settings, libraries, snapshots);
        }

        public Task HomeWatch(object home, object card) => (Task)_shell.Invoke(home, "AfterWatchedAsync", card)!;

        /// <summary>跑一趟真实 HomeViewModel.LoadAsync；首页排与请求都从真实代码走。</summary>
        public Task LoadHome(object home) => (Task)_shell.Invoke(home, "LoadAsync", true)!;

        public string[] HomeShelfTitles(object home) =>
            ((System.Collections.IEnumerable)_shell.Get<object>(home, "Shelves")).Cast<object>()
                .Select(shelf => _shell.Get<string>(shelf, "Title")).ToArray();

        public object HomeShelf(object home, string title) =>
            ((System.Collections.IEnumerable)_shell.Get<object>(home, "Shelves")).Cast<object>()
                .Single(shelf => _shell.Get<string>(shelf, "Title") == title);

        /// <summary>页面绑定用的 Visibility 读数，和 XAML 看到的是同一个属性。</summary>
        public string Visibility(string name) => _shell.Get<object>(_vm, name).ToString()!;

        public string[] HomeIds(object home)
        {
            var shelf = ((System.Collections.IEnumerable)_shell.Get<object>(home, "Shelves")).Cast<object>().Single();
            return ((System.Collections.IEnumerable)_shell.Get<object>(shelf, "Cards")).Cast<object>()
                .Select(card => _shell.Get<EmbyItem>(card, "Item").Id).ToArray();
        }

        public void DisposeView()
        {
            if (_viewDisposed || _vm is null) return;
            _viewDisposed = true;
            ((IDisposable)_vm).Dispose();
        }

        public void Dispose()
        {
            using (_output)
            using (_session)
                DisposeView();
        }
    }

    private static EmbyItem Item(string id, bool resumable = true) => new()
    {
        Id = id,
        Name = id,
        Type = EmbyItemType.Episode,
        SeriesId = "series-" + id,
        IndexNumber = 1,
        ParentIndexNumber = 1,
        RunTimeTicks = TimeSpan.FromMinutes(20).Ticks,
        UserData = new EmbyUserData { PlaybackPositionTicks = resumable ? TimeSpan.FromMinutes(5).Ticks : 0 }
    };

    internal sealed class ResumeTransport : HttpMessageHandler
    {
        private Gate? _resume;
        private Gate? _next;
        private readonly Dictionary<string, Gate> _tags = new(StringComparer.Ordinal);
        public Dictionary<string, List<EmbyItem>> Rows { get; } = new(StringComparer.Ordinal);
        public Dictionary<(string Host, string Series), EmbyItem?> Next { get; } = [];
        /// <summary>全服「接下来看」的假清单：有它时 <c>/Shows/NextUp</c> 按 StartIndex/Limit 分页回答。</summary>
        public Dictionary<string, List<EmbyItem>> NextUpRows { get; } = new(StringComparer.Ordinal);
        public ConcurrentQueue<string> NextUpReads { get; } = new();
        public ConcurrentQueue<string> Requests { get; } = new();
        public TaskCompletionSource<Uri>? RecentPosterRequested { get; set; }
        public Func<Uri, HttpResponseMessage>? LatestReply { get; set; }
        public Func<HttpRequestMessage, Task<HttpResponseMessage>>? PlexHomeReply { get; set; }
        public bool HomeReads { get; set; }
        public int HomeLatestCount { get; set; } = 1;
        public bool HomeWatchUsesCurrentResult { get; set; }
        public Func<Uri, Task<HttpResponseMessage>>? FnNasHomeReply { get; set; }
        public ConcurrentQueue<(string Host, string? Parent, int Limit)> HomeLatestRequests { get; } = new();
        public Gate? HomeTotals { get; set; }
        public Dictionary<string, Gate> HomeTotalGates { get; } = new(StringComparer.Ordinal);
        public bool FailHomeTotals { get; set; }
        public Gate? HomeWatch { get; set; }

        /// <summary>按来源闸住主页「继续观看」的读取，用来观察哪一片先上屏。</summary>
        public Dictionary<string, Gate> HomeResumeGates { get; } = new(StringComparer.Ordinal);

        /// <summary>让某个来源的主页「继续观看」失败，别的来源照常返回。</summary>
        public HashSet<string> FailHomeResumeHosts { get; } = new(StringComparer.Ordinal);
        public bool RejectHomeResumePermission { get; set; }

        /// <summary>按来源闸住主页「接下来看」的读取。</summary>
        public Dictionary<string, Gate> HomeNextUpGates { get; } = new(StringComparer.Ordinal);
        public bool FailHomeNextUp { get; set; }
        /// <summary>主页「接下来看」真正发出去的查询串；夹具只读，不改参数。</summary>
        public ConcurrentQueue<string> HomeNextUpQueries { get; } = new();
        public bool FailNextResume { get; set; }
        public bool FailReleasedTag { get; set; }
        public ConcurrentQueue<(string Host, int Start, int Limit)> LibraryReads { get; } = new();
        public Gate? LibraryGate { get; set; }
        public Func<string, IReadOnlyDictionary<string, string>, HttpResponseMessage?>? LibraryReply { get; set; }
        internal Func<Uri, Task<HttpResponseMessage>>? SearchReply { get; set; }
        public System.Net.HttpStatusCode? LibraryFailure { get; set; }
        public ConcurrentQueue<(string Host, string Body)> FavoriteBodies { get; } = new();
        public ConcurrentQueue<string> TagHosts { get; } = new();
        private readonly ConcurrentQueue<string> _pages = new();
        public string Asked() => string.Join(',', _pages);
        public Gate HoldResume(bool captureBefore) => _resume = new Gate(captureBefore);
        public Gate HoldNext() => _next = new Gate(captureBefore: true);
        public Gate HoldTags(string host) => _tags[host] = new Gate(captureBefore: true);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Assert.True(request.Method == HttpMethod.Get || (request.Method == HttpMethod.Post
                && (uri.AbsolutePath.EndsWith("/favorite/list", StringComparison.Ordinal)
                    || FnNasHomeReply is not null && uri.AbsolutePath.EndsWith("/api/v1/item/list", StringComparison.Ordinal))), "夹具只允许媒体/标签读取");
            Assert.True(uri.Host is "a.invalid" or "b.invalid" or "c.invalid", "禁止夹具以外的来源");
            Requests.Enqueue(uri.AbsolutePath);
            if (SearchReply is { } searchReply && (uri.AbsolutePath.EndsWith("/Persons", StringComparison.Ordinal)
                || uri.AbsolutePath.EndsWith("/Items", StringComparison.Ordinal)))
                return await searchReply(uri).ConfigureAwait(false);
            if (FnNasHomeReply is not null && uri.AbsolutePath.Contains("/api/v1/", StringComparison.Ordinal))
                return await FnNasHomeReply(uri).ConfigureAwait(false);
            if (RecentPosterRequested is { } poster && uri.AbsolutePath == "/emby/Items/a-0/Images/Primary")
            {
                poster.TrySetResult(uri);
                // 请求已到达就足以证明按需加载；明确缺图，不触发 WinUI 解码或暂态重试。
                return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
                { Content = new ByteArrayContent([]) };
            }
            if (uri.AbsolutePath.EndsWith("/Items/Latest", StringComparison.Ordinal) && LatestReply is not null)
                return LatestReply(uri);
            var host = uri.Host.Split('.')[0];
            var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(value => value.Split('=', 2)).ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]), StringComparer.Ordinal);
            if (LibraryReply is { } reply && uri.Segments[^1] is "Items" or "Trailers" or "Genres" or "Studios" or "Upcoming"
                && reply(uri.AbsolutePath, query) is { } response) return response;
            if (HomeReads && uri.AbsolutePath.Contains("/library/", StringComparison.Ordinal))
            {
                if (PlexHomeReply is { } plexHome) return await plexHome(request).ConfigureAwait(false);
                var resume = uri.AbsolutePath.EndsWith("/onDeck", StringComparison.Ordinal);
                var latest = uri.AbsolutePath.EndsWith("/recentlyAdded", StringComparison.Ordinal);
                Assert.True(resume || latest || uri.AbsolutePath.EndsWith("/all", StringComparison.Ordinal),
                    "主页重入夹具只接受 Plex 续播、最新与库页读取");
                if (resume && FailHomeResumeHosts.Contains(host)) throw new IOException("fixture home resume failure");
                if (resume && RejectHomeResumePermission)
                    return new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden) { Content = new StringContent("fixture forbidden") };
                var gate = resume ? HomeResumeGates.GetValueOrDefault(host)
                    : latest && !uri.AbsolutePath.Contains("/sections/", StringComparison.Ordinal) ? HomeWatch : null;
                var items = resume ? Rows[host].ToArray()
                    : Enumerable.Range(0, HomeLatestCount).Select(index => new EmbyItem
                    { Id = host + "-latest-" + index, Name = "最新电影", Type = EmbyItemType.Movie }).ToArray();
                if (gate is not null)
                {
                    gate.Entered.TrySetResult();
                    await gate.Release.Task.ConfigureAwait(false);
                    if (latest && HomeWatchUsesCurrentResult)
                        items = Enumerable.Range(0, HomeLatestCount).Select(index => new EmbyItem
                        { Id = host + "-latest-" + index, Name = "最新电影", Type = EmbyItemType.Movie }).ToArray();
                }
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new
                    {
                        MediaContainer = new
                        {
                            size = items.Length,
                            totalSize = items.Length,
                            Metadata = items.Select(item => new
                            {
                                ratingKey = item.Id,
                                title = item.Name,
                                type = "movie",
                                duration = 1200000,
                                viewOffset = 300000,
                                thumb = "/library/metadata/" + item.Id + "/thumb/fixture",
                                art = "/library/metadata/" + item.Id + "/art/fixture"
                            }).ToArray()
                        }
                    }), System.Text.Encoding.UTF8, "application/json")
                };
            }
            string json;
            if (uri.AbsolutePath.EndsWith("/Items/Resume", StringComparison.Ordinal)
                || uri.AbsolutePath.EndsWith("/UserItems/Resume", StringComparison.Ordinal))
            {
                var offset = int.Parse(query["StartIndex"], System.Globalization.CultureInfo.InvariantCulture);
                var limit = int.Parse(query["Limit"], System.Globalization.CultureInfo.InvariantCulture);
                _pages.Enqueue(host + ":" + offset);
                if (HomeReads && FailHomeResumeHosts.Contains(host))
                    throw new IOException("fixture home resume failure");
                if (HomeReads && HomeResumeGates.TryGetValue(host, out var homeResumeGate))
                {
                    homeResumeGate.Entered.TrySetResult();
                    await homeResumeGate.Release.Task.ConfigureAwait(false);
                }
                if (FailNextResume)
                {
                    FailNextResume = false;
                    throw new IOException("fixture resume failure");
                }
                string Page() => JsonSerializer.Serialize(new ItemsResult { Items = Rows[host].Skip(offset).Take(limit).ToList(), TotalRecordCount = Rows[host].Count });
                var gate = _resume;
                var before = gate?.CaptureBefore == true ? Page() : null;
                if (gate is not null)
                {
                    gate.Entered.TrySetResult();
                    await gate.Release.Task.ConfigureAwait(false);
                    if (ReferenceEquals(_resume, gate)) _resume = null;
                }
                // Intentionally ignore cancellation to prove production rejects a late success/empty page.
                json = before ?? Page();
            }
            else if (uri.AbsolutePath.EndsWith("/Shows/NextUp", StringComparison.Ordinal))
            {
                if (HomeReads) HomeNextUpQueries.Enqueue(uri.Query);
                if (HomeReads && FailHomeNextUp) throw new IOException("fixture home next-up failure");
                if (HomeReads && HomeNextUpGates.TryGetValue(host, out var homeNextGate))
                {
                    homeNextGate.Entered.TrySetResult();
                    await homeNextGate.Release.Task.ConfigureAwait(false);
                }
                if (NextUpRows.TryGetValue(host, out var whole))
                {
                    var offset = int.Parse(query["StartIndex"], System.Globalization.CultureInfo.InvariantCulture);
                    var limit = int.Parse(query["Limit"], System.Globalization.CultureInfo.InvariantCulture);
                    NextUpReads.Enqueue(host + ":" + offset);
                    json = JsonSerializer.Serialize(new ItemsResult
                    {
                        Items = whole.Skip(offset).Take(limit).ToList(),
                        TotalRecordCount = whole.Count
                    });
                }
                else
                {
                    var next = Next.GetValueOrDefault((host, query.GetValueOrDefault("SeriesId") ?? ""));
                    var gate = _next;
                    if (gate is not null)
                    {
                        gate.Entered.TrySetResult();
                        await gate.Release.Task.ConfigureAwait(false);
                        if (ReferenceEquals(_next, gate)) _next = null;
                    }
                    json = JsonSerializer.Serialize(new ItemsResult { Items = next is null ? [] : [next] });
                }
            }
            else if (uri.AbsolutePath.EndsWith("/favorite/list", StringComparison.Ordinal))
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                FavoriteBodies.Enqueue((host, body));
                json = JsonSerializer.Serialize(new
                {
                    code = 0,
                    data = new { list = new[] { new { guid = host + "-favorite", title = host + " favorite", type = "Movie", is_favorite = 1 } }, total = 1 }
                });
            }
            else if (uri.AbsolutePath.EndsWith("/tag/list", StringComparison.Ordinal))
            {
                TagHosts.Enqueue(host);
                if (_tags.TryGetValue(host, out var gate))
                {
                    gate.Entered.TrySetResult();
                    await gate.Release.Task.ConfigureAwait(false);
                    _tags.Remove(host);
                    if (FailReleasedTag) throw new IOException("fixture stale tags");
                }
                json = JsonSerializer.Serialize(new { code = 0, data = new { genres = new[] { host + "-genre" } } });
            }
            else if (uri.AbsolutePath.EndsWith("/tag/genres", StringComparison.Ordinal)
                || uri.AbsolutePath.EndsWith("/tag/iso3166", StringComparison.Ordinal))
                json = "{\"code\":0,\"data\":[]}";
            else if (HomeReads && uri.AbsolutePath.EndsWith("/Items/Latest", StringComparison.Ordinal))
            {
                var limit = int.Parse(query["Limit"], System.Globalization.CultureInfo.InvariantCulture);
                HomeLatestRequests.Enqueue((host, query.GetValueOrDefault("ParentId"), limit));
                if (!query.ContainsKey("ParentId") && HomeWatch is { } gate)
                {
                    gate.Entered.TrySetResult();
                    await gate.Release.Task.ConfigureAwait(false);
                }
                json = JsonSerializer.Serialize(Enumerable.Range(0, Math.Min(HomeLatestCount, limit)).Select(index => new EmbyItem
                {
                    Id = host + "-latest-" + index,
                    Name = "最新电影",
                    Type = EmbyItemType.Movie,
                    BackdropImageTags = ["fixture"]
                }).ToArray());
            }
            else if (HomeReads && uri.AbsolutePath.EndsWith("/Items", StringComparison.Ordinal)
                && query.GetValueOrDefault("Limit") == "1")
            {
                if (FailHomeTotals) throw new IOException("fixture total unavailable");
                if ((HomeTotalGates.GetValueOrDefault(host) ?? HomeTotals) is { } gate)
                {
                    gate.Entered.TrySetResult();
                    await gate.Release.Task.ConfigureAwait(false);
                }
                json = JsonSerializer.Serialize(new ItemsResult { TotalRecordCount = 125 });
            }
            else if (uri.AbsolutePath.EndsWith("/Items", StringComparison.Ordinal))
            {
                var offset = query.TryGetValue("StartIndex", out var rawStart) ? int.Parse(rawStart, System.Globalization.CultureInfo.InvariantCulture) : 0;
                var limit = query.TryGetValue("Limit", out var rawLimit) ? int.Parse(rawLimit, System.Globalization.CultureInfo.InvariantCulture) : Rows[host].Count;
                LibraryReads.Enqueue((host, offset, limit));
                string Page()
                {
                    var items = query.TryGetValue("NameStartsWithOrGreater", out var letter)
                        ? Rows[host].Where(item => string.Compare(item.Name, letter, StringComparison.Ordinal) >= 0).ToList()
                        : Rows[host];
                    return JsonSerializer.Serialize(new ItemsResult { Items = items.Skip(offset).Take(limit).ToList(), TotalRecordCount = items.Count });
                }
                var gate = LibraryGate;
                var before = gate?.CaptureBefore == true ? Page() : null;
                if (gate is not null)
                {
                    gate.Entered.TrySetResult();
                    await gate.Release.Task.ConfigureAwait(false);
                    if (ReferenceEquals(LibraryGate, gate)) LibraryGate = null;
                }
                if (LibraryFailure is { } status) return new HttpResponseMessage(status)
                { Content = new StringContent("fixture read rejected") };
                // Deliberately ignore cancellation: the real VM must reject the late response.
                json = before ?? Page();
            }
            else throw new AssertionException("未授权的假 HTTP 路由：" + uri.AbsolutePath);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
        }
    }

    internal sealed class Gate(bool captureBefore)
    {
        public bool CaptureBefore { get; } = captureBefore;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal sealed class FakeSettings : ISettingsService
    {
        public AppSettings Settings { get; } = new();
        public event EventHandler? SaveStateChanged { add { } remove { } }
        public bool HasUnsavedChanges => false;
        public bool TrySave() => throw new AssertionException("禁止保存配置");
        public void Save() => throw new AssertionException("禁止保存配置");
        public ServerProfile ResolveServer(string url) => throw new AssertionException("禁止账号发现");
        public AccountProfile ResolveAccount(ServerProfile server, string username) => throw new AssertionException("禁止账号发现");
        public void ExportPreferences(string path) => throw new AssertionException("禁止配置 IO");
        public AppSettings ReadBackup(string path) => throw new AssertionException("禁止配置 IO");
    }

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(RemovedMedia)
            ? null : throw new AssertionException("夹具不调用容器或产品入口");
    }

    private sealed class NoSecrets : ISecretProtector
    {
        public string Protect(string plainText) => throw new AssertionException("禁止任何凭据 IO");
        public string Unprotect(string cipherText) => throw new AssertionException("禁止任何凭据 IO");
    }

    internal sealed class SingleThread : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _work = new();
        private readonly FixtureDirectoryScope _directories = new();
        private volatile bool _closed;

        internal static FixtureDirectory CreateDirectory(string parent) =>
            Current is SingleThread pump ? pump._directories.Create(parent) : new(parent);

        public override void Post(SendOrPostCallback callback, object? state)
        {
            // 测试主体结束后，图片等 fire-and-forget 仍可能回来。夹具已经收摊，迟到回调不再入队；
            // 让它撞上已释放的队列只会把进程带走，和本用例的断言无关。
            if (_closed) return;
            try { _work.Add((callback, state)); }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }
        public static void RunOnePost()
        {
            var pump = (SingleThread)Current!;
            Assert.True(pump._work.TryTake(out var work, TimeSpan.FromSeconds(15)),
                "网络完成必须排入当前调度队列");
            work.Callback(work.State);
        }
        public static void WaitForPosts(int count)
        {
            var pump = (SingleThread)Current!;
            Assert.True(SpinWait.SpinUntil(() => pump._work.Count >= count, TimeSpan.FromSeconds(15)),
                "网络完成和游标提交必须排入当前调度队列");
        }
        public static void Run(Func<Task> action)
        {
            var previous = Current;
            var pump = new SingleThread();
            using var cleanup = pump._directories;
            SetSynchronizationContext(pump);
            try
            {
                var task = action();
                while (!task.IsCompleted)
                {
                    if (!pump._work.TryTake(out var work, TimeSpan.FromSeconds(15)))
                        throw new AssertionException("单线程夹具等待超时，不以跳过代替失败");
                    work.Callback(work.State);
                }
                task.GetAwaiter().GetResult();
            }
            finally
            {
                SetSynchronizationContext(previous);
                pump._closed = true;
                pump._work.Dispose();
            }
        }
    }
}

/// <summary>The actual VM receives the real action contract, but this fixture cannot navigate or play.</summary>
public class LibraryResumeActionsProxy : DispatchProxy
{
    internal Action<EmbyItem, UserPlaybackQueue>? Play { get; set; }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (Play is not null && targetMethod?.Name == "PlayAsync" && args is [EmbyItem item, null, null, UserPlaybackQueue queue])
        {
            Play(item, queue);
            return Task.CompletedTask;
        }
        throw new AssertionException("离线分页不允许外壳动作：" + targetMethod?.Name);
    }
}
