using System.Globalization;
using Momoka.Emby;
using Momoka.Theming;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// Every string and list the 详情页 draws, asserted here rather than on screen.
/// <para>
/// <see cref="ItemDetail"/>'s own class comment says it was split out of the page so that the test
/// project — which references the core assembly and nothing UI — could reach it, and names the WinForms
/// version's untested display helpers as the thing being avoided. It was then left with no tests of its
/// own for the whole of the WinUI rewrite. These are those tests, written while the page moved to MVVM:
/// the view model calls exactly these functions, so a page that renders the wrong subtitle now fails
/// here instead of after a build, a launch and a click.
/// </para>
/// </summary>
internal static class ItemDetailTests
{
    private const long Minute = 60 * 10_000_000L;

    public static void Register()
    {
        RegisterHeadings();
        RegisterFacts();
        RegisterHeaderFacts();
        RegisterSources();
        RegisterCast();
        RegisterEpisodes();
        RegisterMissing();
        RegisterMediaInfo();
        RegisterHero();
        RegisterProse();
    }

    /// <summary>
    /// 刮削来的那段简介收拾成什么样。屏上的病例是「地球之夜」那一条：句号后面空出六个字宽的空当，看着像排错了
    /// （2026-09-05 在主页轮播上拍到）。
    /// </summary>
    private static void RegisterProse()
    {
        Test("简介：句子之间那几格排版空白收干净，两个汉字之间不留空格", () =>
        {
            // 中文简介里常见的两种排版空白：段首两个全角空格，和句号后面几个半角空格。
            Assert.Equal(
                "本片由五个小故事组成。洛杉矶的夜里，一个女孩开着车。",
                ItemDetail.Prose("本片由五个小故事组成。　　洛杉矶的夜里，一个女孩开着车。"));

            Assert.Equal(
                "遭遇。洛杉矶",
                ItemDetail.Prose("  遭遇。      洛杉矶  "));

            // 西文那一侧照旧留一个空格 —— 并掉就把两个词粘成了一个。
            Assert.Equal("Night on Earth", ItemDetail.Prose("Night   on \t Earth"));

            // 一侧是汉字、一侧是拉丁字母时也留着：「S01E02 第一集」并起来读不出分界。
            Assert.Equal("S01E02 第一集", ItemDetail.Prose("S01E02   第一集"));
        });

        Test("简介：段落照原样留着，空行最多留一个", () =>
        {
            Assert.Equal("第一段。\n第二段。", ItemDetail.Prose("第一段。\r\n第二段。"));
            Assert.Equal("第一段。\n\n第二段。", ItemDetail.Prose("第一段。\n\n\n\n第二段。"));

            // 整段前后的空行和空白一概不留。
            Assert.Equal("只有一句。", ItemDetail.Prose("\n\n  只有一句。  \n\n"));
            Assert.Equal("", ItemDetail.Prose(null));
            Assert.Equal("", ItemDetail.Prose("   \n\t \n "));
        });

        Test("简介：轮播那一档把段落也并成一行", () =>
        {
            // 那条带只给两行，一个段落换行在两行的格子里就是白占掉一行。
            Assert.Equal("第一段。第二段。", ItemDetail.ProseLine("第一段。\n\n第二段。"));
            Assert.Equal("A line. Another line.", ItemDetail.ProseLine("A line.\nAnother line."));
            Assert.Equal("", ItemDetail.ProseLine(null));

            // 轮播那一句问的就是这个函数（HomeCarousel.Synopsis），所以这里连它一起钉住。
            var item = new EmbyItem
            {
                Type = EmbyItemType.Movie,
                Overview = "本片由五个小故事组成。　　洛杉矶。\n\n第二段。"
            };

            Assert.Equal("本片由五个小故事组成。洛杉矶。第二段。", HomeCarousel.Synopsis(item));
        });
    }

    private static void RegisterHeadings()
    {
        Test("详情：单集挂在剧名下，集号与集名在第二行", () =>
        {
            var episode = Episode("旅途的终点", season: 1, number: 2, series: "葬送的芙莉莲");

            // The show is where the reader thinks they are, so it gets the headline.
            Assert.Equal("葬送的芙莉莲", ItemDetail.Title(episode));

            // The card/table code and the prose line both use the zero-padded SxxExx form.
            Assert.Equal("S01E02 - 旅途的终点", ItemDetail.Subline(episode));
            Assert.Equal("S01E02", episode.EpisodeCode);
        });

        Test("详情：缺少集号的单集退回集名，不留一个空的连字符", () =>
        {
            var episode = Episode("特别篇", season: null, number: null, series: "某剧");
            Assert.Equal("特别篇", ItemDetail.Subline(episode));
        });

        Test("详情：单集的标题点得动，去的是那部剧", () =>
        {
            var episode = new EmbyItem
            {
                Id = "ep7",
                Name = "逮捕才干的律师",
                Type = EmbyItemType.Episode,
                SeriesId = "series1",
                SeriesName = "99.9刑事专业律师",
                SeasonId = "season2",
                SeasonName = "第二季"
            };

            // 剧，不是季 ——「点击剧名之后应该进[入]剧页面而不是季页面，季页面只能通过[「全部剧季」那一格]进入」。
            // 屏上那行字写的是剧名，落点就得是那部剧；季有它自己的入口。只有 Id 和 Type 必须对（开出来的页面
            // 按 id 重新取），名字捎着走是为了让悬停提示说得出去哪儿。
            var series = ItemDetail.TitleTarget(episode);
            Assert.Equal("series1", series?.Id);
            Assert.Equal(EmbyItemType.Series, series?.Type);
            Assert.Equal("99.9刑事专业律师", series?.Name);

            // 没有季的剧（集是平铺的）走的是同一条路 —— 从前这里是「先挑季、挑不到才退回剧」的那半边。
            var loose = ItemDetail.TitleTarget(new EmbyItem
            {
                Id = "ep7",
                Name = "某集",
                Type = EmbyItemType.Episode,
                SeriesId = "series1",
                SeriesName = "某剧"
            });
            Assert.Equal("series1", loose?.Id);
            Assert.Equal(EmbyItemType.Series, loose?.Type);
            Assert.Equal("某剧", loose?.Name);

            // 季页的头行自 2026-11-02 起写剧名（「把季页面的剧名和季度的字体大小还有位置互换」），
            // 所以季也要能点回剧页面。
            var season = ItemDetail.TitleTarget(new EmbyItem
            {
                Id = "season2",
                Name = "第二季",
                Type = EmbyItemType.Season,
                SeriesId = "series1",
                SeriesName = "99.9刑事专业律师"
            });
            Assert.Equal("series1", season?.Id);
            Assert.Equal(EmbyItemType.Series, season?.Type);
            Assert.Equal("99.9刑事专业律师", season?.Name);

            // Nowhere to go disables the button rather than navigating to a page that cannot load: a movie's
            // headline is the movie, and an orphaned episode has no parent to name.
            Assert.Null(ItemDetail.TitleTarget(new EmbyItem { Id = "m1", Type = EmbyItemType.Movie }));
            Assert.Null(ItemDetail.TitleTarget(new EmbyItem { Id = "ep7", Type = EmbyItemType.Episode }));
            Assert.Null(ItemDetail.TitleTarget(new EmbyItem { Id = "s1", Type = EmbyItemType.Season }));

            // 只有季的 id、没有剧的 id：不给链接，也不偷偷退回季 —— 那一行字说的是剧。
            Assert.Null(ItemDetail.TitleTarget(new EmbyItem
            {
                Id = "ep7",
                Name = "某集",
                Type = EmbyItemType.Episode,
                SeasonId = "season2",
                SeasonName = "第二季"
            }));
        });

        Test("详情：电影第二行是类型，季退回剧名", () =>
        {
            var movie = new EmbyItem { Name = "你的名字", Type = EmbyItemType.Movie, Genres = ["动画", "爱情", "奇幻"] };
            Assert.Equal("动画  ·  爱情  ·  奇幻", ItemDetail.Subline(movie));

            var season = new EmbyItem { Name = "第一季", Type = EmbyItemType.Season, SeriesName = "葬送的芙莉莲" };
            Assert.Equal("葬送的芙莉莲", ItemDetail.Subline(season));

            // Nothing to say is an empty string, which is what the page hides the row on.
            Assert.Equal("", ItemDetail.Subline(new EmbyItem { Name = "无信息", Type = EmbyItemType.Movie }));
        });

        // 那一行里的类型现在一个一个点得动（详情页上一个类型是一格「这个类型下的全部影片和剧集」）。屏上那一行
        // 由这一份列表搭出来，而整行的字仍旧由 Subline 给 —— 两处必须是同一批、同一个顺序、同一个上限。
        Test("详情：那一行的类型是可点的一份列表，和整行的字对得上", () =>
        {
            var movie = new EmbyItem { Name = "你的名字", Type = EmbyItemType.Movie, Genres = ["动画", "爱情", "奇幻"] };
            Assert.Equal("动画,爱情,奇幻", string.Join(',', ItemDetail.SublineGenres(movie)));
            Assert.Equal(string.Join("  ·  ", ItemDetail.SublineGenres(movie)), ItemDetail.Subline(movie));

            // 超过六个截到六个，两处截的是同一批 —— 屏上那一行和点得动的那几个不能各说各话。
            var many = new EmbyItem
            {
                Name = "类型很多",
                Type = EmbyItemType.Movie,
                Genres = ["一", "二", "三", "四", "五", "六", "七", "八"]
            };
            Assert.Equal(6, ItemDetail.SublineGenres(many).Count);
            Assert.Equal(string.Join("  ·  ", ItemDetail.SublineGenres(many)), ItemDetail.Subline(many));

            // 单集页那一行是「S01E02 - 集名」，没有类型可点；季页只剩剧名的那一档同理。空表示「照旧画一行字」。
            var episode = new EmbyItem
            {
                Name = "旅途的终点",
                Type = EmbyItemType.Episode,
                ParentIndexNumber = 1,
                IndexNumber = 2,
                Genres = ["动画"]
            };
            Assert.Equal(0, ItemDetail.SublineGenres(episode).Count);
            Assert.Equal(0, ItemDetail.SublineGenres(
                new EmbyItem { Name = "第一季", Type = EmbyItemType.Season, SeriesName = "葬送的芙莉莲" }).Count);
        });

        // 评分那一条搬走了：两个槽各画什么、怎么格式化，规则和它的单测都在 ItemScore / EmbyTests 那边（「详情评分：…」
        // 那一族）。这里从前那一条只问 CommunityRating 怎么格式化，行为一字不改地搬了过去。
    }

    /// <summary>
    /// 顶部悬浮栏副标题那一行（2026-11-16 用户令「评分、类型、播出日期、时长」）：顺序照用户点名的四样，
    /// 单集／季在前面带上集号或季名，电影和剧不重复片名，缺哪一段就跳哪一段。
    /// </summary>
    private static void RegisterHeaderFacts()
    {
        Test("悬浮栏：单集带集号，随后是评分、类型、首播日期与时长", () =>
        {
            var premiere = new DateTimeOffset(2016, 4, 17, 0, 0, 0, TimeSpan.FromHours(9));
            var episode = new EmbyItem
            {
                Name = "旅途的终点",
                Type = EmbyItemType.Episode,
                ParentIndexNumber = 1,
                IndexNumber = 2,
                CommunityRating = 8.44f,
                Genres = ["动画", "奇幻", "冒险", "剧情"],
                PremiereDate = premiere,
                RunTimeTicks = 46 * Minute
            };

            var parts = ItemDetail.HeaderFacts(episode).Split("  ·  ");
            Assert.Equal(5, parts.Length);
            Assert.Equal("S01E02 - 旅途的终点", parts[0]);
            Assert.Equal("8.4 分", parts[1]);
            Assert.Equal("动画 / 奇幻 / 冒险", parts[2]);
            Assert.Equal(premiere.ToLocalTime().ToString("yyyy/M/d", CultureInfo.InvariantCulture), parts[3]);
            Assert.Equal("46 分钟", parts[4]);
        });

        Test("悬浮栏：电影与剧不重复片名，缺的段直接跳过", () =>
        {
            var movie = new EmbyItem { Type = EmbyItemType.Movie, ProductionYear = 2016, Genres = ["动画"] };
            Assert.Equal("动画  ·  2016", ItemDetail.HeaderFacts(movie));

            var yearOnly = new EmbyItem { Type = EmbyItemType.Movie, ProductionYear = 2016 };
            Assert.Equal("2016", ItemDetail.HeaderFacts(yearOnly));

            Assert.Equal("", ItemDetail.HeaderFacts(new EmbyItem { Type = EmbyItemType.Movie, Name = "无信息" }));
        });

        Test("悬浮栏：季页前一段是季名，评分、类型、日期与时长取那部剧的", () =>
        {
            var series = new EmbyItem
            {
                Type = EmbyItemType.Series,
                ProductionYear = 2020,
                CommunityRating = 9,
                Genres = ["动画", "奇幻"],
                RunTimeTicks = 24 * Minute
            };

            Assert.Equal("第二季  ·  9 分  ·  动画 / 奇幻  ·  2020  ·  24 分钟",
                ItemDetail.HeaderFacts(series, "第二季"));
        });
    }

    private static void RegisterFacts()
    {
        Test("详情：首播日期胜过年份，两者都没有时也有其他片段", () =>
        {
            var precise = new EmbyItem
            {
                Type = EmbyItemType.Movie,
                ProductionYear = 2016,
                PremiereDate = new DateTimeOffset(2016, 8, 26, 0, 0, 0, TimeSpan.FromHours(9)),
                RunTimeTicks = 106 * Minute,
                OfficialRating = "PG-13"
            };

            var parts = ItemDetail.FactParts(precise).ToList();
            Assert.Equal(3, parts.Count);
            Assert.Contains("2016", parts[0], "首播日期在前，且带月日");
            Assert.Equal("1 小时 46 分", parts[1]);
            Assert.Equal("PG-13", parts[2]);

            var yearOnly = new EmbyItem { Type = EmbyItemType.Movie, ProductionYear = 2016 };
            Assert.Equal("2016", ItemDetail.Facts(yearOnly));
            Assert.Equal("", ItemDetail.Facts(new EmbyItem { Type = EmbyItemType.Movie }));
        });

        Test("详情：季数只出现在剧集页", () =>
        {
            var series = new EmbyItem { Type = EmbyItemType.Series, ProductionYear = 2023, ChildCount = 2 };
            Assert.Equal("2023  ·  共 2 季", ItemDetail.Facts(series));

            // A movie with a ChildCount (extras, versions) must not be described as having seasons.
            var movie = new EmbyItem { Type = EmbyItemType.Movie, ProductionYear = 2023, ChildCount = 2 };
            Assert.Equal("2023", ItemDetail.Facts(movie));
        });

        Test("详情：这一行读到的每个字段，详情查询都点了名", () =>
        {
            // Emby gates all of them. A request whose Fields does not name a field gets the item back
            // without it, so 「服务器没有这条数据」 and 「我们没有要」 look exactly the same on screen —
            // verified against the live server, which returned an empty studio list and no EndDate for a
            // show that has both. Dropping a name here would quietly shorten the facts line, and nothing
            // else in this project would notice.
            var fields = EmbyFields.Detail.Split(',', StringSplitOptions.TrimEntries);

            string[] read =
                ["ProductionYear", "PremiereDate", "EndDate", "Studios", "OfficialRating", "CommunityRating", "ChildCount"];

            foreach (var field in read)
                Assert.True(fields.Contains(field), $"详情查询漏了 {field}，对应的那一段会无声地消失");
        });

        Test("详情：剧集写年份区间，电影写首播日", () =>
        {
            // 99.9 as the live server sends it: began 2016, ended 2018-03-11.
            var ended = new EmbyItem
            {
                Type = EmbyItemType.Series,
                ProductionYear = 2016,
                PremiereDate = new DateTimeOffset(2016, 4, 17, 0, 0, 0, TimeSpan.FromHours(9)),
                EndDate = new DateTimeOffset(2018, 3, 11, 0, 0, 0, TimeSpan.FromHours(9))
            };
            Assert.Equal("2016 – 2018", ItemDetail.Years(ended));

            // Still on the air: no second year to print, and 「2016 –」 would only look truncated.
            var running = new EmbyItem { Type = EmbyItemType.Series, ProductionYear = 2016 };
            Assert.Equal("2016", ItemDetail.Years(running));

            // One year start to finish. The range would read 「2018 – 2018」.
            var oneYear = new EmbyItem
            {
                Type = EmbyItemType.Series,
                ProductionYear = 2018,
                EndDate = new DateTimeOffset(2018, 12, 20, 0, 0, 0, TimeSpan.FromHours(9))
            };
            Assert.Equal("2018", ItemDetail.Years(oneYear));

            // A show whose year is only in the premiere date still gets a segment.
            var premiereOnly = new EmbyItem
            {
                Type = EmbyItemType.Series,
                PremiereDate = new DateTimeOffset(2016, 4, 17, 0, 0, 0, TimeSpan.FromHours(9))
            };
            Assert.Equal("2016", ItemDetail.Years(premiereOnly));
            Assert.Equal("", ItemDetail.Years(new EmbyItem { Type = EmbyItemType.Series }));

            var movie = new EmbyItem
            {
                Type = EmbyItemType.Movie,
                ProductionYear = 2016,
                PremiereDate = new DateTimeOffset(2016, 8, 26, 0, 0, 0, TimeSpan.FromHours(9)),
                EndDate = new DateTimeOffset(2018, 3, 11, 0, 0, 0, TimeSpan.FromHours(9))
            };
            Assert.Contains("2016/8/2", ItemDetail.Years(movie), "电影仍然写到日，且不受 EndDate 影响");
        });

        Test("详情：制作方只取第一个，且不写在单集页上", () =>
        {
            var series = new EmbyItem
            {
                Type = EmbyItemType.Series,
                ProductionYear = 2016,
                EndDate = new DateTimeOffset(2018, 3, 11, 0, 0, 0, TimeSpan.FromHours(9)),
                OfficialRating = "KR-15",
                ChildCount = 2,
                Studios = [new EmbyStudio { Name = "TBS" }, new EmbyStudio { Name = "Netflix" }]
            };
            Assert.Equal("TBS", ItemDetail.Studio(series));
            Assert.Equal("2016 – 2018  ·  TBS  ·  KR-15  ·  共 2 季", ItemDetail.Facts(series));

            // An empty first entry is a metadata gap, not the studio's name.
            Assert.Equal("TBS", ItemDetail.Studio(new EmbyItem
            {
                Type = EmbyItemType.Movie,
                Studios = [new EmbyStudio { Name = "  " }, new EmbyStudio { Name = "TBS" }]
            }));

            var episode = Episode("第七集", 2, 7, "99.9");
            episode.Studios.Add(new EmbyStudio { Name = "TBS" });
            Assert.Equal("", ItemDetail.Studio(episode));
            Assert.Equal("", ItemDetail.Facts(new EmbyItem { Type = EmbyItemType.Movie }));
        });

        Test("详情：播放按钮说出续播位置，否则说出集号", () =>
        {
            Assert.Equal("播放", ItemDetail.PlayText(null));

            var fresh = Episode("第一集", 1, 1, "某剧");
            Assert.Equal("播放 S01E01", ItemDetail.PlayText(fresh));

            var movie = new EmbyItem { Name = "电影", Type = EmbyItemType.Movie };
            Assert.Equal("播放", ItemDetail.PlayText(movie));

            var resumed = new EmbyItem
            {
                Name = "电影",
                Type = EmbyItemType.Movie,
                RunTimeTicks = 100 * Minute,
                UserData = new EmbyUserData { PlaybackPositionTicks = 20 * Minute + 34 * 10_000_000L }
            };
            Assert.True(resumed.HasResumePosition);
            Assert.Equal("继续播放 20:34", ItemDetail.PlayText(resumed));
        });

        Test("详情：只看了几秒或快看完的不算续播", () =>
        {
            // The resume clock is what makes 从头开始 a second button rather than a toggle, so a position
            // the server kept but nobody would want back must not produce one.
            var barelyStarted = new EmbyItem
            {
                Type = EmbyItemType.Movie,
                RunTimeTicks = 100 * Minute,
                UserData = new EmbyUserData { PlaybackPositionTicks = 2_000_000L }
            };
            Assert.Equal("播放", ItemDetail.PlayText(barelyStarted));

            var nearlyDone = new EmbyItem
            {
                Type = EmbyItemType.Movie,
                RunTimeTicks = 100 * Minute,
                UserData = new EmbyUserData { PlaybackPositionTicks = 9_990 * Minute / 100 }
            };
            Assert.Equal("播放", ItemDetail.PlayText(nearlyDone));
        });

        Test("详情：剩余时间说给紧凑版式的进度条，取整到分钟", () =>
        {
            // 没有断点就没有进度条可配，null 让那一行跟着一起不画。
            Assert.Null(ItemDetail.Remaining(null));
            Assert.Null(ItemDetail.Remaining(new EmbyItem { Type = EmbyItemType.Movie }));
            Assert.Null(ItemDetail.Remaining(new EmbyItem { Type = EmbyItemType.Movie, RunTimeTicks = 100 * Minute }));

            // 还剩 23 分钟的一集 —— 参考图上「剩余10分钟」那一行的算法。
            var episode = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                RunTimeTicks = 33 * Minute,
                UserData = new EmbyUserData { PlaybackPositionTicks = 10 * Minute }
            };
            Assert.Equal("剩余 23 分钟", ItemDetail.Remaining(episode));

            // 只剩半分钟多的也还有一句话：四舍五入到分钟。快过 99.5% 的那一段不算续播（上面那条测过），
            // 所以「剩余 0 分钟」在真实的断点上到不了，给 1 的那道保险是给四舍五入的边拦着的。
            var almostOver = new EmbyItem
            {
                Type = EmbyItemType.Movie,
                RunTimeTicks = 100 * Minute,
                UserData = new EmbyUserData { PlaybackPositionTicks = 99 * Minute + 24 * 10_000_000L }
            };
            Assert.Equal("剩余 1 分钟", ItemDetail.Remaining(almostOver));

            // 没有片长（服务器没给）的这一档同样不画。
            var noRuntime = new EmbyItem
            {
                Type = EmbyItemType.Movie,
                UserData = new EmbyUserData { PlaybackPositionTicks = 10 * Minute }
            };
            Assert.Null(ItemDetail.Remaining(noRuntime));
        });

        Test("详情：视频行在没有媒体源时是空的，剧集页因此不显示它", () =>
        {
            Assert.Equal("", ItemDetail.VideoLine(null));

            var source = new MediaSource
            {
                Container = "mkv",
                Size = 9_010_000_000L,
                MediaStreams = [new MediaStream { Index = 0, Type = "Video", Height = 1080, Codec = "hevc" }]
            };
            Assert.Equal("视频：  8.4 GB  ·  1080p  ·  HEVC", ItemDetail.VideoLine(source));

            // 名字里写明的 x264/x265 也进这一行 —— 详情页与播放页共用同一条读数。
            var hinted = new MediaSource
            {
                Name = "1080p x265",
                MediaStreams = [new MediaStream { Index = 0, Type = "Video", Height = 1080, Codec = "hevc" }]
            };
            Assert.Equal("视频：  1080p  ·  x265", ItemDetail.VideoLine(hinted));

            // A source the server sent no streams for has nothing to say, not a bare 「视频：」 label.
            Assert.Equal("", ItemDetail.VideoLine(new MediaSource()));
        });

        Test("详情：自动一行说出会选中哪条轨，不知道时说明由谁决定", () =>
        {
            Assert.Equal("自动 · 日语 · AAC", ItemDetail.AutoLabel("日语 · AAC"));
            Assert.Equal("自动（由 mpv 决定）", ItemDetail.AutoLabel(null));
            Assert.Equal("自动（由 mpv 决定）", ItemDetail.AutoLabel("   "));
        });

        Test("详情：服务器发来的原样报文能读进来，工作室的数字 Id 不会拖垮整页", () =>
        {
            // Trimmed from a real 「99.9 刑事专业律师」 response. Emby types an item's own Id as a string but a
            // studio's (and a genre's) as a JSON number; a DTO that declared those as string threw mid-parse
            // and blanked the whole detail page, with nothing but a warning in the log to say why. The fix is
            // to not map them at all, and this payload is here to keep it that way.
            const string json = """
                {"Name":"99.9 刑事专业律师","Id":"5687","PremiereDate":"2016-04-17T00:00:00.0000000Z",
                 "OfficialRating":"KR-15","Genres":["犯罪"],"CommunityRating":7.3,"RunTimeTicks":27600000000,
                 "ProductionYear":2016,"ParentId":"5","Type":"Series","Studios":[{"Name":"TBS","Id":4738}],
                 "GenreItems":[{"Name":"犯罪","Id":1077}],"TagItems":[],"ChildCount":2,"Status":"Ended",
                 "EndDate":"2018-03-11T00:00:00.0000000Z"}
                """;

            var item = System.Text.Json.JsonSerializer.Deserialize<EmbyItem>(json, EmbyHttp.Json);
            Assert.NotNull(item);
            Assert.Equal("TBS", ItemDetail.Studio(item!));
            Assert.Equal("2016 – 2018  ·  TBS  ·  46 分钟  ·  KR-15  ·  共 2 季", ItemDetail.Facts(item!));
        });
    }

    private static void RegisterSources()
    {
        Test("媒体源：名字优先，其次文件名，都没有才说默认；名字后面不再拖画质", () =>
        {
            // Container 留在夹具里：这一行曾经以「· MKV」结尾（「媒体源的选项太长了」，2026-09-13 摘掉），
            // 有它在才能钉住「有名字就不追加画质」而不只是「碰巧没有画质可追加」。
            var named = new MediaSource { Name = "导演剪辑版", Container = "mkv" };
            Assert.Equal("导演剪辑版", ItemDetail.SourceLabel(named));

            var byPath = new MediaSource { Path = @"\\nas\films\Arrival.2016.2160p.mkv" };
            Assert.Equal("Arrival.2016.2160p.mkv", ItemDetail.SourceLabel(byPath));

            var qualityOnly = new MediaSource { Container = "mp4" };
            Assert.Equal("MP4", ItemDetail.SourceLabel(qualityOnly));

            Assert.Equal("默认媒体源", ItemDetail.SourceLabel(new MediaSource()));
        });

        Test("媒体源：已知体积放在版本名或文件名前，不恢复画质尾巴", () =>
        {
            var named = new MediaSource
            {
                Name = "导演剪辑版",
                Container = "mkv",
                Size = (long)(8.4 * 1024 * 1024 * 1024),
                MediaStreams = [new() { Type = "Video", Codec = "hevc", Height = 2160 }]
            };
            Assert.Equal("8.4 GB · 导演剪辑版", ItemDetail.SourceLabel(named));

            var byPath = new MediaSource
            {
                Name = " ",
                Path = @"\\nas\films\Arrival.2016.2160p.mkv",
                Size = 256 * 1024 * 1024
            };
            Assert.Equal("256 MB · Arrival.2016.2160p.mkv", ItemDetail.SourceLabel(byPath));
        });

        Test("媒体源：多个服务器名称紧跟体积，原文件名及内部符号保持原样", () =>
        {
            var source = new MediaSource { Name = "1080p.AAC-Studio GreenTea · 原版", Size = 512L * 1024 * 1024 };
            Assert.Equal("512 MB · 影视库 · 1080p.AAC-Studio GreenTea · 原版", ItemDetail.SourceLabel(source, "影视库"));
            Assert.Equal("512 MB · 1080p.AAC-Studio GreenTea · 原版", ItemDetail.SourceLabel(source));
            Assert.Equal("512 MB · 1080p.AAC-Studio GreenTea · 原版", ItemDetail.SourceLabel(source, " "));
            source.Size = null;
            Assert.Equal("影视库 · 1080p.AAC-Studio GreenTea · 原版", ItemDetail.SourceLabel(source, "影视库"));
            source.Name = null;
            source.Path = @"\\nas\films\Arrival.2016.2160p.mkv";
            source.Size = 512L * 1024 * 1024;
            Assert.Equal("512 MB · 影视库 · Arrival.2016.2160p.mkv", ItemDetail.SourceLabel(source, "影视库"));
        });

        Test("媒体源：缺失或无效体积不伪造零，不留下分隔符", () =>
        {
            foreach (var size in new long?[] { null, 0, -1 })
            {
                Assert.Equal("导演剪辑版", ItemDetail.SourceLabel(new() { Name = "导演剪辑版", Size = size }));
                Assert.Equal("MP4", ItemDetail.SourceLabel(new() { Container = "mp4", Size = size }));
                Assert.Equal("默认媒体源", ItemDetail.SourceLabel(new() { Size = size }));
            }
        });

        Test("媒体源：无名称的画质回退只在前方报一次体积，其余画质读数不变", () =>
        {
            var source = new MediaSource
            {
                Size = 2L * 1024 * 1024 * 1024,
                Container = "mkv",
                MediaStreams = [new() { Type = "Video", Codec = "hevc", Height = 1080 }]
            };
            Assert.Equal("2 GB · 1080p  ·  HEVC  ·  MKV", ItemDetail.SourceLabel(source));
            Assert.Equal("1080p  ·  HEVC  ·  MKV  ·  2 GB", source.ToQualityLabel());
            Assert.Equal("1080p  ·  HEVC  ·  MKV", source.ToQualityLabel(includeSize: false));
            Assert.Equal("512 B", ItemDetail.SourceLabel(new() { Size = 512 }));
        });

        Test("媒体源：多版本逐行显示各自体积，不改变次序、对象或默认选择", () =>
        {
            var item = new EmbyItem
            {
                MediaSources =
                [
                    new() { Id = "a", Name = "4K HDR", Size = 40L * 1024 * 1024 * 1024 },
                    new() { Id = "b", Name = "1080p", Size = 4L * 1024 * 1024 * 1024 },
                    new() { Id = "c", Name = "未提供体积" }
                ]
            };
            var rows = ItemDetail.SourceRows(item);
            Assert.Equal("40 GB · 4K HDR", rows[0].Text);
            Assert.Equal("4 GB · 1080p", rows[1].Text);
            Assert.Equal("未提供体积", rows[2].Text);
            for (var index = 0; index < rows.Count; index++)
                Assert.True(ReferenceEquals(item.MediaSources[index], rows[index].Source));
            Assert.True(ReferenceEquals(rows[1], ItemDetail.PickSource(rows, item.MediaSources[1])));
        });

        Test("媒体源：行的顺序就是服务器给的顺序", () =>
        {
            var item = new EmbyItem
            {
                MediaSources =
                [
                    new MediaSource { Id = "a", Name = "4K HDR" },
                    new MediaSource { Id = "b", Name = "1080p" }
                ]
            };

            var rows = ItemDetail.SourceRows(item);
            Assert.Equal(2, rows.Count);
            Assert.Equal("4K HDR", rows[0].Text);
            Assert.Equal("1080p", rows[1].Text);
            Assert.True(ReferenceEquals(rows[0].Source, item.MediaSources[0]), "行必须持有原对象，播放要用它");

            Assert.Equal(0, ItemDetail.SourceRows(new EmbyItem()).Count);
        });

        // 2026-09-24 用户令「同一个资源的不同版本排序，把最新入库的排前面」：次序由 EmbyClient 用一条
        // /Items?Ids=… 问回每版条目的 DateCreated 后交到这里排。排的是条目自己的表 —— 详情页媒体源行、
        // 播放器版本菜单、默认版本「同分取第一」、自动换源候选读的是同一张表。三个错法都不报错：
        // 排成升序（最旧的排了前面）、把没问到时间的版本弄丢、同时间版本次序抖动。
        Test("媒体源：版本表重排成最新入库在前，对象原封不动", () =>
        {
            var item = new EmbyItem
            {
                MediaSources =
                [
                    new MediaSource { Id = "a", ItemId = "100", Name = "先入库" },
                    new MediaSource { Id = "b", ItemId = "300", Name = "最新" },
                    new MediaSource { Id = "c", ItemId = "200", Name = "中间" }
                ]
            };
            var originals = item.MediaSources.ToList();
            var added = new Dictionary<string, DateTimeOffset>
            {
                ["100"] = new(2026, 7, 19, 0, 0, 0, TimeSpan.Zero),
                ["200"] = new(2026, 8, 1, 0, 0, 0, TimeSpan.Zero),
                ["300"] = new(2026, 9, 9, 0, 0, 0, TimeSpan.Zero)
            };

            ItemDetail.OrderVersionsNewestFirst(item, added);

            Assert.Equal("最新", item.MediaSources[0].Name);
            Assert.Equal("中间", item.MediaSources[1].Name);
            Assert.Equal("先入库", item.MediaSources[2].Name);
            // 重排只动次序不动对象：菜单勾着的、票里点着的还是原来那些实例。
            Assert.Equal(3, item.MediaSources.Count);
            Assert.True(originals.All(item.MediaSources.Contains), "对象还是原来那些实例");
        });

        Test("媒体源：没问到时间的沉底，同时间的保持服务器次序", () =>
        {
            var item = new EmbyItem
            {
                MediaSources =
                [
                    new MediaSource { Id = "a", ItemId = "100", Name = "旧" },
                    new MediaSource { Id = "b", Name = "没有条目号" },
                    new MediaSource { Id = "c", ItemId = "200", Name = "同日甲" },
                    new MediaSource { Id = "d", ItemId = "300", Name = "同日乙" }
                ]
            };
            var same = new DateTimeOffset(2026, 8, 8, 0, 0, 0, TimeSpan.Zero);
            var added = new Dictionary<string, DateTimeOffset> { ["100"] = same, ["200"] = same, ["300"] = same };

            ItemDetail.OrderVersionsNewestFirst(item, added);

            // 同一时间：服务器给的相对次序（旧、甲、乙）一字不动；没有 ItemId 的那一版沉底。
            Assert.Equal("旧", item.MediaSources[0].Name);
            Assert.Equal("同日甲", item.MediaSources[1].Name);
            Assert.Equal("同日乙", item.MediaSources[2].Name);
            Assert.Equal("没有条目号", item.MediaSources[3].Name);
        });

        Test("媒体源：一版、或什么时间都没问到，就是原样", () =>
        {
            var single = new EmbyItem { MediaSources = [new MediaSource { Id = "a", ItemId = "100", Name = "独一版" }] };
            ItemDetail.OrderVersionsNewestFirst(single, new Dictionary<string, DateTimeOffset>
            {
                ["100"] = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
            });
            Assert.Equal("独一版", single.MediaSources[0].Name);

            var silent = new EmbyItem
            {
                MediaSources =
                [
                    new MediaSource { Id = "a", Name = "第一版" },
                    new MediaSource { Id = "b", Name = "第二版" }
                ]
            };
            ItemDetail.OrderVersionsNewestFirst(silent, new Dictionary<string, DateTimeOffset>());
            Assert.Equal("第一版", silent.MediaSources[0].Name);
            Assert.Equal("第二版", silent.MediaSources[1].Name);
        });

        Test("媒体源：默认源按引用命中，与 id 无关", () =>
        {
            var item = new EmbyItem
            {
                MediaSources =
                [
                    new MediaSource { Id = "", Name = "第一版" },
                    new MediaSource { Id = "", Name = "第二版" }
                ]
            };

            var rows = ItemDetail.SourceRows(item);

            // Emby leaves the id empty for some direct-play files, so three empty ids all 「match」 each
            // other. The default source is one of these very objects, which settles it without ids.
            Assert.Equal("第二版", ItemDetail.PickSource(rows, item.MediaSources[1])?.Text);
            Assert.Equal("第一版", ItemDetail.PickSource(rows, item.DefaultMediaSource)?.Text);
        });

        Test("媒体源：另取一次得到的源按 id 命中", () =>
        {
            var rows = ItemDetail.SourceRows(new EmbyItem
            {
                MediaSources = [new MediaSource { Id = "src1" }, new MediaSource { Id = "src2" }]
            });

            // Same file, different object: this is the item re-fetched after 标记已看 reloaded the page.
            var refetched = new MediaSource { Id = "src2" };
            Assert.True(ReferenceEquals(rows[1].Source, ItemDetail.PickSource(rows, refetched)?.Source));
        });

        Test("媒体源：无从选择时返回 null 而不是第一行", () =>
        {
            var rows = ItemDetail.SourceRows(new EmbyItem { MediaSources = [new MediaSource { Id = "" }] });

            Assert.Null(ItemDetail.PickSource(rows, null));
            Assert.Null(ItemDetail.PickSource([], new MediaSource { Id = "src1" }));

            // An unrelated source with an empty id must not fall through onto the empty-id row.
            Assert.Null(ItemDetail.PickSource(rows, new MediaSource { Id = "" }));
        });

        // 2026-11-02 用户报的那一条：同一集，集页面的字幕「自动」说「自动 · 简体中文」，剧页、季页却说
        // 「自动（由 mpv 决定）」。差别只在手上那一份集 —— 集列表下发的媒体源带着文件名和容器、没有轨道表，
        // 拿它建下拉就选不出默认轨道（ItemDetail.AutoLabel 的 null 分支）；按 id 取详情那一份才有轨道。
        Test("媒体源：列表的空壳媒体源不算有轨道表，补取回来的那一份才算", () =>
        {
            // Emby 的集列表就是这样：MediaSources 有、MediaStreams 空。
            var bare = new EmbyItem
            {
                MediaSources =
                [
                    new MediaSource
                    {
                        Id = "ep1",
                        Name = "离线测试版本",
                        Container = "mkv",
                        Path = @"\\fixture\Shows\show\ep1.mkv",
                        RunTimeTicks = 24 * Minute
                    }
                ]
            };
            Assert.False(ItemDetail.CarriesTracks(bare), "没有轨道表的媒体源建不出音轨、字幕下拉");
            Assert.False(ItemDetail.CarriesTracks(new EmbyItem()), "一条媒体源都没有，也谈不上轨道表");

            var full = new EmbyItem
            {
                MediaSources =
                [
                    new MediaSource
                    {
                        Id = "ep1",
                        MediaStreams =
                        [
                            new MediaStream { Index = 0, Type = "Video", Codec = "h264" },
                            new MediaStream { Index = 1, Type = "Audio", DisplayTitle = "国语 · AAC 2.0" }
                        ]
                    }
                ]
            };
            Assert.True(ItemDetail.CarriesTracks(full));

            // 多版本里只要有一版带轨道表就够用：下拉换源时轨道跟着那一条走，不必为了另一版再补一趟。
            var mixed = new EmbyItem
            {
                MediaSources =
                [
                    new MediaSource { Id = "a" },
                    new MediaSource { Id = "b", MediaStreams = [new MediaStream { Index = 0, Type = "Video" }] }
                ]
            };
            Assert.True(ItemDetail.CarriesTracks(mixed));
        });
    }

    private static void RegisterCast()
    {
        Test("演职人员：导演排第一，一人只出一张卡，取第一个署名", () =>
        {
            var item = new EmbyItem
            {
                People =
                [
                    new EmbyPerson { Id = "p1", Name = "种崎敦美", Role = "芙莉莲", Type = "Actor" },
                    new EmbyPerson { Id = "p1", Name = "种崎敦美", Role = "旁白", Type = "Actor" },
                    new EmbyPerson { Id = "p2", Name = "斋藤圭一郎", Type = "Director" },
                    new EmbyPerson { Id = "", Name = "无 id 的人" },
                    new EmbyPerson { Id = "p3", Name = "" }
                ]
            };

            var cast = ItemDetail.Cast(item);
            Assert.Equal(2, cast.Count);
            Assert.Equal("斋藤圭一郎", cast[0].Card.Name, "导演要排在这一排的第一个");
            Assert.Equal("导演", cast[0].Credit, "没有角色名时用职务的中文");
            Assert.Equal("芙莉莲", cast[1].Credit);
        });

        Test("演职人员：多个导演保持服务器次序，仍排在所有人前面", () =>
        {
            var item = new EmbyItem
            {
                People =
                [
                    new EmbyPerson { Id = "p1", Name = "演员甲", Type = "Actor" },
                    new EmbyPerson { Id = "p2", Name = "导演甲", Type = "Director" },
                    new EmbyPerson { Id = "p3", Name = "导演乙", Type = "Director" },
                    new EmbyPerson { Id = "p4", Name = "编剧甲", Type = "Writer" }
                ]
            };

            Assert.Equal("导演甲,导演乙,演员甲,编剧甲",
                string.Join(',', ItemDetail.Cast(item).Select(credit => credit.Card.Name)));
        });

        Test("演职人员：卡片是人物类型，所以不会长出播放角标", () =>
        {
            var item = new EmbyItem
            {
                People = [new EmbyPerson { Id = "p1", Name = "某人", Type = "Actor", PrimaryImageTag = "tag1" }]
            };

            var card = ItemDetail.Cast(item)[0].Card;
            Assert.Equal(EmbyItemType.Person, card.Type);
            Assert.False(card.IsPlayable);
            Assert.Equal("tag1", card.PrimaryImageTag, "头像标签要落到图片存储会去找的地方");
        });

        Test("导演行：只收导演、去重、顿号连接", () =>
        {
            var item = new EmbyItem
            {
                People =
                [
                    new EmbyPerson { Id = "p1", Name = "种崎敦美", Role = "芙莉莲", Type = "Actor" },
                    new EmbyPerson { Id = "p2", Name = "斋藤圭一郎", Type = "Director" },
                    new EmbyPerson { Id = "p2", Name = "斋藤圭一郎", Type = "Director" },
                    new EmbyPerson { Id = "p4", Name = "某人", Type = "Writer" }
                ]
            };

            Assert.Equal("导演：斋藤圭一郎", ItemDetail.Directors(item));
            Assert.Equal("", ItemDetail.Directors(new EmbyItem()), "没有导演时整行收起而不是留一个冒号");
        });

        Test("演职人员：超过上限就停下", () =>
        {
            var item = new EmbyItem();
            for (var index = 0; index < ItemDetail.CastLimit + 5; index++)
                item.People.Add(new EmbyPerson { Id = $"p{index}", Name = $"人 {index}", Type = "Actor" });

            Assert.Equal(ItemDetail.CastLimit, ItemDetail.Cast(item).Count);
            Assert.Equal(3, ItemDetail.Cast(item, 3).Count);
        });

        Test("演职人员：隐藏没有封面的，只留服务器给了头像的人", () =>
        {
            var item = new EmbyItem
            {
                People =
                [
                    new EmbyPerson { Id = "p1", Name = "没图的人", Type = "Actor" },
                    new EmbyPerson { Id = "p2", Name = "有图的人", Type = "Actor", PrimaryImageTag = "tag2" },
                    new EmbyPerson { Id = "p3", Name = "空标签的人", Type = "Director", PrimaryImageTag = "" },
                    new EmbyPerson { Id = "p4", Name = "也有图的人", Type = "Writer", PrimaryImageTag = "tag4" }
                ]
            };

            Assert.Equal(4, ItemDetail.Cast(item).Count, "默认不筛，四个人都该在");
            var portraits = ItemDetail.Cast(item, portraitsOnly: true);
            Assert.Equal(2, portraits.Count);
            Assert.Equal("p2,p4", string.Join(',', portraits.Select(credit => credit.Card.Id)));
        });

        Test("演职人员：隐藏没有封面时，上限数的是留下的人", () =>
        {
            var item = new EmbyItem();
            for (var index = 0; index < 5; index++)
                item.People.Add(new EmbyPerson { Id = $"p{index}", Name = $"没图 {index}", Type = "Actor" });
            item.People.Add(new EmbyPerson { Id = "p5", Name = "有图 5", Type = "Actor", PrimaryImageTag = "tag5" });
            item.People.Add(new EmbyPerson { Id = "p6", Name = "有图 6", Type = "Actor", PrimaryImageTag = "tag6" });

            // 前五个人没有头像，不该把两个名额吃掉：那一排要的是两张脸，不是「前两个里恰好没有脸」。
            Assert.Equal(2, ItemDetail.Cast(item, 2, portraitsOnly: true).Count);
            Assert.Equal(2, ItemDetail.Cast(item, 2).Count, "不筛的时候仍是服务器排在前面的两个");
        });

        Test("演职人员：同一个人先来的那条没图，后面那条有图仍会出现", () =>
        {
            var item = new EmbyItem
            {
                People =
                [
                    new EmbyPerson { Id = "p1", Name = "同一人", Type = "Actor", Role = "旁白" },
                    new EmbyPerson { Id = "p1", Name = "同一人", Type = "Actor", Role = "主演", PrimaryImageTag = "tag1" }
                ]
            };

            var portraits = ItemDetail.Cast(item, portraitsOnly: true);
            Assert.Equal(1, portraits.Count);
            Assert.Equal("tag1", portraits[0].Card.PrimaryImageTag);
        });
    }

    private static void RegisterEpisodes()
    {
        Test("单集：默认打开还没看完的那一季与那一集", () =>
        {
            var seasons = new List<EmbyItem>
            {
                Season("第一季", unplayed: 0),
                Season("第二季", unplayed: 3),
                Season("第三季", unplayed: 8)
            };

            Assert.Equal("第二季", ItemDetail.PickSeason(seasons)?.Name);

            // A show watched to the end opens on its first season rather than on nothing.
            Assert.Equal("第一季", ItemDetail.PickSeason([Season("第一季", 0), Season("第二季", 0)])?.Name);
            Assert.Null(ItemDetail.PickSeason([]));
        });

        Test("单集：有特辑时默认落在正片那一季", () =>
        {
            // 特辑 sorts to the front and is almost never watched, so 「第一个还有没看的季」 taken over the
            // whole list would open every show on its extras.
            var seasons = new List<EmbyItem>
            {
                Season("特辑", unplayed: 4, index: 0),
                Season("第一季", unplayed: 0, index: 1),
                Season("第二季", unplayed: 3, index: 2)
            };

            Assert.Equal("第二季", ItemDetail.PickSeason(seasons)?.Name);

            // Watched through: the first numbered season, still not the specials.
            Assert.Equal("第一季", ItemDetail.PickSeason(
                [Season("特辑", 4, 0), Season("第一季", 0, 1)])?.Name);

            // A show that is nothing but specials has to open on them.
            Assert.Equal("特辑", ItemDetail.PickSeason([Season("特辑", 4, 0)])?.Name);
        });

        Test("单集：播放从第一集未看的开始", () =>
        {
            // 没有季这一层（剧上问不出季）时整份都算，与从前一样。
            var episodes = new List<EmbyItem> { Watched("第一集"), Watched("第二集"), Unwatched("第三集") };
            Assert.Equal("第三集", ItemDetail.PickEpisode(episodes, null)?.Name);

            Assert.Equal("第一集", ItemDetail.PickEpisode([Watched("第一集"), Watched("第二集")], null)?.Name);
            Assert.Null(ItemDetail.PickEpisode([], null));
        });

        Test("单集：播放起的是这一季的集，不是并进来的特典", () =>
        {
            // 《伪恋》第 1 季那一份的形状：服务器把 air-order 特典并进这一季的列表（23 条里 3 条记在 S00），
            // 而它们排在最前。照单取第一条，剧页面的播放键就写着 S00E01 —— 用户 2026-10-15 报的那一条。
            var first = Season("第 1 季", unplayed: 3, index: 1);
            first.Id = "s1";
            var specials = Season("特别篇", unplayed: 1, index: 0);
            specials.Id = "s0";

            var oad = new EmbyItem
            {
                Name = "OAD 1",
                Type = EmbyItemType.Episode,
                SeasonId = "s0",
                SeasonName = "特别篇",
                ParentIndexNumber = 0,
                IndexNumber = 1
            };
            var episode1 = new EmbyItem
            {
                Name = "第一集",
                Type = EmbyItemType.Episode,
                SeasonId = "s1",
                SeasonName = "第 1 季",
                ParentIndexNumber = 1,
                IndexNumber = 1
            };
            var episode2 = new EmbyItem
            {
                Name = "第二集",
                Type = EmbyItemType.Episode,
                SeasonId = "s1",
                SeasonName = "第 1 季",
                ParentIndexNumber = 1,
                IndexNumber = 2
            };

            var merged = new List<EmbyItem> { oad, episode1, episode2 };

            // 什么都没看过：起 S01E01，不是排在最前的 S00E01。
            Assert.Equal("第一集", ItemDetail.PickEpisode(merged, first)?.Name);

            // 看过第一集：起第二集 —— 挑的仍是这一季里第一个没看的。
            episode1.UserData = new EmbyUserData { Played = true };
            Assert.Equal("第二集", ItemDetail.PickEpisode(merged, first)?.Name);
            episode1.UserData = null;

            // 特典那一季自己：那一份整份都是它的，起第一条。
            Assert.Equal("OAD 1", ItemDetail.PickEpisode([oad], specials)?.Name);

            // 一位都比不出来时（条目上没有季 id、也没有季号）照旧取整份第一条，而不是没有落点。
            var loose = new List<EmbyItem> { Unwatched("第一条"), Unwatched("第二条") };
            Assert.Equal("第一条", ItemDetail.PickEpisode(loose, first)?.Name);

            // 只有季号可认时也认得出季：季 id 缺席（换服务器、条目字段不全）不该让它退化成整份。
            var byNumber = new EmbyItem
            {
                Name = "特典",
                Type = EmbyItemType.Episode,
                ParentIndexNumber = 0,
                IndexNumber = 1
            };
            Assert.Equal("第一集", ItemDetail.PickEpisode([byNumber, episode1], first)?.Name);
        });

        Test("单集：全季列表按播出时间排，特典按日期插进正片", () =>
        {
            // 服务器按季号排时 S00 总在最前；网页端给的是播出顺序，特典落在它实际播出的位置。
            var s1e1 = Dated("S1E1", 2014, 1, 1, season: 1, number: 1);
            var s1e2 = Dated("S1E2", 2014, 1, 8, season: 1, number: 2);
            var oad1 = Dated("OAD 1", 2014, 2, 1, season: 0, number: 1);
            var s2e1 = Dated("S2E1", 2014, 3, 1, season: 2, number: 1);

            // 无日期的条目排在所有有日期的后面，彼此按季号、集号；不能因为缺日期就顶到开头。
            var undated = new EmbyItem { Name = "未标日期", Type = EmbyItemType.Episode, ParentIndexNumber = 2, IndexNumber = 2 };

            var ordered = ItemDetail.AirOrder([oad1, s2e1, undated, s1e2, s1e1]);

            Assert.True(ordered.Select(item => item.Name).SequenceEqual(["S1E1", "S1E2", "OAD 1", "S2E1", "未标日期"]),
                "播出顺序：" + string.Join("、", ordered.Select(item => item.Name)));
        });

        Test("单集：播放落点取播出时间最早的未看集", () =>
        {
            // 输入顺序故意与播出顺序不同：挑的是日期，不是服务器这一次的排列。
            var s1e1 = Dated("S1E1", 2014, 1, 1, season: 1, number: 1, watched: true);
            var s1e2 = Dated("S1E2", 2014, 2, 1, season: 1, number: 2);
            var s2e1 = Dated("S2E1", 2014, 1, 15, season: 2, number: 1);
            var oad1 = Dated("OAD 1", 2014, 3, 1, season: 0, number: 1);

            var episodes = new List<EmbyItem> { oad1, s1e2, s2e1, s1e1 };

            // 第一集已看：最早未看的是 S2E1（1 月 15 日），不是列表里更靠前的 S1E2。
            Assert.Equal("S2E1", ItemDetail.PickEpisode(episodes, null)?.Name);

            // 全部看完时回到最早播出的一集，而不是停在列表最后。
            s2e1.UserData = new EmbyUserData { Played = true };
            s1e2.UserData = new EmbyUserData { Played = true };
            oad1.UserData = new EmbyUserData { Played = true };
            Assert.Equal("S1E1", ItemDetail.PickEpisode(episodes, null)?.Name);
        });

        Test("单集：换季锚点落在该季第一张卡", () =>
        {
            var s1e1 = Dated("S1E1", 2014, 1, 1, season: 1, number: 1);
            var s2e1 = Dated("S2E1", 2014, 3, 1, season: 2, number: 1);
            s2e1.SeasonId = "s2";
            var s2e2 = Dated("S2E2", 2014, 3, 8, season: 2, number: 2);
            s2e2.SeasonId = "s2";
            var season2 = new EmbyItem { Id = "s2", Name = "第 2 季", Type = EmbyItemType.Season, IndexNumber = 2 };
            var episodes = ItemDetail.AirOrder([s1e1, s2e2, s2e1]);

            Assert.Equal(1, ItemDetail.FirstEpisodeIndex(episodes, season2));
            Assert.Equal(0, ItemDetail.FirstEpisodeIndex(episodes, null));
            Assert.Equal(-1, ItemDetail.FirstEpisodeIndex([], season2));
            Assert.Equal(-1, ItemDetail.FirstEpisodeIndex(
                episodes, new EmbyItem { Id = "s9", Name = "第 9 季", Type = EmbyItemType.Season, IndexNumber = 9 }));
        });

        Test("单集：从条目认得出所属季", () =>
        {
            var seasons = new List<EmbyItem>
            {
                new() { Id = "s1", Name = "第 1 季", Type = EmbyItemType.Season, IndexNumber = 1 },
                new() { Id = "s2", Name = "第 2 季", Type = EmbyItemType.Season, IndexNumber = 2 }
            };

            // 优先认季 id；缺 id 时退到季号，再退到季名。
            Assert.Equal("s1", ItemDetail.SeasonOf(seasons, new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeasonId = "s1",
                ParentIndexNumber = 9
            })?.Id);
            Assert.Equal("s2", ItemDetail.SeasonOf(seasons, new EmbyItem
            {
                Type = EmbyItemType.Episode,
                ParentIndexNumber = 2
            })?.Id);
            Assert.Equal("s1", ItemDetail.SeasonOf(seasons, new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeasonName = "第 1 季"
            })?.Id);
            Assert.Null(ItemDetail.SeasonOf(seasons, new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeasonId = "s9",
                ParentIndexNumber = 9,
                SeasonName = "第 9 季"
            }));

            // 季锚点本身也是 Season 对象（剧页、集页的 SelectedSeason）。不能按「集与季」那套字段去比，
            // 否则它的季 id／季号都是空的，会认成清单里的第一季。
            Assert.Equal("s1", ItemDetail.SeasonOf(seasons, seasons[0])?.Id);
            Assert.Equal("s2", ItemDetail.SeasonOf(seasons, seasons[1])?.Id);
        });

        Test("单集：标题只写锚点那一季，不写集数与已看数", () =>
        {
            Assert.Equal("更多来自：第一季", ItemDetail.EpisodeHeading("第一季"));
            Assert.Equal("更多单集", ItemDetail.EpisodeHeading(null));
            Assert.Equal("更多单集", ItemDetail.EpisodeHeading(""));
        });

        Test("媒体信息：剧页有续播取最近播放的续播集，否则取当季第一集", () =>
        {
            var season = Season("第 1 季", unplayed: 3, index: 1);
            season.Id = "s1";

            var special = new EmbyItem
            {
                Name = "OAD 1",
                Type = EmbyItemType.Episode,
                SeasonId = "s0",
                ParentIndexNumber = 0,
                IndexNumber = 1,
                UserData = new EmbyUserData { PlayedPercentage = 40 }
            };
            var first = EpisodeOfSeason(season, 1, "第一集");
            var second = EpisodeOfSeason(season, 2, "第二集");
            var third = EpisodeOfSeason(season, 3, "第三集");

            // 没有任何续播：这一季的第一集。并进来的特典不算 —— 它记在别的季。
            Assert.Equal("第一集", ItemDetail.MediaInfoEpisode([special, first, second], season)?.Name);

            // 第二集中途看了：用它，即使第一集还没看。
            second.UserData = Resume(percent: 40, played: At(2026, 11, 1, 20));
            Assert.Equal("第二集", ItemDetail.MediaInfoEpisode([special, first, second], season)?.Name);

            // 多条续播：取最近播放的那一集，而不是列表里靠前的那一集。
            first.UserData = Resume(percent: 20, played: At(2026, 11, 2, 9));
            third.UserData = Resume(percent: 60, played: At(2026, 11, 2, 21));
            Assert.Equal("第三集", ItemDetail.MediaInfoEpisode([special, first, second, third], season)?.Name);

            // 快看完（≥99.5%）不算续播；只剩第一集那条时就用它。
            second.UserData = Resume(percent: 99.6, played: At(2026, 11, 3, 9));
            first.UserData = null;
            third.UserData = null;
            Assert.Equal("第一集", ItemDetail.MediaInfoEpisode([special, first, second, third], season)?.Name);

            // 空列表没有可描述的集。
            Assert.Null(ItemDetail.MediaInfoEpisode([], season));
        });

        Test("单集：行标题带编号，行信息只写服务器给的部分", () =>
        {
            var full = new EmbyItem
            {
                IndexNumber = 3,
                Name = "汽笛声",
                RunTimeTicks = 24 * Minute,
                PremiereDate = new DateTimeOffset(new DateTime(2016, 4, 17, 12, 0, 0, DateTimeKind.Local))
            };
            Assert.Equal("3. 汽笛声", ItemDetail.EpisodeRowTitle(full));
            Assert.Equal("2016/4/17  ·  24 分钟", ItemDetail.EpisodeRowInfo(full));
            var sameInstant = full.PremiereDate!.Value;
            foreach (var offset in new[] { TimeSpan.FromHours(-12), TimeSpan.FromHours(14) })
            {
                full.PremiereDate = sameInstant.ToOffset(offset);
                Assert.Equal("2016/4/17  ·  24 分钟", ItemDetail.EpisodeRowInfo(full));
            }

            // No premiere date reads 「46 分钟」 rather than 「 · 46 分钟」; no number reads the name alone.
            Assert.Equal("24 分钟", ItemDetail.EpisodeRowInfo(new EmbyItem { RunTimeTicks = 24 * Minute }));
            Assert.Equal("汽笛声", ItemDetail.EpisodeRowTitle(new EmbyItem { Name = "汽笛声" }));
            Assert.Equal("", ItemDetail.EpisodeRowInfo(new EmbyItem()));
        });

        Test("单集：三种入口都问对了剧与季", () =>
        {
            // A show asks for the season that was picked in the drop-down.
            var series = new EmbyItem { Id = "series1", Name = "某剧", Type = EmbyItemType.Series };
            var picked = new EmbyItem { Id = "season2", Name = "第二季", Type = EmbyItemType.Season };
            AssertScope(ItemDetail.EpisodeScope(series, picked), "series1", "season2", "第二季");

            // A season page asks for itself.
            var season = new EmbyItem
            {
                Id = "season2",
                Name = "第二季",
                Type = EmbyItemType.Season,
                SeriesId = "series1"
            };
            AssertScope(ItemDetail.EpisodeScope(season, null), "series1", "season2", "第二季");

            // An episode page asks for its own siblings, which is what someone who just finished one wants.
            var episode = new EmbyItem
            {
                Id = "ep5",
                Type = EmbyItemType.Episode,
                SeriesId = "series1",
                SeasonId = "season2",
                SeasonName = "第二季"
            };
            AssertScope(ItemDetail.EpisodeScope(episode, null), "series1", "season2", "第二季");
        });

        Test("单集：换季仍然按选择的季请求", () =>
        {
            var series = new EmbyItem { Id = "series1", Type = EmbyItemType.Series };
            var season1 = new EmbyItem { Id = "season1", Name = "第一季", Type = EmbyItemType.Season };
            var season2 = new EmbyItem { Id = "season2", Name = "第二季", Type = EmbyItemType.Season };

            AssertScope(ItemDetail.EpisodeScope(series, season1), "series1", "season1", "第一季");
            AssertScope(ItemDetail.EpisodeScope(series, season2), "series1", "season2", "第二季");
        });

        Test("单集：剧集页缺少季信息时仍然问得出剧 id", () =>
        {
            var loose = new EmbyItem { Id = "series1", Type = EmbyItemType.Series };
            AssertScope(ItemDetail.EpisodeScope(loose, null), "series1", null, null);
        });

        Test("单集：列表里标出正在看的那一集", () =>
        {
            var episodes = new List<EmbyItem>
            {
                new() { Id = "ep1", Type = EmbyItemType.Episode },
                new() { Id = "ep2", Type = EmbyItemType.Episode },
                new() { Id = "ep3", Type = EmbyItemType.Episode }
            };

            var page = new EmbyItem { Id = "ep3", Type = EmbyItemType.Episode };

            Assert.False(ItemDetail.IsCurrentEpisode(episodes[0], page));
            Assert.False(ItemDetail.IsCurrentEpisode(episodes[1], page));
            Assert.True(ItemDetail.IsCurrentEpisode(episodes[2], page), "剧集页列的是自己的同季兄弟，其中一行就是自己");

            // A season switched in the drop-down lists episodes the open one is not among; a season page's
            // own id may even equal an episode's; and a series or movie page has no 「this one」 at all.
            // 全都不标 —— 标不出来的时候第一行也不是答案。
            var elsewhere = new EmbyItem { Id = "ep9", Type = EmbyItemType.Episode };
            Assert.False(episodes.Exists(episode => ItemDetail.IsCurrentEpisode(episode, elsewhere)));

            var asSeason = new EmbyItem { Id = "ep3", Type = EmbyItemType.Season };
            Assert.False(episodes.Exists(episode => ItemDetail.IsCurrentEpisode(episode, asSeason)));
            Assert.False(episodes.Exists(episode => ItemDetail.IsCurrentEpisode(episode, null)));
        });

        Test("单集：只有季页画成竖置列表", () =>
        {
            // 「只有季页的集使用竖置列表列表就好，另外两个页面使用竖置翻页」。四种页面共用一份详情页，
            // 所以这条规则必须是「按页面自己的类型算」的纯函数 —— 上一次它是页面上的一句话，于是给季页
            // 改的列表连剧页和集页一起改掉了。
            Assert.True(ItemDetail.EpisodesAsList(EmbyItemType.Season));

            Assert.False(ItemDetail.EpisodesAsList(EmbyItemType.Series));
            Assert.False(ItemDetail.EpisodesAsList(EmbyItemType.Episode));
            Assert.False(ItemDetail.EpisodesAsList(EmbyItemType.Movie));

            // 类型还没读到的那一瞬间（页面刚构造、请求还没回来）按横带算，和电影页同一档。
            Assert.False(ItemDetail.EpisodesAsList(null));
            Assert.False(ItemDetail.EpisodesAsList(""));
        });

        Test("单集：集列表第二行写首播日期与时长", () =>
        {
            var full = new EmbyItem
            {
                IndexNumber = 7,
                Name = "汽笛声",
                RunTimeTicks = 46 * Minute,
                PremiereDate = new DateTimeOffset(new DateTime(2025, 7, 8, 12, 0, 0, DateTimeKind.Local))
            };
            Assert.Equal("2025年7月8日  46分钟", ItemDetail.EpisodeListInfo(full));

            // 同一天的任何时区偏移都写同一个本地日期，日期不跟着服务器时区跳。
            var sameInstant = full.PremiereDate!.Value;
            foreach (var offset in new[] { TimeSpan.FromHours(-12), TimeSpan.FromHours(14) })
            {
                full.PremiereDate = sameInstant.ToOffset(offset);
                Assert.Equal("2025年7月8日  46分钟", ItemDetail.EpisodeListInfo(full));
            }

            // 只写服务器给的那部分，缺了不留一个孤零零的分隔。
            Assert.Equal("2025年7月8日", ItemDetail.EpisodeListInfo(new EmbyItem
            {
                PremiereDate = new DateTimeOffset(new DateTime(2025, 7, 8, 12, 0, 0, DateTimeKind.Local))
            }));
            Assert.Equal("46分钟", ItemDetail.EpisodeListInfo(new EmbyItem { RunTimeTicks = 46 * Minute }));
            Assert.Equal("1小时8分钟", ItemDetail.EpisodeListInfo(new EmbyItem
            {
                RunTimeTicks = TimeSpan.FromMinutes(68).Ticks
            }));

            // 两样都没有就空着；编号不进这一行 —— 标题已经带了「7. 汽笛声」。
            Assert.Equal("", ItemDetail.EpisodeListInfo(new EmbyItem { IndexNumber = 7, Name = "汽笛声" }));
        });

        Test("单集：横带开在正在看的那一集上", () =>
        {
            var episodes = new List<EmbyItem>
            {
                new() { Id = "ep1", Type = EmbyItemType.Episode },
                new() { Id = "ep2", Type = EmbyItemType.Episode },
                new() { Id = "ep3", Type = EmbyItemType.Episode }
            };

            Assert.Equal(2, ItemDetail.EpisodeFocus(episodes, new EmbyItem
            {
                Id = "ep3",
                Type = EmbyItemType.Episode
            }));

            // 第一张就是自己时答 0，和「别动」是同一个答案 —— 本来就已经在带子的开头。
            Assert.Equal(0, ItemDetail.EpisodeFocus(episodes, new EmbyItem
            {
                Id = "ep1",
                Type = EmbyItemType.Episode
            }));

            // 剧页、电影页、换了一季之后的列表里都没有「这一集」，0 读作「别动」而不是「第一集」。
            Assert.Equal(0, ItemDetail.EpisodeFocus(episodes, new EmbyItem
            {
                Id = "ep9",
                Type = EmbyItemType.Episode
            }));
            Assert.Equal(0, ItemDetail.EpisodeFocus(episodes, new EmbyItem
            {
                Id = "ep3",
                Type = EmbyItemType.Season
            }));
            Assert.Equal(0, ItemDetail.EpisodeFocus(episodes, null));
            Assert.Equal(0, ItemDetail.EpisodeFocus([], new EmbyItem { Id = "ep3", Type = EmbyItemType.Episode }));
        });
    }

    /// <summary>查看遗漏集：季那一档怎么筛，抬头那句话怎么说。</summary>
    private static void RegisterMissing()
    {
        Test("遗漏集：季那一档按季号从整部剧的结果里筛出来", () =>
        {
            // /Shows/Missing 只承诺认 ParentId，季 id 当父不一定认 —— 所以季页面问的还是整部剧，再在本地按
            // 季号筛。筛错的样子是「第 2 季的页面上列着第 1 季缺的那几集」，屏上看着完全正常。
            var all = new List<EmbyItem>
            {
                new() { Id = "a", Type = EmbyItemType.Episode, ParentIndexNumber = 1, IndexNumber = 3 },
                new() { Id = "b", Type = EmbyItemType.Episode, ParentIndexNumber = 2, IndexNumber = 1 },
                new() { Id = "c", Type = EmbyItemType.Episode, ParentIndexNumber = 2, IndexNumber = 4 }
            };

            var second = ItemDetail.MissingInSeason(all, 2);
            Assert.Equal(2, second.Count);
            Assert.True(second.All(episode => episode.ParentIndexNumber == 2), "只留这一季的");

            // 特别篇是第 0 季，和其他季一样按号筛。
            Assert.Equal(0, ItemDetail.MissingInSeason(all, 0).Count);

            // 季没编上号时不过滤，整份原样交回 —— 那不是「这一季空着」，而是「筛不了」。
            Assert.Equal(all.Count, ItemDetail.MissingInSeason(all, null).Count);
        });

        Test("遗漏集：抬头说清是剧还是季，一集不缺时明说", () =>
        {
            var series = new EmbyItem { Id = "s1", Name = "攻壳机动队", Type = EmbyItemType.Series };
            Assert.Contains("攻壳机动队", ItemDetail.MissingHeading(series, 7));
            Assert.Contains("7", ItemDetail.MissingHeading(series, 7));
            Assert.Contains("没有遗漏", ItemDetail.MissingHeading(series, 0));

            var season = new EmbyItem { Id = "n1", Name = "第 2 季", Type = EmbyItemType.Season, SeriesId = "s1" };
            Assert.Contains("第 2 季", ItemDetail.MissingHeading(season, 3));
            Assert.Contains("没有遗漏", ItemDetail.MissingHeading(season, 0));
        });

        Test("遗漏集：特别篇和预告两颗开关怎么筛", () =>
        {
            var zone = TimeSpan.FromHours(8);
            var now = new DateTimeOffset(2026, 10, 10, 12, 0, 0, zone);
            var all = new List<EmbyItem>
            {
                new()
                {
                    Id = "n1",
                    Type = EmbyItemType.Episode,
                    ParentIndexNumber = 1,
                    IndexNumber = 3,
                    PremiereDate = new DateTimeOffset(2018, 7, 14, 0, 0, 0, zone)
                },
                new()
                {
                    Id = "s0",
                    Type = EmbyItemType.Episode,
                    ParentIndexNumber = 0,
                    IndexNumber = 1,
                    PremiereDate = new DateTimeOffset(2018, 9, 1, 0, 0, 0, zone)
                },
                new()
                {
                    Id = "f1",
                    Type = EmbyItemType.Episode,
                    ParentIndexNumber = 1,
                    IndexNumber = 9,
                    PremiereDate = new DateTimeOffset(2027, 1, 5, 0, 0, 0, zone)
                }
            };

            // 两颗都关：只有正片、只有已经播过的。官方网页端那张表打开时就是这个样子（两颗开关都是灰的）。
            var off = ItemDetail.MissingShown(all, includeSpecials: false, includeUnaired: false, now);
            Assert.Equal(1, off.Count);
            Assert.Equal("n1", off[0].Id);

            Assert.Equal(2, ItemDetail.MissingShown(all, includeSpecials: true, includeUnaired: false, now).Count);
            Assert.Equal(2, ItemDetail.MissingShown(all, includeSpecials: false, includeUnaired: true, now).Count);
            Assert.Equal(3, ItemDetail.MissingShown(all, includeSpecials: true, includeUnaired: true, now).Count);

            Assert.True(ItemDetail.MissingIsSpecial(all[1]), "第 0 季就是特别篇");
            Assert.False(ItemDetail.MissingIsSpecial(all[0]));
            Assert.False(ItemDetail.MissingIsUnaired(all[0], now));
            Assert.True(ItemDetail.MissingIsUnaired(all[2], now));

            Assert.False(
                ItemDetail.MissingIsUnaired(new EmbyItem { Id = "x", Type = EmbyItemType.Episode }, now),
                "没有首播日期的按已播出算 —— 藏起来会让这一集两头都找不到");

            var today = new EmbyItem
            {
                Id = "t",
                Type = EmbyItemType.Episode,
                PremiereDate = new DateTimeOffset(2026, 10, 10, 0, 0, 0, zone)
            };
            Assert.False(ItemDetail.MissingIsUnaired(today, now), "Emby 只发日期不发时刻，当天开播的算已播出");
        });

        Test("遗漏集：按本地日判断前日、当日和翌日，不受响应UTC偏移表示影响", () =>
        {
            var now = new DateTimeOffset(new DateTime(2026, 10, 10, 12, 0, 0, DateTimeKind.Local));
            foreach (var days in new[] { -1, 0, 1 })
                foreach (var offset in new[] { TimeSpan.FromHours(-12), TimeSpan.Zero, TimeSpan.FromHours(14) })
                {
                    var episode = new EmbyItem { PremiereDate = now.AddDays(days).ToOffset(offset) };
                    Assert.Equal(days > 0, ItemDetail.MissingIsUnaired(episode, now));
                }
        });

        Test("遗漏集：那一行的剧照借的是剧集那一层", () =>
        {
            // 遗漏的单集自己没有图（实测 ImageTags 是空的），服务器往下发的是剧集那一层的缩略图
            // （ParentThumbItemId），官方网页端那一列行画的也是这一张。
            var episode = new EmbyItem
            {
                Id = "e1",
                Type = EmbyItemType.Episode,
                SeriesId = "s1",
                ParentThumbItemId = "s1",
                ParentThumbImageTag = "tag-thumb"
            };
            var series = new EmbyItem { Id = "s1", Type = EmbyItemType.Series };

            var still = ItemDetail.MissingStill(episode, series);
            Assert.NotNull(still);
            Assert.Equal("s1", still!.Value.ItemId);
            Assert.Equal(EmbyImageStore.Thumb, still.Value.ImageType);
            Assert.Equal("tag-thumb", still.Value.Tag);

            // 条目自己一张图都没有、上一层也没有时才是空 —— 那一格画占位字形。
            Assert.Null(ItemDetail.MissingStill(
                new EmbyItem { Id = "e2", Type = EmbyItemType.Episode },
                new EmbyItem { Id = "s2", Type = EmbyItemType.Series }));

            // 头图从 2026-11-18 起不再收海报，但这一格是列表里的小图，海报兜底仍要留着：只有海报的剧上
            // 那一行不能集体退回占位字形。
            var posterSeries = new EmbyItem { Id = "s3", Type = EmbyItemType.Series };
            posterSeries.ImageTags[EmbyImageStore.Primary] = "tag-poster";
            var poster = ItemDetail.MissingStill(
                new EmbyItem { Id = "e3", Type = EmbyItemType.Episode, SeriesId = "s3" }, posterSeries);
            Assert.NotNull(poster);
            Assert.Equal("s3", poster!.Value.ItemId);
            Assert.Equal(EmbyImageStore.Primary, poster.Value.ImageType);
            Assert.Equal("tag-poster", poster.Value.Tag);
        });
    }

    /// <summary>
    /// 媒体信息, the table under 更多单集. Its heading used to name the episode a show's page was
    /// describing (「媒体信息 · S02E07」); the heading is a constant in markup and the only thing left to
    /// assert is the table. 剧页自 2026-11-02 起也摆这张表，但挑的是哪一集由
    /// <see cref="ItemDetail.MediaInfoEpisode"/> 决定，算例在 <see cref="RegisterEpisodes"/> 里。
    /// </summary>
    private static void RegisterMediaInfo()
    {
        Test("媒体信息：一张表，标签自带空格和全角冒号", () =>
        {
            var rows = ItemDetail.MediaInfo(new EmbyItem { Tags = ["Atmos", "杜比视界"] }, Silo());

            Assert.Equal("文 件：格 式：大 小：时 长：分辨率：码 率：HDR：色 深：帧 率：音 频：字 幕：路 径：标 签：",
                string.Concat(rows.Select(row => row.Label)));

            // 文 件 is the release name alone: the container is on the 格 式 line and the directory on 路 径.
            Assert.Equal("Silo.S03E09.2026.2160p.ATVP.WEB-DL.DV.H.265.DDP.5.1.Atmos-FROGWeb", rows[0].Value);
            Assert.Equal("HEVC · Main 10 · MKV", rows[1].Value);
            Assert.Equal("10.8 GB", rows[2].Value);
            Assert.Equal("1 小时 1 分", rows[3].Value);
            Assert.Equal("3840 x 1606", rows[4].Value);

            // The video stream's own rate, not the container's 25 Mb/s — the panel describes one file, and
            // the stream is the number MediaInfo quotes.
            Assert.Equal("24.2 Mb/s", rows[5].Value);
            Assert.Equal("Dolby Vision", rows[6].Value, "HDR 一行照抄服务器的拼法，不自己起名字");
            Assert.Equal("10 bits", rows[7].Value);
            Assert.Equal("23.976 FPS", rows[8].Value);
            Assert.Equal("01: English DDP 5.1 Atmos @768 kb/s", rows[9].Value);
            Assert.Equal("01: 简体中文", rows[10].Value);
            Assert.Equal(@"\\nas\media\TV\Silo\Season 03", rows[11].Value);
            Assert.Equal("Atmos、杜比视界", rows[12].Value);
        });

        Test("媒体信息：DolbyVision 拼法也补上 HDR 一行，值照抄服务器原文", () =>
        {
            static MediaSource File(string? range, string? rangeType = null, string? extended = null) => new()
            {
                MediaStreams =
                {
                    new MediaStream
                    {
                        Type = "Video", Codec = "hevc", Profile = "Main 10", Width = 3840, Height = 2160,
                        BitDepth = 10, VideoRange = range, VideoRangeType = rangeType, ExtendedVideoType = extended
                    }
                }
            };

            // 实测 Emby 4.10.1 对 Profile 5 的 DV 就写这一种（无空格）；原来只认 DOVI / Dolby Vision，
            // 整行都不画 —— 2026-10-31 用户报「怎么没有杜比视界相关的信息」。
            Assert.Equal("DolbyVision",
                ItemDetail.MediaInfo(new EmbyItem(), File("DolbyVision", extended: "DolbyVision"))
                    .Single(row => row.Label == "HDR：").Value);

            // 粗档位说 SDR、细分档位才说 DV 的服务器：显示细分档位，不能把 DV 写成 SDR。
            Assert.Equal("DOVIWithSDR",
                ItemDetail.MediaInfo(new EmbyItem(), File("SDR", "DOVIWithSDR"))
                    .Single(row => row.Label == "HDR：").Value);

            // 粗档位 HDR、细分档位 DOVI：DV 优先，不能只写 HDR。
            Assert.Equal("DOVI",
                ItemDetail.MediaInfo(new EmbyItem(), File("HDR", "DOVI"))
                    .Single(row => row.Label == "HDR：").Value);

            // SDR 与未知照旧不占行。
            Assert.False(ItemDetail.MediaInfo(new EmbyItem(), File("SDR", "SDR")).Any(row => row.Label == "HDR："));
            Assert.False(ItemDetail.MediaInfo(new EmbyItem(), File(null)).Any(row => row.Label == "HDR："));
        });

        Test("媒体信息：杜比档位直接接在 DolbyVision 后面，不单占一行", () =>
        {
            static MediaSource File(string? subtype, string? description = null) => new()
            {
                MediaStreams =
                {
                    new MediaStream
                    {
                        Type = "Video", Codec = "hevc", VideoRange = "DolbyVision",
                        ExtendedVideoType = "DolbyVision",
                        ExtendedVideoSubType = subtype, ExtendedVideoSubTypeDescription = description
                    }
                }
            };

            // 实测 Emby 4.10.1 对 Profile 5 的 DV 发这两项，网页端「杜比配置 Profile 5.0」就是后一项。
            // 用户令 2026-10-31「直接加到 dv 后面」：合成一行，不另起「杜比配置」。
            var rows = ItemDetail.MediaInfo(new EmbyItem(), File("DoviProfile50", "Profile 5.0"));
            Assert.Equal("DolbyVision Profile 5.0", rows.Single(row => row.Label == "HDR：").Value);
            Assert.False(rows.Any(row => row.Label == "杜比配置："), "档位已并进 HDR 行，不再单占一行");

            // 只有枚举原文时照抄它，不自己从 DoviProfile81 拼 "Profile 8.1"。
            Assert.Equal("DolbyVision DoviProfile81",
                ItemDetail.MediaInfo(new EmbyItem(), File("DoviProfile81"))
                    .Single(row => row.Label == "HDR：").Value);

            // 服务器没说档位时 HDR 行保持原样。
            Assert.Equal("DolbyVision",
                ItemDetail.MediaInfo(new EmbyItem(), File(null)).Single(row => row.Label == "HDR：").Value);
        });

        Test("媒体信息：字幕两个一行，落单的那个占满整行", () =>
        {
            var source = new MediaSource();
            for (var i = 1; i <= 5; i++)
            {
                source.MediaStreams.Add(new MediaStream { Type = "Subtitle", DisplayTitle = $"字幕 {i}" });
            }

            var rows = ItemDetail.MediaInfo(new EmbyItem(), source);
            Assert.Equal(3, rows.Count, "五条字幕占三行，别的什么都没有");

            Assert.Equal("字 幕：", rows[0].Label);
            Assert.Equal("", rows[1].Label, "续行不再重复标签，整块读下来是一段");
            Assert.Equal("01: 字幕 1", rows[0].Value);
            Assert.Equal("02: 字幕 2", rows[0].Second);
            Assert.Equal(1, rows[0].Span);

            // 05 has no partner, so it takes both value columns rather than leaving half a line empty.
            Assert.Equal("05: 字幕 5", rows[2].Value);
            Assert.Equal("", rows[2].Second);
            Assert.Equal(2, rows[2].Span);
        });

        Test("媒体信息：服务器没说的不占行，一个源都没有时说清楚", () =>
        {
            var thin = ItemDetail.MediaInfo(new EmbyItem(), new MediaSource { Container = "mp4" });
            Assert.Equal(1, thin.Count);
            Assert.Equal("格 式：", thin[0].Label);
            Assert.Equal("MP4", thin[0].Value);

            var none = ItemDetail.MediaInfo(new EmbyItem(), null);
            Assert.Equal(1, none.Count);
            Assert.Contains("没有返回可播放的媒体源", none[0].Value);
        });

        Test("其他信息：电影照条目自己说类型、工作室与数据库链接，不占上次播放", () =>
        {
            var movie = new EmbyItem
            {
                Type = EmbyItemType.Movie,
                Genres = ["动画", "科幻"],
                Studios = [new EmbyStudio { Name = "TBS" }],
                ProviderIds = new()
                {
                    ["Tmdb"] = "42",
                    ["IMDB"] = "tt0000042",
                    ["Tvdb"] = "999",
                    ["Douban"] = "1234"
                },
                UserData = new EmbyUserData
                {
                    LastPlayedDate = new DateTimeOffset(2026, 10, 31, 10, 0, 0, TimeSpan.Zero)
                }
            };

            var facts = ItemDetail.OtherInfo(movie, null);
            Assert.Equal("类型,工作室,数据库链接", string.Join(',', facts.Select(fact => fact.Label)));
            Assert.Equal("动画、科幻", facts[0].Values[0].Text);
            Assert.Equal("TBS", facts[1].Values[0].Text);

            // 电影 TMDB 走 /movie/；TVDB 只有剧集页，电影的 id 不给链接；「上次播放日期」只给集页。
            var links = facts[2].Values;
            Assert.Equal("TMDB,IMDb,豆瓣", string.Join(',', links.Select(value => value.Text)));
            Assert.Equal("https://www.themoviedb.org/movie/42", links[0].Url);
            Assert.Equal("https://www.imdb.com/title/tt0000042/", links[1].Url);
            Assert.Equal("https://movie.douban.com/subject/1234/", links[2].Url);
        });

        Test("其他信息：集页读剧集的类型、工作室与链接，上次播放读这一集自己的", () =>
        {
            var played = new DateTimeOffset(2026, 10, 31, 10, 35, 30, TimeSpan.Zero);
            var episode = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                // 单集自己身上只有这一集自己的 Tvdb/IMDB —— 类型、工作室和剧集链接都在剧那一层。
                ProviderIds = new() { ["Tvdb"] = "12038890", ["IMDB"] = "tt45114169" },
                UserData = new EmbyUserData { LastPlayedDate = played }
            };
            var show = new EmbyItem
            {
                Type = EmbyItemType.Series,
                Genres = ["动画"],
                Studios = [new EmbyStudio { Name = "Tencent Video" }],
                ProviderIds = new() { ["Tmdb"] = "286171", ["Imdb"] = "tt35324004", ["Tvdb"] = "465020" }
            };

            var facts = ItemDetail.OtherInfo(episode, show);
            Assert.Equal("类型,工作室,数据库链接,上次播放日期",
                string.Join(',', facts.Select(fact => fact.Label)));
            Assert.Equal("动画", facts[0].Values[0].Text);
            Assert.Equal("Tencent Video", facts[1].Values[0].Text);

            var links = facts[2].Values;
            Assert.Equal("TMDB,IMDb,TVDB", string.Join(',', links.Select(value => value.Text)));
            Assert.Equal("https://www.themoviedb.org/tv/286171", links[0].Url);
            Assert.Equal("https://www.imdb.com/title/tt35324004/", links[1].Url);
            Assert.Equal("https://www.thetvdb.com/?tab=series&id=465020", links[2].Url);

            // 本地时间、固定格式；按当前机器的时区算，测试只钉住「和代码同一条换算」而不是某个时区。
            Assert.Equal(played.ToLocalTime().ToString("yyyy/M/d HH:mm", CultureInfo.InvariantCulture),
                facts[3].Values[0].Text);
        });

        Test("其他信息：剧集那一层还没回来时只留上次播放，不拿单集的 id 拼错链接", () =>
        {
            var episode = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                ProviderIds = new() { ["Tvdb"] = "12038890", ["IMDB"] = "tt45114169" },
                UserData = new EmbyUserData
                {
                    LastPlayedDate = new DateTimeOffset(2026, 10, 31, 10, 35, 30, TimeSpan.Zero)
                }
            };

            var facts = ItemDetail.OtherInfo(episode, null);
            Assert.Equal("上次播放日期", string.Join(',', facts.Select(fact => fact.Label)));

            // 剧页自 2026-11-02 起也有这一段（说的就是这部剧本自己），可空剧集照旧什么都不说；季不是这件事的
            // 主语（季页那一格永远空着），电影没有上次播放也一样可以整段为空。
            Assert.Equal(0, ItemDetail.OtherInfo(new EmbyItem { Type = EmbyItemType.Series }, null).Count);
            Assert.Equal(0, ItemDetail.OtherInfo(new EmbyItem { Type = EmbyItemType.Season }, null).Count);
            Assert.Equal(0, ItemDetail.OtherInfo(new EmbyItem { Type = EmbyItemType.Movie }, null).Count);
        });

        Test("其他信息：剧页照剧自己说类型、工作室与数据库链接，不占上次播放", () =>
        {
            var show = new EmbyItem
            {
                Type = EmbyItemType.Series,
                Genres = ["动画", "奇幻"],
                Studios = [new EmbyStudio { Name = "Wit Studio" }],
                ProviderIds = new()
                {
                    ["Tmdb"] = "286171",
                    ["Imdb"] = "tt35324004",
                    ["Tvdb"] = "465020",
                    ["Douban"] = "35287623"
                },
                // 剧集自己身上也可能带一个上次播放时间，可那一项是「这一集」的事（集页特有），剧页不列。
                UserData = new EmbyUserData
                {
                    LastPlayedDate = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero)
                }
            };

            var facts = ItemDetail.OtherInfo(show, null);
            Assert.Equal("类型,工作室,数据库链接", string.Join(',', facts.Select(fact => fact.Label)));
            Assert.Equal("动画、奇幻", facts[0].Values[0].Text);
            Assert.Equal("Wit Studio", facts[1].Values[0].Text);

            // 剧的 TMDB 走 /tv/、TVDB 是剧集页 —— 和集页读剧集那一层时同一套地址。
            var links = facts[2].Values;
            Assert.Equal("TMDB,IMDb,TVDB,豆瓣", string.Join(',', links.Select(value => value.Text)));
            Assert.Equal("https://www.themoviedb.org/tv/286171", links[0].Url);
            Assert.Equal("https://www.imdb.com/title/tt35324004/", links[1].Url);
            Assert.Equal("https://www.thetvdb.com/?tab=series&id=465020", links[2].Url);
            Assert.Equal("https://movie.douban.com/subject/35287623/", links[3].Url);
        });
    }

    /// <summary>
    /// 头图那一格有多高，以及它底下那张纸至少要多高 —— 「图一页面怎么改的一大片空白，改回去」和「滑到下面
    /// 不用显示背景了，五颜六色的太丑了」。前一句要的是「高跟窗口无关」，后一句要的是「纸补满看得见的那一段」。
    /// </summary>
    private static void RegisterHero()
    {
        Test("紧凑：页面窄过线就换单列版式", () =>
        {
            Assert.True(DetailHero.IsCompact(DetailHero.CompactFloor - 1));
            Assert.True(DetailHero.IsCompact(600));
            Assert.False(DetailHero.IsCompact(DetailHero.CompactFloor));
            Assert.False(DetailHero.IsCompact(1280));

            // 还没量到页宽（第一次布局之前）照走桌面版式：先按宽的布一遍、量出来再换，就是「闪一下」那一类跳。
            Assert.False(DetailHero.IsCompact(0));

            // 2026-11-08 用户令「窄窗口的触发阈值调更窄一些，改为当前数值的百分之八十」：
            // 断点 = 1024 × 0.8 = 819.2，不取整。819 是紧凑、820 是宽 —— 两侧各有一条探针用例
            // （DetailResponsive／EpisodeBand／DetailArtwork／State 的 819／820 两档）。
            Assert.Equal(819.2, DetailHero.CompactFloor);
            Assert.True(DetailHero.IsCompact(819));
            Assert.False(DetailHero.IsCompact(820));
        });

        Test("窄窗：窗口越窄，竖留白收得越紧", () =>
        {
            // 1440 以上一分不收，窄到紧凑断点收到最紧 —— 中间是一条两头平的 smoothstep。
            Assert.Equal(0d, DetailHero.Narrow(DetailHero.NarrowFrom));
            Assert.Equal(0d, DetailHero.Narrow(2200));
            Assert.Equal(1d, DetailHero.Narrow(DetailHero.NarrowTo));
            Assert.Equal(1d, DetailHero.Narrow(800));

            // 0 是「还没量」，按宽版式布（同 IsCompact 的约定），不是「窄到没有」。
            Assert.Equal(0d, DetailHero.Narrow(0));
            Assert.Equal(0d, DetailHero.Narrow(double.NaN));

            // 1280 上约一成七、1200 上约三成三；一路窄下去只增不减，拖窗口没有台阶。
            // （断点 2026-11-08 从 1024 压到 819.2 之后，同样的窗口落在曲线的更早一段：1280 从三成三掉到
            // 一成七，1200 从六成一掉到三成三 —— 越窄越紧凑这件事没变，只是「窄」的起点往后挪了。）
            Assert.True(Math.Abs(DetailHero.Narrow(1280) - 0.165) < 0.005);
            Assert.True(Math.Abs(DetailHero.Narrow(1200) - 0.3328) < 0.001);

            var previous = 1d;
            for (var width = DetailHero.NarrowTo + 1; width <= DetailHero.NarrowFrom; width += 7)
            {
                var now = DetailHero.Narrow(width);
                Assert.True(now <= previous, $"{width} 上反而收得更紧了（{previous:0.###} → {now:0.###}）");
                previous = now;
            }
        });

        Test("窄窗：两档之间一起收，越界和没量到都夹回两头", () =>
        {
            Assert.Equal(DetailHero.TailGapRoom,
                DetailHero.Between(DetailHero.TailGapRoom, DetailHero.TailGapTight, 0));
            Assert.Equal(DetailHero.TailGapTight,
                DetailHero.Between(DetailHero.TailGapRoom, DetailHero.TailGapTight, 1));
            Assert.Equal(22d, DetailHero.Between(28, 16, 0.5));

            // 越界按两头夹；NaN 当「还没量到」，给常态那一档。
            Assert.Equal(28d, DetailHero.Between(28, 16, -1));
            Assert.Equal(16d, DetailHero.Between(28, 16, 2));
            Assert.Equal(28d, DetailHero.Between(28, 16, double.NaN));
        });

        Test("正文：补满头图下面看得见的那一段", () =>
        {
            Assert.Equal(475d, DetailHero.BodyHeight(887, 412));
            Assert.Equal(475d, DetailHero.BodyHeight(886.6, 412));
            Assert.Equal(459d, DetailHero.BodyHeight(887, 428));
            Assert.Equal(458.5d, DetailHero.BodyHeight(887, 428.5));
        });

        Test("正文：比头图还矮的窗口上不要负数", () =>
        {
            // 窗口矮到带子都放不下时，纸没有下限可言 —— 该滚动，而不是撑出一格负高来。
            Assert.Equal(0d, DetailHero.BodyHeight(300, 412d));

            // 还没量到视口的那一下不是「窗口很矮」而是「还没量」，同样给 0。
            Assert.Equal(0d, DetailHero.BodyHeight(0, 412d));
            Assert.Equal(0d, DetailHero.BodyHeight(-40, 412d));
        });

        Test("头图海报：按图自己的形状装进那一格，不裁", () =>
        {
            // 2:3 的海报装进原来那个 210×300 的框：高吃满，宽收到 200 —— 收掉的那 10 就是从前上下各裁掉的那几像素
            // 换来的。0.7:1 那个框本身不是海报的形状，只是一格看着差不多的方框。
            Assert.Equal((200d, 300d), DetailHero.StillBox(667, 1000, 210, 300));

            // 图正好就是那个形状时一分不动。
            Assert.Equal((210d, 300d), DetailHero.StillBox(210, 300, 210, 300));

            // 没有海报的条目退到缩略图，那是一张 16:9 的图：这时候宽吃满、高收到 118，而不是把中间那一条裁出来。
            Assert.Equal((210d, 118d), DetailHero.StillBox(1280, 720, 210, 300));

            // 集页那一格（16:9，300×169）：16:9 的剧照正好填满，4:3 的老剧收窄到 225 宽 —— 两边都是整张画得下。
            Assert.Equal((300d, 169d), DetailHero.StillBox(1280, 720, 300, 169));
            Assert.Equal((225d, 169d), DetailHero.StillBox(1024, 768, 300, 169));
        });

        Test("头图海报：那一格只会收窄，不会撑大", () =>
        {
            // 版面全指望这一句：那一栏的宽由这张图给、带子的高按海报那一档算，撑大了就是把片名那一栏挤窄、
            // 把带子顶开。一张比框小的图也照样按框来 —— 收窄是为了不裁，不是为了照原尺寸画。
            foreach (var (pixelWidth, pixelHeight) in new[] { (667, 1000), (1280, 720), (60, 60), (4000, 20) })
            {
                var (width, height) = DetailHero.StillBox(pixelWidth, pixelHeight, 210, 300)!.Value;

                Assert.True(width <= 210 && height <= 300, $"{pixelWidth}×{pixelHeight} 撑出了框：{width}×{height}");
                Assert.True(width > 0 && height > 0, $"{pixelWidth}×{pixelHeight} 收成了一条线：{width}×{height}");
            }
        });

        Test("头图海报：尺寸不成话就不动那一格", () =>
        {
            // 位图还没解出来、或者报了个 0：那一格照旧用默认那一档，而不是缩成一条线。
            Assert.Null(DetailHero.StillBox(0, 1000, 210, 300));
            Assert.Null(DetailHero.StillBox(667, 0, 210, 300));
            Assert.Null(DetailHero.StillBox(-4, 1000, 210, 300));
            Assert.Null(DetailHero.StillBox(double.NaN, 1000, 210, 300));
            Assert.Null(DetailHero.StillBox(667, 1000, 0, 300));
            Assert.Null(DetailHero.StillBox(667, 1000, 210, double.PositiveInfinity));
        });

        Test("头图封面：按图自己的形状装进那一格，一个像素不裁", () =>
        {
            // 2:3 的剧海报装进集页那一格（260×375）：贴着高，宽收到 250 —— 比盒子窄，所以不裁。
            Assert.Equal((250d, 375d), DetailHero.StillBox(800, 1200, 260, 375));

            // 同一张图任何时候装出来都是同一个结果：那一格没有跟着窗口走的数。
            Assert.Equal((260d, 146d), DetailHero.StillBox(1920, 1080, 260, 375));

            // 其余页面那一格照旧 210×300。
            Assert.Equal((200d, 300d), DetailHero.StillBox(667, 1000, 210, 300));
        });

        Test("头图艺术图：那一格是一整格 16:9，图按形状装进去", () =>
        {
            // 16:9 的艺术图一分不裁地填满它 —— 这两个数正是照 16:9 挑的，所以盒子的比例本身就是规矩。
            Assert.Equal(DetailHero.CornerHeight * 16d / 9, DetailHero.CornerWidth);
            Assert.Equal((360d, 202d),
                DetailHero.StillBox(1280, 720, DetailHero.CornerWidth, DetailHero.CornerHeight));

            // 横画和竖画都完整装进上限盒，不裁切。
            Assert.Equal((270d, 202d),
                DetailHero.StillBox(1024, 768, DetailHero.CornerWidth, DetailHero.CornerHeight));
            Assert.Equal((114d, 202d),
                DetailHero.StillBox(1080, 1920, DetailHero.CornerWidth, DetailHero.CornerHeight));
            Assert.Equal(540d, DetailHero.CornerWidth * DetailHero.CornerScaleLimit);
        });

        Test("商店右上角：默认铺剧照，选艺术图才摆艺术图且只在宽版式", () =>
        {
            // 默认那一档：商店模式 + 有剧照，背景图/预告那一块在；选艺术图之后它让开。
            Assert.True(DetailHero.StoreBackdropShown(store: true, artwork: false, backdrop: true));
            Assert.False(DetailHero.StoreBackdropShown(store: true, artwork: true, backdrop: true));

            // 没有剧照就没有背景那一块，两种选择一个答案；沉浸档也不归这一句管。
            Assert.False(DetailHero.StoreBackdropShown(store: true, artwork: false, backdrop: false));
            Assert.False(DetailHero.StoreBackdropShown(store: false, artwork: false, backdrop: true));

            // 艺术图：商店 + 选艺术图 + 宽版式 + 图到手，少一样都不摆。
            Assert.True(DetailHero.StoreCornerArtShown(store: true, artwork: true, wide: true, art: true));
            Assert.False(DetailHero.StoreCornerArtShown(store: true, artwork: false, wide: true, art: true));
            Assert.False(DetailHero.StoreCornerArtShown(store: true, artwork: true, wide: false, art: true));
            Assert.False(DetailHero.StoreCornerArtShown(store: true, artwork: true, wide: true, art: false));
            Assert.False(DetailHero.StoreCornerArtShown(store: false, artwork: true, wide: true, art: true));
        });

        Test("头图罩子：跟着带子收，最高还是那一档", () =>
        {
            // 412 的带子上罩子正好坐满：带高减上面那道 20（440 的上限在这档够不着）。
            Assert.Equal(392d, DetailHero.ScrimSpan(412d));

            // 更高的带子（集页片名折行那种）才轮到上限咬合：600 的带子上罩子停在 440，上面留 20。
            Assert.Equal(DetailHero.ScrimHeight, DetailHero.ScrimSpan(600));

            // 收窄的那一档：带高减去上面那道 20。
            Assert.Equal(408d, DetailHero.ScrimSpan(428));
            Assert.Equal(280d - DetailHero.ScrimInset, DetailHero.ScrimSpan(280));

            // 还没量到时按那一档给，不给一个负数。
            Assert.Equal(DetailHero.ScrimHeight, DetailHero.ScrimSpan(0));
            Assert.Equal(0d, DetailHero.ScrimSpan(10));
        });

        Test("头图罩子：最浓那一档底下，最淡的那行小字仍读得出", () =>
        {
            // 罩子和尾部那一家黑，以及压在图上那两支墨（Palette 里的 EgOnScrim*，那两支不跟主题走）。
            var veil = ThemeColor.Parse("#0C0E11");
            var dim = ThemeColor.Parse("#C9D0D9");
            var ink = ThemeColor.Parse("#F3F5F8");

            // 最坏的剧照：最亮处按纯白算（雪景、白墙、天空）。Mix 就是 sRGB 上的这一次合成，屏上那一层
            // 半透明黑压下来得到的正是这个色。
            var worst = ThemeColor.Rgb(0xFF, 0xFF, 0xFF).Mix(veil, DetailHero.ScrimCeiling / 255d);

            // 简介那一段是 14 的字、走淡墨，所以它卡的是正文那条 4.5:1，不是大字号那条 3:1。
            var faint = ThemeColor.Contrast(dim, worst);
            var strong = ThemeColor.Contrast(ink, worst);

            Assert.True(faint >= 4.5, $"最淡的小字在最亮的剧照上只有 {faint:0.00}:1，罩子透过头了");
            Assert.True(strong >= 4.5, $"片名那支墨在最亮的剧照上只有 {strong:0.00}:1，罩子透过头了");
        });

        Test("商店版式：移除旧头图固定高度、分段纸面、标题栏洗色与角图缩放的入口", () =>
        {
            foreach (var name in new[] { "Immersive", "SubscriptionImmersive", "ImmersivePictureHeight", "FloatOrder" })
                Assert.Null(typeof(DetailHero).GetMethod(name));
            Assert.Null(typeof(DetailHero).GetMethod("ShowcaseSheetTop"));

            var retired = new[]
            {
                "Height", "WideHeight", "CompactHeight", "EpisodeHeight", "PictureHeight", "PictureCrop",
                "TailHeight", "TailPull", "PaperLineFor", "PaperHeight", "TopWash", "PaperCover",
                "WashedOver", "ShowsCorner", "ShowsStill", "CornerBoxWidth", "CornerScale", "Fit",
                "BackdropMaterial", "StorePictureWidth", "StorePictureHeight", "ScrimStops"
            };
            foreach (var name in retired) Assert.Equal(0, typeof(DetailHero).GetMember(name).Length, name);
        });

        Test("详情阅读底：遮罩保留默认墨色与上限，按头部实高连续收窄", () =>
        {
            Assert.Equal(0x0C, DetailHero.ScrimInk.R);
            Assert.Equal(0x0E, DetailHero.ScrimInk.G);
            Assert.Equal(0x11, DetailHero.ScrimInk.B);
            Assert.Equal(0xB8, DetailHero.ScrimCeiling);
            for (var height = 0.5; height <= 1000; height += 0.5)
            {
                var span = DetailHero.ScrimSpan(height);
                Assert.Equal(Math.Clamp(height - 20, 0, 440), span);
                Assert.True(span <= height);
            }
        });
    }

    /// <summary>
    /// The file from the reference the table was drawn to match: one 4K Dolby Vision video stream, one
    /// Atmos track, one subtitle, and a release name with a dot in every gap so 文 件 has to strip exactly
    /// one extension.
    /// </summary>
    private static MediaSource Silo() => new()
    {
        Path = @"\\nas\media\TV\Silo\Season 03\Silo.S03E09.2026.2160p.ATVP.WEB-DL.DV.H.265.DDP.5.1.Atmos-FROGWeb.mkv",
        Container = "mkv",
        Size = 11_596_411_699L,
        RunTimeTicks = 61 * Minute,
        Bitrate = 25_000_000,
        MediaStreams =
        [
            new MediaStream
            {
                Type = "Video",
                Codec = "hevc",
                Profile = "Main 10",
                Width = 3840,
                Height = 1606,
                BitRate = 24_200_000,
                BitDepth = 10,
                AverageFrameRate = 23.976023,
                VideoRange = "Dolby Vision"
            },
            new MediaStream { Type = "Audio", DisplayTitle = "English DDP 5.1 Atmos", BitRate = 768_000 },
            new MediaStream { Type = "Subtitle", DisplayTitle = "简体中文" }
        ]
    };

    private static EmbyItem Episode(string name, int? season, int? number, string series) => new()
    {
        Name = name,
        Type = EmbyItemType.Episode,
        SeriesName = series,
        ParentIndexNumber = season,
        IndexNumber = number
    };

    private static EmbyItem Season(string name, int unplayed, int? index = null) => new()
    {
        Name = name,
        Type = EmbyItemType.Season,
        IndexNumber = index,
        UserData = new EmbyUserData { UnplayedItemCount = unplayed }
    };

    private static EmbyItem Watched(string name) => new()
    {
        Name = name,
        Type = EmbyItemType.Episode,
        UserData = new EmbyUserData { Played = true }
    };

    private static EmbyItem Dated(
        string name, int year, int month, int day, int? season, int? number, bool watched = false) => new()
        {
            Name = name,
            Type = EmbyItemType.Episode,
            ParentIndexNumber = season,
            IndexNumber = number,
            PremiereDate = new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero),
            UserData = watched ? new EmbyUserData { Played = true } : null
        };

    private static EmbyItem Unwatched(string name) => new() { Name = name, Type = EmbyItemType.Episode };

    private static EmbyItem EpisodeOfSeason(EmbyItem season, int number, string name) => new()
    {
        Name = name,
        Type = EmbyItemType.Episode,
        SeasonId = season.Id,
        SeasonName = season.Name,
        ParentIndexNumber = season.IndexNumber,
        IndexNumber = number
    };

    private static EmbyUserData Resume(double percent, DateTimeOffset played) => new()
    {
        PlaybackPositionTicks = 10 * Minute,
        PlayedPercentage = percent,
        LastPlayedDate = played
    };

    private static DateTimeOffset At(int year, int month, int day, int hour) =>
        new(year, month, day, hour, 0, 0, TimeSpan.FromHours(8));

    /// <summary>
    /// Asserts one <see cref="ItemDetail.EpisodeScope"/> answer a field at a time, rather than comparing
    /// the tuple whole: two of the three are nullable, and a tuple literal holding <c>null</c> has no
    /// natural type for <see cref="Assert.Equal{T}"/> to infer from.
    /// </summary>
    private static void AssertScope(
        (string SeriesId, string? SeasonId, string? SeasonName) scope,
        string seriesId,
        string? seasonId,
        string? seasonName)
    {
        Assert.Equal(seriesId, scope.SeriesId);
        Assert.Equal(seasonId, scope.SeasonId);
        Assert.Equal(seasonName, scope.SeasonName);
    }
}
