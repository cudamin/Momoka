using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Services;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>加载本树真实生成 VM，网络停在匿名 HTTP handler，写入范围只含本次临时文件。</summary>
internal static class LocalMediaViewModelTests
{
    internal static int Run(string shell, string root)
    {
        var loader = new SettingsPageStateTests.ShellFixture(shell, root);
        var assembly = AssemblyLoadContext.Default.Assemblies.Single(item => item.GetName().Name == "Momoka");
        var type = assembly.GetType("Momoka.Shell.ViewModels.LocalMediaViewModel", true)!;
        Test("本机整理 VM：新建必须选择内容类型，三种类型逐行保存并回显", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            type.GetMethod("NewLibrary")!.Invoke(fixture.Vm, null);
            var rows = fixture.Get<IList>(fixture.Vm, "Libraries");
            var row = rows[rows.Count - 1]!;
            fixture.SetOn(row, "Name", "New library");
            fixture.SetOn(row, "Directory", Path.GetDirectoryName(fixture.Source)!);
            Assert.Equal(-1, fixture.Get<int>(row, "ContentTypeIndex"));
            Assert.False(fixture.Get<bool>(row, "CanSave"));
            foreach (var (index, content) in new[] { (0, LocalMediaLibraryType.Movies), (1, LocalMediaLibraryType.Series), (2, LocalMediaLibraryType.Mixed) })
            {
                fixture.SetOn(row, "ContentTypeIndex", index);
                Assert.True(fixture.Get<bool>(row, "CanSave"));
                var settings = (LocalMediaLibrarySettings)row.GetType().GetMethod("ToSettings")!.Invoke(row, null)!;
                Assert.Equal(content, settings.ContentType);
                var restored = Activator.CreateInstance(row.GetType(), settings, "saved", true)!;
                Assert.Equal(index, fixture.Get<int>(restored, "ContentTypeIndex"));
            }
            fixture.SetOn(row, "ContentTypeIndex", 3);
            Assert.False(fixture.Get<bool>(row, "CanSave"));
        });
        Test("本机整理 VM：固定类型校正默认与显隐，旧库回显混合", () =>
        {
            foreach (var content in Enum.GetValues<LocalMediaLibraryType>())
            {
                using var fixture = new Fixture(type, loader, root, content);
                fixture.Scan();
                fixture.Set("CurrentRow", fixture.Row);
                Assert.Equal(content == LocalMediaLibraryType.Mixed, fixture.Get<bool>(fixture.Vm, "CanChooseSearchType"));
                Assert.Equal(content == LocalMediaLibraryType.Series, fixture.Get<bool>(fixture.Vm, "ShowEpisodeFields"));
                Assert.Equal(content != LocalMediaLibraryType.Series, fixture.Get<bool>(fixture.Vm, "CanApply"));
                if (content == LocalMediaLibraryType.Series) Assert.Contains("只能入库剧集", fixture.Get<string>(fixture.Row, "Status"));
            }
        });
        Test("本机整理 VM：保存库类型撤销旧预览并记录待保存状态", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Scan();
            var row = fixture.Get<IList>(fixture.Vm, "Libraries")[0]!;
            fixture.SetOn(row, "ContentTypeIndex", 0);
            Assert.Contains("未保存", fixture.Get<string>(row, "Status"));
            fixture.Run("SaveLibraryAsync", row);
            Assert.Equal(LocalMediaLibraryType.Movies, fixture.Settings.Settings.LocalMedia.Libraries.Single().ContentType);
            Assert.False(fixture.Get<bool>(fixture.Vm, "CanApply"));
        });
        Test("本机整理 VM：确认期间库类型改变不能执行相反类型的旧计划", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Scan();
            fixture.Set("Confirm", (Func<string, Task<bool>>)(_ =>
            {
                fixture.Settings.Settings.LocalMedia.Libraries.Single().ContentType = LocalMediaLibraryType.Series;
                return Task.FromResult(true);
            }));
            fixture.Run("ApplyAsync");
            Assert.False(Directory.Exists(fixture.Metadata));
            Assert.Contains("只能入库剧集", fixture.Get<string>(fixture.Vm, "Notice"));
        });
        Test("本机整理 VM：重复手动扫描跳过已有写入回执的文件", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Scan();
            fixture.Set("Confirm", (Func<string, Task<bool>>)(_ => Task.FromResult(true)));
            fixture.Run("ApplyAsync");
            Assert.Equal(1, fixture.Transport.Count("media/recognize"));
            Assert.True(Directory.GetFiles(fixture.Metadata, "*.nfo", SearchOption.AllDirectories).Length == 1);

            fixture.Scan();

            Assert.Equal(0, fixture.Get<IList>(fixture.Vm, "Rows").Count);
            Assert.Equal(1, fixture.Transport.Count("media/recognize"), "已成功写入的文件不能再次请求识别");
            Assert.Contains("跳过 1 个已有入库回执的文件", fixture.Get<string>(fixture.Vm, "Notice"));
        });
        Test("本机整理 VM：手动扫描的识别失败仍保留校正与重试入口", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Transport.Answer("media/recognize", "{\"meta_info\":{},\"media_info\":null}");
            fixture.Scan();
            Assert.False(fixture.Get<bool>(fixture.Row, "Ready"));
            Assert.Equal(1, fixture.Transport.Count("media/recognize"));

            fixture.Scan();

            Assert.Equal(1, fixture.Get<IList>(fixture.Vm, "Rows").Count);
            Assert.False(fixture.Get<bool>(fixture.Row, "Ready"));
            Assert.Equal(2, fixture.Transport.Count("media/recognize"), "尚未产生写入回执的识别失败仍可重试");
        });
        Test("本机整理 VM：单文件重试只更新目标行且不入库", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            var second = fixture.AddSource("Second.2026.mkv");
            fixture.Transport.Answer("media/recognize", """{"meta_info":{},"media_info":null}""");
            fixture.Scan();
            var rows = fixture.Get<IList>(fixture.Vm, "Rows");
            Assert.Equal(2, rows.Count);
            var target = rows.Cast<object>().Single(item => fixture.Get<string>(item, "FileName") == "Example.2026.mkv");
            var untouched = rows.Cast<object>().Single(item => fixture.Get<string>(item, "FileName") == "Second.2026.mkv");
            Assert.True(fixture.Get<bool>(target, "CanRetry"));
            Assert.True(fixture.Get<bool>(untouched, "CanRetry"));

            fixture.Transport.Answer("media/recognize", """{"meta_info":{},"media_info":{"title":"Example","year":"2026","type":"电影","media_source":"themoviedb","media_id":"42","tmdb_id":42}}""");
            fixture.Run("RetryRecognitionAsync", target);

            Assert.True(fixture.Get<bool>(target, "Ready"));
            Assert.False(fixture.Get<bool>(target, "CanRetry"));
            Assert.False(fixture.Get<bool>(untouched, "Ready"));
            Assert.True(fixture.Get<bool>(untouched, "CanRetry"));
            Assert.Equal(3, fixture.Transport.Count("media/recognize"));
            Assert.False(Directory.Exists(fixture.Metadata), "重试识别只更新预览，不得写入 NFO 或图片");
            Assert.Equal("anonymous fixture video bytes", File.ReadAllText(fixture.Source));
            Assert.Equal("anonymous fixture video bytes", File.ReadAllText(second));
        });
        Test("本机整理 VM：未匹配仍保留解析信息用于校正，不能入库", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Transport.Answer("media/recognize", """{"meta_info":{"name":"Parsed Show","year":2025,"type":"电视剧","begin_season":2,"end_season":2,"total_season":1,"begin_episode":7,"end_episode":7,"total_episode":1,"episode_list":[7]},"media_info":null}""");
            fixture.Scan();
            fixture.Set("CurrentRow", fixture.Row);
            Assert.Contains("Parsed Show (2025) · S02E07", fixture.Get<string>(fixture.Row, "Recognized"));
            Assert.Contains("未匹配到媒体", fixture.Get<string>(fixture.Row, "Recognized"));
            Assert.Equal("Parsed Show", fixture.Get<string>(fixture.Vm, "SearchText"));
            Assert.Equal(1, fixture.Get<int>(fixture.Vm, "SearchTypeIndex"));
            Assert.Equal("2", fixture.Get<string>(fixture.Vm, "SeasonText"));
            Assert.Equal("7", fixture.Get<string>(fixture.Vm, "EpisodeText"));
            Assert.False(fixture.Get<bool>(fixture.Row, "Ready"));
            Assert.True(fixture.Get<object?>(fixture.Row, "Plan") is null);
            Assert.False(fixture.Get<bool>(fixture.Vm, "CanApply"));
            fixture.Set("Confirm", (Func<string, Task<bool>>)(_ => throw new Exception("未匹配不能进入入库确认")));
            fixture.Run("ApplyAsync");
            Assert.False(Directory.Exists(fixture.Metadata));
            Assert.Equal(0, fixture.Transport.Count("media/42"));
        });
        Test("本机整理 VM：解析多集时不回退成文件名中的首集", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.AddSource("Local.Show.S01E02.mkv");
            fixture.Transport.Answer("media/recognize", """{"meta_info":{"name":"Parsed Show","type":"电视剧","begin_season":1,"end_season":1,"total_season":1,"begin_episode":2,"end_episode":3,"total_episode":2,"episode_list":[2,3]},"media_info":null}""");
            fixture.Scan();
            var row = fixture.Get<IList>(fixture.Vm, "Rows").Cast<object>().Single(item => fixture.Get<string>(item, "FileName") == "Local.Show.S01E02.mkv");
            fixture.Set("CurrentRow", row);
            Assert.Equal("Parsed Show", fixture.Get<string>(fixture.Vm, "SearchText"));
            Assert.Equal("", fixture.Get<string>(fixture.Vm, "SeasonText"));
            Assert.Equal("", fixture.Get<string>(fixture.Vm, "EpisodeText"));
            Assert.False(fixture.Get<bool>(row, "Ready"));
            Assert.DoesNotContain("S01E02", fixture.Get<string>(row, "Recognized"));
        });
        Test("本机整理 VM：重试成功清除失败解析，换来源撤销解析草稿", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Transport.Answer("media/recognize", """{"meta_info":{"name":"Unmatched","type":"电影"},"media_info":null}""");
            fixture.Scan();
            Assert.True(fixture.Get<object?>(fixture.Row, "ParsedMetadata") is not null);
            fixture.Transport.Answer("media/recognize", """{"meta_info":{},"media_info":{"title":"Example","year":"2026","type":"电影","media_source":"themoviedb","media_id":"42","tmdb_id":42}}""");
            fixture.Run("RetryRecognitionAsync", fixture.Row);
            Assert.True(fixture.Get<bool>(fixture.Row, "Ready"));
            Assert.True(fixture.Get<object?>(fixture.Row, "ParsedMetadata") is null);
            Assert.DoesNotContain("Unmatched", fixture.Get<string>(fixture.Row, "Recognized"));
            fixture.Transport.Answer("media/recognize", """{"meta_info":{"name":"Unmatched","type":"电影"},"media_info":null}""");
            fixture.Scan();
            fixture.Set("ProviderIndex", 0);
            Assert.True(fixture.Get<object?>(fixture.Row, "ParsedMetadata") is null);
            Assert.False(fixture.Get<bool>(fixture.Vm, "CanApply"));
        });
        Test("本机整理 VM：换来源后迟到的失败解析不能回填", async () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Transport.Answer("media/recognize", """{"meta_info":{"name":"Late Parsed","type":"电影"},"media_info":null}""");
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Transport.WhenAsync("media/recognize", async _ => { reached.TrySetResult(); await release.Task; });
            var scan = (Task)fixture.Reflection.Invoke(fixture.Vm, "ScanAsync")!;
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.Set("ProviderIndex", 0);
            var notice = fixture.Get<string>(fixture.Vm, "Notice");
            release.TrySetResult();
            await scan.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(notice, fixture.Get<string>(fixture.Vm, "Notice"));
            Assert.True(fixture.Get<object?>(fixture.Row, "ParsedMetadata") is null);
            Assert.False(fixture.Get<bool>(fixture.Row, "Ready"));
            Assert.False(Directory.Exists(fixture.Metadata));
        });
        Test("本机整理 VM：识别失败后人工校正成功会关闭重试入口", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Transport.Answer("media/recognize", """{"meta_info":{},"media_info":null}""");
            fixture.Scan();
            fixture.Set("CurrentRow", fixture.Row);
            fixture.Transport.Answer("media/search", """[{"title":"Example","type":"电影","media_source":"themoviedb","media_id":"42"}]""");
            fixture.Run("SearchAsync");
            fixture.Set("Candidate", fixture.Get<IList>(fixture.Vm, "Candidates")[0]!);
            fixture.Run("CorrectAsync");
            Assert.True(fixture.Get<bool>(fixture.Row, "Ready"));
            Assert.False(fixture.Get<bool>(fixture.Row, "CanRetry"));
            Assert.True(fixture.Get<bool>(fixture.Vm, "CanApply"));
        });
        Test("本机整理 VM：重试失败或取消不能保留旧的可入库预览", async () =>
        {
            foreach (var cancel in new[] { false, true })
            {
                using var fixture = new Fixture(type, loader, root);
                fixture.Scan();
                fixture.SetOn(fixture.Row, "RetryAvailable", true); // 注入历史遗留的旧预览与重试并存状态。
                fixture.Transport.Answer("media/recognize", """{"meta_info":{},"media_info":null}""");
                var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                if (cancel) fixture.Transport.WhenAsync("media/recognize", async token =>
                {
                    reached.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                });
                var retry = (Task)fixture.Reflection.Invoke(fixture.Vm, "RetryRecognitionAsync", fixture.Row)!;
                if (cancel)
                {
                    await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.False(fixture.Get<bool>(fixture.Row, "Ready"), "重试开始就应撤销旧计划");
                    fixture.Reflection.Invoke(fixture.Vm, "Stop");
                }
                await retry.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(fixture.Get<bool>(fixture.Row, "Ready"));
                Assert.False(fixture.Get<bool>(fixture.Row, "Selected"));
                Assert.True(fixture.Get<object?>(fixture.Row, "Plan") is null);
                Assert.False(fixture.Get<bool>(fixture.Vm, "CanApply"));
                Assert.True(fixture.Get<bool>(fixture.Row, "CanRetry"));
                Assert.False(Directory.Exists(fixture.Metadata));
            }
        });
        Test("本机整理 VM：部分目录扫描失败保留成功预览和失败摘要", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Settings.Settings.LocalMedia.Libraries.Add(new()
            {
                Id = "missing",
                Name = "Unavailable",
                SourceDirectory = Path.Combine(Path.GetDirectoryName(fixture.Source)!, "missing")
            });
            fixture.Scan();
            Assert.True(fixture.Get<bool>(fixture.Row, "Ready"));
            var notice = fixture.Get<string>(fixture.Vm, "Notice");
            Assert.Contains("1 个目录扫描失败", notice);
            Assert.Contains("Unavailable", notice);
            Assert.Contains("1 个可入库", notice);
            Assert.DoesNotContain("没有可处理", notice);
        });
        Test("本机整理 VM：全部目录扫描失败不能显示为空目录", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            File.Delete(fixture.Source);
            Directory.Delete(Path.GetDirectoryName(fixture.Source)!);
            fixture.Scan();
            Assert.Equal(0, fixture.Get<IList>(fixture.Vm, "Rows").Count);
            var notice = fixture.Get<string>(fixture.Vm, "Notice");
            Assert.Contains("1 个目录扫描失败", notice);
            Assert.Contains("Example", notice);
            Assert.DoesNotContain("没有可处理", notice);
            Assert.Equal(0, fixture.Transport.Count("media/recognize"));
        });
        Test("本机整理 VM：停止扫描会取消当前请求并为未完成行提供单项重试", async () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.AddSource("Second.2026.mkv");
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Transport.WhenAsync("media/recognize", async token =>
            {
                reached.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            });
            var scan = (Task)fixture.Reflection.Invoke(fixture.Vm, "ScanAsync")!;
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));

            fixture.Reflection.Invoke(fixture.Vm, "Stop");
            await scan.WaitAsync(TimeSpan.FromSeconds(5));

            var rows = fixture.Get<IList>(fixture.Vm, "Rows");
            Assert.Equal(2, rows.Count);
            foreach (var row in rows.Cast<object>())
            {
                Assert.False(fixture.Get<bool>(row, "Ready"));
                Assert.True(fixture.Get<bool>(row, "CanRetry"));
            }
            Assert.Contains("当前文件可单独重试", fixture.Get<string>(fixture.Vm, "Notice"));
            Assert.Equal(1, fixture.Transport.Count("media/recognize"));
            Assert.False(Directory.Exists(fixture.Metadata));
        });
        Test("本机整理 VM：保存的目录启用扫描且识别方式来自全局设置", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            Assert.True(fixture.Get<bool>(fixture.Vm, "CanScan"), "已保存目录没有启用扫描");
            Assert.True(fixture.Get<bool>(fixture.Vm, "IsMoviePilot"), "识别方式没有读取全局设置");
            Assert.Equal(1, ((IList)fixture.Get<object>(fixture.Vm, "Libraries")).Count);
        });
        Test("本机整理 VM：修改校正季集立即撤销旧预览", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Scan();
            fixture.Set("CurrentRow", fixture.Row);
            fixture.Set("SeasonText", "2");
            Assert.False(fixture.Get<bool>(fixture.Row, "Ready"), "修改季集后仍允许按旧目标提交");
            Assert.False(fixture.Get<bool>(fixture.Vm, "CanApply"));
        });
        Test("本机整理 VM：取消确认零写入，确认一次原地入库并写NFO", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Scan();
            fixture.Set("Confirm", (Func<string, Task<bool>>)(_ => Task.FromResult(false)));
            fixture.Run("ApplyAsync");
            Assert.False(Directory.Exists(fixture.Metadata));
            fixture.Set("Confirm", (Func<string, Task<bool>>)(_ => Task.FromResult(true)));
            fixture.Run("ApplyAsync");
            Assert.Equal("anonymous fixture video bytes", File.ReadAllText(fixture.Source));
            Assert.Equal(0, Directory.GetFiles(fixture.Metadata, "*.mkv", SearchOption.AllDirectories).Length);
            Assert.True(Directory.GetFiles(fixture.Metadata, "*.nfo", SearchOption.AllDirectories).Length == 1);
            var details = fixture.Get<string>(fixture.Row, "ResultDetails");
            var status = fixture.Get<string>(fixture.Row, "Status");
            var notice = fixture.Get<string>(fixture.Vm, "Notice");
            Assert.True(details.Contains(".nfo", StringComparison.Ordinal), $"回执=「{details}」状态=「{status}」提示=「{notice}」");
            Assert.False(fixture.Get<bool>(fixture.Vm, "CanApply"));
        });
        Test("本机整理 VM：等待确认时切换识别方式不执行旧计划", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Scan();
            fixture.Set("Confirm", (Func<string, Task<bool>>)(_ => { fixture.Set("ProviderIndex", 0); return Task.FromResult(true); }));
            fixture.Run("ApplyAsync");
            Assert.False(Directory.Exists(fixture.Metadata));
        });
        Test("本机整理 VM：元数据目录保存失败后沿用旧目录和旧预览", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Scan();
            var newDirectory = Path.Combine(Path.GetDirectoryName(fixture.Metadata)!, "uncommitted");
            fixture.Set("MetadataDirectory", newDirectory);
            fixture.Settings.SaveSucceeds = false;
            fixture.Run("SaveMetadataDirectoryAsync");
            Assert.Equal("", fixture.Settings.Settings.LocalMedia.MetadataDirectory);
            Assert.True(fixture.Get<bool>(fixture.Vm, "CanApply"));
            fixture.Set("Confirm", (Func<string, Task<bool>>)(confirmation =>
            {
                Assert.Contains(fixture.Metadata, confirmation);
                Assert.DoesNotContain(newDirectory, confirmation);
                return Task.FromResult(true);
            }));
            fixture.Run("ApplyAsync");
            Assert.True(Directory.GetFiles(fixture.Metadata, "*.nfo", SearchOption.AllDirectories).Length == 1);
            Assert.False(Directory.Exists(newDirectory));
        });
        Test("本机整理 VM：确认期间已保存目标目录改变会撤销旧预览", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Scan();
            var newDirectory = Path.Combine(Path.GetDirectoryName(fixture.Metadata)!, "changed");
            fixture.Set("Confirm", (Func<string, Task<bool>>)(confirmation =>
            {
                Assert.Contains(fixture.Metadata, confirmation);
                fixture.Settings.Settings.LocalMedia.MetadataDirectory = newDirectory;
                return Task.FromResult(true);
            }));
            fixture.Run("ApplyAsync");
            Assert.False(Directory.Exists(fixture.Metadata));
            Assert.False(Directory.Exists(newDirectory));
            Assert.False(fixture.Get<bool>(fixture.Vm, "CanApply"));
            Assert.False(fixture.Get<bool>(fixture.Row, "Attempted"));
        });
        Test("本机整理 VM：全角数字文件可打开手动校正并修改季集", () =>
        {
            using var fixture = new Fixture(type, loader, root, LocalMediaLibraryType.Series);
            fixture.AddSource("节目.S０２E１９.mkv");
            fixture.Scan();
            var row = ((IList)fixture.Get<object>(fixture.Vm, "Rows")).Cast<object>()
                .Single(value => fixture.Get<string>(value, "FileName").StartsWith("节目", StringComparison.Ordinal));
            fixture.Set("CurrentRow", row);
            Assert.True(fixture.Get<bool>(fixture.Vm, "CanCorrect"));
            Assert.Equal("2", fixture.Get<string>(fixture.Vm, "SeasonText"));
            Assert.Equal("19", fixture.Get<string>(fixture.Vm, "EpisodeText"));
            fixture.Set("EpisodeText", "18");
            Assert.Equal("18", fixture.Get<string>(fixture.Vm, "EpisodeText"));
        });
        Test("本机整理 VM：扫描错误不发送服务器整理和刷新请求", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Transport.Answer("media/recognize", """{"meta_info":{},"media_info":null}""");
            fixture.Scan();
            Assert.False(fixture.Get<bool>(fixture.Vm, "CanApply"));
            Assert.False(Directory.Exists(fixture.Metadata));
            Assert.Equal(0, fixture.Transport.Count("transfer/"));
            Assert.Equal(0, fixture.Transport.Count("scrape"));
        });
        Test("本机整理 VM：识别请求不包含源根目录及Windows绝对路径", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Scan();
            var url = Uri.UnescapeDataString(fixture.Transport.Only("media/recognize").Url);
            Assert.True(url.EndsWith("title=./Example.2026.mkv", StringComparison.Ordinal));
            Assert.DoesNotContain("source/", url);
            Assert.DoesNotContain("source\\", url);
        });
        Test("本机整理 VM：校正搜索候选成功后更新识别，不复制或改名源文件", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Scan();
            fixture.Set("CurrentRow", fixture.Row);
            fixture.Transport.Answer("media/search", """[{"title":"Other","year":"2026","type":"电影","media_source":"themoviedb","media_id":"77","tmdb_id":77}]""");
            fixture.Set("SearchText", "Other");
            fixture.Run("SearchAsync");
            var candidates = fixture.Get<IList>(fixture.Vm, "Candidates");
            Assert.Equal(1, candidates.Count);
            fixture.Set("Candidate", candidates[0]!);
            fixture.Run("CorrectAsync");
            Assert.False(fixture.Get<bool>(fixture.Row, "Ready"), "B详情404后仍可执行A的旧计划");
            fixture.Transport.Answer("media/77", """{"title":"Other","year":"2026","type":"电影","media_source":"themoviedb","media_id":"77","tmdb_id":77}""");
            fixture.Run("CorrectAsync");
            Assert.True(fixture.Get<bool>(fixture.Row, "Ready"));
            Assert.Contains("Other", fixture.Get<string>(fixture.Row, "Recognized"));
            var expectedPath = Path.GetFullPath(fixture.Source);
            var actualPath = Path.GetFullPath(fixture.Get<string>(fixture.Row, "VideoPath"));
            Assert.True(string.Equals(expectedPath, actualPath, StringComparison.OrdinalIgnoreCase),
                $"源路径应保持不变：期望 <{expectedPath}>，实际 <{actualPath}>");
            Assert.Equal("anonymous fixture video bytes", File.ReadAllText(fixture.Source));
        });
        Test("本机整理 VM：电视剧校正搜索隐藏无法核验单集的 MoviePilot 来源", () =>
        {
            using var fixture = new Fixture(type, loader, root, LocalMediaLibraryType.Series);
            fixture.Scan();
            fixture.Set("CurrentRow", fixture.Row);
            fixture.Set("SearchTypeIndex", 1);
            fixture.Set("SearchText", "Example");
            fixture.Transport.Answer("media/search", """[{"title":"TMDB show","year":"2026","type":"电视剧","media_source":"themoviedb","media_id":"42"},{"title":"Other source show","year":"2026","type":"电视剧","media_source":"douban","media_id":"99"},{"title":"Movie result","year":"2026","type":"电影","media_source":"themoviedb","media_id":"77"}]""");

            fixture.Run("SearchAsync");

            var candidates = fixture.Get<IList>(fixture.Vm, "Candidates");
            Assert.Equal(1, candidates.Count);
            Assert.Contains("TMDB 来源", fixture.Get<string>(fixture.Vm, "Notice"));
            Assert.Equal(0, fixture.Transport.Count("media/42?"), "搜索候选过滤不能提前读取详情");
        });
        Test("本机整理 VM：校正搜索统一过滤无效来源编号并保留有效 IMDb 电影", () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Scan();
            fixture.Set("CurrentRow", fixture.Row);
            fixture.Set("SearchTypeIndex", 0);
            fixture.Set("SearchText", "Example");
            fixture.Transport.Answer("media/search", """[{"title":"Missing identity","type":"电影","media_source":"","media_id":""},{"title":"Bad IMDb","type":"电影","media_source":"imdb","media_id":"42"},{"title":"Zero TMDB","type":"电影","media_source":"themoviedb","media_id":"000"},{"title":"Malformed TMDB","type":"电影","media_source":"themoviedb","media_id":"abc"},{"title":"Valid IMDb","type":"电影","media_source":"imdb","media_id":"tt12345"}]""");

            fixture.Run("SearchAsync");

            var candidates = fixture.Get<IList>(fixture.Vm, "Candidates");
            Assert.Equal(1, candidates.Count);
            Assert.Contains("来源编号无效", fixture.Get<string>(fixture.Vm, "Notice"));
            var candidate = candidates[0]!;
            Assert.Equal("tt12345", fixture.Get<string>(candidate, "Id"));
        });
        Test("本机整理 VM：切换校正作品后迟到的搜索结果不回填候选或覆盖提示", async () =>
        {
            using var fixture = new Fixture(type, loader, root);
            fixture.Scan();
            fixture.Set("CurrentRow", fixture.Row);
            fixture.Set("SearchText", "Example");
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Transport.WhenAsync("media/search", async _ =>
            {
                reached.TrySetResult();
                await release.Task; // 模拟不理会取消、仍然迟到返回的旧请求。
            });
            fixture.Transport.Answer("media/search", """[{"title":"Old result","year":"2026","type":"电影","media_source":"themoviedb","media_id":"77"}]""");
            var search = (Task)fixture.Reflection.Invoke(fixture.Vm, "SearchAsync")!;
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.Set("CurrentRow", null!);
            var changedNotice = fixture.Get<string>(fixture.Vm, "Notice");
            release.TrySetResult();
            await search.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(0, fixture.Get<IList>(fixture.Vm, "Candidates").Count);
            Assert.Equal(changedNotice, fixture.Get<string>(fixture.Vm, "Notice"));
            Assert.Equal(0, fixture.Transport.Count("media/77?"), "迟到候选不能触发作品详情请求");
        });
        return TestHarness.Run();
    }

    private sealed class Fixture : IDisposable
    {
        private readonly SettingsPageStateTests.ShellFixture _reflection;
        private readonly string _directory;
        private readonly MoviePilotService _service;
        private readonly IDisposable _coordinator;
        public object Vm { get; }
        public SettingsPageStateTests.ShellFixture Reflection => _reflection;
        public MemorySettings Settings { get; } = new();
        public string Source { get; }
        public string Metadata { get; }
        public StubTransport Transport { get; } = new();
        public object Row => ((IList)_reflection.Get<object>(Vm, "Rows"))[0]!;
        public Fixture(Type type, SettingsPageStateTests.ShellFixture reflection, string root, LocalMediaLibraryType contentType = LocalMediaLibraryType.Mixed)
        {
            _reflection = reflection;
            _directory = Path.Combine(root, "artifacts", "local-media-vm", Guid.NewGuid().ToString("N"));
            var sourceDirectory = Path.Combine(_directory, "source");
            Directory.CreateDirectory(sourceDirectory);
            Source = Path.Combine(sourceDirectory, "Example.2026.mkv");
            File.WriteAllText(Source, "anonymous fixture video bytes");
            Metadata = Path.Combine(_directory, "metadata");
            var settings = Settings;
            settings.Settings.LocalMedia.Provider = "moviepilot";
            settings.Settings.LocalMedia.Libraries.Add(new()
            {
                Id = "one",
                Name = "Example",
                ContentType = contentType,
                SourceDirectory = sourceDirectory,
                MonitorEnabled = false
            });
            settings.Settings.LocalMedia.LibrariesMigrated = true;
            settings.Settings.MoviePilot.Enabled = true;
            settings.Settings.MoviePilot.Url = "https://fixture.invalid:3001";
            settings.Settings.MoviePilot.Username = "fixture";
            var credentials = new MoviePilotCredentials(PassthroughSecretProtector.Instance);
            credentials.SetPassword(settings.Settings.MoviePilot, "fixture-password");
            Transport.Answer("login/access-token", """{"access_token":"fixture-token"}""");
            Transport.Answer("dashboard/system", """{"version":"v3.0.8"}""");
            const string media = """{"title":"Example","year":"2026","type":"电影","media_source":"themoviedb","media_id":"42","tmdb_id":42}""";
            Transport.Answer("media/recognize", "{\"meta_info\":{},\"media_info\":" + media + "}");
            Transport.Answer("media/42", media);
            _service = new(new MoviePilotClient(Transport), credentials, settings.Settings);
            Assert.True(_service.RefreshAvailabilityAsync().GetAwaiter().GetResult());
            Vm = Activator.CreateInstance(type)!;
            _reflection.Invoke(Vm, "Attach", settings, PassthroughSecretProtector.Instance, _service);
            var coordinatorType = Vm.GetType().Assembly.GetType("Momoka.Shell.Services.LocalLibraryCoordinator", true)!;
            _coordinator = (IDisposable)Activator.CreateInstance(coordinatorType,
                settings, PassthroughSecretProtector.Instance, _service, new AppPaths(_directory), null)!;
            _reflection.Invoke(Vm, "UseLibraries", _coordinator);
        }
        public void Set(string name, object value) => _reflection.Set(Vm, name, value);
        public void SetOn(object instance, string name, object value) => _reflection.Set(instance, name, value);
        public T Get<T>(object instance, string name) => _reflection.Get<T>(instance, name);
        public void Run(string name, params object[] args) => ((Task)_reflection.Invoke(Vm, name, args)!).GetAwaiter().GetResult();
        public void Scan() => Run("ScanAsync");
        public string AddSource(string fileName)
        {
            var path = Path.Combine(Path.GetDirectoryName(Source)!, fileName);
            File.WriteAllText(path, "anonymous fixture video bytes");
            return path;
        }
        public void Dispose()
        {
            ((IDisposable)Vm).Dispose();
            _coordinator.Dispose();
            _service.Dispose();
            Directory.Delete(_directory, recursive: true);
        }
    }
    private sealed class MemorySettings : ISettingsService
    {
        public AppSettings Settings { get; } = new();
        public void Save() { }
        internal bool SaveSucceeds { get; set; } = true;
        public bool TrySave() => SaveSucceeds;
        public bool HasUnsavedChanges => false;
        public event EventHandler? SaveStateChanged { add { } remove { } }
        public ServerProfile ResolveServer(string url) => throw new InvalidOperationException();
        public AccountProfile ResolveAccount(ServerProfile server, string username) => throw new InvalidOperationException();
        public void ExportPreferences(string path) => throw new InvalidOperationException();
        public AppSettings ReadBackup(string path) => throw new InvalidOperationException();
    }
}
