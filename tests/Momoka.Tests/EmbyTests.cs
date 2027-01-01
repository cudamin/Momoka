using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>URL building, address normalisation and the formatting helpers the UI leans on.</summary>
internal static class EmbyTests
{
    private static readonly Uri ApiBase = new("http://192.0.2.10:8896/emby/");

    public static void Register()
    {
        RegisterAddress();
        RegisterDashboard();
        RegisterDiscovery();
        RegisterUrls();
        RegisterQuery();
        RegisterSort();
        RegisterFilters();
        RegisterIdentity();
        DeviceHeaderTransmissionTests.Register();
        RegisterTimeFormat();
        RegisterItemModel();
        RegisterMetadataEdit();
        EmbyConversionTests.Register();
        RegisterImageCache();
        HttpDeadlineTests.Register();
        HttpDownloadErrorTests.Register();
        JellyfinProtocolTests.Register();
    }

    private static void RegisterAddress()
    {
        Test("服务器地址：补协议、补 /emby/", () =>
        {
            Assert.Equal("http://192.0.2.10:8896/emby/", EmbyServerAddress.Normalize("192.0.2.10:8896").AbsoluteUri);
            Assert.Equal("http://h:8096/emby/", EmbyServerAddress.Normalize("http://h:8096").AbsoluteUri);
            Assert.Equal("http://h:8096/emby/", EmbyServerAddress.Normalize("http://h:8096/").AbsoluteUri);
        });

        Test("服务器地址：用户粘贴的 /emby 不会变成 /emby/emby/", () =>
        {
            Assert.Equal("http://h:8096/emby/", EmbyServerAddress.Normalize("http://h:8096/emby").AbsoluteUri);
            Assert.Equal("http://h:8096/emby/", EmbyServerAddress.Normalize("http://h:8096/emby/").AbsoluteUri);
        });

        Test("服务器地址：反向代理的子路径要保留", () =>
        {
            Assert.Equal("https://nas.example.com/media/emby/", EmbyServerAddress.Normalize("https://nas.example.com/media").AbsoluteUri);
            Assert.Equal("https://nas.example.com/media/emby/", EmbyServerAddress.Normalize("https://nas.example.com/media/emby/").AbsoluteUri);
        });

        Test("服务器地址：查询串与片段被丢掉", () =>
        {
            Assert.Equal("http://h:8096/emby/", EmbyServerAddress.Normalize("http://h:8096/?x=1#y").AbsoluteUri);
        });

        Test("服务器地址：错误输入给出中文提示而不是异常", () =>
        {
            Assert.False(EmbyServerAddress.TryNormalize("", out _, out var empty));
            Assert.Contains("请填写", empty);

            Assert.False(EmbyServerAddress.TryNormalize("ftp://h", out _, out var scheme));
            Assert.Contains("http", scheme);

            Assert.Throws<ArgumentException>(() => EmbyServerAddress.Normalize("   "));
        });

        Test("服务器地址：显示回给用户时去掉 /emby", () =>
        {
            Assert.Equal("http://192.0.2.10:8896", EmbyServerAddress.ToDisplayString(ApiBase));
            Assert.Equal("https://nas.example.com/media",
                EmbyServerAddress.ToDisplayString(new Uri("https://nas.example.com/media/emby/")));
        });
    }

    private static void RegisterDashboard()
    {
        Test("控制台地址：网页端根目录 + dashboard 路由", () =>
        {
            Assert.Equal("http://192.0.2.10:8896/web/index.html#!/dashboard", EmbyWebConsole.Url(ApiBase));
            Assert.Equal("http://192.0.2.10:8896", EmbyWebConsole.Root(ApiBase));
        });

        Test("控制台地址：子路径与默认端口都跟着走", () =>
        {
            Assert.Equal("https://nas.example.com/media/web/index.html#!/dashboard",
                EmbyWebConsole.Url(EmbyServerAddress.Normalize("https://nas.example.com/media")));
            Assert.Equal("https://nas.example.com/web/index.html#!/dashboard",
                EmbyWebConsole.Url(EmbyServerAddress.Normalize("https://nas.example.com")));
        });

        Test("控制台免登录脚本：写进网页端自己的凭据条目", () =>
        {
            var script = EmbyWebConsole.SignInScript(ApiBase, "user-1", "token-1", "客厅 Emby");

            Assert.Contains(EmbyWebConsole.StorageKey, script);
            Assert.Contains("\"user-1\"", script);
            Assert.Contains("\"token-1\"", script);
            Assert.Contains("\"http://192.0.2.10:8896\"", script);
            Assert.Contains("ManualAddressOnly", script);
            Assert.Contains("server.Users = users", script);
        });

        Test("控制台免登录脚本：只对自己这台服务器的页面动手", () =>
        {
            var script = EmbyWebConsole.SignInScript(ApiBase, "user-1", "token-1", "Emby");

            Assert.Contains("location.origin", script);
            Assert.Contains("\"http://192.0.2.10:8896\"", script);

            var plain = EmbyWebConsole.SignInScript(EmbyServerAddress.Normalize("https://nas.example.com"), "u", "t", "Emby");
            Assert.Contains("\"https://nas.example.com\"", plain);
            Assert.False(plain.Contains("nas.example.com:443", StringComparison.Ordinal));
        });

        Test("控制台脚本：来源守卫包含协议，国际域名使用浏览器的 ASCII 形式", () =>
        {
            var address = EmbyServerAddress.Normalize("https://例子.invalid:443/Media");
            foreach (var script in new[]
            {
                EmbyWebConsole.SignInScript(address, "fixture-user", "fixture-token", "Emby"),
                EmbyWebConsole.ThemeScript(address, "fixture-user")
            })
            {
                Assert.Contains("location.origin", script);
                Assert.Contains("\"https://xn--fsqu00a.invalid\"", script);
                Assert.DoesNotContain("location.host", script);
            }
        });

        Test("控制台脚本：拒绝非 HTTP 来源和带嵌入凭据的地址", () =>
        {
            foreach (var address in new[] { "file:///C:/emby/", "https://user:fixture-password@nas.invalid/emby/" })
            {
                Assert.Throws<EmbyApiException>(() => EmbyWebConsole.SignInScript(new Uri(address), "u", "t", "Emby"));
                Assert.Throws<EmbyApiException>(() => EmbyWebConsole.ThemeScript(new Uri(address), "u"));
            }
        });

        Test("控制台免登录脚本：令牌只以 JSON 转义的形式出现一次", () =>
        {
            var script = EmbyWebConsole.SignInScript(ApiBase, "user-1", "tok\"en</script>", "Emby");

            Assert.False(script.Contains("tok\"en", StringComparison.Ordinal));
            Assert.False(script.Contains("</script>", StringComparison.Ordinal));
            Assert.Equal(1, Occurrences(script, "tok\\u0022en"));
        });

        Test("控制台免登录脚本：中文服务器名被转义，没名字时退回 Emby", () =>
        {
            var named = EmbyWebConsole.SignInScript(ApiBase, "u", "t", "  果服  ");
            Assert.False(named.Contains("果服", StringComparison.Ordinal));
            Assert.Contains("\\u679C\\u670D", named);

            Assert.Contains("\"Emby\"", EmbyWebConsole.SignInScript(ApiBase, "u", "t", "   "));
        });

        Test("控制台免登录脚本：没有账号或令牌就直接拒绝", () =>
        {
            Assert.Throws<ArgumentException>(() => EmbyWebConsole.SignInScript(ApiBase, "", "t", "Emby"));
            Assert.Throws<ArgumentException>(() => EmbyWebConsole.SignInScript(ApiBase, "u", "", "Emby"));
        });

        Test("控制台主题脚本：两个主题键都写成跟随浏览器深浅", () =>
        {
            var script = EmbyWebConsole.ThemeScript(ApiBase, "user-1");

            // 键带用户 id 前缀（appsettings.js 的 getKey），值是 auto —— 只有 auto 那条分支不过注册检查，
            // 深浅由 DashboardPage 设的 PreferredColorScheme 决定。
            Assert.Contains("\"user-1-appTheme\"", script);
            Assert.Contains("\"user-1-settingsTheme\"", script);
            Assert.Contains("\"auto\"", script);
            Assert.Equal("auto", EmbyWebConsole.FollowColorScheme);

            // 存服务器的那个键一个都不许碰：改它就等于改用户其他设备上的 Emby。
            Assert.False(script.Contains("accentColor", StringComparison.Ordinal));
        });

        Test("控制台主题脚本：只对自己这台服务器的页面动手，没有账号就拒绝", () =>
        {
            var script = EmbyWebConsole.ThemeScript(ApiBase, "user-1");
            Assert.Contains("location.origin", script);
            Assert.Contains("\"http://192.0.2.10:8896\"", script);

            Assert.Throws<ArgumentException>(() => EmbyWebConsole.ThemeScript(ApiBase, ""));
        });
    }

    private static int Occurrences(string text, string value)
    {
        var count = 0;
        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0;
             at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static void RegisterDiscovery()
    {
        Test("局域网发现：解析 Emby 的 HTTP 头 + JSON 响应", () =>
        {
            const string payload = "HTTP/1.1 200 OK\r\nServer: EmbyServer\r\nContent-Type: application/json\r\n\r\n" +
                "{\"Address\":\"192.168.1.20\",\"Id\":\"server-1\",\"Name\":\"客厅 Emby\",\"Port\":8096,\"Version\":\"4.8.10.0\"}";

            Assert.True(EmbyServerDiscovery.TryParseResponse(
                Encoding.UTF8.GetBytes(payload),
                new IPEndPoint(IPAddress.Parse("192.168.1.20"), EmbyServerDiscovery.DiscoveryPort),
                out var server));

            Assert.Equal("客厅 Emby", server.Name);
            Assert.Equal("http://192.168.1.20:8096", server.Url);
            Assert.Equal("http://192.168.1.20:8096/emby/", server.ApiBase.AbsoluteUri);
            Assert.Equal("server-1", server.Id);
            Assert.Equal("4.8.10.0", server.Version);
        });

        Test("局域网发现：纯 JSON、HTTPS 与数字端口", () =>
        {
            const string payload = "{\"Name\":\"NAS\",\"Address\":\"nas.example.test\",\"Port\":8920,\"Protocol\":\"https\",\"Id\":\"nas-id\"}";
            Assert.True(EmbyServerDiscovery.TryParseResponse(Encoding.UTF8.GetBytes(payload), null, out var server));
            Assert.Equal("https://nas.example.test:8920", server.Url);
            Assert.Equal("https://nas.example.test:8920/emby/", server.ApiBase.AbsoluteUri);
        });

        Test("局域网发现：缺少地址时使用 UDP 来源地址", () =>
        {
            const string payload = "Server: EmbyServer\r\n\r\n{\"Name\":\"本机\",\"Port\":8097}";
            Assert.True(EmbyServerDiscovery.TryParseResponse(
                Encoding.UTF8.GetBytes(payload),
                new IPEndPoint(IPAddress.Parse("10.0.0.7"), EmbyServerDiscovery.DiscoveryPort),
                out var server));
            Assert.Equal("http://10.0.0.7:8097", server.Url);
        });

        Test("局域网发现：没有空行的 HTTP 头也能解析", () =>
        {
            const string payload = "HTTP/1.1 200 OK\nServer: EmbyServer\nEmby-Server-Name: 无空行\n" +
                "Emby-Server-Address: 192.168.1.21:8096\nEmby-Server-Id: no-blank";
            Assert.True(EmbyServerDiscovery.TryParseResponse(Encoding.UTF8.GetBytes(payload), null, out var server));
            Assert.Equal("无空行", server.Name);
            Assert.Equal("http://192.168.1.21:8096", server.Url);
        });

        Test("局域网发现：拒绝未知广播与非法地址", () =>
        {
            Assert.False(EmbyServerDiscovery.TryParseResponse(
                Encoding.UTF8.GetBytes("hello from another service"), null, out _));
            Assert.False(EmbyServerDiscovery.TryParseResponse(
                Encoding.UTF8.GetBytes("{\"Name\":\"bad\",\"Address\":\"ftp://host\"}"), null, out _));
        });
    }

    private static void RegisterUrls()
    {
        Test("URL：播放地址带容器后缀且不含令牌", () =>
        {
            var url = EmbyUrl.Stream(ApiBase, "42", "src1", "mkv");

            Assert.Equal("http://192.0.2.10:8896/emby/Videos/42/stream.mkv?Static=true&MediaSourceId=src1", url.AbsoluteUri);
            Assert.DoesNotContain("api_key", url.AbsoluteUri, "令牌只能走请求头");
            Assert.DoesNotContain("X-Emby-Token", url.AbsoluteUri);
        });

        Test("URL：多容器只取第一个后缀", () =>
        {
            Assert.Contains("/stream.mkv?", EmbyUrl.Stream(ApiBase, "42", "src1", "mkv,webm").AbsoluteUri);
            Assert.Contains("/stream?", EmbyUrl.Stream(ApiBase, "42", "src1", null).AbsoluteUri, "容器未知时不加后缀");
        });

        Test("URL：Emby与Jellyfin影音播放始终取原文件", () =>
        {
            foreach (var apiBase in new[] { ApiBase, new Uri("https://jellyfin.invalid/") })
                foreach (var audioOnly in new[] { false, true })
                    foreach (var container in new string?[] { null, "mkv", "mp4", "flac" })
                    {
                        var url = EmbyUrl.Stream(apiBase, "42", "source", container, audioOnly);
                        Assert.Contains("Static=true", url.Query);
                        Assert.Contains("MediaSourceId=source", url.Query);
                        Assert.DoesNotContain("transcod", url.AbsoluteUri);
                        Assert.DoesNotContain("Bitrate", url.Query);
                        Assert.DoesNotContain("Codec", url.Query);
                    }
        });

        Test("URL：外挂字幕按编解码器选扩展名", () =>
        {
            Assert.Contains("/Subtitles/4/Stream.ass", EmbyUrl.Subtitle(ApiBase, "42", "src1", 4, "ass").AbsoluteUri);
            Assert.Contains("/Subtitles/4/Stream.srt", EmbyUrl.Subtitle(ApiBase, "42", "src1", 4, "subrip").AbsoluteUri);
            Assert.Contains("/Subtitles/4/Stream.vtt", EmbyUrl.Subtitle(ApiBase, "42", "src1", 4, "webvtt").AbsoluteUri);
            Assert.Contains("/Subtitles/4/Stream.srt", EmbyUrl.Subtitle(ApiBase, "42", "src1", 4, null).AbsoluteUri, "未知编解码器退回 srt");
        });

        Test("URL：图片地址带宽度与 tag，缺 tag 时不留空参数", () =>
        {
            var withTag = EmbyUrl.Image(ApiBase, "42", "Primary", "tag-1", 340).AbsoluteUri;
            Assert.Contains("Items/42/Images/Primary?maxWidth=340", withTag);
            Assert.Contains("tag=tag-1", withTag);

            Assert.DoesNotContain("tag=", EmbyUrl.Image(ApiBase, "42", "Primary", null, 340).AbsoluteUri, "null 参数应被跳过");
        });

        Test("URL：章节缩略图按序号入路径，同样不带 api_key", () =>
        {
            // The seek bar's hover preview asks for these by chapter index, so the index has to
            // land in the path rather than in an image-type query parameter.
            var url = EmbyUrl.ChapterImage(ApiBase, "42", 3, "chapter-tag", 320).AbsoluteUri;
            Assert.Contains("Items/42/Images/Chapter/3?maxWidth=320", url);
            Assert.Contains("tag=chapter-tag", url);
            Assert.DoesNotContain("api_key", url, "图片地址也走 X-Emby-Token 头，不能把令牌写进 URL");

            Assert.DoesNotContain(
                "tag=",
                EmbyUrl.ChapterImage(ApiBase, "42", 0, null, 320).AbsoluteUri,
                "没有 tag 的章节不留空参数");
        });

        Test("URL：参数值里的特殊字符被转义", () =>
        {
            var url = EmbyUrl.Combine(ApiBase, "Items", ("SearchTerm", "钢之炼金术师 & Co"));
            Assert.Contains("SearchTerm=%E9%92%A2", url.AbsoluteUri);
            Assert.DoesNotContain(" ", url.AbsoluteUri, "空格必须转义，否则请求直接失败");
            Assert.DoesNotContain("& Co", url.AbsoluteUri);
        });

        Test("URL：日志里只留路径，查询串一律抹掉", () =>
        {
            var redacted = EmbyHttp.Redact(new Uri("http://h:8096/emby/Users/AuthenticateByName?api_key=SECRET"));
            Assert.Equal("http://h:8096/emby/Users/AuthenticateByName", redacted);
            Assert.DoesNotContain("SECRET", redacted);
        });
    }

    private static void RegisterQuery()
    {
        Test("查询：收藏固定条件与附加筛选合并且覆盖季和合集", () =>
        {
            var filters = new ItemFilters();
            filters.Toggles.Add("unplayed");
            var query = ItemQuery.Favorites(40, 20, EmbySortBy.DateAdded, true, filters);
            var parameters = query.ToParameters();
            Assert.Equal(1, parameters.Count(pair => pair.Key == "Filters"));
            Assert.Contains("IsFavorite", parameters.Single(pair => pair.Key == "Filters").Value!);
            Assert.Contains("IsUnplayed", parameters.Single(pair => pair.Key == "Filters").Value!);
            Assert.True(query.IncludeItemTypes.Contains(EmbyItemType.Season));
            Assert.True(query.IncludeItemTypes.Contains(EmbyItemType.BoxSet));
            Assert.True(query.IncludeItemTypes.Contains(EmbyItemType.Folder));
            Assert.True(query.IncludeItemTypes.Contains(EmbyItemType.Playlist));
            Assert.False(query.IncludeItemTypes.Any(EmbyItemType.IsMusic));
            filters.Toggles.Clear();
            Assert.Contains("Filters=IsFavorite", query.ToQueryString());
            Assert.Contains("StartIndex=40", query.ToQueryString());
        });

        Test("查询：分页与排序参数", () =>
        {
            var query = ItemQuery.Children("lib-1", startIndex: 100, limit: 50, EmbySortBy.DateAdded, descending: true).ToQueryString();

            Assert.Contains("ParentId=lib-1", query);
            Assert.Contains("StartIndex=100", query);
            Assert.Contains("Limit=50", query);
            Assert.Contains("SortBy=DateCreated%2CSortName", query, "复合键的逗号要转义");
            Assert.Contains("SortOrder=Descending", query);
        });

        Test("查询：字母条筛选用 NameStartsWith，`#` 用 NameLessThan，Emby 跳转仍用 OrGreater", () =>
        {
            // Jellyfin Web 10.10.7 的 alphaPicker 把点中的字母写进 NameStartsWith；`#` 那一格固定写
            // NameLessThan='A'（src/controllers/movies/movies.js、src/controllers/list.js）。
            var prefix = new ItemQuery { ParentId = "lib-1", NamePrefix = "B" }.ToParameters()
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            Assert.Equal("B", prefix["NameStartsWith"]);
            Assert.False(prefix.ContainsKey("NameLessThan"));
            Assert.False(prefix.ContainsKey("NameStartsWithOrGreater"));

            var hash = new ItemQuery { ParentId = "lib-1", NameBefore = "A" }.ToParameters()
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            Assert.Equal("A", hash["NameLessThan"]);
            Assert.False(hash.ContainsKey("NameStartsWith"));

            // Emby 的点一格是跳转：找「从这里往后」的第一项，仍是 NameStartsWithOrGreater。
            var jump = new ItemQuery { ParentId = "lib-1", NameStartsWith = "B", Limit = 0 }.ToParameters()
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            Assert.Equal("B", jump["NameStartsWithOrGreater"]);
            Assert.False(jump.ContainsKey("NameStartsWith"));
            Assert.False(jump.ContainsKey("NameLessThan"));
        });

        Test("查询：人物作品的 PersonTypes 只在带人物 id 时发出", () =>
        {
            var query = new ItemQuery
            {
                PersonId = "person-1",
                PersonTypes = ["Actor", "Director"]
            }.ToQueryString();

            Assert.Contains("PersonIds=person-1", query);
            Assert.Contains("PersonTypes=Actor%2CDirector", query, "服务器规定的是逗号，查询串里要转义");

            // 没有人的 id 时，一份类型列表会被服务器读成「这一页只要这几种署名」，演职人员那一格
            // 于是答出半个库。这一位不跟着别的条件走。
            Assert.DoesNotContain("PersonTypes",
                new ItemQuery { PersonTypes = ["Actor"] }.ToQueryString());
        });

        Test("查询：全服务器搜索只找可播放的类型", () =>
        {
            var query = new ItemQuery
            {
                SearchTerm = "芙莉莲",
                Recursive = true,
                IncludeItemTypes = ItemQuery.SweptTypes,
                StartIndex = 0,
                Limit = 40
            }.ToQueryString();

            Assert.Contains("Recursive=true", query);
            Assert.Contains("IncludeItemTypes=Movie%2CSeries%2CEpisode%2CVideo", query);
            Assert.Contains("SearchTerm=", query);
            Assert.DoesNotContain("芙莉莲", query, "搜索词必须转义");
        });

        // 从前这是三份名单：ItemQuery.Search 那个工厂（五种，含音乐视频，全项目只有这条测试在用）、
        // ItemQuery.CreditedTypes（五种，含音乐视频，演职人员那一格在用）、以及媒体库视图模型里搜索那一支手写
        // 的四种（不含音乐视频，注释写着为什么）。工厂那份已经删掉，剩下两处并成 SweptTypes。这一条不去比第二
        // 份四个名字的抄本 —— 那样只是把「两处说法不一致」换成「三处」；比的是这份名单和外壳「哪些类型要藏起来」
        // 那句话，也就是当初真正错掉的那件事。
        Test("查询：全服务器扫过的类型里不许有外壳要藏的", () =>
        {
            Assert.Equal(4, ItemQuery.SweptTypes.Count, "四种：电影、剧集、单集、未识别的视频");

            foreach (var type in ItemQuery.SweptTypes)
                Assert.False(EmbyItemType.IsMusic(type), $"{type} 是外壳要藏的类型，不该出现在全库扫描里");

            Assert.True(EmbyItemType.IsMusic(EmbyItemType.MusicVideo),
                "上面那一条的意义全靠这句话 —— 音乐视频确实算音乐，所以它被排除在外不是偶然");
            Assert.False(ItemQuery.SweptTypes.Contains(EmbyItemType.MusicVideo),
                "音乐视频是外壳要藏的类型，不该出现在全库扫描里");

            foreach (var type in ItemQuery.SweptTypes)
                Assert.True(EmbyItemType.IsPlayable(type) || type == EmbyItemType.Series,
                    $"{type} 既不能播也不是剧集，全库扫描要它干什么");
        });

        Test("查询：已看/未看过滤器", () =>
        {
            Assert.Contains("Filters=IsUnplayed", new ItemQuery { IsPlayed = false }.ToQueryString());
            Assert.Contains("Filters=IsPlayed", new ItemQuery { IsPlayed = true }.ToQueryString());
            Assert.DoesNotContain("Filters=", new ItemQuery().ToQueryString(), "不过滤时不该发这个参数");
        });

        Test("查询：继续观看那一页问的就是服务器那条 Resume 接口", () =>
        {
            // 2026-09-22 用户报「首页的继续观看怎么只有一项了」。查下来那一排本来就只有一项（服务器上
            // 「有播放进度」的九条里，五条已标已看、三条被移出继续观看），真正错的是点进去那一页：它走通用
            // 查询 Filters=IsResumable，装了九条 —— 一排 1 项、进去 9 项。
            //
            // 这个差别在通用查询里补不出来（同一天实测：Filters=IsResumable,IsUnplayed 只有四条，而
            // NotHiddenFromResume 这类未知筛选词服务器静默丢掉、照样四条），所以那一页改问这条接口本身。
            // 这一条钉的就是「发的是哪条路，带的是哪几个参数」。
            var stub = new StubTransport().Answer("Items/Resume", """{ "Items": [], "TotalRecordCount": 0 }""");
            var client = new EmbyClient(
                new EmbyHttp(stub),
                new EmbyConnection(ApiBase, "token-1", "u1", "docuser", "果服",
                    DeviceIdentity.Create("device-1", "3.0.0")));

            var answer = client.GetResumeAsync(12, CancellationToken.None).GetAwaiter().GetResult();

            Assert.Equal(0, answer.Count, "假答案里一条都没有，回读出来也该是空的");
            var sent = stub.Only("Items/Resume");
            Assert.Contains("Users/u1/Items/Resume", sent.Url, "这一页问的是那条专用接口，不是通用查询");
            Assert.Contains("MediaTypes=Video", sent.Url, "不能把没听过的音乐也算进来");
            Assert.Contains("StartIndex=0", sent.Url);
            Assert.Contains("Limit=12", sent.Url);

            // 排序和筛选一概不发，也不该发：这一页的次序和口径由服务器定，界面上那两颗键在这一页也收起来了
            // （LibraryViewModel.SortFilterVisibility）。少了这两条断言，哪天有人顺手把通用查询接回来都不会有
            // 东西变红 —— 而那就又是「一排 1 项、进去 9 项」。
            Assert.DoesNotContain("SortBy=", sent.Url, "这一页的次序由服务器定，不该再发一个排序");
            Assert.DoesNotContain("Filters=", sent.Url, "「已看的不列、被移出的不列」是接口自己的口径，不是我们筛的");
        });

        Test("查询：接下来看那一页还是「一集都没看过的剧集」", () =>
        {
            // 2026-09-14 从 Resume 工厂里拆出来的另一半：继续观看那一页的判据换成 IsResumable 时，这一页的
            // 语义不该跟着变 —— 还是 IsUnplayed 加一份把单集排除掉的类型名单，一部看了一半的剧不能混进来。
            var query = ItemQuery.NextUp(startIndex: 0, limit: 60, EmbySortBy.DateAdded, descending: true,
                filters: null, [EmbyItemType.Series, EmbyItemType.Movie, EmbyItemType.Video]);

            Assert.Contains("Filters=IsUnplayed", query.ToQueryString(), "这一页装的是没看完的");
            Assert.DoesNotContain("IsResumable", query.ToQueryString(), "「没看完的剧集」不是「看到一半的」");
            Assert.Contains("IncludeItemTypes=Series%2CMovie%2CVideo",
                query.ToQueryString(), "单集留在名单里，两页就长成同一页（逗号在查询串里要转义）");
        });

        Test("查询：接下来看分页只带 Emby 认的参数", () =>
        {
            // Jellyfin 的「接下来看」页改问 Shows/NextUp 本身（见 EmbyClient.QueryNextUpAsync）；
            // EnableTotalRecordCount 是 Jellyfin 那条规格里的参数，Emby 的 /Shows/NextUp 没有它，不能顺手发。
            var stub = new StubTransport().Answer("Shows/NextUp", """{ "Items": [], "TotalRecordCount": 9 }""");
            var client = new EmbyClient(
                new EmbyHttp(stub),
                new EmbyConnection(ApiBase, "token-1", "u1", "docuser", "果服",
                    DeviceIdentity.Create("device-1", "3.0.0")));

            var page = client.QueryNextUpAsync(40, 20, CancellationToken.None).GetAwaiter().GetResult();

            var sent = stub.Only("Shows/NextUp");
            Assert.Contains("Shows/NextUp", sent.Url);
            Assert.Contains("StartIndex=40", sent.Url);
            Assert.Contains("Limit=20", sent.Url);
            Assert.DoesNotContain("EnableTotalRecordCount", sent.Url, "Emby 的规格里没有这个参数");
            Assert.Equal(9, page.TotalRecordCount);
        });

        Test("查询：接下来看首页对 Emby 不拼 Jellyfin 的 resumable 与日期参数", () =>
        {
            // QueryHomeNextUpAsync 为 Jellyfin 补的那两个参数只属于 Jellyfin 口径；
            // Emby 的 /Shows/NextUp 规格里一个都没有，首页也得照旧。
            var stub = new StubTransport().Answer("Shows/NextUp", """{ "Items": [], "TotalRecordCount": 7 }""");
            var client = new EmbyClient(
                new EmbyHttp(stub),
                new EmbyConnection(ApiBase, "token-1", "u1", "docuser", "果服",
                    DeviceIdentity.Create("device-1", "3.0.0")));

            var home = client.QueryHomeNextUpAsync(12, CancellationToken.None).GetAwaiter().GetResult();

            var sent = stub.Only("Shows/NextUp");
            Assert.Contains("Limit=12", sent.Url);
            Assert.DoesNotContain("EnableResumable", sent.Url, "Emby 的规格里没有这个参数");
            Assert.DoesNotContain("NextUpDateCutoff", sent.Url, "Emby 的规格里没有这个参数");
            Assert.Equal(7, home.TotalRecordCount);
        });

        Test("查询：媒体库根目录按自身类型递归展开", () =>
        {
            var movies = string.Join(',', ItemQuery.FlattenedTypes("movies"));
            Assert.Contains(EmbyItemType.Movie, movies);
            Assert.Contains(EmbyItemType.BoxSet, movies, "合集也摆在电影库里");
            // 没能刮到元数据的文件被 Emby 标成 Video，它们的名字还是原始文件名，
            // 正是最该出现在网格里的那些，不能漏掉
            Assert.Contains(EmbyItemType.Video, movies, "未识别的视频文件也要显示");

            Assert.Contains(EmbyItemType.Series, string.Join(',', ItemQuery.FlattenedTypes("tvshows")));
            // 混合内容库的根目录装的是电影和节目两种条目，递归展开要一起列出来。
            Assert.Equal("Movie,Series,Video", string.Join(',', ItemQuery.FlattenedTypes("mixed")));
            Assert.Contains(EmbyItemType.MusicVideo, string.Join(',', ItemQuery.FlattenedTypes("musicvideos")));

            // 文件夹、合集、家庭视频照旧一层层翻，递归展开只对媒体库根目录成立
            Assert.Equal(0, ItemQuery.FlattenedTypes(null).Count, "普通文件夹不该被展开");
            Assert.Equal(0, ItemQuery.FlattenedTypes("boxsets").Count, "合集库不该被展开");
            Assert.Equal(0, ItemQuery.FlattenedTypes("homevideos").Count, "家庭视频不该被展开");
        });

        Test("图片：请求宽度按 80 像素一档，避免每个窗口宽度各存一份", () =>
        {
            // 宽度写进缓存文件名，不分档的话拖一次窗口就能给同一张海报存下几十份，
            // 每一份还都是一次新下载
            Assert.Equal(EmbyImageStore.RequestWidth(170), EmbyImageStore.RequestWidth(200), "相邻宽度要落进同一档");
            Assert.Equal(400, EmbyImageStore.RequestWidth(200), "两倍图，向上取整到 80 的倍数");

            // 卡片再小也要够清楚，再大也不必超过一整屏
            Assert.Equal(160, EmbyImageStore.RequestWidth(1));
            Assert.Equal(160, EmbyImageStore.RequestWidth(0), "宽度未知时不能算出 0");
            Assert.Equal(1280, EmbyImageStore.RequestWidth(4000));

            var widths = Enumerable.Range(1, 640).Select(EmbyImageStore.RequestWidth).Distinct().Count();
            Assert.True(widths <= 16, $"1–640 像素只应对应少数几档，实际 {widths} 档");
        });
    }

    /// <summary>
    /// 排序目录。这些值是从 Emby 网页端自己的 <c>baseitemcontroller.js</c>（4.10.1.0）里抄下来的，不是猜的，
    /// 所以这里断言的重点是"没有抄错"：复合键的次序、每个键自己的默认方向、哪些键在哪种列表里根本没有意义，
    /// 以及最要紧的一条 —— 菜单是按字段名的序数排的，不是按这个文件的书写顺序。
    /// </summary>
    private static void RegisterSort()
    {
        Test("排序：网页端那一整套键一个不少", () =>
        {
            string[] required =
            [
                "标题", "节目名称", "顺序编号", "文件名称", "加入日期", "上次添加集日期", "上次发布集日期",
                "播放日期", "发行日期", "年份", "播放时长", "IMDb 评分", "影评人评分", "家长评分", "导演",
                "播放次数", "源分辨率", "媒体码率", "媒体容器", "文件大小", "随机"
            ];

            Assert.Equal(required.Length, EmbySortBy.All.Count);
            foreach (var label in required)
                Assert.True(EmbySortBy.All.Any(option => option.Label == label), $"缺少排序键：{label}");

            var duplicated = EmbySortBy.All.GroupBy(option => option.Value).FirstOrDefault(group => group.Count() > 1);
            Assert.True(duplicated is null, $"有两个键用了同一个值：{duplicated?.Key}");
        });

        Test("排序：值和默认方向照 Emby 抄", () =>
        {
            // 一律带 SortName 收尾：光按 DateCreated 排，同一次扫描进来的条目顺序就是随机的
            Assert.Equal("DateCreated,SortName", Value("加入日期"));
            Assert.Equal("ProductionYear,PremiereDate,SortName", Value("发行日期"));
            Assert.Equal("DateLastContentAdded,SortName", Value("上次添加集日期"));
            Assert.Equal("LastContentPremiereDate,SortName", Value("上次发布集日期"));
            Assert.Equal("OfficialRating,SortName", Value("家长评分"));
            Assert.Equal("CommunityRating,SortName", Value("IMDb 评分"));
            Assert.Equal("Resolution,SortName", Value("源分辨率"));
            Assert.Equal("Director,SortName", Value("导演"));

            // 用户列的是 VideoBitRate，Emby 实际排的是整个文件的码率
            Assert.Equal("TotalBitrate,SortName", Value("媒体码率"));

            // IsFolder 在前，子目录才会聚在一头，而不是按名字和文件混在一起
            Assert.Equal("IsFolder,Filename", Value("文件名称"));

            // 日期、评分、大小都是越大越有用；名字和时长反过来
            Assert.True(Option("加入日期").DescendingByDefault);
            Assert.True(Option("IMDb 评分").DescendingByDefault);
            Assert.True(Option("文件大小").DescendingByDefault);
            Assert.False(Option("标题").DescendingByDefault);
            Assert.False(Option("播放时长").DescendingByDefault, "时长升序：先看短的那些");
            Assert.False(Option("顺序编号").DescendingByDefault);
        });

        Test("排序：剧集自己的播放日期是另一个键", () =>
        {
            var option = Option("播放日期");

            Assert.Equal("SeriesDatePlayed,SortName", option.ValueOf(EmbySortPreset.Series), "剧本身没有播放日期");
            Assert.Equal("DatePlayed,SortName", option.ValueOf(EmbySortPreset.Movie));
            Assert.Equal("DatePlayed,SortName", option.ValueOf(null));

            // 存下来的是那个特殊值，读回来必须还是这一条，而不是一个认不出的键
            Assert.Equal(option.Label, EmbySortBy.Find("SeriesDatePlayed,SortName")?.Label);
        });

        Test("排序：电视剧-节目那一页就是网页端那十三条，顺序也一样", () =>
        {
            // 2026-10-17 用户令：复刻网页端「电视节目-节目」的排序菜单，附截图。截图上的次序是
            // Emby 自己 sort(compareByName) 排出来的（按字符串序数），不是谁写的顺序 —— 所以这里比的是
            // 整串，多一条、少一条、换一处都算没复刻上。
            Assert.Equal(
                "IMDb 评分,上次发布集日期,上次添加集日期,加入日期,发行日期,家长评分,导演,年份,影评人评分,播放日期,播放时长,标题,随机",
                Labels(EmbySortPreset.Series, new Version(4, 10, 1)));
        });

        Test("排序：无意义的键不出现在菜单里", () =>
        {
            var series = Labels(EmbySortPreset.Series);
            Assert.DoesNotContain("媒体码率", series, "剧集没有码率");
            Assert.DoesNotContain("源分辨率", series);
            Assert.DoesNotContain("文件大小", series);
            Assert.DoesNotContain("播放次数", series);
            Assert.DoesNotContain("顺序编号", series);
            Assert.Contains("上次添加集日期", series, "剧集正需要这个键");
            Assert.Contains("导演", series, "4.9.0.48 起剧集也能按导演排");

            var album = Labels(EmbySortPreset.Album);
            Assert.DoesNotContain("影评人评分", album);
            Assert.DoesNotContain("媒体容器", album);

            var photo = Labels(EmbySortPreset.Photo);
            Assert.DoesNotContain("播放时长", photo);
            Assert.DoesNotContain("IMDb 评分", photo);

            var movie = Labels(EmbySortPreset.Movie);
            Assert.DoesNotContain("顺序编号", movie, "电影没有集号");
            Assert.DoesNotContain("节目名称", movie);
            Assert.DoesNotContain("上次添加集日期", movie, "网页端只给剧集这一支");
            Assert.Contains("媒体码率", movie);
            Assert.Contains("文件名称", movie);

            // 单集是唯一按剧名排有意义的列表
            Assert.Contains("节目名称", Labels(EmbySortPreset.Episode));
            Assert.Contains("顺序编号", Labels(EmbySortPreset.Episode));
        });

        Test("排序：类型不明时不减菜单，只藏掉限定键", () =>
        {
            // 混合文件夹和搜索结果落在这里：不知道行是什么，就没有理由替用户砍键
            var unknown = Labels(null);

            Assert.Contains("媒体码率", unknown);
            Assert.Contains("播放时长", unknown);
            Assert.DoesNotContain("节目名称", unknown, "只对单集有意义的键不能漏出来");
            Assert.DoesNotContain("上次发布集日期", unknown, "只对剧集有意义的键不能漏出来");
        });

        Test("排序：每个键各自要的服务器版本", () =>
        {
            Assert.DoesNotContain("源分辨率", Labels(EmbySortPreset.Movie, new Version(4, 7, 2)));
            Assert.Contains("源分辨率", Labels(EmbySortPreset.Movie, new Version(4, 7, 3)));

            Assert.DoesNotContain("导演", Labels(EmbySortPreset.Movie, new Version(4, 9, 0, 47)));
            Assert.Contains("导演", Labels(EmbySortPreset.Movie, new Version(4, 9, 0, 48)));

            Assert.DoesNotContain("上次发布集日期", Labels(EmbySortPreset.Series, new Version(4, 9, 0, 16)));
            Assert.Contains("上次发布集日期", Labels(EmbySortPreset.Series, new Version(4, 9, 0, 17)));

            // 版本还没探到的时候宁可多给一个键：服务器不认识顶多忽略，藏掉就是白藏
            Assert.Contains("源分辨率", Labels(EmbySortPreset.Movie), "版本未知时不该提前藏起来");
            Assert.Contains("导演", Labels(EmbySortPreset.Movie), "版本未知时不该提前藏起来");
        });

        Test("排序：默认键按列表内容挑", () =>
        {
            Assert.Equal("标题", EmbySortBy.Default(EmbySortPreset.Movie).Label);
            Assert.Equal("标题", EmbySortBy.Default(null).Label);

            // 一季按字母排是唯一肯定错的顺序
            Assert.Equal("顺序编号", EmbySortBy.Default(EmbySortPreset.Episode).Label);
            Assert.Equal("顺序编号", EmbySortBy.Default(EmbySortPreset.Season).Label);
        });

        Test("排序：存下来的值还能认回标签", () =>
        {
            Assert.Equal("加入日期", EmbySortBy.LabelOf(EmbySortBy.DateAdded));
            Assert.Equal("标题", EmbySortBy.LabelOf(EmbySortBy.Name));
            Assert.True(EmbySortBy.Find("DateCreated") is null, "旧的单字段值不再是目录里的键");
            Assert.Equal("", EmbySortBy.LabelOf(null));
        });

        Test("排序：各类预设的可用键可以按原方向和标签读回", () =>
        {
            (string? Preset, int Count)[] cases =
            [
                (null, 18), ("未知", 18), ("series", 18), (EmbySortPreset.Movie, 17), (EmbySortPreset.Series, 13),
                (EmbySortPreset.Season, 18), (EmbySortPreset.Episode, 19), (EmbySortPreset.Album, 10),
                (EmbySortPreset.Song, 14), (EmbySortPreset.Photo, 11), (EmbySortPreset.Video, 17),
                (EmbySortPreset.MusicVideo, 17), (EmbySortPreset.Trailer, 16), (EmbySortPreset.BoxSet, 5),
                (EmbySortPreset.Mixed, 18)
            ];
            foreach (var (preset, count) in cases)
            {
                var menu = EmbySortBy.For(preset);
                Assert.Equal(count, menu.Count, preset ?? "无预设");
                foreach (var option in menu)
                {
                    var value = option.ValueOf(preset);
                    Assert.True(ReferenceEquals(option, EmbySortBy.Find(value)), value);
                    Assert.Equal(option.Label, EmbySortBy.LabelOf(value));
                    Assert.Equal(option.Label is not ("标题" or "节目名称" or "顺序编号" or "文件名称" or "播放时长" or "随机"),
                        option.DescendingByDefault, option.Label);
                }
            }
            Assert.Equal("DatePlayed,SortName", Option("播放日期").ValueOf("series"));
        });

        Test("排序：菜单按字段名的序数排，不是按这个文件的顺序", () =>
        {
            // Emby 的 compareByName 就是 a < b：中文按码位，于是「标题」落在「播放时长」和「随机」之间。
            // 这条断言把那个结果钉住，谁改回手写顺序这里就红。
            foreach (var preset in new[] { null, EmbySortPreset.Movie, EmbySortPreset.Series, EmbySortPreset.Episode })
            {
                var labels = EmbySortBy.For(preset, new Version(4, 10, 1)).Select(option => option.Label).ToList();
                Assert.Equal(string.Join(',', labels.OrderBy(label => label, StringComparer.Ordinal)), string.Join(',', labels));
            }

            Assert.True(EmbySortBy.All.Select(option => option.Label).Distinct().Count() == EmbySortBy.All.Count,
                "两条菜单项不能同叫一个名字，否则排序不稳定");
        });

        static EmbySortOption Option(string label) => EmbySortBy.All.First(option => option.Label == label);

        static string Value(string label) => Option(label).Value;

        static string Labels(string? preset, Version? version = null) =>
            string.Join(',', EmbySortBy.For(preset, version).Select(option => option.Label));
    }

    /// <summary>
    /// 筛选目录。这里的每个参数名、每个枚举值和每个分隔符都是从服务器自己的 OpenAPI 文档抄的
    /// （4.10 的 <c>/emby/openapi.json</c> 不需要令牌就能取），面板的行与顺序则照网页端的
    /// <c>filtermenu.template.html</c> 与 <c>getVisibleFilters</c>，所以断言的重点和排序一样是"没有抄错"，
    /// 外加一件排序没有的事：Emby 对不认识的查询参数是直接忽略，抄错了不会报错，只会把整个库原样返回。
    /// </summary>
    private static void RegisterFilters()
    {
        Test("筛选：电视剧-节目那一页的行与顺序照网页端", () =>
        {
            // 2026-10-17 用户令，附网页端截图。八行无标题的，功能四条，元数据两条，缺少元数据三条；
            // 媒体信息整组不出现 —— 剧集本身没有媒体流，网页端对它一条画质/字幕都不问。
            // 4.10.3.0 的 getAvailableFields 字段表里 Series 有 Tags，所以「标签」这一行现在也出现（审计 1.20）。
            Assert.Equal(
                "播放状态,收藏,重制,类型,家长评分,工作室,标签,年份,状态,预告片,附加篇,主题曲,主题视频,已锁定,概要,IMDb Id,Tvdb Id,MovieDb Id",
                Rows(EmbySortPreset.Series, new Version(4, 10, 3)));

            // 电影页多出整组媒体信息（媒体容器、视频编解码器、视频类型、分辨率、3D、音频与字幕都在），
            // 没有剧集状态那一行；「画质」这条死行在 4.10.3.0 的 filtermenu 里不存在，已删除。
            var movie = EmbyFilterBy.For(EmbySortPreset.Movie, new Version(4, 10, 3)).Select(field => field.Label).ToList();
            Assert.True(movie.Contains("媒体容器") && movie.Contains("视频编解码器") && movie.Contains("分辨率")
                && movie.Contains("3D") && movie.Contains("字幕"), "电影页缺少媒体信息那一组");
            Assert.True(movie.Contains("标签"), "4.10.3.0 字段表里 Movie 有 Tags");
            Assert.True(!movie.Contains("状态"), "连载/完结只对剧有意义");
            Assert.True(!movie.Contains("画质"), "画质这一行在 4.10.3.0 的 filtermenu 里不存在");
        });

        Test("筛选：分组标题只挂在每组第一行上", () =>
        {
            var fields = EmbyFilterBy.For(EmbySortPreset.Series, new Version(4, 10, 1));

            Assert.Equal("播放状态", fields[0].Label);
            Assert.True(fields[0].Group is null, "第一组没有标题");

            var headings = fields.Where(field => field.Group is not null)
                .GroupBy(field => field.Group)
                .ToDictionary(group => group.Key!, group => group.ToList());

            Assert.Equal(string.Join(',', new[] { "功能", "元数据", "缺少元数据" }), string.Join(',', headings.Keys));
            Assert.Equal(4, headings["功能"].Count);
            Assert.Equal(2, headings["元数据"].Count);
            Assert.Equal(3, headings["缺少元数据"].Count);

            // 同一组必须是连续的一段，否则标题会出现两次
            var seen = new List<string?>();
            foreach (var group in fields.Select(field => field.Group))
            {
                if (seen.Count > 0 && seen[^1] == group) continue;
                Assert.True(!seen.Contains(group), $"分组 {group} 被拆成了两段");
                seen.Add(group);
            }
        });

        Test("筛选：播放状态是一个下拉，三个选项互斥", () =>
        {
            var field = Field("播放状态");
            Assert.Equal(FilterKind.Select, field.Kind);
            Assert.Equal("全部,已播放,未播放,可继续播放",
                string.Join(',', field.ChoicesFor(EmbySortPreset.Movie).Select(choice => choice.Label)));

            // 剧自己没有断点，所以那一行不出现
            Assert.Equal("全部,已播放,未播放",
                string.Join(',', field.ChoicesFor(EmbySortPreset.Series).Select(choice => choice.Label)));

            // 多类型页（null 预设）与 Mixed 同口径：getVisibleFilters 的 IsResumable case 表没有 ""
            // 对应的 null 分支，网页端多类型页不推可继续播放（审计 1.21）。
            Assert.Equal("全部,已播放,未播放",
                string.Join(',', field.ChoicesFor(null).Select(choice => choice.Label)));

            var filters = new ItemFilters();
            Assert.True(filters.Select(field, field.ChoicesFor(EmbySortPreset.Movie)[1]));
            Assert.True(filters.Has("played"));
            Assert.False(filters.Select(field, field.ChoicesFor(EmbySortPreset.Movie)[1]), "选同一个不算改动");

            Assert.True(filters.Select(field, field.ChoicesFor(EmbySortPreset.Movie)[3]));
            Assert.True(filters.Has("resumable"));
            Assert.False(filters.Has("played"), "一个下拉只装得下一个答案");

            Assert.True(filters.Select(field, field.ChoicesFor(EmbySortPreset.Movie)[0]));
            Assert.True(filters.IsBlank, "选回「全部」就是把这一行关掉");
            Assert.Equal("全部", filters.Choice(field).Label);
        });

        Test("筛选：缺少元数据是反过来的开关", () =>
        {
            var field = Field("IMDb Id");
            Assert.Equal(FilterKind.Switch, field.Kind);
            Assert.Equal("missingImdbId", field.Choices[0].OptionId);

            // 网页端 data-invert：开关打开发的是 false。抄反了就是「有 IMDb Id」而不是「缺少」
            var option = EmbyFilterBy.Find("missingImdbId")!;
            Assert.Equal("HasImdbId", option.Key);
            Assert.Equal("false", option.Value);

            var filters = new ItemFilters();
            filters.Set(option, true);
            Assert.Contains("HasImdbId=false", new ItemQuery { Filters = filters }.ToQueryString());
            Assert.Equal("缺少 IMDb Id", EmbyFilterBy.LabelOf("missingImdbId"));
        });

        Test("筛选：有无两侧的存储标识、查询值和清除动作一一对应", () =>
        {
            foreach (var (id, negative, key) in new[]
            {
                ("subtitles", "noSubtitles", "HasSubtitles"), ("trailer", "noTrailer", "HasTrailer"),
                ("special", "noSpecial", "HasSpecialFeature"), ("themeSong", "noThemeSong", "HasThemeSong"),
                ("themeVideo", "noThemeVideo", "HasThemeVideo"), ("overview", "noOverview", "HasOverview")
            })
            {
                var field = EmbyFilterBy.Fields.Single(row => row.Id == id);
                var filters = new ItemFilters();
                foreach (var (index, token, label, value) in new[] { (1, id, "有", "true"), (2, negative, "无", "false") })
                {
                    Assert.True(filters.Select(field, field.Choices[index]));
                    Assert.Contains($"{key}={value}", new ItemQuery { Filters = filters }.ToQueryString());
                    var chip = EmbyFilterBy.Chips(filters).Single();
                    Assert.Equal(token, chip.Value);
                    Assert.Equal(label + field.Label, chip.Label);
                    chip.Remove(filters);
                    Assert.True(filters.IsBlank);
                }
            }
            var box = EmbyFilterBy.For(EmbySortPreset.BoxSet);
            Assert.Equal("missingImdb", box.Single(row => row.Group == EmbyFilterBy.Groups.Missing).Id);
        });

        Test("筛选：功能那四条是「有／无」两个方向", () =>
        {
            var field = Field("预告片");
            Assert.Equal("全部,有,无", string.Join(',', field.Choices.Select(choice => choice.Label)));

            var filters = new ItemFilters();
            filters.Select(field, field.Choices[2]);
            Assert.Contains("HasTrailer=false", new ItemQuery { Filters = filters }.ToQueryString());
            Assert.Equal("无预告片", EmbyFilterBy.Chips(filters)[0].Label);

            filters.Select(field, field.Choices[1]);
            Assert.Contains("HasTrailer=true", new ItemQuery { Filters = filters }.ToQueryString());
            Assert.Equal("有预告片", EmbyFilterBy.Chips(filters)[0].Label);
        });

        Test("筛选：按值多选的表各有各的清单", () =>
        {
            var filters = new ItemFilters();

            foreach (var list in EmbyFilterBy.Lists)
            {
                Assert.True(list.Label.Length > 0);
                filters.SetValue(list.Key, "x", true);
                Assert.Equal(1, filters.Values(list.Key).Count, $"{list.Label} 存到了别的清单里");
            }

            Assert.Equal(EmbyFilterBy.Lists.Count, filters.Count);

            Assert.Equal("Genres,OfficialRatings,Studios,Tags,Years,Containers,VideoCodecs,ExtendedVideoTypes,AudioCodecs,AudioLayouts,AudioLanguages,SubtitleCodecs,SubtitleLanguages,GenreIds",
                string.Join(',', EmbyFilterBy.Lists.Select(list => list.Key)));
            Assert.Equal("Containers,VideoCodecs,ExtendedVideoTypes,AudioCodecs,AudioLayouts,AudioLanguages,SubtitleCodecs,SubtitleLanguages",
                string.Join(',', EmbyFilterBy.MediaListKeys));
            Assert.Equal("类型：x,家长评分：x,工作室：x,标签：x,年份：x,媒体容器：x,视频编解码器：x,视频类型：x,音频编解码器：x,音频布局：x,音频语言：x,字幕编解码器：x,字幕语言：x",
                string.Join(',', EmbyFilterBy.Chips(filters).Select(chip => chip.Label)));
            Assert.Equal(string.Join("  ·  ", EmbyFilterBy.Chips(filters).Select(chip => chip.Label)), filters.Describe());

            Assert.Throws<ArgumentOutOfRangeException>(() => filters.Values("IsHD"));
        });

        Test("筛选条：一条筛选一格，顺序跟面板一样", () =>
        {
            var filters = new ItemFilters();
            filters.Toggles.Add("favorite");
            filters.Toggles.Add("unplayed");
            filters.Genres.Add("动画");
            filters.Years.Add("2019");
            filters.Studios.Add("A24");

            var chips = EmbyFilterBy.Chips(filters);

            // 开关按面板顺序（播放状态在收藏前面），再按面板顺序走五张表：类型、工作室、年份。
            Assert.Equal("未播放,收藏,类型：动画,工作室：A24,年份：2019",
                string.Join(',', chips.Select(chip => chip.Label)));
            Assert.Equal(filters.Count, chips.Count);
        });

        Test("筛选条：点掉一格只掉那一条", () =>
        {
            var filters = new ItemFilters();
            filters.Toggles.Add("favorite");
            filters.Genres.Add("动画");
            filters.Genres.Add("科幻");

            var chips = EmbyFilterBy.Chips(filters);
            chips.First(chip => chip.Label == "类型：动画").Remove(filters);

            Assert.Equal("收藏,类型：科幻", string.Join(',', EmbyFilterBy.Chips(filters).Select(chip => chip.Label)));
            Assert.Equal(2, filters.Count);

            chips.First(chip => chip.Label == "收藏").Remove(filters);
            Assert.Equal("类型：科幻", string.Join(',', EmbyFilterBy.Chips(filters).Select(chip => chip.Label)));
        });

        Test("筛选条：认不出来的开关不出格，和那个数字一致", () =>
        {
            var filters = new ItemFilters();
            filters.Toggles.Add("这是以后的版本写进来的");
            filters.Toggles.Add("favorite");

            // 一格点不掉又说不出名字的筛选条比不出更糟 —— Count 也不数它，两处于是同一个答案。
            Assert.Equal(1, EmbyFilterBy.Chips(filters).Count);
            Assert.Equal(filters.Count, EmbyFilterBy.Chips(filters).Count);
            Assert.Equal(0, EmbyFilterBy.Chips(new ItemFilters()).Count);
        });

        Test("筛选：目录本身是自洽的", () =>
        {
            foreach (var option in EmbyFilterBy.All)
            {
                Assert.True(option.Id.Length > 0, "有个筛选项没有 id");
                Assert.True(option.Key.Length > 0, $"{option.Id} 没有参数名");
                Assert.True(option.Value.Length > 0, $"{option.Id} 没有参数值");

                // 互斥项指向的必须是真的存在的 id，否则那条互斥永远不会生效
                foreach (var excluded in option.Excludes)
                    Assert.True(EmbyFilterBy.Find(excluded) is not null, $"{option.Id} 排斥了不存在的 {excluded}");
            }

            var duplicatedId = EmbyFilterBy.All.GroupBy(option => option.Id).FirstOrDefault(group => group.Count() > 1);
            Assert.True(duplicatedId is null, $"有两个筛选项用了同一个 id：{duplicatedId?.Key}");

            var duplicatedPair = EmbyFilterBy.All
                .GroupBy(option => $"{option.Key}={option.Value}")
                .FirstOrDefault(group => group.Count() > 1);
            Assert.True(duplicatedPair is null, $"有两个筛选项发同一个参数：{duplicatedPair?.Key}");

            // 每一个选项都得有一行认领它，否则它只能被 Chips 念出来，面板上点不到也点不掉
            foreach (var option in EmbyFilterBy.All)
                Assert.True(EmbyFilterBy.FieldOf(option.Id) is not null
                    || JellyfinLibrary.AllFields.Any(field => field.Choices.Any(choice => choice.OptionId == option.Id)),
                    $"{option.Id} 没有出现在任何一行里");

            // 反过来：每一行引用的选项都得是真的
            foreach (var field in EmbyFilterBy.Fields)
                foreach (var choice in field.Choices)
                    if (choice.OptionId is { } id)
                        Assert.True(EmbyFilterBy.Find(id) is not null, $"{field.Label} 指向了不存在的 {id}");

            // 一行只许有一个「全部」，而且它排第一
            foreach (var field in EmbyFilterBy.Fields.Where(field => field.Kind == FilterKind.Select))
            {
                Assert.True(field.Choices[0].OptionId is null, $"{field.Label} 的第一个选项不是「全部」");
                Assert.Equal(1, field.Choices.Count(choice => choice.OptionId is null));
            }

            // 开关行只有一条：一个开关装不下两个答案
            foreach (var field in EmbyFilterBy.Fields.Where(field => field.Kind == FilterKind.Switch))
                Assert.Equal(1, field.Choices.Count);

            // 按值多选的行必须指着一张清单
            foreach (var field in EmbyFilterBy.Fields.Where(field => field.Kind == FilterKind.Values))
                Assert.True(EmbyFilterBy.Lists.Any(list => list.Key == field.ListKey), $"{field.Label} 没有对应的清单");
        });

        Test("筛选：分隔符按键分，抄错一个就是查不到东西", () =>
        {
            // 服务器文档原话：Genres / Tags / OfficialRatings / Studios 是 pipe delimeted，
            // Filters / Years / VideoTypes / SeriesStatus 是 comma delimeted。
            // 发错了不报错：Genres=动画,科幻 会被当成一个名叫「动画,科幻」的类型去找
            Assert.Equal("|", EmbyFilterBy.Delimiter("Genres"));
            Assert.Equal("|", EmbyFilterBy.Delimiter("Tags"));
            Assert.Equal("|", EmbyFilterBy.Delimiter("OfficialRatings"));
            Assert.Equal("|", EmbyFilterBy.Delimiter("Studios"));

            Assert.Equal(",", EmbyFilterBy.Delimiter("Filters"));
            Assert.Equal(",", EmbyFilterBy.Delimiter("Years"));
            Assert.Equal(",", EmbyFilterBy.Delimiter("VideoTypes"));
            Assert.Equal(",", EmbyFilterBy.Delimiter("SeriesStatus"));

            // 只收一个值的键必须答 null，不然两个值会被拼成 IsHD=true,false
            Assert.True(EmbyFilterBy.Delimiter("IsHD") is null);
            Assert.True(EmbyFilterBy.Delimiter("HasSubtitles") is null);
        });

        Test("筛选：同一个键的多个值合成一个参数", () =>
        {
            var filters = new ItemFilters();
            Assert.True(filters.Set(Option("unplayed"), true));
            Assert.True(filters.Set(Option("favorite"), true));

            var query = new ItemQuery { Filters = filters }.ToQueryString();

            // 一个 Filters= 而不是两个：同名参数出现两次，Emby 只读一个，另一个静静丢掉
            Assert.Equal(1, Occurrences(query, "Filters="), "Filters 必须只出现一次");
            Assert.Contains("Filters=IsUnplayed%2CIsFavorite", query, "逗号连接并转义");
        });

        Test("筛选：类型与工作室用竖线连接", () =>
        {
            var filters = new ItemFilters();
            filters.SetValue("Genres", "动画", true);
            filters.SetValue("Genres", "科幻", true);
            filters.SetValue("Studios", "A24", true);
            filters.SetValue("Years", "2019", true);

            var query = new ItemQuery { Filters = filters }.ToQueryString();

            Assert.Equal(1, Occurrences(query, "Genres="));
            Assert.Contains("Genres=%E5%8A%A8%E7%94%BB%7C", query, "竖线是 %7C");
            Assert.Contains("Studios=A24", query);
            Assert.Contains("Years=2019", query, "年份是逗号");
            Assert.DoesNotContain("动画", query, "值必须转义");
        });

        Test("筛选：和 ItemQuery 自己那两个参数合并，不重复发", () =>
        {
            var filters = new ItemFilters();
            filters.Set(Option("favorite"), true);
            filters.SetValue("Genres", "科幻", true);

            // IsPlayed 也发 Filters=，Genre 也发 Genres=：旧客户端曾经用过这两个
            var query = new ItemQuery { IsPlayed = false, Genre = "动画", Filters = filters }.ToQueryString();

            Assert.Equal(1, Occurrences(query, "Filters="));
            Assert.Equal(1, Occurrences(query, "Genres="));
            Assert.Contains("Filters=IsUnplayed%2CIsFavorite", query);
            Assert.Contains("Genres=%E5%8A%A8%E7%94%BB%7C%E7%A7%91%E5%B9%BB", query, "先是 ItemQuery 自己的，再是面板的");
        });

        Test("筛选：什么都没选就不发筛选参数", () =>
        {
            var query = new ItemQuery { Filters = new ItemFilters() }.ToQueryString();

            Assert.DoesNotContain("Filters=", query);
            Assert.DoesNotContain("Genres=", query);
            Assert.DoesNotContain("IsHD=", query);
            Assert.True(new ItemFilters().IsEmpty);

            // 老的两个参数照旧
            Assert.Contains("Filters=IsPlayed", new ItemQuery { IsPlayed = true }.ToQueryString());
        });

        Test("筛选：互斥项会互相顶掉", () =>
        {
            var filters = new ItemFilters();
            filters.Set(Option("played"), true);
            filters.Set(Option("unplayed"), true);

            Assert.False(filters.Has("played"), "已播放和未播放同时开着，服务器答的是空");
            Assert.True(filters.Has("unplayed"));
            Assert.Equal(1, filters.Count);

            filters.Set(Option("hd"), true);
            filters.Set(Option("sd"), true);
            Assert.False(filters.Has("hd"));

            // 关掉一个不该带走别的
            Assert.True(filters.Set(Option("sd"), false));
            Assert.False(filters.Set(Option("sd"), false), "已经关了就不算改动");
            Assert.True(filters.Has("unplayed"));
        });

        Test("筛选：只收一个值的键，取第一个而不是拼起来", () =>
        {
            // 面板拦得住这种组合，但旧的 settings.json 里可能已经写着两条
            var filters = new ItemFilters { Toggles = ["hd", "sd"] };
            var query = new ItemQuery { Filters = filters }.ToQueryString();

            Assert.Equal(1, Occurrences(query, "IsHD="));
            Assert.Contains("IsHD=true", query, "目录里 hd 在 sd 前面，所以答的是 hd");
            Assert.DoesNotContain("IsHD=true%2Cfalse", query, "布尔参数不能拼成列表");
        });

        Test("筛选：不认识的 id 既不发也不算，还清得掉", () =>
        {
            var filters = new ItemFilters { Toggles = ["favorite", "someFutureFilter"] };

            Assert.Equal(1, filters.Count, "徽标上的数字不能算上发不出去的那条");
            Assert.False(filters.IsEmpty);
            Assert.False(filters.IsBlank);
            Assert.Contains("Filters=IsFavorite", new ItemQuery { Filters = filters }.ToQueryString());
            Assert.Equal(1, Occurrences(new ItemQuery { Filters = filters }.ToQueryString(), "Filters="));

            filters.Set(Option("favorite"), false);
            Assert.True(filters.IsEmpty, "剩下的那条什么都筛不掉");
            Assert.False(filters.IsBlank, "但它还在文件里，不能当没写过");

            Assert.True(filters.Clear(), "清除要把它一起带走，否则它永远躺在文件里");
            Assert.Equal(0, filters.Toggles.Count);
            Assert.True(filters.IsBlank);
            Assert.False(filters.Clear());
        });

        Test("筛选：副本是断开的", () =>
        {
            var filters = new ItemFilters();
            filters.Set(Option("favorite"), true);
            filters.SetValue("Genres", "动画", true);

            var copy = filters.Clone();
            copy.Set(Option("hd"), true);
            copy.SetValue("Studios", "A24", true);

            Assert.Equal(2, filters.Count, "改副本不该动到原来那份");
            Assert.Equal(4, copy.Count);
        });

        Test("筛选：说人话的摘要", () =>
        {
            var filters = new ItemFilters();
            filters.Set(Option("favorite"), true);
            filters.Set(Option("unplayed"), true);
            filters.SetValue("Genres", "动画", true);
            filters.SetValue("Genres", "科幻", true);

            // 勾选次序不影响摘要：按面板顺序念，同一份选择每次都念成同一句
            Assert.Equal("未播放、收藏  ·  类型：动画、科幻", filters.Describe());
            Assert.Equal("", new ItemFilters().Describe());
        });

        static EmbyFilterOption Option(string id) => EmbyFilterBy.All.First(option => option.Id == id);

        static EmbyFilterField Field(string label) => EmbyFilterBy.Fields.First(field => field.Label == label);

        static string Rows(string? preset, Version? version = null) =>
            string.Join(',', EmbyFilterBy.For(preset, version).Select(field => field.Label));

        static int Occurrences(string text, string needle)
        {
            var count = 0;
            for (var at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0;
                 at = text.IndexOf(needle, at + 1, StringComparison.Ordinal))
                count++;
            return count;
        }
    }

    private static void RegisterIdentity()
    {
        Test("设备标识：授权头里的引号与逗号被清掉", () =>
        {
            var device = new DeviceIdentity(DeviceIdentity.ClientName, """我的"电脑",""", "dev-1", "2.0.0");
            var header = device.ToAuthorizationHeader();

            Assert.Equal("MediaBrowser Client=\"Momoka\", Device=\"unknown\", DeviceId=\"dev-1\", Version=\"2.0.0\"", header);
        });

        Test("设备标识：空白名字回退成 unknown", () =>
        {
            Assert.Equal("unknown", DeviceIdentity.Sanitize("   "));
            Assert.Equal("unknown", DeviceIdentity.Sanitize("\"\""), "只剩引号也算空");
        });
    }

    private static void RegisterTimeFormat()
    {
        Test("时间：刻与秒互转", () =>
        {
            Assert.Equal(600, TimeFormat.ToSeconds(6_000_000_000));
            Assert.Equal(6_000_000_000, TimeFormat.ToTicks(600));
            Assert.Equal(0, TimeFormat.ToSeconds(null), "没有位置就是 0");
            Assert.Equal(0, TimeFormat.ToSeconds(-5), "负数不该往前跳");
            Assert.Equal(0, TimeFormat.ToTicks(-1));
        });

        Test("时间：进度条旁边的时钟", () =>
        {
            Assert.Equal("0:05", TimeFormat.Clock(TimeSpan.FromSeconds(5)));
            Assert.Equal("23:45", TimeFormat.Clock(TimeSpan.FromSeconds(1425)));
            Assert.Equal("1:23:45", TimeFormat.Clock(TimeSpan.FromSeconds(5025)));
            Assert.Equal("0:00", TimeFormat.Clock(TimeSpan.FromSeconds(-3)), "负数按 0 显示");
        });

        Test("时间：标题旁边的时长", () =>
        {
            Assert.Equal("2 小时 15 分", TimeFormat.Duration(TimeSpan.FromMinutes(135).Ticks));
            Assert.Equal("2 小时", TimeFormat.Duration(TimeSpan.FromHours(2).Ticks));
            Assert.Equal("45 分钟", TimeFormat.Duration(TimeSpan.FromMinutes(45).Ticks));
            Assert.Equal("", TimeFormat.Duration(null), "不知道时长就什么都不显示");
        });

        Test("时间：集列表日期后的紧凑时长", () =>
        {
            Assert.Equal("23分钟", TimeFormat.DurationCompact(TimeSpan.FromMinutes(23).Ticks));
            Assert.Equal("1小时8分钟", TimeFormat.DurationCompact(TimeSpan.FromMinutes(68).Ticks));
            Assert.Equal("2小时", TimeFormat.DurationCompact(TimeSpan.FromHours(2).Ticks));
            Assert.Equal("45秒", TimeFormat.DurationCompact(TimeSpan.FromSeconds(45).Ticks));
            Assert.Equal("", TimeFormat.DurationCompact(null), "不知道时长就什么都不显示");
        });

        Test("文件大小：按 1024 进位", () =>
        {
            Assert.Equal("", TimeFormat.FileSize(null));
            Assert.Equal("512 B", TimeFormat.FileSize(512));
            Assert.Equal("8.4 GB", TimeFormat.FileSize((long)(8.4 * 1024 * 1024 * 1024)));
        });
    }

    private static void RegisterItemModel()
    {
        Test("条目：电视剧封面按网页版显示连载与完结年份，不显示季数", () =>
        {
            var series = System.Text.Json.JsonSerializer.Deserialize<EmbyItem>(
                """{"Type":"Series","ProductionYear":2016,"EndDate":"2018-06-01T00:00:00Z","Status":"Continuing","ChildCount":3}""",
                EmbyHttp.Json)!;
            Assert.Equal("2016 – 至今", series.CardSubtitle);
            series.Status = "Ended";
            Assert.Equal("2016 – 2018", series.CardSubtitle);
            series.EndDate = new DateTimeOffset(2016, 6, 1, 0, 0, 0, TimeSpan.Zero);
            Assert.Equal("2016", series.CardSubtitle);
            series.EndDate = null;
            series.Status = null;
            Assert.Equal("2016", series.CardSubtitle);
            series.ProductionYear = null;
            Assert.Equal("", series.CardSubtitle);
            Assert.Contains("EndDate", EmbyFields.Browse);
            Assert.Contains("Status", EmbyFields.Browse);
        });

        Test("条目：文件夹封面读顶层 PrimaryImageTag，普通条目的 ImageTags 优先", () =>
        {
            // 实测 4.10.1.0：Folder 条目的 ImageTags 是空的，服务器只把封面标记放在顶层字段；
            // 没有这一条，混合内容库的电视剧/电影文件夹卡片永远是灰的。
            var folder = System.Text.Json.JsonSerializer.Deserialize<EmbyItem>(
                """{"Id":"folder","Type":"Folder","Name":"电视剧","PrimaryImageTag":"folder-tag","PrimaryImageItemId":"child","ImageTags":{}}""",
                EmbyHttp.Json)!;
            Assert.Equal("folder-tag", folder.PrimaryImageTag);
            Assert.Equal("child", EmbyImageStore.ImageItemId(folder, EmbyImageStore.Primary));
            Assert.Equal("folder", EmbyImageStore.ImageItemId(folder, EmbyImageStore.Thumb));

            var movie = System.Text.Json.JsonSerializer.Deserialize<EmbyItem>(
                """{"Id":"movie","Type":"Movie","PrimaryImageTag":"legacy","ImageTags":{"Primary":"dictionary"}}""",
                EmbyHttp.Json)!;
            Assert.Equal("dictionary", movie.PrimaryImageTag);
            Assert.Equal("movie", EmbyImageStore.ImageItemId(movie, EmbyImageStore.Primary));

            var roundTrip = System.Text.Json.JsonSerializer.Deserialize<EmbyItem>(
                System.Text.Json.JsonSerializer.Serialize(new EmbyItem
                {
                    Id = "folder",
                    Type = EmbyItemType.Folder,
                    PrimaryImageTag = "fixture",
                    PrimaryImageItemId = "child"
                }), EmbyHttp.Json)!;
            Assert.Equal("fixture", roundTrip.PrimaryImageTag);
            Assert.Equal("child", EmbyImageStore.ImageItemId(roundTrip, EmbyImageStore.Primary));
        });

        Test("条目：章节读出 Emby 的 MarkerType，跳过区间只认这些标记", () =>
        {
            var item = System.Text.Json.JsonSerializer.Deserialize<EmbyItem>(
                """
                {"Chapters":[
                    {"StartPositionTicks":0,"Name":"片头","MarkerType":"Chapter"},
                    {"StartPositionTicks":50000000,"MarkerType":"IntroStart"},
                    {"StartPositionTicks":950000000,"MarkerType":"IntroEnd"},
                    {"StartPositionTicks":13800000000,"MarkerType":"CreditsStart"}
                ]}
                """,
                EmbyHttp.Json)!;

            Assert.Equal(SkipSectionPlanner.IntroStartMarker, item.Chapters[1].MarkerType);
            Assert.Equal(95, item.Chapters[2].StartSeconds);
            Assert.Equal(SkipSectionPlanner.CreditsStartMarker, item.Chapters[3].MarkerType);

            var sections = SkipSectionPlanner.Resolve(item.Chapters, 1500);
            Assert.Equal(2, sections.Count);
            Assert.Equal((5d, 95d), (sections[0].Start, sections[0].End));
            Assert.Equal((1380d, 1500d), (sections[1].Start, sections[1].End));
        });

        Test("条目：Jellyfin 媒体段只把片头片尾折成跳过区间", () =>
        {
            // Jellyfin 10.10 起用 MediaSegments 发布片头片尾，章节表里没有类型可认（ChapterInfo 没有
            // MarkerType）。Recap/Preview/Commercial 都不该变成一颗「跳过」按钮。
            var result = System.Text.Json.JsonSerializer.Deserialize<MediaSegmentsResult>(
                """
                {"Items":[
                    {"Type":"Recap","StartTicks":0,"EndTicks":30000000},
                    {"Type":"Intro","StartTicks":50000000,"EndTicks":950000000},
                    {"Type":"Commercial","StartTicks":6000000000,"EndTicks":6100000000},
                    {"Type":"Outro","StartTicks":13800000000,"EndTicks":14900000000}
                ]}
                """,
                EmbyHttp.Json)!;

            var markers = MediaSegments.ToSkipMarkers(result);

            Assert.Equal(2, markers.Count);
            Assert.Equal((ServerSkipMarkerKind.Opening, 5d, 95d),
                (markers[0].Kind, markers[0].StartSeconds, markers[0].EndSeconds));
            Assert.Equal((ServerSkipMarkerKind.Ending, 1380d, 1490d),
                (markers[1].Kind, markers[1].StartSeconds, markers[1].EndSeconds));
        });

        Test("条目：媒体段缺终点或长度非正时不产生区间", () =>
        {
            var result = System.Text.Json.JsonSerializer.Deserialize<MediaSegmentsResult>(
                """
                {"Items":[
                    {"Type":"Intro","StartTicks":50000000,"EndTicks":50000000},
                    {"Type":"Outro","StartTicks":13800000000},
                    {"Type":"Intro","StartTicks":-1,"EndTicks":950000000}
                ]}
                """,
                EmbyHttp.Json)!;

            Assert.Equal(0, MediaSegments.ToSkipMarkers(result).Count);
        });

        Test("条目：单集标题带上剧名与集号", () =>
        {
            var episode = new EmbyItem
            {
                Name = "旅途的终点",
                Type = EmbyItemType.Episode,
                SeriesName = "葬送的芙莉莲",
                ParentIndexNumber = 1,
                IndexNumber = 2
            };

            Assert.Equal("S01E02", episode.EpisodeCode);
            Assert.Equal("葬送的芙莉莲 S01E02 旅途的终点", episode.ToPlaybackTitle());
            // 播放页左上角主标题**带**剧名前缀（用户令 2026-09-28 晚「标题前面加上剧名」；09-27 那版「不带剧名
            // 前缀、只留 SxxExx 集名」被这条令翻案，两处现在是同一条字符串）。
            Assert.Equal("葬送的芙莉莲 S01E02 旅途的终点", episode.ToPlaybackHeadline());
        });

        Test("条目：电影标题就是片名", () =>
        {
            var movie = new EmbyItem { Name = "你的名字", Type = EmbyItemType.Movie, ProductionYear = 2016 };
            Assert.Equal("你的名字", movie.ToPlaybackTitle());
            Assert.Equal("你的名字", movie.ToPlaybackHeadline());
            Assert.Equal("2016", movie.CardSubtitle);
        });

        Test("文件信息行：文件大小 · 分辨率 · 视频编码 · 音频格式 · 组名", () =>
        {
            var source = new MediaSource
            {
                Path = @"\\NAS\media\再见菈菈\Season 1\再见菈菈 S01E12 1080p.AAC-Studio GreenTea.mp4",
                Size = 9_010_000_000L,
                DefaultAudioStreamIndex = 2,
                MediaStreams =
                {
                    new MediaStream { Index = 1, Type = "Video", Codec = "hevc", Width = 1920, Height = 1080 },
                    new MediaStream { Index = 2, Type = "Audio", Codec = "aac" }
                }
            };

            // 文件大小、主视频轨的高度档、视频编码大写、主音轨（默认轨）编码大写、文件名尾部的组名，
            // 用 " · " 拼起来，播放页体积的数值与单位连写。
            Assert.Equal("8.4GB  ·  1080p  ·  HEVC  ·  AAC  ·  Studio GreenTea", PlaybackTitles.Subline(source));
            Assert.Equal("599.1MB", PlaybackTitles.Subline(new MediaSource { Size = 628_201_882L }));
        });

        Test("电影文件信息：组名按字段独立展示，剧集及详情保持完整信息", () =>
        {
            var source = new MediaSource
            {
                Path = @"D:\media\Movie.2160p.x265-Studio · GreenTea.mkv",
                Size = 9_010_000_000L,
                MediaStreams =
                {
                    new MediaStream { Type = "Video", Codec = "hevc", Height = 2160 },
                    new MediaStream { Type = "Audio", Codec = "aac" }
                }
            };
            const string info = "8.4GB  ·  4K  ·  x265  ·  AAC";
            const string group = "Studio · GreenTea";
            Assert.Equal(info, PlaybackTitles.DisplaySubline(source, movie: true));
            Assert.Equal(group, PlaybackTitles.Group(source, movie: true));
            Assert.Equal(info + "  ·  " + group, PlaybackTitles.DisplaySubline(source, movie: false));
            Assert.Equal("", PlaybackTitles.Group(source, movie: false));
            Assert.Equal(info + "  ·  " + group, PlaybackTitles.Subline(source));
            Assert.Equal(source.ToFileInfoLabel(compactSize: true), PlaybackTitles.Subline(source));

            // 组名中也可出现文件信息分隔符，拆分只跳过组名字段，不裁剪拼好的文字。
            source.Path = @"D:\media\Movie-Studio  ·  GreenTea.mkv";
            Assert.Equal("8.4GB  ·  4K  ·  HEVC  ·  AAC", PlaybackTitles.DisplaySubline(source, movie: true));
            Assert.Equal("Studio  ·  GreenTea", PlaybackTitles.Group(source, movie: true));
        });

        Test("电影文件信息：无组名与仅组名分别收起空块，换源不保留旧值", () =>
        {
            foreach (var path in new string?[] { null, "", @"D:\media\Movie.mkv", @"D:\media\Movie- .mkv" })
            {
                var source = new MediaSource { Path = path, Size = 628_201_882L };
                Assert.Equal("599.1MB", PlaybackTitles.DisplaySubline(source, movie: true));
                Assert.Equal("", PlaybackTitles.Group(source, movie: true));
            }
            var groupOnly = new MediaSource { Path = @"D:\media\Movie-组名.mkv" };
            Assert.Equal("", PlaybackTitles.DisplaySubline(groupOnly, movie: true));
            Assert.Equal("组名", PlaybackTitles.Group(groupOnly, movie: true));
            Assert.Equal("组名", PlaybackTitles.DisplaySubline(groupOnly, movie: false));
            groupOnly.Path = @"D:\media\Movie-另一组.mkv";
            Assert.Equal("另一组", PlaybackTitles.Group(groupOnly, movie: true));
            groupOnly.Path = @"D:\media\Movie.mkv";
            Assert.Equal("", PlaybackTitles.Group(groupOnly, movie: true));
            Assert.Equal("", PlaybackTitles.DisplaySubline(null, movie: true));
            Assert.Equal("", PlaybackTitles.Group(null, movie: true));
            Assert.Equal("", PlaybackTitles.DisplaySubline(null, movie: false));
            Assert.Equal("", PlaybackTitles.Group(null, movie: false));
        });

        Test("文件信息行：名字里写明 x264/x265 时用那个写法", () =>
        {
            // 文件名写了 x265：HEVC 那一格改读 x265（用户令 2026-10-23）。
            var pathSaysX265 = new MediaSource
            {
                Path = @"D:\media\Show.S01E01.2160p.x265-GRP.mkv",
                MediaStreams = { new MediaStream { Type = "Video", Codec = "hevc", Height = 2160 } }
            };
            Assert.Equal("4K  ·  x265  ·  GRP", PlaybackTitles.Subline(pathSaysX265));

            // 媒体源名字里写的是 x264 也算；大小写不敏感。
            var nameSaysX264 = new MediaSource
            {
                Name = "1080p X264",
                MediaStreams = { new MediaStream { Type = "Video", Codec = "h264", Height = 1080 } }
            };
            Assert.Equal("1080p  ·  x264", PlaybackTitles.Subline(nameSaysX264));

            // 只写 H265 不算 —— 那是编码名，不是 Writing library 的 x265。
            var h265Name = new MediaSource
            {
                Name = "2160p H265",
                MediaStreams = { new MediaStream { Type = "Video", Codec = "hevc", Height = 2160 } }
            };
            Assert.Equal("4K  ·  HEVC", PlaybackTitles.Subline(h265Name));

            // 名字与编码对不上时以编码为准：x264 的名字不该把一份 HEVC 的片子写成 x264。
            var mismatch = new MediaSource
            {
                Name = "x264",
                MediaStreams = { new MediaStream { Type = "Video", Codec = "hevc" } }
            };
            Assert.Equal("HEVC", PlaybackTitles.Subline(mismatch));

            // 记号要独立成词：x2650 不是 x265。
            var glued = new MediaSource
            {
                Name = "x2650",
                MediaStreams = { new MediaStream { Type = "Video", Codec = "hevc" } }
            };
            Assert.Equal("HEVC", PlaybackTitles.Subline(glued));
            glued.Name = "版x265";
            Assert.Equal("HEVC", PlaybackTitles.Subline(glued));
            glued.Name = "x2650 [X265]";
            Assert.Equal("x265", PlaybackTitles.Subline(glued));
            Assert.False(MediaCodec.Mentions(glued.Name, ""));

            // 别的编码不因为名字里有 x265 就被改写。
            var av1 = new MediaSource
            {
                Name = "x265",
                MediaStreams = { new MediaStream { Type = "Video", Codec = "av1" } }
            };
            Assert.Equal("AV1", PlaybackTitles.Subline(av1));
        });

        Test("文件信息行：缺项跳过、空源给空串", () =>
        {
            // 没有大小、没有组名（文件名里没有 -）：只剩分辨率 · 视频编码 · 音频格式。
            var noGroup = new MediaSource
            {
                Path = @"D:\media\Show.S01E01.1080p.mkv",
                MediaStreams =
                {
                    new MediaStream { Index = 1, Type = "Video", Codec = "h264", Width = 1920, Height = 1080 },
                    new MediaStream { Index = 2, Type = "Audio", Codec = "ac3" }
                }
            };
            Assert.Equal("1080p  ·  H264  ·  AC3", PlaybackTitles.Subline(noGroup));

            // 没有服务器点名的默认音轨号：退到第一条音轨。分辨率写的是档位（2160 读作 4K）。
            var firstAudio = new MediaSource
            {
                Path = @"D:\media\Movie-GRP.mkv",
                MediaStreams =
                {
                    new MediaStream { Index = 1, Type = "Video", Codec = "av1", Width = 3840, Height = 2160 },
                    new MediaStream { Index = 3, Type = "Audio", Codec = "flac" }
                }
            };
            Assert.Equal("4K  ·  AV1  ·  FLAC  ·  GRP", PlaybackTitles.Subline(firstAudio));

            // 只有视频、没有音轨也没有组名；视频轨连高度都没给 —— 分辨率整项跳过。
            var videoOnly = new MediaSource
            {
                Path = @"D:\media\clip.mp4",
                MediaStreams = { new MediaStream { Index = 1, Type = "Video", Codec = "vp9" } }
            };
            Assert.Equal("VP9", PlaybackTitles.Subline(videoOnly));

            // 空源＝空串（集成模式那一行 SubtitleVisibility 会收起）。
            Assert.Equal("", PlaybackTitles.Subline(null));
        });

        Test("文件信息行：HDR/DV 角标跟在视频编码后面，两者都有时 HDR 在前", () =>
        {
            static MediaSource Video(string? range, string? rangeType, string? profile = null) => new()
            {
                MediaStreams =
                {
                    new MediaStream
                    {
                        Index = 1, Type = "Video", Codec = "hevc", Width = 3840, Height = 2160,
                        VideoRange = range, VideoRangeType = rangeType, Profile = profile
                    }
                }
            };

            // HDR 这一格涵盖 HDR10、HDR10+、HLG（用户令 2026-10-25「包括 HDR10+、HDR10、HLG」）：
            // 屏上要的是「这片子是 HDR 的」，不是服务器那套枚举名。
            Assert.Equal("4K  ·  HEVC  ·  HDR", PlaybackTitles.Subline(Video("HDR", "HDR10")));
            Assert.Equal("4K  ·  HEVC  ·  HDR", PlaybackTitles.Subline(Video("HDR", "HDR10Plus")));
            Assert.Equal("4K  ·  HEVC  ·  HDR", PlaybackTitles.Subline(Video("HDR10+", null)));
            Assert.Equal("4K  ·  HEVC  ·  HDR", PlaybackTitles.Subline(Video("HLG", "HLG")));
            // 老服务器只有粗档位、连细分档位都没有：一个 HDR 照样写。
            Assert.Equal("4K  ·  HEVC  ·  HDR", PlaybackTitles.Subline(Video("HDR", null)));

            // DV 单飞（profile 5 那种，底子是 SDR）只写 DV —— 不能因为 IsHdr 也认 DOVI 就多写一个 HDR。
            Assert.Equal("4K  ·  HEVC  ·  DV", PlaybackTitles.Subline(Video("DOVI", "DOVI")));
            // Emby 4.10 的写法没有空格；Jellyfin 有时只在细分档位里写 DV。
            Assert.Equal("4K  ·  HEVC  ·  DV", PlaybackTitles.Subline(Video("DolbyVision", null)));
            Assert.Equal("4K  ·  HEVC  ·  DV", PlaybackTitles.Subline(Video("SDR", "DOVIWithSDR")));

            // 两者都有：HDR 在前、DV 在后，写成一个「HDR/DV」。
            Assert.Equal("4K  ·  HEVC  ·  HDR/DV", PlaybackTitles.Subline(Video("DOVI", "DOVIWithHDR10")));

            // Plex 那套写法（videoRange=HDR 粗档位 + videoDynamicRangeType="DV HDR10"）同样读成 HDR/DV。
            Assert.Equal("4K  ·  HEVC  ·  HDR/DV", PlaybackTitles.Subline(Video("HDR", "DV HDR10")));
            Assert.Equal("4K  ·  HEVC", PlaybackTitles.Subline(Video("DVDRip", "版DV")));
            Assert.Equal("4K  ·  HEVC  ·  DV", PlaybackTitles.Subline(Video("DVDRip", "[dV]")));

            // 只有编码档位写着 dvhe.05.06 时也认得出 DV（老服务器不给档位字段）。
            Assert.Equal("4K  ·  HEVC  ·  DV", PlaybackTitles.Subline(Video(null, null, "dvhe.05.06")));

            // SDR 一个字都不多写。
            Assert.Equal("4K  ·  HEVC", PlaybackTitles.Subline(Video("SDR", "SDR")));

            // 位置：视频编码之后、音频格式之前（用户令 2026-10-25）。
            var placed = Video("HDR", "HDR10");
            placed.Path = @"D:\media\Show.S01E01.2160p-GRP.mkv";
            placed.MediaStreams.Add(new MediaStream { Index = 2, Type = "Audio", Codec = "flac" });
            Assert.Equal("4K  ·  HEVC  ·  HDR  ·  FLAC  ·  GRP", PlaybackTitles.Subline(placed));

            // 字段名照服务器那份 JSON 认一遍（Emby / Jellyfin 的流对象里就叫 VideoRangeType）——
            // 名字对不上时上面几条对象级断言照样绿，屏上却一个字都不会多。
            var json = """
                {"Id":"s1","MediaStreams":[{"Type":"Video","Codec":"hevc","Width":3840,"Height":2160,
                 "VideoRange":"DOVI","VideoRangeType":"DOVIWithHDR10","Profile":"Main 10"}]}
                """;
            var parsed = System.Text.Json.JsonSerializer.Deserialize<MediaSource>(json, EmbyHttp.Json)!;
            Assert.Equal("HDR/DV", parsed.PrimaryVideoStream!.DynamicRangeLabel);
        });

        Test("分辨率档位：宽银幕裁切按宽度读，不因高度掉档", () =>
        {
            static string Label(int? width, int? height) =>
                new MediaStream { Type = "Video", Width = width, Height = height }.ResolutionLabel;

            // 用户 2026-11-08 报的那一份：《摩加迪沙》1920×804（2.39:1 裁掉黑边），「视频：」那行
            // 原先把 804 读成 720p。宽度说是 1080p，档位就该是 1080p。
            Assert.Equal("1080p", Label(1920, 804));
            // 同族：720p 与 4K 的宽银幕，以及 DCI 4K 的 4096×1716。
            Assert.Equal("720p", Label(1280, 536));
            Assert.Equal("4K", Label(3840, 1600));
            Assert.Equal("4K", Label(4096, 1716));
            // 反方向：4:3 的 1440×1080 宽度只够 720p 那档，档位由高度说。
            Assert.Equal("1080p", Label(1440, 1080));
            // 竖屏视频按短边算，别拿 1920 的高度读成 4K。
            Assert.Equal("1080p", Label(1080, 1920));
            // 32:9 条幅不拿宽度提档：5120×1440 是 1440p，不是 4K。
            Assert.Equal("1440p", Label(5120, 1440));
            // 标准档位与旧读数一致。
            Assert.Equal("4K", Label(3840, 2160));
            Assert.Equal("1080p", Label(1920, 1080));
            Assert.Equal("720p", Label(1280, 720));
            Assert.Equal("576p", Label(720, 576));
            Assert.Equal("480p", Label(720, 480));
            // 认不出的高度照写像素数；只有一边时用那一边，两边都没有就是空串。
            Assert.Equal("404p", Label(720, 404));
            Assert.Equal("1080p", Label(null, 1080));
            Assert.Equal("1080p", Label(1920, null));
            Assert.Equal("", Label(null, null));
            Assert.Equal("", Label(0, 0));

            // 详情页「视频：」与播放页第二行共用 ToFileInfoLabel；同一份文件也走一遍完整读数。
            var source = new MediaSource
            {
                Path = @"\\NAS\media\电影\摩加迪沙 (2021)\摩加迪沙.Escape from Mogadishu.2021.BluRay.1080p.x264.DTS-WiKi.mkv",
                Size = 12_348_030_976,
                MediaStreams =
                {
                    new MediaStream { Index = 1, Type = "Video", Codec = "h264", Width = 1920, Height = 804 },
                    new MediaStream { Index = 2, Type = "Audio", Codec = "dts" }
                }
            };
            Assert.Equal("11.5GB  ·  1080p  ·  x264  ·  DTS  ·  WiKi", PlaybackTitles.Subline(source));
            // 进度条中间、版本菜单右列与播放信息浮层读的是 ToQualityLabel，同一份文件同一个档位。
            Assert.Equal("1080p  ·  H264  ·  11.5 GB", source.ToQualityLabel());
            // 媒体库列表的「分辨率」列与这两行同一口径（Cell 是表格视图那一格）。
            Assert.Equal("1080p", LibraryCardText.Cell(new EmbyItem { MediaSources = [source] }, LibraryField.Resolution));
        });

        Test("杜比视界：Emby 4.10 的 DolbyVision 也进 HDR 管线，媒体信息照抄服务器原文", () =>
        {
            static MediaStream Video(string? range, string? rangeType = null, string? extended = null, string? profile = null) => new()
            {
                Index = 1,
                Type = "Video",
                Codec = "hevc",
                Profile = profile,
                VideoRange = range,
                VideoRangeType = rangeType,
                ExtendedVideoType = extended
            };

            // 实测 4.10.1 服务器对 Profile 5 的一部片就这么发：粗档位写 DolbyVision（无空格），
            // VideoRangeType 是空的，扩展枚举另写一份 DolbyVision。
            var dv = Video("DolbyVision", extended: "DolbyVision");
            Assert.True(dv.IsDolbyVision);
            Assert.True(dv.IsHdr, "DV 片源必须进 HDR 管线，否则「HDR 处理」下发不到目标空间");
            Assert.Equal("DV", dv.DynamicRangeLabel);
            Assert.Equal("DolbyVision", dv.RangeDisplay);

            // 只有扩展枚举写着 DV、粗档位为空时也认。
            var extendedOnly = Video(null, extended: "DolbyVision");
            Assert.True(extendedOnly.IsHdr);
            Assert.Equal("DolbyVision", extendedOnly.RangeDisplay);

            // Jellyfin 那种「粗档位 SDR、细分档位 DOVIWithSDR」：认得出，显示细分档位而不是 SDR。
            var sdrRange = Video("SDR", "DOVIWithSDR");
            Assert.True(sdrRange.IsHdr);
            Assert.Equal("DOVIWithSDR", sdrRange.RangeDisplay);

            // 粗档位 HDR、细分档位才写 DV：媒体信息不能把 DV 藏成 HDR。
            Assert.Equal("DOVI", Video("HDR", "DOVI").RangeDisplay);

            // 只有编码档位写着 dvhe.05.06 时也认，显示服务器给的档位字面量。
            var profileOnly = Video(null, profile: "dvhe.05.06");
            Assert.True(profileOnly.IsHdr);
            Assert.Equal("dvhe.05.06", profileOnly.RangeDisplay);

            // 粗档位写 HDR、档位字段都没写 DV，只有编码档位前缀是 dvhe…：DV 不能被粗档位藏掉。
            Assert.Equal("dvhe.05.06", Video("HDR", profile: "dvhe.05.06").RangeDisplay);

            // SDR 与未知：不进 HDR 管线，也不占媒体信息那一行。
            var sdr = Video("SDR", "SDR");
            Assert.False(sdr.IsHdr);
            Assert.Equal("", sdr.RangeDisplay);
            Assert.Equal("", Video(null).RangeDisplay);

            // 字段名照 Emby 的 JSON 认一遍：ExtendedVideoType 是服务器实际发的键。
            var json = """
                {"Id":"s1","MediaStreams":[{"Type":"Video","Codec":"hevc","Width":3840,"Height":2160,
                 "VideoRange":"DolbyVision","ExtendedVideoType":"DolbyVision","Profile":"Main 10"}]}
                """;
            var parsed = System.Text.Json.JsonSerializer.Deserialize<MediaSource>(json, EmbyHttp.Json)!;
            var video = parsed.PrimaryVideoStream!;
            Assert.True(video.IsHdr);
            Assert.Equal("DolbyVision", video.RangeDisplay);
        });

        Test("条目：续播判定要排除刚开头和快结束", () =>
        {
            var item = new EmbyItem { RunTimeTicks = 72_000_000_000 };

            item.UserData = new EmbyUserData { PlaybackPositionTicks = 36_000_000_000 };
            Assert.True(item.HasResumePosition, "看到一半应提示续播");

            item.UserData = new EmbyUserData { PlaybackPositionTicks = 0 };
            Assert.False(item.HasResumePosition, "没看过不该提示续播");

            item.UserData = new EmbyUserData { PlaybackPositionTicks = 71_900_000_000 };
            Assert.False(item.HasResumePosition, "只剩几秒时提示续播毫无意义");
        });

        Test("条目：进度优先用服务器给的百分比", () =>
        {
            var item = new EmbyItem
            {
                RunTimeTicks = 72_000_000_000,
                UserData = new EmbyUserData { PlaybackPositionTicks = 1, PlayedPercentage = 42 }
            };

            Assert.Equal(0.42, item.ProgressFraction);
        });

        Test("条目：媒体库和演职人员没有已观看/收藏这回事", () =>
        {
            // 「主页的媒体库不要收藏和已观看」：卡片上那两个按钮按这个走。
            Assert.False(new EmbyItem { Type = EmbyItemType.CollectionFolder }.TracksUserState, "媒体库是架子不是条目");
            Assert.False(new EmbyItem { Type = EmbyItemType.Person }.TracksUserState, "人名标不了已观看");

            Assert.True(new EmbyItem { Type = EmbyItemType.Movie }.TracksUserState);
            Assert.True(new EmbyItem { Type = EmbyItemType.Series }.TracksUserState);
            Assert.True(new EmbyItem { Type = EmbyItemType.Folder }.TracksUserState, "普通文件夹会汇总下面的观看状态");
            Assert.True(new EmbyItem { Type = EmbyItemType.BoxSet }.TracksUserState);

            // 服务器给了个没见过的类型，也不能替它把按钮藏掉。
            Assert.True(new EmbyItem { Type = "MusicAlbum" }.TracksUserState);
            Assert.True(new EmbyItem().TracksUserState, "类型缺失时按能标记算");

            // 大小写照 Emby 的容忍度来，和 IsPlayable 一致。
            Assert.False(EmbyItemType.TracksUserState("collectionfolder"));
        });

        Test("条目：音乐那几类一律屏蔽", () =>
        {
            // 需求 3「屏蔽媒体库里音乐的内容」：这个应用没有音乐界面 —— 没有专辑墙、没有曲目表、没有播放队列
            // —— 所以这几类连卡片都不摆，而不是摆出来点了没反应。
            Assert.True(EmbyItemType.IsMusic(EmbyItemType.Audio));
            Assert.True(EmbyItemType.IsMusic(EmbyItemType.MusicAlbum));
            Assert.True(EmbyItemType.IsMusic(EmbyItemType.MusicArtist));
            Assert.True(EmbyItemType.IsMusic(EmbyItemType.MusicVideo), "音乐视频放得出来，但它算音乐");

            Assert.False(EmbyItemType.IsMusic(EmbyItemType.Movie));
            Assert.False(EmbyItemType.IsMusic(EmbyItemType.Episode));
            Assert.False(EmbyItemType.IsMusic(null), "类型缺失的条目不当音乐屏蔽");

            // 大小写照 Emby 的容忍度来，和 IsPlayable 一致。
            Assert.True(EmbyItemType.IsMusic("musicalbum"));
        });

        Test("条目：音乐库整座挡在导航栏外", () =>
        {
            // 同一条需求的另一半：按 CollectionType 把整座库挡住，而不是等它的内容一条条被过滤 —— 一座过滤干净
            // 的音乐库就是导航栏里一个点开永远空着的条目。
            Assert.True(EmbyItemType.IsMusicLibrary("music"));
            Assert.True(EmbyItemType.IsMusicLibrary("MusicVideos"), "大小写照 Emby 的容忍度来");

            Assert.False(EmbyItemType.IsMusicLibrary("movies"));
            Assert.False(EmbyItemType.IsMusicLibrary("tvshows"));
            Assert.False(EmbyItemType.IsMusicLibrary(null), "没说自己是什么库的照常显示");
        });

        Test("片源：质量标签", () =>
        {
            var source = new MediaSource
            {
                Container = "mkv",
                Size = 9_006_744_000,
                MediaStreams = [new MediaStream { Index = 0, Type = "Video", Codec = "hevc", Height = 2160 }]
            };

            var label = source.ToQualityLabel();
            Assert.Contains("4K", label);
            Assert.Contains("HEVC", label);
            Assert.Contains("MKV", label);
            Assert.Contains("GB", label);
        });

        Test("轨道标签：服务器没给描述时自己拼一个", () =>
        {
            var stream = new MediaStream
            {
                Index = 2,
                Type = "Audio",
                DisplayLanguage = "日语",
                Codec = "eac3",
                ChannelLayout = "5.1"
            };

            var label = stream.ToDisplayLabel();
            Assert.Contains("日语", label);
            // 编码名与播放中那几行读数同一份（MediaCodec）：eac3 在这里也写 E-AC3，不再是 EAC3。
            Assert.Contains("E-AC3", label);
            Assert.Contains("5.1", label);

            var forcedExternal = new MediaStream { Index = 3, Type = "Subtitle", DisplayTitle = "中文", IsForced = true, IsExternal = true };
            Assert.Equal("中文（强制）（外挂）", forcedExternal.ToDisplayLabel());
        });

        // 飞牛的内封字幕流只发机器读数：language=chi、title=Simplified、codec_name=subrip。照抄出来是
        // 「chi · Simplified · SUBRIP」，2026-11-08 用户报「飞牛的字幕识别有问题吧」就是这三张下拉截图。
        Test("轨道标签：飞牛的机器读数换成人话，重复的标题不写两遍", () =>
        {
            string Label(string? language, string? title, string codec = "subrip") => new MediaStream
            {
                Index = 2,
                Type = "Subtitle",
                Language = language,
                Title = title,
                Codec = codec
            }.ToDisplayLabel();

            Assert.Equal("中文 · SRT", Label("chi", ""));
            Assert.Equal("中文 · 简体 · SRT", Label("chi", "Simplified"));
            Assert.Equal("中文 · 繁体 · SRT", Label("chi", "Traditional"));
            Assert.Equal("中文 · 繁体 1 · SRT", Label("chi", "Traditional 1"), "序号是分开两条同语言轨用的，留着");
            Assert.Equal("中文 · 简体、普通话 · SRT", Label("chi", "Simplified, Mandarin Chinese"));
            Assert.Equal("中文 · 繁体、粤语 · SRT", Label("chi", "Traditional, Yue Chinese"));
            // 标题只是把语言又说了一遍（bul + Bulgarian）时不写两遍；没登记的码仍原样留着。
            Assert.Equal("保加利亚语 · SRT", Label("bul", "Bulgarian"));
            Assert.Equal("阿拉伯语 · SRT", Label("ara", ""));
            Assert.Equal("qqq · SRT", Label("qqq", ""));
            // 认不出的标题整段照抄，不会变成半中半英的一句；编码名也照旧给得出来。
            Assert.Equal("中文 · Signs & Songs (Traditional) · SRT", Label("chi", "Signs & Songs (Traditional)"));
            Assert.Equal("中文 · PGS", Label("chi", "", "hdmv_pgs_subtitle"));
        });
    }

    // ---- 编辑元数据 -------------------------------------------------------------

    /// <summary>
    /// One item as the server sends it. Deliberately more than the form can edit: <c>People</c> and
    /// <c>Studios</c> are here precisely so a test can prove they survive a save, which is the whole
    /// reason the edit is applied to the server's own JSON rather than to a rebuilt object.
    /// </summary>
    private static JsonObject Movie() => JsonNode.Parse("""
        {
          "Name": "你的名字",
          "OriginalTitle": "君の名は。",
          "Id": "1f4a",
          "Overview": "两个陌生人交换了身体。",
          "OfficialRating": "PG",
          "CommunityRating": 8.4,
          "CriticRating": 79,
          "ProductionYear": 2016,
          "PremiereDate": "2016-08-26T16:00:00.0000000Z",
          "Genres": ["动画", "爱情"],
          "Tags": ["新海诚"],
          "Studios": [{ "Name": "CoMix Wave Films", "Id": "9" }],
          "People": [{ "Name": "神木隆之介", "Type": "Actor" }],
          "RunTimeTicks": 63960000000
        }
        """)!.AsObject();

    private static void RegisterMetadataEdit()
    {
        Test("编辑元数据：读出表单的初始值", () =>
        {
            var form = ItemMetadataEdit.Read(Movie());

            Assert.Equal("你的名字", form.Name);
            Assert.Equal("君の名は。", form.OriginalTitle);
            Assert.Equal("", form.SortName, "没设过排序名称就该是空的，而不是算出来的那个");
            Assert.Equal("8.4", form.CommunityRating);
            Assert.Equal("79", form.CriticRating);
            Assert.Equal("2016", form.ProductionYear);
            Assert.Equal("2016-08-26", form.PremiereDate);
            Assert.Equal("动画、爱情", form.Genres);
            Assert.Equal("新海诚", form.Tags);
            Assert.Null(form.Problem);
        });

        Test("编辑元数据：只看不改就没有要发的东西", () =>
        {
            // 打开对话框、看一眼、保存。表单里每个数字都是从服务器的 JSON 里原样读出来的字符串，
            // 所以 8.4 不能变成 8.40，日期不能把服务器的时间部分抹掉——否则每次保存都算改过。
            var item = Movie();
            Assert.False(ItemMetadataEdit.Read(item).ApplyTo(item), "没动过的表单不该报告改动");
            Assert.Equal("2016-08-26T16:00:00.0000000Z", item["PremiereDate"]!.ToString(), "日期的时间部分要留着");
        });

        Test("编辑元数据：表单没碰过的字段要原样送回去", () =>
        {
            var item = Movie();
            var form = ItemMetadataEdit.Read(item) with { Name = "你的名字（重制）" };

            Assert.True(form.ApplyTo(item));
            Assert.Equal("你的名字（重制）", item["Name"]!.ToString());

            // Emby 的更新接口拿整个条目当权威，路上丢掉的字段就是用户刚刚抹掉的字段。
            Assert.Equal("神木隆之介", item["People"]![0]!["Name"]!.ToString(), "演员表得活着");
            Assert.Equal("CoMix Wave Films", item["Studios"]![0]!["Name"]!.ToString(), "制作公司得活着");
            Assert.Equal("1f4a", item["Id"]!.ToString());
        });

        Test("编辑元数据：清空的框写 null 而不是空串", () =>
        {
            // 对 Emby 来说 null 是「没有值」，"" 是「值恰好是空的」——一个空的排序名称
            // 会把条目排到整台服务器的最前面。
            var item = Movie();
            var form = ItemMetadataEdit.Read(item) with { OriginalTitle = "  ", Overview = "" };

            Assert.True(form.ApplyTo(item));
            Assert.True(item["OriginalTitle"] is null, "原始标题该是 JSON null");
            Assert.True(item["Overview"] is null, "简介该是 JSON null");

            // 再来一次不该又算改动：缺字段和 null 字段对绑定器是一回事。
            Assert.False(ItemMetadataEdit.Read(item).ApplyTo(item), "已经清空过的字段不该再报告改动");
        });

        Test("编辑元数据：排序名称写进 ForcedSortName", () =>
        {
            var item = Movie();
            Assert.True((ItemMetadataEdit.Read(item) with { SortName = "君の名は" }).ApplyTo(item));

            Assert.Equal("君の名は", item["ForcedSortName"]!.ToString());
            Assert.True(item["SortName"] is null, "算出来的 SortName 不是我们该写的那个");
        });

        Test("编辑元数据：日期只在天数真的动了以后才重写", () =>
        {
            var item = Movie();

            // 同一天，只是没有时间部分：服务器的 16:00 有人是故意设的。
            Assert.False((ItemMetadataEdit.Read(item) with { PremiereDate = "2016/8/26" }).ApplyTo(item), "同一天不该重写");
            Assert.Equal("2016-08-26T16:00:00.0000000Z", item["PremiereDate"]!.ToString());

            Assert.True((ItemMetadataEdit.Read(item) with { PremiereDate = "2016年12月2日" }).ApplyTo(item));
            Assert.Contains("2016-12-02", item["PremiereDate"]!.ToString());
        });

        Test("编辑元数据：列表按各种分隔符拆开并去重", () =>
        {
            var item = Movie();
            var form = ItemMetadataEdit.Read(item) with { Genres = "动画,爱情；剧情、动画 , 奇幻" };

            Assert.True(form.ApplyTo(item));
            Assert.Equal("动画、爱情、剧情、奇幻", ItemMetadataEdit.Read(item).Genres, "重复的类型不该是编辑器能造出来的东西");
            Assert.Equal(4, item["Genres"]!.AsArray().Count);
        });

        Test("编辑元数据：填错了要说清楚哪里错，并且拒绝保存", () =>
        {
            var form = ItemMetadataEdit.Read(Movie());

            Assert.Equal("名称不能为空", (form with { Name = "  " }).Problem);
            Assert.Equal("公众评分要填 0 到 10 之间的数字", (form with { CommunityRating = "12" }).Problem);
            Assert.Equal("影评指数要填 0 到 100 之间的数字", (form with { CriticRating = "很好" }).Problem);
            Assert.Equal("发行年份要填 1800 到 2200 之间的整数", (form with { ProductionYear = "20166" }).Problem);
            Assert.Equal("集号要填非负整数", (form with { IndexNumber = "-1" }).Problem);
            Assert.Equal("发行日期要填成 2024-05-01 这样的年-月-日", (form with { PremiereDate = "去年夏天" }).Problem);

            // 清空是合法的，只有填错才不是。
            Assert.Null((form with { CommunityRating = "", ProductionYear = "", PremiereDate = "" }).Problem);

            var item = Movie();
            Assert.Throws<InvalidOperationException>(() => (form with { Name = "" }).ApplyTo(item));
            Assert.Equal("你的名字", item["Name"]!.ToString(), "被拒的保存不该已经改了一半");
        });

        Test("编辑元数据：清掉评分和年份", () =>
        {
            var item = Movie();
            var form = ItemMetadataEdit.Read(item) with { CommunityRating = "", CriticRating = " ", ProductionYear = "" };

            Assert.True(form.ApplyTo(item));
            Assert.True(item["CommunityRating"] is null);
            Assert.True(item["CriticRating"] is null);
            Assert.True(item["ProductionYear"] is null);
        });

        Test("编辑元数据：单集能改季号和集号", () =>
        {
            var item = JsonNode.Parse("""
                { "Name": "旅途的终点", "ParentIndexNumber": 1, "IndexNumber": 2 }
                """)!.AsObject();

            var form = ItemMetadataEdit.Read(item);
            Assert.Equal("1", form.ParentIndexNumber);
            Assert.Equal("2", form.IndexNumber);

            Assert.True((form with { ParentIndexNumber = "2", IndexNumber = "13" }).ApplyTo(item));
            Assert.Equal(2, item["ParentIndexNumber"]!.GetValue<int>());
            Assert.Equal(13, item["IndexNumber"]!.GetValue<int>());
        });
    }

    /// <summary>
    /// The poster cache's size and its wipe. Both are static and take a directory precisely so they can
    /// be tested: the interesting part is not the arithmetic but which files are counted and which are
    /// deleted, and a button labelled 「清除缓存」 deserves proof that it only clears the cache.
    /// </summary>
    private static void RegisterImageCache()
    {
        Test("启动：图片缓存目录不可用仍能创建图片服务，保留原文件", () =>
        {
            using var temp = new FixtureDirectory();
            var directory = Path.Combine(temp.FullName, "images");
            File.WriteAllText(directory, "occupied");
            using var session = Session();
            var images = new EmbyImageStore(session, directory, 512);
            Assert.Equal(512L, images.MaxBytes);
            Assert.Equal("occupied", File.ReadAllText(directory));
        });

        Test("图片缓存：统计文件数与总大小", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                File.WriteAllBytes(Path.Combine(root, "a-Primary-tag-160.img"), new byte[1000]);
                File.WriteAllBytes(Path.Combine(root, "b-Thumb-tag-320.img"), new byte[24]);

                var usage = EmbyImageStore.Measure(root);
                Assert.Equal(2, usage.Files);
                Assert.Equal(1024L, usage.Bytes);
            }
        });

        Test("图片缓存：清除只删图片文件", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                File.WriteAllBytes(Path.Combine(root, "a-Primary-tag-160.img"), new byte[8]);
                File.WriteAllBytes(Path.Combine(root, "b-Backdrop-tag-640.img"), new byte[8]);
                File.WriteAllText(Path.Combine(root, "settings.json"), "{}");

                var busy = Path.Combine(root, "busy.img");
                using (File.Create(busy)) Assert.Equal(2, EmbyImageStore.Clear(root));
                Assert.True(File.Exists(busy), "正在使用的缓存不能计入已清除数量");
                Assert.Equal(1, EmbyImageStore.Clear(root));
                Assert.Equal(0, EmbyImageStore.Measure(root).Files);
                Assert.True(File.Exists(Path.Combine(root, "settings.json")), "只应删除 .img");
                Assert.True(Directory.Exists(root), "目录本身要留下");
            }
        });

        Test("图片缓存：目录不存在时算作空，清除也不报错", () =>
        {
            var missing = Path.Combine(Path.GetTempPath(), $"momoka-absent-{Guid.NewGuid():N}");

            var usage = EmbyImageStore.Measure(missing);
            Assert.Equal(0, usage.Files);
            Assert.Equal(0L, usage.Bytes);
            Assert.Equal(0, EmbyImageStore.Clear(missing));
        });

        Test("图片缓存：请求宽度按步长收敛，避免每个窗口宽度各存一份", () =>
        {
            // The step is what keeps one poster from being cached at 27 widths; these are the two ends
            // of the clamp and one width in the middle that must round up to the same step as its
            // neighbours.
            Assert.Equal(160, EmbyImageStore.RequestWidth(1));
            Assert.Equal(1280, EmbyImageStore.RequestWidth(4000));
            Assert.Equal(EmbyImageStore.RequestWidth(171), EmbyImageStore.RequestWidth(170));
        });

        RegisterImageCachePolicy();
    }

    /// <summary>
    /// 淘汰规则：**最久没看过的先走**，以及「什么时候值得去动一次时间戳」。
    /// <para>
    /// 从前这两条都是错的，而两种错法屏上都看不见：按「最早下载」删，于是天天看的那部剧的海报因为下得早会先被删掉
    /// —— 用户看见的只是「怎么又在转」；而清理只在开机跑一次，一次会话里缓存可以一路涨过预算，谁也不会注意。
    /// </para>
    /// </summary>
    private static void RegisterImageCachePolicy()
    {
        RegisterScoreSource();

        var now = new DateTime(2026, 9, 2, 12, 0, 0, DateTimeKind.Utc);

        Test("缓存上限：装机那个数还是从前写死的 400 MB", () =>
        {
            // 上限从写死在构造函数上变成了设置里的一行。默认值必须还是从前那个数，否则「从没动过这个设置的人」
            // 会在升级之后发现缓存行为变了 —— 而他什么都没改。
            Assert.Equal(400, ImageCachePolicy.DefaultMegabytes);
            Assert.Equal(400L * 1024 * 1024, ImageCachePolicy.BudgetBytes(ImageCachePolicy.DefaultMegabytes));
        });

        Test("缓存上限：手改过的数拨回范围内，0 当「按装机默认」", () =>
        {
            // 0 是「设置文件里没有这一键」——从旧版本升上来就是这一档，必须读成默认值而不是「一张都不缓存」。
            Assert.Equal(ImageCachePolicy.DefaultMegabytes, ImageCachePolicy.ClampMegabytes(0));
            Assert.Equal(ImageCachePolicy.MinMegabytes, ImageCachePolicy.ClampMegabytes(1));
            Assert.Equal(ImageCachePolicy.MinMegabytes, ImageCachePolicy.ClampMegabytes(-4000));
            Assert.Equal(ImageCachePolicy.MaxMegabytes, ImageCachePolicy.ClampMegabytes(999999));
            Assert.Equal(1500, ImageCachePolicy.ClampMegabytes(1500), "范围内的数一个字不动");
        });

        Test("缓存上限：范围两头说得通，而且换算过去不溢出", () =>
        {
            Assert.True(ImageCachePolicy.MinMegabytes < ImageCachePolicy.DefaultMegabytes);
            Assert.True(ImageCachePolicy.DefaultMegabytes < ImageCachePolicy.MaxMegabytes);

            // 一屏媒体库的海报本身就有十几兆，下限再低缓存就开始来回打转。
            Assert.True(ImageCachePolicy.MinMegabytes >= 100);

            Assert.Equal((long)ImageCachePolicy.MaxMegabytes * 1024 * 1024,
                ImageCachePolicy.BudgetBytes(ImageCachePolicy.MaxMegabytes));
            Assert.True(ImageCachePolicy.BudgetBytes(ImageCachePolicy.MaxMegabytes) > 0, "换成字节之后不许溢出");
        });

        Test("缓存上限：换个上限之后 Evict 按新的那个数删", () =>
        {
            // 这一条钉的是「调小当场生效」那半件事的算术那一头：同一批文件、同一次调用，只有预算变了。
            (string, long, DateTime)[] files =
            [
                ("a.img", 100L * 1024 * 1024, now.AddDays(-4)),
                ("b.img", 100L * 1024 * 1024, now.AddDays(-3)),
                ("c.img", 100L * 1024 * 1024, now.AddDays(-2))
            ];

            var total = 300L * 1024 * 1024;

            Assert.Equal(0, ImageCachePolicy.Evict(files, total, ImageCachePolicy.BudgetBytes(400)).Count,
                "400 MB 的预算装得下 300 MB");

            var trimmed = ImageCachePolicy.Evict(files, total, ImageCachePolicy.BudgetBytes(200));
            Assert.Equal(2, trimmed.Count, "200 MB 要削到八成也就是 160 MB，三张里得走两张");
            Assert.Equal("a.img", trimmed[0].Path, "最久没看过的先走");
        });

        Test("缓存淘汰：没超预算一张都不删", () =>
        {
            (string, long, DateTime)[] files =
            [
                ("a.img", 400, now.AddDays(-30)),
                ("b.img", 400, now)
            ];

            Assert.Equal(0, ImageCachePolicy.Evict(files, 800, 1000).Count);
            Assert.Equal(0, ImageCachePolicy.Evict(files, 1000, 1000).Count, "正好等于预算也不算超");
        });

        Test("缓存淘汰：最久没看过的先走，不是最早下载的", () =>
        {
            // 这就是那个毛病的形状：old 是上个月下的、每天都在看（时间戳被推到今天），fresh 是今天下的、看过一次
            // 就没再碰。按「最早下载」删会先删 old —— 而它正是最该留的那一张。
            (string, long, DateTime)[] files =
            [
                ("每天看的.img", 500, now.AddMinutes(-5)),
                ("下过一次就没碰的.img", 500, now.AddDays(-40)),
                ("上周看过的.img", 500, now.AddDays(-7))
            ];

            // 1500 → 预算 1000 → 削到 800，也就是要腾出 700，两张 500 就够。
            var doomed = ImageCachePolicy.Evict(files, 1500, 1000);

            Assert.Equal(2, doomed.Count);
            Assert.Equal("下过一次就没碰的.img", doomed[0].Path, "最久没看过的第一个走");
            Assert.Equal("上周看过的.img", doomed[1].Path);
        });

        Test("缓存淘汰：删到降回预算的八成就停手", () =>
        {
            var files = Enumerable.Range(0, 10)
                .Select(index => ($"{index}.img", 100L, now.AddDays(-index)))
                .ToList();

            // 1000 → 预算 500 → 削到 400，要腾出 600，也就是 6 张。一超就只削到预算上的话，下一张图落地又超了，
            // 于是每下载几张就走一趟目录枚举。
            var doomed = ImageCachePolicy.Evict(files, 1000, 500);

            Assert.Equal(6, doomed.Count);
            Assert.Equal("9.img", doomed[0].Path, "最旧的（9 天前）第一个走");
        });

        Test("缓存淘汰：预算是 0 就全删", () =>
        {
            (string, long, DateTime)[] files = [("a.img", 100, now), ("b.img", 100, now.AddDays(-1))];

            Assert.Equal(2, ImageCachePolicy.Evict(files, 200, 0).Count);
        });

        Test("缓存淘汰：时间戳一样时次序是稳定的", () =>
        {
            // 一屏卡片就是同一秒落地的一批。次序不稳的话「同一份缓存、同一次清理删的是同一批」这句话就钉不住。
            (string, long, DateTime)[] files =
            [
                ("c.img", 100, now),
                ("a.img", 100, now),
                ("b.img", 100, now)
            ];

            var first = ImageCachePolicy.Evict(files, 300, 200);
            var again = ImageCachePolicy.Evict(files, 300, 200);

            Assert.Equal("a.img", first[0].Path);
            Assert.True(first.Select(file => file.Path).SequenceEqual(again.Select(file => file.Path)));
        });

        Test("缓存淘汰：空缓存不炸", () =>
            Assert.Equal(0, ImageCachePolicy.Evict([], 0, 1000).Count));

        Test("推时间戳：刚看过的不重复写，久没看的才推", () =>
        {
            Assert.False(ImageCachePolicy.WorthTouching(now.AddMinutes(-1), now), "一分钟前刚推过");
            Assert.False(ImageCachePolicy.WorthTouching(now, now));
            Assert.True(ImageCachePolicy.WorthTouching(now - ImageCachePolicy.TouchInterval, now), "正好到期就推");
            Assert.True(ImageCachePolicy.WorthTouching(now.AddDays(-3), now));
        });

        Test("推时间戳：时间戳在未来的也要拉回来", () =>
        {
            // 手改过系统时钟、或者从别的机器上拷过来的缓存。留着一个未来的时间戳就意味着这一张永远排在最后、
            // 永远轮不到被淘汰。
            Assert.True(ImageCachePolicy.WorthTouching(now.AddYears(1), now));
        });

        Test("图片重试：失败后隔 2 秒、再隔 4 秒，然后就交出去", () =>
        {
            // 「服务器没这张图」和「这次没取到」必须是两种答案：日志里那些挤在同一秒的 500 和偶尔的超时都是
            // 短命的，隔两秒再问大多就拿到了；可表不能不走完 —— 一直转下去的服务器车轮战比灰格子更糟。
            Assert.Equal(TimeSpan.FromSeconds(2), ImageCachePolicy.RetryDelay(0));
            Assert.Equal(TimeSpan.FromSeconds(4), ImageCachePolicy.RetryDelay(1));
            Assert.Null(ImageCachePolicy.RetryDelay(2));
            Assert.Null(ImageCachePolicy.RetryDelay(7));
        });

        Test("图片重试：刚失败过的不急着重问，隔够冷却才再问", () =>
        {
            Assert.False(ImageCachePolicy.WorthRetrying(now.AddSeconds(-5), now), "五秒前刚失败过");
            Assert.False(ImageCachePolicy.WorthRetrying(now.AddSeconds(-1), now));
            Assert.True(ImageCachePolicy.WorthRetrying(now - ImageCachePolicy.FailedRetryCooldown, now), "正好到期");
            Assert.True(ImageCachePolicy.WorthRetrying(now.AddDays(-1), now));
        });

        Test("图片重试：失败时间戳在未来的也要拉回来", () =>
        {
            // 道理同 WorthTouching 那一条：不许一张卡因为一个奇怪的时间戳永远卡在「刚失败过」里。
            Assert.True(ImageCachePolicy.WorthRetrying(now.AddHours(3), now));
        });

        // 上面几条钉的是档位表，这三条钉的是表接到真下载上还成立：404 一趟就死心，5xx 隔两秒能救回来，
        // 救不回来的把失败交出去 —— 最后这一条就是「封面永远灰着」那个毛病的解药，它值得一条自己的测试。
        Test("图片重试：404 是终局答案，一趟问完就死心", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var transport = new StubTransport().Fail("Items/img404/Images/Primary", HttpStatusCode.NotFound);
                var store = RetryStore(transport, root);

                var bytes = store
                    .GetAsync("img404", EmbyImageStore.Primary, "tag1", 400, CancellationToken.None)
                    .GetAwaiter().GetResult();

                Assert.Null(bytes, "404 应该作为「没有」交回去");
                Assert.Equal(1, transport.Count("Items/img404/Images/Primary"), "终局答案不重试");
            }
        });

        Test("图片重试：第一趟 500，隔两秒的第二趟拿到了", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var transport = new StubTransport().Sequence(
                    "Items/imgflaky/Images/Primary",
                    (HttpStatusCode.InternalServerError, ""),
                    (HttpStatusCode.OK, "fake-png-bytes"));
                var store = RetryStore(transport, root);

                var bytes = store
                    .GetAsync("imgflaky", EmbyImageStore.Primary, "tag1", 400, CancellationToken.None)
                    .GetAwaiter().GetResult();

                Assert.True(bytes is not null && Encoding.UTF8.GetString(bytes) == "fake-png-bytes",
                    "重试应该把图拿回来");
                Assert.Equal(2, transport.Count("Items/imgflaky/Images/Primary"), "首趟加一趟重试");
            }
        });

        Test("图片重试：一直失败就把失败交出去，而不是吞成「没有」", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var transport = new StubTransport().Fail("Items/imgdown/Images/Primary", HttpStatusCode.InternalServerError);
                var store = RetryStore(transport, root);

                Exception? caught = null;
                try
                {
                    store.GetAsync("imgdown", EmbyImageStore.Primary, "tag1", 400, CancellationToken.None)
                        .GetAwaiter().GetResult();
                }
                catch (Exception error)
                {
                    caught = error;
                }

                Assert.True(caught is EmbyApiException,
                    $"应当把失败交出来，实际抛的是 {caught?.GetType().Name ?? "什么都没有（null）"}");
                Assert.Equal(3, transport.Count("Items/imgdown/Images/Primary"), "首趟加两趟重试，一共三趟");
            }
        });

        // 上面几条钉的是次序，这一条钉的是它接到真磁盘上还成立 —— glob、排序和删除三件事一起走通，而
        // 「清除缓存」那个按钮的教训就是：算得对不等于删对了东西。
        Test("图片缓存：清理真的按最久没看过删，并且只删 .img", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var root = temp.FullName;
                var stamp = new DateTime(2026, 9, 2, 12, 0, 0, DateTimeKind.Utc);

                // 十张各 100 字节，第 index 张是 index 天前看的。
                for (var index = 0; index < 10; index++)
                {
                    var path = Path.Combine(root, $"item{index}-Primary-tag-400.img");
                    File.WriteAllBytes(path, new byte[100]);
                    File.SetLastWriteTimeUtc(path, stamp.AddDays(-index));
                }

                File.WriteAllText(Path.Combine(root, "settings.json"), "{}");

                // 1000 字节，预算 500 → 削到 400，也就是要删掉 6 张：9 天前那张起，一路删到 4 天前那张。
                var store = new EmbyImageStore(Session(), root, maxBytes: 500);
                store.PruneInBackground();

                Assert.True(
                    Spin(() => EmbyImageStore.Measure(root).Files == 4),
                    $"清理没把缓存降到 4 张（现在 {EmbyImageStore.Measure(root).Files} 张）");

                for (var index = 0; index <= 3; index++)
                    Assert.True(
                        File.Exists(Path.Combine(root, $"item{index}-Primary-tag-400.img")),
                        $"最近看过的第 {index} 张不该被删");

                for (var index = 4; index < 10; index++)
                    Assert.False(
                        File.Exists(Path.Combine(root, $"item{index}-Primary-tag-400.img")),
                        $"{index} 天没看过的第 {index} 张该走了");

                Assert.True(File.Exists(Path.Combine(root, "settings.json")), "清理也只碰 .img");
            }
        });
    }

    /// <summary>
    /// 一个没登录的会话，只为把 <see cref="EmbyImageStore"/> 构造出来 —— 清理那一路一次都不碰它。什么都不落盘：
    /// <c>AppPaths</c> 只拼字符串，那个临时目录名从来不会被建出来。
    /// </summary>
    private static EmbySession Session() => new(
        new Configuration.AppSettings(),
        new Configuration.SettingsStore(
            new AppPaths(Path.Combine(Path.GetTempPath(), $"momoka-prune-{Guid.NewGuid():N}")),
            Configuration.PassthroughSecretProtector.Instance),
        new Configuration.CredentialVault(Configuration.PassthroughSecretProtector.Instance),
        DeviceIdentity.Create("device-1", "3.0.0"));

    /// <summary>
    /// 挂在 <paramref name="transport"/> 上、已经登录的图片仓，给图片重试那几条测试用。路径同
    /// <see cref="Session"/>：只在内存里走，不碰真服务器也不落盘。恢复登录要的两问（公共信息和媒体库列表）
    /// 在这里补上，调用方只管配它关心的图片那一问。
    /// </summary>
    private static EmbyImageStore RetryStore(StubTransport transport, string directory)
    {
        transport
            .Answer("System/Info/Public", """{ "ServerName": "离线测试", "Id": "stub" }""")
            .Answer("Views", """{ "Items": [], "TotalRecordCount": 0 }""");

        var session = new EmbySession(
            new Configuration.AppSettings(),
            new Configuration.SettingsStore(
                new AppPaths(Path.Combine(Path.GetTempPath(), $"momoka-retry-{Guid.NewGuid():N}")),
                Configuration.PassthroughSecretProtector.Instance),
            new Configuration.CredentialVault(Configuration.PassthroughSecretProtector.Instance),
            DeviceIdentity.Create("device-1", "3.0.0"),
            transport);

        Assert.True(session.TryRestoreAsync(
            new Configuration.ServerProfile { Url = "http://images.invalid" },
            new Configuration.AccountProfile
            {
                Username = "test-user",
                UserId = "test-user",
                ProtectedAccessToken = Configuration.PassthroughSecretProtector.Instance.Protect("offline-test-token")
            },
            CancellationToken.None).GetAwaiter().GetResult());

        return new EmbyImageStore(session, directory);
    }

    /// <summary>
    /// 等一件后台的事发生，最多五秒。清理是 fire-and-forget 的（开机时它不该拦住任何东西），所以这里只能等 ——
    /// 而等不到就是真的没做，不是「还没轮到」。
    /// </summary>
    private static bool Spin(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (done()) return true;
            Thread.Sleep(25);
        }

        return done();
    }

    // ---- 详情评分 --------------------------------------------------------------
    //
    // 「服务端给什么评分就用什么」（2026-10-16 起，设置里那一档「评分来源」整个删掉了）。这一族钉的全是屏上看着挺
    // 正常的坏法：0 分被当成有分、烂番茄的 92 被当成十分制、小数点跟着机器的文化走，以及两个槽本该各画各的却
    // 只画了一格（2026-11-15 用户令「两个评分不要文字，用图标表示平台」）。

    private static void RegisterScoreSource()
    {
        Test("详情评分：大众分照旧那样格式化，0 与缺失都当作没有", () =>
        {
            Assert.Equal("8.4", ItemScore.Community(new EmbyItem { CommunityRating = 8.4f }).Text);
            Assert.Equal("8", ItemScore.Community(new EmbyItem { CommunityRating = 8f }).Text);
            Assert.Equal("8.4", ItemScore.Community(new EmbyItem { CommunityRating = 8.44f }).Text);
            Assert.False(ItemScore.Community(new EmbyItem { CommunityRating = 0 }).Any);
            Assert.False(ItemScore.Community(new EmbyItem()).Any);
            Assert.False(ItemScore.Community(new EmbyItem { CriticRating = 92f }).Any, "两个槽各画各的，大众分不从影评指数借");
        });

        Test("详情评分：烂番茄是百分数，取整远离零", () =>
        {
            var badge = ItemScore.Critic(new EmbyItem { CriticRating = 92.4f });

            Assert.Equal("92%", badge.Text, "0–100 和 0–10 是两种刻度，混了就是屏上一个「92.0 分」");

            Assert.Equal("93%", ItemScore.Critic(new EmbyItem { CriticRating = 92.6f }).Text);

            // 默认的 Math.Round 是「取偶」，92.5 会答 92；这里要的是符合直觉的 93。
            Assert.Equal("93%", ItemScore.Critic(new EmbyItem { CriticRating = 92.5f }).Text);
        });

        Test("详情评分：两个槽各画各的，没分的那个自己空着", () =>
        {
            var both = new EmbyItem { CommunityRating = 8.4f, CriticRating = 92f };
            Assert.Equal("8.4", ItemScore.Community(both).Text);
            Assert.Equal("92%", ItemScore.Critic(both).Text, "两个槽都有分时，烂番茄那一格不该被大众分顶掉");

            // 缺的那一格屏上会莫名空掉：服务器明明有一个分，那一格却整块收起来。另一格不该跟着一起收。
            var criticOnly = new EmbyItem { CriticRating = 92f };
            Assert.False(ItemScore.Community(criticOnly).Any);
            Assert.Equal("92%", ItemScore.Critic(criticOnly).Text);

            var communityOnly = new EmbyItem { CommunityRating = 7.2f };
            Assert.Equal("7.2", ItemScore.Community(communityOnly).Text);
            Assert.False(ItemScore.Critic(communityOnly).Any);

            Assert.False(ItemScore.Community(new EmbyItem()).Any);
            Assert.False(ItemScore.Critic(new EmbyItem()).Any);
            Assert.False(ItemScore.Community(new EmbyItem { CommunityRating = 0, CriticRating = 0 }).Any);
            Assert.False(ItemScore.Critic(new EmbyItem { CommunityRating = 0, CriticRating = 0 }).Any);
        });
    }
}
