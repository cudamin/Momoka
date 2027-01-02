using System.Collections.Specialized;
using System.Text.Json.Nodes;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.FnNas;
using static Momoka.Tests.LibraryResumePagingTests;

namespace Momoka.Tests;

/// <summary>Same real VM fixture and source/HTTP boundaries as Resume paging; no duplicated VM behavior.</summary>
internal static class LibraryFavoriteSourceTests
{
    internal static int Run(string shellAssemblyPath, string sourceRoot)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine("收藏切来源真实 VM 回归（假 HTTP／单线程；无登录、窗口或写入）");
        try
        {
            var shell = new ShellFixture(shellAssemblyPath, sourceRoot);
            Register(shell);
            return TestHarness.Run();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static Fixture New(ShellFixture shell, bool third = false) => new(shell, 1,
        secondSource: true, favorites: true, secondKind: MediaServerKind.FnNas, thirdSource: third);

    private static void Register(ShellFixture shell)
    {
        foreach (var section in new[] { LibrarySection.Favorites, LibrarySection.Upcoming })
            Case($"电视库 {section}：缩放只改宽高，不重建卡片、丢选择或重读", () =>
            {
                using var fixture = new Fixture(shell, 0);
                using var vm = (IDisposable)fixture.CreateLibraryView(collectionType: "tvshows", section: section);
                var favorite = section == LibrarySection.Favorites;
                var resize = favorite ? "ResizeFavorites" : "ResizeUpcoming";
                var groups = shell.Get<System.Collections.IList>(vm, favorite ? "FavoriteRows" : "UpcomingDays");
                var cards = shell.Get<System.Collections.IList>(vm, "Cards");
                if (favorite) shell.Invoke(vm, "EnsureFavoriteRows");
                for (var i = 0; i < 12; i++)
                {
                    var item = fixture.Source("a").Bind(new EmbyItem
                    {
                        Id = i.ToString(), Name = "匿名" + i,
                        Type = favorite && i % 2 == 0 ? EmbyItemType.Series : EmbyItemType.Episode,
                        PremiereDate = DateTimeOffset.UnixEpoch.AddDays(i % 2)
                    });
                    var card = favorite
                        ? shell.Invoke(vm, "NewFavoriteCard", item, groups[i % 2]!)!
                        : shell.Invoke(vm, "NewCard", item)!;
                    if (favorite) shell.Get<System.Collections.IList>(groups[i % 2]!, "Cards").Add(card);
                    cards.Add(card);
                }
                if (!favorite) shell.Invoke(vm, "UpdateUpcomingDays");
                var original = Sequence(cards);
                Assert.Equal(2, groups.Count);
                shell.Set(original[0], "IsSelecting", true);
                var changes = new List<NotifyCollectionChangedAction>();
                ((INotifyCollectionChanged)cards).CollectionChanged += (_, args) => changes.Add(args.Action);
                foreach (var width in new[] { 130d, 130.5, 180, 768, 119 })
                {
                    shell.Invoke(vm, resize, width);
                    Assert.True(Sequence(cards).SequenceEqual(original, ReferenceEqualityComparer.Instance));
                    Assert.True(shell.Get<bool>(cards[0]!, "IsSelecting"));
                    Assert.Equal(0, changes.Count);
                    foreach (var group in Sequence(groups))
                    {
                        var wide = !favorite || shell.Get<bool>(group, "Wide");
                        var expected = favorite ? LibraryFavorites.WidthFor(wide, width) : LibraryUpcoming.WidthFor(width);
                        Assert.Equal(expected, shell.Get<int>(group, "CardWidth"));
                        Assert.Equal(favorite ? LibraryFavorites.RowHeight(expected, wide) : LibraryUpcoming.RowHeight(expected),
                            shell.Get<double>(group, "RowHeight"));
                        var items = Sequence(shell.Get<object>(group, "Cards"));
                        Assert.Equal(6, items.Count);
                        foreach (var card in items)
                        {
                            Assert.True(original.Contains(card));
                            Assert.Equal((double)expected, shell.Get<double>(card, "CardWidth"));
                            Assert.Equal(Momoka.Infrastructure.CardSize.HeightFor(expected, wide), shell.Get<double>(card, "PosterHeight"));
                        }
                    }
                }
                Assert.Equal(0, fixture.RequestCount);
                return Task.CompletedTask;
            });
        foreach (var section in new[] { LibrarySection.Favorites, LibrarySection.Upcoming })
            Case($"电视库 {section}：预览补回年份或播出日，重复缩放使用最后量到的宽度", () =>
            {
                using var fixture = new Fixture(shell, 0);
                using var vm = (IDisposable)fixture.CreateLibraryView(collectionType: "tvshows", section: section);
                var favorite = section == LibrarySection.Favorites;
                var resize = favorite ? "ResizeFavorites" : "ResizeUpcoming";
                var cards = shell.Get<System.Collections.IList>(vm, "Cards");
                if (favorite) shell.Invoke(vm, "EnsureFavoriteRows");
                var groups = shell.Get<System.Collections.IList>(vm, favorite ? "FavoriteRows" : "UpcomingDays");
                for (var index = 0; index < 4; index++)
                {
                    var item = fixture.Source("a").Bind(new EmbyItem
                    {
                        Id = index.ToString(), Name = "匿名",
                        Type = favorite && index % 2 == 0 ? EmbyItemType.Series : EmbyItemType.Episode
                    });
                    var card = favorite
                        ? shell.Invoke(vm, "NewFavoriteCard", item, groups[index % 2]!)!
                        : shell.Invoke(vm, "NewCard", item)!;
                    cards.Add(card);
                    if (favorite) shell.Get<System.Collections.IList>(groups[index % 2]!, "Cards").Add(card);
                }
                if (!favorite) shell.Invoke(vm, "UpdateUpcomingDays");
                var premiere = DateTimeOffset.UnixEpoch;
                shell.Invoke(cards[0]!, "ApplyPreviewDetails", new EmbyItem
                {
                    ProductionYear = 2018, Status = "Continuing", PremiereDate = premiere
                });
                shell.Invoke(vm, resize, 133d);
                if (favorite) Assert.Equal("2018 - 现在", shell.Get<string>(cards[0]!, "Subtitle"));
                else
                {
                    Assert.Equal(2, groups.Count);
                    Assert.Equal(DateOnly.FromDateTime(premiere.LocalDateTime), shell.Get<DateOnly?>(groups[0]!, "Date"));
                    Assert.Null(shell.Get<DateOnly?>(groups[1]!, "Date"));
                }
                var nested = false;
                ((System.ComponentModel.INotifyPropertyChanged)cards[0]!).PropertyChanged += (_, args) =>
                {
                    if (nested || args.PropertyName != "CardWidth") return;
                    nested = true;
                    shell.Invoke(vm, resize, 119d);
                };
                shell.Invoke(vm, resize, 180d);
                Assert.True(nested, "缩放必须沿用旧卡的通知");
                foreach (var card in Sequence(cards)) Assert.Equal(119d, shell.Get<double>(card, "CardWidth"));
                foreach (var group in Sequence(groups)) Assert.Equal(119, shell.Get<int>(group, "CardWidth"));
                Assert.Equal(0, fixture.RequestCount);
                return Task.CompletedTask;
            });
        Case("电视库收藏空行隐藏，出错和重试恢复原行且不重复通知", () =>
        {
            using var fixture = new Fixture(shell, 0);
            using var vm = (IDisposable)fixture.CreateLibraryView(collectionType: "tvshows", section: LibrarySection.Favorites);
            shell.Invoke(vm, "EnsureFavoriteRows");
            var visible = shell.Get<INotifyCollectionChanged>(vm, "VisibleFavoriteRows");
            var rows = Sequence(visible);
            Assert.Equal(2, rows.Count);
            var changes = new List<NotifyCollectionChangedAction>();
            visible.CollectionChanged += (_, e) => changes.Add(e.Action);
            shell.Set(rows[0], "Loaded", true);
            Assert.True(ReferenceEquals(rows[1], Sequence(visible).Single()));
            shell.Set(rows[0], "Error", "离线");
            shell.Set(rows[0], "Loading", true);
            shell.Set(rows[0], "Error", "");
            Assert.True(rows.SequenceEqual(Sequence(visible), ReferenceEqualityComparer.Instance));
            Assert.True(changes.SequenceEqual([NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Add]));
            return Task.CompletedTask;
        });
        Case("R-023 Emby播放时长加题材切飞牛，查询合法且实际读取收藏", async () =>
        {
            using var fixture = New(shell);
            await fixture.Load();
            SetEmbyState(fixture);
            Assert.True(await fixture.Choose(fixture.Source("b").Key));
            Assert.True(FnNasMediaAdapter.SupportsSort(fixture.Query().SortBy));
            Assert.True(fixture.Query().Filters?.IsBlank == true);
            Assert.False(fixture.Get<bool>("NoticeOpen"));
            Assert.Equal("b-favorite", fixture.Ids().Single());
            Assert.Equal(1, fixture.Transport.FavoriteBodies.Count);
            var body = JsonNode.Parse(fixture.Transport.FavoriteBodies.Single().Body)!.AsObject();
            Assert.Equal("create_time", body["sort_column"]!.GetValue<string>());
            Assert.Equal(0, fixture.Get<int>("FilterCount"));
            Assert.Equal("筛选", fixture.Get<string>("FilterTooltip"));
        });
        Case("R-023 切飞牛时排序菜单勾选与标签使用飞牛默认", async () =>
        {
            using var fixture = New(shell);
            await fixture.Load();
            SetEmbyState(fixture);
            await fixture.Choose(fixture.Source("b").Key);
            Assert.Equal(FnNasSortCatalog.Default.Value, fixture.Get<string>("SortKey"));
            Assert.Equal(FnNasSortCatalog.Default.Label, fixture.Get<string>("SortLabel"));
            Assert.Equal(FnNasSortCatalog.Default.DescendingByDefault, fixture.Get<bool>("SortDescending"));
            Assert.Equal(0, fixture.Get<int>("FilterCount"));
            Assert.Equal(4, Sequence(fixture.Invoke("SortEntries")!).Count);
        });
        Case("R-023 来回切源重算本页条件，不改既有库偏好或额外保存", async () =>
        {
            using var fixture = New(shell);
            fixture.Settings.Settings.Ui.Sort["unrelated-library"] = new LibrarySort { By = EmbySortBy.Rating, Descending = true };
            var saved = new ItemFilters();
            saved.Genres.Add("persisted");
            fixture.Settings.Settings.Ui.Filters["unrelated-library"] = saved;
            await fixture.Load();
            SetEmbyState(fixture);
            await fixture.Choose(fixture.Source("b").Key);
            await fixture.Choose(fixture.Source("a").Key);
            Assert.True(fixture.Query().Filters?.IsBlank == true);
            Assert.Equal(EmbySortBy.Name, fixture.Query().SortBy);
            Assert.False(fixture.Get<bool>("NoticeOpen"));
            Assert.Equal("a-0", fixture.Ids().Single());
            Assert.True(ReferenceEquals(saved, fixture.Settings.Settings.Ui.Filters["unrelated-library"]));
            Assert.Equal("persisted", saved.Genres.Single());
            Assert.Equal(EmbySortBy.Rating, fixture.Settings.Settings.Ui.Sort["unrelated-library"].By);
        });
        Case("R-023 切全部账号时不再向飞牛发送旧Emby条件", async () =>
        {
            using var fixture = New(shell);
            await fixture.Load();
            SetEmbyState(fixture);
            Assert.True(await fixture.Choose(null));
            Assert.False(fixture.Get<bool>("NoticeOpen"));
            Assert.Equal(2, fixture.Cards.Count);
            Assert.True(fixture.Ids().Contains("a-0"));
            Assert.True(fixture.Ids().Contains("b-favorite"));
        });
        Case("侧栏收藏仅有效换号在清空旧卡前通知一次结果切换，初载、重复选择和刷新保持静止", async () =>
        {
            using var fixture = New(shell);
            var previous = new List<string>();
            Action changing = () => previous.Add(string.Join(',', fixture.Ids()));
            fixture.Invoke("add_ResultsReset", changing);
            try
            {
                await fixture.Load();
                Assert.False(await fixture.Choose("missing"));
                Assert.False(await fixture.Choose(fixture.Source("a").Key));
                Assert.Equal(0, previous.Count);
                Assert.True(await fixture.Choose(fixture.Source("b").Key));
                Assert.Equal("a-0", previous.Single());
                Assert.False(await fixture.Choose(fixture.Source("b").Key));
                await fixture.Load(reset: false);
                await fixture.Load();
                Assert.Equal(1, previous.Count);
                Assert.True(await fixture.Choose(null));
                Assert.True(previous.SequenceEqual(["a-0", "b-favorite"]));
                Assert.Equal(2, fixture.Cards.Count);
            }
            finally { fixture.Invoke("remove_ResultsReset", changing); }
        });
        Case("R-023 账号选择复位返回记录，卡片集合保持同一对象", async () =>
        {
            using var fixture = New(shell);
            await fixture.Load();
            var cards = fixture.Get<object>("Cards");
            fixture.Request.GetType().GetProperty("ScrollOffset")!.SetValue(fixture.Request, 400d);
            fixture.Request.GetType().GetProperty("LoadedCount")!.SetValue(fixture.Request, 40);
            await fixture.Choose(fixture.Source("b").Key);
            Assert.True(ReferenceEquals(cards, fixture.Get<object>("Cards")));
            Assert.Equal(0d, fixture.Read<double>(fixture.Request, "ScrollOffset"));
            Assert.Equal(0, fixture.Read<int>(fixture.Request, "LoadedCount"));
            Assert.Equal(fixture.Source("b").Key, fixture.Read<string>(fixture.Request, "FavoriteAccountKey"));
        });
        Case("R-023 无效或重复选择不清条件、不触发HTTP", async () =>
        {
            using var fixture = New(shell);
            await fixture.Load();
            SetEmbyState(fixture);
            var requests = fixture.Transport.Requests.Count;
            Assert.False(await fixture.Choose("unknown-source"));
            Assert.False(await fixture.Choose(fixture.Source("a").Key));
            Assert.Equal(requests, fixture.Transport.Requests.Count);
            Assert.Equal("Runtime,SortName", fixture.Get<string>("SortKey"));
            Assert.Equal("old-genre", fixture.Get<ItemFilters>("Filters").Genres.Single());
        });
        Case("R-023 飞牛换来源重建标签，不沿用旧选择和题材列表", async () =>
        {
            using var fixture = New(shell, third: true);
            await fixture.Load();
            await fixture.Choose(fixture.Source("b").Key);
            await (Task)fixture.Invoke("ToggleFnNasFilterAsync")!;
            Assert.True(Genres(fixture).Contains("b-genre"));
            await fixture.Choose(fixture.Source("c").Key);
            Assert.False(fixture.Get<bool>("FnNasFilterOpen"));
            Assert.Equal(0, FilterRows(fixture).Count);
            await (Task)fixture.Invoke("ToggleFnNasFilterAsync")!;
            Assert.True(Genres(fixture).Contains("c-genre"));
            Assert.False(Genres(fixture).Contains("b-genre"));
            Assert.Equal("b,c", string.Join(',', fixture.Transport.TagHosts));
        });
        foreach (var oldFails in new[] { false, true })
            Case($"R-023 旧标签{(oldFails ? "失败" : "成功")}迟到不覆盖新来源加载状态", async () =>
            {
                using var fixture = New(shell, third: true);
                await fixture.Load();
                await fixture.Choose(fixture.Source("b").Key);
                var oldGate = fixture.Transport.HoldTags("b");
                var old = (Task)fixture.Invoke("ToggleFnNasFilterAsync")!;
                await oldGate.Entered.Task;
                await fixture.Choose(fixture.Source("c").Key);
                var newGate = fixture.Transport.HoldTags("c");
                var current = (Task)fixture.Invoke("ToggleFnNasFilterAsync")!;
                await newGate.Entered.Task;
                fixture.Transport.FailReleasedTag = oldFails;
                oldGate.Release.TrySetResult();
                await old;
                fixture.Transport.FailReleasedTag = false;
                Assert.True(fixture.Get<bool>("FnNasFilterLoading"), "旧finally不能把新请求标记结束");
                Assert.False(fixture.Get<bool>("NoticeOpen"), "旧来源失败不污染新页提示");
                Assert.Equal(0, FilterRows(fixture).Count);
                newGate.Release.TrySetResult();
                await current;
                Assert.False(fixture.Get<bool>("FnNasFilterLoading"));
                Assert.True(Genres(fixture).Contains("c-genre"));
                Assert.False(Genres(fixture).Contains("b-genre"));
            });
        foreach (var oldFails in new[] { false, true })
            Case($"R-023 新来源标签先完成，旧{(oldFails ? "失败" : "成功")}不覆盖已就绪面板", async () =>
            {
                using var fixture = New(shell, third: true);
                await fixture.Load();
                await fixture.Choose(fixture.Source("b").Key);
                var oldGate = fixture.Transport.HoldTags("b");
                var old = (Task)fixture.Invoke("ToggleFnNasFilterAsync")!;
                await oldGate.Entered.Task;
                await fixture.Choose(fixture.Source("c").Key);
                await (Task)fixture.Invoke("ToggleFnNasFilterAsync")!;
                fixture.Transport.FailReleasedTag = oldFails;
                oldGate.Release.TrySetResult();
                await old;
                fixture.Transport.FailReleasedTag = false;
                Assert.False(fixture.Get<bool>("FnNasFilterLoading"));
                Assert.False(fixture.Get<bool>("NoticeOpen"));
                Assert.True(Genres(fixture).Contains("c-genre"));
                Assert.False(Genres(fixture).Contains("b-genre"));
                Assert.Equal("c-favorite", fixture.Ids().Single());
            });
        Case("R-023 VM释放后旧标签finally仍可完成，不读取已释放取消源", async () =>
        {
            using var fixture = New(shell);
            await fixture.Load();
            await fixture.Choose(fixture.Source("b").Key);
            var gate = fixture.Transport.HoldTags("b");
            var pending = (Task)fixture.Invoke("ToggleFnNasFilterAsync")!;
            await gate.Entered.Task;
            fixture.DisposeView();
            gate.Release.TrySetResult();
            await pending;
            Assert.Equal(0, FilterRows(fixture).Count);
            Assert.False(fixture.Get<bool>("FnNasFilterLoading"));
        });
        Case("R-023 隐藏离页后标签迟到不改当前行或进度", async () =>
        {
            using var fixture = New(shell);
            await fixture.Load();
            await fixture.Choose(fixture.Source("b").Key);
            var gate = fixture.Transport.HoldTags("b");
            var pending = (Task)fixture.Invoke("ToggleFnNasFilterAsync")!;
            await gate.Entered.Task;
            fixture.Invoke("Cancel");
            gate.Release.TrySetResult();
            await pending;
            Assert.Equal(0, FilterRows(fixture).Count);
            Assert.False(fixture.Get<bool>("NoticeOpen"));
        });
        Case("Emby 电影收藏首次进入继承影片的显示设置，改写后独立保存（审计 D8）", () =>
            {
                using var fixture = new Fixture(shell, 0);
                var key = BrowsingPreferences.LibraryKey(fixture.Source("a").Connection, "library");
                fixture.Settings.Settings.Ui.Display[key] = new LibraryDisplay { View = LibraryView.Table };
                using var vm = (IDisposable)fixture.CreateLibraryView(collectionType: "movies", section: LibrarySection.Favorites);
                // 网页端电影库「收藏」与「影片」共用 «库»-1-videos 一个 settingsKey：没写过自己的收藏沿用影片的。
                Assert.Equal(LibraryView.Table, shell.Get<LibraryView>(vm, "View"));
                shell.Invoke(vm, "ApplyDisplay", new LibraryDisplay { View = LibraryView.List }, true, false);
                var sectionKey = key + "/section/Favorites";
                Assert.True(fixture.Settings.Settings.Ui.Display.ContainsKey(sectionKey), "收藏改过一次后必须独立保存");
                Assert.Equal(LibraryView.List, fixture.Settings.Settings.Ui.Display[sectionKey].View);
                Assert.Equal(LibraryView.Table, fixture.Settings.Settings.Ui.Display[key].View);
                return Task.CompletedTask;
            });
        Case("Emby 电视剧集签不继承节目签的显示设置（网页端各有 settingsKey）", () =>
        {
            using var fixture = new Fixture(shell, 0);
            var key = BrowsingPreferences.LibraryKey(fixture.Source("a").Connection, "library");
            fixture.Settings.Settings.Ui.Display[key] = new LibraryDisplay
            {
                View = LibraryView.Table,
                Fields = [LibraryField.Title, LibraryField.ProductionYear]
            };
            using var vm = (IDisposable)fixture.CreateLibraryView(collectionType: "tvshows", section: LibrarySection.Episodes);
            Assert.Equal(LibraryView.Poster, shell.Get<LibraryView>(vm, "View"));
            Assert.Equal("Title", string.Join(',', shell.Get<IReadOnlyList<LibraryField>>(vm, "Fields")));
            return Task.CompletedTask;
        });
        Case("Emby 电影收藏继承影片设置的产品能力位只有电影库为真", () =>
        {
            var emby = ServerCapabilitiesProfile.For(MediaServerKind.Emby);
            Assert.True(emby.SharesFavoritesDisplayWithItems("movies"));
            Assert.False(emby.SharesFavoritesDisplayWithItems("tvshows"));
            Assert.False(emby.SharesFavoritesDisplayWithItems("mixed"));
            foreach (var kind in new[] { MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
                Assert.False(ServerCapabilitiesProfile.For(kind).SharesFavoritesDisplayWithItems("movies"), kind + " 不继承");
            return Task.CompletedTask;
        });
    }

    private static void SetEmbyState(Fixture fixture)
    {
        fixture.Set("SortKey", "Runtime,SortName");
        fixture.Invoke("ShowSort", "播放时长", true);
        fixture.Get<ItemFilters>("Filters").Genres.Add("old-genre");
        fixture.Invoke("ShowFilterState");
        Assert.Equal(1, fixture.Get<int>("FilterCount"));
    }

    private static List<object> Sequence(object value) => ((System.Collections.IEnumerable)value).Cast<object>().ToList();
    private static List<object> FilterRows(Fixture fixture) => Sequence(fixture.Get<object>("FnNasFilterRows"));
    private static string[] Genres(Fixture fixture)
    {
        var row = FilterRows(fixture).Single(row => fixture.Read<string>(row, "Key") == "genres");
        return Sequence(fixture.Read<object>(row, "Choices")).Select(choice => fixture.Read<string>(choice, "Value")).ToArray();
    }
    private static void Case(string name, Func<Task> body) => TestHarness.Test(name, () => SingleThread.Run(body));
}
