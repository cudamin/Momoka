using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 卡片「更多」菜单背后那十几个接口，加上下载那一路。
/// <para>
/// <b>这一层到 2026-09-05 之前一条测试都没有</b>，而它是整个客户端里唯一一片会往服务器上写东西的代码：删除
/// （连磁盘上的文件一起删）、刮削（覆盖手改过的元数据）、下载、换封面、加合集、删字幕、扫库。自检那一关只敢
/// 按只读的方式问四个接口 —— 会写东西的一律不碰，理由正当，可那就意味着这几条从来没有被任何一道闸门看过。
/// </para>
/// <para>
/// 它们本来就在 Core（<see cref="EmbyClient"/>），测试工程一直够得着，缺的只是有人来写。钉的是三件事：
/// <b>动词</b>（一次删除必须是 DELETE 一趟，不是 POST，也不是两趟）、<b>路径</b>（错一个段落服务器答 404，
/// 而屏上写的是「失败」，看不出错在哪儿）、<b>决定语义的那几个参数</b>（刮削和刷新是同一个接口的两套参数，
/// 分岔全在参数上）。
/// </para>
/// </summary>
internal static class ItemActionTests
{
    private const string Base = "http://192.0.2.10:8896/emby/";

    public static void Register()
    {
        RegisterPathSegments();
        RegisterWrites();
        RegisterMetadata();
        RegisterIdentify();
        RegisterCollections();
        CollectionManagementTests.Register();
        ItemBatchTests.Register();
        RegisterMissingEpisodes();
        RegisterImagesAndSubtitles();
        RegisterDownload();
        RegisterPurePlans();
    }

    private static void RegisterPathSegments()
    {
        Test("条目路由：Emby 与 Jellyfin 拒绝无效标识且不发送请求", () =>
        {
            foreach (var product in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin })
            {
                using var stub = new StubTransport();
                using var http = new EmbyHttp(stub);
                var client = PathTestClient(http, product);
                (string Name, Func<string, Task> Run)[] calls =
                [
                    ("详情", id => client.GetItemAsync(id, default)),
                    ("剧季", id => client.GetSeasonsAsync(id, default)),
                    ("剧集", id => client.GetEpisodesAsync(id, null, default)),
                    ("相似条目", id => client.GetSimilarAsync(id, 4, default)),
                    ("已看", id => client.MarkPlayedAsync(id, default)),
                    ("未看", id => client.MarkUnplayedAsync(id, default)),
                    ("收藏", id => client.SetFavoriteAsync(id, true, default)),
                    ("读元数据", id => client.GetItemJsonAsync(id, default)),
                    ("写元数据", id => client.UpdateItemAsync(id, new JsonObject(), default)),
                    ("识别编号", id => client.GetExternalIdInfosAsync(id, default)),
                    ("提交识别", id => client.ApplyRemoteSearchResultAsync(id, new RemoteSearchResult(), false, default)),
                    ("应用远程图", id => client.ApplyRemoteImageAsync(id, "Primary", "https://image.invalid/poster.jpg", null, default)),
                    ("读图", id => client.GetImageBytesAsync(id, "Primary", null, 300, default)),
                    ("上传图", id => client.UploadImageAsync(id, "Primary", [], "image/png", default)),
                    ("删除图", id => client.DeleteImageAsync(id, "Backdrop", 1, default)),
                    ("下载", id => client.DownloadToFileAsync(id, "unused-fixture-file", null, default))
                ];
                foreach (var id in new[] { "", " ", ".", "..", "/", "\\", "a?", "a#", "a\u0007" })
                {
                    foreach (var (name, run) in calls)
                        Assert.Throws<ArgumentException>(() => Wait(run(id)), $"{product} {name}");
                    if (product == MediaServerKind.Emby)
                    {
                        Assert.Throws<ArgumentException>(() => Wait(client.HideFromResumeAsync(id, true, default)));
                        Assert.Throws<ArgumentException>(() => Wait(client.ValidateItemRefreshAsync(id, default)));
                    }
                }
                Assert.Throws<ArgumentException>(() => Wait(client.UploadImageAsync("item-42", " ", [], "image/png", default)));
                Assert.Throws<ArgumentException>(() => Wait(client.DeleteImageAsync("item-42", " ", 1, default)));
                Assert.Equal(0, stub.Total);
            }
        });

        Test("条目路由：Emby 与 Jellyfin 旧版和新版保留合法编号、请求动词与用户作用域", () =>
        {
            foreach (var (product, version, basePath, userPrefix) in new[]
            {
                (MediaServerKind.Emby, "", "/emby/", "Users/u1/"),
                (MediaServerKind.Jellyfin, "10.11.0", "/media/", "Users/u1/"),
                (MediaServerKind.Jellyfin, "12.2.0", "/media/", "User")
            })
            {
                var played = $"{basePath}{userPrefix}PlayedItems/item-42";
                var favorite = $"{basePath}{userPrefix}FavoriteItems/item-42";
                using var stub = new StubTransport().Answer(played, "{}").Answer(favorite, "{}");
                using var http = new EmbyHttp(stub);
                var client = PathTestClient(http, product, version);

                Wait(client.MarkPlayedAsync("item-42", default));
                Wait(client.SetFavoriteAsync("item-42", false, default));

                var playedRequest = stub.Only(played);
                var favoriteRequest = stub.Only(favorite);
                Assert.Equal("POST", playedRequest.Method);
                Assert.Equal(played, new Uri(playedRequest.Url).AbsolutePath);
                Assert.Equal("DELETE", favoriteRequest.Method);
                Assert.Equal(favorite, new Uri(favoriteRequest.Url).AbsolutePath);
                Assert.Equal(2, stub.Total);
            }
        });
    }

    private static EmbyClient PathTestClient(EmbyHttp http, MediaServerKind product, string version = "") =>
        new(http, new EmbyConnection(
            new Uri(product == MediaServerKind.Emby ? Base : "https://jellyfin.invalid/media/"),
            "fixture-token", "u1", "fixture-user", "fixture-server", DeviceIdentity.Create("fixture-device", "1"))
        {
            ServerKind = product,
            ServerVersion = version
        });

    // ── 会写东西的那几条 ──────────────────────────────────────────────────────────────────────────────

    private static void RegisterWrites()
    {
        Test("更多菜单：删除只发一趟 DELETE，打在这个条目自己身上", () =>
        {
            var stub = new StubTransport().Answer("Items/m1", "");
            var client = Client(stub);

            Wait(client.DeleteItemAsync("m1", CancellationToken.None));

            var sent = stub.Only("Items/m1");
            Assert.Equal("DELETE", sent.Method, "删除必须是 DELETE —— POST 到同一个地址是「更新」");
            Assert.Equal($"{Base}Items/m1", sent.Url);
            Assert.Equal(1, stub.Total, "一次点击一趟请求");
        });

        Test("更多菜单：刷新元数据两档都问刮削源，差别只在盖不盖现有的", () =>
        {
            // 同一个接口两套参数，分岔全在参数上 —— 而这两档正是「刷新元数据」那张表上的两档。Emby 网页端
            // 两档发的都是 FullRefresh（都去问刮削源），missing 是「缺什么补什么」、all 是「抓回来的盖掉现有
            // 的」；这一位写反了的代价是「刷新一下，手改过的简介没了」，而屏上什么都看不出来。
            var missing = new StubTransport().Answer("Refresh", "");
            Wait(Client(missing).RefreshItemAsync("m1", "missing", false, false, CancellationToken.None));

            var one = missing.Only("Items/m1/Refresh");
            Assert.Equal("POST", one.Method);
            Assert.Contains("MetadataRefreshMode=FullRefresh", one.Url, "补缺那一档也要去问刮削源");
            Assert.Contains("ReplaceAllMetadata=false", one.Url);
            Assert.Contains("ReplaceAllImages=false", one.Url, "表上那颗开关没点就不许动图片");
            Assert.Contains("ReplaceThumbnailImages=false", one.Url);
            Assert.Contains("Recursive=true", one.Url, "一部剧刷新时季和单集跟着一起来");

            var all = new StubTransport().Answer("Refresh", "");
            Wait(Client(all).RefreshItemAsync("m1", "all", true, true, CancellationToken.None));

            var two = all.Only("Items/m1/Refresh");
            Assert.Contains("MetadataRefreshMode=FullRefresh", two.Url);
            Assert.Contains("ReplaceAllMetadata=true", two.Url, "这一档才盖现有的");
            Assert.Contains("ReplaceAllImages=true", two.Url, "点了那一颗才换图");
            Assert.Contains("ReplaceThumbnailImages=true", two.Url);
        });

        Test("更多菜单：刷新元数据只认那两档，别的字符串一个字节都不发", () =>
        {
            // 档位是从下拉的索引翻过来的，中间夹错一层就会发出一个服务器不认的值 —— 而那一下服务器只会静默
            // 什么都不做，屏上却写着「已请求刷新」。守卫在 Core，所以它碰得到。
            var stub = new StubTransport().Answer("Refresh", "");
            Assert.Throws<ArgumentException>(() =>
                Client(stub).RefreshItemAsync("m1", "scan", false, false, CancellationToken.None));
            Assert.Equal(0, stub.Total, "不认识的档位不该发出去");
        });

        Test("更多菜单：自检那一趟刷新真的什么都不改（ValidationOnly）", () =>
        {
            // 自检要确认这条路通着，又绝不能真去刮用户的库。那一档靠的就是这个参数，所以它值一条测试 ——
            // 哪天有人把它删掉、或者顺手换成一次真刷新，自检就会在每一轮里刮一次他的第一个条目。
            var stub = new StubTransport().Answer("Refresh", "");

            Wait(Client(stub).ValidateItemRefreshAsync("m1", CancellationToken.None));

            var sent = stub.Only("Refresh");
            Assert.Contains("MetadataRefreshMode=ValidationOnly", sent.Url);
            Assert.Contains("ImageRefreshMode=ValidationOnly", sent.Url);
            Assert.DoesNotContain("ReplaceAllMetadata=true", sent.Url, "这一档不许盖任何东西");
        });

        Test("更多菜单：扫描媒体库打在整台服务器上，不带条目 id", () =>
        {
            var stub = new StubTransport().Answer("Library/Refresh", "");
            Wait(Client(stub).ScanLibraryAsync(CancellationToken.None));

            var sent = stub.Only("Library/Refresh");
            Assert.Equal("POST", sent.Method);
            Assert.Equal($"{Base}Library/Refresh", sent.Url);
        });

        Test("更多菜单：从继续观看中移除只改那一位，进度一个字不动", () =>
        {
            // 它和「标记为未观看」不是一件事：后者把进度清成零，这一条只是让那一排不再列它。所以地址里除了
            // Hide 不该有别的东西 —— 多一个参数就可能是在动进度。
            var stub = new StubTransport().Answer("HideFromResume", """{ "Played": false }""");
            Wait(Client(stub).HideFromResumeAsync("m1", hide: true, CancellationToken.None));

            var on = stub.Only("HideFromResume");
            Assert.Equal("POST", on.Method);
            Assert.Contains("Users/u1/Items/m1/HideFromResume", on.Url);
            Assert.Contains("Hide=true", on.Url);
            Assert.DoesNotContain("PlaybackPosition", on.Url, "这一条不许碰进度");

            var off = new StubTransport().Answer("HideFromResume", """{ "Played": false }""");
            Wait(Client(off).HideFromResumeAsync("m1", hide: false, CancellationToken.None));
            Assert.Contains("Hide=false", off.Only("HideFromResume").Url, "反方向也要发得出去");
        });
    }

    // ── 遗漏集 ────────────────────────────────────────────────────────────────────────────────────────

    private static void RegisterMissingEpisodes()
    {
        Test("查看遗漏集：走 Shows/Missing，按剧收窄，两个筛选按三态发", () =>
        {
            // 这条不是通用查询加一个 IsMissing 筛选 —— 那一位是 Jellyfin 的，Emby 收到会静默丢掉，发出去看着
            // 像筛了、其实什么都没筛。所以路径必须是 Emby 自己那条 Shows/Missing，收窄靠 ParentId。
            var stub = new StubTransport().Answer("Shows/Missing", """
                { "Items": [ { "Id": "e9", "Name": "第九集", "Type": "Episode", "ParentIndexNumber": 2, "IndexNumber": 9 } ],
                  "TotalRecordCount": 1 }
                """);

            var missing = Wait(Client(stub).GetMissingEpisodesAsync("s1", null, null, CancellationToken.None));

            var sent = stub.Only("Shows/Missing");
            Assert.Equal("GET", sent.Method);
            Assert.Contains("Shows/Missing", sent.Url);
            Assert.Contains("ParentId=s1", sent.Url, "收窄到这部剧靠的是 ParentId");
            Assert.Contains("IncludeItemTypes=Episode", sent.Url, "要的是单集，不是整部剧");
            Assert.Contains("UserId=u1", sent.Url, "这条接口要 UserId");
            Assert.DoesNotContain("IsMissing", sent.Url, "IsMissing 是 Jellyfin 的，Emby 会静默丢掉");

            // null 就是「不发这一条」：整份拿回来、两颗开关在本地筛。规格里这两个是筛选（IsUnaired /
            // IsSpecialSeason），不是「要不要带上」—— 早先照社区帖子里那对 Include* 发，服务器一个都不认。
            Assert.DoesNotContain("IsUnaired", sent.Url);
            Assert.DoesNotContain("IsSpecialSeason", sent.Url);

            var one = new StubTransport().Answer("Shows/Missing", """{ "Items": [], "TotalRecordCount": 0 }""");
            Wait(Client(one).GetMissingEpisodesAsync("s1", true, false, CancellationToken.None));
            Assert.Contains("IsUnaired=true", one.Only("Shows/Missing").Url);
            Assert.Contains("IsSpecialSeason=false", one.Only("Shows/Missing").Url, "false 也要发出去，不能当没填");

            Assert.Equal(1, missing.Count);
            Assert.Equal("e9", missing[0].Id);
            Assert.Equal("第九集", missing[0].Name);
        });
    }

    // ── 识别 ──────────────────────────────────────────────────────────────────────────────────────────

    private static void RegisterIdentify()
    {
        Test("更多菜单：识别问的是这个条目能填哪几家标识符", () =>
        {
            var stub = new StubTransport().Answer("ExternalIdInfos",
                """[ { "Name": "IMDb", "Key": "Imdb", "Website": "https://www.imdb.com" } ]""");

            var fields = Wait(Client(stub).GetExternalIdInfosAsync("m1", CancellationToken.None));

            var sent = stub.Only("ExternalIdInfos");
            Assert.Equal("GET", sent.Method);
            Assert.Contains("Items/m1/ExternalIdInfos", sent.Url);
            Assert.Contains("IsSupportedAsIdentifier=true", sent.Url, "不带这一位会混进只能读不能写的 provider");
            Assert.Equal(1, fields.Count);
            Assert.Equal("Imdb", fields[0].Key);
            Assert.Equal("https://www.imdb.com", fields[0].Website, "输入框下面那个链接就是它");
        });

        Test("更多菜单：识别的搜索打在条目类型上，条件装在 SearchInfo 里", () =>
        {
            var stub = new StubTransport().Answer("RemoteSearch/Movie", "[]");
            var item = new EmbyItem { Id = "m1", Name = "某片", Type = EmbyItemType.Movie };

            Wait(Client(stub).SearchRemoteAsync(item.Type,
                ItemIdentify.SearchQuery(item, "柯蒂斯总统", "2026", [("Tmdb", "296756")]),
                CancellationToken.None));

            var sent = stub.Only("RemoteSearch/Movie");
            Assert.Equal("POST", sent.Method);
            Assert.Contains("Items/RemoteSearch/Movie", sent.Url, "路由是按条目类型分的");

            var body = JsonNode.Parse(sent.Body)!;
            Assert.Equal("柯蒂斯总统", body["SearchInfo"]!["Name"]!.GetValue<string>());
            Assert.Equal((int?)2026, (int?)body["SearchInfo"]!["Year"]);
            Assert.Equal("296756", body["SearchInfo"]!["ProviderIds"]!["Tmdb"]!.GetValue<string>());
            Assert.Equal("m1", body["ItemId"]!.GetValue<string>(), "带上条目 id，服务器才知道用哪个库的刮削源设置");
        });

        Test("更多菜单：识别落地把服务器发来的那一条原样交回去，换不换图自己说了算", () =>
        {
            // 服务器按 ProviderIds 和 SearchProviderName 去认片子，少一样就可能认不出来；而它的字段表跟着
            // 版本走，所以没点名的那些也要原样带回去（RemoteSearchResult.Extra 那一位）。
            var stub = new StubTransport().Answer("RemoteSearch/Apply", "");
            const string payload = """
                {"Name":"柯蒂斯总统","ProviderIds":{"Tmdb":"296756"},"ProductionYear":2026,
                 "SearchProviderName":"TheMovieDb","SomeFutureField":7}
                """;
            var result = JsonSerializer.Deserialize<RemoteSearchResult>(payload, EmbyHttp.Json)!;

            Wait(Client(stub).ApplyRemoteSearchResultAsync("m1", result, replaceAllImages: false, CancellationToken.None));

            var sent = stub.Only("RemoteSearch/Apply");
            Assert.Equal("POST", sent.Method);
            Assert.Contains("Items/RemoteSearch/Apply/m1", sent.Url);
            Assert.Contains("ReplaceAllImages=false", sent.Url, "默认不换图 —— 刚挑的那张封面不该被一次识别扔掉");

            var body = JsonNode.Parse(sent.Body)!;
            Assert.Equal("296756", body["ProviderIds"]!["Tmdb"]!.GetValue<string>());
            Assert.Equal("TheMovieDb", body["SearchProviderName"]!.GetValue<string>());
            Assert.NotNull(body["SomeFutureField"], "没点名的字段要原样带回去");

            var replace = new StubTransport().Answer("RemoteSearch/Apply", "");
            Wait(Client(replace).ApplyRemoteSearchResultAsync("m1", result, replaceAllImages: true, CancellationToken.None));
            Assert.Contains("ReplaceAllImages=true", replace.Only("RemoteSearch/Apply").Url, "反方向也要发得出去");
        });

        Test("更多菜单：移除识别打的是元数据重置，条目 id 两处都给", () =>
        {
            // 官方 REST 文档把 ItemIds 写成查询串，官方网页端发的是一个 JSON 正文 —— 两处都给，服务器认哪一处
            // 都成立。这一位点错了的代价是「按下去什么都没发生」，比多发几个字节难查得多。
            var stub = new StubTransport().Answer("Metadata/Reset", "");

            Wait(Client(stub).ResetMetadataAsync("m1", CancellationToken.None));

            var sent = stub.Only("Metadata/Reset");
            Assert.Equal("POST", sent.Method);
            Assert.Contains("Items/Metadata/Reset", sent.Url);
            Assert.Contains("ItemIds=m1", sent.Url);
            Assert.Contains("m1", sent.Body, "正文里那一份也不能少");
        });
    }

    // ── 编辑元数据 ────────────────────────────────────────────────────────────────────────────────────

    private static void RegisterMetadata()
    {
        Test("更多菜单：编辑元数据发出去的就是改过的那份 JSON，一个字段不少", () =>
        {
            // 这一条要问的是请求体，不是地址。编辑那张表是「读回整份 JSON、改几个字段、整份发回去」——
            // 服务器拿到的要是一份被裁过的 JSON，没写进表里的那些字段（外部 id、锁定标记、演职人员）就会被
            // 一次「保存」抹掉，而屏上只会说「已保存」。
            var stub = new StubTransport().Answer("Items/m1", "");
            var json = new JsonObject
            {
                ["Id"] = "m1",
                ["Name"] = "攻壳机动队",
                ["Overview"] = "改过的简介",
                ["ProviderIds"] = new JsonObject { ["Tmdb"] = "9323" }
            };

            Wait(Client(stub).UpdateItemAsync("m1", json, CancellationToken.None));

            var sent = stub.Only("Items/m1");
            Assert.Equal("POST", sent.Method, "更新是 POST 到条目自己 —— DELETE 到同一个地址是删除");

            // 请求体照原样解回来再问，而不是拿字符串去找中文：这一层的序列化器把非 ASCII 转义成 \uXXXX（合法
            // JSON，服务器照样读得懂），所以「文字在不在」只有解回来才问得准。要钉的是**字段一个不少**。
            var body = JsonNode.Parse(sent.Body)!.AsObject();
            Assert.Equal("改过的简介", body["Overview"]!.GetValue<string>());
            Assert.Equal("攻壳机动队", body["Name"]!.GetValue<string>());
            Assert.Equal("9323", body["ProviderIds"]!["Tmdb"]!.GetValue<string>(), "表里没有的字段也要原样带回去");
            Assert.Equal(4, body.Count, "整份发回去，不是只发改过的那几个");
        });

        Test("更多菜单：编辑元数据先按 id 读回整份 JSON，用的是用户那条路径", () =>
        {
            // 走 Users/{id}/Items/{itemId} 而不是 Items/{itemId}：后者不带这个账号的 UserData，而那张表上
            // 「已观看」那类东西正是从这里来的。
            var stub = new StubTransport().Answer("Users/u1/Items/m1", """{ "Id": "m1", "Name": "攻壳机动队" }""");

            var json = Wait(Client(stub).GetItemJsonAsync("m1", CancellationToken.None));

            Assert.Equal("GET", stub.Only("Users/u1/Items/m1").Method);
            Assert.Equal("攻壳机动队", json["Name"]!.GetValue<string>());
        });
    }

    // ── 合集 ──────────────────────────────────────────────────────────────────────────────────────────

    private static void RegisterCollections()
    {
        Test("更多菜单：加入已有合集，条目 id 走 Ids", () =>
        {
            var stub = new StubTransport().Answer("Collections/c1/Items", "");
            Wait(Client(stub).AddToCollectionAsync("c1", ["m1"], CancellationToken.None));

            var sent = stub.Only("Collections/c1/Items");
            Assert.Equal("POST", sent.Method);
            Assert.Contains("Ids=m1", sent.Url);
        });

        Test("更多菜单：新建合集带着名字和第一个条目，答回来的是它的 id", () =>
        {
            var stub = new StubTransport().Answer("Collections", """{ "Id": "c9", "Name": "我的收藏夹" }""");

            var made = Wait(Client(stub).CreateCollectionAsync("我的收藏夹", ["m1"], CancellationToken.None));

            var sent = stub.Only("Collections");
            Assert.Equal("POST", sent.Method);
            Assert.Contains("Ids=m1", sent.Url);
            Assert.DoesNotContain("我的收藏夹", sent.Url, "合集名要转义 —— 中文和空格都不能裸着进地址");
            Assert.Equal("c9", made.Id);
            Assert.Equal("我的收藏夹", made.Name);
        });

        Test("更多菜单：列合集不带字段集，只要 id 和名字", () =>
        {
            // 那张表上只画名字，而 Fields 每多一项就是服务器多算一遍、多传一份 —— 一台合集上百的服务器上
            // 这一趟是开对话框之前唯一要等的东西。
            var stub = new StubTransport()
                .Answer("IncludeItemTypes=BoxSet", """{ "Items": [ { "Id": "c1", "Name": "宫崎骏" } ], "TotalRecordCount": 1 }""");

            var found = Wait(Client(stub).GetCollectionsAsync(CancellationToken.None));

            Assert.Equal(1, found.Count);
            Assert.Equal("宫崎骏", found[0].Name);
            Assert.Contains("Fields=&", stub.Only("IncludeItemTypes=BoxSet").Url + "&");
        });
    }

    // ── 封面图与字幕 ──────────────────────────────────────────────────────────────────────────────────

    private static void RegisterImagesAndSubtitles()
    {
        Test("更多菜单：候选封面按类型问，各家语言都要", () =>
        {
            var stub = new StubTransport()
                .Answer("RemoteImages", """{ "Images": [ { "Url": "http://x/1.jpg", "ProviderName": "TheMovieDb" } ], "TotalRecordCount": 1 }""");

            var found = Wait(Client(stub).GetRemoteImagesAsync("m1", EmbyImageStore.Primary, CancellationToken.None));

            var sent = stub.Only("RemoteImages");
            Assert.Equal("GET", sent.Method);
            Assert.Contains($"Type={EmbyImageStore.Primary}", sent.Url);
            Assert.Contains("IncludeAllLanguages=true", sent.Url, "只要本语言的话，多数条目一张候选都挑不到");
            Assert.Equal(1, found.Images.Count);
        });

        Test("更多菜单：选中的封面交给服务器去取，地址和刮削源都带上", () =>
        {
            // 图片由服务器代取，不是客户端下了再上传 —— 刮削源那些地址客户端多半连不上。所以这一趟里
            // ImageUrl 和 ProviderName 缺一个服务器就不知道去哪儿取。
            var stub = new StubTransport().Answer("RemoteImages/Download", "");

            Wait(Client(stub).ApplyRemoteImageAsync(
                "m1", EmbyImageStore.Primary, "http://x/1.jpg", "TheMovieDb", CancellationToken.None));

            var sent = stub.Only("RemoteImages/Download");
            Assert.Equal("POST", sent.Method);
            Assert.Contains("ProviderName=TheMovieDb", sent.Url);
            Assert.Contains("ImageUrl=http", sent.Url);
            Assert.DoesNotContain("://x/1.jpg", sent.Url, "候选图的地址要转义，它自己就是一个带 ? 和 & 的地址");
        });

        Test("更多菜单：搜字幕点名是哪个文件、哪种语言", () =>
        {
            var stub = new StubTransport().Answer("RemoteSearch/Subtitles", "[]");

            Wait(Client(stub).SearchSubtitlesAsync("m1", "src-1", "chi", CancellationToken.None));

            var sent = stub.Only("RemoteSearch/Subtitles");
            Assert.Equal("GET", sent.Method);
            Assert.Contains("Items/m1/RemoteSearch/Subtitles/chi", sent.Url);
            Assert.Contains("MediaSourceId=src-1", sent.Url, "一个条目可能有几个文件，字幕挂在文件上");
        });

        Test("更多菜单：仅强制字幕开时传 true，关闭不排除普通或强制字幕", () =>
        {
            foreach (var forced in new[] { false, true })
            {
                var stub = new StubTransport().Answer("RemoteSearch/Subtitles", "[]");
                Wait(Client(stub).SearchSubtitlesAsync("m1", "src-1", new ServerSubtitleSearch("eng", forced), CancellationToken.None));
                var sent = stub.Only("RemoteSearch/Subtitles");
                Assert.Contains("MediaSourceId=src-1", sent.Url);
                Assert.DoesNotContain("IsPerfectMatch", sent.Url, "当前网页端没有哈希匹配筛选，不能残留其请求参数");
                Assert.Equal(forced, sent.Url.Contains("IsForced=true", StringComparison.Ordinal));
                Assert.DoesNotContain("=false", sent.Url);
                Assert.DoesNotContain("IsHearingImpaired", sent.Url);
            }
        });

        Test("更多菜单：Jellyfin 保留语言搜索，不发送或假装支持强制字幕筛选", () =>
        {
            var stub = new StubTransport().Answer("RemoteSearch/Subtitles", "[]");
            using var http = new EmbyHttp(stub);
            var client = new EmbyClient(http, new EmbyConnection(new Uri("https://jellyfin.invalid/"), "fixture-token", "u1", "fixture", "fixture",
                DeviceIdentity.Create("fixture", "1"))
            { ServerKind = MediaServerKind.Jellyfin });
            Wait(client.SearchSubtitlesAsync("m1", "src-1", new ServerSubtitleSearch("eng"), CancellationToken.None));
            var sent = stub.Only("RemoteSearch/Subtitles");
            Assert.Contains("Items/m1/RemoteSearch/Subtitles/eng", sent.Url);
            Assert.DoesNotContain("IsPerfectMatch", sent.Url);
            Assert.DoesNotContain("IsForced", sent.Url);
            Assert.Throws<NotSupportedException>(() => Wait(client.SearchSubtitlesAsync("m1", "src-1", new ServerSubtitleSearch("eng", ForcedOnly: true), CancellationToken.None)));
            Assert.Equal(sent, stub.Only("RemoteSearch/Subtitles"), "不支持的筛选必须在 HTTP 前拒绝");
        });

        Test("更多菜单：字幕路由拒绝空条目与路径穿越，三种操作均不发请求", () =>
        {
            foreach (var id in new[] { "", " ", ".", "..", "../m1", "m1/m2", "m1\\m2", "m1?other", "m1#other" })
            {
                var stub = new StubTransport();
                var client = Client(stub);
                Assert.Throws<ArgumentException>(() => Wait(client.SearchSubtitlesAsync(id, "source", "chi", CancellationToken.None)));
                Assert.Throws<ArgumentException>(() => Wait(client.DownloadSubtitleAsync(id, "source", "candidate", CancellationToken.None)));
                Assert.Throws<ArgumentException>(() => Wait(client.DeleteSubtitleAsync(id, "source", 3, CancellationToken.None)));
            }
            var invalid = Client(new StubTransport());
            Assert.Throws<ArgumentException>(() => Wait(invalid.SearchSubtitlesAsync("m1", " ", "chi", CancellationToken.None)));
            Assert.Throws<ArgumentException>(() => Wait(invalid.SearchSubtitlesAsync("m1", "source", " ", CancellationToken.None)));
            Assert.Throws<ArgumentException>(() => Wait(invalid.DownloadSubtitleAsync("m1", " ", "candidate", CancellationToken.None)));
            Assert.Throws<ArgumentException>(() => Wait(invalid.DeleteSubtitleAsync("m1", " ", 3, CancellationToken.None)));
        });

        Test("字幕候选：结果行显示提供方、格式、哈希匹配及强制字幕标记", () =>
        {
            var candidate = JsonSerializer.Deserialize<RemoteSubtitleInfo>("""
                {"Id":"provider/1","ProviderName":"OpenSubtitles","Language":"eng","Format":"srt",
                 "IsHashMatch":true,"IsForced":true,"DownloadCount":15,"CommunityRating":8.5}
                """)!;
            var detail = candidate.Describe();
            Assert.Contains("OpenSubtitles", detail);
            Assert.Contains("SRT", detail);
            Assert.Contains("文件精确匹配", detail);
            Assert.Contains("强制", detail);
            Assert.Contains("15 次下载", detail);
        });

        Test("更多菜单：下字幕那个 id 要转义 —— 它是插件自己造的记号", () =>
        {
            // 字幕插件的 id 里出现斜杠是常事（opensubtitles 那种「provider/12345」），不转义就把路由整条
            // 打断，服务器答 404，而屏上写的是「字幕操作失败」。
            var stub = new StubTransport().Answer("RemoteSearch/Subtitles", """{ "Index": 3 }""");

            Wait(Client(stub).DownloadSubtitleAsync("m1", "src-1", "os/12345", CancellationToken.None));

            var sent = stub.Only("RemoteSearch/Subtitles");
            Assert.Equal("POST", sent.Method);
            Assert.Contains("Subtitles/os%2F12345", sent.Url, "斜杠必须转义");
            Assert.DoesNotContain("Subtitles/os/12345", sent.Url);
        });

        Test("更多菜单：删字幕按轨道序号，DELETE 一趟", () =>
        {
            var stub = new StubTransport().Answer("Subtitles/3", "");
            Wait(Client(stub).DeleteSubtitleAsync("m1", "src-1", 3, CancellationToken.None));

            var sent = stub.Only("Subtitles/3");
            Assert.Equal("DELETE", sent.Method);
            Assert.Equal($"{Base}Items/m1/Subtitles/3?MediaSourceId=src-1", sent.Url);
        });
    }

    // ── 下载 ──────────────────────────────────────────────────────────────────────────────────────────

    private static void RegisterDownload()
    {
        Test("下载到设备：走原始文件那条路，边下边报进度，落到指定路径", () =>
        {
            var stub = new StubTransport().Answer("Items/m1/Download", "0123456789");
            var path = Path.Combine(Path.GetTempPath(), $"momoka-dl-{Guid.NewGuid():N}.mkv");
            var reports = new List<long>();

            try
            {
                var bytes = Wait(Client(stub).DownloadToFileAsync(
                    "m1",
                    path,
                    new Progress<(long Done, long? Total)>(state => reports.Add(state.Done)),
                    CancellationToken.None));

                Assert.Equal("GET", stub.Only("Items/m1/Download").Method);
                Assert.Equal(10L, bytes.Bytes);
                Assert.Equal(path, bytes.Path);
                Assert.True(File.Exists(path), "下完那一份要真的在磁盘上");
                Assert.Equal("0123456789", File.ReadAllText(path));
                Assert.Equal(0, Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*.part").Length);
            }
            finally
            {
                File.Delete(path);
                File.Delete(path + ".part");
            }
        });

        Test("下载到设备：服务器说了有多少就必须收到这么多，少了当失败且不留残件", () =>
        {
            // 2026-09-05 那轮代码审查加的判断。少了它，磁盘上留下的是一个名字正确、大小不对的影片 —— 双击
            // 能打开、播到一半没了，而那时候没有任何东西说过「这次下载失败了」。
            var stub = new StubTransport().Understate("Items/m1/Download", "0123", claimed: 10);
            var path = Path.Combine(Path.GetTempPath(), $"momoka-dl-{Guid.NewGuid():N}.mkv");

            try
            {
                var error = Assert.Catch<IOException>(() => Wait(Client(stub).DownloadToFileAsync(
                    "m1", path, null, CancellationToken.None)));

                Assert.Contains("下载不完整", error.Message, "这句话就是那道检查自己写的 —— 它证明红的是我们那一行");
                Assert.Contains("服务器说有 10 字节", error.Message);

                Assert.False(File.Exists(path), "没下全就不该有这个文件");
                Assert.Equal(0, Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*.part").Length);
            }
            finally
            {
                File.Delete(path);
                File.Delete(path + ".part");
            }
        });

        Test("下载到设备：服务器拒绝时不留下一个空文件", () =>
        {
            var stub = new StubTransport().Fail("Items/m1/Download", HttpStatusCode.Forbidden);
            var path = Path.Combine(Path.GetTempPath(), $"momoka-dl-{Guid.NewGuid():N}.mkv");

            try
            {
                Assert.Throws<EmbyApiException>(() => Wait(Client(stub).DownloadToFileAsync(
                    "m1", path, null, CancellationToken.None)));

                Assert.False(File.Exists(path), "403（账号没有下载权限）之后目录里该干干净净");
                Assert.False(File.Exists(path + ".part"));
            }
            finally
            {
                File.Delete(path);
                File.Delete(path + ".part");
            }
        });
    }

    // ── 搬进 Core 的那几段判断 ────────────────────────────────────────────────────────────────────────

    private static void RegisterPurePlans()
    {
        Test("下载计划：一叠单集该拿哪两个 id 去问", () =>
        {
            var series = new EmbyItem { Id = "s1", Name = "攻壳机动队", Type = EmbyItemType.Series };
            Assert.Equal(("s1", (string?)null), DownloadPlan.EpisodeQuery(series), "剧用自己的 id，没有季筛选");

            var season = new EmbyItem
            {
                Id = "se2",
                Name = "第 2 季",
                Type = EmbyItemType.Season,
                SeriesId = "s1",
                SeriesName = "攻壳机动队"
            };
            Assert.Equal(("s1", "se2"), DownloadPlan.EpisodeQuery(season),
                "季要用它所属剧的 id 去问，自己那个 id 只当季筛选 —— 单集列表那个接口只认剧");

            var orphan = new EmbyItem { Id = "se3", Name = "第 3 季", Type = EmbyItemType.Season };
            Assert.Equal(((string?)null, (string?)null), DownloadPlan.EpisodeQuery(orphan),
                "季却没有 SeriesId 时要答「问不出来」，不许拿季的 id 硬试 —— 那会以「一集都没有」的样子回来");

            var movie = new EmbyItem { Id = "m1", Name = "攻壳机动队", Type = EmbyItemType.Movie };
            Assert.Equal(((string?)null, (string?)null), DownloadPlan.EpisodeQuery(movie), "一个文件不走这条路");
        });

        Test("下载计划：进度那一行，服务器没说总长度时只报已下载", () =>
        {
            Assert.Contains("50%", DownloadPlan.Portion(500, 1000));
            Assert.Contains("0%", DownloadPlan.Portion(0, 1000));
            Assert.Contains("100%", DownloadPlan.Portion(1000, 1000));

            Assert.Contains("已下载", DownloadPlan.Portion(500, null), "没说总长度就只报已经下了多少");
            Assert.DoesNotContain("%", DownloadPlan.Portion(500, null));

            // 0 和负数都要当成「没说」：拿它做除数会抛，而那一下抛在进度回调里，看着是下载卡住了。
            Assert.DoesNotContain("%", DownloadPlan.Portion(500, 0));
            Assert.DoesNotContain("%", DownloadPlan.Portion(500, -1));
        });

        Test("下载计划：下完那一句四个分支各说对了什么", () =>
        {
            var one = DownloadPlan.Summary("攻壳机动队", @"D:\视频\Momoka", @"D:\视频\Momoka\攻壳机动队.mkv", 1, 1, 0);
            Assert.Contains(@"攻壳机动队.mkv", one.Text, "一个文件要报文件自己的路径 —— 这是唯一一次看得到落点的机会");
            Assert.False(one.Warning);

            var many = DownloadPlan.Summary("攻壳机动队", @"D:\视频\Momoka\攻壳机动队", "", 24, 24, 0);
            Assert.Contains("24 个文件", many.Text);
            Assert.Contains(@"Momoka\攻壳机动队", many.Text, "多个文件要报文件夹");
            Assert.DoesNotContain("跳过", many.Text, "一个都没跳过就别提跳过");
            Assert.False(many.Warning);

            var partial = DownloadPlan.Summary("攻壳机动队", @"D:\视频", "", 24, 19, 5);
            Assert.Contains("19 个文件", partial.Text);
            Assert.Contains("5 个跳过", partial.Text, "少下了几个必须说出来，不然「已下载 19 个」读起来像下全了");
            Assert.False(partial.Warning);

            var none = DownloadPlan.Summary("攻壳机动队", @"D:\视频", "", 3, 0, 3);
            Assert.Contains("没有一个文件下得下来", none.Text);
            Assert.True(none.Warning, "一个都没下成不是「成功了 0 个」，是一句警告");
        });

        Test("更多菜单：删除那句问话说清了删什么、删到哪一步", () =>
        {
            var movie = new EmbyItem { Id = "m1", Name = "攻壳机动队", Type = EmbyItemType.Movie };
            var (title, body) = ItemMenu.DeletePrompt(movie);

            Assert.Contains("电影", title, "标题要说清删的是什么类型");
            Assert.Contains("攻壳机动队", body);
            Assert.Contains("服务器磁盘上的文件", body, "「连文件一起删」是这句话存在的理由");
            Assert.Contains("无法撤销", body);
            Assert.DoesNotContain("单集", body, "一部电影里没有单集");

            var series = new EmbyItem { Id = "s1", Name = "攻壳机动队", Type = EmbyItemType.Series };
            Assert.Contains("里面的所有单集都会被删除", ItemMenu.DeletePrompt(series).Body,
                "一叠单集要多说这一句 —— 少了它，一次点击和用户以为的事情差着二十四个文件");

            var season = new EmbyItem { Id = "se1", Name = "第 1 季", Type = EmbyItemType.Season, SeriesId = "s1" };
            Assert.Contains("里面的所有单集都会被删除", ItemMenu.DeletePrompt(season).Body);

            var nameless = new EmbyItem { Id = "x1", Name = "某个东西", Type = "" };
            Assert.Equal("删除这个条目", ItemMenu.DeletePrompt(nameless).Title,
                "类型名问不出来时退到「条目」，不然标题是「删除这个」，读起来像断在半截上");

            // 服务器发来一个我们没有中文名的类型时，标题里用的是它自己那个词（EmbyItemType.ToChinese 的兜底）。
            // 「删除这个 Photo」不好看，但它是真话，比「删除这个条目」少骗人一次。
            var unknown = new EmbyItem { Id = "x2", Name = "某张照片", Type = "Photo" };
            Assert.Equal("删除这个Photo", ItemMenu.DeletePrompt(unknown).Title);
        });
    }

    // ── 脚手架 ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// 一个接着假传输层的客户端。不经过 <c>EmbySession</c>：这一批问的是「这一条命令发出去的是什么」，而会话
    /// 那一层管的是令牌和重登，两件事分开钉住比合在一起容易读。
    /// </summary>
    private static EmbyClient Client(StubTransport transport) =>
        new(new EmbyHttp(transport),
            new EmbyConnection(
                new Uri(Base),
                "token-1",
                "u1",
                "docuser",
                "果服",
                DeviceIdentity.Create("device-1", "3.0.0")));

    /// <summary>抛原始异常而不是 <see cref="AggregateException"/> —— 有几条断言问的正是抛的是哪一种。</summary>
    private static T Wait<T>(Task<T> task)
    {
        Wait((Task)task);
        return task.GetAwaiter().GetResult();
    }

    private static void Wait(Task task) => task.GetAwaiter().GetResult();
}
