using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.LocalMedia;
using Momoka.MoviePilot;
using Momoka.Services;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class LocalLibraryCoordinatorTests
{
    internal static int Run(string shell, string root)
    {
        _ = new SettingsPageStateTests.ShellFixture(shell, root);
        var assembly = AssemblyLoadContext.Default.Assemblies.Single(item => item.GetName().Name == "Momoka");
        var coordinatorType = assembly.GetType("Momoka.Shell.Services.LocalLibraryCoordinator", true)!;
        var dispatcherType = assembly.GetType("Momoka.Shell.Platform.IUiDispatcher", true)!;
        Test("MoviePilot 本机入库映射：详情片长进入 NFO 元数据", () =>
        {
            using var data = JsonDocument.Parse("{\"title\":\"Example\",\"year\":2026,\"type\":\"电影\",\"media_source\":\"themoviedb\",\"media_id\":\"42\",\"runtime\":123}");
            var media = new MoviePilotMedia { Title = "Example", Year = 2026, Type = "电影", MediaSource = "themoviedb", MediaId = "42" };
            var detail = MoviePilotMediaDetail.Parse(data.RootElement, media);
            var recognition = new MoviePilotLocalRecognition { Detail = detail };
            var map = coordinatorType.GetMethod("FromMoviePilot", BindingFlags.Static | BindingFlags.NonPublic)!;
            var metadata = (LocalMediaMetadata)map.Invoke(null, [recognition])!;
            Assert.Equal<int?>(123, metadata.RuntimeMinutes);
        });
        Test("MoviePilot 本机入库映射：完整保留超过展示数量的五十个题材", () =>
        {
            var names = Enumerable.Range(1, 50).Select(index => $"题材{index:00}").ToArray();
            var metadata = MapClassification(coordinatorType, "电影", names.Select(name => new { name }).ToArray());
            Assert.Equal(50, metadata.Genres.Length);
            Assert.True(names.SequenceEqual(metadata.Genres, StringComparer.Ordinal), "入库题材须保留全部原名与来源顺序");
        });
        foreach (var series in new[] { false, true })
            Test("MoviePilot 本机入库映射：完整保留四十九个" + (series ? "播出平台" : "制作公司"), () =>
            {
                var names = Enumerable.Range(1, 49).Select(index => (series ? "电视台" : "公司") + $"{index:00}").ToArray();
                var studios = names.Select(name => new { name }).ToArray();
                var metadata = MapClassification(coordinatorType, series ? "电视剧" : "电影", Array.Empty<string>(),
                    networks: series ? studios : null, productionCompanies: series ? null : studios);
                Assert.Equal(49, metadata.Studios.Length);
                Assert.True(names.SequenceEqual(metadata.Studios, StringComparer.Ordinal), "入库平台和制作公司须保留全部原名与来源顺序");
            });
        Test("MoviePilot 本机入库映射：结构化题材原名中的分隔符不拆分类别", () =>
        {
            const string name = "动作 / 冒险、科幻,奇幻，Drama|Comedy";
            var metadata = MapClassification(coordinatorType, "电影", new object?[]
            { new { name = "  " + name + "  " }, name, new { name = "动画" }, " 动画 ", "  ", null, new { id = 5 } });
            Assert.True(new[] { name, "动画" }.SequenceEqual(metadata.Genres, StringComparer.Ordinal),
                "结构化题材只去首尾空白、空值和重复项，不拆分完整原名");
        });
        foreach (var series in new[] { false, true })
            Test("MoviePilot 本机入库映射：" + (series ? "播出平台" : "制作公司") + "兼容字符串数组并保留完整原名", () =>
            {
                const string name = "A / B、C,D，E|F";
                object?[] studios = [new { name = "  " + name + "  " }, name, "Studio Two", new { name = " Studio Two " }, " ", null, new { id = 7 }];
                var metadata = MapClassification(coordinatorType, series ? "电视剧" : "电影", Array.Empty<string>(),
                    networks: series ? studios : null, productionCompanies: series ? null : studios);
                Assert.True(new[] { name, "Studio Two" }.SequenceEqual(metadata.Studios, StringComparer.Ordinal),
                    "平台和公司兼容对象及字符串数组，去空去重并保留带分隔符的原名");
            });
        Test("MoviePilot 本机入库映射：旧题材字符串继续按原分隔符识别且不截断", () =>
        {
            var names = Enumerable.Range(1, 12).Select(index => $"题材{index:00}").ToArray();
            var metadata = MapClassification(coordinatorType, "电影", string.Join(" / ", names) + "、动画,悬疑，喜剧| 题材01 ");
            Assert.True(names.Concat(["动画", "悬疑", "喜剧"]).SequenceEqual(metadata.Genres, StringComparer.Ordinal),
                "旧字符串形态保留现有分隔符兼容、去空去重且不按展示数量截断");
        });
        Test("多库协调：类型逐库持久化并拒绝非法类型", async () =>
        {
            using var fixture = new Fixture(coordinatorType, dispatcherType, root);
            foreach (var content in Enum.GetValues<LocalMediaLibraryType>())
            {
                var configuration = fixture.Configuration(content.ToString());
                configuration.ContentType = content;
                await fixture.SaveAsync(configuration);
                Assert.Equal(content, fixture.Settings.Settings.LocalMedia.Libraries.Single(value => value.Id == configuration.Id).ContentType);
            }
            var invalid = fixture.Configuration("invalid");
            invalid.ContentType = (LocalMediaLibraryType)99;
            var rejected = false;
            try { await fixture.SaveAsync(invalid); } catch (InvalidOperationException) { rejected = true; }
            Assert.True(rejected);
            Assert.Equal(3, fixture.Settings.Settings.LocalMedia.Libraries.Count);
        });
        Test("多库协调：电视剧库自动监控拒绝电影识别结果", async () =>
        {
            using var fixture = new Fixture(coordinatorType, dispatcherType, root);
            File.WriteAllText(Path.Combine(fixture.Source("a"), "Example.2026.mkv"), "wrong content fixture");
            var configuration = fixture.Configuration("a", monitor: true);
            configuration.ContentType = LocalMediaLibraryType.Series;
            await fixture.SaveAsync(configuration);
            await fixture.CallAsync("StartAsync");
            await WaitAsync(() => fixture.Status("a").Contains("只能入库剧集", StringComparison.Ordinal));
            Assert.Equal(0, fixture.Entries("a"));
            Assert.False(Directory.Exists(fixture.Output("a")));
            configuration.ContentType = LocalMediaLibraryType.Movies;
            await fixture.SaveAsync(configuration);
            await WaitAsync(() => fixture.Entries("a") == 1);
            Assert.Equal(1, Directory.GetFiles(fixture.Output("a"), "*.nfo", SearchOption.AllDirectories).Length);
        });
        foreach (var throws in new[] { false, true })
            Test("多库协调：保存" + (throws ? "异常" : "失败") + "不能留下自动执行规则", async () =>
            {
                using var fixture = new Fixture(coordinatorType, dispatcherType, root);
                fixture.Settings.Succeed = false;
                fixture.Settings.Throws = throws;
                var failed = false;
                try { await fixture.SaveAsync(fixture.Configuration("a", monitor: true)); }
                catch (IOException) { failed = true; }
                Assert.True(failed);
                Assert.Equal(0, fixture.Settings.Settings.LocalMedia.Libraries.Count);
                await fixture.CallAsync("StartAsync");
                Assert.False(Directory.Exists(fixture.Output("a")));
            });
        Test("多库协调：目录逐库保存、名字独立、重复目录拒绝", async () =>
        {
            using var fixture = new Fixture(coordinatorType, dispatcherType, root);
            await fixture.SaveAsync(fixture.Configuration("a"));
            await fixture.SaveAsync(fixture.Configuration("b"));
            Assert.Equal(2, fixture.Settings.Settings.LocalMedia.Libraries.Count);
            var duplicate = fixture.Configuration("c");
            duplicate.SourceDirectory = fixture.Source("a");
            var rejected = false;
            try { await fixture.SaveAsync(duplicate); }
            catch (InvalidOperationException) { rejected = true; }
            Assert.True(rejected);
            Assert.Equal(2, fixture.Settings.Settings.LocalMedia.Libraries.Count);
        });
        Test("多库协调：启动后已有与新增电影原地入库、NFO进各自元数据目录", async () =>
        {
            using var fixture = new Fixture(coordinatorType, dispatcherType, root);
            File.WriteAllText(Path.Combine(fixture.Source("a"), "Example.2026.mkv"), "existing movie fixture");
            await fixture.SaveAsync(fixture.Configuration("a", monitor: true));
            await fixture.SaveAsync(fixture.Configuration("b", monitor: true));
            await fixture.CallAsync("StartAsync");
            File.WriteAllText(Path.Combine(fixture.Source("b"), "Example.2026.mkv"), "new movie fixture");
            await WaitAsync(() => fixture.Entries("a") == 1 && fixture.Entries("b") == 1);
            Assert.Equal(1, Directory.GetFiles(fixture.Output("a"), "*.nfo", SearchOption.AllDirectories).Length);
            Assert.Equal(1, Directory.GetFiles(fixture.Output("b"), "*.nfo", SearchOption.AllDirectories).Length);
            Assert.Equal(0, Directory.GetFiles(fixture.Output("a"), "*.mkv", SearchOption.AllDirectories).Length);
            Assert.Equal("existing movie fixture", File.ReadAllText(Path.Combine(fixture.Source("a"), "Example.2026.mkv")));
            await fixture.CallAsync("StopAsync");
            File.WriteAllText(Path.Combine(fixture.Source("a"), "Stopped.2026.mkv"), "must stay unprocessed");
            await Task.Delay(200);
            Assert.Equal(1, fixture.Entries("a"));
        });
        Test("多库协调：启动时源目录暂不可用仍启动监控等待恢复", async () =>
        {
            using var fixture = new Fixture(coordinatorType, dispatcherType, root);
            await fixture.SaveAsync(fixture.Configuration("offline", monitor: true));
            Directory.Delete(fixture.Source("offline"), recursive: true);
            await fixture.CallAsync("StartAsync");
            Assert.Contains("不可用", fixture.Status("offline"));
            Assert.Equal(1, fixture.Settings.Settings.LocalMedia.Libraries.Count);
        });
        Test("多库协调：媒体库名称重复在保存前拒绝且不改配置", async () =>
        {
            using var fixture = new Fixture(coordinatorType, dispatcherType, root);
            await fixture.SaveAsync(fixture.Configuration("a"));
            var duplicate = new LocalMediaLibrarySettings
            {
                Id = "c",
                Name = "媒体库a",
                SourceDirectory = fixture.Source("c")
            };
            var rejected = false;
            try { await fixture.SaveAsync(duplicate); }
            catch (InvalidOperationException error) { rejected = error.Message.Contains("名称不能重复", StringComparison.Ordinal); }
            Assert.True(rejected);
            Assert.Equal(1, fixture.Settings.Settings.LocalMedia.Libraries.Count);
        });
        Test("多库协调：保存等待期间取消，不保存或启用规则", async () =>
        {
            using var fixture = new Fixture(coordinatorType, dispatcherType, root);
            var gate = (SemaphoreSlim)coordinatorType.GetField("_changes", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fixture.Coordinator)!;
            await gate.WaitAsync();
            using var cancellation = new CancellationTokenSource();
            Task saving;
            try
            {
                saving = fixture.CallAsync("SaveAsync", fixture.Configuration("a", monitor: true), cancellation.Token);
                cancellation.Cancel();
            }
            finally { gate.Release(); }
            var cancelled = false;
            try { await saving; } catch (OperationCanceledException) { cancelled = true; }
            Assert.True(cancelled);
            Assert.Equal(0, fixture.Settings.Settings.LocalMedia.Libraries.Count);
        });
        Test("多库协调：移出保留视频、恢复监控且刷新不重新加入", async () =>
        {
            using var fixture = new Fixture(coordinatorType, dispatcherType, root);
            var source = Path.Combine(fixture.Source("a"), "Example.2026.mkv");
            File.WriteAllText(source, "coordinator removal fixture");
            await fixture.SaveAsync(fixture.Configuration("a", monitor: true));
            await fixture.CallAsync("StartAsync");
            await WaitAsync(() => fixture.Entries("a") == 1);

            var entries = fixture.EntriesFor("a");
            var request = coordinatorType.GetMethod("PrepareRemoval")!.Invoke(fixture.Coordinator, ["a", entries, false, LocalMediaRemovalScope.Work])!;
            var removeMethod = coordinatorType.GetMethods().Single(method => method.Name == "RemoveAsync"
                && method.GetParameters().FirstOrDefault()?.ParameterType.Name == "LocalMediaRemovalRequest");
            var remove = (Task)removeMethod.Invoke(fixture.Coordinator, [request, CancellationToken.None])!;
            await remove;

            Assert.Equal(0, fixture.Entries("a"));
            Assert.True(File.Exists(source), "移出不得删除视频");
            Assert.True(Directory.GetFiles(fixture.Output("a"), "*.nfo", SearchOption.AllDirectories).Length > 0,
                "移出不得删除元数据");
            Assert.True(fixture.IsRunning("a"), "移出完成后应恢复该媒体库的后台监控");
            await fixture.CallAsync("RefreshAsync", "a");
            await Task.Delay(400);
            Assert.Equal(0, fixture.Entries("a"), "刷新不应重新加入已移出的作品");
        });
        foreach (var remove in new[] { false, true })
            Test("多库协调：配置写盘失败保留原监控 " + (remove ? "移除" : "修改"), async () =>
            {
                using var fixture = new Fixture(coordinatorType, dispatcherType, root);
                var original = fixture.Configuration("a", monitor: true);
                await fixture.SaveAsync(original);
                await fixture.CallAsync("StartAsync");
                Assert.True(fixture.IsRunning("a"));
                fixture.Settings.Succeed = false;
                var edited = original.Copy();
                edited.SourceDirectory = fixture.Source("replacement");
                var failed = false;
                try
                {
                    if (remove) await fixture.CallAsync("RemoveAsync", original.Id, CancellationToken.None);
                    else await fixture.SaveAsync(edited);
                }
                catch (IOException) { failed = true; }
                Assert.True(failed);
                Assert.Equal(original.SourceDirectory, fixture.Settings.Settings.LocalMedia.Libraries.Single().SourceDirectory);
                Assert.True(fixture.IsRunning("a"), "配置回滚以后原规则应继续监控");
            });
        Test("多库协调：更换媒体库目录会隐藏原目录条目", async () =>
        {
            using var fixture = new Fixture(coordinatorType, dispatcherType, root);
            var configuration = fixture.Configuration("a");
            await fixture.SaveAsync(configuration);
            await fixture.SeedAsync(configuration);
            Assert.Equal(1, fixture.Entries("a"));
            configuration.SourceDirectory = fixture.Source("replacement");
            await fixture.SaveAsync(configuration);
            Assert.Equal(0, fixture.Entries("a"));
            Assert.Equal(1, fixture.Library.Entries.Count);
        });
        Test("多库协调：手动库从已存作品编号补图且不重跑文件名识别", async () =>
        {
            using var fixture = new Fixture(coordinatorType, dispatcherType, root);
            var configuration = fixture.Configuration("a");
            await fixture.SaveAsync(configuration);
            fixture.Transport.Answer("media/42", """{"title":"Changed title","year":"2026","type":"电影","media_source":"themoviedb","media_id":"42","poster_path":"https://image.tmdb.org/t/p/w500/fixture-poster.jpg"}""")
                .AnswerBytes("fixture-poster.jpg", [255, 216, 255, 224]);
            var seeded = await fixture.SeedAsync(configuration, withPoster: true);
            Assert.True(seeded.IsInLibrary && !seeded.Complete);
            var posterPath = seeded.Outputs.Single(output => output.Kind == LocalMediaOutputKind.Poster).Path;
            Assert.False(File.Exists(posterPath));
            await fixture.CallAsync("RetryIncompleteAsync", "a");
            Assert.True(fixture.Library.Entries.Single().Complete);
            Assert.True(File.Exists(posterPath));
            Assert.Equal(1, fixture.Transport.Count("media/42"));
            Assert.Equal(0, fixture.Transport.Count("media/recognize"));
            Assert.False(fixture.IsRunning("a"));
        });
        return TestHarness.Run();
    }

    private static LocalMediaMetadata MapClassification(Type coordinatorType, string mediaType, object genres,
        object? networks = null, object? productionCompanies = null)
    {
        var data = JsonSerializer.SerializeToElement(new
        {
            title = "Example",
            year = 2026,
            type = mediaType,
            media_source = "themoviedb",
            media_id = "42",
            genres,
            networks,
            production_companies = productionCompanies
        });
        var media = new MoviePilotMedia { Title = "Example", Year = 2026, Type = mediaType, MediaSource = "themoviedb", MediaId = "42" };
        var recognition = new MoviePilotLocalRecognition { Detail = MoviePilotMediaDetail.Parse(data, media) };
        var map = coordinatorType.GetMethod("FromMoviePilot", BindingFlags.Static | BindingFlags.NonPublic)!;
        return (LocalMediaMetadata)map.Invoke(null, [recognition])!;
    }

    private static async Task WaitAsync(Func<bool> ready)
    {
        var end = Environment.TickCount64 + 10000;
        while (Environment.TickCount64 < end) { if (ready()) return; await Task.Delay(50); }
        throw new AssertionException("自动入库未在10秒内完成");
    }
    private sealed class Fixture : IDisposable
    {
        private readonly string _root;
        private readonly object _coordinator;
        public object Coordinator => _coordinator;
        private readonly Type _type;
        private readonly MoviePilotService _mp;
        public MemorySettings Settings { get; } = new();
        public StubTransport Transport { get; }
        public LocalMediaLibrary Library => (LocalMediaLibrary)_type.GetField("_library", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_coordinator)!;
        public Fixture(Type type, Type dispatcher, string root)
        {
            _type = type;
            _root = Path.Combine(root, "artifacts", "local-coordinator", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            Source("a"); Source("b");
            Settings.Settings.MoviePilot.Enabled = true;
            Settings.Settings.MoviePilot.Url = "https://fixture.invalid:3001";
            Settings.Settings.MoviePilot.Username = "fixture";
            var credentials = new MoviePilotCredentials(PassthroughSecretProtector.Instance);
            credentials.SetPassword(Settings.Settings.MoviePilot, "fixture");
            Transport = new StubTransport().Answer("login/access-token", """{"access_token":"fixture-token"}""")
                .Answer("dashboard/system", """{"version":"v3.0.8"}""");
            const string media = """{"title":"Example","year":"2026","type":"电影","media_source":"themoviedb","media_id":"42","tmdb_id":42}""";
            Transport.Answer("media/recognize", "{\"meta_info\":{},\"media_info\":" + media + "}").Answer("media/42", media);
            _mp = new(new(Transport), credentials, Settings.Settings);
            Assert.True(_mp.RefreshAvailabilityAsync().GetAwaiter().GetResult());
            var proxy = DispatchProxy.Create(dispatcher, typeof(LocalLibraryDispatcherProxy));
            Settings.Settings.LocalMedia.Provider = "moviepilot";
            Settings.Settings.LocalMedia.MetadataDirectory = Path.Combine(_root, "metadata");
            _coordinator = Activator.CreateInstance(type, Settings, PassthroughSecretProtector.Instance, _mp, new AppPaths(_root), proxy)!;
        }
        public string Source(string id) { var path = Path.Combine(_root, "source-" + id); Directory.CreateDirectory(path); return path; }
        public string Output(string id) => Path.Combine(_root, "metadata", "媒体库" + id);
        public LocalMediaLibrarySettings Configuration(string id, bool monitor = false) => new()
        { Id = id, Name = "媒体库" + id, SourceDirectory = Source(id), MonitorEnabled = monitor };
        public Task SaveAsync(LocalMediaLibrarySettings value) => CallAsync("SaveAsync", value, CancellationToken.None);
        public Task CallAsync(string name, params object?[] args) => (Task)_type.GetMethods().Single(method =>
            method.Name == name && method.GetParameters().Length == args.Length
            && method.GetParameters().Zip(args).All(pair => pair.Second is not null && pair.First.ParameterType.IsInstanceOfType(pair.Second)))
            .Invoke(_coordinator, args)!;
        public async Task<LocalMediaLibraryEntry> SeedAsync(LocalMediaLibrarySettings configuration, bool withPoster = false)
        {
            File.WriteAllText(Path.Combine(configuration.SourceDirectory, "anonymous.mkv"), "anonymous video");
            var source = LocalMediaOrganizer.Scan(configuration.SourceDirectory, true, CancellationToken.None).Single();
            var metadata = new LocalMediaMetadata("Example", 2026, LocalMediaType.Movie, "themoviedb", "42")
            { PosterUrl = withPoster ? "https://image.tmdb.org/t/p/w500/fixture-poster.jpg" : "" };
            var plan = LocalMediaOrganizer.Prepare(source, Settings.Settings.LocalMedia.MetadataDirectory, configuration.Name, metadata);
            await Library.ExecuteAsync(configuration.Id, plan, (_, _) => Task.FromException<byte[]>(new IOException("夹具部分失败")), CancellationToken.None);
            return Library.Entries.Single();
        }
        public int Entries(string id) => ((System.Collections.IEnumerable)_type.GetMethod("EntriesFor")!.Invoke(_coordinator, [id])!).Cast<object>().Count();
        public object EntriesFor(string id) => _type.GetMethod("EntriesFor")!.Invoke(_coordinator, [id])!;
        public string Status(string id) => (string)_type.GetMethod("StatusFor")!.Invoke(_coordinator, [id])!;
        public bool IsRunning(string id) => ((System.Collections.IDictionary)_type.GetField("_running", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_coordinator)!).Contains(id);
        public void Dispose()
        {
            CallAsync("StopAsync").GetAwaiter().GetResult();
            ((IDisposable)_coordinator).Dispose();
            _mp.Dispose();
            Directory.Delete(_root, recursive: true);
        }
    }
    internal sealed class MemorySettings : ISettingsService
    {
        public AppSettings Settings { get; } = new();
        public bool Succeed { get; set; } = true;
        public bool Throws { get; set; }
        public bool TrySave() => Throws ? throw new IOException("匿名保存失败") : Succeed;
        public void Save() { }
        public bool HasUnsavedChanges => !Succeed;
        public event EventHandler? SaveStateChanged { add { } remove { } }
        public ServerProfile ResolveServer(string url) => throw new InvalidOperationException();
        public AccountProfile ResolveAccount(ServerProfile server, string username) => throw new InvalidOperationException();
        public void ExportPreferences(string path) => throw new InvalidOperationException();
        public AppSettings ReadBackup(string path) => throw new InvalidOperationException();
    }
}

public class LocalLibraryDispatcherProxy : DispatchProxy
{
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        // No UI is hosted. Notifications are intentionally dropped; direct result reads prove the worker.
        if (method?.Name == "Post") return true;
        return null;
    }
}
