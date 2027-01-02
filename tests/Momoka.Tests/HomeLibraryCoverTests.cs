using System.Buffers.Binary;
using System.Collections;
using System.Collections.Specialized;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using static Momoka.Tests.LibraryResumePagingTests;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class HomeLibraryCoverTests
{
    internal static void Register()
    {
        HomeLibraryCoverStaticTests.Register();
        Test("主页媒体库封面：纯文字预设不枚举或读取图片候选", () =>
        {
            var library = Library();
            library.PrimaryImageTag = "original";
            var samples = Enumerable.Range(0, 1).Select<int, EmbyItem>(_ =>
                throw new AssertionException("纯文字预设不应读取图片候选"));
            Assert.Equal(0, HomeLibraryCoverArtwork.Select(library, samples, HomeLibraryCoverPresets.Gradient).Count);
            Assert.Equal(0, HomeLibraryCoverArtwork.Select(library, samples, HomeLibraryCoverPresets.Aurora).Count);
        });
        Test("主页媒体库封面：叠卡按近期顺序取三张不同海报", () =>
        {
            var samples = Enumerable.Range(0, 12).Select(index => Sample("sample-" + index)).ToArray();
            var stack = HomeLibraryCoverArtwork.Select(Library(), samples, HomeLibraryCoverPresets.Stack);
            Assert.Equal(3, stack.Count);
            Assert.Equal(3, stack.Distinct().Count());
            Assert.True(stack.Select(picture => picture.ItemId)
                .SequenceEqual(Enumerable.Range(0, 3).Select(index => "sample-" + index)));
        });
        Test("主页媒体库封面：叠卡不足三张时用库已有封面补位", () =>
        {
            var library = Library();
            library.PosterPaths = ["path-1", "path-1", "path-2"];
            library.PrimaryImageTag = "library-poster";
            library.PrimaryImageItemId = "poster-owner";
            var stack = HomeLibraryCoverArtwork.Select(library, new[] { Sample("only") }, HomeLibraryCoverPresets.Stack);
            Assert.True(stack.SequenceEqual(new[]
            {
                new ArtworkRef("only", EmbyImageStore.Primary, "poster-only"),
                new ArtworkRef("library", EmbyImageStore.Primary, "path-1"),
                new ArtworkRef("library", EmbyImageStore.Primary, "path-2")
            }));
        });
        Test("主页媒体库封面：九宫格按既有顺序取九个不重复引用", () =>
        {
            var samples = Enumerable.Range(0, 15).Select(index => Sample("sample-" + index)).ToArray();
            var duplicated = samples.SelectMany(item => new[] { item, item }).ToArray();
            var pictures = HomeLibraryCoverArtwork.Select(Library(), duplicated, HomeLibraryCoverPresets.Wall);
            Assert.Equal(9, pictures.Count);
            Assert.Equal(9, pictures.Distinct().Count());
            Assert.True(pictures.Select(picture => picture.ItemId)
                .SequenceEqual(Enumerable.Range(0, 9).Select(index => "sample-" + index)));
        });
        Test("主页媒体库胶片流影：预缩小至胶片格，切回静态预设恢复原图档位", () =>
        {
            var film = HomeLibraryCoverPresets.TileWidth(HomeLibraryCoverPresets.FilmDrift, 208);
            Assert.Equal(41, film);
            Assert.Equal(160, EmbyImageStore.RequestWidth(film));
            Assert.Equal(32, HomeLibraryCoverPresets.TileWidth(HomeLibraryCoverPresets.FilmDrift, 32));
            foreach (var preset in new[] { HomeLibraryCoverPresets.Stack, HomeLibraryCoverPresets.Wall })
                Assert.Equal(130, HomeLibraryCoverPresets.TileWidth(preset, 208));
        });
        Test("主页媒体库封面：胶片流影最多取九张，极光山海不发图片请求", () =>
        {
            var samples = Enumerable.Range(0, 12).Select(index => Sample("dynamic-" + index)).ToArray();
            var film = HomeLibraryCoverArtwork.Select(Library(), samples, HomeLibraryCoverPresets.FilmDrift);
            Assert.Equal(9, film.Count);
            Assert.True(film.Select(image => image.ItemId)
                .SequenceEqual(Enumerable.Range(0, 9).Select(index => "dynamic-" + index)));
            var noPictures = samples.Select<EmbyItem, EmbyItem>(_ =>
                throw new AssertionException("极光山海不应枚举图片候选"));
            Assert.Equal(0, HomeLibraryCoverArtwork.Select(Library(), noPictures, HomeLibraryCoverPresets.Aurora).Count);
        });
        Test("主页媒体库封面：只接受同账号同登录代次，捕获作用域可以不同", () =>
        {
            var identity = Identity("server", "account");
            var source = new EmbySessionScope(null!, identity);
            var sameLogin = new EmbySessionScope(null!, identity);
            var staleLogin = new EmbySessionScope(null!, Identity("server", "account"));
            var otherAccount = new EmbySessionScope(null!, Identity("server", "other-account"));
            var samples = new[]
            {
                Sample("other-account", otherAccount), Sample("stale-login", staleLogin),
                Sample("unbound"), Sample("same-login", sameLogin)
            };
            var pictures = HomeLibraryCoverArtwork.Select(Library(source), samples, HomeLibraryCoverPresets.Wall);
            Assert.Equal("same-login", pictures.Single().ItemId);
            Assert.Equal(source.Key, staleLogin.Key, "同存档键也不能跨新登录复用样图");
        });
        Test("主页媒体库封面：无来源库不借用任何已登录账号的样图", () =>
        {
            var source = new EmbySessionScope(null!, Identity("server", "account"));
            var pictures = HomeLibraryCoverArtwork.Select(Library(),
                new[] { Sample("remote", source), Sample("local") }, HomeLibraryCoverPresets.Wall);
            Assert.Equal("local", pictures.Single().ItemId);
        });
        Test("主页媒体库封面：空库沿用已有库图片，过滤重复和空路径", () =>
        {
            var library = Library();
            library.PosterPaths = ["", " ", "path-1", "path-1", "path-2"];
            library.PrimaryImageTag = "library-poster";
            library.PrimaryImageItemId = "poster-owner";
            var pictures = HomeLibraryCoverArtwork.Select(library, [], HomeLibraryCoverPresets.Wall);
            Assert.True(pictures.SequenceEqual(new[]
            {
                new ArtworkRef("library", EmbyImageStore.Primary, "path-1"),
                new ArtworkRef("library", EmbyImageStore.Primary, "path-2"),
                new ArtworkRef("poster-owner", EmbyImageStore.Primary, "library-poster")
            }));
            Assert.Equal(0, HomeLibraryCoverArtwork.Select(Library(), [], HomeLibraryCoverPresets.Wall).Count);
        });
        Test("主页媒体库封面：缺图跳过空标签，继承封面仍向真实图片属主取", () =>
        {
            var sample = Sample("child");
            sample.PrimaryImageTag = "";
            sample.ImageTags = new() { [EmbyImageStore.Thumb] = "thumb-only" };
            sample.BackdropImageTags = [];
            var fallback = HomeLibraryCoverArtwork.Select(Library(), new[] { sample }, HomeLibraryCoverPresets.Stack);
            Assert.Equal(new ArtworkRef("child", EmbyImageStore.Thumb, "thumb-only"), fallback.Single());

            sample.PrimaryImageTag = "inherited";
            sample.PrimaryImageItemId = "real-owner";
            Assert.Equal(new ArtworkRef("real-owner", EmbyImageStore.Primary, "inherited"),
                HomeLibraryCoverArtwork.Select(Library(), new[] { sample }, HomeLibraryCoverPresets.Stack).Single());
        });
        Test("主页媒体库封面：四后端只产生显示引用，不改库或样本记录", () =>
        {
            foreach (var backend in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
            {
                var source = new EmbySessionScope(null!, Identity("server", "account", backend));
                var library = Library(source);
                library.PrimaryImageTag = "original-library";
                library.PosterPaths = ["original-path"];
                var sample = Sample("sample", source);
                var beforeLibrary = JsonSerializer.Serialize(library);
                var beforeSample = JsonSerializer.Serialize(sample);
                foreach (var preset in Presets)
                    HomeLibraryCoverArtwork.Select(library, new[] { sample }, preset);
                Assert.Equal(beforeLibrary, JsonSerializer.Serialize(library));
                Assert.Equal(beforeSample, JsonSerializer.Serialize(sample));
                Assert.True(ReferenceEquals(source, library.Source) && ReferenceEquals(source, sample.Source));
            }
        });
        Test("主页媒体库封面：同一身份的渐变配色跨运行保持稳定并在五组内", () =>
        {
            Assert.Equal(4, HomeLibraryCoverArtwork.PaletteIndex("library-a"));
            Assert.Equal(0, HomeLibraryCoverArtwork.PaletteIndex("library-b"));
            Assert.Equal(2, HomeLibraryCoverArtwork.PaletteIndex("媒体库"));
            foreach (var identity in Enumerable.Range(0, 100).Select(index => "account:library-" + index))
                Assert.True(HomeLibraryCoverArtwork.PaletteIndex(identity) is >= 0 and < 5);
        });
    }

    internal static int Run(string shellPath, string root)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Register();
        var shell = new ShellFixture(shellPath, root);
        var probe = Assembly.LoadFrom(shellPath).GetType("Momoka.Shell.ShellNavigationProbe", true)!;
        var transport = probe.GetNestedType("FakeTransport", BindingFlags.NonPublic)!;
        HttpClient Client(string replies, params object?[] args)
        {
            var handler = (HttpMessageHandler)Activator.CreateInstance(transport, nonPublic: true)!;
            var factory = probe.GetMethod(replies, BindingFlags.Static | BindingFlags.NonPublic)!;
            transport.GetProperty("Reply")!.SetValue(handler, factory.Invoke(null, args));
            return new HttpClient(handler) { BaseAddress = new Uri("https://home.invalid/media/") };
        }

        T Build<T>(string method, params object?[] arguments) =>
            (T)probe.GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, arguments)!;

        Test("匿名影片与媒体库保持原始字段，省略的图片为空且各次构造互不共享", () =>
        {
            var film = Build<EmbyItem>("ProbeMovie", "id", "影片", "封面", "背景", "说明");
            var expected = new EmbyItem
            {
                Id = "id",
                Name = "影片",
                Type = EmbyItemType.Movie,
                Overview = "说明",
                ImageTags = new() { ["Primary"] = "封面" },
                BackdropImageTags = ["背景"]
            };
            Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(film));
            var other = Build<EmbyItem>("ProbeMovie", "id", "影片", "封面", "背景", "说明");
            film.ImageTags.Clear();
            film.BackdropImageTags.Clear();
            Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(other));
            var bare = Build<EmbyItem>("ProbeMovie", "id", "影片", null, null, null);
            Assert.Equal(JsonSerializer.Serialize(new EmbyItem { Id = "id", Name = "影片", Type = EmbyItemType.Movie }),
                JsonSerializer.Serialize(bare));
            var library = Build<EmbyItem>("ProbeLibrary", "music", "音乐库", "music", "library");
            Assert.Equal(JsonSerializer.Serialize(new EmbyItem
            {
                Id = "music",
                Name = "音乐库",
                Type = EmbyItemType.CollectionFolder,
                CollectionType = "music",
                ImageTags = new() { ["Primary"] = "library" }
            }), JsonSerializer.Serialize(library));
        });

        Test("侧栏影片和预览库保留编号、图片及末尾音乐库", () =>
        {
            var films = Build<EmbyItem[]>("HomeMovies", "sidebar-movie-", 20, "离线影片");
            Assert.Equal(20, films.Length);
            for (var i = 0; i < films.Length; i++)
            {
                Assert.Equal("sidebar-movie-" + i, films[i].Id);
                Assert.Equal("离线影片 " + (i + 1), films[i].Name);
                Assert.Equal("poster", films[i].ImageTags["Primary"]);
                Assert.Equal("backdrop", films[i].BackdropImageTags.Single());
            }
            var libraries = Build<EmbyItem[]>("PreviewLibraries");
            Assert.Equal(14, libraries.Length);
            Assert.True(libraries.Take(13).All(item => item.CollectionType == "movies" && item.ImageTags.Count == 0));
            Assert.Equal("preview-library-13", libraries[^1].Id);
            Assert.Equal("预览音乐库", libraries[^1].Name);
            Assert.Equal("music", libraries[^1].CollectionType);
        });

        Case("主页返回探针：两套影片和封面独立，未匹配请求走标准应答，拒绝非匿名目标", async () =>
        {
            var setup = probe.GetMethod("SetHomeReturnReply", BindingFlags.Static | BindingFlags.NonPublic)!;
            HttpClient ReturnClient(string prefix, byte[] picture)
            {
                var handler = (HttpMessageHandler)Activator.CreateInstance(transport, nonPublic: true)!;
                setup.Invoke(null, [handler, prefix, picture]);
                return new HttpClient(handler) { BaseAddress = new Uri("https://home.invalid/media/") };
            }

            using var fold = ReturnClient("fold-film-", [1, 2]);
            using var cover = ReturnClient("cover-return-film-", [3, 4]);
            foreach (var (client, prefix, picture) in new[]
            {
                (fold, "fold-film-", new byte[] { 1, 2 }), (cover, "cover-return-film-", new byte[] { 3, 4 })
            })
            {
                var films = JsonSerializer.Deserialize<EmbyItem[]>(await client.GetStringAsync("Items/Latest?Limit=6"))!;
                Assert.Equal(6, films.Length);
                for (var i = 0; i < films.Length; i++)
                {
                    Assert.Equal(prefix + i, films[i].Id);
                    Assert.Equal("匿名影片 " + (i + 1), films[i].Name);
                    Assert.Equal(EmbyItemType.Movie, films[i].Type);
                    Assert.Equal("poster", films[i].ImageTags["Primary"]);
                    Assert.Equal("backdrop", films[i].BackdropImageTags.Single());
                }
                foreach (var path in new[] { "Items/1/Images/Primary", "Images/Items/Latest", "Items/1/Images/Primary" })
                {
                    using var image = await client.GetAsync(path);
                    var bytes = await image.EnsureSuccessStatusCode().Content.ReadAsByteArrayAsync();
                    Assert.True(picture.SequenceEqual(bytes));
                }
                using var fallback = JsonDocument.Parse(await client.GetStringAsync("Items?tag=/Images/"));
                Assert.Equal(2, fallback.RootElement.GetProperty("TotalRecordCount").GetInt32());
                Assert.Equal("[]", await client.GetStringAsync("Items/latest"));
                Assert.Equal("[]", await client.GetStringAsync("Items/Resume"));
            }
            try
            {
                using var unexpected = await fold.GetAsync("https://home.example/Items/Latest");
                throw new AssertionException("探针接受了非匿名目标");
            }
            catch (InvalidOperationException error) { Assert.Contains("探针拒绝真实网络目标", error.Message); }
        });
        Case("主页设置探针：排序沿用标准目录，来源按库返回总数，两者保留原分页和实时封面", async () =>
        {
            var item = Sample("movie");
            EmbyItem[] libraries = [Library()];
            byte version = 0;
            Func<byte[]> poster = () => [++version];
            using var order = Client("HomeSettingsReplies", item, poster, null);
            using var sources = Client("HomeSettingsReplies", item, poster, libraries);
            foreach (var client in new[] { order, sources })
            {
                Assert.Equal(JsonSerializer.Serialize(new[] { item }), await client.GetStringAsync("Items/Latest"));
                foreach (var path in new[] { "Items/Resume", "Shows/NextUp" })
                    Assert.Equal(JsonSerializer.Serialize(new { Items = new[] { item } }), await client.GetStringAsync(path));
                Assert.Equal("[]", await client.GetStringAsync("Items/resume"));
            }
            Assert.Equal((byte)1, (await order.GetByteArrayAsync("Images/Views")).Single());
            Assert.Equal((byte)2, (await order.GetByteArrayAsync("Images/Items/Latest")).Single());
            Assert.Equal(JsonSerializer.Serialize(new { Items = libraries, TotalRecordCount = 1 }), await sources.GetStringAsync("Images/Views"));
            foreach (var (id, total) in new[] { ("movies", 43), ("series", 55), ("mixed", 0) })
                Assert.Equal(JsonSerializer.Serialize(new { Items = Array.Empty<object>(), TotalRecordCount = total }),
                    await sources.GetStringAsync("Items?ParentId=" + id));
            using var fallback = JsonDocument.Parse(await order.GetStringAsync("Items?ParentId=movies"));
            Assert.Equal(2, fallback.RootElement.GetProperty("TotalRecordCount").GetInt32());
        });
        Case("主页探针：按路径选择图片和分页，每次请求重新取值，空分页区别于标准应答", async () =>
        {
            Func<string, byte[]> image = path => path.EndsWith("/Logo", StringComparison.Ordinal) ? [1] : [2];
            EmbyItem[] views = [Library()];
            EmbyItem[] resume = [Sample("a"), Sample("b")];
            using var client = Client("HomeReplies", image, null, resume, views);
            using var empty = Client("HomeReplies", image, null, Array.Empty<EmbyItem>(), null);
            Assert.Equal(JsonSerializer.Serialize(new { Items = views }), await client.GetStringAsync("Views"));
            Assert.Equal("[]", await client.GetStringAsync("Items/Latest"));
            Assert.Equal("[]", await client.GetStringAsync("Items/resume"));
            Assert.Equal((byte)1, (await client.GetByteArrayAsync("Items/a/Images/Logo?tag=one")).Single());
            Assert.Equal((byte)2, (await client.GetByteArrayAsync("Images/Items/Resume")).Single());
            foreach (var title in new[] { "初次读取", "重新读取" })
            {
                resume[0].Name = title;
                Assert.Equal(JsonSerializer.Serialize(new { Items = resume, TotalRecordCount = 2 }),
                    await client.GetStringAsync("Items/Resume?tag=/Images/"));
                Assert.Equal("{\"Items\":[],\"TotalRecordCount\":0}", await empty.GetStringAsync("Items/Resume"));
            }
        });
        Case("实窗样图：横竖图保持各自尺寸，透明封面、徽标和不同配色可区分", async () =>
        {
            async Task<byte[]> Image(string method, int width, int height, params object[] args)
            {
                var factory = probe.GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)
                    ?? throw new AssertionException($"找不到匿名样图入口 {method}");
                var png = await (Task<byte[]>)factory.Invoke(null, args)!;
                CheckPng(png, method, width, height);
                return png;
            }

            static void CheckPng(byte[] png, string method, int width, int height)
            {
                Assert.True(png.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }), method);
                Assert.Equal(width, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), method);
                Assert.Equal(height, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)), method);
                Assert.True(png.AsSpan()[^8..^4].SequenceEqual("IEND"u8), method);
            }

            await Image("FixtureImageAsync", 97, 151, 97, 151);
            // 沉浸式背景已退役。保留 4:3 边缘样图检查，改用封面预览仍使用的四色标边入口。
            await Image("CoverMarkedImageAsync", 1200, 900, 1200, 900, false);
            await Image("MusicCoverAsync", 480, 480, 0);
            // 轮播沿用默认宽高，浏览旅程还会传入竖图尺寸。反射调用须为可选参数占位。
            await Image("StoreCarouselPictureAsync", 1280, 720, 1, Type.Missing, Type.Missing);
            var portrait = await Image("StoreCarouselPictureAsync", 400, 600, 1, 400, 600);
            Assert.Throws<AssertionException>(() => CheckPng(portrait, "旋转后宽高不能混用", 600, 400));
            await Image("StoreCarouselPictureAsync", 1200, 900, 1, 1200, 900);
            var logo = await Image("StoreCarouselLogoAsync", 480, 140);
            var clear = await Image("CoverMarkedImageAsync", 61, 37, 61, 37, true);
            Assert.True(logo[25] == 6 && clear[25] == 6, "透明图须有 RGBA 四通道");
            var opaque = await Image("CoverMarkedImageAsync", 61, 37, 61, 37, false);
            Assert.False(clear.SequenceEqual(opaque));
            var poster = await Image("LibraryCoverFixtureAsync", 200, 300, 1);
            var next = await Image("LibraryCoverFixtureAsync", 200, 300, 2);
            Assert.False(poster.SequenceEqual(next));
            var background = await Image("StoreBackdropFixtureAsync", 1280, 720, true);
            var stripes = await Image("StoreBackdropFixtureAsync", 1280, 720, false);
            Assert.False(background.SequenceEqual(stripes));
        });
        Case("主页媒体库封面VM：仅库入口原地切换，保留其它货架且不重读元数据", async () =>
        {
            using var fixture = CoverFixture(shell);
            var home = fixture.CreateLoadingHome();
            try
            {
                await Load(shell, home);
                var shelves = Values(shell, home, "Shelves");
                var library = shell.Get<object>(home, "LibraryShelf");
                var libraryCards = Values(shell, library, "Cards");
                var otherCards = shelves.Where(shelf => !ReferenceEquals(shelf, library))
                    .SelectMany(shelf => Values(shell, shelf, "Cards")).ToArray();
                Assert.Equal(2, libraryCards.Length);
                Assert.True(otherCards.Length > 0);
                Assert.True(libraryCards.All(card => shell.Get<bool>(card, "NeedsLibraryIllustration")), "原图缺失时每个库都有本地插画");
                Assert.True(otherCards.All(card => !shell.Get<bool>(card, "NeedsLibraryIllustration")), "普通媒体条目不能套用库插画");
                Assert.True(libraryCards.Concat(otherCards).All(card => shell.Get<string?>(card, "HomeLibraryCoverPreset") is null));
                var originals = libraryCards.Select(card => JsonSerializer.Serialize(shell.Get<EmbyItem>(card, "Item"))).ToArray();
                var requests = fixture.RequestCount;
                var rowChanges = 0;
                var cardChanges = 0;
                ((INotifyCollectionChanged)shell.Get<object>(home, "Shelves")).CollectionChanged += (_, _) => rowChanges++;
                ((INotifyCollectionChanged)shell.Get<object>(library, "Cards")).CollectionChanged += (_, _) => cardChanges++;
                var ui = fixture.Settings.Settings.Ui;
                foreach (var preset in Presets)
                {
                    ui.HomeLibraryCoverOverride = true;
                    ui.HomeLibraryCoverPreset = preset;
                    shell.Invoke(home, "ApplyLibraryCovers", ui);
                    Assert.True(libraryCards.All(card => shell.Get<string?>(card, "HomeLibraryCoverPreset") == preset));
                    Assert.True(libraryCards.All(card => !shell.Get<bool>(card, "NeedsLibraryIllustration")), "手选预设优先于默认插画");
                    Assert.True(otherCards.All(card => shell.Get<string?>(card, "HomeLibraryCoverPreset") is null));
                    Assert.True(libraryCards.SequenceEqual(Values(shell, library, "Cards")));
                    Assert.True(shelves.SequenceEqual(Values(shell, home, "Shelves")));
                }
                ui.HomeLibraryCoverOverride = false;
                shell.Invoke(home, "ApplyLibraryCovers", ui);
                Assert.True(libraryCards.All(card => shell.Get<string?>(card, "HomeLibraryCoverPreset") is null));
                Assert.Equal(HomeLibraryCoverPresets.Aurora, ui.HomeLibraryCoverPreset, "关闭不清除已选风格");
                Assert.Equal(requests, fixture.RequestCount);
                Assert.Equal(0, rowChanges);
                Assert.Equal(0, cardChanges);
                Assert.True(originals.SequenceEqual(libraryCards.Select(card => JsonSerializer.Serialize(shell.Get<EmbyItem>(card, "Item")))));
            }
            finally { ((IDisposable)home).Dispose(); }
        });
        Case("主页媒体库封面VM：聚合同名库按本库来源选样图，外来设置和离页通知无效", async () =>
        {
            using var fixture = CoverFixture(shell);
            var ui = fixture.Settings.Settings.Ui;
            ui.HomeLibraryCoverOverride = true;
            ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.Wall;
            var home = fixture.CreateLoadingHome();
            try
            {
                await Load(shell, home);
                var cards = Values(shell, shell.Get<object>(home, "LibraryShelf"), "Cards");
                foreach (var card in cards)
                {
                    var item = shell.Get<EmbyItem>(card, "Item");
                    var pictures = (IReadOnlyList<ArtworkRef>)Field(card, "_homeLibraryCoverArtwork")!;
                    Assert.Equal(9, pictures.Count);
                    Assert.True(pictures.All(picture => picture.ItemId.StartsWith(item.Source!.Connection.ApiBase.Host[0] + "-", StringComparison.Ordinal)));
                }
                var requests = fixture.RequestCount;
                shell.Invoke(home, "ApplyLibraryCovers", new UiSettings());
                Assert.True(cards.All(card => shell.Get<string?>(card, "HomeLibraryCoverPreset") == HomeLibraryCoverPresets.Wall));
                shell.Invoke(home, "Cancel");
                ui.HomeLibraryCoverOverride = false;
                shell.Invoke(home, "ApplyLibraryCovers", ui);
                Assert.True(cards.All(card => shell.Get<string?>(card, "HomeLibraryCoverPreset") == HomeLibraryCoverPresets.Wall));
                Assert.Equal(requests, fixture.RequestCount);
            }
            finally { ((IDisposable)home).Dispose(); }
        });
        Case("主页媒体库封面VM：暖缓存按当前风格恢复，不联网并允许恢复原图", async () =>
        {
            using var fixture = CoverFixture(shell);
            var ui = fixture.Settings.Settings.Ui;
            var store = new BrowseSnapshotStore();
            ui.HomeLibraryCoverOverride = true;
            ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.Stack;
            var first = fixture.CreateLoadingHome(snapshots: store);
            try
            {
                await Load(shell, first);
                var stackCards = Values(shell, shell.Get<object>(first, "LibraryShelf"), "Cards");
                foreach (var card in stackCards)
                {
                    var artwork = (IReadOnlyList<ArtworkRef>)Field(card, "_homeLibraryCoverArtwork")!;
                    Assert.Equal(3, artwork.Count);
                    Assert.Equal(3, artwork.Distinct().Count());
                }
            }
            finally { ((IDisposable)first).Dispose(); }
            var requests = fixture.RequestCount;
            ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.Wall;
            var second = fixture.CreateLoadingHome(snapshots: store);
            try
            {
                Assert.True((bool)shell.Invoke(second, "RestoreSnapshot")!);
                var cards = Values(shell, shell.Get<object>(second, "LibraryShelf"), "Cards");
                Assert.True(cards.All(card => shell.Get<string?>(card, "HomeLibraryCoverPreset") == HomeLibraryCoverPresets.Wall));
                Assert.Equal(requests, fixture.RequestCount);
                ui.HomeLibraryCoverOverride = false;
                shell.Invoke(second, "ApplyLibraryCovers", ui);
                Assert.True(cards.All(card => shell.Get<string?>(card, "HomeLibraryCoverPreset") is null));
                Assert.Equal(requests, fixture.RequestCount);
            }
            finally { ((IDisposable)second).Dispose(); }
        });
        Case("主页媒体库封面VM：纯文字和极光预设即使原封面可读也不下载图片", async () =>
        {
            using var fixture = CoverFixture(shell);
            var ui = fixture.Settings.Settings.Ui;
            ui.HomeLibraryCoverOverride = true;
            ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.Gradient;
            var home = fixture.CreateLoadingHome();
            try
            {
                await Load(shell, home);
                var cards = Values(shell, shell.Get<object>(home, "LibraryShelf"), "Cards");
                foreach (var preset in new[] { HomeLibraryCoverPresets.Gradient, HomeLibraryCoverPresets.Aurora })
                {
                    ui.HomeLibraryCoverPreset = preset;
                    shell.Invoke(home, "ApplyLibraryCovers", ui);
                    var requests = fixture.RequestCount;
                    foreach (var card in cards)
                    {
                        shell.Get<EmbyItem>(card, "Item").PrimaryImageTag = "available-original";
                        await (Task)shell.Invoke(card, "EnsurePosterAsync", Task.CompletedTask)!;
                        Assert.Equal(preset, shell.Get<string?>(card, "HomeLibraryCoverPreset"));
                        Assert.Equal(0, Values(shell, card, "HomeLibraryCoverImages").Length);
                        Assert.Equal(0, ((IReadOnlyList<ArtworkRef>)Field(card, "_homeLibraryCoverArtwork")!).Count);
                    }
                    Assert.Equal(requests, fixture.RequestCount, preset + " 不读取服务器图片");
                }
            }
            finally { ((IDisposable)home).Dispose(); }
        });
        Case("主页媒体库封面VM：切风格、弃卡和账号退出撤销旧图片需求，不消费迟到任务", async () =>
        {
            using var fixture = CoverFixture(shell);
            var ui = fixture.Settings.Settings.Ui;
            ui.HomeLibraryCoverOverride = true;
            ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.Wall;
            var home = fixture.CreateLoadingHome();
            try
            {
                await Load(shell, home);
                var card = Values(shell, shell.Get<object>(home, "LibraryShelf"), "Cards")
                    .Single(value => shell.Get<EmbyItem>(value, "Item").Source!.Key == fixture.Source("a").Key);
                var pictures = (IReadOnlyList<ArtworkRef>)Field(card, "_homeLibraryCoverArtwork")!;
                var requests = fixture.RequestCount;
                foreach (var change in new[] { "preset", "abandon", "source" })
                {
                    shell.Invoke(card, "AbandonPoster");
                    shell.Invoke(card, "ApplyHomeLibraryCover", HomeLibraryCoverPresets.Wall, pictures);
                    var presentation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var loading = (Task)shell.Invoke(card, "EnsurePosterAsync", presentation.Task)!;
                    Assert.False(loading.IsCompleted, "真实需求应等待图片呈现闸门");
                    if (change == "preset")
                        shell.Invoke(card, "ApplyHomeLibraryCover", HomeLibraryCoverPresets.Gradient, Array.Empty<ArtworkRef>());
                    else if (change == "abandon") shell.Invoke(card, "AbandonPoster");
                    else fixture.RevokeHomeSource("a");
                    await loading.WaitAsync(TimeSpan.FromSeconds(2));
                    presentation.TrySetResult();
                    Assert.Equal(0, Values(shell, card, "HomeLibraryCoverImages").Length);
                    Assert.Equal(requests, fixture.RequestCount, "已撤销的呈现需求不能发出图片请求");
                }
            }
            finally { ((IDisposable)home).Dispose(); }
        });
        Case("主页媒体库封面VM：隐藏播放列表近期排仍使用库封面，不读隐藏排", async () =>
        {
            using var fixture = new Fixture(shell, 3);
            var ui = fixture.Settings.Settings.Ui;
            ui.HomeLibraryCoverOverride = true;
            ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.FilmDrift;
            var home = fixture.CreateLoadingHome();
            try
            {
                var library = ((IEnumerable)Field(home, "_libraryViews")!).Cast<EmbyItem>().First();
                library.CollectionType = "playlists";
                library.PrimaryImageTag = "playlist-cover";
                ui.HomeRows.Single(row => row.Key == HomeLayout.LibraryKey(library)).Visible = false;
                shell.Invoke(home, "BuildShelves");
                await Load(shell, home);
                var card = Values(shell, shell.Get<object>(home, "LibraryShelf"), "Cards")
                    .Single(item => HomeLayout.LibraryKey(shell.Get<EmbyItem>(item, "Item")) == HomeLayout.LibraryKey(library));
                Assert.False(fixture.Transport.HomeLatestRequests.Any(request => request.Parent == library.Id),
                    "不能为了生成封面读取隐藏排");
                var art = (IReadOnlyList<ArtworkRef>)Field(card, "_homeLibraryCoverArtwork")!;
                Assert.Equal(1, art.Count, "隐藏近期排时播放列表自带的封面仍应可用");
                Assert.Equal(new ArtworkRef(library.Id, EmbyImageStore.Primary, "playlist-cover"), art.Single());
            }
            finally { ((IDisposable)home).Dispose(); }
        });
        Case("主页媒体库封面VM：后台首次补齐库排后使用新读到的海报", async () =>
        {
            using var fixture = CoverFixture(shell);
            var ui = fixture.Settings.Settings.Ui;
            ui.HomeLibraryCoverOverride = true;
            ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.FilmDrift;
            var home = fixture.CreateLoadingHome();
            try
            {
                await (Task)shell.Invoke(home, "BackgroundRefreshAsync")!;
                var cards = Values(shell, shell.Get<object>(home, "LibraryShelf"), "Cards");
                Assert.Equal(2, cards.Length);
                foreach (var card in cards)
                    Assert.Equal(9, ((IReadOnlyList<ArtworkRef>)Field(card, "_homeLibraryCoverArtwork")!).Count,
                        "后台已发布的库排不应继续等待首读");
            }
            finally { ((IDisposable)home).Dispose(); }
        });
        Case("主页媒体库封面VM：库排落屏前不拿库自身封面凑九宫格", async () =>
        {
            using var fixture = CoverFixture(shell);
            var ui = fixture.Settings.Settings.Ui;
            ui.HomeLibraryCoverOverride = true;
            ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.Wall;
            var home = fixture.CreateLoadingHome();
            try
            {
                // 给库自己一张封面：旧路径会先把它复制成九份，等库排回来再整体重排。
                foreach (var library in ((IEnumerable)Field(home, "_libraryViews")!).Cast<EmbyItem>())
                {
                    library.PrimaryImageTag = "library-poster";
                    library.PrimaryImageItemId = library.Id;
                }
                shell.Invoke(home, "ApplyLibraryEntries", ui);
                var cards = Values(shell, shell.Get<object>(home, "LibraryShelf"), "Cards");
                Assert.Equal(2, cards.Length);
                foreach (var card in cards)
                {
                    Assert.Equal(HomeLibraryCoverPresets.Wall, shell.Get<string?>(card, "HomeLibraryCoverPreset"));
                    Assert.Equal(0, ((IReadOnlyList<ArtworkRef>)Field(card, "_homeLibraryCoverArtwork")!).Count,
                        "库排还没落屏时不能先套库自己的封面");
                }
                await Load(shell, home);
                foreach (var card in cards)
                    Assert.Equal(9, ((IReadOnlyList<ArtworkRef>)Field(card, "_homeLibraryCoverArtwork")!).Count,
                        "库排落屏后才按真实最近条目取九张");
            }
            finally { ((IDisposable)home).Dispose(); }
        });
        Case("主页媒体库胶片流影VM：落屏后才取齐最多九张不同海报", async () =>
        {
            using var fixture = CoverFixture(shell);
            var ui = fixture.Settings.Settings.Ui;
            ui.HomeLibraryCoverOverride = true;
            ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.FilmDrift;
            var home = fixture.CreateLoadingHome();
            try
            {
                foreach (var library in ((IEnumerable)Field(home, "_libraryViews")!).Cast<EmbyItem>())
                {
                    library.PrimaryImageTag = "library-poster";
                    library.PrimaryImageItemId = library.Id;
                }
                shell.Invoke(home, "ApplyLibraryEntries", ui);
                var cards = Values(shell, shell.Get<object>(home, "LibraryShelf"), "Cards");
                Assert.True(cards.All(card => shell.Get<string?>(card, "HomeLibraryCoverPreset") == HomeLibraryCoverPresets.FilmDrift));
                Assert.True(cards.All(card => ((IReadOnlyList<ArtworkRef>)Field(card, "_homeLibraryCoverArtwork")!).Count == 0),
                    "库排落屏前不应开始取胶片海报");
                await Load(shell, home);
                foreach (var card in cards)
                {
                    var art = (IReadOnlyList<ArtworkRef>)Field(card, "_homeLibraryCoverArtwork")!;
                    Assert.Equal(9, art.Count, "胶片流影应取足最多九张");
                    Assert.Equal(9, art.Distinct().Count(), "重复海报不能浪费胶片格子");
                }
            }
            finally { ((IDisposable)home).Dispose(); }
        });
        Case("主页媒体库封面VM：订阅入口走逐张海报通道，不退回合成封面", async () =>
        {
            using var fixture = CoverFixture(shell);
            var ui = fixture.Settings.Settings.Ui;
            ui.HomeLibraryCoverOverride = true;
            ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.Wall;
            var home = fixture.CreateLoadingHome();
            try
            {
                shell.Invoke(home, "ApplyLibraryEntries", ui);
                var card = Values(shell, shell.Get<object>(home, "LibraryShelf"), "Cards").First();
                var id = shell.Get<EmbyItem>(card, "Item").Id;
                var entryType = home.GetType().GetNestedType("MoviePilotLibraryEntry", BindingFlags.NonPublic)!;
                var entry = entryType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Single().Invoke([id, card, new[] { "https://images.invalid/a", "https://images.invalid/b" },
                        (Func<string, CancellationToken, Task<byte[]>>)((_, _) => Task.FromResult(Array.Empty<byte>()))]);
                ((IDictionary)Field(home, "_moviePilotLibraries")!)[id] = entry;
                shell.Invoke(home, "SyncLibraryCovers");
                Assert.Equal(HomeLibraryCoverPresets.Wall, shell.Get<string?>(card, "HomeLibraryCoverPreset"));
                Assert.True(Field(card, "_homeLibraryCoverOwnerImages") is Array { Length: 0 }, "订阅入口取图失败仍由属主提供");
                Assert.Equal(0, ((IReadOnlyList<ArtworkRef>)Field(card, "_homeLibraryCoverArtwork")!).Count);
                Assert.True(shell.Get<object>(card, "Poster") is null, "不能留下会被复制九份的合成封面");
                var failedAt = entryType.GetProperty("TileFailedAt", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
                for (var attempt = 0; attempt < 100 && (DateTime)failedAt.GetValue(entry)! == default; attempt++)
                    await Task.Delay(10);
                Assert.True((DateTime)failedAt.GetValue(entry)! != default, "坏图应走失败冷却，不能逐次刷新反复请求");
                var width = entryType.GetProperty("TileWidth", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Assert.Equal(130, (int)width.GetValue(entry)!);
                using var pending = new CancellationTokenSource();
                entryType.GetProperty("TileLifetime", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(entry, pending);
                ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.FilmDrift;
                shell.Invoke(home, "ApplyLibraryCovers", ui);
                Assert.True(pending.IsCancellationRequested, "旧尺寸的订阅图请求需要取消");
                Assert.Equal(41, (int)width.GetValue(entry)!);
                ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.Stack;
                shell.Invoke(home, "ApplyLibraryCovers", ui);
                Assert.Equal(130, (int)width.GetValue(entry)!);
            }
            finally { ((IDisposable)home).Dispose(); }
        });
        foreach (var preset in new[] { HomeLibraryCoverPresets.Stack, HomeLibraryCoverPresets.Wall, HomeLibraryCoverPresets.FilmDrift })
        {
            Case("主页订阅封面导航：" + preset + " 同连接返回在列表重读或失败时恢复已成图", async () =>
            {
                using var fixture = new SubscriptionCoverNavigationFixture(shell, preset);
                await fixture.LoadAsync();
                foreach (var failed in new[] { false, true })
                {
                    fixture.Leave();
                    fixture.Attach(ready: failed, failed: failed);
                    fixture.Return();
                    Assert.True(fixture.Images.SequenceEqual(Values(shell, fixture.Card, "HomeLibraryCoverImages"), ReferenceEqualityComparer.Instance),
                        "同一连接已显示的海报应跨真实 Cancel/TryReactivate/Use 恢复，不能退回渐变");
                    if (failed)
                    {
                        fixture.CloseNotice();
                        Assert.True(fixture.Images.SequenceEqual(Values(shell, fixture.Card, "HomeLibraryCoverImages"), ReferenceEqualityComparer.Instance),
                            "关闭失败提示不能把已保留的海报当成成功空列表清除");
                    }
                    Assert.Equal(fixture.ImageReadsBeforeLeaving, fixture.ImageReads, "暖返回应复用已成图，不依赖再次取图成功");
                }
            });
        }
        foreach (var transition in new[] { "empty", "fetch", "disconnected" })
        {
            Case("主页订阅封面导航：" + transition + " 不恢复上一批图片", async () =>
            {
                using var fixture = new SubscriptionCoverNavigationFixture(shell, HomeLibraryCoverPresets.Wall);
                await fixture.LoadAsync();
                fixture.Leave();
                if (transition == "fetch") fixture.ChangeImageFetcher();
                if (transition != "disconnected") fixture.Attach(ready: transition == "empty");
                fixture.Return();
                Assert.True(fixture.LibraryCards.All(card => Values(shell, card, "HomeLibraryCoverImages").Length == 0),
                    "成功的空列表、图片来源变化或断连必须清除旧图");
                Assert.True(shell.Get<object?>(fixture.Entry, "Tiles") is null, "失效入口应释放保留的图片");
            });
        }
        Case("主页订阅入口顺序：设置换序保留两张导航卡，普通库按账号键定位且再次发布不换卡", async () =>
        {
            using var fixture = new SubscriptionCoverNavigationFixture(shell, HomeLibraryCoverPresets.Wall);
            await fixture.LoadAsync(installImages: false);
            var original = fixture.LibraryCards;
            var ordinary = original.Single(card => !shell.Get<bool>(card, "IsNavigation"));
            var movie = original.Single(card => shell.Get<EmbyItem>(card, "Item").Id == HomeLayout.MoviePilotMovies);
            var series = original.Single(card => shell.Get<EmbyItem>(card, "Item").Id == HomeLayout.MoviePilotSeries);
            var libraryKey = HomeLayout.LibraryKey(shell.Get<EmbyItem>(ordinary, "Item"));
            fixture.Order(HomeLibraryLayout.SubscriptionLibraryKey, libraryKey);
            Assert.True(fixture.LibraryCards.SequenceEqual(new[] { movie, series, ordinary }, ReferenceEqualityComparer.Instance));
            fixture.Order(libraryKey, HomeLibraryLayout.SubscriptionLibraryKey);
            Assert.True(fixture.LibraryCards.SequenceEqual(new[] { ordinary, movie, series }, ReferenceEqualityComparer.Instance));
            fixture.Order(libraryKey, HomeLibraryLayout.SubscriptionLibraryKey);
            Assert.True(original.SequenceEqual(fixture.LibraryCards, ReferenceEqualityComparer.Instance));
            Assert.Equal(fixture.ImageReadsBeforeLeaving, fixture.ImageReads);
        });
        Case("主页订阅封面导航：离页取消请求并保留已成图，释放主页彻底清理", async () =>
        {
            using var fixture = new SubscriptionCoverNavigationFixture(shell, HomeLibraryCoverPresets.Wall);
            await fixture.LoadAsync();
            var tiles = shell.Get<object>(fixture.Entry, "Tiles");
            using var pending = new CancellationTokenSource();
            shell.Set(fixture.Entry, "TileLifetime", pending);
            fixture.Leave();
            Assert.True(pending.IsCancellationRequested, "真实离页必须取消当前订阅封面请求");
            Assert.True(shell.Get<object?>(fixture.Entry, "TileLifetime") is null, "离页后不再持有在途请求");
            Assert.True(ReferenceEquals(tiles, shell.Get<object?>(fixture.Entry, "Tiles")),
                "暂时离页保留已解码图片，供同连接返回");
            Assert.Equal(0, Values(shell, fixture.Card, "HomeLibraryCoverImages").Length, "离页应撤下卡片显示");
            fixture.DisposeHome();
            Assert.True(shell.Get<object?>(fixture.Entry, "Tiles") is null, "永久释放主页必须放掉保留图片");
            Assert.Equal(0, fixture.EntryCount, "永久释放主页必须清空订阅入口属主");
        });
        return TestHarness.Run();
    }

    private static readonly string[] Presets =
    [HomeLibraryCoverPresets.Stack, HomeLibraryCoverPresets.Wall, HomeLibraryCoverPresets.Gradient,
        HomeLibraryCoverPresets.FilmDrift, HomeLibraryCoverPresets.Aurora];

    private static EmbyItem Library(EmbySessionScope? source = null) => new()
    {
        Id = "library",
        Name = "电影",
        Type = EmbyItemType.CollectionFolder,
        CollectionType = "movies",
        Source = source
    };

    private static EmbyItem Sample(string id, EmbySessionScope? source = null) => new()
    {
        Id = id,
        Name = id,
        Type = EmbyItemType.Movie,
        Source = source,
        PrimaryImageTag = "poster-" + id,
        ImageTags = new() { [EmbyImageStore.Thumb] = "thumb-" + id },
        BackdropImageTags = ["wide-" + id]
    };

    private static EmbySessionScope.Identity Identity(string server, string account, MediaServerKind backend = MediaServerKind.Emby)
    {
        var connection = new EmbyConnection(new Uri("https://fixture.invalid/"), "placeholder", "user", "user",
            "fixture", DeviceIdentity.Create("home-cover-fixture", "test"))
        { ServerKind = backend };
        return new EmbySessionScope.Identity(new EmbyClient(null!, connection),
            new ServerProfile { Id = server, Name = "fixture" }, new AccountProfile { Id = account, Username = "user" });
    }

    private static Fixture CoverFixture(ShellFixture shell)
    {
        var fixture = new Fixture(shell, 3, secondSource: true);
        fixture.Transport.HomeLatestCount = 12;
        fixture.Transport.LatestReply = uri => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(Enumerable.Range(0, 12)
                .Select(index => Sample(uri.Host[0] + "-sample-" + index))))
        };
        return fixture;
    }

    private sealed class SubscriptionCoverNavigationFixture : IDisposable
    {
        private readonly ShellFixture _shell;
        private readonly Fixture _media;
        private readonly HistoryFixture _moviePilot = new();
        private readonly object _home;
        private readonly object _owner;
        private readonly object _subscriptions;
        private readonly Action<string> _open = _ => { };
        private bool _homeDisposed;
        internal object Card { get; private set; } = null!;
        internal object Entry { get; private set; } = null!;
        internal object[] Images { get; private set; } = [];
        internal int ImageReads { get; private set; }
        internal int ImageReadsBeforeLeaving { get; private set; }
        internal int EntryCount => ((IDictionary)Field(_home, "_moviePilotLibraries")!).Count;
        internal object[] LibraryCards => Values(_shell, _shell.Get<object>(_home, "LibraryShelf"), "Cards");

        internal SubscriptionCoverNavigationFixture(ShellFixture shell, string preset)
        {
            _shell = shell;
            _media = new Fixture(shell, 3, firstKind: MediaServerKind.Plex);
            var ui = _media.Settings.Settings.Ui;
            ui.HomeLibraryCoverOverride = true;
            ui.HomeLibraryCoverPreset = preset;
            _home = _media.CreateLoadingHome();
            foreach (var row in ui.HomeRows)
                row.Visible = row.Key is HomeLayout.Libraries or HomeLayout.Resume || HomeLayout.LibraryId(row.Key) is not null;
            shell.Invoke(_home, "BuildShelves");
            var dispatcher = _home.GetType().GetField("_dispatcher", BindingFlags.Instance | BindingFlags.NonPublic)!;
            dispatcher.SetValue(_home, DispatchProxy.Create(dispatcher.FieldType, typeof(HomeReactivationDispatcher)));
            var ownerType = _home.GetType().Assembly.GetType("Momoka.Shell.Presentation.MoviePilotHomeSubscriptions", true)!;
            _owner = Activator.CreateInstance(ownerType, nonPublic: true)!;
            _subscriptions = shell.Get<object>(_owner, "ViewModel");
            ownerType.GetEvent("Changed", BindingFlags.Instance | BindingFlags.NonPublic)!.GetAddMethod(true)!
                .Invoke(_owner, [(Action)(() => shell.Invoke(_home, "RefreshMoviePilotLibrary"))]);
            ChangeImageFetcher();
        }

        internal async Task LoadAsync(bool installImages = true)
        {
            if (!installImages) _media.Settings.Settings.Ui.HomeLibraryCoverOverride = false;
            await Load(_shell, _home);
            Attach(ready: true);
            using var data = JsonDocument.Parse("""
                {"id":1,"name":"匿名电影订阅","type":"电影","poster":"https://images.invalid/subscription"}
                """);
            var subscription = MoviePilotSubscription.Parse(data.RootElement)!;
            subscription = (MoviePilotSubscription)typeof(MoviePilotSubscription)
                .GetMethod("WithConnection", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(subscription, [_moviePilot.Service.ConnectionStamp, false, ""])!;
            var cardType = _home.GetType().Assembly.GetType("Momoka.Shell.ViewModels.MoviePilotSubscriptionCard", true)!;
            var row = Activator.CreateInstance(cardType, subscription)!;
            _shell.Invoke(row, "BindImages", _moviePilot.Service.CaptureImageFetcher());
            ((IList)_shell.Get<object>(_subscriptions, "Movies")).Add(row);
            _shell.Invoke(_home, "UseMoviePilotLibrary", _owner, _open);
            Entry = ((IDictionary)Field(_home, "_moviePilotLibraries")!)[HomeLayout.MoviePilotMovies]!;
            Card = _shell.Get<object>(Entry, "Card");
            if (!installImages) return;
            var imageType = Card.GetType().GetProperty("HomeLibraryCoverImages")!.PropertyType.GenericTypeArguments.Single();
            // 原生图片解码是系统边界；只以两个引用哨兵断言真实 VM 如何持有和重新发布已解码图片。
            Images = [RuntimeHelpers.GetUninitializedObject(imageType), RuntimeHelpers.GetUninitializedObject(imageType)];
            var tiles = Array.CreateInstance(imageType, Images.Length);
            for (var index = 0; index < Images.Length; index++) tiles.SetValue(Images[index], index);
            _shell.Set(Entry, "Tiles", tiles);
            _shell.Invoke(_home, "SyncLibraryCovers");
            Assert.True(Images.SequenceEqual(Values(_shell, Card, "HomeLibraryCoverImages"), ReferenceEqualityComparer.Instance),
                "离页前封面必须确实已发布");
            ImageReadsBeforeLeaving = ImageReads;
        }

        internal void Leave()
        {
            _shell.Invoke(_home, "Cancel");
            _shell.Invoke(_owner, "Release");
        }

        internal void Attach(bool ready, bool failed = false)
        {
            _shell.Set(_owner, "Service", _moviePilot.Service);
            _shell.Invoke(_subscriptions, "Attach", _moviePilot.Service);
            _shell.Set(_subscriptions, "IsReady", ready);
            _subscriptions.GetType().GetField("_wallListFailed", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(_subscriptions, failed);
            _shell.Set(_subscriptions, "NoticeOpen", failed);
        }

        internal void CloseNotice() => _shell.Set(_subscriptions, "NoticeOpen", false);

        internal void Order(params string[] keys)
        {
            var ui = _media.Settings.Settings.Ui;
            ui.HomeLibraryEntries = keys.Select(key => new HomeRowSetting { Key = key, Visible = true }).ToList();
            _shell.Invoke(_home, "ApplyLibraryEntries", ui);
        }

        internal void Return()
        {
            Assert.True((bool)_shell.Invoke(_home, "TryReactivate", Field(_home, "_actions"), Field(_home, "_libraryViews"),
                Field(_home, "_settings"), Field(_home, "_session"), Field(_home, "_images"), Field(_home, "_dispatcher"))!,
                "同一主页配置应走真实暖返回入口");
            _shell.Invoke(_home, "UseMoviePilotLibrary", _owner, _open);
        }

        internal void ChangeImageFetcher() => typeof(MoviePilotService)
            .GetField("_imageFetcher", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(_moviePilot.Service, new Func<string, CancellationToken, Task<byte[]>>(MissingImage));

        private Task<byte[]> MissingImage(string url, CancellationToken token)
        {
            ImageReads++;
            return Task.FromResult(Array.Empty<byte>());
        }

        internal void DisposeHome()
        {
            if (_homeDisposed) return;
            _homeDisposed = true;
            ((IDisposable)_home).Dispose();
        }

        public void Dispose()
        {
            DisposeHome();
            _shell.Invoke(_owner, "Release");
            _moviePilot.Dispose();
            _media.Dispose();
        }
    }

    private static async Task Load(ShellFixture shell, object home)
    {
        await (Task)shell.Invoke(home, "ReloadAsync")!;
        await (Task)Field(home, "_supplement")!;
    }

    private static object[] Values(ShellFixture shell, object owner, string name) =>
        ((IEnumerable)shell.Get<object>(owner, name)).Cast<object>().ToArray();

    private static object? Field(object owner, string name) =>
        owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner);

    private static void Case(string name, Func<Task> body) => Test(name, () => SingleThread.Run(body));
}
