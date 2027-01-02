using Momoka.Emby;
using Momoka.Media;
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
        RegisterWebMenus();
        RegisterResume();
        RegisterSeries();
        RegisterMovie();
        RegisterShape();
        RegisterMultiSelect();
        RegisterWording();
        RegisterMoviePilot();
        RegisterDownloadPlan();
        RegisterJellyfin();
        RegisterEmbyAlignment();
    }

    private static void RegisterWebMenus()
    {
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas })
        {
            Test($"{kind} 网页菜单：电影、单集、剧季在未看、断点和已看时的观看与收藏行", () =>
            {
                var profile = ServerCapabilitiesProfile.For(kind);
                foreach (var type in new[] { EmbyItemType.Movie, EmbyItemType.Episode, EmbyItemType.Series, EmbyItemType.Season })
                    foreach (var played in new[] { false, true })
                        foreach (var ticks in new[] { 0L, 1800_000_000L })
                            foreach (var detail in new[] { false, true })
                            {
                                var item = new EmbyItem
                                {
                                    Id = "item",
                                    Type = type,
                                    ChildCount = 10,
                                    RunTimeTicks = 6000_000_000,
                                    UserData = new() { Played = played, IsFavorite = played, PlaybackPositionTicks = ticks, UnplayedItemCount = 4 }
                                };
                                var menu = ItemMenu.ForDisplay(ItemMenu.For(item, profile, listContext: !detail), item, detail, kind);
                                var marks = menu.Where(r => r.Command is ItemCommand.MarkPlayed or ItemCommand.MarkUnplayed).ToArray();
                                var favorites = menu.Where(r => r.Command is ItemCommand.Favorite or ItemCommand.Unfavorite).ToArray();
                                if (kind == MediaServerKind.Emby)
                                {
                                    Assert.Equal(played ? ItemCommand.MarkUnplayed : ItemCommand.MarkPlayed, marks.Single().Command);
                                    if (type == EmbyItemType.Season) Assert.Equal(0, favorites.Length);
                                    else Assert.Equal(played ? ItemCommand.Unfavorite : ItemCommand.Favorite, favorites.Single().Command);
                                }
                                else
                                {
                                    Assert.Equal(0, marks.Length);
                                    Assert.Equal(0, favorites.Length);
                                }
                                Assert.False(menu.Any(row => row.Command == ItemCommand.HideFromResume));
                                if (kind == MediaServerKind.Jellyfin && detail)
                                    Assert.False(menu.Any(row => row.Command is ItemCommand.Shuffle or ItemCommand.PlayAllFromHere));
                            }
            });
        }

        Test("Emby 网页菜单：相同断点只在继续观看给出移出，普通卡和详情不继承", () =>
        {
            var item = Resuming();
            foreach (var resume in new[] { false, true })
            {
                var plan = ItemMenu.For(item, allowResumeRemoval: resume);
                Assert.Equal(resume, ItemMenu.ForDisplay(plan, item).Any(row => row.Command == ItemCommand.HideFromResume));
                Assert.False(ItemMenu.ForDisplay(plan, item, detail: true).Any(row => row.Command == ItemCommand.HideFromResume));
            }
        });

        Test("Jellyfin 网页菜单：详情主项无随机，子卡保留，选择和加入集合在同一组", () =>
        {
            var item = new EmbyItem { Id = "series", Type = EmbyItemType.Series, IsFolder = true };
            var plan = ItemMenu.For(item, jellyfin: true, canSelect: true);
            var card = ItemMenu.ForDisplay(plan, item, source: MediaServerKind.Jellyfin);
            Assert.Contains("随机播放 | ── | 多选 | 加入集合", Labels(card));
            var detail = ItemMenu.ForDisplay(ItemMenu.For(item, jellyfin: true), item, true, MediaServerKind.Jellyfin);
            Assert.False(detail.Any(row => row.Command is ItemCommand.Shuffle or ItemCommand.ScanLibrary or ItemCommand.ViewMissingEpisodes));
        });
    }

    private static void RegisterMultiSelect()
    {
        Test("封面菜单：Emby 多选单独成组，Jellyfin 多选排在组织组首行", () =>
        {
            var item = Resuming();
            foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin })
            {
                var profile = ServerCapabilitiesProfile.For(kind);
                var menu = ItemMenu.For(item, profile, listContext: true, canQueue: true, canSelect: true).ToList();
                var selection = menu.Single(row => row.IsMultiSelect);
                Assert.Equal("多选", selection.Label);
                Assert.True(selection.Command is null && !selection.IsRule);
                var index = menu.IndexOf(selection);
                var visible = ItemMenu.ForDisplay(menu, item, source: kind).ToList();
                var selected = visible.IndexOf(selection);
                Assert.True(selected > 0 && visible[selected - 1].IsRule);
                if (kind == MediaServerKind.Emby)
                {
                    Assert.Equal(ItemCommand.MarkPlayed, visible[selected - 2].Command);
                    Assert.True(visible[selected + 1].IsRule);
                    Assert.Equal(ItemCommand.Download, visible[selected + 2].Command);
                    menu.RemoveRange(index, 2);
                }
                else
                {
                    Assert.Equal(ItemCommand.PlayNext, visible[selected - 2].Command);
                    Assert.Equal(ItemCommand.AddToCollection, visible[selected + 1].Command);
                    menu.RemoveAt(index);
                }
                var original = ItemMenu.For(item, profile, listContext: true, canQueue: true);
                Assert.True(original.SequenceEqual(menu), "关闭多选后其余行与分隔线完全不变");
            }
        });

        Test("封面菜单：用户状态和组织段都为空时，多选可以收尾或独占菜单", () =>
        {
            var library = new EmbyItem { Id = "live", Type = EmbyItemType.CollectionFolder, CollectionType = "livetv" };
            var denied = new ItemMenuPermissions(IsAdministrator: false);
            Assert.Equal("打开 | ── | 多选", Labels(ItemMenu.For(library, permissions: denied, canSelect: true)));
            Assert.Equal("多选", Labels(ItemMenu.For(library, permissions: denied, self: true, canSelect: true)));
            Assert.Equal("打开", Labels(ItemMenu.For(library, permissions: denied)));
        });

        Test("封面菜单：Plex 能力返回前后和飞牛均按页面资格决定是否置顶多选", () =>
        {
            var item = Resuming();
            var plex = ServerCapabilitiesProfile.For(MediaServerKind.Plex);
            foreach (var snapshot in new[] { null, PlexMenuCapabilities.None })
            {
                var menu = ItemMenu.For(item, plex, plexMenu: snapshot, canSelect: true);
                Assert.True(menu[0].IsMultiSelect && menu[1].IsRule);
                Assert.True(menu.Skip(2).SequenceEqual(ItemMenu.For(item, plex, plexMenu: snapshot)));
            }
            var fnNas = ServerCapabilitiesProfile.For(MediaServerKind.FnNas);
            var original = ItemMenu.For(item, fnNas);
            Assert.False(original.Any(row => row.IsMultiSelect));
            var selectable = ItemMenu.For(item, fnNas, canSelect: true);
            Assert.True(selectable[0].IsMultiSelect && selectable[1].IsRule);
            Assert.True(selectable.Skip(2).SequenceEqual(original));
        });
    }

    private static void RegisterJellyfin()
    {
        Test("Jellyfin 更多菜单：观看与收藏独立于更多，保留媒体操作", () =>
        {
            var item = Resuming();
            item.MediaType = "Video";
            var emby = ItemMenu.For(item, allowResumeRemoval: true).Where(row => !row.IsRule).Select(row => row.Command).ToArray();
            var jellyfin = ItemMenu.For(item, jellyfin: true).Where(row => !row.IsRule).Select(row => row.Command).ToArray();
            Assert.False(jellyfin.Contains(ItemCommand.HideFromResume));
            // Jellyfin 分支：Emby 专属的媒体信息、打开所属季与合集遗漏项不出现；
            // 「从这里开始播放」两边网页端都有，不算 Emby 专属。
            foreach (var embyOnly in (ItemCommand[])[
                ItemCommand.HideFromResume, ItemCommand.Convert,
                ItemCommand.OpenSeason, ItemCommand.MediaInfo,
                ItemCommand.ViewMissingItems])
            {
                Assert.False(jellyfin.Contains(embyOnly), $"Jellyfin 不该出现 Emby 专属命令 {embyOnly}");
                Assert.False(ItemMenu.Supports(embyOnly, jellyfin: true), $"{embyOnly} 在 Jellyfin 不受支持");
            }
            // Jellyfin 网页端的「从这里开始播放」紧跟「播放」，「媒体信息」排在刷新之前，观看按钮保留命令能力。
            Assert.Equal(ItemCommand.PlayAllFromHere, jellyfin[Array.IndexOf(jellyfin, ItemCommand.Play) + 1]);
            Assert.True(jellyfin.Contains(ItemCommand.MoreMediaInfo));
            Assert.True(ItemMenu.Supports(ItemCommand.PlayFromBeginning, jellyfin: true));
            Assert.True(ItemMenu.Supports(ItemCommand.PlayAllFromHere, jellyfin: true));
            Assert.True(ItemMenu.Supports(ItemCommand.AppendToQueue, jellyfin: true));
            Assert.True(ItemMenu.Supports(ItemCommand.PlayNext, jellyfin: true));
            Assert.False(jellyfin.Contains(ItemCommand.AppendToQueue) || jellyfin.Contains(ItemCommand.PlayNext));
            Assert.True(ItemMenu.Supports(ItemCommand.MoreMediaInfo, jellyfin: true));
            Assert.True(ItemMenu.Supports(ItemCommand.DownloadAll, jellyfin: true));
            Assert.False(jellyfin.Contains(ItemCommand.MarkUnplayed));
            Assert.False(ItemMenu.Supports(ItemCommand.HideFromResume, jellyfin: true));
            Assert.True(ItemMenu.Supports(ItemCommand.MarkUnplayed, jellyfin: true));
            Assert.True(emby.Contains(ItemCommand.HideFromResume));
            Assert.False(ItemMenu.For(new EmbyItem { Id = "s", Type = EmbyItemType.Series }, jellyfin: true)
                .Any(row => row.Command == ItemCommand.ViewMissingEpisodes));
            Assert.Equal(1800_000_000L, item.ResumeTicks);
        });

        Test("Jellyfin 更多菜单：保留识别，不显示 Emby 遗漏集或整机扫库", () =>
        {
            var series = new EmbyItem { Id = "series", Type = EmbyItemType.Series };
            var menu = ItemMenu.For(series, jellyfin: true);
            Assert.False(menu.Any(row => row.Command is ItemCommand.ViewMissingEpisodes or ItemCommand.ScanLibrary));
            Assert.True(menu.Any(row => row.Command == ItemCommand.Identify));
            Assert.False(menu[0].IsRule || menu[^1].IsRule);
            for (var index = 1; index < menu.Count; index++) Assert.False(menu[index - 1].IsRule && menu[index].IsRule);
        });

        Test("Jellyfin 更多菜单：媒体库卡片照 Jellyfin Web 给出播放、列表与管理入口", () =>
        {
            // Jellyfin Web 10.10.7 的 itemContextMenu：CollectionFolder 有播放、随机播放、加入播放列表、
            // 编辑元数据、修改图片和刷新元数据（对库走扫描模式）。canMarkPlayed 不含 CollectionFolder，
            // 库卡不额外提供全服务器扫描。
            var labels = JellyfinLabels(new EmbyItem
            {
                Id = "lib1",
                Type = EmbyItemType.CollectionFolder,
                CollectionType = "movies"
            });

            Assert.Equal(
                "播放 | 随机播放 | 打开 | 加入播放列表… | 编辑元数据 | 修改图片 | 刷新元数据",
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
                CanDownload = true,
                CanDelete = true,
                RunTimeTicks = 6000_000_000
            };
            Assert.Equal(
                "播放 | 从这里开始播放 | 详细信息 | 加入集合 | 加入播放列表… | 下载 | 删除媒体 | 编辑元数据 | 修改图片 | 修改字幕 | 刮削元数据 | 媒体信息 | 刷新元数据",
                JellyfinLabels(movie));
            Assert.Equal("删除系列", ItemMenu.For(new EmbyItem { Id = "s", Type = EmbyItemType.Series, CanDelete = true }, jellyfin: true)
                .Single(row => row.Command == ItemCommand.Delete).Label);
            Assert.Equal("删除剧集", ItemMenu.For(new EmbyItem { Id = "e", Type = EmbyItemType.Episode, CanDelete = true }, jellyfin: true)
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
        Test("更多菜单：继续观看卡区分标记已看和从列表移除", () =>
        {
            var labels = Labels(ItemMenu.For(Resuming(), allowResumeRemoval: true));

            foreach (var wanted in (string[])[
                "添加到合集…",
                "添加到收藏",
                "下载到设备",
                "编辑元数据…",
                "修改封面图…",
                "搜索字幕…",
                "从头播放",
                "媒体信息",
                "标记为已观看",
                "刷新元数据",
                "从继续观看移除",
                "打开所属剧集",
                "删除"])
                Assert.Contains(wanted, labels);
            // 单集不是文件夹，Emby 网页端不摆扫描；整机「重新扫描媒体库」不再出现在 Emby 菜单。
            Assert.DoesNotContain("重新扫描媒体库", labels);
            Assert.DoesNotContain("扫描媒体库文件", labels);
        });

        Test("更多菜单：Emby 看到一半仍按 Played 给出一条标记，移出另列", () =>
        {
            var item = Resuming();
            var labels = Labels(ItemMenu.For(item, allowResumeRemoval: true));
            Assert.Contains("标记为已观看", labels);
            Assert.DoesNotContain("标记为未观看", labels);
            Assert.Contains("── | 从继续观看移除", labels);
            Assert.Equal(1800_000_000L, item.ResumeTicks);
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
                "从头播放",
                "随机播放",
                "扫描媒体库文件",
                "删除"])
                Assert.Contains(wanted, labels);
            Assert.DoesNotContain("重新扫描媒体库", labels);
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

            foreach (var hidden in (string[])["识别", "刷新元数据", "扫描媒体库文件", "重新扫描媒体库", "编辑元数据…", "修改封面图…"])
                Assert.DoesNotContain(hidden, labels);
            foreach (var kept in (string[])["立即播放", "标记为已观看", "添加到收藏", "删除", "媒体信息"])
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
                "媒体信息",
                "删除"])
                Assert.Contains(wanted, labels);
            // 电影不是文件夹：没有扫描行，也没有整机扫描。
            Assert.DoesNotContain("重新扫描媒体库", labels);
            Assert.DoesNotContain("扫描媒体库文件", labels);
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

        Test("更多菜单：转换仅Emby明确授权且支持的影视类型可用，未知权限不露出入口", () =>
        {
            foreach (var type in new[] { EmbyItemType.CollectionFolder, EmbyItemType.Movie, EmbyItemType.Series,
                EmbyItemType.Season, EmbyItemType.Episode, EmbyItemType.Video, EmbyItemType.Folder,
                EmbyItemType.BoxSet, EmbyItemType.Playlist, EmbyItemType.Person, EmbyItemType.Audio })
                foreach (var allowed in new bool?[] { null, false, true })
                    foreach (var administrator in new bool?[] { null, false, true })
                        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
                        {
                            var item = new EmbyItem { Id = "item", Type = type, CollectionType = "movies", IsFolder = true };
                            var supported = type is EmbyItemType.CollectionFolder or EmbyItemType.Movie or EmbyItemType.Series
                                or EmbyItemType.Season or EmbyItemType.Episode or EmbyItemType.Video;
                            var permissions = new ItemMenuPermissions(IsAdministrator: administrator, CanConvertMedia: allowed);
                            var rows = ItemMenu.For(item, jellyfin: kind == MediaServerKind.Jellyfin,
                                fnNas: kind == MediaServerKind.FnNas, plex: kind == MediaServerKind.Plex, permissions: permissions);
                            var expected = kind == MediaServerKind.Emby && allowed == true && supported;
                            Assert.Equal(expected, rows.Any(row => row.Command is ItemCommand.Convert),
                                $"{kind}/{type}/管理员{administrator}/转换授权{allowed}");
                            var display = ItemMenu.ForDisplay(rows, item);
                            Assert.Equal(expected, display.Any(row => row.Command is ItemCommand.Convert), "显示过滤不改变转换授权");
                            if (expected) Assert.Equal("转换…", display.Single(row => row.Command is ItemCommand.Convert).Label);
                        }
        });
        Test("更多菜单：Emby影视库含混合库可转换，音乐合集和直播库不提供转换", () =>
        {
            foreach (var collection in new string?[] { null, "", "mixed", "movies", "tvshows", "homevideos", "music", "musicvideos", "boxsets", "playlists", "livetv", "books", "games" })
            {
                var library = new EmbyItem { Id = "library", Type = EmbyItemType.CollectionFolder, CollectionType = collection };
                var rows = ItemMenu.For(library, permissions: new(CanConvertMedia: true));
                var expected = collection is null or "" or "mixed" or "movies" or "tvshows" or "homevideos";
                Assert.Equal(expected, rows.Any(row => row.Command is ItemCommand.Convert), collection ?? "null");
            }
        });
        Test("更多菜单：Emby非媒体条目和虚拟视频拒绝转换入口", () =>
        {
            foreach (var item in new[]
            {
                new EmbyItem { Type = EmbyItemType.Movie },
                new EmbyItem { Id = "movie", Type = EmbyItemType.Movie, LocationType = "Virtual" },
                new EmbyItem { Id = "book", Type = EmbyItemType.Video, MediaType = "Book" },
                new EmbyItem { Id = "photo", Type = EmbyItemType.Video, MediaType = "Photo" },
                new EmbyItem { Id = "game", Type = EmbyItemType.Video, MediaType = "Game" },
                new EmbyItem { Id = "audio", Type = EmbyItemType.Video, MediaType = "Audio" }
            })
                Assert.False(ItemMenu.For(item, permissions: new(CanConvertMedia: true))
                    .Any(row => row.Command is ItemCommand.Convert), item.Id);
        });
        Test("更多菜单：媒体库卡片保留播放与管理操作", () =>
        {
            // 转换另按明确授权提供；其余库卡命令和分组保留，多选继续由库页工具栏提供。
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

        Test("更多菜单：飞牛人物没有收藏，管理员可编辑元数据，无 trim_id 时不给刷新", () =>
        {
            var labels = string.Join(" | ", ItemMenu.For(new EmbyItem { Id = "p1", Type = EmbyItemType.Person }, fnNas: true)
                .Where(row => !row.IsRule)
                .Select(row => row.Label));

            Assert.Contains("打开", labels);
            Assert.DoesNotContain("收藏", labels);
            Assert.Contains("编辑元数据", labels);
            Assert.DoesNotContain("刷新元数据", labels);

            var matched = string.Join(" | ", ItemMenu.For(new EmbyItem { Id = "p1", Type = EmbyItemType.Person, FnNasTrimId = "trim-1" }, fnNas: true)
                .Where(row => !row.IsRule)
                .Select(row => row.Label));
            Assert.Contains("刷新元数据", matched);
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

    /// <summary>
    /// Emby 分支对照 Emby Web 26.0.60 的矩阵：条目类型 × 权限组合 × 列表/队列/版本上下文。
    /// 钉住菜单形状、新行判据、Allows/Supports 一致性与每条中文 ≤7 字。
    /// </summary>
    private static void RegisterEmbyAlignment()
    {
        Test("Emby 矩阵：全部条目类型 × 权限组合的菜单形状与 Allows/Supports 一致", () =>
        {
            var types = new[]
            {
                EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Season, EmbyItemType.Episode,
                EmbyItemType.BoxSet, EmbyItemType.Folder, EmbyItemType.CollectionFolder
            };
            var combos = new ItemMenuPermissions[]
            {
                default,
                new(IsAdministrator: true),
                new(IsAdministrator: false),
                new(IsAdministrator: true, CanDownload: false, CanDeleteContent: false, CanManageSubtitles: false, CanManageCollections: false),
                new(IsAdministrator: false, CanDownload: true, CanDeleteContent: true, CanManageSubtitles: true),
                new(IsAdministrator: false, CanManageCollections: true),
                new(IsAdministrator: null, CanDownload: false, CanDeleteContent: false, CanManageSubtitles: null, CanManageCollections: null)
            };

            foreach (var type in types)
                foreach (var permissions in combos)
                    foreach (var listContext in new[] { false, true })
                        foreach (var canQueue in new[] { false, true })
                        {
                            var item = Sample(type);
                            var menu = ItemMenu.For(item, permissions: permissions, listContext: listContext, canQueue: canQueue);
                            var rows = menu.Where(row => !row.IsRule).ToList();

                            Assert.True(rows.Count > 0, $"{type} 的菜单是空的");
                            Assert.False(menu[0].IsRule, $"{type} 的菜单以分隔线开头");
                            Assert.False(menu[^1].IsRule, $"{type} 的菜单以分隔线结尾");
                            for (var index = 1; index < menu.Count; index++)
                                Assert.False(menu[index].IsRule && menu[index - 1].IsRule, $"{type} 有两条挨着的分隔线");

                            var commands = rows.Select(row => row.Command!.Value).ToList();
                            Assert.Equal(commands.Count, commands.Distinct().Count(), $"{type} 有重复命令");
                            foreach (var row in rows)
                            {
                                Assert.True(ItemMenu.Allows(row.Command!.Value, permissions, MediaServerKind.Emby, item),
                                    $"{type}/{row.Command} 出现在菜单上，但 Allows 说不行");
                                Assert.True(ItemMenu.Supports(row.Command.Value, false, false, false),
                                    $"{type}/{row.Command} 出现在菜单上，但 Supports 说不行");
                                Assert.True(row.Label.Length <= 7 || row.Label.Any(ch => ch < '\u4e00' || ch > '\u9fff'),
                                    $"「{row.Label}」超过七个字");
                            }

                            // 列表/队列两行只在该上下文出现。
                            Assert.Equal(listContext && type != EmbyItemType.CollectionFolder, commands.Contains(ItemCommand.PlayAllFromHere));
                            Assert.Equal(canQueue && item.IsPlayable, commands.Contains(ItemCommand.PlayNext));
                            Assert.Equal(canQueue && item.IsPlayable, commands.Contains(ItemCommand.AppendToQueue));
                            if (commands.Contains(ItemCommand.Delete) && commands.Contains(ItemCommand.RefreshMetadata))
                                Assert.True(commands.IndexOf(ItemCommand.Delete) < commands.IndexOf(ItemCommand.RefreshMetadata));
                        }
        });

        Test("Emby 矩阵：从头播放只看 Series 或续播进度，不落在合集、文件夹与媒体库", () =>
        {
            Assert.Contains("从头播放", Labels(new EmbyItem { Id = "s", Type = EmbyItemType.Series }));
            Assert.Contains("从头播放", Labels(Resuming()));
            Assert.Contains("从头播放", Labels(new EmbyItem
            {
                Id = "m",
                Type = EmbyItemType.Movie,
                UserData = new EmbyUserData { PlaybackPositionTicks = 100 }
            }));
            Assert.DoesNotContain("从头播放", Labels(new EmbyItem { Id = "m", Type = EmbyItemType.Movie }));
            Assert.DoesNotContain("从头播放", Labels(new EmbyItem { Id = "b", Type = EmbyItemType.BoxSet }));
            Assert.DoesNotContain("从头播放", Labels(new EmbyItem { Id = "f", Type = EmbyItemType.Folder }));
            Assert.DoesNotContain("从头播放", Labels(new EmbyItem { Id = "lib", Type = EmbyItemType.CollectionFolder, CollectionType = "movies" }));
        });

        Test("Emby 矩阵：从这里播放只在列表上下文出现，且紧跟播放组", () =>
        {
            var movie = new EmbyItem { Id = "m", Type = EmbyItemType.Movie };
            Assert.DoesNotContain("从这里播放", Labels(ItemMenu.For(movie)));
            var rows = ItemMenu.For(movie, listContext: true).Where(row => !row.IsRule).Select(row => row.Command!.Value).ToList();
            Assert.True(rows.Contains(ItemCommand.PlayAllFromHere));
            Assert.True(rows.IndexOf(ItemCommand.PlayAllFromHere) > rows.IndexOf(ItemCommand.Play));
            Assert.True(rows.IndexOf(ItemCommand.PlayAllFromHere) < rows.IndexOf(ItemCommand.MarkPlayed));

            // 队列两行并进播放组，位于「从这里播放」之后、「标记为已观看」之前，不再挂在菜单末尾。
            var queued = ItemMenu.For(movie, listContext: true, canQueue: true).Where(row => !row.IsRule).Select(row => row.Command!.Value).ToList();
            Assert.True(queued.IndexOf(ItemCommand.AppendToQueue) > queued.IndexOf(ItemCommand.PlayAllFromHere));
            Assert.True(queued.IndexOf(ItemCommand.PlayNext) > queued.IndexOf(ItemCommand.AppendToQueue));
            Assert.True(queued.IndexOf(ItemCommand.PlayNext) < queued.IndexOf(ItemCommand.MarkPlayed));

            // 类型排除项（网页端 playAllFromHere 不摆这些）。
            foreach (var type in (string[])["Program", "Recording", "TvChannel", "Chapter"])
            {
                var excluded = new EmbyItem { Id = "x", Type = type, IsFolder = false };
                Assert.DoesNotContain("从这里播放", Labels(ItemMenu.For(excluded, listContext: true)), $"{type} 不该有从这里播放");
                Assert.False(ItemMenu.Allows(ItemCommand.PlayAllFromHere, default, MediaServerKind.Emby, excluded));
            }
        });

        Test("Emby 矩阵：随机播放只给非直播库的容器条目", () =>
        {
            foreach (var type in (string[])[EmbyItemType.Series, EmbyItemType.Season, EmbyItemType.BoxSet, EmbyItemType.Folder])
                Assert.Contains("随机播放", Labels(new EmbyItem { Id = "c-" + type, Type = type }), $"{type} 该有随机播放");

            Assert.DoesNotContain("随机播放", Labels(new EmbyItem { Id = "m", Type = EmbyItemType.Movie }));
            Assert.DoesNotContain("随机播放", Labels(Resuming()));
            Assert.DoesNotContain("随机播放", Labels(new EmbyItem { Id = "f", Type = EmbyItemType.Folder, CollectionType = "livetv" }));
            Assert.Contains("随机播放", Labels(new EmbyItem { Id = "lib", Type = EmbyItemType.CollectionFolder, CollectionType = "tvshows" }));
            Assert.DoesNotContain("随机播放", Labels(new EmbyItem { Id = "lib", Type = EmbyItemType.CollectionFolder, CollectionType = "livetv" }));
        });

        Test("Emby 矩阵：转到季与转到剧集", () =>
        {
            var episode = new EmbyItem { Id = "e", Type = EmbyItemType.Episode, SeriesId = "s", SeasonId = "n" };
            Assert.Contains("打开所属剧集", Labels(episode));
            Assert.Contains("打开所属季", Labels(episode));

            var season = new EmbyItem { Id = "n", Type = EmbyItemType.Season, SeriesId = "s" };
            Assert.Contains("打开所属剧集", Labels(season));
            Assert.DoesNotContain("打开所属季", Labels(season));

            var orphan = new EmbyItem { Id = "e2", Type = EmbyItemType.Episode };
            Assert.DoesNotContain("打开所属剧集", Labels(orphan));
            Assert.DoesNotContain("打开所属季", Labels(orphan));
            Assert.DoesNotContain("打开所属剧集", Labels(new EmbyItem { Id = "m", Type = EmbyItemType.Movie }));
            Assert.False(ItemMenu.Allows(ItemCommand.OpenSeason, default, MediaServerKind.Emby, new EmbyItem { Id = "m", Type = EmbyItemType.Movie }));
        });

        Test("Emby 矩阵：合集没有已看、季与文件夹没有收藏", () =>
        {
            foreach (var type in (string[])[EmbyItemType.Season, EmbyItemType.Folder])
            {
                var labels = Labels(new EmbyItem { Id = "x-" + type, Type = type });
                Assert.DoesNotContain("添加到收藏", labels, $"{type} 不该有收藏");
                Assert.DoesNotContain("取消收藏", labels, $"{type} 不该有收藏");
                Assert.False(ItemMenu.Allows(ItemCommand.Favorite, default, MediaServerKind.Emby, new EmbyItem { Id = "x", Type = type }));
                Assert.False(ItemMenu.Allows(ItemCommand.Unfavorite, default, MediaServerKind.Emby, new EmbyItem { Id = "x", Type = type }));
            }

            // 看过的合集也没有已看两行；电影/单集/剧/季保留。
            var box = new EmbyItem
            {
                Id = "b",
                Type = EmbyItemType.BoxSet,
                UserData = new EmbyUserData { Played = true, IsFavorite = true }
            };
            var boxLabels = Labels(box);
            Assert.DoesNotContain("标记为已观看", boxLabels);
            Assert.DoesNotContain("标记为未观看", boxLabels);
            Assert.Contains("取消收藏", boxLabels);
            Assert.False(ItemMenu.Allows(ItemCommand.MarkPlayed, default, MediaServerKind.Emby, box));
            Assert.False(ItemMenu.Allows(ItemCommand.MarkUnplayed, default, MediaServerKind.Emby, box));

            foreach (var type in (string[])[EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Season, EmbyItemType.Episode])
                Assert.Contains("标记为已观看", Labels(new EmbyItem { Id = "x-" + type, Type = type }), $"{type} 该有已看");

            // SupportsResume 为真时，即使字段缺失也放行已看。
            var resumable = new EmbyItem { Id = "m", Type = EmbyItemType.Movie, SupportsResume = true };
            Assert.True(ItemMenu.Allows(ItemCommand.MarkPlayed, default, MediaServerKind.Emby, resumable));
        });

        Test("Emby 矩阵：下载看条目下载位（电影/单集），剧/季仍按账号策略", () =>
        {
            var denied = new EmbyItem { Id = "m", Type = EmbyItemType.Movie, CanDownload = false };
            Assert.DoesNotContain("下载到设备", Labels(ItemMenu.For(denied, permissions: new() { CanDownload = true })));
            Assert.False(ItemMenu.Allows(ItemCommand.Download, new() { CanDownload = true }, MediaServerKind.Emby, denied));

            var allowed = new EmbyItem { Id = "e", Type = EmbyItemType.Episode, CanDownload = true };
            Assert.Contains("下载到设备", Labels(ItemMenu.For(allowed, permissions: new() { CanDownload = true })));
            Assert.DoesNotContain("下载到设备", Labels(ItemMenu.For(allowed, permissions: new() { CanDownload = false })));

            var series = new EmbyItem { Id = "s", Type = EmbyItemType.Series, CanDownload = false };
            Assert.Contains("下载到设备", Labels(ItemMenu.For(series, permissions: new() { CanDownload = true })));
            Assert.True(ItemMenu.Allows(ItemCommand.Download, new() { CanDownload = true }, MediaServerKind.Emby, series));
        });

        Test("Emby 矩阵：删除看条目删除位，明确拒绝优先于账号策略", () =>
        {
            var denied = new EmbyItem { Id = "m", Type = EmbyItemType.Movie, CanDelete = false };
            Assert.DoesNotContain("删除", Labels(ItemMenu.For(denied, permissions: new() { CanDeleteContent = true })));
            Assert.False(ItemMenu.Allows(ItemCommand.Delete, new() { CanDeleteContent = true }, MediaServerKind.Emby, denied));

            var allowed = new EmbyItem { Id = "m", Type = EmbyItemType.Movie, CanDelete = true };
            Assert.Contains("删除", Labels(ItemMenu.For(allowed, permissions: new() { CanDeleteContent = false })));
            Assert.True(ItemMenu.Allows(ItemCommand.Delete, new() { CanDeleteContent = false }, MediaServerKind.Emby, allowed));

            // 条目没答时退回账号策略。
            var unknown = new EmbyItem { Id = "m", Type = EmbyItemType.Movie };
            Assert.Contains("删除", Labels(ItemMenu.For(unknown, permissions: new() { CanDeleteContent = true })));
            Assert.DoesNotContain("删除", Labels(ItemMenu.For(unknown, permissions: new() { CanDeleteContent = false })));
        });

        Test("Emby 矩阵：编辑与封面看条目 CanEditItems，媒体库封面仍要管理员", () =>
        {
            var granted = new EmbyItem { Id = "m", Type = EmbyItemType.Movie, CanEditItems = true };
            var nonAdmin = new ItemMenuPermissions(IsAdministrator: false);
            Assert.Contains("编辑元数据…", Labels(ItemMenu.For(granted, permissions: nonAdmin)));
            Assert.Contains("修改封面图…", Labels(ItemMenu.For(granted, permissions: nonAdmin)));
            Assert.True(ItemMenu.Allows(ItemCommand.EditMetadata, nonAdmin, MediaServerKind.Emby, granted));

            var refused = new EmbyItem { Id = "m", Type = EmbyItemType.Movie, CanEditItems = false };
            var admin = new ItemMenuPermissions(IsAdministrator: true);
            Assert.DoesNotContain("编辑元数据…", Labels(ItemMenu.For(refused, permissions: admin)));
            Assert.DoesNotContain("修改封面图…", Labels(ItemMenu.For(refused, permissions: admin)));
            Assert.False(ItemMenu.Allows(ItemCommand.EditMetadata, admin, MediaServerKind.Emby, refused));
            Assert.False(ItemMenu.Allows(ItemCommand.ChangeCover, admin, MediaServerKind.Emby, refused));

            // 媒体库卡：没有编辑元数据，封面仍只给管理员。
            var library = new EmbyItem { Id = "lib", Type = EmbyItemType.CollectionFolder, CollectionType = "movies" };
            Assert.DoesNotContain("编辑元数据…", Labels(ItemMenu.For(library, permissions: admin)));
            Assert.Contains("修改封面图…", Labels(ItemMenu.For(library, permissions: admin)));
            Assert.DoesNotContain("修改封面图…", Labels(ItemMenu.For(library, permissions: nonAdmin)));
            Assert.False(ItemMenu.Allows(ItemCommand.ChangeCover, nonAdmin, MediaServerKind.Emby, library));
        });

        Test("Emby 矩阵：字幕排除预告片与虚拟位置，并看 CanEditItems", () =>
        {
            Assert.Contains("搜索字幕…", Labels(new EmbyItem { Id = "m", Type = EmbyItemType.Movie }));
            Assert.DoesNotContain("搜索字幕…", Labels(new EmbyItem { Id = "t", Type = EmbyItemType.Trailer }));
            Assert.DoesNotContain("搜索字幕…", Labels(new EmbyItem
            {
                Id = "m",
                Type = EmbyItemType.Movie,
                LocationType = "Virtual"
            }));
            Assert.DoesNotContain("搜索字幕…", Labels(ItemMenu.For(
                new EmbyItem { Id = "m", Type = EmbyItemType.Movie, CanEditItems = false },
                permissions: new() { IsAdministrator = true, CanManageSubtitles = true })));

            var granted = new EmbyItem { Id = "m", Type = EmbyItemType.Movie, CanEditItems = true };
            Assert.Contains("搜索字幕…", Labels(ItemMenu.For(granted,
                permissions: new() { IsAdministrator = false, CanManageSubtitles = true })));
            Assert.DoesNotContain("搜索字幕…", Labels(ItemMenu.For(granted,
                permissions: new() { IsAdministrator = false, CanManageSubtitles = false })));
        });

        Test("Emby 矩阵：扫描只给文件夹类条目（剧/季/文件夹/媒体库卡），电影/单集/合集没有扫描", () =>
        {
            foreach (var type in (string[])[EmbyItemType.Series, EmbyItemType.Season, EmbyItemType.Folder])
            {
                var labels = Labels(new EmbyItem { Id = "x-" + type, Type = type });
                Assert.Contains("扫描媒体库文件", labels, $"{type} 该有单条扫描");
                Assert.DoesNotContain("重新扫描媒体库", labels);
            }
            foreach (var type in (string[])[EmbyItemType.Movie, EmbyItemType.Episode, EmbyItemType.BoxSet, EmbyItemType.Person])
            {
                var labels = Labels(new EmbyItem { Id = "x-" + type, Type = type });
                Assert.DoesNotContain("扫描媒体库文件", labels, $"{type} 不该有扫描");
                Assert.DoesNotContain("重新扫描媒体库", labels);
            }
            var library = new EmbyItem { Id = "lib", Type = EmbyItemType.CollectionFolder, CollectionType = "tvshows" };
            Assert.Contains("扫描媒体库文件", Labels(library));
            Assert.DoesNotContain("扫描媒体库文件", Labels(new EmbyItem { Id = "lib2", Type = EmbyItemType.CollectionFolder, CollectionType = "boxsets" }));
            Assert.DoesNotContain("扫描媒体库文件", Labels(ItemMenu.For(library, permissions: new() { IsAdministrator = false })));
        });

        Test("Emby 矩阵：查看遗漏项只给合集且有服务器版本门；添加到合集对旧版合集收起", () =>
        {
            var box = new EmbyItem { Id = "b", Type = EmbyItemType.BoxSet };
            Assert.Contains("查看遗漏项", Labels(box));
            Assert.Contains("查看遗漏项", Labels(ItemMenu.For(box, serverVersion: "4.10.3.0")));
            Assert.DoesNotContain("查看遗漏项", Labels(ItemMenu.For(box, serverVersion: "4.10.0.23")));
            Assert.DoesNotContain("查看遗漏项", Labels(new EmbyItem { Id = "m", Type = EmbyItemType.Movie }));
            Assert.DoesNotContain("查看遗漏项", Labels(new EmbyItem { Id = "s", Type = EmbyItemType.Series }));
            Assert.False(ItemMenu.Supports(ItemCommand.ViewMissingItems, jellyfin: true));

            // 添加到合集：BoxSet 在 < 4.11.0.25 收起；电影不受版本门影响。
            // 网页端：服务器 < 4.11.0.25 时把 BoxSet 加进 invalidTypes，于是旧版上合集不摆这一条；版本未知照旧显示。
            Assert.DoesNotContain("添加到合集…", Labels(ItemMenu.For(box, serverVersion: "4.10.3.0")));
            Assert.DoesNotContain("添加到合集…", Labels(ItemMenu.For(box, serverVersion: "4.11.0.24")));
            Assert.Contains("添加到合集…", Labels(ItemMenu.For(box, serverVersion: "4.11.0.25")));
            Assert.Contains("添加到合集…", Labels(ItemMenu.For(box)));
            Assert.Contains("添加到合集…", Labels(ItemMenu.For(new EmbyItem { Id = "m", Type = EmbyItemType.Movie }, serverVersion: "4.10.3.0")));

            // 查看遗漏集的版本门：剧 ≥ 4.8.0.59、季 ≥ 4.8.0.60。
            Assert.Contains("查看遗漏集", Labels(ItemMenu.For(new EmbyItem { Id = "s", Type = EmbyItemType.Series }, serverVersion: "4.8.0.59")));
            Assert.DoesNotContain("查看遗漏集", Labels(ItemMenu.For(new EmbyItem { Id = "s", Type = EmbyItemType.Series }, serverVersion: "4.8.0.58")));
            Assert.Contains("查看遗漏集", Labels(ItemMenu.For(new EmbyItem { Id = "n", Type = EmbyItemType.Season }, serverVersion: "4.8.0.60")));
            Assert.DoesNotContain("查看遗漏集", Labels(ItemMenu.For(new EmbyItem { Id = "n", Type = EmbyItemType.Season }, serverVersion: "4.8.0.59")));
        });

        Test("Emby 矩阵：媒体信息只给单文件条目", () =>
        {
            foreach (var type in (string[])[EmbyItemType.Movie, EmbyItemType.Episode, EmbyItemType.Video, EmbyItemType.Trailer])
                Assert.Contains("媒体信息", Labels(new EmbyItem { Id = "x-" + type, Type = type }), $"{type} 该有媒体信息");

            foreach (var type in (string[])[EmbyItemType.Series, EmbyItemType.Season, EmbyItemType.BoxSet, EmbyItemType.Folder, EmbyItemType.CollectionFolder, EmbyItemType.Person])
                Assert.DoesNotContain("媒体信息", Labels(new EmbyItem { Id = "x-" + type, Type = type }), $"{type} 不该有媒体信息");

            Assert.False(ItemMenu.Supports(ItemCommand.MediaInfo, jellyfin: true));
            Assert.False(ItemMenu.Supports(ItemCommand.MediaInfo, false, fnNas: true));
        });

        Test("Emby 矩阵：Emby 专属新命令在 Jellyfin/飞牛/Plex 分支都不出现", () =>
        {
            var resuming = Resuming();
            // 「从这里开始播放」Jellyfin 网页端也有（JellyfinMenuRules.CanPlayAllFromHere），不算 Emby 专属；
            // 其余 Emby 新命令在 Jellyfin 与飞牛/Plex 都不出现。
            foreach (var menu in new[]
            {
                ItemMenu.For(resuming, jellyfin: true),
                ItemMenu.For(new EmbyItem { Id = "s", Type = EmbyItemType.Series, SeriesId = "p" }, jellyfin: true),
                ItemMenu.For(new EmbyItem { Id = "b", Type = EmbyItemType.BoxSet }, jellyfin: true)
            })
            {
                var commands = menu.Where(row => !row.IsRule).Select(row => row.Command!.Value).ToList();
                foreach (var embyOnly in (ItemCommand[])[
                    ItemCommand.PlayFromBeginning, ItemCommand.PlayNext, ItemCommand.AppendToQueue,
                    ItemCommand.OpenSeason, ItemCommand.ViewMissingItems, ItemCommand.MediaInfo])
                    Assert.False(commands.Contains(embyOnly), $"Jellyfin 分支出现了 Emby 专属命令 {embyOnly}");
            }
            Assert.True(ItemMenu.For(resuming, jellyfin: true).Any(row => row.Command == ItemCommand.PlayAllFromHere),
                "Jellyfin 单文件的从这里开始播放由 Jellyfin 分支自己给出");

            foreach (var menu in new[]
            {
                ItemMenu.For(resuming, fnNas: true),
                ItemMenu.For(resuming, plex: true)
            })
            {
                var commands = menu.Where(row => !row.IsRule).Select(row => row.Command!.Value).ToList();
                foreach (var embyOnly in (ItemCommand[])[
                    ItemCommand.PlayFromBeginning, ItemCommand.PlayAllFromHere, ItemCommand.PlayNext, ItemCommand.AppendToQueue,
                    ItemCommand.OpenSeason, ItemCommand.ViewMissingItems, ItemCommand.MediaInfo])
                    Assert.False(commands.Contains(embyOnly), $"飞牛/Plex 分支出现了 {embyOnly}");
            }
        });
    }

    private static EmbyItem Sample(string type) => new()
    {
        Id = "sample-" + type,
        Name = "示例",
        Type = type,
        CollectionType = type == EmbyItemType.CollectionFolder ? "movies" : null,
        SeriesId = type is EmbyItemType.Episode or EmbyItemType.Season ? "series" : null,
        SeasonId = type == EmbyItemType.Episode ? "season" : null,
        IsFolder = type is EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.Folder or EmbyItemType.CollectionFolder or EmbyItemType.BoxSet
    };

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

        Test("更多菜单：Emby 删除位于图片和字幕后、识别和刷新前", () =>
        {
            foreach (var item in (EmbyItem[])[
                Resuming(),
                new() { Id = "s1", Type = EmbyItemType.Series },
                new() { Id = "m1", Type = EmbyItemType.Movie }])
            {
                var menu = ItemMenu.For(item);

                var index = menu.ToList().FindIndex(row => row.Command == ItemCommand.Delete);
                Assert.True(index > 0 && index + 1 < menu.Count);
                Assert.True(menu[index - 1].Command is ItemCommand.ChangeCover or ItemCommand.Subtitles);
                Assert.True(menu[index + 1].Command is ItemCommand.Identify or ItemCommand.RefreshMetadata);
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
        Test("更多菜单：能力变化时单算 MP 分组与四端卡片、详情的实际父子命令和顺序一致", () =>
        {
            foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
                foreach (var type in new[] { EmbyItemType.Movie, EmbyItemType.Episode, EmbyItemType.Person, EmbyItemType.CollectionFolder })
                    for (var mask = 0; mask < 256; mask++)
                    {
                        var enabled = (mask & 1) != 0;
                        var anime = (mask & 2) != 0;
                        var primary = (mask & 4) != 0;
                        var manage = (mask & 8) != 0;
                        var smart = (mask & 16) != 0;
                        var aniBt = (mask & 32) != 0;
                        var detail = (mask & 64) != 0;
                        var list = (mask & 128) != 0;
                        var item = new EmbyItem { Id = "offline", Type = type };
                        var source = ServerCapabilitiesProfile.For(kind);
                        var plan = ItemMenu.For(item, source, moviePilotEnabled: enabled, animeGenre: anime, aniBtScrapeAvailable: primary,
                            moviePilotManagementAvailable: manage, moviePilotSmartAvailable: smart, aniBtEnabled: aniBt,
                            listContext: list, canSelect: list, canQueue: list);
                        var expected = ItemMenu.ForDisplay(plan, item, detail, kind)
                            .Where(row => row.Command is { } command && ItemMenu.IsMoviePilot(command)).ToArray();
                        var actual = ItemMenu.MoviePilotBlock(item, enabled, anime, source.UsesNativeLayout,
                            source.UsesSectionCatalog, primary, manage, smart, aniBt);
                        var context = $"{kind}/{type}/{mask}";
                        Assert.Equal(expected.Length, actual.Count, context);
                        foreach (var (parent, row) in expected.Zip(actual))
                        {
                            Assert.Equal(parent with { Children = null }, row with { Children = null }, context);
                            Assert.True((parent.Children ?? []).SequenceEqual(row.Children ?? []), context);
                        }
                    }
        });

        Test("更多菜单：四端普通与混合影视库的详情和卡片保留已授权的 MP 搜索、整理及管理", () =>
        {
            foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
                foreach (var type in new[] { EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Season, EmbyItemType.Episode })
                    foreach (var collection in new[] { type == EmbyItemType.Movie ? "movies" : "tvshows", "mixed" })
                        foreach (var detail in new[] { false, true })
                        {
                            var item = new EmbyItem { Id = "sample", Type = type, CollectionType = collection };
                            var plan = ItemMenu.For(item, ServerCapabilitiesProfile.For(kind), moviePilotEnabled: true,
                                moviePilotManagementAvailable: true, moviePilotSmartAvailable: true, listContext: !detail);
                            var rows = ItemMenu.ForDisplay(plan, item, detail, kind);
                            var context = $"{kind}/{collection}/{type}/详情={detail}";
                            Assert.True(rows.Any(row => row.Command == ItemCommand.MoviePilotSubtitles), context);
                            Assert.True(rows.Any(row => row.Command == ItemCommand.MoviePilotVersions), context);
                            Assert.True(rows.Single(row => row.Command == ItemCommand.MoviePilotReorganizeMenu).Children!
                                .Any(child => child.Command == ItemCommand.MoviePilotSmartReorganize), context);
                            Assert.Equal(4, rows.Single(row => row.Command == ItemCommand.MoviePilotMediaManagement).Children!.Count, context);
                        }
        });

        Test("更多菜单：旧入口的来源开关冲突时按飞牛、Plex、Jellyfin 优先，分组和子菜单与能力档一致", () =>
        {
            var item = Resuming();
            foreach (var (kind, jellyfin, fnNas, plex, before, after) in new[]
            {
                (MediaServerKind.Emby, false, false, false, ItemCommand.Download, ItemCommand.EditMetadata),
                (MediaServerKind.Jellyfin, true, false, false, ItemCommand.Delete, ItemCommand.EditMetadata),
                (MediaServerKind.Plex, true, false, true, ItemCommand.MarkUnplayed, ItemCommand.OpenSeries),
                (MediaServerKind.FnNas, true, true, true, ItemCommand.Delete, ItemCommand.OpenSeries)
            })
            {
                var expected = ItemMenu.For(item, ServerCapabilitiesProfile.For(kind), moviePilotEnabled: true,
                    animeGenre: true, moviePilotManagementAvailable: true, moviePilotSmartAvailable: true, canSelect: true);
                var actual = ItemMenu.For(item, moviePilotEnabled: true, animeGenre: true, jellyfin: jellyfin,
                    fnNas: fnNas, plex: plex, moviePilotManagementAvailable: true, moviePilotSmartAvailable: true, canSelect: true).ToList();
                var start = actual.FindIndex(row => row.Command == ItemCommand.MoviePilotSubtitles);
                var end = actual.FindIndex(row => row.Command == ItemCommand.MoviePilotMediaManagement);
                Assert.True(start >= 2 && end == start + 3 && end + 2 < actual.Count, kind.ToString());
                Assert.True(actual[start - 1].IsRule && actual[end + 1].IsRule, kind.ToString());
                Assert.Equal(before, actual[start - 2].Command, kind.ToString());
                Assert.Equal(after, actual[end + 2].Command, kind.ToString());
                Assert.Equal(expected.Count, actual.Count, kind.ToString());
                foreach (var (wanted, row) in expected.Zip(actual))
                {
                    Assert.Equal(wanted with { Children = null }, row with { Children = null }, kind.ToString());
                    Assert.True((wanted.Children ?? []).SequenceEqual(row.Children ?? []), $"{kind} {wanted.Label}");
                }
            }
        });

        Test("更多菜单：无管理和识别权限时仍可搜索 AniBT 版本，智能整理开关不单独放行", () =>
        {
            foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
            {
                var menu = ItemMenu.For(Resuming(), ServerCapabilitiesProfile.For(kind), moviePilotEnabled: true,
                    animeGenre: true, aniBtScrapeAvailable: false, moviePilotSmartAvailable: true);
                var versions = menu.Single(row => row.Command == ItemCommand.MoviePilotVersions);
                Assert.True(versions.Children!.Select(row => row.Command!.Value)
                    .SequenceEqual(new[] { ItemCommand.MoviePilotVersions, ItemCommand.AniBtVersions }), kind.ToString());
                Assert.False(menu.Any(row => row.Command == ItemCommand.MoviePilotMediaManagement), kind.ToString());
                if (kind is MediaServerKind.Emby or MediaServerKind.Jellyfin)
                {
                    var group = menu.Single(row => row.Command == ItemCommand.MoviePilotReorganizeMenu);
                    Assert.Equal(ItemCommand.MoviePilotReorganize, group.Children!.Single().Command);
                }
                else
                    Assert.False(menu.Any(row => row.Command == ItemCommand.MoviePilotReorganizeMenu), kind.ToString());
            }
        });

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

        Test("更多菜单：开了 MoviePilot 也保留管理组顺序和分隔线", () =>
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
            Assert.Contains("搜索字幕… | 删除 | 识别", Labels(film));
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
        CanDownload = true,
        CanDelete = true,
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
