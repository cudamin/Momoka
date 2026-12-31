using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 媒体库设置面板背后的那几件事：字段目录、按库记住的一份设置、请求参数，以及卡片上那两行字。
/// <para>
/// 这里最要紧的一条是**电视剧和电影不是同一套说法**：剧集的「年份」是区间、「播放时长」是每集多长，
/// 电影的是单值和整片。两种库共用同一份字段目录，但落到屏上的字不一样 —— 这一条单独钉住。
/// </para>
/// </summary>
internal static class LibraryDisplayTests
{
    public static void Register()
    {
        Test("媒体库设置：字段目录与网页端十四项一致", () =>
        {
            Assert.Equal("标题,IMDb 评分,影评人评分,家长评分,年份,播放时长,类型,导演,标签,工作室,宣传语,概要,播放日期,创建日期",
                string.Join(',', LibraryDisplayCatalog.Fields.Select(info => info.Label)));
            Assert.Equal(14, LibraryDisplayCatalog.Fields.Count);
        });
        Test("媒体库设置：字段要问服务器的名字照抄 ItemFields", () =>
        {
            Assert.Equal("People", LibraryDisplayCatalog.Info(LibraryField.Director).RequestField);
            Assert.Equal("Taglines", LibraryDisplayCatalog.Info(LibraryField.Tagline).RequestField);
            Assert.Equal<string?>(null, LibraryDisplayCatalog.Info(LibraryField.Title).RequestField);
            Assert.Equal<string?>(null, LibraryDisplayCatalog.Info(LibraryField.Runtime).RequestField);

            var asked = LibraryDisplayCatalog.RequestFields([LibraryField.Title, LibraryField.Director, LibraryField.Overview]);
            Assert.Equal("People,Overview,PrimaryImageAspectRatio", asked);
            Assert.DoesNotContain("CommunityRating", asked);
        });
        Test("媒体库设置：一条都没勾也要留下卡片底座", () =>
        {
            Assert.Equal("PrimaryImageAspectRatio", LibraryDisplayCatalog.RequestFields([]));
        });
        Test("媒体库设置：默认逐项显示，不自动分组到合集", () =>
        {
            var display = new LibraryDisplay();
            Assert.False(display.GroupIntoCollections);
            Assert.Equal("Title,ProductionYear", string.Join(',', display.Fields));
        });
        Test("媒体库设置：各分区默认不分组，保留原有显示字段", () =>
        {
            foreach (var section in Enum.GetValues<LibrarySection>())
            {
                var display = LibraryDisplayCatalog.DefaultFor(section);
                Assert.False(display.GroupIntoCollections, section.ToString());
                Assert.Equal(section == LibrarySection.Episodes ? "Title" : "Title,ProductionYear",
                    string.Join(',', display.Fields), section.ToString());
            }
            foreach (var (section, index) in new[]
            {
                (LibrarySection.Genres, LibraryIndexKind.Genre),
                (LibrarySection.Studios, LibraryIndexKind.Studio)
            })
            {
                var display = LibraryDisplayCatalog.DefaultFor(section, index);
                Assert.False(display.GroupIntoCollections, section.ToString());
                Assert.Equal("Title", string.Join(',', display.Fields), section.ToString());
            }
        });
        Test("媒体库设置：旧配置缺少分组字段时默认关闭", () =>
        {
            var display = System.Text.Json.JsonSerializer.Deserialize<LibraryDisplay>("{}")!;
            Assert.False(display.GroupIntoCollections);
            Assert.Equal("Title,ProductionYear", string.Join(',', display.Fields));
        });
        Test("媒体库设置：明确保存的分组开关经过归一化、复制和读写仍保留", () =>
        {
            foreach (var (grouped, json) in new[]
            {
                (true, "{\"GroupIntoCollections\":true}"),
                (false, "{\"GroupIntoCollections\":false}")
            })
            {
                var display = System.Text.Json.JsonSerializer.Deserialize<LibraryDisplay>(json)!;
                Assert.Equal(grouped, display.GroupIntoCollections);
                Assert.Equal(grouped, display.Normalized().GroupIntoCollections);
                Assert.Equal(grouped, display.Clone().GroupIntoCollections);
                var saved = System.Text.Json.JsonSerializer.Serialize(display);
                var restored = System.Text.Json.JsonSerializer.Deserialize<LibraryDisplay>(saved)!;
                Assert.Equal(grouped, restored.GroupIntoCollections);
            }
        });
        Test("媒体库设置：认不出的字段与重复项被整理掉，顺序按目录", () =>
        {
            var display = new LibraryDisplay
            {
                View = (LibraryView)99,
                CardSize = (LibraryCardSize)99,
                GroupIntoCollections = true,
                Fields = [LibraryField.Studios, LibraryField.Title, (LibraryField)77, LibraryField.Studios]
            }.Normalized();

            Assert.Equal(LibraryView.Poster, display.View);
            Assert.Equal(LibraryCardSize.Default, display.CardSize);
            Assert.Equal("Title,Studios", string.Join(',', display.Fields));
            Assert.True(display.GroupIntoCollections);
        });
        Test("媒体库设置：八档图像大小逐档变宽，默认与中同宽", () =>
        {
            var widths = Enum.GetValues<LibraryCardSize>()
                .Select(size => LibraryCardMetrics.Width(LibraryView.Poster, size)).ToArray();
            Assert.Equal(170, LibraryCardMetrics.Width(LibraryView.Poster, LibraryCardSize.Default));
            Assert.Equal(widths[(int)LibraryCardSize.Normal], widths[(int)LibraryCardSize.Default]);
            for (var index = 1; index < widths.Length; index++)
            {
                // 「中」与「默认」是同一档（网页端默认跟随应用默认，这个客户端没有第二套默认），
                // 其余每一档都要比上一档宽。
                var same = (LibraryCardSize)index is LibraryCardSize.Default;
                Assert.True(same ? widths[index] == widths[index - 1] : widths[index] > widths[index - 1],
                    $"第 {index} 档没有比上一档宽");
            }
        });
        Test("媒体库设置：七种视图各有各的高宽比", () =>
        {
            Assert.Equal(255, LibraryCardMetrics.Height(LibraryView.Poster, 170));
            Assert.Equal(170, LibraryCardMetrics.Height(LibraryView.Disc, 170));
            Assert.Equal(56, LibraryCardMetrics.Height(LibraryView.Banner, 300));
            Assert.Equal(169, LibraryCardMetrics.Height(LibraryView.Thumb, 300));
            Assert.Equal(169, LibraryCardMetrics.Height(LibraryView.Logo, 300));
        });
        Test("媒体库网格：一行铺满宽度，封面填满格子", () =>
        {
            // 1280 宽的窗口、集页 300 宽的封面：三列，剩下的宽度全摊给这三列。从前卡片钉死在 300、格子
            // 由版面自己算，300 宽的封面住着 414 宽的格子，两张之间空出 114 像素 —— 2026-10-18 用户令
            // 「封面随窗口大小变化，互相之间不要留太大的空隙」。
            var fit = LibraryCardMetrics.Fit(1198, 300);

            Assert.Equal(3, fit.Columns);
            Assert.Equal(388, fit.Cell);
            Assert.True(fit.Cell > 300, "窗口比一列宽得多，封面却还是档位宽");

            // 铺满：三列加两条缝不超过这一行给得出的宽度，差的那一点是向下取整留下的（最多列数减一像素）。
            var used = fit.Cell * fit.Columns + LibraryCardMetrics.ColumnSpacing * (fit.Columns - 1);
            Assert.True(used <= 1198, $"铺出去 {used}，比 1198 还宽");
            Assert.True(1198 - used < fit.Columns, $"右边空了 {1198 - used} 像素");
        });
        Test("媒体库网格：列数按「每列连着自己的那条缝」算，和版面同一条算术", () =>
        {
            // UniformGridLayout 数的是 floor(可用宽 / (最小宽 + 列距))：每列都要连着自己的那条缝才算塞得下，
            // 最后一列后面那条缝也算。少算这一条，这边就会比版面多认一列 —— 2026-10-18 探针里那个 521 的
            // 来由（1058 宽、拿摊出来的 342 当最小宽，这边算三列，版面只肯排两列）。
            var tight = LibraryCardMetrics.Fit(1058, 342);
            Assert.Equal(2, tight.Columns);
            Assert.Equal(521, tight.Cell);
        });
        Test("媒体库网格：窗口变宽封面跟着变宽，窗口窄过一列就缩到窗口那么宽", () =>
        {
            var narrow = LibraryCardMetrics.Fit(1018, 300);
            var wide = LibraryCardMetrics.Fit(1198, 300);
            Assert.True(wide.Cell > narrow.Cell, "窗口宽了 180 像素，封面没有跟着变宽");

            // 窗口比一列还窄：给一列、宽度就是窗口那么宽。宁可卡片小一点，也不要横向裁掉一截 ——
            // 这一页的横向滚动是关着的。
            var tiny = LibraryCardMetrics.Fit(278, 300);
            Assert.Equal(1, tiny.Columns);
            Assert.Equal(278, tiny.Cell);

            // 还没量到宽度（新建的页面在第一帧之前就把卡片建好了）：退回档位宽。
            Assert.Equal((1, 300), LibraryCardMetrics.Fit(0, 300));
            Assert.Equal((1, 300), LibraryCardMetrics.Fit(double.NaN, 300));
        });
        Test("媒体库网格：窄窗围绕目标宽选列，不把默认海报放大一档", () =>
        {
            Assert.Equal((4, 171), LibraryCardMetrics.FitWall(734, 170));
            Assert.Equal((4, 287), LibraryCardMetrics.FitWall(1198, 300));
            Assert.Equal((3, 342), LibraryCardMetrics.FitWall(1058, 342));
            Assert.Equal((1, 120), LibraryCardMetrics.FitWall(120, 170));
            Assert.Equal((1, 170), LibraryCardMetrics.FitWall(double.NaN, 170));
            Assert.Equal((1, 170), LibraryCardMetrics.FitWall(0, 170));
            // 订阅墙继续按最小宽铺排，不能跟着媒体库改成目标宽。
            Assert.Equal((3, 388), LibraryCardMetrics.Fit(1198, 300));
        });
        Test("媒体库网格：同列平滑缩放，跨列只在目标档位中点发生", () =>
        {
            Assert.Equal((3, 200), LibraryCardMetrics.FitWall(633, 170));
            Assert.Equal((4, 146), LibraryCardMetrics.FitWall(635, 170));
            Assert.Equal((4, 171), LibraryCardMetrics.FitWall(732, 170));
            Assert.Equal((4, 175), LibraryCardMetrics.FitWall(748, 170));
            foreach (var target in new[] { 80, 170, 300, 342, 540 })
                for (var available = 100; available <= 2400; available++)
                {
                    var (columns, cell) = LibraryCardMetrics.FitWall(available, target);
                    var used = cell * columns + (columns - 1) * LibraryCardMetrics.ColumnSpacing;
                    Assert.True(used <= available, $"{available}/{target}: 最后一列越出边界");
                    Assert.True(available - used < columns, $"{available}/{target}: 右侧多出空槽");
                }
        });
        Test("媒体库设置：电视节目默认查询明确关闭合集分组", () =>
        {
            foreach (var display in new[] { new LibraryDisplay(), LibraryDisplayCatalog.DefaultFor(LibrarySection.Items) })
            {
                var query = LibraryBrowse.Query("tvshows", "library-a", LibrarySection.Items, 0, 20,
                    EmbySortBy.Name, false, new(), null, display);
                Assert.Contains("GroupItemsIntoCollections=false", query.ToQueryString());
                Assert.Equal("Series", string.Join(',', query.IncludeItemTypes));
            }
        });
        Test("媒体库设置：分组只发给库内的条目查询，推荐不认这一键", () =>
        {
            var on = LibraryBrowse.Query("tvshows", "library-a", LibrarySection.Items, 0, 20,
                EmbySortBy.Name, false, new(), null, new LibraryDisplay { GroupIntoCollections = true });
            Assert.Contains("GroupItemsIntoCollections=true", on.ToQueryString());

            var off = LibraryBrowse.Query("movies", "library-b", LibrarySection.Items, 0, 20,
                EmbySortBy.Name, false, new(), null, new LibraryDisplay { GroupIntoCollections = false });
            Assert.Contains("GroupItemsIntoCollections=false", off.ToQueryString());

            var recommended = LibraryBrowse.Query("tvshows", "library-a", LibrarySection.Recommended, 0, 20,
                EmbySortBy.Name, false, new(), null, new LibraryDisplay());
            Assert.DoesNotContain("GroupItemsIntoCollections", recommended.ToQueryString());
        });
        Test("媒体库设置：查询只带勾上的字段", () =>
        {
            var display = new LibraryDisplay { Fields = [LibraryField.Title, LibraryField.Studios] };
            var query = LibraryBrowse.Query("movies", "library-a", LibrarySection.Items, 0, 20,
                EmbySortBy.Name, false, new(), null, display);
            Assert.Contains("Fields=Studios%2CPrimaryImageAspectRatio", query.ToQueryString());
            Assert.DoesNotContain("People", query.ToQueryString());
        });
        Test("媒体库设置：电影与剧集的年份说法不同", () =>
        {
            var movie = Item(EmbyItemType.Movie, year: 2019);
            var series = Item(EmbyItemType.Series, year: 2017, endYear: 2021);
            var running = Item(EmbyItemType.Series, year: 2017, status: "Continuing");

            Assert.Equal("2019", LibraryCardText.Line(movie, [LibraryField.ProductionYear]));
            Assert.Equal("2017 – 2021", LibraryCardText.Line(series, [LibraryField.ProductionYear]));
            Assert.Equal("2017 – 至今", LibraryCardText.Line(running, [LibraryField.ProductionYear]));
        });
        Test("媒体库设置：电影时长是整片，剧集时长是每集", () =>
        {
            var movie = Item(EmbyItemType.Movie, year: 2019, minutes: 132);
            var series = Item(EmbyItemType.Series, year: 2017, minutes: 45);

            Assert.Equal("2 小时 12 分", LibraryCardText.Line(movie, [LibraryField.Runtime]));
            Assert.Equal("每集 45 分钟", LibraryCardText.Line(series, [LibraryField.Runtime]));
        });
        // 封面右上角的集数角标：只认服务器明说的本地集数，而且只给剧集；只写数字，不带「集」字
        // （2026-10-25 用户令「参考 Emby 库」＋「不要加集字」）。
        Test("媒体库设置：剧集角标只写本地集数", () =>
        {
            var series = Item(EmbyItemType.Series, year: 2024);
            series.LocalEpisodeCount = 14;
            Assert.Equal("14", LibraryCardText.EpisodeCount(series));

            // 没给这个数（Emby / Jellyfin / Plex 都不给）就是空串，整颗角标收起。
            Assert.Equal("", LibraryCardText.EpisodeCount(Item(EmbyItemType.Series, year: 2024)));

            var zero = Item(EmbyItemType.Series, year: 2024);
            zero.LocalEpisodeCount = 0;
            Assert.Equal("", LibraryCardText.EpisodeCount(zero));

            // 电影就算带着同一个字段也不写：电影没有「几集」可言。
            var movie = Item(EmbyItemType.Movie, year: 2024);
            movie.LocalEpisodeCount = 14;
            Assert.Equal("", LibraryCardText.EpisodeCount(movie));
        });
        Test("媒体库设置：卡片一行按字段顺序拼，单集带集号", () =>
        {
            var movie = Item(EmbyItemType.Movie, year: 2019, minutes: 132);
            movie.CommunityRating = 8.1f;
            movie.Genres = ["剧情", "科幻", "悬疑"];
            movie.Studios = [new EmbyStudio { Name = "A24" }];
            movie.People = [new EmbyPerson { Name = "丹尼斯·维伦纽瓦", Type = "Director" }];

            var line = LibraryCardText.Line(movie,
                [LibraryField.Title, LibraryField.CommunityRating, LibraryField.ProductionYear,
                 LibraryField.Runtime, LibraryField.Genres, LibraryField.Director, LibraryField.Studios]);
            Assert.Equal("8.1  ·  2019  ·  2 小时 12 分  ·  剧情 / 科幻  ·  丹尼斯·维伦纽瓦  ·  A24", line);

            var episode = Item(EmbyItemType.Episode, year: 2016, minutes: 24);
            episode.ParentIndexNumber = 2;
            episode.IndexNumber = 5;
            Assert.Contains("S02E05", LibraryCardText.Line(episode, [LibraryField.Title, LibraryField.ProductionYear]));
        });
        Test("媒体库设置：宣传语优先于概要，两样都没勾就没有第三行", () =>
        {
            var movie = Item(EmbyItemType.Movie, year: 2019);
            movie.Taglines = ["一个人的战争"];
            movie.Overview = "简介正文";

            Assert.Equal("一个人的战争", LibraryCardText.Note(movie, [LibraryField.Overview, LibraryField.Tagline]));
            Assert.Equal("简介正文", LibraryCardText.Note(movie, [LibraryField.Overview]));
            Assert.Equal<string?>(null, LibraryCardText.Note(movie, [LibraryField.Title]));
        });
        Test("媒体库设置：表格的每一格与列头同一份宽度", () =>
        {
            var movie = Item(EmbyItemType.Movie, year: 2019);
            Assert.Equal("2019", LibraryCardText.Cell(movie, LibraryField.ProductionYear));
            Assert.Equal("科幻", LibraryCardText.Cell(Item(EmbyItemType.Movie, year: 2020, genre: "科幻"), LibraryField.Genres));
            Assert.Equal(260, LibraryTableColumns.WidthOf(LibraryField.Title));
            Assert.True(LibraryTableColumns.WidthOf(LibraryField.Overview) > LibraryTableColumns.WidthOf(LibraryField.ProductionYear));
        });
        Test("媒体库设置：一份设置存得住、读得回", () =>
        {
            var display = new LibraryDisplay
            {
                View = LibraryView.Table,
                CardSize = LibraryCardSize.Larger,
                GroupIntoCollections = false,
                Fields = [LibraryField.Title, LibraryField.Genres, LibraryField.Studios]
            };

            var json = System.Text.Json.JsonSerializer.Serialize(display);
            var back = System.Text.Json.JsonSerializer.Deserialize<LibraryDisplay>(json)!;

            Assert.Equal(LibraryView.Table, back.View);
            Assert.Equal(LibraryCardSize.Larger, back.CardSize);
            Assert.False(back.GroupIntoCollections);
            Assert.Equal("Title,Genres,Studios", string.Join(',', back.Fields));
        });
        Test("媒体库设置：电影内容、混合内容与电视剧各有一份字段表", () =>
        {
            // 用户 2026-10-19 的网页截图：电影库的影片／预告片／收藏与混合内容库的电影和节目都是二十二项，
            // 区别只在评分那一行 —— 电影叫 IMDb，混合内容与文件夹叫社区；电视剧仍是十四项。
            Assert.Equal(14, LibraryDisplayCatalog.FieldsFor(LibrarySection.Items).Count);
            Assert.Equal(22, LibraryDisplayCatalog.FieldsFor(LibrarySection.Folders).Count);
            Assert.Equal(21, LibraryDisplayCatalog.FieldsFor(LibrarySection.Episodes).Count);
            Assert.Equal(23, LibraryDisplayCatalog.FieldsFor(LibrarySection.Episodes, LibraryView.Table).Count);
            foreach (var section in new[] { LibrarySection.Items, LibrarySection.Trailers, LibrarySection.Favorites })
                Assert.Equal(22, LibraryDisplayCatalog.FieldsFor(section, collectionType: "movies").Count);
            Assert.Equal("IMDb 评分", LibraryDisplayCatalog.FieldsFor(LibrarySection.Items, collectionType: "movies")
                .Single(info => info.Field == LibraryField.CommunityRating).Label);
            Assert.Equal(22, LibraryDisplayCatalog.FieldsFor(LibrarySection.Folders, collectionType: "movies").Count);
            Assert.Equal("社区评分", LibraryDisplayCatalog.FieldsFor(LibrarySection.Folders, collectionType: "movies")
                .Single(info => info.Field == LibraryField.CommunityRating).Label);
            Assert.Equal(22, LibraryDisplayCatalog.FieldsFor(LibrarySection.Items, collectionType: "mixed").Count);
            Assert.Equal("社区评分", LibraryDisplayCatalog.FieldsFor(LibrarySection.Items, collectionType: "mixed")
                .Single(info => info.Field == LibraryField.CommunityRating).Label);
            Assert.Equal(14, LibraryDisplayCatalog.FieldsFor(LibrarySection.Items, collectionType: "tvshows").Count);
            Assert.Equal(22, LibraryDisplayCatalog.FieldsFor(LibrarySection.Genres, collectionType: "movies").Count);
            Assert.Equal(22, LibraryDisplayCatalog.FieldsFor(LibrarySection.Genres, collectionType: "mixed").Count);

            // 网页端 getAvailableFields 的 Episode 那一支先 push 剧名再 push 集号，位置在标题前面。
            Assert.Equal("标题,文件名,社区评分",
                string.Join(',', LibraryDisplayCatalog.FieldsFor(LibrarySection.Episodes).Take(3).Select(info => info.Label)));
            Assert.Equal("SeriesName", LibraryDisplayCatalog.Info(LibraryField.SeriesName).RequestField);
            Assert.Equal<string?>(null, LibraryDisplayCatalog.Info(LibraryField.EpisodeNumber).RequestField);
        });
        Test("媒体库设置：文件字段、评分名称和单集列保留各页的完整顺序", () =>
        {
            const string fileOrder = "Title,Filename,CommunityRating,CriticRating,OfficialRating,ProductionYear,"
                + "Runtime,Genres,Director,Tags,Studios,Tagline,Overview,Container,Resolution,Bitrate,FileSize,"
                + "PremiereDate,DateCreated,VideoCodec,Framerate,AudioCodec";
            const string movieLabels = "标题,文件名,IMDb 评分,影评人评分,家长评分,年份,播放时长,类型,导演,标签,工作室,"
                + "宣传语,概要,媒体容器,分辨率,比特率,文件尺寸,播放日期,创建日期,视频编解码器,帧率,音频编解码器";
            var movies = LibraryDisplayCatalog.FieldsFor(LibrarySection.Items, collectionType: "movies");
            var folders = LibraryDisplayCatalog.FieldsFor(LibrarySection.Folders, collectionType: "movies");
            var mixed = LibraryDisplayCatalog.FieldsFor(LibrarySection.Items, collectionType: "mixed");
            Assert.Equal(fileOrder, FieldOrder(movies));
            Assert.Equal(fileOrder, FieldOrder(folders));
            Assert.Equal(movieLabels, string.Join(',', movies.Select(info => info.Label)));
            Assert.Equal(movieLabels.Replace("IMDb 评分", "社区评分", StringComparison.Ordinal),
                string.Join(',', folders.Select(info => info.Label)));
            Assert.True(folders.SequenceEqual(mixed), "混合内容页应保留文件夹的字段和名称");

            var episodeOrder = fileOrder.Replace(",Tagline", "", StringComparison.Ordinal);
            Assert.Equal(episodeOrder, FieldOrder(LibraryDisplayCatalog.FieldsFor(LibrarySection.Episodes)));
            Assert.Equal("SeriesName,EpisodeNumber," + episodeOrder,
                FieldOrder(LibraryDisplayCatalog.FieldsFor(LibrarySection.Episodes, LibraryView.Table)));
            var index = LibraryDisplayCatalog.FieldsFor(LibrarySection.Genres, index: LibraryIndexKind.Genre,
                collectionType: "movies");
            Assert.Equal(new LibraryFieldInfo(LibraryField.Title, "标题", null), index.Single());

            static string FieldOrder(IEnumerable<LibraryFieldInfo> fields) =>
                string.Join(',', fields.Select(info => info.Field));
        });
        Test("媒体库设置：同一份旧偏好在各页只请求可用字段，切回后偏好仍在", async () =>
        {
            var display = System.Text.Json.JsonSerializer.Deserialize<LibraryDisplay>(
                """{"Fields":[23,22,16,15,14,12,10,1,0]}""")!.Normalized();
            const string saved = "Title,CommunityRating,Tagline,PremiereDate,Filename,Container,Resolution,SeriesName,EpisodeNumber";
            Assert.Equal(saved, string.Join(',', display.Fields));

            const string itemsPath = "/emby/Users/user/Items";
            const string genresPath = "/emby/Genres";
            const string emptyItems = """{"Items":[],"TotalRecordCount":0}""";
            using var transport = new StubTransport().Answer(itemsPath, emptyItems).Answer(genresPath, emptyItems);
            using var http = new EmbyHttp(transport);
            var client = new EmbyClient(http, new EmbyConnection(new Uri("https://fixture.invalid/emby/"),
                "fixture-token", "user", "User", "Fixture", DeviceIdentity.Create("display-fixture", "1")));

            const string movieFields = "Path,CommunityRating,Taglines,MediaSources,PremiereDate,PrimaryImageAspectRatio";
            const string episodeFields = "Path,CommunityRating,MediaSources,PremiereDate,PrimaryImageAspectRatio";
            var cases = new[]
            {
                ("movies", LibrarySection.Items, LibraryView.Poster, itemsPath, movieFields),
                ("movies", LibrarySection.Folders, LibraryView.Poster, itemsPath, movieFields + ",Status,EndDate"),
                ("tvshows", LibrarySection.Items, LibraryView.Poster, itemsPath,
                    "CommunityRating,Taglines,PremiereDate,PrimaryImageAspectRatio"),
                ("tvshows", LibrarySection.Episodes, LibraryView.Poster, itemsPath, episodeFields),
                ("tvshows", LibrarySection.Episodes, LibraryView.Table, itemsPath, "SeriesName," + episodeFields),
                ("movies", LibrarySection.Genres, LibraryView.Poster, genresPath, "PrimaryImageAspectRatio"),
                ("movies", LibrarySection.Items, LibraryView.Poster, itemsPath, movieFields)
            };
            foreach (var (collection, section, view, path, expectedFields) in cases)
            {
                display.View = view;
                var query = LibraryBrowse.Query(collection, "library-a", section, 0, 20, EmbySortBy.Name,
                    false, new(), display: display);
                await client.GetLibraryItemsAsync(collection, section, null, query, default);
                var request = new Uri(transport.SentTo(path).Last().Url);
                var fields = request.Query.TrimStart('?').Split('&')
                    .Single(pair => pair.StartsWith("Fields=", StringComparison.Ordinal));
                Assert.Equal("Fields=" + Uri.EscapeDataString(expectedFields), fields, $"{collection}/{section}/{view}");
                Assert.Equal(saved, string.Join(',', display.Fields));
            }
            Assert.Equal(cases.Length, transport.Total);
        });
        Test("媒体库设置：别的页独有的字段不在这一页生效，但换回去还在", () =>
        {
            // 文件夹页勾了「文件名」「媒体容器」、集页勾了「集号」：电视剧的「节目」页没有这几项，
            // 电影库的「影片」页有前两项（网页端电影那套本来就是二十二项），集页才有集号。
            LibraryField[] saved =
                [LibraryField.Title, LibraryField.Filename, LibraryField.Container, LibraryField.EpisodeNumber, LibraryField.ProductionYear];

            Assert.Equal("Title,ProductionYear",
                string.Join(',', LibraryDisplayCatalog.Applied(saved, LibrarySection.Items, collectionType: "tvshows")));
            Assert.Equal("Title,Filename,ProductionYear,Container",
                string.Join(',', LibraryDisplayCatalog.Applied(saved, LibrarySection.Items, collectionType: "movies")));
            Assert.Equal("Title,Filename,ProductionYear,Container",
                string.Join(',', LibraryDisplayCatalog.Applied(saved, LibrarySection.Folders)));
            Assert.Equal("Title,Filename,ProductionYear,Container",
                string.Join(',', LibraryDisplayCatalog.Applied(saved, LibrarySection.Episodes)));

            Assert.False(LibraryDisplayCatalog.Applies(LibraryField.Filename, LibrarySection.Items));
            Assert.True(LibraryDisplayCatalog.Applies(LibraryField.Filename, LibrarySection.Folders));
            Assert.True(LibraryDisplayCatalog.Applies(LibraryField.Filename, LibrarySection.Items, collectionType: "movies"));

            // 请求里也只问这一页的字段：电视剧「节目」页不该因为文件夹页勾过容器就带上 MediaSources。
            var query = LibraryBrowse.Query("tvshows", "library-a", LibrarySection.Items, 0, 20,
                EmbySortBy.Name, false, new(), null,
                new LibraryDisplay { Fields = [.. saved] });
            Assert.DoesNotContain("MediaSources", query.ToQueryString());
            Assert.DoesNotContain("SeriesName", query.ToQueryString());

            var movieQuery = LibraryBrowse.Query("movies", "library-a", LibrarySection.Items, 0, 20,
                EmbySortBy.Name, false, new(), null,
                new LibraryDisplay { Fields = [.. saved] });
            Assert.Contains("MediaSources", movieQuery.ToQueryString());

            var folderQuery = LibraryBrowse.Query("movies", "library-a", LibrarySection.Folders, 0, 20,
                EmbySortBy.Name, false, new(), null,
                new LibraryDisplay { Fields = [.. saved] });
            Assert.Contains("MediaSources", folderQuery.ToQueryString());
        });
        Test("媒体库设置：单集的剧名与集号，标题已经带过集号就不再写一遍", () =>
        {
            var episode = Item(EmbyItemType.Episode, year: 2016, minutes: 24);
            episode.SeriesName = "某剧";
            episode.ParentIndexNumber = 2;
            episode.IndexNumber = 5;

            Assert.Equal("某剧  ·  S02E05", LibraryCardText.Line(episode,
                [LibraryField.SeriesName, LibraryField.EpisodeNumber]));
            // 标题那一项在单集上写的就是 SxxExx，再勾集号只写一次。
            Assert.Equal("某剧  ·  S02E05  ·  2016", LibraryCardText.Line(episode,
                [LibraryField.SeriesName, LibraryField.EpisodeNumber, LibraryField.Title, LibraryField.ProductionYear]));
            // 表格里标题那一格是片名本身，集号那一格才是 SxxExx —— 两列说的是两件事。
            Assert.Equal("条目", LibraryCardText.Cell(episode, LibraryField.Title));
            Assert.Equal("S02E05", LibraryCardText.Cell(episode, LibraryField.EpisodeNumber));
            Assert.Equal("某剧", LibraryCardText.Cell(episode, LibraryField.SeriesName));
        });
        Test("媒体库设置：表格一行的宽度是各列之和加两侧边距", () =>
        {
            LibraryField[] fields = [LibraryField.Title, LibraryField.Genres, LibraryField.Overview];
            Assert.Equal(260d + 190d + 320d + 24d, LibraryTableColumns.TotalWidth(fields));
            Assert.True(LibraryTableColumns.WidthOf(LibraryField.SeriesName) > 0);
            Assert.True(LibraryTableColumns.WidthOf(LibraryField.EpisodeNumber) > 0);
        });
        Test("媒体库设置：表格列头可排序列与 Emby baseitemcontroller.js 的 column.sortBy 一致（审计 D10）", () =>
        {
            // 集表 23 列里 18 列可点（集号 EpisodeNumber 在网页端 sortBy: null，不可点）。
            var sortable = Enum.GetValues<LibraryField>()
                .Where(field => LibrarySortCatalog.ColumnSortBy(field) is not null).ToArray();
            Assert.Equal(
                "Title,CommunityRating,CriticRating,OfficialRating,ProductionYear,Runtime,Director,PremiereDate,"
                + "DateCreated,Filename,Container,Resolution,Bitrate,FileSize,VideoCodec,Framerate,AudioCodec,SeriesName",
                string.Join(',', sortable));
            Assert.Equal("IsFolder,Filename", LibrarySortCatalog.ColumnSortBy(LibraryField.Filename));
            Assert.Equal(LibrarySortCatalog.EpisodeOrder, LibrarySortCatalog.ColumnSortBy(LibraryField.SeriesName));
            Assert.Equal(EmbySortBy.ReleaseDate, LibrarySortCatalog.ColumnSortBy(LibraryField.PremiereDate));
            Assert.Equal(EmbySortBy.DateAdded, LibrarySortCatalog.ColumnSortBy(LibraryField.DateCreated));
            Assert.Equal("Size,SortName", LibrarySortCatalog.ColumnSortBy(LibraryField.FileSize));
            Assert.Equal("TotalBitrate,SortName", LibrarySortCatalog.ColumnSortBy(LibraryField.Bitrate));
            Assert.Equal("AudioCodec,SortName", LibrarySortCatalog.ColumnSortBy(LibraryField.AudioCodec));
            foreach (var field in new[] { LibraryField.Genres, LibraryField.Tags, LibraryField.Studios,
                LibraryField.Tagline, LibraryField.Overview, LibraryField.EpisodeNumber })
                Assert.Null(LibrarySortCatalog.ColumnSortBy(field));

            // 除音频编解码器（网页端排序菜单也不收它，只在列头有）外，每个列头排序键都能在集页的排序菜单里
            // 找到同一项 —— 这样列头点的排序与菜单是同一套标签、默认方向。
            var episode = LibrarySortCatalog.For("tvshows", LibrarySection.Episodes, new Version(4, 10, 3, 0))
                .Select(option => option.Value).ToHashSet();
            foreach (var field in sortable.Where(field => field != LibraryField.AudioCodec))
                Assert.True(episode.Contains(LibrarySortCatalog.ColumnSortBy(field)!), field.ToString());
        });
    }

    private static EmbyItem Item(string type, int year, int minutes = 0, int? endYear = null, string? status = null,
        string? genre = null) => new()
        {
            Id = "item-" + type,
            Name = "条目",
            Type = type,
            ProductionYear = year,
            PremiereDate = new DateTimeOffset(year, 5, 1, 0, 0, 0, TimeSpan.Zero),
            EndDate = endYear is { } until ? new DateTimeOffset(until, 5, 1, 0, 0, 0, TimeSpan.Zero) : null,
            Status = status,
            RunTimeTicks = minutes * 60L * 10_000_000L,
            Genres = genre is null ? [] : [genre]
        };
}
