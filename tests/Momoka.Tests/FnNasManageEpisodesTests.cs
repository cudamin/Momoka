using System.Text.Json.Nodes;
using Momoka.FnNas;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>飞牛「管理剧集」纯逻辑（官方 QG/MG/AG/jG/YG/PG）与人物编辑表单校验。</summary>
internal static class FnNasManageEpisodesTests
{
    public static void Register()
    {
        Test("飞牛管理剧集：季集号钳制、越界强制重刮、未知集保持 -1", () =>
        {
            var state = FnNasManageEpisodes.Create("第一季", "trim-1",
            [
                File("m1", 1, 1, "E01.mkv"),
                File("m2", 1, 0, "E00.mkv"),
                File("m3", 1000000, 1000000, "E1000000.mkv"),
                File("m4", 1, -1, "unknown.mkv"),
                File("m5", -1, 5, "noseason.mkv")
            ]);
            var rows = state.Rows;
            Assert.Equal(5, rows.Count);
            Assert.Equal(1, rows[0].Episode);
            Assert.False(rows[0].RequiresRescrap);
            Assert.Equal("1", rows[0].SeasonText);
            Assert.Equal("1", rows[0].EpisodeText);

            // 集号 0 钳到 1 并强制重刮；季号 0 合法（特别篇）。
            Assert.Equal(1, rows[1].Episode);
            Assert.True(rows[1].RequiresRescrap);
            Assert.Equal("1", rows[1].EpisodeText);

            // 越界钳到 999999。
            Assert.Equal(999999, rows[2].Season);
            Assert.Equal(999999, rows[2].Episode);
            Assert.True(rows[2].RequiresRescrap);
            Assert.Equal("999999", rows[2].EpisodeText);

            // 未知集 -1 不重刮，也没有默认草稿文本。
            Assert.True(rows[3].UnknownEpisode);
            Assert.Equal(-1, rows[3].Episode);
            Assert.False(rows[3].RequiresRescrap);
            Assert.Null(rows[3].EpisodeText);
            Assert.Equal("第 1 季 · 未知集", rows[3].SeasonEpisodeText);

            // 未知季 -1 显示「未知季」，季草稿为空。
            Assert.Equal(-1, rows[4].Season);
            Assert.Null(rows[4].SeasonText);
            Assert.Equal("未知季 · 第 5 集", rows[4].SeasonEpisodeText);

            var tabs = state.ReadTabs();
            Assert.True(tabs.ShowUnknownTab);
            Assert.Equal(1, tabs.UnknownEpisodeFiles.Count);
            Assert.Equal("m4", tabs.UnknownEpisodeFiles[0].MediaGuid);
        });

        Test("飞牛管理剧集：待改号集合按草稿与原值字符串比较，空草稿回到默认值", () =>
        {
            var state = FnNasManageEpisodes.Create("第一季", "trim-1",
            [
                File("m1", 1, 1, "E01.mkv"),
                File("m2", 1, 2, "E02.mkv"),
                File("m3", 1, 3, "E03.mkv")
            ]);
            Assert.Equal(0, state.RescrapChanges().Count);
            Assert.Null(state.RescrapBody());

            // 只改 m1 的集号；m2 标删；m3 改成带前导零的 "03"（字符串比较，与官方一致会触发重刮）。
            state.SetEpisodeDraft("m1", "5");
            state.ToggleMarkedForDeletion("m2");
            state.SetEpisodeDraft("m3", "03");
            var changes = state.RescrapChanges();
            Assert.Equal(2, changes.Count);
            Assert.Equal("m1", changes[0].MediaGuid);
            Assert.Equal(1, changes[0].SeasonNumber);
            Assert.Equal(5, changes[0].EpisodeNumber);
            Assert.Equal("m3", changes[1].MediaGuid);
            Assert.Equal(3, changes[1].EpisodeNumber);

            var body = state.RescrapBody()!;
            Assert.Equal("trim-1", body["media_items"]![0]!["source_id"]!.GetValue<string>());
            Assert.Equal("trim_id", body["media_items"]![0]!["source"]!.GetValue<string>());
            Assert.Equal(2, body["media_items"]!.AsArray().Count);

            // 清空草稿（空串）回到默认值，m1/m3 不再进入重刮。
            state.SetEpisodeDraft("m1", "");
            state.SetEpisodeDraft("m3", " ");
            Assert.Equal(0, state.RescrapChanges().Count);
            Assert.Equal("1", state.Find("m1")!.EpisodeText);

            // 标删的行不进入重刮，只进入待删集合。
            Assert.Equal("m2", state.PendingDeletion().Single().MediaGuid);
        });

        Test("飞牛管理剧集：季号为空/未知且集号已知时归 1，集号清空时为 -1（官方 DG/OG）", () =>
        {
            var state = FnNasManageEpisodes.Create("第一季", "trim-1",
            [
                File("m1", 1, 2, "E02.mkv"),
                File("m2", 1, -1, "unknown.mkv")
            ]);
            // 季号清空、集号改 7 → 季号归 1。
            state.SetSeasonDraft("m1", "");
            state.SetEpisodeDraft("m1", "7");
            var first = state.RescrapChanges().Single(change => change.MediaGuid == "m1");
            Assert.Equal(1, first.SeasonNumber);
            Assert.Equal(7, first.EpisodeNumber);

            // 集号清空回到默认值（原值 2），季号改 2 后仍待改号。
            state.SetSeasonDraft("m1", "2");
            state.SetEpisodeDraft("m1", "");
            var second = state.RescrapChanges().Single(change => change.MediaGuid == "m1");
            Assert.Equal(2, second.SeasonNumber);
            Assert.Equal(2, second.EpisodeNumber);

            // 未知集行不填集号时提交 -1；季号给 2 时保留 2。
            state.SetSeasonDraft("m2", "2");
            var third = state.RescrapChanges().Single(change => change.MediaGuid == "m2");
            Assert.Equal(2, third.SeasonNumber);
            Assert.Equal(-1, third.EpisodeNumber);

            // 未知集行给出集号草稿后进入重刮；季号清空归 1。
            state.SetSeasonDraft("m2", "");
            state.SetEpisodeDraft("m2", "4");
            var fourth = state.RescrapChanges().Single(change => change.MediaGuid == "m2");
            Assert.Equal(1, fourth.SeasonNumber);
            Assert.Equal(4, fourth.EpisodeNumber);

            // 没有 trim_id 时即使有草稿也不生成正文（官方弹窗只读）。
            var unscraped = FnNasManageEpisodes.Create("第一季", "", [File("m9", 1, 1, "E01.mkv")]);
            unscraped.SetEpisodeDraft("m9", "2");
            Assert.Equal(1, unscraped.RescrapChanges().Count);
            Assert.Null(unscraped.RescrapBody());
        });

        Test("飞牛管理剧集：只移除成功确认的快照，保留其他文件的草稿、标记与重试正文", () =>
        {
            var state = FnNasManageEpisodes.Create("第一季", "trim-s",
                [File("a", 1, 1, "A.mkv"), File("b", 1, 1, "B.mkv"), File("c", 1, 3, "C.mkv")]);
            state.SetEpisodeDraft("a", "4");
            state.SetEpisodeDraft("b", "5");
            state.ToggleMarkedForDeletion("a");
            state.ToggleMarkedForDeletion("c");
            var original = state.RescrapBody()!.ToJsonString();
            state.ApplyRemoval(["a", "a", "missing"]);
            Assert.Null(state.Find("a"));
            Assert.False(state.ToggleMarkedForDeletion("a"));
            Assert.False(state.SetEpisodeDraft("a", "8"));
            Assert.False(state.ReadTabs().ShowMultipleVersionsTab);
            Assert.Equal("b", state.ReadGrouping().SortedFiles.Single().MediaGuid);
            Assert.Equal("c", state.PendingDeletion().Single().MediaGuid);
            Assert.Equal("5", state.Find("b")!.DraftEpisode);
            Assert.Equal(original, state.RescrapBody()!.ToJsonString());
            state.ApplyRemoval(["c"]);
            Assert.Equal(0, state.ReadTabs().MarkedCount);
            Assert.Equal(1, state.Rows.Count);
            Assert.Equal(original, state.RescrapBody()!.ToJsonString());
        });

        Test("飞牛管理剧集：标签页可见性与多版本分组按原文件集号判定", () =>
        {
            var state = FnNasManageEpisodes.Create("第一季", "trim-1",
            [
                File("m1", 1, 1, "E01-a.mkv"),
                File("m2", 1, 1, "E01-b.mkv"),
                File("m3", 1, 2, "E02.mkv"),
                File("m4", 1, -1, "unknown.mkv")
            ]);
            var tabs = state.ReadTabs();
            Assert.Equal(4, tabs.AllFiles.Count);
            Assert.True(tabs.ShowUnknownTab);
            Assert.True(tabs.ShowMultipleVersionsTab);
            Assert.Equal("m1,m2", string.Join(',', tabs.MultipleVersionsFiles.Select(row => row.MediaGuid)));
            Assert.Equal(0, tabs.MarkedCount);

            var versionGroups = state.ReadVersionGroups(tabs.MultipleVersionsFiles);
            Assert.Equal(1, versionGroups.Count);
            Assert.Equal(1, versionGroups[0].EpisodeNumber);
            Assert.Equal(2, versionGroups[0].Files.Count);

            // 标记 m1 后：全部页少一行，多版本页仍按「全部文件计数 > 1」列出未标删的 m2。
            state.ToggleMarkedForDeletion("m1");
            tabs = state.ReadTabs();
            Assert.Equal(3, tabs.AllFiles.Count);
            Assert.Equal(1, tabs.MarkedCount);
            Assert.Equal("m2", string.Join(',', tabs.MultipleVersionsFiles.Select(row => row.MediaGuid)));
            Assert.Equal("m1", string.Join(',', tabs.MarkedForDeletionFiles.Select(row => row.MediaGuid)));

            // 没有未知集/多版本的文件：标签页隐藏。
            var plain = FnNasManageEpisodes.Create("第一季", "trim-1", [File("m1", 1, 1, "E01.mkv"), File("m2", 1, 2, "E02.mkv")]);
            var plainTabs = plain.ReadTabs();
            Assert.False(plainTabs.ShowUnknownTab);
            Assert.False(plainTabs.ShowMultipleVersionsTab);
        });

        Test("飞牛管理剧集：每 30 集一组、组标签、隐藏全标删组与分组显示阈值", () =>
        {
            var files = Enumerable.Range(1, 35).Select(number => File($"m{number}", 1, number, $"E{number:00}.mkv")).ToList();
            var state = FnNasManageEpisodes.Create("第一季", "trim-1", files);
            var grouping = state.ReadGrouping();
            Assert.Equal(35, grouping.SortedFiles.Count);
            Assert.Equal(2, grouping.Groups.Count);
            Assert.Equal("1 - 30", grouping.Groups[0].Label);
            Assert.Equal("31 - 35", grouping.Groups[1].Label);
            Assert.Equal(30, grouping.Groups[0].Files.Count);
            Assert.Equal(5, grouping.Groups[1].Files.Count);
            Assert.True(grouping.GroupsVisible);
            Assert.Equal(0, grouping.HiddenGroupIndices.Count);
            Assert.Equal(1, state.GroupIndexForEpisode(grouping.Groups, 31));

            // 全部 31–35 标删 → 第 2 组隐藏；分组按钮仍在（还有第 1 组可见）。
            foreach (var row in state.Rows.Where(row => row.OriginalEpisode >= 31)) state.ToggleMarkedForDeletion(row.MediaGuid);
            grouping = state.ReadGrouping();
            Assert.Equal(30, grouping.SortedFiles.Count);
            Assert.Equal("1", string.Join(',', grouping.HiddenGroupIndices));
            Assert.True(grouping.GroupsVisible);

            // 不足 30 个文件时不显示分组按钮（官方 groupsVisible 判据）。
            var small = FnNasManageEpisodes.Create("第一季", "trim-1", files.Take(29));
            Assert.False(small.ReadGrouping().GroupsVisible);

            // 未知集排在「全部」页末尾，不进入已知集分组。
            var withUnknown = FnNasManageEpisodes.Create("第一季", "trim-1",
                [File("u", 1, -1, "u.mkv"), .. files.Take(2)]);
            var mixed = withUnknown.ReadGrouping();
            Assert.Equal("m1,m2,u", string.Join(',', mixed.SortedFiles.Select(row => row.MediaGuid)));
            Assert.Equal("1 - 2", mixed.Groups.Single().Label);
        });

        Test("飞牛人物编辑表单：必填与长度校验，保存只改变化字段并保留锁位与头像路径", () =>
        {
            var detail = JsonNode.Parse("""
                {"guid":"p1","is_official":false,"name":"旧名","name_locked":false,"biography":"旧简介",
                 "biography_locked":false,"profile_path":"/image/temp/a.webp","profile_path_locked":true}
                """)!.AsObject();
            var edit = FnNasPersonEdit.Read(detail);
            Assert.Equal("旧名", edit.Name);
            Assert.Equal("旧简介", edit.Biography);
            Assert.False(edit.IsOfficial);
            Assert.True(edit.ProfilePathLocked);

            Assert.True(new FnNasPersonEdit(" ", "", false, false, false, false).Problem is not null);
            Assert.True(new FnNasPersonEdit(new string('a', 2001), "", false, false, false, false).Problem is not null);
            Assert.True(new FnNasPersonEdit("名字", new string('b', 5001), false, false, false, false).Problem is not null);
            Assert.Null(new FnNasPersonEdit("名字", "简介", true, false, false, false).Problem);

            Assert.False(edit.ApplyTo(detail));
            var changed = new FnNasPersonEdit("新名", "新简介", true, false, false, true);
            Assert.True(changed.ApplyTo(detail));
            Assert.Equal("新名", detail["name"]!.GetValue<string>());
            Assert.Equal("新简介", detail["biography"]!.GetValue<string>());
            Assert.True(detail["is_official"]!.GetValue<bool>());
            Assert.Equal("/image/temp/a.webp", detail["profile_path"]!.GetValue<string>());
            Assert.True(detail["profile_path_locked"]!.GetValue<bool>());
            Assert.Equal("p1", detail["guid"]!.GetValue<string>());

            // 锁住的名称/简介保留服务端原值。
            var locked = JsonNode.Parse("""{"guid":"p2","is_official":false,"name":"锁定名","name_locked":true,"biography":"锁定简介","biography_locked":true}""")!.AsObject();
            var attempt = new FnNasPersonEdit("想改", "想改简介", false, true, true, false);
            Assert.False(attempt.ApplyTo(locked));
            Assert.Equal("锁定名", locked["name"]!.GetValue<string>());
            Assert.Equal("锁定简介", locked["biography"]!.GetValue<string>());
        });
    }

    private static JsonObject File(string guid, int season, int episode, string name) => new()
    {
        ["media_guid"] = guid,
        ["filename"] = name,
        ["file_path"] = "/tv/show/" + name,
        ["season_number"] = season,
        ["episode_number"] = episode
    };
}
