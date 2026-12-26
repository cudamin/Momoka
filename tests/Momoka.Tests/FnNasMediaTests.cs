using System.Net;
using System.Text.Json.Nodes;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Infrastructure;
using Momoka.Media;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class FnNasMediaTests
{
    public static void Register()
    {
        RegisterRecovery();
        RegisterVersionDurations();
        RegisterSubtitleSwitch();
        RegisterDetailLists();
        RegisterContinueRemoval();
        RegisterMenuPrototype();
        Test("飞牛媒体：登录、媒体库命名和 token 失效后同身份恢复", () =>
        {
            using var fixture = new Fixture();
            fixture.Login();
            var scope = fixture.Session.Capture();
            Assert.True(scope.Connection.IsFnNas);
            Assert.True(scope.Connection.IsAdministrator == true);
            fixture.Transport.Expire = true;
            var libraries = scope.ExecuteAsync((client, ct) => client.GetViewsAsync(ct), default).GetAwaiter().GetResult();
            Assert.Equal("电影库", libraries.Single().Name);
            Assert.Equal(2, fixture.Transport.Logins);
            Assert.True(scope.IsCurrent);
            Assert.True(fixture.Transport.Paths.All(path => path.StartsWith("/v/api/", StringComparison.Ordinal)));
            fixture.Session.SignOut();
            Assert.False(scope.IsCurrent);
        });
        Test("飞牛帐号：改密码后保存新密码与新令牌，后续请求使用新令牌", () =>
        {
            using var fixture = new Fixture();
            fixture.Login();
            var scope = fixture.Session.Capture();
            fixture.Session.ApplyPasswordChange(scope, "fixture-new-password", "fixture-token-2");
            Assert.Equal("fixture-new-password", fixture.Account.ProtectedPassword);
            Assert.Equal("fixture-token-2", fixture.Account.ProtectedAccessToken);
            _ = fixture.Session.ExecuteAsync((client, ct) => client.FnNas.GetUserAsync(client.FnNasConnection, ct), default)
                .GetAwaiter().GetResult();
            Assert.Equal("fixture-token-2", fixture.Transport.Authorizations[^1]);
        });
        Test("飞牛媒体：已保存账号恢复验证真实用户并复用目录", () =>
        {
            using var fixture = new Fixture();
            fixture.Account.UserId = "user";
            fixture.Account.ProtectedAccessToken = PassthroughSecretProtector.Instance.Protect("fixture-token");
            Assert.True(fixture.Session.TryRestoreAsync(fixture.Server, fixture.Account, default).GetAwaiter().GetResult());
            Assert.Equal("电影库", fixture.Session.TakeRestoredViews()!.Single().Name);
            Assert.Equal(0, fixture.Transport.Logins);
        });
        Test("飞牛媒体：搜索按电影剧集分类且不会重复填充各分类", () =>
        {
            using var fixture = new Fixture(); fixture.Login();
            var result = fixture.Session.Client.GetItemsAsync(new ItemQuery
            { SearchTerm = "片名", IncludeItemTypes = [EmbyItemType.Movie], Limit = 20 }, default).GetAwaiter().GetResult();
            Assert.Equal(1, result.TotalRecordCount);
            Assert.Equal("movie", result.Items.Single().Id);
        });
        Test("飞牛媒体：非整页偏移拼接下一页且保留总数", () =>
        {
            using var fixture = new Fixture(); fixture.Login();
            var page = fixture.Session.Client.GetItemsAsync(new ItemQuery { StartIndex = 3, Limit = 2 }, default).GetAwaiter().GetResult();
            Assert.Equal(6, page.TotalRecordCount);
            Assert.Equal("item3,item4", string.Join(',', page.Items.Select(item => item.Id)));
        });
        Test("飞牛媒体：列表带上评分与清晰度供横幅卡显示", () =>
        {
            using var fixture = new Fixture(); fixture.Login();
            var page = fixture.Session.Client.GetItemsAsync(new ItemQuery { Limit = 1 }, default).GetAwaiter().GetResult();
            var item = page.Items.Single();
            Assert.Equal(8.4f, item.CommunityRating);
            Assert.Equal("1080p,4k", string.Join(',', item.Resolutions));
        });
        // 详情页的类型行曾经写着「1 · 10 · 2 · 9」（2026-11-08 用户问「这个 1．10·2·9 是何意味」）：
        // item.genres 是飞牛自己的题材 ID，名字在 tag/genres 那张表里。
        Test("飞牛媒体：题材 ID 换成中文名，原始 ID 留给回传服务端的请求", () =>
        {
            var names = new Dictionary<string, string> { ["1"] = "动作", ["10"] = "冒险", ["2"] = "科幻", ["9"] = "惊悚" };
            var item = FnNasMediaAdapter.Item(new JsonObject
            {
                ["guid"] = "movie",
                ["title"] = "奥德赛",
                ["type"] = "Movie",
                ["genres"] = new JsonArray(1, 10, 2, 9)
            }, names);

            Assert.Equal("动作,冒险,科幻,惊悚", string.Join(',', item.Genres));
            Assert.Equal("1,10,2,9", string.Join(',', item.NativeGenres), "回传服务端要的是 ID，不是名字");

            // 映射表没到手（tag/genres 读失败）时保留原始 ID：难看，但那是真读数，不猜也不留空。
            var raw = FnNasMediaAdapter.Item(new JsonObject
            { ["guid"] = "movie", ["type"] = "Movie", ["genres"] = new JsonArray(1, 10) });
            Assert.Equal("1,10", string.Join(',', raw.Genres));
            Assert.Equal("1,10", string.Join(',', raw.NativeGenres));

            // 表里没有的新题材原样留着。
            var unknown = FnNasMediaAdapter.Item(new JsonObject { ["type"] = "Movie", ["genres"] = new JsonArray(99) }, names);
            Assert.Equal("99", unknown.Genres.Single());
        });
        // 详情页只出现在 item/{guid} 里的那两格（2026-11-08 用户令「其他媒体库也有徽标、评级」）：徽标读
        // logos，家长分级读 content_ratings。字段名读的是官方 0.9.8 前端 —— hero 的
        // heroTitleProps:{logo:_(item.logos)}、信息行的 contentRatings（下划线转驼峰即 content_ratings）。
        Test("飞牛详情：徽标与家长分级按官方字段落到共享条目上", () =>
        {
            var item = FnNasMediaAdapter.Item(new JsonObject
            {
                ["guid"] = "movie",
                ["title"] = "奥德赛",
                ["type"] = "Movie",
                ["logos"] = "/poster/logo.webp",
                ["content_ratings"] = "TV-14"
            });

            Assert.Equal("/poster/logo.webp", item.ImageTags["Logo"]);
            Assert.Equal("TV-14", item.OfficialRating);
            Assert.Equal(EmbyImageStore.Logo, ItemArtwork.Plate(item)!.Value.ImageType,
                "有徽标的条目，剧名头上那一枚就是徽标");

            // 编辑表单那一头是单数 content_rating：两个键都认，先详情后表单。
            var edit = FnNasMediaAdapter.Item(new JsonObject
            { ["guid"] = "movie", ["type"] = "Movie", ["content_rating"] = "R" });
            Assert.Equal("R", edit.OfficialRating);

            // 两格都没有就是空着：不凭空造一张图，也不给一个猜的分级。
            var bare = FnNasMediaAdapter.Item(new JsonObject { ["guid"] = "movie", ["type"] = "Movie" });
            Assert.False(bare.ImageTags.ContainsKey("Logo"));
            Assert.Null(bare.OfficialRating);
        });
        // 卡片右上角那颗集数角标（2026-10-25 用户令「参考 Emby 库」）：飞牛列表里 local_number_of_episodes 是
        // 这部剧在库里的合计，local_number_of_seasons 是季数，两者各走各的字段。
        Test("飞牛媒体：剧集带本地集数，季与集不带", () =>
        {
            var series = FnNasMediaAdapter.Item(new JsonObject
            {
                ["guid"] = "series",
                ["title"] = "牧神记 年番1",
                ["type"] = "TV",
                ["local_number_of_seasons"] = 1,
                ["local_number_of_episodes"] = 14
            });
            Assert.Equal(1, series.ChildCount);
            Assert.Equal(14, series.LocalEpisodeCount);

            // 跨季的剧（真实服务器上 JOJO 本地两季共 3 集）：角标写整部剧的合计。
            var multi = FnNasMediaAdapter.Item(new JsonObject
            {
                ["guid"] = "jojo",
                ["title"] = "JOJO的奇妙冒险",
                ["type"] = "TV",
                ["local_number_of_seasons"] = 2,
                ["local_number_of_episodes"] = 3
            });
            Assert.Equal(2, multi.ChildCount);
            Assert.Equal(3, multi.LocalEpisodeCount);

            // 季自己的 local_number_of_episodes 是「这一季几集」，写在季卡上就是另一句话，所以不进这颗角标。
            var season = FnNasMediaAdapter.Item(new JsonObject
            {
                ["guid"] = "season",
                ["title"] = "第一季",
                ["type"] = "Season",
                ["season_number"] = 1,
                ["local_number_of_episodes"] = 13
            });
            Assert.Equal(13, season.ChildCount);
            Assert.Null(season.LocalEpisodeCount);
        });
        // 轮播底图（2026-10-25「只有飞牛登录时，首页没有轮播图」）：列表只发一张 2:3 海报，宽图在条目详情里。
        Test("飞牛轮播：缺宽图的条目去详情补背景图，已有宽图的不问", () =>
        {
            using var fixture = new Fixture(); fixture.Login();
            var asked = new List<string>();
            fixture.Transport.Override = (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith("/item/list", StringComparison.Ordinal)) return null;
                var id = path[(path.LastIndexOf('/') + 1)..];
                asked.Add(id);
                return Task.FromResult(FnNasItem(id, backdrop: id == "movie-b" ? "" : "/b/" + id + ".webp",
                    logo: id == "movie-a" ? "/logo/movie-a.webp" : "/logo/movie-b-detail.webp"));
            };

            var items = new List<EmbyItem>
            {
                new() { Id = "movie-a", Type = EmbyItemType.Movie, ImageTags = new() { ["Primary"] = "poster" } },
                new() { Id = "episode", Type = EmbyItemType.Episode, ImageTags = new() { ["Primary"] = "still", ["Thumb"] = "still" } },
                new()
                {
                    Id = "movie-b", Type = EmbyItemType.Movie,
                    ImageTags = new() { ["Primary"] = "poster", [EmbyImageStore.Logo] = "/logo/movie-b-list.webp" }
                }
            };
            var result = fixture.Session.Client.WithCarouselArtworkAsync(items, 3, default).GetAwaiter().GetResult();

            Assert.Equal("movie-a,movie-b", string.Join(',', asked), "只该给缺宽图的两条问详情（集已有 16:9 剧照）");
            Assert.Equal("/b/movie-a.webp", result[0].BackdropImageTags.Single());
            Assert.Equal("/logo/movie-a.webp", result[0].ImageTags[EmbyImageStore.Logo],
                "详情里的 logos 必须回填到轮播候选，才能由 BannerSlide 画出来");
            Assert.Equal(EmbyImageStore.Logo, ItemArtwork.Plate(result[0])!.Value.ImageType);
            Assert.Equal(0, result[2].BackdropImageTags.Count, "详情没有 backdrops 时不能凭空造一张");
            Assert.Equal("/logo/movie-b-list.webp", result[2].ImageTags[EmbyImageStore.Logo],
                "列表原本有徽标时不能被详情覆盖");
            Assert.True(result[1].ImageTags.ContainsKey("Thumb"), "已有宽图的那条不该被详情结果顶掉");

            // 单集已经够一张时不再问详情：一轮主页不该为已经站得住的幻灯片多花往返。
            asked.Clear();
            var fresh = new List<EmbyItem>
            {
                new() { Id = "movie-c", Type = EmbyItemType.Movie, ImageTags = new() { ["Primary"] = "poster" } },
                new() { Id = "episode-2", Type = EmbyItemType.Episode, ImageTags = new() { ["Primary"] = "still", ["Thumb"] = "still" } }
            };
            _ = fixture.Session.Client.WithCarouselArtworkAsync(fresh, 1, default).GetAwaiter().GetResult();
            Assert.Equal(0, asked.Count, "已经凑够张数时还去问详情");
        });
        Test("飞牛轮播：详情读不到时保留列表里的条目，不拖垮整页", () =>
        {
            using var fixture = new Fixture(); fixture.Login();
            fixture.Transport.Override = (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                return path.EndsWith("/item/list", StringComparison.Ordinal)
                    ? null
                    : Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            };

            var items = new List<EmbyItem> { new() { Id = "movie", Type = EmbyItemType.Movie, ImageTags = new() { ["Primary"] = "poster" } } };
            var result = fixture.Session.Client.WithCarouselArtworkAsync(items, 3, default).GetAwaiter().GetResult();

            Assert.Equal("movie", result.Single().Id);
            Assert.Equal(0, result.Single().BackdropImageTags.Count);
        });
        Test("飞牛媒体：集的 16:9 海报记成缩略图，竖版海报不记", () =>
        {
            var episode = FnNasMediaAdapter.Item(new JsonObject
            {
                ["guid"] = "ep",
                ["title"] = "第一集",
                ["type"] = "Episode",
                ["poster"] = "/still.webp",
                ["poster_width"] = 1920,
                ["poster_height"] = 1080
            });
            Assert.Equal("/still.webp", episode.ImageTags["Thumb"], "集的 poster 就是这一集的 16:9 剧照");
            Assert.Equal("/still.webp", episode.ImageTags["Primary"]);

            var series = FnNasMediaAdapter.Item(new JsonObject
            {
                ["guid"] = "tv",
                ["title"] = "剧",
                ["type"] = "TV",
                ["poster"] = "/poster.webp",
                ["poster_width"] = 1920,
                ["poster_height"] = 2560
            });
            Assert.False(series.ImageTags.ContainsKey("Thumb"), "竖版海报不是宽图，不能进轮播");

            var still = FnNasMediaAdapter.Item(new JsonObject
            {
                ["guid"] = "ep2",
                ["title"] = "第二集",
                ["type"] = "Episode",
                ["poster"] = "/poster.webp",
                ["still_path"] = "/still2.webp",
                ["poster_width"] = 1920,
                ["poster_height"] = 1080
            });
            Assert.Equal("/still2.webp", still.ImageTags["Thumb"], "服务器给了 still_path 就用它");
        });
        Test("飞牛文件夹：poster_list 作为封面拼图，去重后最多四张", () =>
        {
            var folder = FnNasMediaAdapter.Item(new JsonObject
            {
                ["guid"] = "bt",
                ["title"] = "BT",
                ["type"] = "Directory",
                ["poster"] = "",
                ["posters"] = new JsonArray(),
                ["poster_list"] = new JsonArray("/a.webp", "/b.webp", "/a.webp", "/c.webp", "/d.webp", "/e.webp")
            });
            Assert.Equal(EmbyItemType.Folder, folder.Type);
            Assert.Equal("/a.webp,/b.webp,/c.webp,/d.webp", string.Join(',', folder.PosterPaths));
            Assert.Equal("/a.webp", folder.ImageTags["Primary"], "文件夹没有单张 poster 时用第一张兜底");

            var empty = FnNasMediaAdapter.Item(new JsonObject
            {
                ["guid"] = "empty",
                ["title"] = "空文件夹",
                ["type"] = "Directory"
            });
            Assert.Equal(0, empty.PosterPaths.Count);
            Assert.False(empty.ImageTags.ContainsKey("Primary"));
        });
        Test("飞牛媒体库：Multiple 封皮取 posters 前三张拼墙，Single 只用上传的单张", () =>
        {
            // 实服 0.9.8：poster 为空、posters 四张、poster_type=0（Multiple），官网页端去重后取前三张并排。
            var multiple = FnNasMediaAdapter.Library(new JsonObject
            {
                ["guid"] = "lib",
                ["name"] = "电影",
                ["category"] = "Movie",
                ["poster"] = "",
                ["poster_type"] = 0,
                ["posters"] = new JsonArray("/a.webp", "/b.webp", "/a.webp", "/c.webp", "/d.webp")
            });
            Assert.Equal(EmbyItemType.CollectionFolder, multiple.Type);
            Assert.Equal("/a.webp,/b.webp,/c.webp", string.Join(',', multiple.PosterPaths));
            Assert.Equal("/a.webp", multiple.ImageTags["Primary"]);

            var single = FnNasMediaAdapter.Library(new JsonObject
            {
                ["guid"] = "lib2",
                ["name"] = "电视节目",
                ["category"] = "TV",
                ["poster"] = "/cover.webp",
                ["poster_type"] = 1,
                ["posters"] = new JsonArray("/a.webp", "/b.webp", "/c.webp")
            });
            Assert.Equal(0, single.PosterPaths.Count);
            Assert.Equal("/cover.webp", single.ImageTags["Primary"]);
        });
        Test("飞牛媒体：标记已看后使用季集列表选择下一集", () =>
        {
            using var fixture = new Fixture(); fixture.Login();
            var next = fixture.Session.Client.GetNextUpAsync(1, default, "series").GetAwaiter().GetResult();
            Assert.Equal("episode2", next.Single().Id);
            Assert.Equal("series", next.Single().SeriesId);
        });
        Test("飞牛时长：详情为零且 play/info 不带时长时采用同版视频流", () =>
        {
            using var fixture = new Fixture(); fixture.Login();
            fixture.Transport.Override = (request, _) =>
            {
                var data = request.RequestUri!.AbsolutePath switch
                {
                    "/v/api/v1/item/movie" => """{"guid":"movie","title":"电影","type":"Movie","duration":0}""",
                    "/v/api/v1/play/info" => """{"ts":142}""",
                    "/v/api/v1/stream/list/movie" => """
                        {"files":[{"guid":"file","path":"/media/test.mkv"}],
                         "video_streams":[{"guid":"video","media_guid":"file","index":0,"codec_name":"h264","duration":7733.75}],
                         "audio_streams":[{"guid":"audio","media_guid":"file","index":1,"codec_name":"aac"}]}
                        """,
                    _ => null
                };
                return data is null ? null : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent("{\"code\":0,\"data\":" + data + "}") });
            };
            var item = fixture.Session.Client.GetItemAsync("movie", default).GetAwaiter().GetResult();
            var source = item.MediaSources.Single();
            Assert.Equal(77_337_500_000L, source.RunTimeTicks);
            Assert.Equal(source.RunTimeTicks, item.RunTimeTicks, "电影详情时长从默认媒体版本补齐");
            Assert.Equal(142 * TimeSpan.TicksPerSecond, item.ResumeTicks, "已有续播点保留");
            var planner = new PlaybackPlanner(fixture.Settings, new ShaderGroupResolver(fixture.Settings.Shaders));
            var request = planner.Plan(new PlaybackTicket { Item = item, Source = source, StartTicks = item.ResumeTicks }, fixture.Session.Connection!);
            Assert.Equal(source.RunTimeTicks!.Value, request.RunTimeTicks);
            var record = FnNasMediaAdapter.PlaybackRecord(new PlaybackReport
            {
                ItemId = item.Id,
                MediaSourceId = source.Id,
                PlaySessionId = "fixture",
                PositionTicks = item.ResumeTicks,
                FnNasSelection = request.FnNasSelection
            });
            Assert.Equal(7733L, record["duration"]!.GetValue<long>(), "上报仍用整数秒，不再覆写成零时长");
        });
        Test("飞牛时长：多版本各取自己的文件或视频流，文件时长优先", () =>
        {
            using var fixture = new Fixture(); fixture.Login();
            fixture.Transport.Override = (request, _) =>
                request.RequestUri!.AbsolutePath.EndsWith("/stream/list/movie", StringComparison.Ordinal)
                    ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""
                            {"code":0,"data":{
                             "files":[{"guid":"file-a","path":"/media/a.mkv"},
                                      {"guid":"file-b","path":"/media/b.mkv","duration":120},
                                      {"guid":"file-c","path":"/media/c.mkv"}],
                             "video_streams":[{"guid":"video-b","media_guid":"file-b","duration":100},
                                              {"guid":"video-a","media_guid":"file-a","duration":95.25},
                                              {"guid":"unrelated","media_guid":"missing","duration":999}],
                             "audio_streams":[]}}
                            """)
                    }) : null;
            var item = fixture.Session.Client.GetItemAsync("movie", default).GetAwaiter().GetResult();
            Assert.Equal(95_250 * TimeSpan.TicksPerMillisecond, item.MediaSources[0].RunTimeTicks);
            Assert.Equal(120 * TimeSpan.TicksPerSecond, item.MediaSources[1].RunTimeTicks, "文件的正时长优先于视频流");
            Assert.Equal(90 * TimeSpan.TicksPerSecond, item.MediaSources[2].RunTimeTicks, "无流时退详情，不能借别版的 999 秒");
            Assert.Equal(90 * TimeSpan.TicksPerSecond, item.RunTimeTicks, "已有正详情时长不被另一版覆盖");
        });
        Test("飞牛时长：零负值与非有限值不成为播放时长", () =>
        {
            using var fixture = new Fixture(); fixture.Login();
            fixture.Transport.Override = (request, _) =>
            {
                var data = request.RequestUri!.AbsolutePath switch
                {
                    "/v/api/v1/item/movie" => """{"guid":"movie","title":"电影","type":"Movie","duration":0}""",
                    "/v/api/v1/play/info" => """{"ts":12,"duration":0}""",
                    "/v/api/v1/stream/list/movie" => """
                        {"files":[{"guid":"file","path":"/media/test.mkv","duration":"Infinity"}],
                         "video_streams":[{"guid":"video","media_guid":"file","duration":"NaN"},
                                          {"guid":"negative","media_guid":"file","duration":-1},
                                          {"guid":"zero","media_guid":"file","duration":0}],
                         "audio_streams":[]}
                        """,
                    _ => null
                };
                return data is null ? null : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent("{\"code\":0,\"data\":" + data + "}") });
            };
            var item = fixture.Session.Client.GetItemAsync("movie", default).GetAwaiter().GetResult();
            Assert.Null(item.MediaSources.Single().RunTimeTicks, "没有正的有限时长就保持未知，不制造 0 或最大时长");
            Assert.Equal(12 * TimeSpan.TicksPerSecond, item.ResumeTicks);
        });
        foreach (var (status, code, expected) in new[]
        {
            (HttpStatusCode.OK, -7015, "STRM"),
            (HttpStatusCode.Forbidden, -2, "权限")
        })
        {
            Test("飞牛详情：播放访问被拒时说明原因，保留会话且不重试 " + expected, () =>
            {
                using var fixture = new Fixture();
                fixture.Login();
                var scope = fixture.Session.Capture();
                const string playInfo = "/v/api/v1/play/info";
                fixture.Transport.Override = (request, _) => request.RequestUri!.AbsolutePath == playInfo
                    ? Task.FromResult(new HttpResponseMessage(status)
                    {
                        Content = new StringContent($$"""{"code":{{code}},"msg":"private-detail"}""")
                    }) : null;
                var error = Assert.Catch<EmbyApiException>(() => scope.ExecuteAsync((client, ct) => client.GetItemAsync("movie", ct), default)
                    .GetAwaiter().GetResult());
                Assert.Contains(expected, error.Message);
                Assert.DoesNotContain("private-detail", error.ToString());
                Assert.False(error is EmbyTokenExpiredException or EmbyAuthenticationException);
                Assert.True(scope.IsCurrent);
                Assert.Equal(1, fixture.Transport.Logins);
                Assert.Equal(1, fixture.Transport.Paths.Count(path => path == playInfo));
                Assert.False(fixture.Transport.Paths.Contains("/v/api/v1/play/record"));
                fixture.Transport.Override = null;
                Assert.Equal("movie", scope.ExecuteAsync((client, ct) => client.GetItemAsync("movie", ct), default).GetAwaiter().GetResult().Id);
            });
        }
        Test("飞牛媒体：详情原画、音轨和续播进入播放规划及进度请求", () =>
        {
            using var fixture = new Fixture(); fixture.Login();
            var item = fixture.Session.Client.GetItemAsync("movie", default).GetAwaiter().GetResult();
            var source = item.MediaSources.Single();
            var planner = new PlaybackPlanner(fixture.Settings, new ShaderGroupResolver(fixture.Settings.Shaders));
            var request = planner.Plan(new PlaybackTicket { Item = item, Source = source, StartTicks = 12 * TimeSpan.TicksPerSecond }, fixture.Session.Connection!);
            Assert.Equal("/v/api/v1/media/range/file", request.MediaUrl.AbsolutePath);
            Assert.Equal("", request.MediaUrl.Query);
            Assert.Equal(12d, request.StartSeconds);
            Assert.Equal("Authorization", request.HttpHeaders.Single().Key);
            Assert.Equal("audio", request.FnNasSelection!.AudioGuid(1));
            Assert.Equal("1080p", request.FnNasSelection.Resolution, "resolution 取视频流的 resolution_type");
            var record = FnNasMediaAdapter.PlaybackRecord(new PlaybackReport
            { ItemId = item.Id, PlaySessionId = "fixture", MediaSourceId = source.Id, PositionTicks = 23 * TimeSpan.TicksPerSecond, AudioStreamIndex = 1, FnNasSelection = request.FnNasSelection });
            Assert.Equal("video", record["video_guid"]!.GetValue<string>());
            Assert.Equal("audio", record["audio_guid"]!.GetValue<string>());
            Assert.Equal("_no_display_", record["subtitle_guid"]!.GetValue<string>(), "没选字幕要发官方那个占位符");
            Assert.Equal("1080p", record["resolution"]!.GetValue<string>());
            Assert.Equal(8_000_000, record["bitrate"]!.GetValue<int>());
            Assert.Equal(23L, record["ts"]!.GetValue<long>());
            Assert.Equal(90L, record["duration"]!.GetValue<long>());
            source.DirectStreamUrl = new Uri("https://external.invalid/file");
            Assert.Throws<InvalidOperationException>(() => planner.Plan(new PlaybackTicket { Item = item, Source = source }, fixture.Session.Connection!));
        });
        Test("飞牛媒体：color_range_type 数组与 dv_profile 折成 HDR/DV 角标", () =>
        {
            using var fixture = new Fixture(); fixture.Login();
            // 这个字段两种形状都见过：流接口写字符串（"SDR"），条目接口写数组（["SDR"]）；dv_profile 是
            // Dolby Vision 的档位（0＝没有 DV）。两个合起来才是 HDR/DV（用户令 2026-10-25）。
            fixture.Transport.Override = (request, _) =>
                request.RequestUri!.AbsolutePath.EndsWith("/stream/list/movie", StringComparison.Ordinal)
                    ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            "{\"code\":0,\"data\":{\"files\":[{\"guid\":\"file\",\"path\":\"/media/test.mkv\"}],"
                            + "\"video_streams\":[{\"guid\":\"video\",\"media_guid\":\"file\",\"index\":0,"
                            + "\"codec_name\":\"hevc\",\"height\":2160,\"color_range_type\":[\"HDR10\"],\"dv_profile\":8}],"
                            + "\"audio_streams\":[{\"guid\":\"audio\",\"media_guid\":\"file\",\"index\":1,\"codec_name\":\"flac\"}]}}",
                            System.Text.Encoding.UTF8, "application/json")
                    })
                    : null;

            var item = fixture.Session.Client.GetItemAsync("movie", default).GetAwaiter().GetResult();
            var source = item.MediaSources.Single();
            Assert.Equal("HDR10", source.PrimaryVideoStream!.VideoRange, "数组形状要取第一项，不能把 [\"HDR10\"] 整个塞进去");
            Assert.Equal("DOVI", source.PrimaryVideoStream!.VideoRangeType);
            Assert.Equal("4K  ·  HEVC  ·  HDR/DV  ·  FLAC", PlaybackTitles.Subline(source));
        });
        Test("飞牛进度：ts 与 duration 取整数秒，发的是整数字面量", () =>
        {
            var selection = Selection(90 * TimeSpan.TicksPerSecond + 7_000_000);
            var record = Record(selection, 5 * TimeSpan.TicksPerSecond + 9_000_000);
            Assert.Equal(5L, Whole(record, "ts"), "5.9 秒要发 5");
            Assert.Equal(90L, Whole(record, "duration"), "90.7 秒要发 90");
            Assert.Equal("5", record["ts"]!.ToJsonString());
            Assert.Equal(0L, Whole(Record(selection, 4_000_000), "ts"), "0.4 秒要发 0");
            Assert.Equal(0L, Whole(Record(selection, -3 * TimeSpan.TicksPerSecond), "ts"), "负值钳到 0");
        });
        Test("飞牛进度：没有字幕或索引失效发 _no_display_，命中索引发该轨 GUID", () =>
        {
            var selection = Selection();
            Assert.Equal("subtitle", selection.SubtitleGuid(3));
            Assert.Equal("_no_display_", selection.SubtitleGuid(null));
            Assert.Equal("_no_display_", selection.SubtitleGuid(9), "索引在映射里找不到时不能发空串");
            Assert.Equal("subtitle", Record(selection, 0, subtitle: 3)["subtitle_guid"]!.GetValue<string>());
            Assert.Equal("_no_display_", Record(selection, 0)["subtitle_guid"]!.GetValue<string>());

            var noTracks = FnNasPlaybackSelectionPaths.FromSource(Source(Video()), 0);
            Assert.Equal("_no_display_", Record(noTracks, 0)["subtitle_guid"]!.GetValue<string>());
        });
        Test("飞牛进度：音轨索引缺失或失效时回退默认音轨", () =>
        {
            var selection = Selection();
            Assert.Equal("audio-default", selection.DefaultAudioGuid);
            Assert.Equal("audio-default", selection.AudioGuid(null), "索引为空要回退默认音轨");
            Assert.Equal("audio-default", selection.AudioGuid(9), "索引在映射里找不到也要回退");
            Assert.Equal("audio-second", selection.AudioGuid(2));
            Assert.Equal("audio-default", Record(selection, 0)["audio_guid"]!.GetValue<string>());

            var unnamed = Source(Video(), Audio(1, "audio-first"), Audio(2, "audio-second"));
            Assert.Equal("audio-first", FnNasPlaybackSelectionPaths.FromSource(unnamed, 0).AudioGuid(null),
                "服务器没点默认音轨时退到第一条带 GUID 的音轨");

            var blankDefault = Source(Video(),
                new MediaStream { Index = 1, Type = "Audio", IsDefault = true }, Audio(2, "audio-second"));
            blankDefault.DefaultAudioStreamIndex = 1;
            Assert.Equal("audio-second", FnNasPlaybackSelectionPaths.FromSource(blankDefault, 0).AudioGuid(null),
                "点名的默认音轨没有 GUID 时也要退到第一条带 GUID 的");

            var noAudio = FnNasPlaybackSelectionPaths.FromSource(Source(Video()), 0);
            Assert.Equal("", noAudio.AudioGuid(null), "一条音轨都没有时播放器也没音轨可报");
            Assert.Equal("", Record(noAudio, 0)["audio_guid"]!.GetValue<string>());
        });
        Test("飞牛进度：resolution 与 bitrate 取实际视频流，取不到时是空串与 0", () =>
        {
            var selection = Selection();
            Assert.Equal("1080p", selection.Resolution);
            Assert.Equal(8_000_000, selection.Bitrate);
            var record = Record(selection, 0);
            Assert.Equal("1080p", record["resolution"]!.GetValue<string>());
            Assert.Equal(8_000_000, record["bitrate"]!.GetValue<int>());

            var unknown = FnNasPlaybackSelectionPaths.FromSource(Source(Video(resolutionType: null, bitrate: null)), 0);
            Assert.Equal("", unknown.Resolution);
            Assert.Equal(0, unknown.Bitrate);
            Assert.Equal("", Record(unknown, 0)["resolution"]!.GetValue<string>());
            Assert.Equal(0, Record(unknown, 0)["bitrate"]!.GetValue<int>());

            var audioOnly = FnNasPlaybackSelectionPaths.FromSource(Source(Audio(1, "audio")), 0);
            Assert.Equal("", audioOnly.Resolution, "没有视频流时不能发 original");
            Assert.Equal(0, audioOnly.Bitrate);
        });
        Test("飞牛查询：空的类型与题材不发空数组（真实服务器对空数组回 -4）", () =>
        {
            var empty = FnNasMediaAdapter.Query(new ItemQuery { Limit = 24, SortBy = EmbySortBy.DateAdded, Descending = true });
            var tags = empty["tags"]!.AsObject();
            Assert.Equal(0, tags.Count, "没有筛选时 tags 里不该出现空数组");
            Assert.Equal("create_time", empty["sort_column"]!.GetValue<string>());

            var filtered = FnNasMediaAdapter.Query(new ItemQuery
            {
                IncludeItemTypes = [EmbyItemType.Movie, EmbyItemType.Series],
                IsPlayed = true,
                Limit = 24
            });
            var filteredTags = filtered["tags"]!.AsObject();
            Assert.Equal("Movie,TV", string.Join(',', filteredTags["type"]!.AsArray().Select(node => node!.GetValue<string>())));
            Assert.Equal("1", filteredTags["watched"]!.GetValue<string>());
            Assert.Throws<NotSupportedException>(() => FnNasMediaAdapter.Query(new ItemQuery { Genre = "动画" }),
                "题材取值形状未核对，不能把猜的数组发给服务器换 -4");
        });
        Test("飞牛媒体：菜单只提供适用操作且不向 Emby 路径发送请求", () =>
        {
            using var fixture = new Fixture(); fixture.Login();
            // 官方 Dq：管理版本／解除匹配要求已刮削（trim_id）；未刮削的电影只剩手动匹配、刷新、编辑与删除。
            var scraped = new EmbyItem { Id = "m", Name = "电影", Type = EmbyItemType.Movie, FnNasTrimId = "trim-1" };
            var commands = ItemMenu.For(scraped, fnNas: true);
            Assert.True(commands.Where(row => row.Command is not null).All(row => ItemMenu.Supports(row.Command!.Value, false, true)));
            Assert.Equal("管理版本,手动匹配影片,解除匹配影片,刷新元数据,编辑元数据,删除",
                string.Join(',', commands.Where(row => row.Command is ItemCommand.ManageVersions or ItemCommand.FnNasMatch
                    or ItemCommand.FnNasUnmatch or ItemCommand.RefreshMetadata or ItemCommand.EditMetadata
                    or ItemCommand.Delete).Select(row => row.Label)));
            var unscraped = ItemMenu.For(new EmbyItem { Id = "m", Name = "电影", Type = EmbyItemType.Movie }, fnNas: true);
            Assert.Equal("手动匹配影片,刷新元数据,编辑元数据,删除",
                string.Join(',', unscraped.Where(row => row.Command is ItemCommand.ManageVersions or ItemCommand.FnNasMatch
                    or ItemCommand.FnNasUnmatch or ItemCommand.RefreshMetadata or ItemCommand.EditMetadata
                    or ItemCommand.Delete).Select(row => row.Label)));

            var series = ItemMenu.For(new EmbyItem { Id = "s", Name = "剧", Type = EmbyItemType.Series, FnNasTrimId = "trim-2" }, fnNas: true);
            Assert.False(series.Any(row => row.Command == ItemCommand.ManageVersions));
            Assert.True(series.Any(row => row.Command == ItemCommand.FnNasMatch));
            Assert.True(series.Any(row => row.Command == ItemCommand.FnNasUnmatch));
            Assert.True(series.Any(row => row.Command == ItemCommand.Delete));

            var before = fixture.Transport.Paths.Count;
            Assert.Throws<NotSupportedException>(() => fixture.Session.Client.ScanLibraryAsync(default).GetAwaiter().GetResult());
            Assert.Equal(before, fixture.Transport.Paths.Count);
        });
        Test("生效筛选标签行：Emby／Jellyfin／飞牛不显示，Plex 保留", () =>
        {
            foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.FnMusic })
                Assert.False(ServerCapabilitiesProfile.For(kind).ShowsActiveFilterChips, kind + " 不显示生效筛选标签行");
            Assert.True(ServerCapabilitiesProfile.For(MediaServerKind.Plex).ShowsActiveFilterChips, "Plex 分区目录保留生效筛选标签行");
        });
        Test("飞牛筛选：选择写成 item/list 的 tags，空值不发", () =>
        {
            var filters = new FnNasFilterSelection { Type = "Movie", Watched = "1" };
            filters.Genres.Add("2");
            filters.Genres.Add("7");
            filters.Resolutions.Add("4k");
            filters.ColorRanges.Add("HDR10");
            filters.AudioTypes.Add("Stereo");
            filters.Locations.Add("CN");
            filters.Decades.Add("2020s");
            filters.RecognitionStatuses.Add("1");
            filters.RecognitionStatuses.Add("2");

            var query = FnNasMediaAdapter.Query(new ItemQuery
            {
                IncludeItemTypes = [EmbyItemType.Series],
                Limit = 30,
                SortBy = EmbySortBy.Name,
                FnNasFilters = filters
            });
            var tags = query["tags"]!.AsObject();
            Assert.Equal("Movie", tags["type"]!.AsArray().Single()!.GetValue<string>());
            // 官方前端的筛选每一类只留一个值：题材是单数整数，其余是单数字段；发数组会被服务器当坏请求。
            Assert.Equal(2, tags["genres"]!.GetValue<int>());
            Assert.Equal("4k", tags["resolution"]!.GetValue<string>());
            Assert.Equal("HDR10", tags["color_range"]!.GetValue<string>());
            Assert.Equal("Stereo", tags["audio_type"]!.GetValue<string>());
            Assert.Equal("CN", tags["locate"]!.GetValue<string>());
            Assert.Equal("2020s", tags["decade"]!.GetValue<string>());
            Assert.Equal("1", tags["recognition_status"]!.GetValue<string>());
            Assert.Equal("1", tags["watched"]!.GetValue<string>());
            Assert.False(tags.ContainsKey("resolutions") || tags.ContainsKey("decades"), "请求键必须是单数");

            var plain = FnNasMediaAdapter.Query(new ItemQuery { Limit = 30, SortBy = EmbySortBy.Name });
            Assert.Equal(0, plain["tags"]!.AsObject().Count);
        });
        Test("飞牛筛选：标签选项换成中文且映射缺失时保留原值", () =>
        {
            var tags = JsonNode.Parse("""
                {"genres":[2,7],"resolutions":["4k","1080P"],"color_range":["HDR10","SDR"],
                 "audio_type":["Stereo","Dolby Atmos","DolbySurround","DolbyAtmos"],"locate":["CN","XX"],
                 "decades":["Recent","2020s"],"recognition_status":[1,2,3]}
                """)!.AsObject();
            var genres = JsonNode.Parse("""[{"id":2,"value":"动画"},{"id":7,"value":"动作"}]""")!.AsArray()
                .Select(node => node!.AsObject()).ToArray();
            var countries = JsonNode.Parse("""[{"key":"CN","value":"中国大陆"},{"key":"CN","value":"重复"}]""")!.AsArray()
                .Select(node => node!.AsObject()).ToArray();

            var options = FnNasMediaAdapter.FilterOptions(tags, genres, countries);
            Assert.Equal("动画,动作", string.Join(',', options.Genres.Select(option => option.Label)));
            Assert.Equal("4k,1080P", string.Join(',', options.Resolutions.Select(option => option.Label)));
            Assert.Equal("HDR10,SDR", string.Join(',', options.ColorRanges.Select(option => option.Label)));
            Assert.Equal("立体声,杜比全景声,杜比环绕,杜比全景声",
                string.Join(',', options.AudioTypes.Select(option => option.Label)));
            Assert.Equal("中国大陆,XX", string.Join(',', options.Locations.Select(option => option.Label)));
            Assert.Equal("今年,2020年代", string.Join(',', options.Decades.Select(option => option.Label)));
            Assert.Equal("未匹配,已匹配,读取 NFO",
                string.Join(',', options.RecognitionStatuses.Select(option => option.Label)));
        });
        Test("飞牛筛选：经客户端读取 tag/list、题材与地区映射", () =>
        {
            using var fixture = new Fixture(); fixture.Login();
            var options = fixture.Session.Client.GetFnNasFilterOptionsAsync("library", null, null, false, "zh-CN", default)
                .GetAwaiter().GetResult();
            Assert.Equal("动画,动作", string.Join(',', options.Genres.Select(option => option.Label)));
            Assert.Equal("中国大陆", options.Locations.Single().Label);
            Assert.True(fixture.Transport.RequestUris.Contains("/v/api/v1/tag/list?ancestor_guid=library&is_favorite=0"));
            Assert.True(fixture.Transport.RequestUris.Contains("/v/api/v1/tag/genres?lan=zh-CN"));
            Assert.True(fixture.Transport.RequestUris.Contains("/v/api/v1/tag/iso3166?lan=zh-CN"));
        });
        Test("飞牛筛选：行集合照官网页端按默认类型与文件夹裁剪", () =>
        {
            Assert.Equal(FnNasLibraryQuery.All, FnNasLibraryQuery.DefaultType("movies", false));
            Assert.Equal(FnNasLibraryQuery.All, FnNasLibraryQuery.DefaultType("tvshows", false));
            Assert.Equal(FnNasLibraryQuery.All, FnNasLibraryQuery.DefaultType("mixed", false));
            Assert.Equal(FnNasLibraryQuery.Other, FnNasLibraryQuery.DefaultType("homevideos", false));
            Assert.Null(FnNasLibraryQuery.DefaultType("mixed", true));

            Assert.Equal("type,genres,resolutions,color_range,audio_type,locate,decades,recognition_status,watched",
                string.Join(',', FnNasFilterCatalog.Rows(FnNasLibraryQuery.All, false)));
            Assert.Equal("resolutions,color_range,audio_type,watched",
                string.Join(',', FnNasFilterCatalog.Rows(FnNasLibraryQuery.Other, false)));
            Assert.Equal("resolutions,color_range,audio_type,watched",
                string.Join(',', FnNasFilterCatalog.Rows("Episode", false)));
            Assert.Equal("resolutions,color_range,audio_type,watched",
                string.Join(',', FnNasFilterCatalog.Rows(null, true)));
            Assert.Equal("genres", string.Join(',', FnNasFilterCatalog.Rows(FnNasLibraryQuery.Live, false)));
        });
        Test("飞牛筛选：tag/list 对文件夹发 parent_guid，对「其他」库发 Directory,Video", () =>
        {
            using var fixture = new Fixture(); fixture.Login();
            fixture.Session.Client.GetFnNasFilterOptionsAsync(null, "folder", null, false, "zh-CN", default)
                .GetAwaiter().GetResult();
            Assert.True(fixture.Transport.RequestUris.Contains("/v/api/v1/tag/list?parent_guid=folder&is_favorite=0"));

            fixture.Session.Client.GetFnNasFilterOptionsAsync("library", null, "Directory,Video", false, "zh-CN", default)
                .GetAwaiter().GetResult();
            Assert.True(fixture.Transport.RequestUris.Contains(
                "/v/api/v1/tag/list?ancestor_guid=library&is_favorite=0&type=Directory%2CVideo"));
        });
        Test("飞牛库根：不论分类都带官方 All 类型；文件夹下钻改发 parent_guid", () =>
        {
            // 真实服务器 0.9.8（2026-11-01 只读）：库的 category 不描述内容 ——「混合影片」标成
            // Movie，里面是 12 部剧 + 1 部电影 + 1 个文件夹；「电视节目」标成 TV，里面还有 2 部电影
            // 和 7 个文件夹。官网页端库根一律按 All 问四类，照分类收窄会让库页少掉大半内容。
            foreach (var collection in new[] { "mixed", "movies", "tvshows" })
            {
                var root = FnNasMediaAdapter.Query(new ItemQuery
                {
                    ParentId = "library-" + collection,
                    Limit = 24,
                    IncludeItemTypes = FnNasLibraryQuery.Types(collection)
                });
                Assert.Equal("Movie,TV,Directory,Video",
                    string.Join(',', root["tags"]!["type"]!.AsArray().Select(node => node!.GetValue<string>())));
                Assert.Equal("library-" + collection, root["ancestor_guid"]!.GetValue<string>());
                Assert.False(root.ContainsKey("parent_guid"));
            }

            var mixed = FnNasMediaAdapter.Query(new ItemQuery
            {
                ParentId = "mix",
                Limit = 24,
                IncludeItemTypes = FnNasLibraryQuery.Types("mixed")
            });
            Assert.Equal("mix", mixed["ancestor_guid"]!.GetValue<string>());
            Assert.False(mixed.ContainsKey("parent_guid"));

            var others = FnNasMediaAdapter.Query(new ItemQuery
            {
                ParentId = "others",
                Limit = 24,
                IncludeItemTypes = FnNasLibraryQuery.Types("homevideos")
            });
            Assert.Equal("Directory,Video",
                string.Join(',', others["tags"]!["type"]!.AsArray().Select(node => node!.GetValue<string>())));

            var folder = FnNasMediaAdapter.Query(new ItemQuery
            {
                ParentId = "folder",
                Limit = 24,
                FnNasDirectChildren = true
            });
            Assert.Equal("folder", folder["parent_guid"]!.GetValue<string>());
            Assert.False(folder.ContainsKey("ancestor_guid"));
            Assert.Equal(0, folder["tags"]!.AsObject().Count, "文件夹页没有默认类型");
            // 实服 0.9.8：parent_guid + exclude_grouped_video=1 回 total=0，下钻必须不带这一位。
            Assert.False(folder.ContainsKey("exclude_grouped_video"), "文件夹页不能带 exclude_grouped_video");
        });
        Test("飞牛媒体库：mediadb/sum 的按库计数补到 RecursiveItemCount", () =>
        {
            var summary = JsonNode.Parse("""{"library":54,"missing":-1,"total":54}""")!.AsObject();
            Assert.Equal(54, FnNasMediaAdapter.SummaryCount(summary, "library"));
            Assert.Null(FnNasMediaAdapter.SummaryCount(summary, "missing"));
            Assert.Null(FnNasMediaAdapter.SummaryCount(summary, ""));

            using var fixture = new Fixture(); fixture.Login();
            var libraries = fixture.Session.Client.GetViewsAsync(default).GetAwaiter().GetResult();
            Assert.Equal(54, libraries.Single().RecursiveItemCount);
            Assert.True(fixture.Transport.RequestUris.Contains("/v/api/v1/mediadb/sum"));
        });
        Test("飞牛筛选：计数、清空与克隆互不影响", () =>
        {
            var selection = new FnNasFilterSelection { Type = "Movie", Watched = "1" };
            selection.Genres.Add("2");
            selection.Resolutions.Add("4k");
            Assert.False(selection.IsBlank);
            Assert.Equal(4, selection.Count);

            var clone = selection.Clone();
            clone.Genres.Add("7");
            Assert.Equal(1, selection.Genres.Count);
            Assert.Equal(2, clone.Genres.Count);

            selection.Clear();
            Assert.True(selection.IsBlank);
            Assert.Equal(0, selection.Count);
        });
        Test("飞牛排序：官方菜单四项与顺序", () =>
        {
            Assert.Equal("添加日期,发行日期,标题,评分",
                string.Join(',', FnNasSortCatalog.Options.Select(option => option.Label)));
            Assert.Equal("DateCreated,SortName,ProductionYear,PremiereDate,SortName,SortName,CommunityRating,SortName",
                string.Join(',', FnNasSortCatalog.Options.Select(option => option.Value)));
            Assert.Equal("标题", FnNasSortCatalog.FolderDefault.Label);
            Assert.True(!FnNasSortCatalog.FolderDefault.DescendingByDefault, "文件夹默认排序应为标题升序");
            Assert.Equal(FnNasSortCatalog.Default.Value, FnNasSortCatalog.Options[0].Value);
        });
        Test("飞牛媒体库：保存排序按屏幕顺序发 setSort", () =>
        {
            using var fixture = new Fixture(); fixture.Login();
            var scope = fixture.Session.Capture();
            scope.ExecuteAsync((client, ct) =>
                    client.FnNas.SetLibraryOrderAsync(client.FnNasConnection, ["second", "first"], ct), default)
                .GetAwaiter().GetResult();
            Assert.True(fixture.Transport.RequestUris.Contains("/v/api/v1/mdb/setSort"));
            var body = fixture.Transport.Bodies.Last();
            var list = body["list_sort"]!.AsArray();
            Assert.Equal("second,first", string.Join(',', list.Select(node => node!["guid"]!.GetValue<string>())));
            Assert.Equal("0,1", string.Join(',', list.Select(node => node!["sort_num"]!.GetValue<int>())));
        });
        Test("飞牛菜单请求：刷新模式、删除正文与手动匹配的季集形状", () =>
        {
            Assert.Equal(0, FnNasItemActions.Refresh("m", FnNasItemActions.RefreshMode("all"))["refresh_mode"]!.GetValue<int>());
            Assert.Equal(1, FnNasItemActions.Refresh("m", FnNasItemActions.RefreshMode("missing"))["refresh_mode"]!.GetValue<int>());

            var delete = FnNasItemActions.Delete(deleteFile: true, ["file", "file", ""]);
            Assert.Equal(1, delete["delete_file"]!.GetValue<int>());
            Assert.Equal("file", delete["media_guids"]!.AsArray().Single()!.GetValue<string>());

            var search = FnNasItemActions.SearchScrap("m", FnNasItemActions.SearchByImdbId, "  tt1  ", "zh-CN");
            Assert.Equal("imdb_id", search["source"]!.GetValue<string>());
            Assert.Equal("tt1", search["source_keyword"]!.GetValue<string>());
            Assert.Equal("m", search["item_guid"]!.GetValue<string>());
            Assert.Equal("zh-CN", search["lan"]!.GetValue<string>());

            var movie = new EmbyItem { Id = "m", Name = "电影", Type = EmbyItemType.Movie };
            var result = new FnNasScrapResult("电影", "tmdb", "42", "Movie", "2024-01-01");
            var files = new[] { new FnNasVersion("file1", "/a.mkv", 1, "1080p"), new FnNasVersion("file1", "/a.mkv", 1, "1080p") };
            var body = FnNasItemActions.Rescrap(movie, result, files);
            Assert.Equal("Movie", body["type"]!.GetValue<string>());
            Assert.Equal("file1", body["media_guids"]!.AsArray().Single()!.GetValue<string>());
            Assert.False(body.ContainsKey("season_number") || body.ContainsKey("scrap_tv_type"));

            var series = new EmbyItem { Id = "s", Name = "剧", Type = EmbyItemType.Series };
            var seriesBody = FnNasItemActions.Rescrap(series, result with { Type = "" }, files);
            Assert.Equal("TV", seriesBody["type"]!.GetValue<string>());
            Assert.Equal(0, seriesBody["media_guids"]!.AsArray().Count);
            Assert.Equal("MultiSeasonMultiEpisode", seriesBody["scrap_tv_type"]!.GetValue<string>());

            var episode = new EmbyItem
            {
                Id = "e",
                Name = "第一集",
                Type = EmbyItemType.Episode,
                ParentIndexNumber = 2,
                IndexNumber = 3
            };
            var episodeBody = FnNasItemActions.Rescrap(episode, result with { Type = "TV" }, files);
            Assert.Equal(2, episodeBody["season_number"]!.GetValue<int>());
            Assert.Equal(3, episodeBody["episode_number"]!.GetValue<int>());
            Assert.Equal("SingleEpisode", episodeBody["scrap_tv_type"]!.GetValue<string>());
        });
        Test("飞牛编辑元数据：发行日期是纯日期，带偏移的服务端日期也不换日", () =>
        {
            foreach (var value in new[] { "2024-05-01", "2024-05-01T00:00:00Z", "2024-05-01T23:00:00-07:00", "2024-05-01T00:00:00+08:00" })
            {
                var detail = new JsonObject { ["title"] = "电影", ["release_date"] = value };
                var edit = FnNasMetadataEdit.Read(detail);
                Assert.Equal("2024-05-01", edit.ReleaseDate);
                Assert.Null(edit.Problem);
                edit.ApplyTo(detail);
                Assert.Equal("2024-05-01", detail["release_date"]!.GetValue<string>());
            }
        });
        Test("飞牛编辑元数据：日期格式明确且不存在的日期、时刻与 NaN 都在表单内拒绝", () =>
        {
            var edit = new FnNasMetadataEdit("电影", "", "8.1", "2024-02-29", "release_date");
            Assert.Null(edit.Problem);
            foreach (var date in new[] { "2023-02-29", "2024-13-01", "05/01/2024", "2024-05-01T00:00:00Z" })
                Assert.NotNull((edit with { ReleaseDate = date }).Problem);
            foreach (var rating in new[] { "NaN", "Infinity", "-Infinity", "1e500" })
                Assert.NotNull((edit with { Rating = rating }).Problem);
        });
        Test("飞牛编辑元数据：只改四格，其余字段原样带回", () =>
        {
            var detail = JsonNode.Parse("""
                {"title":"旧名","overview":"旧简介","rating":8.4,"release_date":"2024-01-01",
                 "genres":[2,7],"posters":["p"],"title_locked":true}
                """)!.AsObject();
            var edit = FnNasMetadataEdit.Read(detail);
            Assert.Equal("旧名", edit.Name);
            Assert.Equal("8.4", edit.Rating);
            Assert.Equal("2024-01-01", edit.ReleaseDate);
            Assert.Equal("release_date", edit.ReleaseKey);
            Assert.Null(edit.Problem);

            var changed = edit with { Name = "新名", Overview = "新简介", Rating = "9.1", ReleaseDate = "2024-02-03" };
            Assert.True(changed.ApplyTo(detail));
            Assert.Equal("新名", detail["title"]!.GetValue<string>());
            Assert.Equal("新简介", detail["overview"]!.GetValue<string>());
            Assert.Equal(9.1, detail["rating"]!.GetValue<double>());
            Assert.Equal("2024-02-03", detail["release_date"]!.GetValue<string>());
            Assert.Equal("[2,7]", detail["genres"]!.ToJsonString());
            Assert.True(detail["title_locked"]!.GetValue<bool>());
            Assert.False(FnNasMetadataEdit.Read(detail).ApplyTo(detail));
            Assert.Equal("名称不能为空", (edit with { Name = " " }).Problem);
            Assert.NotNull((edit with { Rating = "11" }).Problem);
            Assert.NotNull((edit with { ReleaseDate = "不是日期" }).Problem);

            var episode = JsonNode.Parse("""{"title":"集","first_air_date":"2024-01-01"}""")!.AsObject();
            Assert.Equal("first_air_date", FnNasMetadataEdit.Read(episode).ReleaseKey);
            var emptyRelease = JsonNode.Parse("""{"title":"集","release_date":null,"first_air_date":"2024-01-01"}""")!.AsObject();
            Assert.Equal("first_air_date", FnNasMetadataEdit.Read(emptyRelease).ReleaseKey);
        });
        Test("飞牛版本与匹配候选：解析文件字段和来源字段", () =>
        {
            var version = FnNasVersion.From(JsonNode.Parse("""
                {"media_guid":"file1","file_path":"/media/a.mkv","file_size":2147483648,"height":1080}
                """)!.AsObject());
            Assert.Equal("file1", version.MediaGuid);
            Assert.Equal("/media/a.mkv", version.Path);
            Assert.Equal("1080p", version.Resolution);
            Assert.Contains("GB", version.Detail);

            // 没有 resolution 时按 height 读档位，与 MediaResolution 同一套（1440 认作 1440p，
            // 480 不再被吞掉）；这一份响应不带宽度，宽银幕片源在这里仍按高度走。
            static string ByHeight(int height) => FnNasVersion.From(JsonNode.Parse(
                $$"""{"media_guid":"file","file_path":"/media/b.mkv","height":{{height}}}""")!.AsObject()).Resolution;
            Assert.Equal("1440p", ByHeight(1440));
            Assert.Equal("480p", ByHeight(480));
            Assert.Equal("", ByHeight(0));

            var result = FnNasScrapResult.From(JsonNode.Parse("""
                {"title":"片名","source":"tmdb","source_id":42,"type":"Movie","release_date":"2024-01-01"}
                """)!.AsObject());
            Assert.Equal("片名", result.Title);
            Assert.Equal("42", result.SourceId);
            Assert.Equal("Movie", result.Type);
            Assert.Equal("2024-01-01", result.ReleaseDate);
        });
    }

    /// <summary>飞牛 play/record 的素材：一路视频、两路音轨（1 是默认）、一路字幕（3）。</summary>
    private static FnNasPlaybackSelection Selection(long durationTicks = 90 * TimeSpan.TicksPerSecond)
    {
        var source = Source(Video(), Audio(1, "audio-default", isDefault: true), Audio(2, "audio-second"),
            Subtitle(3, "subtitle"));
        source.DefaultAudioStreamIndex = 1;
        return FnNasPlaybackSelectionPaths.FromSource(source, durationTicks);
    }

    private static MediaSource Source(params MediaStream[] streams) => new() { Id = "file", MediaStreams = [.. streams] };

    private static MediaStream Video(string? resolutionType = "1080p", int? bitrate = 8_000_000) =>
        new() { Index = 0, Type = "Video", ProviderId = "video", ResolutionType = resolutionType, BitRate = bitrate };

    private static MediaStream Audio(int index, string guid, bool isDefault = false) =>
        new() { Index = index, Type = "Audio", ProviderId = guid, IsDefault = isDefault };

    private static MediaStream Subtitle(int index, string guid) =>
        new() { Index = index, Type = "Subtitle", ProviderId = guid };

    private static JsonObject Record(FnNasPlaybackSelection selection, long positionTicks, int? audio = null, int? subtitle = null) =>
        FnNasMediaAdapter.PlaybackRecord(new PlaybackReport
        {
            ItemId = "movie",
            PlaySessionId = "fixture",
            MediaSourceId = "file",
            PositionTicks = positionTicks,
            AudioStreamIndex = audio,
            SubtitleStreamIndex = subtitle,
            FnNasSelection = selection
        });

    /// <summary>整数秒断言：double 支撑的节点 <c>TryGetValue&lt;long&gt;</c> 会失败，正好证明发的是整数字面量。</summary>
    private static long Whole(JsonObject record, string key)
    {
        Assert.True(record[key]!.AsValue().TryGetValue<long>(out var value), $"{key} 必须是整数字面量，不能是小数");
        return value;
    }

    /// <summary>一条详情响应：<c>backdrops</c> 为空串时不带这个键，模拟服务器没有宽图。</summary>
    private static HttpResponseMessage FnNasItem(string id, string backdrop, string logo = "") => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            "{\"code\":0,\"data\":{\"guid\":\"" + id + "\",\"title\":\"" + id + "\",\"type\":\"Movie\""
            + (backdrop.Length > 0 ? ",\"backdrops\":\"" + backdrop + "\"" : "")
            + (logo.Length > 0 ? ",\"logos\":\"" + logo + "\"" : "") + "}}",
            System.Text.Encoding.UTF8, "application/json")
    };

    private sealed class Fixture : IDisposable
    {
        public AppSettings Settings { get; } = new();
        public Transport Transport { get; } = new();
        public EmbySession Session { get; }
        public ServerProfile Server { get; } = new() { ServerKind = MediaServerKind.FnNas, Url = "https://fnnas.invalid/v", Name = "飞牛" };
        public AccountProfile Account { get; } = new() { Username = "fixture" };
        public Fixture()
        {
            Server.Accounts.Add(Account); Settings.Servers.Add(Server);
            Session = new EmbySession(Settings, new SettingsStore(new AppPaths(Path.Combine(Path.GetTempPath(), "momoka-fnnas-" + Guid.NewGuid().ToString("N"))), PassthroughSecretProtector.Instance),
                new CredentialVault(PassthroughSecretProtector.Instance), DeviceIdentity.Create("fixture", "test"), Transport);
        }
        public void Login() => Session.SignInAsync(Server, Account, "fixture-password", "fixture", true, default).GetAwaiter().GetResult();
        public void Dispose() => Session.Dispose();
    }

    private sealed class Transport : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public List<string> RequestUris { get; } = [];
        public List<JsonObject> Bodies { get; } = [];
        public List<string> Authorizations { get; } = [];
        public int Logins { get; private set; }
        public bool Expire { get; set; }
        public string ContinueRecords { get; set; } = "[]";
        public bool ContinueDeleteDenied { get; set; }
        public HttpMethod? LastMethod { get; private set; }
        public string? LastPath { get; private set; }
        public string? LastBody { get; private set; }
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>?>? Override { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("fnnas.invalid", request.RequestUri!.Host);
            var path = request.RequestUri.AbsolutePath; Paths.Add(path);
            LastMethod = request.Method;
            LastPath = path;
            RequestUris.Add(request.RequestUri.PathAndQuery);
            JsonObject? body = null;
            if (request.Content is { } content)
            {
                var text = await content.ReadAsStringAsync(cancellationToken);
                LastBody = text;
                if (text.TrimStart().StartsWith('{')) body = JsonNode.Parse(text) as JsonObject;
                if (body is not null) Bodies.Add(body);
            }
            if (request.Headers.TryGetValues("Authorization", out var authorization))
                Authorizations.Add(authorization.Single());
            if (Override?.Invoke(request, cancellationToken) is { } pending) return await pending;
            if (path == "/v/api/v1/play/list") return Reply(ContinueRecords);
            if (path == "/v/api/v1/play/record" && request.Method == HttpMethod.Delete)
                return Reply("null", ContinueDeleteDenied ? -5 : 0);
            if (path.EndsWith("/System/Info/Public", StringComparison.Ordinal)) return new(HttpStatusCode.NotFound);
            if (Expire && path.EndsWith("/mediadb/list", StringComparison.Ordinal))
            { Expire = false; return Reply("null", -2); }
            var data = path switch
            {
                "/v/api/v2/user/loginByPassword" => "{\"token\":\"fixture-token-" + ++Logins + "\"}",
                "/v/api/v1/user/info" => "{\"guid\":\"user\",\"username\":\"fixture\",\"is_admin\":1}",
                "/v/api/v1/sys/config" => "{\"server_guid\":\"server\",\"server_name\":\"飞牛\"}",
                "/v/api/v1/sys/version" => "{\"version\":\"0.9.8\",\"mediasrvVersion\":\"0.8.43\"}",
                "/v/api/v1/mediadb/list" => "[{\"guid\":\"library\",\"name\":\"电影库\",\"category\":\"Movie\"}]",
                "/v/api/v1/mediadb/sum" => "{\"library\":54,\"total\":54,\"movie\":52,\"tv\":2,\"video\":0}",
                "/v/api/v1/tag/list" => "{\"genres\":[2,7],\"resolutions\":[\"4k\",\"1080P\"],\"color_range\":[\"HDR10\",\"SDR\"],\"audio_type\":[\"Stereo\"],\"locate\":[\"CN\"],\"decades\":[\"Recent\",\"2020s\"],\"recognition_status\":[1,2,3]}",
                "/v/api/v1/tag/genres" => "[{\"id\":2,\"value\":\"动画\"},{\"id\":7,\"value\":\"动作\"}]",
                "/v/api/v1/tag/iso3166" => "[{\"key\":\"CN\",\"value\":\"中国大陆\"}]",
                "/v/api/v1/mdb/setSort" => "null",
                "/v/api/v1/search/list" => "[{\"guid\":\"movie\",\"title\":\"片名\",\"type\":\"Movie\"},{\"guid\":\"series\",\"title\":\"剧\",\"type\":\"TV\"}]",
                "/v/api/v1/season/list/series" => "[{\"guid\":\"season\",\"type\":\"Season\",\"season_number\":1}]",
                "/v/api/v1/episode/list/season" => "[{\"guid\":\"episode1\",\"title\":\"第一集\",\"episode_number\":1,\"season_number\":1,\"watched\":1},{\"guid\":\"episode2\",\"title\":\"第二集\",\"episode_number\":2,\"season_number\":1,\"watched\":0}]",
                "/v/api/v1/item/movie" => "{\"guid\":\"movie\",\"title\":\"电影\",\"type\":\"Movie\",\"duration\":90}",
                "/v/api/v1/play/info" => "{\"ts\":12,\"duration\":90}",
                "/v/api/v1/stream/list/movie" => "{\"files\":[{\"guid\":\"file\",\"path\":\"/media/test.mkv\"}],\"video_streams\":[{\"guid\":\"video\",\"media_guid\":\"file\",\"index\":0,\"codec_name\":\"h264\",\"resolution_type\":\"1080p\",\"bps\":8000000}],\"audio_streams\":[{\"guid\":\"audio\",\"media_guid\":\"file\",\"index\":1,\"codec_name\":\"aac\"}]}",
                "/v/api/v1/item/list" => "",
                var route when route.StartsWith("/v/api/v1/person/list/", StringComparison.Ordinal) => "{\"total\":0,\"list\":[]}",
                _ => throw new InvalidOperationException("Unexpected fixture path: " + path)
            };
            if (data.Length == 0)
            {
                if (body is null) throw new InvalidOperationException("item/list 缺少 JSON 正文");
                var sent = body["tags"]!.AsObject();
                if (sent["type"] is JsonArray types) Assert.True(types.Count > 0, "item/list 的 tags.type 不能是空数组");
                foreach (var key in new[] { "genres", "resolution", "color_range", "audio_type",
                    "locate", "decade", "recognition_status", "watched" })
                    if (sent[key] is { } value)
                        Assert.False(string.IsNullOrWhiteSpace(value.ToString()), $"item/list 的 tags.{key} 不能为空");
                Assert.False(sent.ContainsKey("resolutions") || sent.ContainsKey("decades"),
                    "item/list 的筛选键是单数 resolution / decade");
                var size = body["page_size"]!.GetValue<int>(); var page = body["page"]!.GetValue<int>();
                var list = new JsonArray(Enumerable.Range((page - 1) * size, Math.Min(size, 6 - (page - 1) * size))
                    .Select(index => (JsonNode?)new JsonObject
                    {
                        ["guid"] = "item" + index,
                        ["title"] = "影片",
                        ["type"] = "Movie",
                        ["vote_average"] = 8.4,
                        ["media_stream"] = new JsonObject { ["resolutions"] = new JsonArray("1080p", "4k") }
                    }).ToArray());
                data = new JsonObject { ["total"] = 6, ["list"] = list }.ToJsonString();
            }
            return Reply(data);
        }
        private static HttpResponseMessage Reply(string data, int code = 0) => new(HttpStatusCode.OK)
        { Content = new StringContent("{\"code\":" + code + ",\"data\":" + data + "}") };
    }
}
