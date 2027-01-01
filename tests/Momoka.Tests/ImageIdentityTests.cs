using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ImageIdentityTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    public static void Register()
    {
        Case("图片身份：旧版名称与缓存文件跨版本直读，原图、章节与损坏恢复共用同一键", async () =>
        {
            using var fixture = new Fixture();
            await fixture.Select("https://a.invalid/Media", "u");
            var scope = fixture.Session.Capture();
            string[] tags = ["", "a-B", "a/b?g=1&z=2", "中文 🎬", "\u0000\\\"\\r", new string('集', 4096)];
            foreach (var user in new[] { "u", "甲", "U" })
            foreach (var id in new[] { "same", "同名/🎥", "A?b=1&x=2" })
            foreach (var type in new[] { "Primary", "Chapter0", "Thumb" })
            foreach (var tag in tags)
            foreach (var width in new[] { 0, 170, 200, 320, 400 })
            {
                var connection = scope.Connection with { UserId = user };
                var legacy = LegacyKey(connection, id, type, tag, width);
                Assert.Equal(legacy, EmbyImageStore.CacheKey(connection, id, type, tag, width));
            }

            var poster = fixture.LegacyPath(scope, "Primary", "中文 🎬");
            var chapter = fixture.LegacyPath(scope, "Chapter0", "untagged");
            await File.WriteAllTextAsync(poster, "old");
            await File.WriteAllTextAsync(chapter, "chapter");
            Assert.Equal("old", Text(await fixture.Get("中文 🎬")));
            Assert.Equal("chapter", Text(await fixture.Store.GetChapterAsync(scope, "same", 0, null, 320, None)));
            Assert.Equal(0, fixture.Transport.Images.Count);
            var repaired = await fixture.Store.GetDecodedAsync(scope, "same", "Primary", "中文 🎬", 320,
                bytes => Task.FromResult<string?>(Text(bytes) == "old" ? throw new InvalidDataException() : Text(bytes)), None);
            Assert.Equal("a.invalid/u", repaired);
            Assert.Equal(repaired, await File.ReadAllTextAsync(poster));
            Assert.Equal(repaired, Text(await fixture.Get("中文 🎬")));
            Assert.Equal("chapter", await File.ReadAllTextAsync(chapter));
            Assert.Equal(1, fixture.Transport.Images.Count);
        });

        Case("图片身份：不同服务器的相同条目标签不共用磁盘缓存", async () =>
        {
            using var fixture = new Fixture();
            await fixture.Select("https://a.invalid/media", "u");
            Assert.Equal("a.invalid/u", Text(await fixture.Get()));
            await fixture.Select("https://b.invalid/media", "u");
            Assert.Equal("b.invalid/u", Text(await fixture.Get()));
            Assert.Equal(2, fixture.Transport.Images.Count);
        });

        Case("图片身份：同服务器换账号不读上一账号的缓存", async () =>
        {
            using var fixture = new Fixture();
            await fixture.Select("https://a.invalid/media", "a");
            await fixture.Get();
            await fixture.Select("https://a.invalid/media", "b");
            Assert.Equal("a.invalid/b", Text(await fixture.Get()));
            Assert.Equal(2, fixture.Transport.Images.Count);
        });

        Case("图片身份：路径大小写和图片标签标点不会撞缓存键", async () =>
        {
            using var fixture = new Fixture();
            await fixture.Select("https://a.invalid/media", "u");
            await fixture.Get("a-b");
            await fixture.Get("ab");
            await fixture.Select("https://a.invalid/Media", "u");
            await fixture.Get("a-b");
            Assert.Equal(3, fixture.Transport.Images.Count);
        });

        Case("图片身份：同身份恢复令牌仍命中原缓存", async () =>
        {
            using var fixture = new Fixture();
            await fixture.Select("https://a.invalid/media", "u");
            await fixture.Get();
            await fixture.Select("https://A.invalid:443/media/", "u");
            Assert.Equal("a.invalid/u", Text(await fixture.Get()));
            Assert.Equal(1, fixture.Transport.Images.Count);
        });

        Case("图片身份：默认账号切换后两个在线来源各自收到自己的在途图片", async () =>
        {
            using var fixture = new Fixture();
            var entered = Signal();
            var reply = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Transport.ImageReply = request =>
            {
                if (request.RequestUri!.Host != "a.invalid") return Task.FromResult(fixture.Transport.Image(request));
                entered.TrySetResult();
                return reply.Task;
            };
            await fixture.Select("https://a.invalid/media", "u");
            var old = fixture.Get();
            await entered.Task;
            await fixture.Select("https://b.invalid/media", "u");
            var current = fixture.Get();
            reply.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("old-a") });
            Assert.Equal("old-a", Text(await old));
            Assert.Equal("b.invalid/u", Text(await current));
        });

        Case("图片身份：退出来源后停止其重试，不拿其他在线账号重发图片", async () =>
        {
            using var fixture = new Fixture();
            var entered = Signal();
            fixture.Transport.ImageReply = request =>
            {
                entered.TrySetResult();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            };
            await fixture.Select("https://a.invalid/media", "u");
            var server = fixture.Session.Server!;
            var account = fixture.Session.Account!;
            var old = fixture.Get();
            await entered.Task;
            await fixture.Select("https://b.invalid/media", "u");
            fixture.Session.SignOut(server, account);
            var cancelled = false;
            try { await old; } catch (OperationCanceledException) { cancelled = true; }
            Assert.True(cancelled);
            Assert.Equal(1, fixture.Transport.Images.Count, "退出来源后不再重试它的图片");
        });

        Case("图片身份：聚合条目与章节图使用固定来源，不随默认账号改写", async () =>
        {
            using var fixture = new Fixture();
            await fixture.Select("https://a.invalid/media", "a");
            var source = fixture.Session.Capture();
            var item = source.Bind(new EmbyItem { Id = "same", ImageTags = new() { ["Primary"] = "poster" } });
            await fixture.Select("https://b.invalid/media", "b");
            Assert.Equal(source.Key, fixture.Store.CaptureScope(item)!.Key);
            Assert.Equal("a.invalid/a", Text(await fixture.Store.GetAsync(item, "Primary", 320, None)));
            Assert.Equal("a.invalid/a", Text(await fixture.Store.GetChapterAsync(source, "same", 0, null, 320, None)));
            Assert.Equal("b.invalid/b", Text(await fixture.Get()));
        });

        Case("图片身份：退出后聚合条目的缓存也不会通过另一个账号重新读取", async () =>
        {
            using var fixture = new Fixture();
            await fixture.Select("https://a.invalid/media", "a");
            var server = fixture.Session.Server!;
            var account = fixture.Session.Account!;
            var source = fixture.Session.Capture();
            var item = source.Bind(new EmbyItem { Id = "same", ImageTags = new() { ["Primary"] = "poster" } });
            await fixture.Store.GetAsync(item, "Primary", 320, None);
            await fixture.Select("https://b.invalid/media", "b");
            fixture.Session.SignOut(server, account);
            var cancelled = false;
            try { await fixture.Store.GetAsync(item, "Primary", 320, None); }
            catch (OperationCanceledException) { cancelled = true; }
            Assert.True(cancelled);
            Assert.Equal(1, fixture.Transport.Images.Count);
        });

        Case("图片身份：章节图和海报遵循同一身份边界", async () =>
        {
            using var fixture = new Fixture();
            await fixture.Select("https://a.invalid/media", "u");
            await fixture.Store.GetChapterAsync("same", 0, null, 320, None);
            await fixture.Select("https://b.invalid/media", "u");
            Assert.Equal("b.invalid/u", Text(await fixture.Store.GetChapterAsync("same", 0, null, 320, None)));
            Assert.Equal(2, fixture.Transport.Images.Count);
        });
    }

    private static string LegacyKey(EmbyConnection connection, string id, string type, string tag, int width)
    {
        var identity = System.Text.Json.JsonSerializer.Serialize(new[]
        {
            connection.ApiBase.AbsoluteUri, connection.UserId, id, type, tag,
            width.ToString(System.Globalization.CultureInfo.InvariantCulture)
        });
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(identity))) + ".img";
    }

    private static string Text(byte[]? bytes) => bytes is null ? "" : Encoding.UTF8.GetString(bytes);
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Case(string name, Func<Task> run) =>
        Test(name, () => run().WaitAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult());

    private sealed class Fixture : IDisposable
    {
        private readonly FixtureDirectory _temp = new();
        private readonly AppSettings _settings = new();
        public Transport Transport { get; } = new();
        public EmbySession Session { get; }
        public EmbyImageStore Store { get; }

        public Fixture()
        {
            // 这一组问的是多来源图片各自路由，需要两个来源同时在线。
            _settings.AggregateMode = true;
            Session = new EmbySession(_settings, new SettingsStore(new AppPaths(_temp.FullName), PassthroughSecretProtector.Instance),
                new CredentialVault(PassthroughSecretProtector.Instance), DeviceIdentity.Create("image-fixture", "test"), Transport);
            Store = new EmbyImageStore(Session, Path.Combine(_temp.FullName, "images"));
        }

        public async Task Select(string address, string user)
        {
            var account = new AccountProfile
            {
                Username = user,
                UserId = user,
                ProtectedAccessToken = PassthroughSecretProtector.Instance.Protect("synthetic-" + user)
            };
            var server = new ServerProfile { Name = "fixture", Url = address };
            server.Accounts.Add(account);
            _settings.Servers.Add(server);
            Assert.True(await Session.TryRestoreAsync(server, account, None));
        }

        public string LegacyPath(EmbySessionScope scope, string type, string tag) =>
            Path.Combine(_temp.FullName, "images", LegacyKey(scope.Connection, "same", type, tag, 320));

        public Task<byte[]?> Get(string tag = "same") => Store.GetAsync("same", "Primary", tag, 320, None);

        public void Dispose()
        {
            Session.Dispose();
            _temp.Dispose();
        }
    }

    private sealed class Transport : HttpMessageHandler
    {
        public ConcurrentQueue<string> Images { get; } = new();
        public Func<HttpRequestMessage, Task<HttpResponseMessage>>? ImageReply { get; set; }

        public HttpResponseMessage Image(HttpRequestMessage request)
        {
            var user = request.Headers.GetValues("X-Emby-Token").Single().Replace("synthetic-", "", StringComparison.Ordinal);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{request.RequestUri!.Host}/{user}") };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.Contains("/Images/", StringComparison.Ordinal))
            {
                Images.Enqueue(request.RequestUri.AbsoluteUri);
                return ImageReply?.Invoke(request) ?? Task.FromResult(Image(request));
            }
            var body = request.RequestUri.AbsolutePath.EndsWith("/Views", StringComparison.Ordinal)
                ? "{\"Items\":[],\"TotalRecordCount\":0}" : "{\"ServerName\":\"fixture\",\"Version\":\"4.9\"}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
