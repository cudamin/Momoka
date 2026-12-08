using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Momoka.Emby;
using Momoka.LocalMedia;
using Momoka.Metadata;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

#pragma warning disable RS0030 // The synchronous console harness must await the actual asynchronous filesystem operation.
public static class LocalMediaTests
{
    public static void Register()
    {
        Test("本地媒体库移出：路径边界兼容盘符根目录并拒绝同名前缀目录", () =>
        {
            Assert.True(LocalMediaLibrary.IsWithin(@"C:\movie.mkv", @"C:\"));
            Assert.True(LocalMediaLibrary.IsWithin(@"C:\media\movie.mkv", @"C:\media"));
            Assert.False(LocalMediaLibrary.IsWithin(@"C:\media2\movie.mkv", @"C:\media"));
            Assert.False(LocalMediaLibrary.IsWithin(@"D:\media\movie.mkv", @"C:\media"));
        });

        Test("本机整理：盘符根目录可为实际扫描到的文件生成预览", () =>
        {
            using var fixture = Video();
            var source = LocalMediaOrganizer.Scan(fixture.Source, true, CancellationToken.None).Single();
            var root = Path.GetPathRoot(source.Path)!;
            var plan = LocalMediaOrganizer.Prepare(source with { RootPath = root }, fixture.Metadata, "Library", Movie());
            Assert.Equal(root, plan.Source.RootPath);
            Assert.Equal(source.Path, plan.VideoPath);
        });

        Test("本地媒体库：索引损坏时隔离本地库并保留原索引字节", () =>
        {
            using var fixture = Video();
            const string invalid = "[invalid local media index";
            var index = fixture.Write("metadata/library-index.json", invalid);
            var library = new LocalMediaLibrary(index);
            var plan = Prepare(fixture, Movie());

            Assert.Equal(0, library.Entries.Count);
            Assert.True(library.LoadError.Length > 0);
            Assert.Throws<IOException>(() => library.ExecuteAsync("library", plan, Images, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(invalid, File.ReadAllText(index));
            Assert.False(File.Exists(plan.Sidecars.Single().Path));
        });

        Test("本地媒体库：索引显式空字段阻止读取并保留原文件", () =>
        {
            var setup = IngestedLibrary();
            using var fixture = setup.Files;
            var document = JsonNode.Parse(File.ReadAllText(setup.Index))!.AsObject();
            document["Entries"]!.AsArray()[0]!["Metadata"]!["Title"] = null;
            var invalid = document.ToJsonString();
            File.WriteAllText(setup.Index, invalid);

            var reloaded = new LocalMediaLibrary(setup.Index);

            Assert.True(reloaded.LoadError.Length > 0);
            Assert.Equal(0, reloaded.Entries.Count);
            Assert.Equal(invalid, File.ReadAllText(setup.Index));
        });

        Test("本地媒体库：预览后源文件变化且未写入时重新扫描可入库", async () =>
        {
            using var fixture = Video();
            var library = new LocalMediaLibrary(Path.Combine(fixture.Metadata, "library-index.json"));
            var plan = Prepare(fixture, Movie());
            File.WriteAllText(plan.Source.Path, "anonymous changed video");

            var failure = await library.ExecuteAsync("library", plan, Images, CancellationToken.None);
            Assert.False(failure.Success);
            Assert.False(File.Exists(plan.Sidecars.Single().Path));
            Assert.False(new LocalMediaLibrary(library.FilePath).HasWriteAttempt("library", plan.Source.Path));

            var retry = Prepare(fixture, Movie());
            Assert.True((await library.ExecuteAsync("library", retry, Images, CancellationToken.None)).Success);
        });

        Test("本地媒体库：首次防重回执保存失败后允许同一会话重试", async () =>
        {
            using var fixture = Video();
            var index = Path.Combine(fixture.Metadata, "library-index.json");
            var library = new LocalMediaLibrary(index);
            var plan = Prepare(fixture, Movie());
            Directory.CreateDirectory(index);

            Assert.Throws<IOException>(() => library.ExecuteAsync("library", plan, Images, CancellationToken.None).GetAwaiter().GetResult());
            Assert.False(File.Exists(plan.Sidecars.Single().Path));
            Assert.False(library.HasWriteAttempt("library", plan.Source.Path));
            Directory.Delete(index);

            Assert.True((await library.ExecuteAsync("library", plan, Images, CancellationToken.None)).Success);
        });

        Test("本地媒体库：等待图片时拒绝替换已确认的源视频", async () =>
        {
            using var fixture = Video();
            var library = new LocalMediaLibrary(Path.Combine(fixture.Metadata, "library-index.json"));
            var plan = Prepare(fixture, Movie() with { PosterUrl = "https://example.invalid/poster.jpg" });
            Exception? replacementError = null;
            var result = await library.ExecuteAsync("library", plan, (url, token) =>
            {
                try { File.Move(plan.Source.Path, plan.Source.Path + ".old"); }
                catch (IOException error) { replacementError = error; }
                if (replacementError is null) File.WriteAllText(plan.Source.Path, "replacement");
                return Images(url, token);
            }, CancellationToken.None);

            Assert.True(result.Success, result.Summary);
            Assert.True(replacementError is IOException, "入库后索引必须仍关联确认时的源文件对象");
            Assert.Equal("video", File.ReadAllText(plan.Source.Path));
            File.Move(plan.Source.Path, plan.Source.Path + ".renamed");
        });

        Test("本地媒体库：已写海报时只重试失败的背景图", async () =>
        {
            using var fixture = Video();
            var library = new LocalMediaLibrary(Path.Combine(fixture.Metadata, "library-index.json"));
            var metadata = Movie() with
            {
                PosterUrl = "https://example.invalid/poster.jpg",
                BackdropUrl = "https://example.invalid/fanart.jpg"
            };
            var plan = Prepare(fixture, metadata);
            var initial = await library.ExecuteAsync("library", plan, (url, token) => url == metadata.BackdropUrl
                ? Task.FromException<byte[]>(new IOException("背景图暂不可用"))
                : Images(url, token), CancellationToken.None);
            var poster = plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.Poster).Path;
            var posterBytes = File.ReadAllBytes(poster);
            Assert.False(initial.Success);
            Assert.True(library.SetUserState("library", LocalMediaEntryArtwork.GroupKey(library.Entries.Single()), true, true));

            var retry = library.IncompleteRetries("library").Single();
            var requested = new List<string>();
            var completed = await library.RetryIncompleteAsync(retry, metadata, (url, token) =>
            {
                requested.Add(url);
                return Images(url, token);
            }, CancellationToken.None);

            Assert.True(completed.Success, completed.Summary);
            Assert.True(requested.SequenceEqual([metadata.BackdropUrl]));
            Assert.True(File.ReadAllBytes(poster).SequenceEqual(posterBytes));
            var reloaded = new LocalMediaLibrary(library.FilePath).Entries.Single();
            Assert.True(reloaded.Complete && reloaded.Watched && reloaded.Favorite);
        });

        Test("本地媒体库：补图在取得本轮 NFO 回执前取消时保留原入库条目", async () =>
        {
            using var fixture = Video();
            using var cancellation = new CancellationTokenSource();
            var library = new LocalMediaLibrary(Path.Combine(fixture.Metadata, "library-index.json"));
            var metadata = Movie() with { PosterUrl = "https://example.invalid/poster.jpg" };
            var plan = Prepare(fixture, metadata);
            var initial = await library.ExecuteAsync("library", plan,
                (_, _) => Task.FromException<byte[]>(new IOException("海报暂不可用")), CancellationToken.None);
            Assert.False(initial.Success);
            var entry = library.IncompleteRetries("library").Single();
            Assert.True(library.SetUserState("library", LocalMediaEntryArtwork.GroupKey(entry), true, true));
            var initialIndex = File.ReadAllText(library.FilePath);

            var retry = LocalMediaOrganizer.PrepareRetry(entry, metadata, cancellation.Token);
            var interruptible = new LocalMediaPlan(retry.Source, retry.VideoPath, retry.MetadataRoot, retry.Metadata,
                new CancelBeforeSidecarWrite(retry.Sidecars, cancellation))
            {
                Snapshots = retry.Snapshots,
                ReusedPaths = retry.ReusedPaths,
                RequiredNfo = retry.RequiredNfo
            };
            var execute = typeof(LocalMediaLibrary).GetMethod("ExecuteAsync", BindingFlags.Instance | BindingFlags.NonPublic,
                [typeof(string), typeof(LocalMediaPlan), typeof(Func<string, CancellationToken, Task<byte[]>>),
                    typeof(CancellationToken), typeof(LocalMediaLibraryEntry)])!;
            var cancelled = await (Task<LocalMediaResult>)execute.Invoke(library,
                ["library", interruptible, (Func<string, CancellationToken, Task<byte[]>>)Images, cancellation.Token, entry])!;

            Assert.True(cancelled.Cancelled);
            Assert.True(cancelled.Items.Single() is { Kind: LocalMediaOutputKind.Video, Success: true },
                "夹具必须在登记视频之后、产出本轮 NFO 回执之前取消");
            var reloaded = new LocalMediaLibrary(library.FilePath);
            Assert.True(reloaded.Entries.Single() is { IsInLibrary: true, Complete: false, Watched: true, Favorite: true },
                "取消补图应保留已入库状态及用户偏好");
            Assert.Equal(initialIndex, File.ReadAllText(library.FilePath));
            Assert.True((await reloaded.RetryIncompleteAsync(reloaded.IncompleteRetries("library").Single(), metadata, Images,
                CancellationToken.None)).Success);
        });

        Test("本地媒体库：库根目录更换后整剧只操作当前目录内的分集", async () =>
        {
            using var fixture = Video();
            var newFile = fixture.Write("new-source/episode-2.mkv", "episode 2");
            var newRoot = Path.GetDirectoryName(newFile)!;
            var library = new LocalMediaLibrary(Path.Combine(fixture.Metadata, "library-index.json"));
            var metadata = new LocalMediaMetadata("Series", 2020, LocalMediaType.Episode, "themoviedb", "100")
            { Season = 1, Episode = 1, EpisodeId = "ep-1" };
            Assert.True((await library.ExecuteAsync("library", Prepare(fixture, metadata), Images, CancellationToken.None)).Success);
            var newSource = LocalMediaOrganizer.Scan(newRoot, true, CancellationToken.None).Single();
            var newPlan = LocalMediaOrganizer.Prepare(newSource, fixture.Metadata, "Library",
                metadata with { Episode = 2, EpisodeId = "ep-2" });
            Assert.True((await library.ExecuteAsync("library", newPlan, Images, CancellationToken.None)).Success);

            var current = library.Entries.Single(entry => string.Equals(entry.Source.Path, newPlan.Source.Path, StringComparison.OrdinalIgnoreCase));
            var request = library.PrepareRemoval("library", [current], newRoot);
            Assert.True(library.Remove(request).Success);
            Assert.Equal(1, library.Entries.Single().Metadata.Episode);
            Assert.True(File.Exists(newFile));
        });

        Test("本地媒体库删除：确认后同路径替换文件不会被删除", () =>
        {
            var setup = IngestedLibrary();
            using var fixture = setup.Files;
            var entry = setup.Library.Entries.Single();
            var request = setup.Library.PrepareRemoval("library", [entry], fixture.Source, deleteSourceFiles: true);
            var replacement = setup.Plan.VideoPath + ".replacement";
            File.Move(setup.Plan.VideoPath, replacement);
            File.WriteAllText(setup.Plan.VideoPath, "replacement-video");

            var result = setup.Library.DeleteSourceFiles(request);

            Assert.False(result.Success, "确认后换成不同文件对象时必须拒删");
            Assert.Equal(1, setup.Library.Entries.Count);
            Assert.Equal("replacement-video", File.ReadAllText(setup.Plan.VideoPath));
            Assert.True(File.Exists(replacement));
        });

        Test("本地媒体库删除：确认后子目录改为指向库外原文件的符号链接时拒删", () =>
        {
            var files = new MediaFiles();
            files.Write("source/season/original.mkv", "video");
            var index = Path.Combine(files.Metadata, "library-index.json");
            var library = new LocalMediaLibrary(index);
            var source = LocalMediaOrganizer.Scan(files.Source, true, CancellationToken.None).Single();
            var plan = LocalMediaOrganizer.Prepare(source, files.Metadata, "Library", Movie());
            Assert.True(library.ExecuteAsync("library", plan, Images, CancellationToken.None).GetAwaiter().GetResult().Success);
            var request = library.PrepareRemoval("library", library.Entries, files.Source, deleteSourceFiles: true);
            var link = Path.GetDirectoryName(plan.Source.Path)!;
            var outside = Path.Combine(files.Root, "outside-season");
            Directory.CreateDirectory(outside);
            var moved = Path.Combine(outside, Path.GetFileName(plan.Source.Path));
            File.Move(plan.Source.Path, moved);
            Directory.Delete(link);
            try
            {
                Directory.CreateSymbolicLink(link, outside);
            }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
            {
                // 本机的 CreateSymbolicLink 可能已经建好链接却仍抛出「参数错误」；链接真实存在时继续用
                // 它验证拒删行为，只有确实没建出来才登记跳过。
                if (!Directory.Exists(link))
                {
                    Directory.CreateDirectory(link);
                    File.Move(moved, plan.Source.Path);
                    Skip("本地媒体库删除：确认后子目录改为指向库外原文件的符号链接时拒删",
                        "当前 Windows 环境不允许创建目录符号链接：" + error.GetType().Name);
                    files.Dispose();
                    return;
                }
            }

            try
            {
                var result = library.DeleteSourceFiles(request);
                Assert.False(result.Success, "库内子目录被链接替换后不得删除解析到库外的文件");
                Assert.True(File.Exists(moved), "原视频对象必须留在媒体库根目录之外");
                Assert.Equal(1, library.Entries.Count);
            }
            finally
            {
                Directory.Delete(link);
                Directory.CreateDirectory(link);
                if (File.Exists(moved)) File.Move(moved, plan.Source.Path);
                files.Dispose();
            }
        });

        Test("本地媒体库删除：预删索引状态保存失败时保留视频", () =>
        {
            var setup = IngestedLibrary();
            using var fixture = setup.Files;
            var entry = setup.Library.Entries.Single();
            var request = setup.Library.PrepareRemoval("library", [entry], fixture.Source, deleteSourceFiles: true);
            File.Move(setup.Index, setup.Index + ".saved");
            Directory.CreateDirectory(setup.Index);

            var result = setup.Library.DeleteSourceFiles(request);

            Assert.False(result.Success);
            Assert.False(result.Items.Single().FileDeleted);
            Assert.True(File.Exists(setup.Plan.VideoPath), "无法持久化 pending 状态时不得删视频");
            Assert.Equal(1, setup.Library.Entries.Count);
        });

        Test("本地媒体库删除：异常索引指向字幕时准备与实际删除均拒绝", () =>
        {
            var setup = IngestedLibrary();
            using var fixture = setup.Files;
            var subtitle = fixture.Write("source/movie.srt", "subtitle");
            var document = JsonNode.Parse(File.ReadAllText(setup.Index))!.AsObject();
            var saved = document["Entries"]!.AsArray().Single()!.AsObject();
            saved["Id"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("library\n" + subtitle.ToUpperInvariant())));
            saved["TargetPath"] = subtitle;
            saved["Source"]!["Path"] = subtitle;
            File.WriteAllText(setup.Index, document.ToJsonString());

            var library = new LocalMediaLibrary(setup.Index);
            var entry = library.Entries.Single();
            Assert.Throws<IOException>(() => library.PrepareRemoval("library", [entry], fixture.Source, deleteSourceFiles: true));

            var identity = LocalMediaFiles.CaptureForDeletion(setup.Plan.VideoPath, fixture.Source);
            var snapshot = new LocalMediaRemovalSnapshot(entry.Id, subtitle, fixture.Source, identity);
            var forgedRequest = new LocalMediaRemovalRequest("library", [entry], [snapshot], deleteSourceFiles: true);
            var result = library.DeleteSourceFiles(forgedRequest);

            Assert.False(result.Success, "实际删除入口也必须拒绝异常索引中的非视频路径");
            Assert.True(File.Exists(subtitle), "字幕文件必须保留");
            Assert.Equal(1, library.Entries.Count, "拒绝后条目仍留在索引");
        });

        Test("本地媒体库删除恢复：pending 且源路径缺失时重启移除索引", () =>
        {
            var setup = IngestedLibrary();
            using var fixture = setup.Files;
            var entry = setup.Library.Entries.Single();
            File.Delete(setup.Plan.VideoPath);
            MarkDeletePending(setup.Index, entry.Source.Path, fixture.Source);

            var reopened = new LocalMediaLibrary(setup.Index);

            Assert.Equal(0, reopened.Entries.Count);
            Assert.True(reopened.WasAttempted("library", entry.Source.Path), "恢复后仍应保留防重记录");
            Assert.False(ReadAttempt(setup.Index, entry.Source.Path)["DeletePending"]!.GetValue<bool>());
        });

        Test("本地媒体库删除恢复：pending 且同路径已有替换文件时保留待核对", () =>
        {
            var setup = IngestedLibrary();
            using var fixture = setup.Files;
            var entry = setup.Library.Entries.Single();
            File.Delete(setup.Plan.VideoPath);
            File.WriteAllText(setup.Plan.VideoPath, "replacement-video");
            MarkDeletePending(setup.Index, entry.Source.Path, fixture.Source);

            var reopened = new LocalMediaLibrary(setup.Index);

            Assert.Equal(1, reopened.Entries.Count);
            Assert.Equal("replacement-video", File.ReadAllText(setup.Plan.VideoPath));
            var attempt = ReadAttempt(setup.Index, entry.Source.Path);
            Assert.True(attempt["DeletePending"]!.GetValue<bool>(), "无法证明 pending 对应的对象已删除时必须留待核对");
            Assert.Contains("待核对", attempt["Message"]!.GetValue<string>());
        });

        foreach (var (name, retry) in new (string Name, Func<LocalMediaLibrary, IReadOnlyList<LocalMediaLibraryEntry>> Retry)[]
        {
            ("旧格式图片自动重试", library => library.LegacyArtworkRetries("library", includePeople: false)),
            ("缺失人物自动重试", library => library.LegacyArtworkRetries("library", includePeople: true)),
            ("未完成项手动重试", library => library.IncompleteRetries("library"))
        })
            foreach (var offline in new[] { false, true })
                Test($"本地媒体库删除恢复：{name}保留{(offline ? "源目录离线" : "同路径替换文件")}待核对项并放开普通失败",
                    () => AssertPendingRetryProtection(retry, offline));

        Test("本地媒体库移出：保留视频和元数据，重载后仍防止自动重新加入", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, Movie());
            var index = Path.Combine(fixture.Metadata, "library-index.json");
            var library = new LocalMediaLibrary(index);
            Assert.True(library.ExecuteAsync("library", plan, Images, CancellationToken.None).GetAwaiter().GetResult().Success);
            var entry = library.Entries.Single();
            var metadataFiles = Directory.GetFiles(fixture.Metadata, "*", SearchOption.AllDirectories)
                .Where(path => !string.Equals(path, index, StringComparison.OrdinalIgnoreCase)).ToArray();
            Assert.True(metadataFiles.Length > 0);

            var request = library.PrepareRemoval("library", [entry], fixture.Source);
            var result = library.Remove(request);
            Assert.True(result.Success);
            Assert.Equal(1, result.RemovedCount);
            Assert.True(File.Exists(plan.VideoPath), "移出必须保留视频");
            Assert.True(metadataFiles.All(File.Exists), "移出必须保留 NFO 和图片");
            Assert.Equal(0, library.Entries.Count);
            Assert.True(library.WasAttempted("library", plan.Source.Path));

            var reopened = new LocalMediaLibrary(index);
            Assert.Equal(0, reopened.Entries.Count);
            Assert.True(reopened.WasAttempted("library", plan.Source.Path), "移出记录必须跨重启阻止自动重新入库");
        });

        Test("本地媒体库移出：剧集要求同作品全部已入库集数并一起保留", () =>
        {
            using var fixture = Video();
            fixture.Write("source/episode-2.mkv", "video-2");
            var index = Path.Combine(fixture.Metadata, "library-index.json");
            var library = new LocalMediaLibrary(index);
            var metadata = new LocalMediaMetadata("Series", 2020, LocalMediaType.Episode, "themoviedb", "100");
            foreach (var source in LocalMediaOrganizer.Scan(fixture.Source, true, CancellationToken.None))
            {
                var plan = LocalMediaOrganizer.Prepare(source, fixture.Metadata, "Library", metadata with
                {
                    Season = 1,
                    Episode = source.Path.EndsWith("episode-2.mkv", StringComparison.OrdinalIgnoreCase) ? 2 : 1,
                    EpisodeId = source.Path.EndsWith("episode-2.mkv", StringComparison.OrdinalIgnoreCase) ? "ep-2" : "ep-1"
                });
                Assert.True(library.ExecuteAsync("library", plan, Images, CancellationToken.None).GetAwaiter().GetResult().Success);
            }

            var entries = library.Entries.ToArray();
            Assert.Equal(2, entries.Length);
            Assert.Throws<InvalidOperationException>(() => library.PrepareRemoval("library", [entries[0]], fixture.Source));
            var request = library.PrepareRemoval("library", entries, fixture.Source);
            Assert.Equal(2, library.Remove(request).RemovedCount);
            Assert.Equal(0, library.Entries.Count);
            Assert.Equal(2, Directory.GetFiles(fixture.Source, "*.mkv").Length);
            Assert.True(Directory.GetFiles(fixture.Metadata, "*.nfo", SearchOption.AllDirectories).Length >= 3,
                "两集 NFO 与剧集 NFO 都应保留");
        });

        Test("本地媒体库单集：已看收藏只改选中集且拒绝其他作品编号", () =>
        {
            var setup = IngestedEpisodes();
            using var fixture = setup.Files;
            var first = setup.Library.Entries.Single(entry => entry.Metadata.Episode == 1);
            var second = setup.Library.Entries.Single(entry => entry.Metadata.Episode == 2);
            var key = LocalMediaEntryArtwork.GroupKey(second);
            Assert.True(setup.Library.SetUserState("library", key, true, true, second.Id));
            Assert.False(setup.Library.SetUserState("other-library", key, true, true, first.Id));
            Assert.False(setup.Library.SetUserState("library", "other-work", true, true, first.Id));
            Assert.False(setup.Library.SetUserState("library", key, true, true, "missing-entry"));
            var reopened = new LocalMediaLibrary(setup.Index);
            Assert.True(reopened.Entries.Single(entry => entry.Id == second.Id) is { Watched: true, Favorite: true });
            Assert.True(reopened.Entries.Single(entry => entry.Id == first.Id) is { Watched: false, Favorite: false });
        });

        Test("本地媒体库单集移出：只移出第二集且跨重启保留第一集", () =>
        {
            var setup = IngestedEpisodes();
            using var fixture = setup.Files;
            var first = setup.Library.Entries.Single(entry => entry.Metadata.Episode == 1);
            var second = setup.Library.Entries.Single(entry => entry.Metadata.Episode == 2);
            var request = setup.Library.PrepareRemoval("library", [second], fixture.Source, scope: LocalMediaRemovalScope.Episode);
            Assert.Equal(LocalMediaRemovalScope.Episode, request.Scope);
            Assert.Equal(1, setup.Library.Remove(request).RemovedCount);
            var reopened = new LocalMediaLibrary(setup.Index);
            Assert.Equal(first.Id, reopened.Entries.Single().Id);
            Assert.True(File.Exists(first.Source.Path) && File.Exists(second.Source.Path));
            Assert.True(reopened.HasWriteAttempt("library", second.Source.Path), "被移出单集不能自动重新入库");
        });

        Test("本地媒体库单集删除：只删除第二集视频，第一集和元数据均保留", () =>
        {
            var setup = IngestedEpisodes();
            using var fixture = setup.Files;
            var first = setup.Library.Entries.Single(entry => entry.Metadata.Episode == 1);
            var second = setup.Library.Entries.Single(entry => entry.Metadata.Episode == 2);
            var metadata = Directory.GetFiles(fixture.Metadata, "*.nfo", SearchOption.AllDirectories);
            var request = setup.Library.PrepareRemoval("library", [second], fixture.Source, true, LocalMediaRemovalScope.Episode);
            var result = setup.Library.DeleteSourceFiles(request);
            Assert.True(result.Success);
            Assert.Equal(1, result.DeletedCount);
            Assert.True(File.Exists(first.Source.Path));
            Assert.False(File.Exists(second.Source.Path));
            Assert.True(metadata.All(File.Exists));
            Assert.Equal(first.Id, new LocalMediaLibrary(setup.Index).Entries.Single().Id);
        });

        Test("本地媒体库单集：确认后季集身份变化拒绝旧移出和删除请求", () =>
        {
            foreach (var delete in new[] { false, true })
            {
                var setup = IngestedEpisodes();
                using var fixture = setup.Files;
                var second = setup.Library.Entries.Single(entry => entry.Metadata.Episode == 2);
                var request = setup.Library.PrepareRemoval("library", [second], fixture.Source, delete, LocalMediaRemovalScope.Episode);
                var entries = (Dictionary<string, LocalMediaLibraryEntry>)typeof(LocalMediaLibrary)
                    .GetField("_entries", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(setup.Library)!;
                entries[second.Id] = second with { Metadata = second.Metadata with { Episode = 3, EpisodeId = "ep-3" } };
                if (delete) Assert.Throws<InvalidOperationException>(() => setup.Library.DeleteSourceFiles(request));
                else Assert.Throws<InvalidOperationException>(() => setup.Library.Remove(request));
                Assert.Equal(2, setup.Library.Entries.Count);
                Assert.True(File.Exists(second.Source.Path));
            }
        });

        Test("本地媒体库单集范围：拒绝多集、电影及无效范围，不解除整剧完整性保护", () =>
        {
            var setup = IngestedEpisodes();
            using var fixture = setup.Files;
            var entries = setup.Library.Entries;
            Assert.Throws<InvalidOperationException>(() => setup.Library.PrepareRemoval("library", entries, fixture.Source, scope: LocalMediaRemovalScope.Episode));
            Assert.Throws<InvalidOperationException>(() => setup.Library.PrepareRemoval("library", [entries[0]], fixture.Source, scope: (LocalMediaRemovalScope)9));
            var work = setup.Library.PrepareRemoval("library", entries, fixture.Source);
            var episode = setup.Library.PrepareRemoval("library", [entries[0]], fixture.Source, scope: LocalMediaRemovalScope.Episode);
            Assert.True(setup.Library.Remove(episode).Success);
            Assert.Throws<InvalidOperationException>(() => setup.Library.Remove(work), "确认后整剧内容变化必须拒绝旧请求");
            var movie = IngestedLibrary();
            using var movieFiles = movie.Files;
            Assert.Throws<InvalidOperationException>(() => movie.Library.PrepareRemoval("library", movie.Library.Entries, movieFiles.Source, scope: LocalMediaRemovalScope.Episode));
        });

        Test("本地媒体库移出：旧索引缺少源目录时使用当前库目录", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, Movie());
            var index = Path.Combine(fixture.Metadata, "library-index.json");
            var library = new LocalMediaLibrary(index);
            Assert.True(library.ExecuteAsync("library", plan, Images, CancellationToken.None).GetAwaiter().GetResult().Success);

            var document = JsonNode.Parse(File.ReadAllText(index))!;
            document["Entries"]!.AsArray()[0]!["Source"]!["RootPath"] = "";
            File.WriteAllText(index, document.ToJsonString());
            var reopened = new LocalMediaLibrary(index);
            var request = reopened.PrepareRemoval("library", reopened.Entries, fixture.Source);

            Assert.True(reopened.Remove(request).Success);
            Assert.Equal(0, reopened.Entries.Count);
            Assert.True(File.Exists(plan.VideoPath));
        });

        Test("本地媒体库移出：索引保存失败时恢复条目和重试状态", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, Movie());
            var index = Path.Combine(fixture.Metadata, "library-index.json");
            var library = new LocalMediaLibrary(index);
            Assert.True(library.ExecuteAsync("library", plan, Images, CancellationToken.None).GetAwaiter().GetResult().Success);
            var entry = library.Entries.Single();
            var request = library.PrepareRemoval("library", [entry], fixture.Source);
            File.Move(index, index + ".backup");
            Directory.CreateDirectory(index);

            Assert.Throws<IOException>(() => library.Remove(request));
            Assert.Equal(1, library.Entries.Count);
            Assert.True(library.Entries.Single().IsInLibrary);
            Assert.True(library.WasAttempted("library", plan.Source.Path), "失败回滚后原防重状态应保持不变");
            Assert.True(File.Exists(plan.VideoPath));
        });

        Test("本地媒体库删除：只删用户确认的视频，保留元数据并移除索引", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, Movie());
            var index = Path.Combine(fixture.Metadata, "library-index.json");
            var library = new LocalMediaLibrary(index);
            Assert.True(library.ExecuteAsync("library", plan, Images, CancellationToken.None).GetAwaiter().GetResult().Success);
            var entry = library.Entries.Single();
            var metadataFiles = Directory.GetFiles(fixture.Metadata, "*", SearchOption.AllDirectories)
                .Where(path => !string.Equals(path, index, StringComparison.OrdinalIgnoreCase)).ToArray();
            var request = library.PrepareRemoval("library", [entry], fixture.Source, deleteSourceFiles: true);

            var result = library.DeleteSourceFiles(request);

            Assert.True(result.Success);
            Assert.Equal(1, result.DeletedCount);
            Assert.False(File.Exists(plan.VideoPath));
            Assert.True(metadataFiles.All(File.Exists), "永久删除视频不得删除 NFO 和图片");
            Assert.Equal(0, library.Entries.Count);
            var reopened = new LocalMediaLibrary(index);
            Assert.Equal(0, reopened.Entries.Count);
            Assert.True(reopened.WasAttempted("library", plan.Source.Path));
        });

        Test("本地媒体库删除：确认后源文件变化时拒绝删除并保留条目", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, Movie());
            var index = Path.Combine(fixture.Metadata, "library-index.json");
            var library = new LocalMediaLibrary(index);
            Assert.True(library.ExecuteAsync("library", plan, Images, CancellationToken.None).GetAwaiter().GetResult().Success);
            var entry = library.Entries.Single();
            var request = library.PrepareRemoval("library", [entry], fixture.Source, deleteSourceFiles: true);
            File.AppendAllText(plan.Source.Path, "changed after confirmation");

            var result = library.DeleteSourceFiles(request);

            Assert.False(result.Success);
            Assert.Equal(0, result.DeletedCount);
            Assert.True(File.Exists(plan.VideoPath));
            Assert.Equal(1, library.Entries.Count);
        });

        Test("本地媒体库删除：取消发生在执行前时不删文件", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, Movie());
            var index = Path.Combine(fixture.Metadata, "library-index.json");
            var library = new LocalMediaLibrary(index);
            Assert.True(library.ExecuteAsync("library", plan, Images, CancellationToken.None).GetAwaiter().GetResult().Success);
            var request = library.PrepareRemoval("library", [library.Entries.First()], fixture.Source, deleteSourceFiles: true);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            Assert.Throws<OperationCanceledException>(() => library.DeleteSourceFiles(request, cancellation.Token));
            Assert.True(File.Exists(plan.VideoPath));
            Assert.Equal(1, library.Entries.Count);
        });

        Test("本机整理路径：接受网络共享绝对路径，拒绝设备、相对与上级跳转", () =>
        {
            Assert.Equal(@"\\server\share\movies", LocalMediaFiles.FullPath(@"\\server\share\movies\"));
            Assert.Equal(@"\\server\share\movies", LocalMediaFiles.FullPath(@"//server/share/movies"));
            Assert.Equal(@"\\server\share", LocalMediaFiles.FullPath(@"\\server\share"));
            Assert.Equal(@"\\localhost\C$\Temp", LocalMediaFiles.FullPath(@"\\localhost\C$\Temp"));
            foreach (var path in new[] { @"\\server", @"\\server\", @"\\\share\dir", @"\\server\\dir", @"\\?\UNC\server\share\dir",
                @"\\.\C:\dir", @"\??\C:\dir", @"\\server\share\..\dir", @"\\server\share\dir\file.mkv:stream", @"C:relative", @"C:\dir\..\other", "relative", "" })
                Assert.Throws<IOException>(() => LocalMediaFiles.FullPath(path), path);
            Assert.True(LocalMediaOrganizer.IsNetworkPath(@"\\server\share"));
            Assert.True(LocalMediaOrganizer.IsNetworkPath(@"//server/share"));
            Assert.False(LocalMediaOrganizer.IsNetworkPath(@"C:\"));
            Assert.False(LocalMediaOrganizer.IsNetworkPath(@"\\.\C:\"));
        });

        Test("本机整理路径：UNC 使用扩展前缀", () =>
        {
            Assert.Equal(@"\\?\UNC\server\share\dir\file.mkv", LocalMediaFiles.ExtendedPath(@"\\server\share\dir\file.mkv"));
            Assert.Equal(@"\\?\C:\dir\file.mkv", LocalMediaFiles.ExtendedPath(@"C:\dir\file.mkv"));
        });

        Test("本机整理：回环网络共享上的扫描与原地入库", () =>
        {
            var share = LoopbackShare(Path.GetTempPath());
            if (share is null)
            {
                Skip("本机整理：回环网络共享上的扫描与原地入库", "本机没有可访问的回环 SMB 管理共享");
                return;
            }
            var root = Path.Combine(share, "momoka-unc-" + Guid.NewGuid().ToString("N"));
            var sourceRoot = Path.Combine(root, "source");
            var metadata = Path.Combine(Path.GetTempPath(), "momoka-unc-meta-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(sourceRoot);
                File.WriteAllText(Path.Combine(sourceRoot, "original.mkv"), "network-video");
                var source = LocalMediaOrganizer.Scan(sourceRoot, true, CancellationToken.None).Single();
                Assert.True(source.Path.StartsWith(@"\\localhost\", StringComparison.OrdinalIgnoreCase), "扫描结果应保持网络路径");
                var plan = LocalMediaOrganizer.Prepare(source, metadata, "UNC", Movie());
                var result = Execute(plan);
                Assert.True(result.Success, result.Summary + string.Join(";", result.Items.Select(item => item.Message)));
                Assert.Equal("network-video", File.ReadAllText(source.Path));
                Assert.Equal(source.Path, plan.VideoPath);
                Assert.True(File.Exists(plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.MovieNfo).Path));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
                if (Directory.Exists(metadata)) Directory.Delete(metadata, recursive: true);
            }
        });

        Test("本机扫描：只列具体视频且递归选项生效", () =>
        {
            using var fixture = new MediaFiles();
            fixture.Write("source/a.mkv", "video-a");
            fixture.Write("source/a.srt", "subtitle");
            fixture.Write("source/nested/b.mp4", "video-b");
            var organizer = typeof(Momoka.Configuration.AppSettings).Assembly.GetType("Momoka.LocalMedia.LocalMediaOrganizer");
            Assert.NotNull(organizer, "本机目录应能扫描成具体视频清单");
            var scan = organizer!.GetMethod("Scan", BindingFlags.Public | BindingFlags.Static)!;
            var shallow = (System.Collections.IEnumerable)scan.Invoke(null, [fixture.Source, false, CancellationToken.None])!;
            var recursive = (System.Collections.IEnumerable)scan.Invoke(null, [fixture.Source, true, CancellationToken.None])!;
            Assert.Equal(1, shallow.Cast<object>().Count());
            Assert.Equal(2, recursive.Cast<object>().Count());
        });

        Test("本机规划：视频保持原位，NFO与图片写入元数据目录", () =>
        {
            using var fixture = Video();
            var source = LocalMediaOrganizer.Scan(fixture.Source, true, CancellationToken.None).Single();
            var plan = LocalMediaOrganizer.Prepare(source, fixture.Metadata, "Library", new("A: Film?", 2026, LocalMediaType.Movie, "themoviedb", "123")
            {
                PosterUrl = "https://example.invalid/poster.jpg",
                BackdropUrl = "https://example.invalid/fanart.webp"
            });
            Assert.Equal(source.Path, plan.VideoPath);
            Assert.False(File.Exists(Path.Combine(fixture.Source, "A_ Film_ (2026).mkv")));
            var directory = Path.Combine(fixture.Metadata, "Library", "A_ Film_ (2026)");
            Assert.Equal(Path.Combine(directory, "A_ Film_ (2026).nfo"),
                plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.MovieNfo).Path);
            Assert.Equal(Path.Combine(directory, "poster.jpg"),
                plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.Poster).Path);
            Assert.Equal(Path.Combine(directory, "fanart.webp"),
                plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.Backdrop).Path);
            Assert.False(plan.Sidecars.Any(item => item.Kind is LocalMediaOutputKind.Video));
        });

        Test("本机规划：Windows设备名不作为目录名", () =>
        {
            using var fixture = Video();
            var plan = LocalMediaOrganizer.Prepare(LocalMediaOrganizer.Scan(fixture.Source, true, CancellationToken.None).Single(),
                fixture.Metadata, "Library", new("CON", null, LocalMediaType.Movie, "themoviedb", "123"));
            Assert.True(plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.MovieNfo).Path.Contains(
                Path.Combine("Library", "_CON"), StringComparison.Ordinal));
        });

        Test("本机规划：已有元数据不覆盖", () =>
        {
            using var fixture = Video();
            var existing = fixture.Write("metadata/Library/Film (2026)/Film (2026).nfo", "existing");
            Assert.Throws<IOException>(() => Prepare(fixture, Movie()));
            Assert.Equal("existing", File.ReadAllText(existing));
        });

        Test("本机入库执行：源文件不改动且movie XML写入元数据目录", () =>
        {
            using var fixture = Video();
            var source = Path.Combine(fixture.Source, "original.mkv");
            var sourceTime = File.GetLastWriteTimeUtc(source);
            var plan = Prepare(fixture, Movie() with { Overview = "A & B < C" });
            var result = Execute(plan);
            Assert.True(result.Success, result.Summary + string.Join(";", result.Items.Select(item => item.Message)));
            Assert.Equal("video", File.ReadAllText(source));
            Assert.Equal(sourceTime, File.GetLastWriteTimeUtc(source));
            Assert.Equal(source, plan.VideoPath);
            Assert.True(result.Items.Any(item => item.Kind == LocalMediaOutputKind.Video && item.Success));
            var nfoPath = plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.MovieNfo).Path;
            Assert.True(File.Exists(nfoPath), string.Join(";", Directory.EnumerateFiles(fixture.Metadata, "*", SearchOption.AllDirectories)));
            Assert.True(nfoPath.StartsWith(fixture.Metadata, StringComparison.OrdinalIgnoreCase));
            var nfo = XDocument.Load(nfoPath);
            Assert.Equal("movie", nfo.Root!.Name.LocalName);
            Assert.Equal("123", nfo.Root.Element("uniqueid")!.Value);
            Assert.Equal("A & B < C", nfo.Root.Element("plot")!.Value);
        });

        Test("本机剧集执行：S00、单集编号与series身份分开", () =>
        {
            using var fixture = Video();
            var metadata = new LocalMediaMetadata("Series", 2020, LocalMediaType.Episode, "themoviedb", "100")
            { Season = 0, Episode = 2, EpisodeId = "200", EpisodeTitle = "Special", EpisodeAired = new DateOnly(2020, 1, 2) };
            var plan = Prepare(fixture, metadata);
            Assert.True(Execute(plan).Success);
            var episode = XDocument.Load(plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.EpisodeNfo).Path);
            Assert.Equal("episodedetails", episode.Root!.Name.LocalName);
            Assert.Equal("200", episode.Root.Element("uniqueid")!.Value);
            Assert.Equal("2020-01-02", episode.Root.Element("aired")!.Value);
            var series = XDocument.Load(plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.SeriesNfo).Path);
            Assert.Equal("100", series.Root!.Element("uniqueid")!.Value);
        });

        Test("本机剧集规划：缺季集或身份必须拒绝", () =>
        {
            using var fixture = Video();
            Assert.Throws<ArgumentException>(() => Prepare(fixture, Movie() with { MediaType = LocalMediaType.Episode }));
            Assert.Throws<ArgumentException>(() => Prepare(fixture, Movie() with { MediaId = "" }));
        });

        Test("本机入库执行：同长度同时间改内容也拒绝", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, Movie());
            File.WriteAllText(plan.Source.Path, "other");
            File.SetLastWriteTimeUtc(plan.Source.Path, plan.Source.LastWriteTimeUtc);
            var result = Execute(plan);
            Assert.False(result.Success);
            Assert.False(Directory.Exists(fixture.Metadata));
        });

        Test("本机入库执行：计划单次消费且取消不能重放", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, Movie());
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            var first = LocalMediaOrganizer.ExecuteAsync(plan, Images, cancellation.Token).GetAwaiter().GetResult();
            Assert.True(first.Cancelled);
            Assert.False(Execute(plan).Success);
            Assert.False(Directory.Exists(fixture.Metadata));
        });

        Test("本机入库执行：图片失败准确保留部分完成", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, Movie() with { PosterUrl = "https://example.invalid/poster" });
            var result = LocalMediaOrganizer.ExecuteAsync(plan, (_, _) => Task.FromException<byte[]>(new IOException("图片失败")), CancellationToken.None).GetAwaiter().GetResult();
            Assert.False(result.Success);
            Assert.True(File.Exists(plan.VideoPath));
            Assert.True(result.Items.Any(item => item.Kind == LocalMediaOutputKind.Video && item.Success));
            Assert.True(result.Items.Any(item => item.Kind == LocalMediaOutputKind.Poster && !item.Success));
            Assert.False(File.Exists(plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.Poster).Path));
        });

        Test("本机入库重试：同作品NFO复用并补写缺失图片，别的作品仍拒写", () =>
        {
            using var fixture = Video();
            var metadata = Movie() with { PosterUrl = "https://example.invalid/poster.jpg" };
            var first = Prepare(fixture, metadata);
            var posterPath = first.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.Poster).Path;
            var nfoPath = first.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.MovieNfo).Path;
            var failed = LocalMediaOrganizer.ExecuteAsync(first, (_, _) =>
                Task.FromException<byte[]>(new IOException("图片失败")), CancellationToken.None).GetAwaiter().GetResult();
            Assert.False(failed.Success);
            var nfoBytes = File.ReadAllBytes(nfoPath);

            var retry = Prepare(fixture, metadata);
            var result = Execute(retry);
            Assert.True(result.Success, result.Summary + string.Join(";", result.Items.Select(item => item.Message)));
            Assert.True(result.Items.Any(item => item.Kind == LocalMediaOutputKind.MovieNfo && item.Success
                && item.Message.Contains("复用", StringComparison.Ordinal)));
            Assert.True(nfoBytes.SequenceEqual(File.ReadAllBytes(nfoPath)), "重试不应改写已核对的 NFO");
            Assert.True(File.Exists(posterPath));
            Assert.Throws<IOException>(() => Prepare(fixture, metadata with { MediaId = "999" }));
        });

        Test("本机规划：演职人员头像按人物编号写入 people 子目录", () =>
        {
            using var fixture = Video();
            var metadata = Movie() with
            {
                People =
                [
                    new LocalMediaPerson("演员甲", "角色甲", false) { Id = "101", ImageUrl = "https://image.tmdb.org/t/p/original/a.jpg" },
                    new LocalMediaPerson("导演乙", "", true) { Id = "201", ImageUrl = "https://image.tmdb.org/t/p/original/c.png" },
                    new LocalMediaPerson("无头像", "", false) { Id = "301" }
                ]
            };
            var plan = Prepare(fixture, metadata);
            var images = plan.Sidecars.Where(item => item.Kind == LocalMediaOutputKind.PersonImage).ToArray();
            Assert.Equal(2, images.Length);
            Assert.True(images.All(item => item.Optional));
            Assert.True(images[0].Path.EndsWith(Path.Combine("people", "101.jpg"), StringComparison.OrdinalIgnoreCase));
            Assert.True(images[1].Path.EndsWith(Path.Combine("people", "201.png"), StringComparison.OrdinalIgnoreCase));
            Assert.Equal(images[0].Path, plan.Metadata.People[0].ImagePath);
            Assert.Equal("", plan.Metadata.People[2].ImagePath);
        });

        Test("本机入库执行：头像失败只少一张脸，算完成", () =>
        {
            using var fixture = Video();
            var metadata = Movie() with
            {
                People = [new LocalMediaPerson("演员甲", "角色甲", false)
                    { Id = "101", ImageUrl = "https://image.tmdb.org/t/p/original/a.jpg" }]
            };
            var plan = Prepare(fixture, metadata);
            var result = LocalMediaOrganizer.ExecuteAsync(plan, (_, _) =>
                Task.FromException<byte[]>(new IOException("头像失败")), CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(result.Success, result.Summary);
            Assert.True(result.Items.Any(item => item.Kind == LocalMediaOutputKind.PersonImage && !item.Success && item.Optional));
            Assert.True(File.Exists(plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.MovieNfo).Path));
        });

        Test("本机入库重试：已写好的头像与 NFO 一并复用", () =>
        {
            using var fixture = Video();
            var metadata = Movie() with
            {
                People = [new LocalMediaPerson("演员甲", "角色甲", false)
                    { Id = "101", ImageUrl = "https://image.tmdb.org/t/p/original/a.jpg" }]
            };
            var first = Prepare(fixture, metadata);
            var firstResult = Execute(first);
            Assert.True(firstResult.Success, firstResult.Summary);
            var portrait = first.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.PersonImage).Path;
            Assert.True(File.Exists(portrait));

            var retry = Execute(Prepare(fixture, metadata));
            Assert.True(retry.Success, retry.Summary);
            Assert.True(retry.Items.Any(item => item.Kind == LocalMediaOutputKind.PersonImage && item.Success
                && item.Message.Contains("复用", StringComparison.Ordinal)));
        });

        Test("本机索引：旧版没有人物编号的条目自动放开一次补头像", () =>
        {
            using var fixture = Video();
            var index = Path.Combine(Path.GetTempPath(), "momoka-library-" + Guid.NewGuid().ToString("N"), "local-library.json");
            try
            {
                var library = new LocalMediaLibrary(index);
                var old = Movie() with { People = [new LocalMediaPerson("演员甲", "角色甲", false)] };
                var plan = Prepare(fixture, old);
                _ = library.ExecuteAsync("lib", plan, Images, CancellationToken.None).GetAwaiter().GetResult();
                Assert.True(library.WasAttempted("lib", plan.Source.Path));
                Assert.Equal("", library.Entries.Single().Metadata.People.Single().Id);

                var candidate = library.LegacyArtworkRetries("lib", includePeople: true).Single();
                Assert.True(library.WasAttempted("lib", plan.Source.Path));

                var upgraded = old with
                {
                    People = [new LocalMediaPerson("演员甲", "角色甲", false)
                        { Id = "101", ImageUrl = "https://image.tmdb.org/t/p/original/a.jpg" }]
                };
                _ = library.RetryIncompleteAsync(candidate, upgraded, Images, CancellationToken.None).GetAwaiter().GetResult();
                var entry = library.Entries.Single();
                Assert.True(entry.Complete);
                Assert.Equal("101", entry.Metadata.People.Single().Id);
                Assert.True(entry.Metadata.People.Single().ImagePath.EndsWith(
                    Path.Combine("people", "101.jpg"), StringComparison.OrdinalIgnoreCase));
                Assert.Equal("", entry.Metadata.People.Single().ImageUrl);

                Assert.Equal(0, library.LegacyArtworkRetries("lib", includePeople: true).Count);
            }
            finally
            {
                var directory = Path.GetDirectoryName(index)!;
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
        });

        Test("本机索引：补头像失败不把已入库条目变成待校正", () =>
        {
            using var fixture = Video();
            var index = Path.Combine(Path.GetTempPath(), "momoka-library-" + Guid.NewGuid().ToString("N"), "local-library.json");
            try
            {
                var library = new LocalMediaLibrary(index);
                var old = Movie() with { People = [new LocalMediaPerson("演员甲", "角色甲", false)] };
                var plan = Prepare(fixture, old);
                _ = library.ExecuteAsync("lib", plan, Images, CancellationToken.None).GetAwaiter().GetResult();
                Assert.True(library.Entries.Single().Complete);

                Assert.Equal(1, library.LegacyArtworkRetries("lib", includePeople: true).Count);
                library.RecognitionFailed("lib", plan.Source.Path, "无法连接TMDB，请检查网络后重试。");
                Assert.Equal(0, library.Issues.Count);
                Assert.True(library.Entries.Single().Complete);
            }
            finally
            {
                var directory = Path.GetDirectoryName(index)!;
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
        });

        Test("本机索引：只补未完成条目并保留防重回执", () =>
        {
            using var fixture = Video();
            var index = Path.Combine(Path.GetTempPath(), "momoka-library-" + Guid.NewGuid().ToString("N"), "local-library.json");
            try
            {
                var library = new LocalMediaLibrary(index);
                var metadata = Movie() with { PosterUrl = "https://example.invalid/poster.jpg" };
                var plan = Prepare(fixture, metadata);
                _ = library.ExecuteAsync("lib", plan, (_, _) =>
                    Task.FromException<byte[]>(new IOException("图片失败")), CancellationToken.None).GetAwaiter().GetResult();
                Assert.True(library.WasAttempted("lib", plan.Source.Path));
                Assert.False(library.Entries.Single().Complete);

                var candidate = library.IncompleteRetries("lib").Single();
                Assert.True(library.WasAttempted("lib", plan.Source.Path));
                _ = library.RetryIncompleteAsync(candidate, metadata, Images, CancellationToken.None).GetAwaiter().GetResult();
                Assert.True(library.Entries.Single().Complete);
                Assert.Equal(0, library.IncompleteRetries("lib").Count);
                Assert.True(library.WasAttempted("lib", plan.Source.Path));
            }
            finally
            {
                var directory = Path.GetDirectoryName(index)!;
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
        });

        Test("本机索引：旧版图片格式失败的条目自动放开一次重试", () =>
        {
            using var fixture = Video();
            var index = Path.Combine(Path.GetTempPath(), "momoka-library-" + Guid.NewGuid().ToString("N"), "local-library.json");
            try
            {
                var library = new LocalMediaLibrary(index);
                var metadata = Movie() with { PosterUrl = "https://example.invalid/poster.jpg" };
                var plan = Prepare(fixture, metadata);
                // 目标后缀是 .jpg，实际回 PNG：旧版就是这样把 TMDB 的图片拒在外面。
                _ = library.ExecuteAsync("lib", plan, (_, _) =>
                    Task.FromResult(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }), CancellationToken.None).GetAwaiter().GetResult();
                Assert.False(library.Entries.Single().Complete);
                Assert.True(library.WasAttempted("lib", plan.Source.Path));

                var candidate = library.LegacyArtworkRetries("lib", includePeople: false).Single();
                Assert.True(library.WasAttempted("lib", plan.Source.Path));
                _ = library.RetryIncompleteAsync(candidate, metadata, Images, CancellationToken.None).GetAwaiter().GetResult();
                Assert.True(library.Entries.Single().Complete);
            }
            finally
            {
                var directory = Path.GetDirectoryName(index)!;
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
        });

        Test("本机索引：已看与收藏按作品分组保存并可重读", () =>
        {
            using var fixture = Video();
            var index = Path.Combine(Path.GetTempPath(), "momoka-library-" + Guid.NewGuid().ToString("N"), "local-library.json");
            try
            {
                var library = new LocalMediaLibrary(index);
                var metadata = Movie() with { PosterUrl = "https://example.invalid/poster.jpg" };
                var plan = Prepare(fixture, metadata);
                _ = library.ExecuteAsync("lib", plan, (_, _) => Task.FromException<byte[]>(new IOException("模拟图片失败")),
                    CancellationToken.None).GetAwaiter().GetResult();
                var entry = library.Entries.Single();
                Assert.False(entry.Watched || entry.Favorite);

                Assert.True(library.SetUserState("lib", LocalMediaEntryArtwork.GroupKey(entry), watched: true, favorite: true));
                // 重试补写会用这一轮的新元数据重建条目；已看与收藏是用户状态，不能跟着清零。
                _ = library.RetryIncompleteAsync(entry, metadata, Images, CancellationToken.None).GetAwaiter().GetResult();
                Assert.True(library.Entries.Single().Watched && library.Entries.Single().Favorite);
                var reopened = new LocalMediaLibrary(index);
                var saved = reopened.Entries.Single();
                Assert.True(saved.Watched && saved.Favorite);
            }
            finally
            {
                var directory = Path.GetDirectoryName(index)!;
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
        });

        Test("本机索引：已看与收藏保存失败时回滚内存并避免后续误写", () =>
        {
            var (files, library, index) = IngestedEpisodes();
            using var fixture = files;
            var first = library.Entries.Single(entry => entry.Metadata.Episode == 1);
            var second = library.Entries.Single(entry => entry.Metadata.Episode == 2);
            var group = LocalMediaEntryArtwork.GroupKey(first);
            Assert.True(library.SetUserState("library", group, watched: true, favorite: null, episodeEntryId: first.Id));
            var changed = 0;
            library.Changed += (_, _) => changed++;

            File.Move(index, index + ".backup");
            Directory.CreateDirectory(index);
            Assert.Throws<IOException>(() => library.SetUserState("library", group, watched: false, favorite: true));
            Assert.True(library.Entries.Single(entry => entry.Id == first.Id) is { Watched: true, Favorite: false });
            Assert.True(library.Entries.Single(entry => entry.Id == second.Id) is { Watched: false, Favorite: false });
            Assert.Equal(0, changed, "失败保存不能通知界面状态已更新");

            Directory.Delete(index);
            File.Move(index + ".backup", index);
            Assert.True(library.SetUserState("library", group, watched: null, favorite: true, episodeEntryId: second.Id));
            Assert.Equal(1, changed);
            var saved = new LocalMediaLibrary(index).Entries;
            Assert.True(saved.Single(entry => entry.Id == first.Id) is { Watched: true, Favorite: false },
                "保存第二集的收藏时，第一集仍保留原有的已看和收藏");
            Assert.True(saved.Single(entry => entry.Id == second.Id) is { Watched: false, Favorite: true });
        });

        Test("本机扫描：源目录和文件重解析点不跟随", () =>
        {
            using var fixture = Video();
            var destination = fixture.Write("elsewhere/external.mkv", "external");
            var junction = Path.Combine(fixture.Source, "junction");
            var alias = Path.Combine(fixture.Source, "alias.mkv");
            // 本机上 CreateSymbolicLink 会先把链接建出来，再因外部重定向报「参数错误」；按链接是否真的
            // 存在判定，避免把已经可跑的用例误记为跳过，也不掩盖真正无法创建链接的环境。
            try { Directory.CreateSymbolicLink(junction, Path.GetDirectoryName(destination)!); }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
            {
                if (!Directory.Exists(junction))
                {
                    Skip("本机扫描：源目录和文件重解析点不跟随", "当前 Windows 环境不允许创建目录符号链接：" + error.GetType().Name);
                    return;
                }
            }
            try { File.CreateSymbolicLink(alias, destination); }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
            {
                if (!File.Exists(alias))
                {
                    Skip("本机扫描：源目录和文件重解析点不跟随", "当前 Windows 环境不允许创建文件符号链接：" + error.GetType().Name);
                    return;
                }
            }
            Assert.Equal(1, LocalMediaOrganizer.Scan(fixture.Source, true, CancellationToken.None).Count);
            Assert.Throws<IOException>(() => LocalMediaOrganizer.Scan(junction, true, CancellationToken.None));
        });

        Test("本机剧集：同作品共享series NFO且不同作品拒绝混用", () =>
        {
            using var fixture = Video();
            var metadata = new LocalMediaMetadata("Series", 2020, LocalMediaType.Episode, "themoviedb", "100") { Season = 1, Episode = 1, EpisodeId = "201" };
            var first = Prepare(fixture, metadata);
            Assert.True(Execute(first).Success);
            var second = Prepare(fixture, metadata with { Episode = 2, EpisodeId = "202" });
            Assert.True(Execute(second).Success);
            Assert.Throws<IOException>(() => Prepare(fixture, metadata with { MediaId = "999", Episode = 3 }));
        });

        Test("本机图像执行：新同名文件在图片等待读取中出现也不覆盖", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, Movie() with { PosterUrl = "https://example.invalid/a" });
            var poster = plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.Poster).Path;
            var result = LocalMediaOrganizer.ExecuteAsync(plan, (_, _) =>
            {
                File.WriteAllText(poster, "someone-else");
                return Task.FromResult(Jpeg());
            }, CancellationToken.None).GetAwaiter().GetResult();
            Assert.False(result.Success);
            Assert.Equal("someone-else", File.ReadAllText(poster));
            Assert.False(Directory.EnumerateFiles(Path.GetDirectoryName(poster)!, ".momoka-*.tmp").Any());
        });

        Test("本机图像执行：图片等待期间取消保留视频回执并列明取消", () =>
        {
            using var fixture = Video();
            using var cancellation = new CancellationTokenSource();
            var plan = Prepare(fixture, Movie() with { PosterUrl = "https://example.invalid/a" });
            var result = LocalMediaOrganizer.ExecuteAsync(plan, (_, _) =>
            {
                cancellation.Cancel();
                return Task.FromResult(Jpeg());
            }, cancellation.Token).GetAwaiter().GetResult();
            Assert.True(result.Cancelled);
            Assert.False(result.Success);
            Assert.True(result.Items.Any(item => item.Kind == LocalMediaOutputKind.Video && item.Success));
            Assert.True(File.Exists(plan.VideoPath));
            Assert.False(File.Exists(plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.Poster).Path));
        });

        Test("本机入库执行：源已被别的写句柄占用就拒绝", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, Movie());
            using var writer = new FileStream(plan.Source.Path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            Assert.False(Execute(plan).Success);
            Assert.False(Directory.Exists(fixture.Metadata));
        });

        Test("本机剧集：缺单集ID不把整剧ID写到单集NFO", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, new("Series", 2020, LocalMediaType.Episode, "themoviedb", "100") { Season = 1, Episode = 2 });
            Assert.True(Execute(plan).Success);
            var nfo = XDocument.Load(plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.EpisodeNfo).Path);
            Assert.Null(nfo.Root!.Element("uniqueid"));
        });

        Test("本机剧集：series NFO禁止DTD及重解析文件", () =>
        {
            using var fixture = Video();
            fixture.Write("metadata/Library/Series (2020)/tvshow.nfo", "<!DOCTYPE tvshow [<!ENTITY external SYSTEM 'file:///missing'>]><tvshow><uniqueid type='tmdb'>100</uniqueid></tvshow>");
            Assert.Throws<System.Xml.XmlException>(() => Prepare(fixture, new("Series", 2020, LocalMediaType.Episode, "themoviedb", "100") { Season = 1, Episode = 2 }));
        });

        Test("本机扫描：检查取消而不继续遍历", () =>
        {
            using var fixture = Video();
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => LocalMediaOrganizer.Scan(fixture.Source, true, cancellation.Token));
        });

        Test("本机图片：PNG计划路径和真实字节一致", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, Movie() with { PosterUrl = "https://example.invalid/image.PNG?token=private" });
            var poster = plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.Poster);
            Assert.Equal("poster.png", Path.GetFileName(poster.Path));
            var bytes = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0 };
            var result = LocalMediaOrganizer.ExecuteAsync(plan, (_, _) => Task.FromResult(bytes), CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(result.Success, result.Summary);
            Assert.True(File.ReadAllBytes(poster.Path).SequenceEqual(bytes));
            Assert.False(File.Exists(Path.ChangeExtension(poster.Path, ".jpg")));
        });

        Test("本机图片：WEBP输出保持预览后缀", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, Movie() with { BackdropUrl = "https://example.invalid/image.webp" });
            var image = plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.Backdrop);
            Assert.Equal("fanart.webp", Path.GetFileName(image.Path));
            var bytes = new byte[] { 82, 73, 70, 70, 12, 0, 0, 0, 87, 69, 66, 80, 86, 80, 56, 32 };
            Assert.True(LocalMediaOrganizer.ExecuteAsync(plan, (_, _) => Task.FromResult(bytes), CancellationToken.None).GetAwaiter().GetResult().Success);
            Assert.True(File.ReadAllBytes(image.Path).SequenceEqual(bytes));
        });

        Test("本机图片：未知或无后缀采用JPEG计划并拒绝PNG", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, Movie() with { PosterUrl = "https://example.invalid/image?token=private" });
            var image = plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.Poster);
            Assert.Equal("poster.jpg", Path.GetFileName(image.Path));
            var bytes = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
            var result = LocalMediaOrganizer.ExecuteAsync(plan, (_, _) => Task.FromResult(bytes), CancellationToken.None).GetAwaiter().GetResult();
            Assert.False(result.Success);
            Assert.False(File.Exists(image.Path));
            Assert.True(File.Exists(plan.VideoPath));
            Assert.DoesNotContain("private", string.Join(";", result.Items.Select(item => item.Message)));
        });

        Test("本机图片：显式PNG后缀拒绝JPEG且不偷偷改路径", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, Movie() with { EpisodeImageUrl = "", PosterUrl = "https://example.invalid/image.png" });
            var image = plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.Poster);
            var result = LocalMediaOrganizer.ExecuteAsync(plan, (_, _) => Task.FromResult(Jpeg()), CancellationToken.None).GetAwaiter().GetResult();
            Assert.False(result.Success);
            Assert.False(File.Exists(image.Path));
            Assert.False(File.Exists(Path.ChangeExtension(image.Path, ".jpg")));
        });

        Test("本机图片：非图片字节拒绝且保留部分完成", () =>
        {
            using var fixture = Video();
            var plan = Prepare(fixture, Movie() with { PosterUrl = "https://example.invalid/image.jpg" });
            var result = LocalMediaOrganizer.ExecuteAsync(plan, (_, _) => Task.FromResult(new byte[] { 1, 2, 3 }), CancellationToken.None).GetAwaiter().GetResult();
            Assert.False(result.Success);
            Assert.True(result.Items.Any(item => item.Kind == LocalMediaOutputKind.Video && item.Success));
            Assert.False(File.Exists(plan.Sidecars.Single(item => item.Kind == LocalMediaOutputKind.Poster).Path));
        });

        Test("本机规划：开始已取消时不读取hash也不写元数据", () =>
        {
            using var fixture = Video();
            var source = LocalMediaOrganizer.Scan(fixture.Source, true, CancellationToken.None).Single();
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            var method = typeof(LocalMediaOrganizer).GetMethods().SingleOrDefault(item => item.Name == "Prepare" && item.GetParameters().Length == 5);
            Assert.NotNull(method, "Prepare应接收取消令牌");
            var error = Assert.Catch<TargetInvocationException>(() => method!.Invoke(null, [source, fixture.Metadata, "Library", Movie(), cancellation.Token]));
            Assert.True(error.InnerException is OperationCanceledException);
            Assert.False(Directory.Exists(fixture.Metadata));
        });

        Test("TMDB 识别：中英双语片名与集数能从验收文件名中拆出并匹配中文标题", () =>
        {
            const string context = "爱·回家之三代同糖.Like.Mother.Like.Daughter.S01.2026.1080p.MyTVSuper.WEB-DL.H265.AAC-ADWeb/爱·回家之三代同糖.Like.Mother.Like.Daughter.S01E75.2026.1080p.MyTVSuper.WEB-DL.H265.AAC-ADWeb.mkv";
            var parsed = LocalMediaName.Parse(context);
            Assert.Equal(1, parsed.Season);
            Assert.Equal(75, parsed.Episode);
            Assert.True(parsed.IsSeries);
            Assert.Equal("", parsed.Problem);
            Assert.Contains("Like Mother Like Daughter", parsed.Title);
            var queries = LocalMediaName.SearchQueries(parsed);
            Assert.True(queries.Any(query => query.Contains("爱·回家之三代同糖", StringComparison.Ordinal)));
            Assert.True(queries.Any(query => query.Contains("Like Mother Like Daughter", StringComparison.Ordinal)));
            var candidates = new[]
            {
                new TmdbMediaCandidate { Id = "331026", Title = "爱·回家之三代同糖", OriginalTitle = "愛·回家之三代同糖", Year = 2026, IsSeries = true }
            };
            var match = LocalMediaName.UniqueExactMatch(parsed, candidates);
            Assert.NotNull(match);
            Assert.Equal("331026", match!.Id);
        });

        Test("本机文件读数：从文件名读出大小、分辨率、编码、音频与制作组", () =>
        {
            Assert.Equal("641 MB  ·  1080p  ·  HEVC  ·  AAC  ·  ADWeb",
                LocalMediaFileInfo.Label(
                    @"C:\TEST\爱·回家之三代同糖.Like.Mother.Like.Daughter.S01E75.2026.1080p.MyTVSuper.WEB-DL.H265.AAC-ADWeb.mkv",
                    672126840));
            Assert.Equal("1.2 GB  ·  2160p  ·  H264  ·  EAC3", LocalMediaFileInfo.Label("Movie.2160p.H264.EAC3.mkv", 1288490189));
            Assert.Equal("", LocalMediaFileInfo.Label("Movie.mkv", null));
        });

        Test("演职人员：本机头像直接带进卡片且不冒充可导航人物", () =>
        {
            var item = new EmbyItem
            {
                Type = EmbyItemType.Series,
                People =
                [
                    new EmbyPerson
                    {
                        Id = "local-person:101", Name = "演员甲", Role = "角色甲", Type = "Actor",
                        PrimaryImageTag = "local", LocalArtworkPath = @"C:\meta\people\101.jpg"
                    },
                    new EmbyPerson { Id = "local-person:201", Name = "无头像", Type = "Actor" }
                ]
            };
            var cast = ItemDetail.Cast(item, portraitsOnly: true);
            Assert.Equal(1, cast.Count);
            Assert.Equal(@"C:\meta\people\101.jpg", cast[0].Card.LocalArtworkPath);
            Assert.True(cast[0].Card.IsDisplayOnly);
            Assert.Equal("角色甲", cast[0].Credit);
        });
    }

    private static LocalMediaMetadata Movie() => new("Film", 2026, LocalMediaType.Movie, "themoviedb", "123");
    private static MediaFiles Video()
    {
        var fixture = new MediaFiles();
        fixture.Write("source/original.mkv", "video");
        return fixture;
    }
    private static LocalMediaPlan Prepare(MediaFiles files, LocalMediaMetadata metadata) =>
        LocalMediaOrganizer.Prepare(LocalMediaOrganizer.Scan(files.Source, true, CancellationToken.None).Single(), files.Metadata, "Library", metadata);
    private static void AssertPendingRetryProtection(Func<LocalMediaLibrary, IReadOnlyList<LocalMediaLibraryEntry>> retry, bool offline)
    {
        using var fixture = Video();
        fixture.Write("source/ordinary.mkv", "ordinary-video");
        var sources = LocalMediaOrganizer.Scan(fixture.Source, true, CancellationToken.None);
        var metadata = Movie() with
        {
            PosterUrl = "https://example.invalid/poster.jpg",
            People = [new LocalMediaPerson("演员甲", "角色甲", false)]
        };
        var pendingPlan = LocalMediaOrganizer.Prepare(sources.Single(source => Path.GetFileName(source.Path) == "original.mkv"),
            fixture.Metadata, "Library", metadata);
        var ordinaryPlan = LocalMediaOrganizer.Prepare(sources.Single(source => Path.GetFileName(source.Path) == "ordinary.mkv"),
            fixture.Metadata, "Library", metadata with { Title = "Other Film", MediaId = "124" });
        var index = Path.Combine(fixture.Metadata, "library-index.json");
        var library = new LocalMediaLibrary(index);
        foreach (var plan in new[] { pendingPlan, ordinaryPlan })
        {
            var result = library.ExecuteAsync("library", plan, (_, _) =>
                Task.FromResult(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }), CancellationToken.None).GetAwaiter().GetResult();
            Assert.False(result.Success);
            Assert.True(result.Items.Any(item => !item.Success && item.Kind == LocalMediaOutputKind.Poster
                && item.Message.Contains("实际格式与预览目标后缀不一致", StringComparison.Ordinal)));
        }
        Assert.Equal(2, library.Entries.Count);
        Assert.True(library.Entries.All(entry => entry.IsInLibrary && !entry.Complete
            && entry.Metadata.People.Single().Id.Length == 0));
        var pendingId = library.Entries.Single(entry => entry.Source.Path == pendingPlan.Source.Path).Id;
        var ordinaryId = library.Entries.Single(entry => entry.Source.Path == ordinaryPlan.Source.Path).Id;
        var metadataBytes = pendingPlan.Sidecars.Where(sidecar => File.Exists(sidecar.Path))
            .ToDictionary(sidecar => sidecar.Path, sidecar => File.ReadAllBytes(sidecar.Path), StringComparer.OrdinalIgnoreCase);
        Assert.True(metadataBytes.Count > 0, "夹具必须已有 NFO，不能只验证尚未写入的条目");
        if (!offline)
        {
            File.Delete(pendingPlan.Source.Path);
            File.WriteAllText(pendingPlan.Source.Path, "replacement-video");
        }
        MarkDeletePending(index, pendingPlan.Source.Path, fixture.Source);
        var offlineRoot = Path.Combine(fixture.Root, "source-offline");
        try
        {
            if (offline) Directory.Move(fixture.Source, offlineRoot);
            var reopened = new LocalMediaLibrary(index);
            var pendingBefore = ReadAttempt(index, pendingPlan.Source.Path).ToJsonString();
            Assert.True(ReadAttempt(index, pendingPlan.Source.Path)["DeletePending"]!.GetValue<bool>());
            Assert.True(reopened.WasAttempted("library", pendingPlan.Source.Path));
            Assert.True(reopened.WasAttempted("library", ordinaryPlan.Source.Path));

            Assert.Equal(ordinaryId, retry(reopened).Single().Id);

            Assert.True(reopened.WasAttempted("library", pendingPlan.Source.Path), "重试不能清掉删除结果待核对的防重记录");
            Assert.True(reopened.HasWriteAttempt("library", pendingPlan.Source.Path));
            Assert.Equal(pendingBefore, ReadAttempt(index, pendingPlan.Source.Path).ToJsonString(), "删除待核对状态和提示必须原样保留");
            Assert.True(reopened.WasAttempted("library", ordinaryPlan.Source.Path), "普通失败条目仍须阻止无关扫描重复入库");
            Assert.Equal(2, reopened.Entries.Count);
            Assert.True(reopened.Entries.All(entry => entry.IsInLibrary && !entry.Complete));
            reopened.RecognitionFailed("library", pendingPlan.Source.Path, "模拟迟到的识别失败");
            Assert.Equal(pendingBefore, ReadAttempt(index, pendingPlan.Source.Path).ToJsonString(), "识别失败不得覆盖待核对状态");
            Assert.Contains("待核对", reopened.Issues.Single(issue => issue.SourcePath == pendingPlan.Source.Path).Message);

            if (offline) Directory.Move(offlineRoot, fixture.Source);
            var recovered = new LocalMediaLibrary(index);
            Assert.True(recovered.WasAttempted("library", pendingPlan.Source.Path), "目录恢复且索引重读后仍阻止自动重新入库");
            Assert.True(recovered.WasAttempted("library", ordinaryPlan.Source.Path), "补写前保持原防重记录");
            var pendingBytes = File.ReadAllBytes(pendingPlan.Source.Path);
            var imageCalls = 0;
            var blocked = recovered.ExecuteAsync("library", pendingPlan, (_, _) =>
            {
                imageCalls++;
                return Images("", CancellationToken.None);
            }, CancellationToken.None).GetAwaiter().GetResult();
            Assert.False(blocked.Success);
            Assert.Contains("未重复写入", blocked.Items.Single().Message);
            Assert.Equal(0, imageCalls, "待核对项不应重新下载或补写附属文件");
            Assert.True(pendingBytes.SequenceEqual(File.ReadAllBytes(pendingPlan.Source.Path)));
            Assert.True(metadataBytes.All(pair => pair.Value.SequenceEqual(File.ReadAllBytes(pair.Key))));
            Assert.Equal(pendingBefore, ReadAttempt(index, pendingPlan.Source.Path).ToJsonString());
            Assert.Equal(pendingId, recovered.Entries.Single(entry => entry.Source.Path == pendingPlan.Source.Path).Id);

            var refresh = ordinaryPlan.Metadata with
            {
                People = [new LocalMediaPerson("演员甲", "角色甲", false)
                    { Id = "101", ImageUrl = "https://image.tmdb.org/t/p/original/a.jpg" }]
            };
            var retried = recovered.RetryIncompleteAsync(retry(recovered).Single(), refresh, Images, CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(retried.Success, retried.Summary);
            Assert.True(recovered.Entries.Single(entry => entry.Id == ordinaryId).Complete);
            Assert.Equal("ordinary-video", File.ReadAllText(ordinaryPlan.Source.Path));
            Assert.Equal(2, recovered.Entries.Count);
            Assert.Equal(pendingBefore, ReadAttempt(index, pendingPlan.Source.Path).ToJsonString());
        }
        finally
        {
            if (Directory.Exists(offlineRoot)) Directory.Move(offlineRoot, fixture.Source);
        }
    }
    private static (MediaFiles Files, LocalMediaLibrary Library, LocalMediaPlan Plan, string Index) IngestedLibrary()
    {
        var files = Video();
        var plan = Prepare(files, Movie());
        var index = Path.Combine(files.Metadata, "library-index.json");
        var library = new LocalMediaLibrary(index);
        if (!library.ExecuteAsync("library", plan, Images, CancellationToken.None).GetAwaiter().GetResult().Success)
            throw new AssertionException("匿名视频入库夹具未成功");
        return (files, library, plan, index);
    }
    private static (MediaFiles Files, LocalMediaLibrary Library, string Index) IngestedEpisodes()
    {
        var files = Video();
        files.Write("source/episode-2.mkv", "video-2");
        var index = Path.Combine(files.Metadata, "library-index.json");
        var library = new LocalMediaLibrary(index);
        foreach (var source in LocalMediaOrganizer.Scan(files.Source, true, CancellationToken.None))
        {
            var episode = source.Path.EndsWith("episode-2.mkv", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            var plan = LocalMediaOrganizer.Prepare(source, files.Metadata, "Library",
                new LocalMediaMetadata("Series", 2020, LocalMediaType.Episode, "themoviedb", "100")
                { Season = 1, Episode = episode, EpisodeId = "ep-" + episode });
            if (!library.ExecuteAsync("library", plan, Images, CancellationToken.None).GetAwaiter().GetResult().Success)
                throw new AssertionException("匿名两集视频入库夹具未成功");
        }
        return (files, library, index);
    }
    private static JsonObject ReadAttempt(string index, string sourcePath)
    {
        var document = JsonNode.Parse(File.ReadAllText(index))!.AsObject();
        return document["Attempts"]!.AsArray().Single(node =>
            string.Equals(node!["SourcePath"]!.GetValue<string>(), sourcePath, StringComparison.OrdinalIgnoreCase))!.AsObject();
    }
    private static void MarkDeletePending(string index, string sourcePath, string root)
    {
        var document = JsonNode.Parse(File.ReadAllText(index))!.AsObject();
        var attempt = document["Attempts"]!.AsArray().Single(node =>
            string.Equals(node!["SourcePath"]!.GetValue<string>(), sourcePath, StringComparison.OrdinalIgnoreCase))!.AsObject();
        attempt["DeletePending"] = true;
        attempt["PendingRootPath"] = root;
        attempt["Message"] = "视频文件删除结果待核对";
        File.WriteAllText(index, document.ToJsonString());
    }
    private static byte[] Jpeg() => [255, 216, 255, 224, 0, 2, 255, 217];
    private static Task<byte[]> Images(string _, CancellationToken cancellation) => Task.FromResult(Jpeg());
    private static LocalMediaResult Execute(LocalMediaPlan plan) => LocalMediaOrganizer.ExecuteAsync(plan, Images, CancellationToken.None).GetAwaiter().GetResult();

    private sealed class CancelBeforeSidecarWrite(IReadOnlyList<LocalMediaSidecar> sidecars, CancellationTokenSource cancellation)
        : IReadOnlyList<LocalMediaSidecar>
    {
        private int _enumerations;
        public int Count => sidecars.Count;
        public LocalMediaSidecar this[int index] => sidecars[index];
        public IEnumerator<LocalMediaSidecar> GetEnumerator()
        {
            // The organizer first verifies targets and prepares directories. The third pass writes sidecars.
            if (++_enumerations == 3) cancellation.Cancel();
            return sidecars.GetEnumerator();
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class MediaFiles : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "Momoka-local-media-" + Guid.NewGuid().ToString("N"));
        public string Root => _root;
        public string Source => Path.Combine(_root, "source");
        public string Metadata => Path.Combine(_root, "metadata");
        public MediaFiles() => Directory.CreateDirectory(Source);
        public string Write(string path, string text)
        {
            var full = Path.Combine(_root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
            return full;
        }
        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }
}
