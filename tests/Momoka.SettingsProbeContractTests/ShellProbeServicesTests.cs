using System.Reflection;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Scrobbling;
using Momoka.Services;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ShellProbeServicesTests
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static void Register(Assembly shell, string root)
    {
        var fixtureType = shell.GetType("Momoka.Shell.ShellNavigationProbe+Fixture", throwOnError: true)!;
        Test("离线 MoviePilot 只配置不发请求，连接失败后复用当前夹具的服务恢复", () =>
        {
            var probe = fixtureType.DeclaringType!;
            var serverType = probe.GetNestedType("SearchProbeServer", BindingFlags.NonPublic)!;
            using var server = (HttpMessageHandler)Activator.CreateInstance(serverType, nonPublic: true)!;
            using var fixture = new Fixture(fixtureType, root, server);
            var paths = (List<string>)serverType.GetProperty("Paths", Members)!.GetValue(server)!;
            var offline = serverType.GetProperty("Offline", Members)!;
            var service = fixture.Required<MoviePilotService>();
            object Invoke(string name) => (probe.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new AssertionException("缺少离线入口 " + name)).Invoke(null, [fixture.Instance])!;
            MoviePilotService Connect() => ((Task<MoviePilotService>)Invoke("ConnectMoviePilotAsync")).GetAwaiter().GetResult();

            Assert.True(ReferenceEquals(service, Invoke("ConfigureMoviePilot")));
            Assert.True(service.Enabled && !service.Available && paths.Count == 0);
            offline.SetValue(server, true);
            Assert.Contains("假 MoviePilot 连接失败", Assert.Catch<InvalidOperationException>(() => Connect()).Message);
            Assert.True(!service.Available && paths.Count > 0);
            paths.Clear();
            offline.SetValue(server, false);
            Assert.True(ReferenceEquals(service, Connect()) && service.Available);
            Assert.Equal(1, paths.Count(path => path.EndsWith("/login/access-token", StringComparison.Ordinal)));
            Assert.Equal(1, paths.Count(path => path.EndsWith("/dashboard/system", StringComparison.Ordinal)));
        });
        Test("设置探针共享初始化保留当前夹具的启动项、缓存与空字体目录，拒绝写入后可恢复", () =>
        {
            using var fixture = new Fixture(fixtureType, root);
            using var client = new MoviePilotClient(new RejectHttp());
            var runtime = ShellRuntime.Current;
            var vm = runtime.New("SettingsViewModel");
            using var lifetime = (IDisposable)vm;
            var paths = new AppPaths(Path.Combine(fixture.Required<AppPaths>().Root, "settings"));
            paths.EnsureCreated();
            var attach = fixtureType.DeclaringType!.GetMethod("AttachProbeSettings", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new AssertionException("缺少设置探针初始化入口");
            attach.Invoke(null, [vm, fixture.Instance, client, paths]);
            object? Field(string name) => vm.GetType().GetField(name, Members)!.GetValue(vm);
            Assert.True(ReferenceEquals(paths, Field("_paths")));
            Assert.True(Field("_clearHeroCache") is null, "普通设置探针不接管背景缓存");
            foreach (var (field, property) in new[] { ("_settings", "SettingsService"), ("_images", "Images"),
                ("_launcher", "Launcher"), ("_startup", "Startup"), ("_capabilities", "Capabilities") })
                Assert.True(ReferenceEquals(fixtureType.GetProperty(property)!.GetValue(fixture.Instance), Field(field)), field);
            var scan = (Task<FontCatalogue>)typeof(FontLibrary).GetField("_scan", Members)!.GetValue(Field("_fonts"))!;
            Assert.True(scan.IsCompletedSuccessfully && ReferenceEquals(FontCatalogue.Empty, scan.Result));
            var startup = Field("_startup")!;
            runtime.Set(startup, "Refuse", true);
            Assert.False((bool)runtime.Invoke(startup, "Apply", true)!);
            Assert.False(runtime.Get<bool>(startup, "IsEnabled"));
            runtime.Set(startup, "Refuse", false);
            Assert.True((bool)runtime.Invoke(startup, "Apply", true)!);
            Assert.True(runtime.Get<bool>(startup, "IsEnabled"));
        });
        Test("外壳匿名夹具注册真实打格子服务，禁用配置检查不触网", () =>
        {
            using var fixture = new Fixture(fixtureType, root);
            var service = fixture.Required<ScrobblingService>();
            Assert.True(ReferenceEquals(service, fixture.Required<ScrobblingService>()), "与设置页共用单例");
            Assert.False(fixture.Settings.Scrobbling.Bangumi.Enabled);
            service.CheckConnectionsAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(ScrobblingConnectionState.Unchecked, service.BangumiConnection);
        });
        Test("外壳匿名夹具 Bangumi 校验必须走拒绝网络边界", () =>
        {
            using var fixture = new Fixture(fixtureType, root);
            var client = fixture.Required<BangumiClient>();
            var error = Assert.Catch<InvalidOperationException>(() =>
                client.CheckAccessAsync("offline-probe-placeholder", CancellationToken.None).GetAwaiter().GetResult());
            Assert.Contains("离线探针禁止真实网络", error.Message);
        });
        Test("聚合设置开窗容器复用匿名夹具的打格子服务", () =>
        {
            var source = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "ShellNavigationProbe.SettingsOpening.cs"));
            Assert.Contains(".AddSingleton(fixture.Services.GetRequiredService<Momoka.Scrobbling.ScrobblingService>())", source);
        });
    }

    private sealed class Fixture : IDisposable
    {
        private readonly IDisposable _fixture;
        public object Instance => _fixture;
        public IServiceProvider Services { get; }
        public AppSettings Settings { get; }

        public Fixture(Type type, string root, HttpMessageHandler? moviePilot = null)
        {
            var path = Path.Combine(root, "artifacts", "release-0.4.2", "shell-probe-services-fixture", Guid.NewGuid().ToString("N"));
            _fixture = (IDisposable)Activator.CreateInstance(type, Members, null,
                [path, moviePilot, null], null)!;
            Services = (IServiceProvider)type.GetProperty("Services")!.GetValue(_fixture)!;
            Settings = (AppSettings)type.GetProperty("Settings")!.GetValue(_fixture)!;
        }

        public T Required<T>() where T : class => Services.GetService(typeof(T)) as T
            ?? throw new AssertionException("外壳匿名夹具缺少服务 " + typeof(T).Name);

        public void Dispose() => _fixture.Dispose();
    }
}
