using System.Reflection;
using Momoka.Configuration;
using Momoka.Emby;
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
        Test("库根和文件夹只使用本夹具的服务，重入不继承上次滚动位置或来源", () =>
        {
            var runtime = ShellRuntime.Current;
            using var fixture = new Fixture(fixtureType, root);
            var movies = runtime.Invoke(fixture.Instance, "LibraryRoot", "电影", "movies-id", "movies")!;
            var mixed = runtime.Invoke(fixture.Instance, "LibraryRoot", "混合库", "mixed-id")!;
            var folder = runtime.Invoke(fixture.Instance, "LibraryFolder", "目录", "folder-id")!;
            foreach (var request in new[] { movies, mixed, folder })
            {
                Assert.True(ReferenceEquals(fixture.Services, runtime.Get<IServiceProvider>(request, "Services")));
                Assert.Null(runtime.Get<object?>(request, "Source"));
            }
            Assert.Equal("电影", runtime.Get<string>(movies, "Title"));
            Assert.Equal("movies", runtime.Get<string>(movies, "CollectionType"));
            Assert.Null(runtime.Get<string?>(movies, "ParentType"));
            Assert.Null(runtime.Get<string?>(mixed, "CollectionType"));
            Assert.Null(runtime.Get<string?>(mixed, "ParentType"));
            Assert.Null(runtime.Get<string?>(folder, "CollectionType"));
            Assert.Equal(EmbyItemType.Folder, runtime.Get<string>(folder, "ParentType"));
            Assert.Equal("folder-id", runtime.Get<string>(folder, "ParentId"));
            runtime.Set(folder, "ScrollOffset", 125d);
            var again = runtime.Invoke(fixture.Instance, "LibraryFolder", "目录", "folder-id")!;
            Assert.Equal(0d, runtime.Get<double>(again, "ScrollOffset"));
        });
        Test("默认匿名身份就绪后交给调用方，恢复失败时释放会话和服务并保留原错", () =>
        {
            var runtime = ShellRuntime.Current;
            Task Select(Fixture fixture) => (Task)runtime.Invoke(fixture.Instance, "SelectDefaultAsync")!;
            using var ready = new Fixture(fixtureType, root);
            var task = Select(ready);
            task.GetAwaiter().GetResult();
            Assert.True(ReferenceEquals(ready.Instance, runtime.Get<object>(task, "Result")));
            var session = ready.Required<EmbySession>();
            Assert.Equal("a.invalid", session.Sources.Single().Connection.ApiBase.Host);
            Assert.Equal("user", session.Account!.UserId);
            Assert.True(ReferenceEquals(session.Server, ready.Settings.Servers.Single()));

            using var failed = new Fixture(fixtureType, root);
            var other = failed.Required<EmbySession>();
            var failure = new InvalidOperationException("匿名传输中断");
            runtime.Set(runtime.Get<object>(failed.Instance, "Transport"), "Reply",
                (Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>)((_, _) => throw failure));
            var error = Assert.Catch<InvalidOperationException>(() => Select(failed).GetAwaiter().GetResult());
            Assert.True(ReferenceEquals(failure, error));
            Assert.Throws<ObjectDisposedException>(() => other.Capture());
            Assert.Throws<ObjectDisposedException>(() => failed.Required<EmbySession>());
            Assert.True(session.IsSignedIn);
        });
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
        Test("侧栏订阅读失败不会放行等待中的列表，恢复后使用当前快照", () =>
        {
            var runtime = ShellRuntime.Current;
            var serverType = fixtureType.DeclaringType!.GetNestedType("SubscriptionProbeServer", BindingFlags.NonPublic)!;
            using var server = (HttpMessageHandler)Activator.CreateInstance(serverType, nonPublic: true)!;
            using var fixture = new Fixture(fixtureType, root, server);
            var configure = fixtureType.DeclaringType.GetMethod("ConfigureMoviePilot", BindingFlags.NonPublic | BindingFlags.Static)!;
            var service = (MoviePilotService)configure.Invoke(null, [fixture.Instance])!;
            Task<IReadOnlyList<MoviePilotSubscription>> Read() => service.SubscriptionsAsync(CancellationToken.None);
            var gate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            runtime.Set(server, "PendingList", gate);
            var first = Read();
            Assert.False(first.IsCompleted);
            Assert.Equal(1, runtime.Get<int>(server, "SubscriptionReads"));
            runtime.Set(server, "FailSubscriptionRead", true);
            var error = Assert.Catch<MoviePilotException>(() => Read().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, error.Status);
            Assert.False(first.IsCompleted);
            runtime.Set(server, "PendingList", null);
            runtime.Set(server, "FailSubscriptionRead", false);
            var recovered = Read().GetAwaiter().GetResult();
            Assert.Equal(3, recovered.Count(item => !item.IsSeries));
            Assert.Equal(2, recovered.Count(item => item.IsSeries));
            gate.SetResult(new HttpResponseMessage { Content = new StringContent("[]") });
            Assert.Equal(0, first.GetAwaiter().GetResult().Count);
            Assert.Equal(3, runtime.Get<int>(server, "SubscriptionReads"));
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
