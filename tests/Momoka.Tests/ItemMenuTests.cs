using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 卡片上「更多」那颗按钮点开之后有哪几条 —— 用户按三处提的那三张单子（继续观看、电视媒体库、电影媒体库），
/// 在这里变成三条断言。
/// <para>
/// 这一族值得钉住，是因为它错起来屏上看着完全正常：一部剧上冒出「搜索字幕」（剧集不是一个文件，那一条
/// 点下去只能报错）、一张媒体库卡片上冒出「删除」（那会去删整个库的目录），都得有人一条条盯着菜单才看得出来。
/// 而分隔线摆错的样子更轻 —— 两条线挨在一起，或者一条线孤零零地开头 —— 谁都不会为它开一个缺陷单，却正是
/// 「哪几条这次没出现」留下的唯一痕迹。
/// </para>
/// </summary>
internal static class ItemMenuTests
{
    public static void Register()
    {
        RegisterResume();
        RegisterSeries();
        RegisterMovie();
        RegisterShape();
        RegisterWording();
        RegisterMoviePilot();
        RegisterDownloadPlan();
        RegisterJellyfin();
    }

    private static void RegisterJellyfin()
    {
        Test("Jellyfin 更多菜单：隐藏续播移除且保留其他用户状态与媒体操作", () =>
        {
            var item = Resuming();
            item.MediaType = "Video";
            var emby = ItemMenu.For(item).Where(row => !row.IsRule).Select(row => row.Command).ToArray();
            var jellyfin = ItemMenu.For(item, jellyfin: true).Where(row => !row.IsRule).Select(row => row.Command).ToArray();
            Assert.False(jellyfin.Contains(ItemCommand.HideFromResume));
            // Jellyfin Web 新增的两行（从这里开始播放、媒体信息）叠在原有操作之上，其余命令与 Emby 同序。
            var shared = jellyfin.Where(command => command is not (ItemCommand.PlayAllFromHere or ItemCommand.MoreMediaInfo)).ToArray();
            Assert.True(shared.SequenceEqual(emby.Where(command => command != ItemCommand.HideFromResume)));
            Assert.Equal(ItemCommand.PlayAllFromHere, jellyfin[Array.IndexOf(jellyfin, ItemCommand.Play) + 1]);
            Assert.False(ItemMenu.Supports(ItemCommand.HideFromResume, jellyfin: true));
            Assert.True(ItemMenu.Supports(ItemCommand.MarkUnplayed, jellyfin: true));
            Assert.True(ItemMenu.For(item).Any(row => row.Command == ItemCommand.HideFromResume));
            Assert.Equal(1800_000_000L, item.ResumeTicks);
        });

        Test("Jellyfin 更多菜单：过滤后保留遗漏集、识别和分隔结构", () =>
        {
            var series = new EmbyItem { Id = "series", Type = EmbyItemType.Series };
            var menu = ItemMenu.For(series, jellyfin: true);
            Assert.True(menu.Any(row => row.Command == ItemCommand.ViewMissingEpisodes));
            Assert.True(menu.Any(row => row.Command == ItemCommand.Identify));
            Assert.False(menu[0].IsRule || menu[^1].IsRule);
            for (var index = 1; index < menu.Count; index++) Assert.False(menu[index - 1].IsRule && menu[index].IsRule);
        });

        Test("Jellyfin 更多菜单：媒体库卡片照 Jellyfin Web 给出播放、列表与管理入口", () =>
        {
            // Jellyfin Web 10.10.7 的 itemContextMenu：CollectionFolder 有播放、随机播放、加入播放列表、
            // 编辑元数据、修改图片和刷新元数据（对库走扫描模式）。canMarkPlayed 不含 CollectionFolder，
            // 所以没有标记已看；单库扫描仍是 Emby 的独立命令，Jellyfin 保留整机的「重新扫描媒体库」。
            var labels = JellyfinLabels(new EmbyItem
            {
                Id = "lib1",
                Type = EmbyItemType.CollectionFolder,
                CollectionType = "movies"
            });

            Assert.Equal(
                "播放 | 随机播放 | 打开 | 加入播放列表… | 编辑元数据 | 修改图片 | 刷新元数据 | 重新扫描媒体库",
                labels);
        });

        Test("Jellyfin 更多菜单：直播库不摆播放、随机播放、播放列表和刷新", () =>
        {
            var labels = JellyfinLabels(new EmbyItem
            {
                Id = "lib-live",
                Type = EmbyItemType.CollectionFolder,
                CollectionType = "livetv"
            });

            // canRefreshMetadata 排除直播库，网页端连「刷新」都不给；Momoka 的「重新扫描媒体库」同门控，
            // 不再因为直播库而多出一个扫整机的入口。
            Assert.Equal("打开 | 编辑元数据 | 修改图片", labels);
        });

        Test("Jellyfin 更多菜单：词条照 Jellyfin Web 的中文", () =>
        {
            var movie = new EmbyItem
            {
                Id = "movie",
                Name = "电影",
                Type = EmbyItemType.Movie,
                MediaType = "Video",
                RunTimeTicks = 6000_000_000
            };
            Assert.Equal(
                "播放 | 从这里开始播放 | 详细信息 | 标为已播放 | 加入收藏 | 加入集合 | 加入播放列表… | 下载 | 编辑元数据 | 修改图片 | 修改字幕 | 刮削元数据 | 媒体信息 | 刷新元数据 | 重新扫描媒体库 | 删除媒体",
                JellyfinLabels(movie));
            Assert.Equal("删除系列", ItemMenu.For(new EmbyItem { Id = "s", Type = EmbyItemType.Series }, jellyfin: true)
                .Single(row => row.Command == ItemCommand.Delete).Label);
            Assert.Equal("删除剧集", ItemMenu.For(new EmbyItem { Id = "e", Type = EmbyItemType.Episode }, jellyfin: true)
                .Single(row => row.Command == ItemCommand.Delete).Label);
            // 没有 MediaType 的列表条目不再被当成视频：修改字幕要求 MediaType === 'Video'（网页端 canEditSubtitles）。
            Assert.False(ItemMenu.For(new EmbyItem { Id = "movie", Type = EmbyItemType.Movie }, jellyfin: true)
                .Any(row => row.Command == ItemCommand.Subtitles));

            // Emby's own wording is untouched by the Jellyfin branch.
            Assert.Contains("编辑元数据…", Labels(movie));
            Assert.Contains("识别", Labels(movie));
            Assert.Contains("删除", Labels(movie));
            Assert.False(ItemMenu.For(movie).Any(row => row.Command == ItemCommand.PlayAllFromHere));
            Assert.False(ItemMenu.For(movie).Any(row => row.Command == ItemCommand.MoreMediaInfo));
        });
    }

    /// <summary>继续观看那一排上的一张卡：一集看到一半。</summary>
    private static void RegisterResume()
    {
        Test("更多菜单：继续观看那张卡上，用户要的十一条都在", () =>
        {
            var labels = Labels(Resuming());

            foreach (var wanted in (string[])[
                "添加到合集…",
                "添加到收藏",
                "下载到设备",
                "编辑元数据…",
                "修改封面图…",
                "搜索字幕…",
                "标记为未观看",
                "刷新元数据",
                "重新扫描媒体库",
                "从继续观看移除",
                "删除"])
                Assert.Contains(wanted, labels);
        });

        Test("更多菜单：看到一半的条目「已观看」和「未观看」两条同时给", () =>
        {
            // 一条都能说：看完了，或者当没看过（那一下把进度清掉）。从前这里只有一条、按 Played 翻面，于是
            // 继续观看那一排上永远只有「标记为已观看」—— 用户要的「标记为未播放」在那儿根本没有。
            var labels = Labels(Resuming());
            Assert.Contains("标记为已观看", labels);
            Assert.Contains("标记为未观看", labels);
        });

        Test("更多菜单：没看过、也没进度的条目不给「未观看」，也不给「从继续观看移除」", () =>
        {
            var fresh = new EmbyItem { Id = "m2", Name = "新片", Type = EmbyItemType.Movie };
            var labels = Labels(fresh);

            Assert.Contains("标记为已观看", labels);
            Assert.DoesNotContain("标记为未观看", labels);
            Assert.DoesNotContain("从继续观看移除", labels);
        });

        Test("更多菜单：看过的条目不给「已观看」", () =>
        {
            var watched = new EmbyItem
            {
                Id = "m3",
                Name = "看过的",
                Type = EmbyItemType.Movie,
                UserData = new EmbyUserData { Played = true }
            };

            Assert.DoesNotContain("标记为已观看", Labels(watched));
            Assert.Contains("标记为未观看", Labels(watched));
        });

        Test("更多菜单：继续观看那张卡的第一条是「继续播放」", () =>
        {
            var menu = ItemMenu.For(Resuming());

            Assert.Equal(ItemCommand.Play, menu[0].Command);
            Assert.Equal("继续播放", menu[0].Label);
        });
    }

    /// <summary>电视媒体库里的一张卡：一部剧。</summary>
    private static void RegisterSeries()
    {
        Test("更多菜单：电视媒体库那张卡上，用户要的十一条都在", () =>
        {
            var labels = Labels(new EmbyItem { Id = "s1", Name = "某剧", Type = EmbyItemType.Series });

            foreach (var wanted in (string[])[
                "添加到合集…",
                "添加到收藏",
                "查看遗漏集",
                "下载到设备",
                "编辑元数据…",
                "修改封面图…",
                "识别",
                "标记为已观看",
                "刷新元数据",
                "重新扫描媒体库",
                "删除"])
                Assert.Contains(wanted, labels);
        });

        Test("更多菜单：剧和季有「查看遗漏集」，电影和单集没有", () =>
        {
            // 遗漏集是服务器按刮削源的元数据算出来的「这部剧本该有、而库里没有」的单集 —— 只有装着一叠集的
            // 剧和季问得出来。电影没有「漏集」这回事，而单集自己就是那一叠里的一集，问它「你还缺谁」没有意义。
            Assert.Contains("查看遗漏集", Labels(new EmbyItem { Id = "s1", Type = EmbyItemType.Series }));
            Assert.Contains("查看遗漏集", Labels(new EmbyItem { Id = "n1", Type = EmbyItemType.Season }));

            Assert.DoesNotContain("查看遗漏集", Labels(new EmbyItem { Id = "m1", Type = EmbyItemType.Movie }));
            Assert.DoesNotContain("查看遗漏集", Labels(Resuming()));
        });

        Test("更多菜单：剧集上没有「搜索字幕」", () =>
        {
            // 字幕挂在文件上，而一部剧是一叠文件 —— 服务器上没有一个「这部剧的字幕」可放。用户那张单子里
            // 电视媒体库也正好没有这一条。
            Assert.DoesNotContain("搜索字幕", Labels(new EmbyItem { Id = "s1", Type = EmbyItemType.Series }));
        });

        Test("更多菜单：剧集给的是「打开」，不是「立即播放」加「详细信息」", () =>
        {
            var menu = ItemMenu.For(new EmbyItem { Id = "s1", Type = EmbyItemType.Series });

            Assert.Equal(ItemCommand.Open, menu[0].Command);
            Assert.Equal("打开", menu[0].Label);
            Assert.DoesNotContain("立即播放", Labels(new EmbyItem { Id = "s1", Type = EmbyItemType.Series }));
        });

        Test("更多菜单：一季也能下载，一个合集不能", () =>
        {
            Assert.Contains("下载到设备", Labels(new EmbyItem { Id = "n1", Type = EmbyItemType.Season }));

            // 合集是用户自己攒的一篮子东西，可以横跨几个库、几种类型 ——「下载这个合集」不是一句说得清的话。
            Assert.DoesNotContain("下载到设备", Labels(new EmbyItem { Id = "b1", Type = EmbyItemType.BoxSet }));
        });

        Test("更多菜单：账号明确没有下载权限时收起下载，未知时照旧摆着", () =>
        {
            // 2026-10-30：服务器上的「允许下载媒体」关着时，Emby 给每一条下载请求回 403。账号策略明确答 false
            // 就把入口整条收起；null 是「还没问到」（旧服务器、能力探测读不到），仍然显示，由服务器最终拒绝。
            // 剧和季也要按账号策略判断 —— 服务器给这两个类型本身回的 CanDownload 是 false，不能拿来当权限用。
            foreach (var item in (EmbyItem[])[
                new() { Id = "m1", Type = EmbyItemType.Movie },
                new() { Id = "e1", Type = EmbyItemType.Episode },
                new() { Id = "s1", Type = EmbyItemType.Series },
                new() { Id = "n1", Type = EmbyItemType.Season }])
            {
                var denied = ItemMenu.For(item, permissions: new() { CanDownload = false });
                Assert.DoesNotContain("下载到设备", Labels(denied), $"{item.Type} 上不该有下载入口");
                Assert.Contains("下载到设备",
                    Labels(ItemMenu.For(item, permissions: new() { CanDownload = true })), $"{item.Type} 允许下载时要保留入口");
                Assert.Contains("下载到设备", Labels(ItemMenu.For(item)), $"{item.Type} 的权限未知时不收起");
            }

            Assert.DoesNotContain("下载", Labels(ItemMenu.For(
                new EmbyItem { Id = "j1", Type = EmbyItemType.Movie }, jellyfin: true,
                permissions: new() { CanDownload = false })));
        });

        Test("更多菜单：账号不是管理员时收起编辑、封面、合集和字幕", () =>
        {
            var movie = new EmbyItem { Id = "m1", Type = EmbyItemType.Movie };
            var adminDenied = new ItemMenuPermissions(IsAdministrator: false);

            foreach (var command in (ItemCommand[])[
                ItemCommand.EditMetadata, ItemCommand.ChangeCover, ItemCommand.AddToCollection, ItemCommand.Subtitles])
                Assert.False(ItemMenu.For(movie, permissions: adminDenied).Any(row => row.Command == command),
                    $"账号不是管理员时不该有 {command}");

            // 账号上传字幕权限关掉时只收起字幕，其他编辑入口不受影响（管理员仍在）。
            var noSubtitles = ItemMenu.For(movie, permissions: new() { CanManageSubtitles = false });
            Assert.DoesNotContain("搜索字幕…", Labels(noSubtitles));
            Assert.Contains("编辑元数据…", Labels(noSubtitles));

            // 非管理员但有字幕权限时，字幕仍可用。
            var subtitleOnly = ItemMenu.For(movie, permissions: new() { IsAdministrator = false, CanManageSubtitles = true });
            Assert.Contains("搜索字幕…", Labels(subtitleOnly));
            Assert.DoesNotContain("编辑元数据…", Labels(subtitleOnly));

            // 未知权限照旧全部显示，服务器是最后的闸门。
            Assert.Contains("编辑元数据…", Labels(ItemMenu.For(movie)));
            Assert.Contains("搜索字幕…", Labels(ItemMenu.For(movie)));
        });

        Test("更多菜单：账号明确不能删除时收起删除", () =>
        {
            var movie = new EmbyItem { Id = "m1", Type = EmbyItemType.Movie };
            var denied = ItemMenu.For(movie, permissions: new() { CanDeleteContent = false });

            Assert.DoesNotContain("删除", Labels(denied));
            Assert.Contains("删除", Labels(ItemMenu.For(movie, permissions: new() { CanDeleteContent = true })));
            Assert.Contains("删除", Labels(ItemMenu.For(movie)));
        });

        Test("更多菜单：非管理员收起识别、刷新元数据和扫库，保留其他用户操作", () =>
        {
            var movie = new EmbyItem { Id = "m1", Type = EmbyItemType.Movie };
            var labels = Labels(ItemMenu.For(movie,
                permissions: new ItemMenuPermissions(IsAdministrator: false, CanDeleteContent: true)));

            foreach (var hidden in (string[])["识别", "刷新元数据", "重新扫描媒体库", "编辑元数据…", "修改封面图…"])
                Assert.DoesNotContain(hidden, labels);
            foreach (var kept in (string[])["立即播放", "标记为已观看", "添加到收藏", "删除"])
                Assert.Contains(kept, labels, "非管理员仍保留自己的播放、状态和账号允许的删除入口");
        });
    }

    /// <summary>电影媒体库里的一张卡。</summary>
    private static void RegisterMovie()
    {
        Test("更多菜单：电影媒体库那张卡上，用户要的十一条都在", () =>
        {
            var labels = Labels(new EmbyItem { Id = "m1", Name = "某片", Type = EmbyItemType.Movie });

            foreach (var wanted in (string[])[
                "添加到合集…",
                "添加到收藏",
                "下载到设备",
                "编辑元数据…",
                "修改封面图…",
                "搜索字幕…",
                "识别",
                "标记为已观看",
                "刷新元数据",
                "重新扫描媒体库",
                "删除"])
                Assert.Contains(wanted, labels);
        });

        Test("更多菜单：识别只摆在服务器真查得动的那几种上", () =>
        {
            // 服务器的 Items/RemoteSearch 只认电影、剧、合集、预告片和音乐那几种。季和单集跟着所属的剧一起
            // 识别 —— 单独给它们摆一条「识别」，点下去是 404，而屏上只是「点了没反应」。
            foreach (var wanted in (string[])[
                EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.BoxSet, EmbyItemType.Trailer])
                Assert.Contains("识别", Labels(new EmbyItem { Id = "x", Type = wanted }));

            foreach (var refused in (string[])[
                EmbyItemType.Season, EmbyItemType.Episode, EmbyItemType.Folder, EmbyItemType.Playlist])
                Assert.DoesNotContain("识别", Labels(new EmbyItem { Id = "x", Type = refused }));
        });

        Test("更多菜单：移除识别跟识别同一范围，且只有 Emby 摆得出来", () =>
        {
            // 2026-11-28 用户令：把「移除识别」加到「更多」菜单里，范围照网页端 canIdentify 那一份继续
            // —— 电影、剧、合集、预告片和音乐有，**集和季没有**（它们跟着所属的剧一起识别，重置也不单独
            // 落在它们身上）。服务器那一边：Metadata/Reset 只有 Emby 有，Jellyfin 没有能替代它的一趟；
            // 人物不在其中（同批量那一层，见 ItemBatch.Allowed）。
            foreach (var wanted in (string[])[
                EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.BoxSet, EmbyItemType.Trailer,
                EmbyItemType.MusicVideo, EmbyItemType.MusicAlbum, EmbyItemType.MusicArtist])
            {
                var menu = ItemMenu.For(new EmbyItem { Id = "x", Type = wanted });
                Assert.Equal("移除识别…", menu.Single(row => row.Command == ItemCommand.ResetMetadata).Label);
            }

            // 紧跟在「识别」后面：两条说的是同一件事的两面，隔开就会让人以为一条是另一条的撤销。
            var movie = ItemMenu.For(new EmbyItem { Id = "m", Type = EmbyItemType.Movie });
            var identify = movie.ToList().FindIndex(row => row.Command == ItemCommand.Identify);
            Assert.Equal(ItemCommand.ResetMetadata, movie[identify + 1].Command);

            foreach (var refused in (string[])[
                EmbyItemType.Season, EmbyItemType.Episode, EmbyItemType.Folder, EmbyItemType.Playlist,
                EmbyItemType.CollectionFolder, EmbyItemType.Person])
                Assert.DoesNotContain("移除识别…", Labels(new EmbyItem { Id = "x", Type = refused }));

            // Jellyfin 的词条里没有这一条。
            Assert.DoesNotContain("移除识别…", JellyfinLabels(new EmbyItem { Id = "m", Type = EmbyItemType.Movie }));

            // 非管理员没有这一条；能力未知时照旧摆着，由服务器最终拒绝（同「识别」）。
            Assert.DoesNotContain("移除识别…", Labels(ItemMenu.For(new EmbyItem { Id = "m", Type = EmbyItemType.Movie },
                permissions: new ItemMenuPermissions(IsAdministrator: false))));
            Assert.Contains("移除识别…", Labels(ItemMenu.For(new EmbyItem { Id = "m", Type = EmbyItemType.Movie },
                permissions: new ItemMenuPermissions())));
        });

        Test("更多菜单：媒体库自己那张卡上没有删除、也没有识别", () =>
        {
            // DELETE /Items/{Id} 连磁盘上的文件一起删 —— 落在一张媒体库卡片上就是去删整个库的目录。
            var labels = Labels(new EmbyItem { Id = "lib1", Name = "动漫剧集", Type = EmbyItemType.CollectionFolder, CollectionType = "tvshows" });

            Assert.DoesNotContain("删除", labels);
            Assert.DoesNotContain("识别", labels);
            Assert.DoesNotContain("添加到合集", labels);
            Assert.Contains("打开", labels);

            // Emby 的 canEditInternal 把 CollectionFolder 列为不可编辑；网页端库卡只有「编辑图像」。
            Assert.DoesNotContain("编辑元数据", labels);
            Assert.Contains("修改封面图…", labels);

            // 媒体库卡片扫的是这一个库（网页端的「扫描媒体库文件」），不是整台服务器。
            Assert.Contains("扫描媒体库文件", labels);
            Assert.DoesNotContain("重新扫描媒体库", labels);
        });

        Test("更多菜单：四后端所有媒体类型均无后台转换入口", () =>
        {
            foreach (var type in new[] { EmbyItemType.CollectionFolder, EmbyItemType.Movie, EmbyItemType.Series,
                EmbyItemType.Season, EmbyItemType.Episode, EmbyItemType.Folder, EmbyItemType.BoxSet, EmbyItemType.Playlist })
                foreach (var administrator in new bool?[] { null, false, true })
                    foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
                    {
                        var item = new EmbyItem { Id = "item", Type = type, CollectionType = "movies", IsFolder = true };
                        var rows = ItemMenu.For(item, jellyfin: kind == MediaServerKind.Jellyfin,
                            fnNas: kind == MediaServerKind.FnNas, plex: kind == MediaServerKind.Plex,
                            permissions: new(IsAdministrator: administrator));
                        Assert.DoesNotContain("转换…", Labels(rows));
                        Assert.True(rows.All(row => row.Command?.ToString() != "Convert"));
                    }
        });

        Test("更多菜单：媒体库卡片保留播放与管理操作", () =>
        {
            // 转换功能已退役；其余库卡命令和分组仍保留，多选继续由库页工具栏提供。
            var labels = Labels(new EmbyItem
            {
                Id = "lib1",
                Name = "动漫剧集",
                Type = EmbyItemType.CollectionFolder,
                CollectionType = "tvshows"
            });

            foreach (var wanted in (string[])[
                "播放",
                "随机播放",
                "打开",
                "标记为已观看",
                "加入播放列表…",
                "修改封面图…",
                "刷新元数据",
                "扫描媒体库文件"])
                Assert.Contains(wanted, labels);
            Assert.DoesNotContain("编辑元数据", labels);
        });

        Test("更多菜单：音乐、合集、播放列表和直播库不摆视频队列与标记已看", () =>
        {
            // 网页端的 canPlay/canMarkPlayed/canRefreshMetadata 对这些 CollectionType 各有排除项；
            // 本客户端没有把音乐库当视频队列播的入口，合集／播放列表库也不刷新、不扫。
            // 音乐视频库由外壳的目录策略整库跳过（ShellPage），库卡不出现，这里仍按非视频库收着。
            foreach (var collection in (string[])["music", "musicvideos", "boxsets", "playlists", "livetv", "books", "games"])
            {
                var item = new EmbyItem
                {
                    Id = "lib-" + collection,
                    Type = EmbyItemType.CollectionFolder,
                    CollectionType = collection
                };
                var rows = ItemMenu.For(item).Where(row => !row.IsRule).Select(row => row.Label).ToArray();

                Assert.True(rows.Contains("打开"));
                Assert.False(rows.Contains("播放"));
                Assert.False(rows.Contains("随机播放"));
                Assert.False(rows.Contains("标记为已观看"));
                Assert.False(rows.Contains("转换…"));
            }

            foreach (var collection in (string[])["boxsets", "livetv"])
            {
                var rows = ItemMenu.For(new EmbyItem
                {
                    Id = "lib-" + collection,
                    Type = EmbyItemType.CollectionFolder,
                    CollectionType = collection
                }).Where(row => !row.IsRule).Select(row => row.Label).ToArray();
                Assert.False(rows.Contains("刷新元数据"));
                Assert.False(rows.Contains("扫描媒体库文件"));
            }
        });

        Test("更多菜单：合集库能进播放列表，但不摆播放、标记、转换和扫库", () =>
        {
            // 网页端 canAddToPlaylist 对 CollectionFolder 只排直播库和播放列表库；canPlay/canMarkPlayed/
            // canRefreshMetadata 都把 boxsets 排掉。
            var rows = ItemMenu.For(new EmbyItem
            {
                Id = "lib-boxsets",
                Type = EmbyItemType.CollectionFolder,
                CollectionType = "boxsets"
            }).Where(row => !row.IsRule).Select(row => row.Label).ToArray();

            Assert.True(rows.Contains("打开"));
            Assert.True(rows.Contains("加入播放列表…"));
            Assert.True(rows.Contains("修改封面图…"));
            Assert.False(rows.Contains("编辑元数据…"));
            Assert.False(rows.Contains("播放"));
            Assert.False(rows.Contains("随机播放"));
            Assert.False(rows.Contains("标记为已观看"));
            Assert.False(rows.Contains("转换…"));
            Assert.False(rows.Contains("刷新元数据"));
            Assert.False(rows.Contains("扫描媒体库文件"));
        });

        Test("更多菜单：飞牛和 Plex 的库卡不摆没有接线的整库播放和随机播放", () =>
        {
            // ItemBatchPlayback.CanCollect 只给 Emby/Jellyfin 收库；两家库卡上摆「播放」只会点了报错，
            // 而两家的 Supports 白名单也都没有 Shuffle。
            var library = new EmbyItem
            {
                Id = "lib1",
                Type = EmbyItemType.CollectionFolder,
                CollectionType = "movies"
            };

            foreach (var rows in new[]
            {
                ItemMenu.For(library, fnNas: true).Where(row => !row.IsRule).Select(row => row.Label).ToArray(),
                ItemMenu.For(library, plex: true).Where(row => !row.IsRule).Select(row => row.Label).ToArray()
            })
            {
                Assert.True(rows.Contains("打开"));
                Assert.False(rows.Contains("播放"));
                Assert.False(rows.Contains("随机播放"));
            }
        });

        Test("更多菜单：媒体库的管理入口跟着账号能力收起", () =>
        {
            var library = new EmbyItem
            {
                Id = "lib1",
                Type = EmbyItemType.CollectionFolder,
                CollectionType = "movies"
            };

            var denied = Labels(ItemMenu.For(library,
                permissions: new ItemMenuPermissions(IsAdministrator: false)));
            Assert.DoesNotContain("修改封面图…", denied);
            Assert.DoesNotContain("刷新元数据", denied);
            Assert.DoesNotContain("扫描媒体库文件", denied);
            Assert.DoesNotContain("转换…", denied);
            Assert.Contains("播放", denied);
            Assert.Contains("标记为已观看", denied);

            var administrator = Labels(ItemMenu.For(library,
                permissions: new ItemMenuPermissions(IsAdministrator: true)));
            Assert.DoesNotContain("转换…", administrator);
            Assert.Contains("刷新元数据", administrator);
        });

        Test("更多菜单：演职人员有收藏、编辑、照片、识别和刷新，没有合集和删除", () =>
        {
            // 人物页按 id 读回了完整人物条目，照片、识别和刷新作用在人物自己身上；合集、删除和扫库
            // 仍然不属于一个人名。
            var labels = Labels(new EmbyItem { Id = "p1", Type = EmbyItemType.Person });

            Assert.Contains("打开", labels);
            Assert.Contains("添加到收藏", labels);
            Assert.Contains("编辑元数据…", labels);
            Assert.Contains("修改照片…", labels);
            Assert.Contains("识别", labels);
            Assert.Contains("刷新元数据", labels);
            Assert.DoesNotContain("删除", labels);
            Assert.DoesNotContain("重新扫描媒体库", labels);
            Assert.DoesNotContain("添加到合集", labels);
        });

        Test("更多菜单：人物页自己的更多不再重复「打开」", () =>
        {
            var labels = string.Join(" | ", ItemMenu.For(new EmbyItem { Id = "p1", Type = EmbyItemType.Person }, self: true)
                .Where(row => !row.IsRule)
                .Select(row => row.Label));

            Assert.DoesNotContain("打开", labels);
            Assert.Contains("添加到收藏", labels);
            Assert.Contains("编辑元数据…", labels);
        });

        Test("更多菜单：飞牛人物没有收藏，因为 person_guid 不是可收藏的媒体条目", () =>
        {
            var labels = string.Join(" | ", ItemMenu.For(new EmbyItem { Id = "p1", Type = EmbyItemType.Person }, fnNas: true)
                .Where(row => !row.IsRule)
                .Select(row => row.Label));

            Assert.Contains("打开", labels);
            Assert.DoesNotContain("收藏", labels);
            Assert.DoesNotContain("编辑元数据", labels);
        });

        Test("更多菜单：单集上多一条「打开所属剧集」，电影上没有", () =>
        {
            var episode = new EmbyItem { Id = "e1", Type = EmbyItemType.Episode, SeriesId = "s1" };
            Assert.Contains("打开所属剧集", Labels(episode));

            // 服务器没给剧集 id 的那一集（搜索结果里有过）不给这一条 —— 点下去无处可去。
            var orphan = new EmbyItem { Id = "e2", Type = EmbyItemType.Episode };
            Assert.DoesNotContain("打开所属剧集", Labels(orphan));

            Assert.DoesNotContain("打开所属剧集", Labels(new EmbyItem { Id = "m1", Type = EmbyItemType.Movie }));
        });
    }

    /// <summary>菜单的形状：分隔线摆在段与段之间，一条都不多。</summary>
    private static void RegisterShape()
    {
        Test("更多菜单：没有两条挨着的分隔线，也不以分隔线开头或结尾", () =>
        {
            foreach (var item in (EmbyItem[])[
                Resuming(),
                new() { Id = "s1", Type = EmbyItemType.Series },
                new() { Id = "m1", Type = EmbyItemType.Movie },
                new() { Id = "lib1", Type = EmbyItemType.CollectionFolder },
                new() { Id = "p1", Type = EmbyItemType.Person },
                new() { Id = "b1", Type = EmbyItemType.BoxSet }])
            {
                var menu = ItemMenu.For(item);

                Assert.True(menu.Count > 0, $"{item.Type} 的菜单是空的");
                Assert.False(menu[0].IsRule, $"{item.Type} 的菜单以分隔线开头");
                Assert.False(menu[^1].IsRule, $"{item.Type} 的菜单以分隔线结尾");

                for (var index = 1; index < menu.Count; index++)
                    Assert.False(menu[index].IsRule && menu[index - 1].IsRule,
                        $"{item.Type} 的菜单里有两条挨着的分隔线");
            }
        });

        Test("更多菜单：每一条命令只出现一次，每一行都有字", () =>
        {
            var menu = ItemMenu.For(Resuming());
            var commands = menu.Where(row => !row.IsRule).Select(row => row.Command).ToList();

            Assert.Equal(commands.Count, commands.Distinct().Count(), "同一条命令出现了两次");
            Assert.True(menu.Where(row => !row.IsRule).All(row => row.Label.Length > 0), "有一行没有字");
            Assert.True(menu.Where(row => row.IsRule).All(row => row.Label.Length == 0));
        });

        Test("更多菜单：删除永远是最后一条", () =>
        {
            // 单独一段摆在末尾，前面还隔着一条分隔线 —— 它连磁盘上的文件一起删，不该和「刷新元数据」贴在
            // 一起被误点。
            foreach (var item in (EmbyItem[])[
                Resuming(),
                new() { Id = "s1", Type = EmbyItemType.Series },
                new() { Id = "m1", Type = EmbyItemType.Movie }])
            {
                var menu = ItemMenu.For(item);

                Assert.Equal(ItemCommand.Delete, menu[^1].Command);
                Assert.True(menu[^2].IsRule, "删除前面没有分隔线");
            }
        });
    }

    /// <summary>下载到设备落在哪儿、叫什么名字。</summary>
    private static void RegisterDownloadPlan()
    {
        Test("下载：文件名用条目自己那套说法，后缀跟着服务器上的文件走", () =>
        {
            var episode = new EmbyItem
            {
                Id = "e1",
                Name = "崛起",
                Type = EmbyItemType.Episode,
                SeriesName = "攻壳机动队",
                ParentIndexNumber = 1,
                IndexNumber = 2
            };

            var source = new MediaSource { Path = "/media/tv/Show/Show.S01E02.1080p.WEB-DL.x265.mkv", Container = "mkv" };
            Assert.Equal("攻壳机动队 S01E02 崛起.mkv", DownloadPlan.FileName(episode, source));
        });

        Test("下载：没有路径时后缀取容器的头一个", () =>
        {
            var film = new EmbyItem { Id = "m1", Name = "某片", Type = EmbyItemType.Movie };

            Assert.Equal("某片.mkv", DownloadPlan.FileName(film, new MediaSource { Container = "mkv,mka,webm" }));

            // 一样都问不出来就没有后缀 —— 猜一个错的（把 mkv 存成 mp4）比没有更糟。
            Assert.Equal("某片", DownloadPlan.FileName(film, new MediaSource()));
            Assert.Equal("某片", DownloadPlan.FileName(film, null));
        });

        Test("下载：容器名认不出来就当没有后缀，跑不出下载目录", () =>
        {
            // 服务器答的容器名是它说什么就是什么，而后缀是直接拼在文件名后头的 —— 名字那一半有 Safe() 挡着
            // 分隔符，容器这一半从前一个字都没检查过。一个 `..\..\x` 就能让影片写到下载目录外面去，而那一头
            // 的 File.Move 是 overwrite: true。
            var film = new EmbyItem { Id = "m1", Name = "某片", Type = EmbyItemType.Movie };
            const string root = @"D:\视频\Momoka";

            foreach (var hostile in (string[])[@"..\..\outside", "../../outside", "mkv/../x", "mkv:zone", "a b", "toolongextension", ""])
            {
                var name = DownloadPlan.FileName(film, new MediaSource { Container = hostile });

                Assert.Equal("某片", name, $"认不出来的容器名「{hostile}」不该变成后缀");

                var full = Path.GetFullPath(Path.Combine(root, name));
                Assert.True(
                    full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal),
                    $"落点必须还在下载目录里，实际是 {full}");
            }

            // 正常的那几种照旧认：一串里取头一个，大小写归一。
            Assert.Equal("某片.mkv", DownloadPlan.FileName(film, new MediaSource { Container = "MKV,mka" }));
            Assert.Equal("某片.mp4", DownloadPlan.FileName(film, new MediaSource { Container = " mp4 " }));
        });

        Test("下载：路径里的后缀也走同一条规矩", () =>
        {
            var film = new EmbyItem { Id = "m1", Name = "某片", Type = EmbyItemType.Movie };

            // 路径这一支本来就有「最多八个字母数字」这条，容器那一支现在和它共用一份。
            Assert.Equal("某片.mkv", DownloadPlan.FileName(film, new MediaSource { Path = @"\\nas\tv\Show.mkv" }));
            Assert.Equal(
                "某片.mp4",
                DownloadPlan.FileName(film, new MediaSource { Path = @"\\nas\tv\Show.verylongsuffix", Container = "mp4" }),
                "路径上那个后缀不合规矩时退到容器，而不是原样拼上去");
        });

        Test("下载：名字里 Windows 不认的字符换掉，连着的空白并成一个", () =>
        {
            var film = new EmbyItem { Id = "m1", Name = "谁?: 那个/人 <上>", Type = EmbyItemType.Movie };

            var name = DownloadPlan.FileName(film, new MediaSource { Container = "mp4" });
            Assert.Equal("谁 那个 人 上.mp4", name);
            foreach (var illegal in (char[])['\\', '/', ':', '*', '?', '"', '<', '>', '|'])
                Assert.DoesNotContain(illegal.ToString(), name);
        });

        Test("下载：名字全是不认的字符时退到条目 id", () =>
        {
            var film = new EmbyItem { Id = "abc123", Name = "??", Type = EmbyItemType.Movie };
            Assert.Equal("item-abc123", DownloadPlan.FileName(film, null));
        });

        Test("下载：末尾的点和空格去掉，长名字掐短", () =>
        {
            Assert.Equal("某片", DownloadPlan.Safe("某片... "));
            Assert.True(DownloadPlan.Safe(new string('长', 300)).Length <= 96);
        });

        Test("下载：一部剧和一季各落进自己的文件夹，单个文件落在根上", () =>
        {
            var root = Path.Combine("D:", "视频", "Momoka");

            var series = new EmbyItem { Id = "s1", Name = "攻壳机动队", Type = EmbyItemType.Series };
            Assert.Equal(Path.Combine(root, "攻壳机动队"), DownloadPlan.Folder(root, series));

            // 季用「剧名 第 1 季」：光一个「第 1 季」摆在视频目录里谁都认不出是哪部剧的。
            var season = new EmbyItem
            {
                Id = "n1",
                Name = "第 1 季",
                Type = EmbyItemType.Season,
                SeriesName = "攻壳机动队"
            };
            Assert.Equal(Path.Combine(root, "攻壳机动队 第 1 季"), DownloadPlan.Folder(root, season));

            var film = new EmbyItem { Id = "m1", Name = "某片", Type = EmbyItemType.Movie };
            Assert.Equal(root, DownloadPlan.Folder(root, film));
        });

        Test("下载：根目录就是视频文件夹底下那一个", () =>
        {
            Assert.Equal(Path.Combine("D:", "视频", "Momoka"), DownloadPlan.Root(Path.Combine("D:", "视频")));

            // 这台机器上问出来的那一个必须是绝对路径：相对路径会让影片落在程序自己的目录里。
            Assert.True(Path.IsPathFullyQualified(DownloadPlan.DefaultRoot), DownloadPlan.DefaultRoot);
        });
    }

    /// <summary>开了 MoviePilot 之后多出来的那一条「在 MoviePilot 搜索…版本」。</summary>
    private static void RegisterMoviePilot()
    {
        foreach (var fnNas in new[] { false, true })
            foreach (var enabled in new[] { false, true })
                Test($"独立版本搜索：{(fnNas ? "飞牛" : "Plex")}与MoviePilot可用性{enabled}", () =>
                {
                    var item = new EmbyItem { Id = "cross-server", Type = EmbyItemType.Series, Name = "测试番剧" };
                    var rows = ItemMenu.For(item, moviePilotEnabled: enabled, animeGenre: true, fnNas: fnNas, plex: !fnNas);
                    Assert.Equal(enabled, rows.Any(row => row.Command == ItemCommand.MoviePilotVersions));
                    if (enabled)
                        Assert.True(rows.Single(row => row.Command == ItemCommand.MoviePilotVersions).Children!
                            .Any(row => row.Command == ItemCommand.AniBtVersions));
                    Assert.False(rows.Any(row => row.Command is ItemCommand.MoviePilotReorganize or ItemCommand.AniBtScrape
                        or ItemCommand.MoviePilotReorganizeMenu));
                    Assert.True(ItemMenu.Supports(ItemCommand.MoviePilotVersions, false, fnNas, !fnNas));
                    Assert.True(ItemMenu.Supports(ItemCommand.AniBtVersions, false, fnNas, !fnNas));
                    Assert.False(ItemMenu.Supports(ItemCommand.AniBtScrape, false, fnNas, !fnNas));
                });

        Test("更多菜单：「重新整理」收齐手动整理、智能整理和 AniBT 识别", () =>
        {
            var episode = new EmbyItem { Id = "e1", Name = "第一集", Type = EmbyItemType.Episode, Genres = ["动画"] };
            var menu = ItemMenu.For(episode, moviePilotEnabled: true,
                moviePilotManagementAvailable: true, moviePilotSmartAvailable: true);

            var reorganize = menu.Single(row => row.Command == ItemCommand.MoviePilotReorganizeMenu);
            Assert.Equal("重新整理", reorganize.Label);
            Assert.True(reorganize.Children!.Select(row => row.Command!.Value).SequenceEqual(new[]
            {
                ItemCommand.MoviePilotReorganize, ItemCommand.MoviePilotSmartReorganize, ItemCommand.AniBtScrape
            }));
            Assert.True(reorganize.Children!.Select(row => row.Label)
                .SequenceEqual(new[] { "手动整理…", "智能整理", "AniBT 识别" }));

            // 三条都进了子菜单，顶层不再单摆；搜索在前、整理居中、删除范围收尾。
            Assert.False(menu.Any(row => row.Command is ItemCommand.MoviePilotReorganize
                or ItemCommand.MoviePilotSmartReorganize or ItemCommand.AniBtScrape), "整理入口仍留在顶层");
            var rows = menu.ToList();
            var index = rows.IndexOf(reorganize);
            Assert.Equal(ItemCommand.MoviePilotVersions, rows[index - 1].Command);
            Assert.Equal(ItemCommand.MoviePilotMediaManagement, rows[index + 1].Command);
        });

        Test("更多菜单：「重新整理」只列本次可用的条目，一条都没有时整组收起", () =>
        {
            // 电影不是动画，也没有管理权限：组里只有手动整理。
            var movie = new EmbyItem { Id = "m1", Name = "某片", Type = EmbyItemType.Movie, Genres = ["剧情"] };
            var onlyManual = ItemMenu.For(movie, moviePilotEnabled: true)
                .Single(row => row.Command == ItemCommand.MoviePilotReorganizeMenu);
            Assert.True(onlyManual.Children!.Select(row => row.Command!.Value)
                .SequenceEqual(new[] { ItemCommand.MoviePilotReorganize }));

            var series = new EmbyItem { Id = "s1", Name = "某剧", Type = EmbyItemType.Series, Genres = ["剧情"] };

            // 飞牛和 Plex 不提供手动整理；智能整理有权限时仍要能进来。
            foreach (var menu in new[]
            {
                ItemMenu.For(series, moviePilotEnabled: true, fnNas: true,
                    moviePilotManagementAvailable: true, moviePilotSmartAvailable: true),
                ItemMenu.For(series, moviePilotEnabled: true, plex: true,
                    moviePilotManagementAvailable: true, moviePilotSmartAvailable: true)
            })
            {
                var group = menu.Single(row => row.Command == ItemCommand.MoviePilotReorganizeMenu);
                Assert.True(group.Children!.Select(row => row.Command!.Value)
                    .SequenceEqual(new[] { ItemCommand.MoviePilotSmartReorganize }));
            }

            // 手动整理被来源挡掉、管理权限也没开：组里没有内容，顶层不出现空的「重新整理」。
            foreach (var menu in new[]
            {
                ItemMenu.For(series, moviePilotEnabled: true, fnNas: true),
                ItemMenu.For(series, moviePilotEnabled: true, plex: true)
            })
                Assert.False(menu.Any(row => row.Command == ItemCommand.MoviePilotReorganizeMenu), "空组仍在顶层");
        });

        Test("更多菜单：AniBT 关闭保留重整分组、管理权限及普通版本搜索", () =>
        {
            foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
            {
                var item = new EmbyItem { Type = EmbyItemType.Episode, Genres = ["动画"] };
                IReadOnlyList<ItemMenuEntry> Menu(bool enabled) => ItemMenu.For(item, moviePilotEnabled: true,
                    jellyfin: kind == MediaServerKind.Jellyfin, fnNas: kind == MediaServerKind.FnNas,
                    plex: kind == MediaServerKind.Plex, moviePilotManagementAvailable: true,
                    moviePilotSmartAvailable: true, aniBtEnabled: enabled);
                var enabled = Menu(true);
                var disabled = Menu(false);
                var commands = disabled.SelectMany(row => new[] { row.Command }.Concat(
                    row.Children?.Select(child => child.Command) ?? []));
                Assert.False(commands.Any(command => command is ItemCommand.AniBtScrape or ItemCommand.AniBtVersions));
                var reorganize = disabled.Single(row => row.Command == ItemCommand.MoviePilotReorganizeMenu);
                Assert.True(reorganize.Children!.Any(row => row.Command == ItemCommand.MoviePilotSmartReorganize));
                Assert.True(disabled.Any(row => row.Command == ItemCommand.MoviePilotMediaManagement));
                var versions = disabled.Single(row => row.Command == ItemCommand.MoviePilotVersions);
                Assert.Null(versions.Children);
                Assert.Equal(enabled.Single(row => row.Command == ItemCommand.MoviePilotReorganizeMenu).Children!
                    .Count(row => row.Command != ItemCommand.AniBtScrape), reorganize.Children!.Count);
            }
        });
        Test("更多菜单：没开 MoviePilot 时谁都没有「搜索其他版本」那一条", () =>
        {
            foreach (var item in (EmbyItem[])[
                new() { Id = "m1", Type = EmbyItemType.Movie },
                new() { Id = "s1", Type = EmbyItemType.Series },
                Resuming()])
                Assert.DoesNotContain("搜索其他版本", Labels(item));
        });

        Test("更多菜单：开了 MoviePilot，电影和剧上各有一条「搜索其他版本」", () =>
        {
            Assert.Contains("搜索其他版本", LabelsMp(new EmbyItem { Id = "m1", Type = EmbyItemType.Movie }));
            Assert.Contains("搜索其他版本", LabelsMp(new EmbyItem { Id = "s1", Type = EmbyItemType.Series }));
        });

        Test("更多菜单：季和集也是同一句「搜索其他版本」（不分本季本集）", () =>
        {
            Assert.Contains("搜索其他版本", LabelsMp(new EmbyItem { Id = "n1", Type = EmbyItemType.Season }));
            Assert.Contains("搜索其他版本", LabelsMp(Resuming()));
        });

        Test("更多菜单：合集、媒体库、演职人员上没有「搜索其他版本」那一条", () =>
        {
            foreach (var type in (string[])[EmbyItemType.BoxSet, EmbyItemType.CollectionFolder, EmbyItemType.Person])
                Assert.DoesNotContain("搜索其他版本", LabelsMp(new EmbyItem { Id = "x", Type = type }));
        });

        Test("更多菜单：开了 MoviePilot 也不打乱形状——删除仍是最后一条、没有两条挨着的分隔线", () =>
        {
            foreach (var item in (EmbyItem[])[
                Resuming(),
                new() { Id = "s1", Type = EmbyItemType.Series },
                new() { Id = "m1", Type = EmbyItemType.Movie },
                new() { Id = "n1", Type = EmbyItemType.Season }])
            {
                var menu = ItemMenu.For(item, moviePilotEnabled: true);

                Assert.False(menu[0].IsRule, $"{item.Type} 的菜单以分隔线开头");
                Assert.False(menu[^1].IsRule, $"{item.Type} 的菜单以分隔线结尾");
                for (var index = 1; index < menu.Count; index++)
                    Assert.False(menu[index].IsRule && menu[index - 1].IsRule, $"{item.Type} 有两条挨着的分隔线");
            }

            var film = ItemMenu.For(new EmbyItem { Id = "m1", Type = EmbyItemType.Movie }, moviePilotEnabled: true);
            Assert.Equal(ItemCommand.Delete, film[^1].Command);
        });
    }

    /// <summary>菜单的宽度：中文措辞压到七个字以内，品牌名不受这条限制。</summary>
    private static void RegisterWording()
    {
        Test("更多菜单：中文项都在七个字以内", () =>
        {
            foreach (var menu in WordingMenus())
            {
                foreach (var row in menu.Where(row => !row.IsRule))
                {
                    if (row.Children is { } children)
                        foreach (var child in children)
                        {
                            // 用户截图指定四种完整删除范围，必须写清源／媒体库文件，不能为七字上限省掉破坏范围。
                            if (child.Command is ItemCommand.MoviePilotDeleteRecord or ItemCommand.MoviePilotDeleteSource
                                or ItemCommand.MoviePilotDeleteDestination or ItemCommand.MoviePilotDeleteAll) continue;
                            AssertShort(child.Label);
                        }
                    AssertShort(row.Label);
                }
            }

            static void AssertShort(string label)
            {
                // 品牌名（MoviePilot、AniBT）不按汉字算；中文项连省略号一起不超过七个字。
                if (label.Any(ch => ch is not '…' && (ch < '\u4e00' || ch > '\u9fff'))) return;
                Assert.True(label.Length <= 7, $"「{label}」超过七个字");
            }
        });
    }

    /// <summary>每一类条目、每一种服务器和 MoviePilot 开关各取一张菜单，覆盖所有会出现的文案。</summary>
    private static IEnumerable<IReadOnlyList<ItemMenuEntry>> WordingMenus()
    {
        yield return ItemMenu.For(Resuming());
        yield return ItemMenu.For(new EmbyItem { Id = "s1", Type = EmbyItemType.Series });
        yield return ItemMenu.For(new EmbyItem { Id = "n1", Type = EmbyItemType.Season });
        yield return ItemMenu.For(new EmbyItem { Id = "m1", Type = EmbyItemType.Movie });
        yield return ItemMenu.For(new EmbyItem { Id = "b1", Type = EmbyItemType.BoxSet });
        yield return ItemMenu.For(new EmbyItem { Id = "l1", Type = EmbyItemType.CollectionFolder });
        yield return ItemMenu.For(new EmbyItem { Id = "p1", Type = EmbyItemType.Person });
        yield return ItemMenu.For(Resuming(), moviePilotEnabled: true);
        yield return ItemMenu.For(Resuming(), moviePilotEnabled: true, moviePilotManagementAvailable: true, moviePilotSmartAvailable: true);
        yield return ItemMenu.For(new EmbyItem { Id = "a1", Type = EmbyItemType.Movie, Genres = ["动画"] },
            moviePilotEnabled: true, animeGenre: true);
        yield return ItemMenu.For(new EmbyItem { Id = "j1", Type = EmbyItemType.Series }, jellyfin: true);
        yield return ItemMenu.For(new EmbyItem { Id = "f1", Type = EmbyItemType.Movie }, fnNas: true);
    }

    /// <summary>继续观看那一排上的一张卡：一集看了三成，没看完。</summary>
    private static EmbyItem Resuming() => new()
    {
        Id = "e1",
        Name = "第二集",
        Type = EmbyItemType.Episode,
        SeriesId = "s1",
        SeriesName = "某剧",
        RunTimeTicks = 6000_000_000,
        UserData = new EmbyUserData { PlaybackPositionTicks = 1800_000_000, PlayedPercentage = 30 }
    };

    private static string Labels(EmbyItem item) =>
        string.Join(" | ", ItemMenu.For(item).Select(row => row.IsRule ? "──" : row.Label));

    private static string Labels(IReadOnlyList<ItemMenuEntry> menu) =>
        string.Join(" | ", menu.Select(row => row.IsRule ? "──" : row.Label));

    private static string LabelsMp(EmbyItem item) =>
        string.Join(" | ", ItemMenu.For(item, moviePilotEnabled: true).Select(row => row.IsRule ? "──" : row.Label));

    private static string JellyfinLabels(EmbyItem item) =>
        string.Join(" | ", ItemMenu.For(item, jellyfin: true)
            .Where(row => !row.IsRule)
            .Select(row => row.Label));
}
