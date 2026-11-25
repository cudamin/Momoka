using System.ComponentModel;
using System.Reflection;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.LocalMedia;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class DetailActionReadinessTests
{
    private static void RegisterLocalMediaInfoTests(Assembly assembly, string root)
    {
        Test("本地媒体信息：未登录剧页首次加载和刷新均显示首集文件表并通知标题显隐", () =>
        {
            using var fixture = new Fixture(assembly, root, Shape.Series);
            fixture.SignOut();
            var first = LocalInfoEntry(root, "first", 1);
            var second = LocalInfoEntry(root, "second", 2);
            var series = LocalInfoItem(assembly, "Series", "local-info", new[] { second, first });
            var episodes = new[] { LocalInfoItem(assembly, "Episode", second), LocalInfoItem(assembly, "Episode", first) };
            fixture.Reattach(series, episodes);
            var rows = fixture.Get("InfoRows");
            var notices = new List<string>();
            ((INotifyPropertyChanged)fixture.Vm).PropertyChanged += (_, args) => notices.Add(args.PropertyName ?? "");

            for (var load = 0; load < 2; load++)
            {
                Await(fixture.Load());
                AssertLocalInfo(fixture, first.TargetPath, first.Source.Length);
                Assert.True(ReferenceEquals(rows, fixture.Get("InfoRows")), "刷新不能替换绑定集合");
                Assert.Equal(episodes[1], fixture.Get("PlayTarget"));
            }
            Assert.True(notices.Contains("MediaInfoVisibility"), "媒体信息标题没有显隐通知");
            Assert.True(notices.Contains("InfoVisibility"));
            Assert.True(notices.Contains("OtherInfoRuleVisibility"));
            Assert.Equal(0, fixture.Transport.TotalRequests, "本机详情不应发起服务器请求");
        });
        Test("本地媒体信息：切换媒体源后表格文件与大小跟随当前来源", () =>
        {
            using var fixture = new Fixture(assembly, root, Shape.Series);
            fixture.SignOut();
            var entry = LocalInfoEntry(root, "first", 1);
            var episode = LocalInfoItem(assembly, "Episode", entry);
            var alternate = new MediaSource
            {
                Id = "alternate",
                Name = "alternate.mp4",
                Path = Path.Combine(root, "artifacts", "local-info", "alternate.mp4"),
                Container = "mp4",
                Size = 987_654_321
            };
            episode.MediaSources.Add(alternate);
            fixture.Reattach(LocalInfoItem(assembly, "Series", "local-info", new[] { entry }), [episode]);
            Await(fixture.Load());
            AssertLocalInfo(fixture, entry.TargetPath, entry.Source.Length);

            var sources = (IEnumerable<SourceRow>)fixture.Get("Sources")!;
            fixture.Vm.GetType().GetProperty("SelectedSource")!.SetValue(fixture.Vm, sources.Single(row => row.Source == alternate));
            AssertLocalInfo(fixture, alternate.Path!, alternate.Size!.Value);
            Assert.Equal("MP4", LocalInfoRows(fixture).Single(row => row.Label == "格 式：").Value);
            Assert.Equal(0, fixture.Transport.TotalRequests);
        });
        Test("本地媒体信息：离页后切换电影单集与空剧集不残留旧文件表", () =>
        {
            using var fixture = new Fixture(assembly, root, Shape.Series);
            fixture.SignOut();
            var entry = LocalInfoEntry(root, "series", 1);
            fixture.Reattach(LocalInfoItem(assembly, "Series", "local-info", new[] { entry }),
                [LocalInfoItem(assembly, "Episode", entry)]);
            Await(fixture.Load());
            AssertLocalInfo(fixture, entry.TargetPath, entry.Source.Length);

            foreach (var method in new[] { "Movie", "Episode" })
            {
                var next = LocalInfoEntry(root, method, 3);
                var item = LocalInfoItem(assembly, method, next);
                fixture.Reattach(item, item.Type == EmbyItemType.Episode ? [item] : []);
                Await(fixture.Load());
                AssertLocalInfo(fixture, next.TargetPath, next.Source.Length);
            }

            fixture.Reattach(new EmbyItem { Id = "empty-local", Name = "empty", Type = EmbyItemType.Series, IsLocal = true });
            Await(fixture.Load());
            Assert.Equal(0, LocalInfoRows(fixture).Length);
            Assert.Equal("Collapsed", fixture.Get("MediaInfoVisibility")?.ToString());
            Assert.Equal("Collapsed", fixture.Get("InfoVisibility")?.ToString());
            Assert.Equal(0, fixture.Transport.TotalRequests);
        });
        Test("本地媒体信息：剧页单集无媒体源时收起文件表与标题", () =>
        {
            using var fixture = new Fixture(assembly, root, Shape.Series);
            fixture.SignOut();
            var entry = LocalInfoEntry(root, "missing-source", 1);
            var episode = LocalInfoItem(assembly, "Episode", entry);
            episode.MediaSources.Clear();
            fixture.Reattach(LocalInfoItem(assembly, "Series", "local-info", new[] { entry }), [episode]);
            Await(fixture.Load());
            Assert.Equal(0, LocalInfoRows(fixture).Length);
            Assert.Equal("Collapsed", fixture.Get("MediaInfoVisibility")?.ToString());
            Assert.Equal(0, fixture.Transport.TotalRequests);
        });
    }

    // 执行真实的本机索引映射；路径只指向匿名夹具目录，不打开或播放文件。
    private static EmbyItem LocalInfoItem(Assembly assembly, string method, params object[] args) =>
        (EmbyItem)assembly.GetType("Momoka.Shell.Media.LocalMediaItems", true)!
            .GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, args)!;

    private static LocalMediaLibraryEntry LocalInfoEntry(string root, string id, int episode)
    {
        var path = Path.Combine(root, "artifacts", "local-info", $"{id}.S01E{episode:00}.1080p.mkv");
        return new(id, "local-info", new(path, 123_456_789 + episode, DateTime.UnixEpoch), path,
            new("anonymous series", 2026, LocalMediaType.Episode, "tmdb", "123")
            { Season = 1, Episode = episode }, [], DateTimeOffset.UnixEpoch, true, true);
    }

    private static InfoRow[] LocalInfoRows(Fixture fixture) => ((IEnumerable<InfoRow>)fixture.Get("InfoRows")!).ToArray();

    private static void AssertLocalInfo(Fixture fixture, string path, long size)
    {
        var rows = LocalInfoRows(fixture);
        Assert.Equal(4, rows.Length, "没有真实轨道信息时只显示文件、格式、大小和路径");
        Assert.Equal(Path.GetFileNameWithoutExtension(path), rows.Single(row => row.Label == "文 件：").Value);
        Assert.Equal(Path.GetExtension(path).TrimStart('.').ToUpperInvariant(), rows.Single(row => row.Label == "格 式：").Value);
        Assert.Equal(TimeFormat.FileSize(size), rows.Single(row => row.Label == "大 小：").Value);
        Assert.Equal(Path.GetDirectoryName(path), rows.Single(row => row.Label == "路 径：").Value);
        Assert.Equal("Visible", fixture.Get("MediaInfoVisibility")?.ToString());
        Assert.Equal("Visible", fixture.Get("InfoVisibility")?.ToString());
        Assert.False(fixture.Busy);
    }
}
