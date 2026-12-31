using System.Net;
using Momoka.Emby;
using Momoka.Media;
using Momoka.Plex;
using Momoka.Services;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// Plex 封面与媒体卡片「更多」菜单矩阵：条目类型 × provider 特性位 / 账号权限组合，
/// 逐项钉住菜单项、顺序、分组分隔线、文案长度，以及 Allows / Supports 的一致性。
/// </summary>
internal static partial class PlexMediaTests
{
    private static void RegisterPlexMenuMatrix()
    {
        Test("Plex 网页菜单：正偏移量不依赖进度条阈值，正反权限分别生效，详情主项不重复标记", () =>
        {
            foreach (var item in new[] { PlexMovie("1"), PlexEpisode("40", "2", "30") })
                foreach (var played in new[] { false, true })
                    foreach (var duration in new long?[] { null, 100_000 })
                        foreach (var ticks in new[] { 0L, 1L, 99_900L })
                            foreach (var caps in new[] { PlexFull(), PlexCaps(scrobble: false), PlexCaps(unscrobble: false), PlexMenuCapabilities.None })
                            {
                                item.RunTimeTicks = duration;
                                item.UserData = new() { Played = played, PlaybackPositionTicks = ticks };
                                var plan = ItemMenu.For(item, plex: true, plexMenu: caps);
                                var card = ItemMenu.ForDisplay(plan, item, source: MediaServerKind.Plex);
                                Assert.Equal(caps.CanMarkPlayed && (!played || ticks > 0), card.Any(row => row.Command == ItemCommand.MarkPlayed));
                                Assert.Equal(caps.CanMarkUnplayed && (played || ticks > 0), card.Any(row => row.Command == ItemCommand.MarkUnplayed));
                                var main = ItemMenu.ForDisplay(plan, item, detail: true, source: MediaServerKind.Plex);
                                Assert.False(main.Any(row => row.Command is ItemCommand.MarkPlayed or ItemCommand.MarkUnplayed));
                            }
        });

        Test("Plex 网页菜单：加入列表和合集在分隔线前，观看、刷新和媒体信息在同一组", () =>
        {
            var item = PlexMovie("1", resume: true);
            var menu = ItemMenu.ForDisplay(ItemMenu.For(item, plex: true, plexMenu: PlexFull()), item, source: MediaServerKind.Plex);
            Assert.Equal("从头开始 | 加入播放列表… | 添加到合集… | ── | 标记为已观看 | 标记为未观看 | 刷新元数据 | 媒体信息",
                string.Join(" | ", menu.Select(row => row.IsRule ? "──" : row.Label)));
        });

        Test("Plex 菜单矩阵：电影各权限与特性组合的顺序、分隔线和文案", () =>
        {
            var movie = PlexMovie("1");
            var full = PlexFull();
            Assert.Equal(
                "立即播放 | 详细信息 | 加入播放列表… | 添加到合集… | ── | 标记为已观看 | 刷新元数据 | 媒体信息",
                PlexLabels(movie, full));
            Assert.Equal(
                "继续播放 | 详细信息 | 加入播放列表… | 添加到合集… | ── | 标记为已观看 | 标记为未观看 | 刷新元数据 | 媒体信息",
                PlexLabels(PlexMovie("1", played: false, resume: true), full));
            Assert.Equal(
                "立即播放 | 详细信息 | 加入播放列表… | 添加到合集… | ── | 标记为未观看 | 刷新元数据 | 媒体信息",
                PlexLabels(PlexMovie("1", played: true), full));

            // 只有 stream：能播放并展示媒体信息，但无法展开队列/清单，也没有 manage 刷新。
            var streamOnly = PlexCaps(playlist: false, collection: false, manage: false, playQueue: false,
                scrobble: true, unscrobble: false);
            Assert.Equal("立即播放 | 详细信息 | ── | 标记为已观看 | 媒体信息",
                PlexLabels(movie, streamOnly));

            // 无 stream：队列与直接播放都不可用，但本地详情、清单与元数据入口仍按特性位显示。
            var noStream = PlexCaps(stream: false);
            Assert.Equal(
                "详细信息 | 加入播放列表… | 添加到合集… | ── | 标记为已观看 | 刷新元数据 | 媒体信息",
                PlexLabels(movie, noStream));

            // manage 关闭：refreshed 与 collection 同时消失（collection 需 collection + manage）。
            var noManage = PlexCaps(manage: false);
            Assert.Equal(
                "立即播放 | 详细信息 | 加入播放列表… | ── | 标记为已观看 | 媒体信息",
                PlexLabels(movie, noManage));

            // 只读共享用户/匿名账号：playlist/collection/manage/scrobble 均不可用。
            var readOnly = PlexCaps(playlist: false, collection: false, manage: false, playQueue: false,
                scrobble: false, unscrobble: false);
            Assert.Equal("立即播放 | 详细信息 | ── | 媒体信息", PlexLabels(movie, readOnly));

            // unscrobble 单独存在时，已看或续播条目仍可标记未观看。
            var onlyUnscrobble = PlexCaps(scrobble: false, unscrobble: true, playlist: false, collection: false,
                manage: false);
            Assert.Equal("立即播放 | 详细信息 | ── | 标记为未观看 | 媒体信息",
                PlexLabels(PlexMovie("1", played: true), onlyUnscrobble));
            Assert.Equal("立即播放 | 详细信息 | ── | 媒体信息",
                PlexLabels(movie, onlyUnscrobble));
        });

        Test("Plex 菜单矩阵：剧集与季按叶子集数给已看切换，全部播放/随机播放受特性位约束", () =>
        {
            var series = PlexSeries("30", total: 10, remaining: 4);
            Assert.Equal(
                "全部播放 | 随机播放 | 打开 | 加入播放列表… | 添加到合集… | ── | 标记为已观看 | 标记为未观看 | 刷新元数据",
                PlexLabels(series, PlexFull()));
            Assert.Equal(
                "全部播放 | 随机播放 | 打开 | 加入播放列表… | 添加到合集… | ── | 标记为未观看 | 刷新元数据",
                PlexLabels(PlexSeries("30", total: 10, remaining: 0), PlexFull()));
            Assert.Equal(
                "全部播放 | 随机播放 | 打开 | 加入播放列表… | 添加到合集… | ── | 标记为已观看 | 刷新元数据",
                PlexLabels(PlexSeries("30", total: 10, remaining: 10), PlexFull()));
            Assert.Equal(
                "全部播放 | 随机播放 | 打开 | 加入播放列表… | 添加到合集… | ── | 刷新元数据",
                PlexLabels(new EmbyItem { Id = "30", Type = EmbyItemType.Series, PlexSectionId = "2" }, PlexFull()),
                "缺 leafCount 时容器不借单片 viewCount 猜已看");

            // 季在 Plex Web 4.163 卡片菜单没有刷新元数据和媒体信息；Momoka 合集写入只支持电影/剧集，故不给合集。
            var season = PlexSeason("31", total: 4, remaining: 2);
            Assert.Equal(
                "全部播放 | 随机播放 | 打开 | 加入播放列表… | ── | 标记为已观看 | 标记为未观看",
                PlexLabels(season, PlexFull()));

            // 没有 playqueue 只保留全部播放；没有 stream 则两者都收起，只剩打开。
            var noQueue = PlexCaps(playQueue: false);
            Assert.Contains("全部播放 | 打开 |", PlexLabels(season, noQueue));
            Assert.DoesNotContain("随机播放", PlexLabels(season, noQueue));
            Assert.Equal("打开 | 加入播放列表… | ── | 标记为已观看 | 标记为未观看",
                PlexLabels(season, PlexCaps(stream: false)));

            var readOnly = PlexCaps(playlist: false, collection: false, manage: false, playQueue: false,
                scrobble: false, unscrobble: false);
            Assert.Equal("全部播放 | 打开", PlexLabels(season, readOnly));
        });

        Test("Plex 菜单矩阵：单集、合集、播放列表、媒体库分区与人物", () =>
        {
            var episode = PlexEpisode("40", section: "2", series: "30");
            Assert.Equal(
                "立即播放 | 详细信息 | 加入播放列表… | ── | 标记为已观看 | 刷新元数据 | 媒体信息 | ── | 打开所属剧集",
                PlexLabels(episode, PlexFull()));
            Assert.Equal("立即播放 | 详细信息 | ── | 媒体信息 | ── | 打开所属剧集",
                PlexLabels(episode, PlexCaps(playlist: false, collection: false, manage: false, playQueue: false,
                    scrobble: false, unscrobble: false)));

            Assert.Equal("全部播放 | 随机播放 | 打开 | 加入播放列表…",
                PlexLabels(new EmbyItem { Id = "90", Type = EmbyItemType.BoxSet, PlexSectionId = "1" }, PlexFull()));
            Assert.Equal("全部播放 | 随机播放 | 打开",
                PlexLabels(new EmbyItem { Id = "80", Type = EmbyItemType.Playlist, PlexPlaylistType = "video" }, PlexFull()));
            Assert.Equal("打开",
                PlexLabels(new EmbyItem { Id = "81", Type = EmbyItemType.Playlist, PlexPlaylistType = "audio" }, PlexFull()));
            Assert.Equal("打开",
                PlexLabels(new EmbyItem
                {
                    Id = "82",
                    Type = EmbyItemType.Playlist,
                    PlexPlaylistType = "video",
                    PlexSmart = true,
                    PlexReadOnly = true
                }, PlexCaps(playlist: false, collection: false, manage: false, playQueue: false,
                    stream: false)));

            var library = new EmbyItem
            {
                Id = "1",
                Type = EmbyItemType.CollectionFolder,
                CollectionType = "movies",
                PlexSectionId = "1"
            };
            Assert.Equal("打开 | ── | 扫描媒体库文件", PlexLabels(library, PlexFull()));
            Assert.Equal("打开", PlexLabels(library, PlexCaps(manage: false)));
            Assert.Equal("打开", PlexLabels(new EmbyItem
            {
                Id = "1",
                Type = EmbyItemType.CollectionFolder,
                CollectionType = "movies"
            }, PlexFull()), "缺分区编号时不摆扫描");
            Assert.Equal("打开", PlexLabels(new EmbyItem
            {
                Id = "1",
                Type = EmbyItemType.CollectionFolder,
                CollectionType = "movies",
                PlexSectionId = "0"
            }, PlexFull()), "全零分区编号无效");
            Assert.Equal("打开", PlexLabels(new EmbyItem
            {
                Id = "1",
                Type = EmbyItemType.CollectionFolder,
                CollectionType = "movies",
                PlexSectionId = "1a"
            }, PlexFull()), "非数字分区编号无效");

            Assert.Equal("打开", PlexLabels(new EmbyItem { Id = "p", Type = EmbyItemType.Person }, PlexFull()));

            // 分区编号缺失/损坏时，电影/剧集仍保留播放列表与刷新，只是不给合集入口。
            Assert.Equal(
                "立即播放 | 详细信息 | 加入播放列表… | ── | 标记为已观看 | 刷新元数据 | 媒体信息",
                PlexLabels(PlexMovie(null), PlexFull()));
            Assert.Equal(
                "全部播放 | 随机播放 | 打开 | 加入播放列表… | ── | 标记为已观看 | 标记为未观看 | 刷新元数据",
                PlexLabels(PlexSeries("30", 10, 4, section: "bad"), PlexFull()));
        });

        Test("Plex 菜单矩阵：未探测能力时退回旧基线，不凭空放开新入口", () =>
        {
            var items = PlexMatrixItems();
            var newCommands = new[]
            {
                ItemCommand.Shuffle, ItemCommand.AddToPlaylist, ItemCommand.AddToCollection,
                ItemCommand.RefreshMetadata, ItemCommand.ScanLibraryFiles, ItemCommand.MediaInfo,
                ItemCommand.Delete, ItemCommand.EditMetadata, ItemCommand.ChangeCover, ItemCommand.Favorite,
                ItemCommand.Unfavorite, ItemCommand.HideFromResume, ItemCommand.Download, ItemCommand.Identify,
                ItemCommand.ResetMetadata, ItemCommand.ManageVersions, ItemCommand.ScanLibrary, ItemCommand.Subtitles
            };
            foreach (var item in items)
            {
                var menu = ItemMenu.For(item, plex: true);
                foreach (var command in newCommands)
                    Assert.False(menu.Any(row => row.Command == command),
                        $"{item.Type} 在能力未知时不应出现 {command}");
                Assert.True(menu.All(row => row.IsRule || ItemMenu.Allows(row.Command!.Value, default,
                    MediaServerKind.Plex, item, plexMenu: null)) ||
                    menu.Any(row => row.Command is ItemCommand.OpenSeries or ItemCommand.MoviePilotVersions or ItemCommand.AniBtVersions),
                    $"{item.Type} 旧菜单项应通过 Allows");
            }
        });

        Test("Plex 菜单矩阵：全条目类型 × 特性位组合保持允许/支持、分隔线和禁用项一致", () =>
        {
            var items = PlexMatrixItems();
            var capabilities = new[]
            {
                PlexFull(),
                PlexCaps(playlist: false),
                PlexCaps(collection: false),
                PlexCaps(manage: false),
                PlexCaps(playQueue: false),
                PlexCaps(stream: false),
                PlexCaps(library: false),
                PlexCaps(scrobble: false, unscrobble: false),
                PlexCaps(playlist: false, collection: false, manage: false, playQueue: false, scrobble: false,
                    unscrobble: false),
                PlexCaps(library: false, stream: false, playQueue: false, playlist: false, collection: false,
                    manage: false, scrobble: false, unscrobble: false)
            };
            var alwaysForbidden = new[]
            {
                ItemCommand.Delete, ItemCommand.EditMetadata, ItemCommand.ChangeCover, ItemCommand.Favorite,
                ItemCommand.Unfavorite, ItemCommand.HideFromResume, ItemCommand.RemoveContinueWatching,
                ItemCommand.Download, ItemCommand.Subtitles, ItemCommand.Identify, ItemCommand.ResetMetadata,
                ItemCommand.ManageVersions, ItemCommand.ScanLibrary, ItemCommand.RemoveFromCollection,
                ItemCommand.Convert
            };

            foreach (var item in items)
                foreach (var caps in capabilities)
                {
                    var menu = ItemMenu.For(item, plex: true, plexMenu: caps);
                    var rows = menu.Where(row => !row.IsRule).ToArray();
                    var text = $"{item.Type} / {caps}";

                    // 来源计划保留 Play，显示时只有能播放的单条视频才改成「从头开始」。
                    var canRestart = caps.LibraryProvider && caps.Stream
                        && item.Type is EmbyItemType.Movie or EmbyItemType.Episode or EmbyItemType.Video;
                    Assert.False(rows.Any(row => row.Command == ItemCommand.PlayFromBeginning), text);
                    Assert.Equal(canRestart, ItemMenu.Allows(ItemCommand.PlayFromBeginning, default, MediaServerKind.Plex, item, caps), text);
                    foreach (var detail in new[] { false, true })
                    {
                        var display = ItemMenu.ForDisplay(menu, item, detail, MediaServerKind.Plex);
                        Assert.Equal(canRestart ? 1 : 0, display.Count(row => row.Command == ItemCommand.PlayFromBeginning), text);
                        if (canRestart) Assert.False(display.Any(row => row.Command == ItemCommand.Play), text);
                    }

                    // 分隔线：不空头尾、不连续；所有文字不超过 7 个字符且非空。
                    Assert.False(menu.Count > 0 && (menu[0].IsRule || menu[^1].IsRule), "菜单不应以分隔线开头或结尾：" + text);
                    for (var index = 1; index < menu.Count; index++)
                        Assert.False(menu[index - 1].IsRule && menu[index].IsRule, "菜单出现连续分隔线：" + text);
                    Assert.True(rows.All(row => row.Label.Length is > 0 and <= 7), "Plex 菜单文案超长：" + text);

                    // 每一条可见菜单项都能通过 Allows 与 Supports；不在 Supports 里的命令一律不允许。
                    foreach (var row in rows)
                    {
                        var command = row.Command!.Value;
                        Assert.True(ItemMenu.Allows(command, default, MediaServerKind.Plex, item, caps),
                            $"菜单项 {command} 未通过 Allows：{text}");
                        Assert.True(ItemMenu.Supports(command, jellyfin: false, fnNas: false, plex: true),
                            $"菜单项 {command} 未通过 Supports：{text}");
                        Assert.False(alwaysForbidden.Contains(command), $"Plex 禁用命令 {command} 出现在菜单：{text}");
                    }
                    foreach (var command in Enum.GetValues<ItemCommand>())
                    {
                        if (!ItemMenu.Supports(command, jellyfin: false, fnNas: false, plex: true))
                            Assert.False(ItemMenu.Allows(command, default, MediaServerKind.Plex, item, caps),
                                $"不支持的命令 {command} 不应通过 Allows：{text}");
                        if (alwaysForbidden.Contains(command))
                            Assert.False(ItemMenu.Allows(command, default, MediaServerKind.Plex, item, caps),
                                $"禁用命令 {command} 不应通过 Allows：{text}");
                    }

                    // 类型限制：合集/播放列表/分区/人物绝不出现已看切换与媒体信息。
                    if (item.Type is EmbyItemType.BoxSet or EmbyItemType.Playlist or EmbyItemType.CollectionFolder or EmbyItemType.Person)
                        Assert.False(rows.Any(row => row.Command is ItemCommand.MarkPlayed or ItemCommand.MarkUnplayed),
                            "容器/人物不应出现已看切换：" + text);
                    if (item.Type is not (EmbyItemType.Movie or EmbyItemType.Episode or EmbyItemType.Video))
                        Assert.False(rows.Any(row => row.Command == ItemCommand.MediaInfo), "仅电影/单集/视频给媒体信息：" + text);
                    if (item.Type != EmbyItemType.CollectionFolder)
                        Assert.False(rows.Any(row => row.Command == ItemCommand.ScanLibraryFiles), "仅媒体库分区给扫描：" + text);
                    if (item.Type is not (EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Episode or EmbyItemType.Video))
                        Assert.False(rows.Any(row => row.Command == ItemCommand.RefreshMetadata), "仅电影/剧集/单集/视频给刷新：" + text);
                    if (item.Type is not (EmbyItemType.Movie or EmbyItemType.Series))
                        Assert.False(rows.Any(row => row.Command == ItemCommand.AddToCollection), "仅电影/剧集给添加合集：" + text);
                    if (item.Type is not (EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Season
                        or EmbyItemType.Episode or EmbyItemType.BoxSet))
                        Assert.False(rows.Any(row => row.Command == ItemCommand.AddToPlaylist), "不支持的类型不给播放列表：" + text);
                    if (item.Type is EmbyItemType.CollectionFolder or EmbyItemType.Person)
                        Assert.False(rows.Any(row => row.Command is ItemCommand.Play or ItemCommand.Shuffle),
                            "媒体库/人物不提供播放队列入口：" + text);
                }
        });

        Test("Plex 菜单矩阵：只读与 smart 容器不出现编辑、删除或移出条目", () =>
        {
            foreach (var item in new[]
            {
                new EmbyItem { Id = "80", Type = EmbyItemType.Playlist, PlexPlaylistType = "video", PlexReadOnly = true },
                new EmbyItem { Id = "81", Type = EmbyItemType.Playlist, PlexPlaylistType = "video", PlexSmart = true },
                new EmbyItem { Id = "90", Type = EmbyItemType.BoxSet, PlexSmart = true, PlexReadOnly = true }
            })
            {
                var menu = ItemMenu.For(item, plex: true, plexMenu: PlexFull());
                foreach (var command in new[]
                {
                    ItemCommand.Delete, ItemCommand.EditMetadata, ItemCommand.ChangeCover,
                    ItemCommand.RemoveFromCollection, ItemCommand.RemoveFromLibrary, ItemCommand.ResetMetadata,
                    ItemCommand.RefreshMetadata, ItemCommand.AddToCollection
                })
                {
                    Assert.False(menu.Any(row => row.Command == command), $"{item.Type} 不应提供 {command}");
                    Assert.False(ItemMenu.Allows(command, default, MediaServerKind.Plex, item, PlexFull()),
                        $"{item.Type} Allows({command}) 应为 false");
                }
                Assert.True(menu.Any(row => row.Command == ItemCommand.Open), "只读/smart 容器仍可打开");
            }
        });
        RegisterPlexMenuCapabilityCache();
    }

    private static void RegisterPlexMenuCapabilityCache()
    {
        Test("Plex 菜单能力：ServerCapabilities 异步预检缓存、通知与权限版本失效", () =>
        {
            using var fixture = new Fixture();
            fixture.Login();
            var capabilities = new ServerCapabilities(fixture.Session);
            var scope = fixture.Session.Capture();
            Assert.Null(capabilities.PlexMenuFor(scope.Key), "探测前不凭空提供 Plex 菜单能力");

            fixture.Transport.MenuFeatures = """[{"type":"playlist","key":"/playlists/","requires":"nonAnonymousAccount"},{"type":"collection","key":"/library/collections/"},{"type":"manage"},{"type":"playqueue"},{"type":"timeline","scrobbleKey":"scrobble","unscrobbleKey":"unscrobble"}]""";
            var notices = 0;
            fixture.Session.PermissionsChanged += (_, _) => notices++;
            capabilities.ProbeAsync(default).GetAwaiter().GetResult();
            var menu = capabilities.PlexMenuFor(scope.Key);
            Assert.NotNull(menu);
            Assert.True(menu!.LibraryProvider && menu.Stream && menu.PlayQueue && menu.Playlist && menu.Collection
                && menu.Manage && menu.Scrobble && menu.Unscrobble);
            Assert.Equal(1, notices);
            var providers = fixture.Transport.Requests.Count(uri => uri.AbsolutePath == "/media/providers");
            Assert.Equal(1, providers);

            // 同一特性位再次探测不重复通知；特性位变化时替换缓存并通知。
            capabilities.ProbeAsync(default).GetAwaiter().GetResult();
            Assert.Equal(1, notices);
            Assert.Equal(2, fixture.Transport.Requests.Count(uri => uri.AbsolutePath == "/media/providers"));
            fixture.Transport.MenuFeatures = """[{"type":"playlist","key":"/playlists/","requires":"nonAnonymousAccount"},{"type":"playqueue"}]""";
            capabilities.ProbeAsync(default).GetAwaiter().GetResult();
            var changed = capabilities.PlexMenuFor(scope.Key);
            Assert.NotNull(changed);
            Assert.False(changed!.Manage);
            Assert.False(changed.Collection);
            Assert.False(changed.Scrobble);
            Assert.Equal(2, notices);

            // 权限版本变化使旧快照立即失效，重新探测后才恢复；所有请求的令牌只出现在请求头。
            fixture.Session.ReplaceClient(scope, scope.CurrentConnection);
            Assert.Null(capabilities.PlexMenuFor(scope.Key));
            capabilities.ProbeAsync(default).GetAwaiter().GetResult();
            Assert.NotNull(capabilities.PlexMenuFor(scope.Key));
            foreach (var uri in fixture.Transport.Requests)
            {
                Assert.False(uri.Query.Contains("offline", StringComparison.OrdinalIgnoreCase), "Plex 令牌进入 URL：" + uri);
                Assert.False(uri.Query.Contains("fixture-token", StringComparison.OrdinalIgnoreCase), "Plex 令牌进入 URL：" + uri);
            }
        });
        Test("Plex 刷新与扫描：401 同身份重认证重试，未知写不自动重试", () =>
        {
            using var fixture = new Fixture();
            fixture.Login();
            fixture.Transport.MenuFeatures = """[{"type":"manage"}]""";
            var scope = fixture.Session.Capture();

            fixture.Transport.ExpireRefresh = true;
            var refreshConfirmed = 0;
            scope.ExecuteAsync((client, token) => client.RefreshPlexMetadataAsync("10", token,
                () => refreshConfirmed++), default).GetAwaiter().GetResult();
            Assert.Equal(1, refreshConfirmed);
            Assert.Equal(2, fixture.Transport.Logins);
            Assert.Equal(2, fixture.Transport.Requests.Count(uri => uri.AbsolutePath == "/library/metadata/10/refresh"));

            var logins = fixture.Transport.Logins;
            fixture.Transport.RefreshFailure = HttpStatusCode.ServiceUnavailable;
            var puts = fixture.Transport.Requests.Count(uri => uri.AbsolutePath == "/library/metadata/10/refresh");
            Assert.Throws<PlexWriteUncertainException>(() => scope.ExecuteAsync((client, token) =>
                client.RefreshPlexMetadataAsync("10", token), default).GetAwaiter().GetResult());
            Assert.Equal(puts + 1, fixture.Transport.Requests.Count(uri => uri.AbsolutePath == "/library/metadata/10/refresh"));
            Assert.Equal(logins, fixture.Transport.Logins);
            fixture.Transport.RefreshFailure = null;

            fixture.Transport.ExpireScan = true;
            var scanConfirmed = 0;
            scope.ExecuteAsync((client, token) => client.ScanPlexLibraryAsync("1", token,
                () => scanConfirmed++), default).GetAwaiter().GetResult();
            Assert.Equal(1, scanConfirmed);
            Assert.Equal(logins + 1, fixture.Transport.Logins);
            Assert.Equal(2, fixture.Transport.Requests.Count(uri => uri.AbsolutePath == "/library/sections/1/refresh"));

            foreach (var uri in fixture.Transport.Requests)
            {
                Assert.False(uri.Query.Contains("offline", StringComparison.OrdinalIgnoreCase), "Plex 令牌进入 URL：" + uri);
                Assert.False(uri.Query.Contains("fixture-token", StringComparison.OrdinalIgnoreCase), "Plex 令牌进入 URL：" + uri);
            }
        });
    }

    private static EmbyItem[] PlexMatrixItems() =>
    [
        PlexMovie("1"),
        PlexMovie("1", resume: true),
        PlexMovie("1", played: true),
        PlexMovie(null),
        PlexSeries("30", total: 10, remaining: 4),
        PlexSeries("30", total: 10, remaining: 0),
        PlexSeries("30", total: 10, remaining: 10),
        PlexSeason("31", total: 4, remaining: 2),
        PlexEpisode("40", section: "2", series: "30"),
        PlexEpisode("41", section: "2", series: "30", resume: true),
        new EmbyItem { Id = "42", Type = EmbyItemType.Video, PlexSectionId = "1", RunTimeTicks = 6000_000_000 },
        new EmbyItem { Id = "90", Type = EmbyItemType.BoxSet, PlexSectionId = "1", PlexSmart = true },
        new EmbyItem { Id = "80", Type = EmbyItemType.Playlist, PlexPlaylistType = "video", PlexReadOnly = true },
        new EmbyItem { Id = "81", Type = EmbyItemType.Playlist, PlexPlaylistType = "audio" },
        new EmbyItem { Id = "1", Type = EmbyItemType.CollectionFolder, CollectionType = "movies", PlexSectionId = "1" },
        new EmbyItem { Id = "2", Type = EmbyItemType.CollectionFolder, CollectionType = "tvshows", PlexSectionId = "2" },
        new EmbyItem { Id = "3", Type = EmbyItemType.CollectionFolder, CollectionType = "music" },
        new EmbyItem { Id = "p", Type = EmbyItemType.Person }
    ];

    private static PlexMenuCapabilities PlexFull() => PlexCaps();

    private static PlexMenuCapabilities PlexCaps(bool library = true, bool stream = true, bool playQueue = true,
        bool playlist = true, bool collection = true, bool manage = true, bool scrobble = true, bool unscrobble = true) =>
        new(library, stream, playQueue, playlist, collection, manage, scrobble, unscrobble);

    private static EmbyItem PlexMovie(string? section, bool played = false, bool resume = false) => new()
    {
        Id = "10",
        Name = "电影",
        Type = EmbyItemType.Movie,
        PlexSectionId = section,
        RunTimeTicks = 6000_000_000,
        UserData = new EmbyUserData
        {
            Played = played,
            PlaybackPositionTicks = resume ? 1800_000_000 : 0,
            PlayedPercentage = resume ? 30 : played ? 100 : 0
        }
    };

    private static EmbyItem PlexSeries(string id, int total, int remaining, string? section = "2") => new()
    {
        Id = id,
        Name = "剧",
        Type = EmbyItemType.Series,
        PlexSectionId = section,
        ChildCount = total,
        UserData = new EmbyUserData { UnplayedItemCount = remaining }
    };

    private static EmbyItem PlexSeason(string id, int total, int remaining) => new()
    {
        Id = id,
        Name = "季",
        Type = EmbyItemType.Season,
        SeriesId = "30",
        PlexSectionId = "2",
        ChildCount = total,
        UserData = new EmbyUserData { UnplayedItemCount = remaining }
    };

    private static EmbyItem PlexEpisode(string id, string section, string series, bool played = false, bool resume = false) => new()
    {
        Id = id,
        Name = "集",
        Type = EmbyItemType.Episode,
        SeriesId = series,
        SeasonId = "31",
        PlexSectionId = section,
        RunTimeTicks = 6000_000_000,
        UserData = new EmbyUserData
        {
            Played = played,
            PlaybackPositionTicks = resume ? 1800_000_000 : 0,
            PlayedPercentage = resume ? 30 : played ? 100 : 0
        }
    };

    private static string PlexLabels(EmbyItem item, PlexMenuCapabilities caps) =>
        string.Join(" | ", ItemMenu.For(item, plex: true, plexMenu: caps)
            .Select(row => row.IsRule ? "──" : row.Label));
}
