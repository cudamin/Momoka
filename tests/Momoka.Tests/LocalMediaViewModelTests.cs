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
            Assert.True(url.EndsWith("title=Example.2026.mkv", StringComparison.Ordinal));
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
            Assert.Equal(fixture.Source, fixture.Get<string>(fixture.Row, "VideoPath"));
            Assert.Equal("anonymous fixture video bytes", File.ReadAllText(fixture.Source));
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
        public bool TrySave() => true;
        public bool HasUnsavedChanges => false;
        public event EventHandler? SaveStateChanged { add { } remove { } }
        public ServerProfile ResolveServer(string url) => throw new InvalidOperationException();
        public AccountProfile ResolveAccount(ServerProfile server, string username) => throw new InvalidOperationException();
        public void ExportPreferences(string path) => throw new InvalidOperationException();
        public AppSettings ReadBackup(string path) => throw new InvalidOperationException();
    }
}
