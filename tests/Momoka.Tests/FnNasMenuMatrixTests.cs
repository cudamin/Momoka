using System.Text.Json.Nodes;
using Momoka.Emby;
using Momoka.FnNas;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 飞牛「更多」菜单矩阵（官方 0.9.8 Dq / Eq / Gq）与库封面数据校验。
/// 每个用例同时核对菜单项、顺序、分隔线、Allows/Supports 一致性，矩阵说明见 docs/飞牛影视-更多菜单对照.md。
/// </summary>
internal static class FnNasMenuMatrixTests
{
    private static readonly HashSet<ItemCommand> Managed =
    [
        ItemCommand.Subtitles, ItemCommand.ManageVersions, ItemCommand.FnNasMatch, ItemCommand.FnNasUnmatch,
        ItemCommand.RefreshMetadata, ItemCommand.EditMetadata, ItemCommand.RemoveFromLibrary, ItemCommand.Delete,
        ItemCommand.ScanLibrary, ItemCommand.FnNasLibraryPoster, ItemCommand.FnNasManageEpisodes,
        ItemCommand.FnNasLibraryFiles, ItemCommand.FnNasLibrarySettings
    ];

    public static void Register()
    {
        Test("飞牛菜单矩阵：条目类型 × 管理员/普通用户 × 已刮削/未刮削", () =>
        {
            var admin = new ItemMenuPermissions(IsAdministrator: true, CanDeleteContent: true);
            var plain = new ItemMenuPermissions(IsAdministrator: false, CanDeleteContent: true);

            AssertMenu(Item(EmbyItemType.Movie, "trim-1"), admin,
                "管理字幕… | 管理版本, 手动匹配影片, 解除匹配影片 | 刷新元数据, 编辑元数据 | 移出媒体库…, 删除");
            AssertMenu(Item(EmbyItemType.Movie), admin,
                "管理字幕… | 手动匹配影片 | 刷新元数据, 编辑元数据 | 移出媒体库…, 删除");
            AssertMenu(Item(EmbyItemType.Series, "trim-1"), admin,
                "手动匹配影片, 解除匹配影片 | 刷新元数据, 编辑元数据 | 删除");
            AssertMenu(Item(EmbyItemType.Series), admin,
                "手动匹配影片 | 刷新元数据, 编辑元数据 | 删除");
            // 官方季菜单首位「管理剧集」（canManageEpisodes）。
            AssertMenu(Item(EmbyItemType.Season), admin, "管理剧集 | 删除");
            AssertMenu(Item(EmbyItemType.Season, "trim-1"), admin, "管理剧集 | 删除");
            AssertMenu(Item(EmbyItemType.Episode, "trim-1"), admin,
                "管理字幕… | 管理版本 | 移出媒体库…, 删除");
            AssertMenu(Item(EmbyItemType.Episode), admin,
                "管理字幕… | 移出媒体库…, 删除");
            AssertMenu(Item(EmbyItemType.Video), admin,
                "管理字幕… | 手动匹配影片 | 刷新元数据, 编辑元数据 | 移出媒体库…, 删除");
            AssertMenu(Item(EmbyItemType.Folder), admin,
                "手动匹配影片 | 刷新元数据, 编辑元数据 | 删除");
            AssertMenu(Item(EmbyItemType.CollectionFolder), admin,
                "扫描媒体库, 刷新元数据, 库文件视图, 编辑库封面…, 库设置");
            // 人物：管理员可编辑元数据；刷新元数据要求 trim_id（官方 canRefreshMetadata）。
            AssertMenu(Item(EmbyItemType.Person), admin, "编辑元数据");
            AssertMenu(Item(EmbyItemType.Person, "trim-1"), admin, "刷新元数据, 编辑元数据");

            // 普通用户照官方 Dq 只留字幕（文件）与条目自己的状态行，管理项全收起。
            AssertMenu(Item(EmbyItemType.Movie, "trim-1"), plain, "管理字幕…");
            AssertMenu(Item(EmbyItemType.Episode, "trim-1"), plain, "管理字幕…");
            AssertMenu(Item(EmbyItemType.Video), plain, "管理字幕…");
            AssertMenu(Item(EmbyItemType.Series, "trim-1"), plain, "");
            AssertMenu(Item(EmbyItemType.Season), plain, "");
            AssertMenu(Item(EmbyItemType.Person, "trim-1"), plain, "");
            AssertMenu(Item(EmbyItemType.Folder), plain, "");
            AssertMenu(Item(EmbyItemType.CollectionFolder), plain, "");

            // 明确 CanDeleteContent=false：删除、管理版本、移出媒体库收起；刷新/编辑/匹配照官方仍按 isAdmin。
            AssertMenu(Item(EmbyItemType.Movie, "trim-1"), admin with { CanDeleteContent = false },
                "管理字幕… | 手动匹配影片, 解除匹配影片 | 刷新元数据, 编辑元数据");

            // 官方 canRescrap 排除「其他」库：不摆「手动匹配影片」。
            var otherMovie = Item(EmbyItemType.Movie, "trim-1");
            otherMovie.FnNasOtherLibrary = true;
            AssertMenu(otherMovie, admin,
                "管理字幕… | 管理版本, 解除匹配影片 | 刷新元数据, 编辑元数据 | 移出媒体库…, 删除");
            var otherVideo = Item(EmbyItemType.Video);
            otherVideo.FnNasOtherLibrary = true;
            AssertMenu(otherVideo, admin,
                "管理字幕… | 刷新元数据, 编辑元数据 | 移出媒体库…, 删除");
            var otherFolder = Item(EmbyItemType.Folder);
            otherFolder.FnNasOtherLibrary = true;
            AssertMenu(otherFolder, admin, "刷新元数据, 编辑元数据 | 删除");

            // 官方 canDelete 在「其他」库库卡/库根列表页不给（FnNasDeleteBlocked）：删除与移出媒体库收起。
            var blockedVideo = Item(EmbyItemType.Video);
            blockedVideo.FnNasOtherLibrary = true;
            blockedVideo.FnNasDeleteBlocked = true;
            AssertMenu(blockedVideo, admin, "管理字幕… | 刷新元数据, 编辑元数据");
            var blockedFolder = Item(EmbyItemType.Folder);
            blockedFolder.FnNasOtherLibrary = true;
            blockedFolder.FnNasDeleteBlocked = true;
            AssertMenu(blockedFolder, admin, "刷新元数据, 编辑元数据");
            var blockedEpisode = Item(EmbyItemType.Episode, "trim-1");
            blockedEpisode.FnNasOtherLibrary = true;
            blockedEpisode.FnNasDeleteBlocked = true;
            AssertMenu(blockedEpisode, admin, "管理字幕… | 管理版本");
            AssertMenu(blockedEpisode, admin with { CanDeleteContent = false }, "管理字幕…");

            // 权限未知（默认）：按可用显示，但「移出媒体库…」仍要求明确 IsAdministrator==true（与 Allows 一致）。
            AssertMenu(Item(EmbyItemType.Movie, "trim-1"), default,
                "管理字幕… | 管理版本, 手动匹配影片, 解除匹配影片 | 刷新元数据, 编辑元数据 | 删除");
        });

        Test("飞牛菜单矩阵：继续观看记录给移除与重新播放，卡片回收后收起", () =>
        {
            var item = Item(EmbyItemType.Movie, "trim-1");
            item.Id = "resume-1";
            item.IsFnNasResumeRecord = true;
            var entries = ItemMenu.For(item, fnNas: true, allowResumeRemoval: true, permissions: new(IsAdministrator: true, CanDeleteContent: true));
            var labels = entries.Where(entry => entry.Command is ItemCommand.RemoveContinueWatching or ItemCommand.RestartPlay)
                .Select(entry => entry.Label).ToArray();
            Assert.Equal("从继续观看移除,重新播放", string.Join(',', labels));
            Assert.True(entries.Single(entry => entry.Command == ItemCommand.RestartPlay).Command is { } restart
                && ItemMenu.Supports(restart, false, true) && ItemMenu.Allows(restart, new(IsAdministrator: true), MediaServerKind.FnNas, item));
            var shown = ItemMenu.ForDisplay(entries, item, source: MediaServerKind.FnNas);
            Assert.Equal("从继续观看移除,继续播放,重新播放,删除", string.Join(',', shown.Select(row => row.Label)));
            Assert.Equal(ItemCommand.Play, shown[1].Command);
            Assert.Equal(ItemCommand.RestartPlay, shown[2].Command);
            var limited = ItemMenu.For(item, fnNas: true, allowResumeRemoval: true, permissions: new(IsAdministrator: false));
            Assert.True(limited.SequenceEqual(shown.Take(3)));
            Assert.False(ItemMenu.For(item, fnNas: true).Any(row => row.Command is ItemCommand.RemoveContinueWatching or ItemCommand.RestartPlay));
            var closed = ItemMenu.For(item, fnNas: true, permissions: new(IsAdministrator: true), allowResumeRemoval: false);
            var ordinary = ItemMenu.ForDisplay(closed, item, source: MediaServerKind.FnNas);
            Assert.Equal(ItemCommand.PlayFromBeginning, ordinary.Single(row => row.Label == "从头开始").Command);
            Assert.False(closed.Any(entry => entry.Command is ItemCommand.RemoveContinueWatching or ItemCommand.RestartPlay));
        });

        Test("飞牛菜单矩阵：所有组合的 Allows/Supports 与分隔线一致", () =>
        {
            var permissionsSet = new[]
            {
                new ItemMenuPermissions(),
                new ItemMenuPermissions(IsAdministrator: true),
                new ItemMenuPermissions(IsAdministrator: true, CanDeleteContent: true),
                new ItemMenuPermissions(IsAdministrator: true, CanDeleteContent: false),
                new ItemMenuPermissions(IsAdministrator: false, CanDeleteContent: true),
                new ItemMenuPermissions(IsAdministrator: false, CanManageSubtitles: false),
                new ItemMenuPermissions(IsAdministrator: true, CanManageSubtitles: false),
            };
            var types = new[]
            {
                EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Season, EmbyItemType.Episode,
                EmbyItemType.Video, EmbyItemType.Folder, EmbyItemType.CollectionFolder, EmbyItemType.Person
            };
            foreach (var type in types)
                foreach (var trimmed in new[] { null, "trim-1" })
                    foreach (var permissions in permissionsSet)
                    {
                        var item = Item(type, trimmed);
                        if (type is EmbyItemType.Movie or EmbyItemType.Episode or EmbyItemType.Video) item.Id = "item";
                        var entries = ItemMenu.For(item, fnNas: true, permissions: permissions);
                        var caseName = $"{type}/{trimmed ?? "无trim"}/{permissions}";
                        Assert.False(entries.Count > 0 && entries[0].Command is null, caseName + " 不能以分隔线开头");
                        Assert.False(entries.Count > 0 && entries[^1].Command is null, caseName + " 不能以分隔线结尾");
                        for (var index = 1; index < entries.Count; index++)
                            Assert.False(entries[index].Command is null && entries[index - 1].Command is null, caseName + " 不能有连续分隔线");
                        foreach (var entry in entries)
                        {
                            if (entry.Command is not { } command) continue;
                            Assert.True(ItemMenu.Supports(command, false, true), $"{caseName} 的命令 {command} 应在飞牛支持范围内");
                            Assert.True(ItemMenu.Allows(command, permissions, MediaServerKind.FnNas, item),
                                $"{caseName} 的菜单项 {command} 必须通过 Allows（迟到的点击共用同一判据）");
                        }
                    }
        });

        Test("飞牛库卡：普通用户只留打开，管理员才见扫描/刷新/编辑库封面", () =>
        {
            var library = new EmbyItem
            {
                Id = "library",
                Name = "电影库",
                Type = EmbyItemType.CollectionFolder,
                CollectionType = "movies",
                IsFolder = true,
                FnNasLibraryGuid = "library"
            };
            var admin = new ItemMenuPermissions(IsAdministrator: true, CanDeleteContent: true);
            var adminEntries = ItemMenu.For(library, fnNas: true, permissions: admin);
            Assert.True(adminEntries.Any(entry => entry.Command == ItemCommand.Open && entry.Label == "打开"));
            var labels = adminEntries.Where(entry => entry.Command is not null && Managed.Contains(entry.Command.Value))
                .Select(entry => entry.Label).ToArray();
            Assert.Equal("扫描媒体库,刷新元数据,库文件视图,编辑库封面…,库设置", string.Join(',', labels));
            var plainEntries = ItemMenu.For(library, fnNas: true, permissions: new(IsAdministrator: false));
            Assert.True(plainEntries.Any(entry => entry.Command == ItemCommand.Open));
            Assert.False(plainEntries.Any(entry => entry.Command is not null && Managed.Contains(entry.Command.Value)));
            // 飞牛媒体库不参与 item/list 分页与 Emby 专属命令。
            foreach (var command in new[] { ItemCommand.ScanLibraryFiles, ItemCommand.ChangeCover, ItemCommand.Identify })
                Assert.False(ItemMenu.Supports(command, false, true), $"飞牛不支持 {command}");
        });

        Test("飞牛库封面数据：getPoster 读数、单张封面校验与错误文案", () =>
        {
            var multiple = FnNasLibraryPoster.Read(new JsonObject
            {
                ["poster_type"] = 0,
                ["poster"] = "/poster/a.webp",
                ["posters"] = new JsonArray("/poster/a.webp", "/poster/b.webp", "/poster/a.webp", "/poster/c.webp")
            });
            Assert.Equal(FnNasLibraryPoster.Multiple, multiple.PosterType);
            Assert.False(multiple.IsSingle);
            Assert.Equal(3, multiple.Posters.Count);
            Assert.Equal("多张封面墙", multiple.ModeLabel);
            Assert.True(multiple.Summary.Contains("3 张海报候选", StringComparison.Ordinal));

            var single = FnNasLibraryPoster.Read(new JsonObject
            {
                ["poster_type"] = 1,
                ["poster"] = "/image/temp/hash.webp",
                ["posters"] = new JsonArray()
            });
            Assert.True(single.IsSingle);
            Assert.True(single.Summary.Contains("/image/temp/hash.webp", StringComparison.Ordinal));
            var emptySingle = FnNasLibraryPoster.Read(new JsonObject { ["poster_type"] = 1, ["poster"] = "" });
            Assert.True(emptySingle.Summary.Contains("还没有上传图片", StringComparison.Ordinal));

            Assert.True(FnNasLibraryPoster.Problem(FnNasLibraryPoster.Single, "") is not null, "单张封面没有图不能保存");
            Assert.True(FnNasLibraryPoster.Problem(FnNasLibraryPoster.Single, null) is not null);
            Assert.True(FnNasLibraryPoster.Problem(FnNasLibraryPoster.Single, "/image/temp/hash.webp") is null);
            Assert.True(FnNasLibraryPoster.Problem(FnNasLibraryPoster.Multiple, "") is null);

            Assert.True(FnNasLibraryPoster.SaveFailure(-6, "x").Contains("找不到这个媒体库", StringComparison.Ordinal));
            Assert.True(FnNasLibraryPoster.SaveFailure(-5, "x").Contains("没有执行此操作的权限", StringComparison.Ordinal));
            Assert.Equal("失败详情", FnNasLibraryPoster.SaveFailure(-4, "失败详情"));
        });

        Test("飞牛库封面上传校验：扩展名、大小与路径分隔符", () =>
        {
            FnNasPosterUpload.Validate([1, 2, 3], "cover.PNG");
            Assert.Throws<ArgumentException>(() => FnNasPosterUpload.Validate([], "cover.png"));
            Assert.Throws<ArgumentException>(() => FnNasPosterUpload.Validate([1], "cover.gif"));
            Assert.Throws<ArgumentException>(() => FnNasPosterUpload.Validate([1], "../cover.png"));
            Assert.Throws<ArgumentException>(() => FnNasPosterUpload.Validate([1], "a\nb.png"));
            Assert.Throws<ArgumentException>(() => FnNasPosterUpload.Validate(new byte[FnNasPosterUpload.MaxBytes + 1], "cover.jpg"));
            Assert.True(FnNasPosterUpload.Extensions.Contains(".webp"));
        });

        Test("飞牛适配器：「其他」库卡与查询结果带库分类上下文，文件夹下钻不阻断删除", () =>
        {
            var other = FnNasMediaAdapter.Library(new JsonObject { ["guid"] = "lib-other", ["name"] = "其他", ["category"] = "Others" });
            Assert.Equal("homevideos", other.CollectionType);
            Assert.True(other.FnNasOtherLibrary);
            Assert.True(other.FnNasDeleteBlocked);
            var movies = FnNasMediaAdapter.Library(new JsonObject { ["guid"] = "lib-movies", ["name"] = "电影", ["category"] = "Movie" });
            Assert.False(movies.FnNasOtherLibrary);
            Assert.False(movies.FnNasDeleteBlocked);
        });

        Test("飞牛适配器：trim_id 进条目字段，空串按未刮削处理", () =>
        {
            var scraped = FnNasMediaAdapter.Item(new JsonObject { ["guid"] = "m", ["type"] = "Movie", ["trim_id"] = "trim-9" });
            Assert.Equal("trim-9", scraped.FnNasTrimId);
            Assert.False(scraped.ProviderIds.ContainsKey("Tmdb"), "trim_id 不是 TMDB ID，不能写进 ProviderIds");
            var unscraped = FnNasMediaAdapter.Item(new JsonObject { ["guid"] = "m", ["type"] = "Movie", ["trim_id"] = "" });
            Assert.True(unscraped.FnNasTrimId is null);
        });
    }

    private static EmbyItem Item(string type, string? trim = null) => new()
    {
        Id = "item",
        Name = "条目",
        Type = type,
        IsFolder = type is EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.Folder,
        FnNasTrimId = trim
    };

    /// <summary>
    /// 把菜单收窄到管理类命令，并按分隔线分组拼成可读串（组间「 | 」，组内「, 」）。
    /// 期望串用同样的写法：例如「管理字幕… | 管理版本, 删除」。
    /// </summary>
    private static void AssertMenu(EmbyItem item, ItemMenuPermissions permissions, string expected)
    {
        var entries = ItemMenu.For(item, fnNas: true, permissions: permissions);
        var groups = new List<List<string>>();
        var current = new List<string>();
        var seen = false;
        foreach (var entry in entries)
        {
            if (entry.Command is { } command && Managed.Contains(command)) { current.Add(entry.Label); seen = true; }
            else if (entry.Command is null && seen && current.Count > 0) { groups.Add(current); current = []; }
        }
        if (current.Count > 0) groups.Add(current);
        var actual = string.Join(" | ", groups.Select(group => string.Join(", ", group)));
        var wanted = string.Join(" | ", expected.Split('|', StringSplitOptions.TrimEntries)
            .Select(group => string.Join(", ", group.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)))
            .Where(group => group.Length > 0));
        Assert.Equal(wanted, actual);
    }
}
