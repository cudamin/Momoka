using System.Reflection;
using Momoka.Configuration;
using Momoka.Scrobbling;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ShellProbeServicesTests
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static void Register(Assembly shell, string root)
    {
        var fixtureType = shell.GetType("Momoka.Shell.ShellNavigationProbe+Fixture", throwOnError: true)!;
        Test("外壳匿名夹具注册真实打格子服务，禁用配置检查不触网", () =>
        {
            using var fixture = new Fixture(fixtureType, root);
            var service = fixture.Required<ScrobblingService>();
            Assert.True(ReferenceEquals(service, fixture.Required<ScrobblingService>()), "与设置页共用单例");
            Assert.False(fixture.Settings.Scrobbling.Bangumi.Enabled);
            Assert.False(fixture.Settings.Scrobbling.Douban.Enabled);
            service.CheckConnectionsAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(ScrobblingConnectionState.Unchecked, service.BangumiConnection);
            Assert.Equal(ScrobblingConnectionState.Unchecked, service.DoubanConnection);
        });
        Test("外壳匿名夹具 Bangumi 校验必须走拒绝网络边界", () =>
        {
            using var fixture = new Fixture(fixtureType, root);
            var client = fixture.Required<BangumiClient>();
            var error = Assert.Catch<InvalidOperationException>(() =>
                client.CheckAccessAsync("offline-probe-placeholder", CancellationToken.None).GetAwaiter().GetResult());
            Assert.Contains("离线探针禁止真实网络", error.Message);
        });
        Test("外壳匿名夹具豆瓣会话隔离且解析服务不创建 WebView", () =>
        {
            using var fixture = new Fixture(fixtureType, root);
            var sessionType = shell.GetType("Momoka.Shell.Media.DoubanSession", throwOnError: true)!;
            var session = fixture.Services.GetService(sessionType);
            Assert.NotNull(session);
            Assert.True(ReferenceEquals(session, fixture.Services.GetService(typeof(IDoubanScrobblingClient))));
            Assert.Null(sessionType.GetField("_environment", Members)!.GetValue(session));
            Assert.Null(sessionType.GetField("_host", Members)!.GetValue(session));
        });
        Test("聚合设置开窗容器复用匿名夹具的打格子服务和会话", () =>
        {
            var source = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "ShellNavigationProbe.SettingsOpening.cs"));
            Assert.Contains(".AddSingleton(fixture.Services.GetRequiredService<Momoka.Scrobbling.ScrobblingService>())", source);
            Assert.Contains(".AddSingleton(fixture.Services.GetRequiredService<Media.DoubanSession>())", source);
        });
    }

    private sealed class Fixture : IDisposable
    {
        private readonly IDisposable _fixture;
        public IServiceProvider Services { get; }
        public AppSettings Settings { get; }

        public Fixture(Type type, string root)
        {
            var path = Path.Combine(root, "artifacts", "release-0.4.2", "shell-probe-services-fixture", Guid.NewGuid().ToString("N"));
            _fixture = (IDisposable)Activator.CreateInstance(type, Members, null,
                [path, null, null], null)!;
            Services = (IServiceProvider)type.GetProperty("Services")!.GetValue(_fixture)!;
            Settings = (AppSettings)type.GetProperty("Settings")!.GetValue(_fixture)!;
        }

        public T Required<T>() where T : class => Services.GetService(typeof(T)) as T
            ?? throw new AssertionException("外壳匿名夹具缺少服务 " + typeof(T).Name);

        public void Dispose() => _fixture.Dispose();
    }
}
