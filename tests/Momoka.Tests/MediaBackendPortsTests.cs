using System.Net;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Media;
using Momoka.Plex;
using Momoka.Services;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MediaBackendPortsTests
{
    internal static void Register()
    {
        Test("多后端端口：组合根注册默认提供者，Emby/Jellyfin 走自身协议，其余三后端返回完整端口", () =>
        {
            Assert.True(MediaBackends.Provider is DefaultMediaBackendProvider);
            var device = DeviceIdentity.Create("fixture-device", "1.0");
            using var http = new EmbyHttp();
            foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin })
            {
                Assert.Null(MediaBackends.Provider.Authentication(kind, http, device));
                Assert.Null(MediaBackends.Provider.Session(kind, http, Connection(kind, device)));
            }
            foreach (var kind in new[] { MediaServerKind.FnNas, MediaServerKind.FnMusic, MediaServerKind.Plex })
            {
                Assert.NotNull(MediaBackends.Provider.Authentication(kind, http, device));
                var session = MediaBackends.Provider.Session(kind, http, Connection(kind, device));
                Assert.NotNull(session);
                Assert.NotNull(session!.Browse);
                Assert.NotNull(session.Detail);
                Assert.NotNull(session.Playback);
                Assert.NotNull(session.Management);
            }
        });

        Test("多后端端口：后端协议异常经共享基类翻译为 Emby 异常类型", () =>
        {
            MediaBackendException fnNasExpired = new FnNasApiException("fixture fnnas", statusCode: HttpStatusCode.Unauthorized);
            MediaBackendException fnNasFailed = new FnNasApiException("fixture fnnas failed", statusCode: HttpStatusCode.BadGateway);
            MediaBackendException plexExpired = new PlexApiException("fixture plex", HttpStatusCode.Unauthorized);
            MediaBackendException plexFailed = new PlexApiException("fixture plex failed", HttpStatusCode.NotFound);

            Assert.True(fnNasExpired.Translate() is EmbyTokenExpiredException);
            var fnNasError = fnNasFailed.Translate();
            Assert.Equal(typeof(EmbyApiException), fnNasError.GetType());
            Assert.Equal(HttpStatusCode.BadGateway, fnNasError.StatusCode);
            Assert.True(plexExpired.Translate() is EmbyTokenExpiredException);
            var plexError = plexFailed.Translate();
            Assert.Equal(typeof(EmbyApiException), plexError.GetType());
            Assert.Equal(HttpStatusCode.NotFound, plexError.StatusCode);
        });

        Test("多后端端口：EmbyServerAddress 对三后端的规范化与各自的 Media 地址规则一致", () =>
        {
            foreach (var kind in new[] { MediaServerKind.FnNas, MediaServerKind.FnMusic, MediaServerKind.Plex })
            {
                Assert.True(EmbyServerAddress.TryNormalize("media.example.invalid", out var viaEmby, out var error, kind), error);
                Uri direct = kind switch
                {
                    MediaServerKind.FnNas => FnNasEndpoint.Normalize("media.example.invalid"),
                    MediaServerKind.FnMusic => MusicServerEndpoint.Normalize("media.example.invalid"),
                    _ => PlexEndpoint.Normalize("media.example.invalid")
                };
                Assert.Equal(direct, viaEmby);
            }
        });

        Test("多后端端口：主页最新类型的飞牛规则只有一份实现", () =>
        {
            foreach (var collectionType in new[] { "movies", "tvshows", "mixed", "homevideos", "music", null })
                Assert.True(HomeLatest.LibraryTypesFor(collectionType).SequenceEqual(FnNasLibraryQuery.Types(collectionType)));
            Assert.True(FnNasLibraryQuery.Types("homevideos").SequenceEqual([EmbyItemType.Folder, EmbyItemType.Video]));
            Assert.True(FnNasLibraryQuery.Types("movies").SequenceEqual(
                [EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Folder, EmbyItemType.Video]));
            Assert.True(FnNasLibraryQuery.Types("music").Count == 0);
        });

        Test("多后端端口：Plex 目录入口拒绝其他后端，缺少注册时不绕过会话直连", () =>
        {
            var previous = MediaBackends.Provider;
            var device = DeviceIdentity.Create("fixture-device", "1.0");
            var transport = new StubTransport();
            using var http = new EmbyHttp(transport);
            try
            {
                MediaBackends.Reset(null);
                var other = new EmbyClient(http, Connection(MediaServerKind.FnNas, device));
                Assert.Throws<NotSupportedException>(() => other.GetPlexLibraryCatalogAsync("1", default));
                Assert.Throws<NotSupportedException>(() => other.GetPlexLibraryFilterOptionsAsync("1", "1", "genre", new(), default));
                Assert.Throws<NotSupportedException>(() => other.GetPlexLibraryFirstCharactersAsync("1", new(), default));
                Assert.Throws<NotSupportedException>(() => other.GetPlexUserDataAsync("10", default));
                var plex = new EmbyClient(http, Connection(MediaServerKind.Plex, device));
                Assert.Throws<InvalidOperationException>(() => plex.GetPlexLibraryCatalogAsync("1", default).GetAwaiter().GetResult());
                Assert.Equal(0, transport.Total);
            }
            finally { MediaBackends.Reset(previous); }
        });

        Test("多后端端口：EmbyClient 并发首次解析后端会话只构造一次", () =>
        {
            var previous = MediaBackends.Provider;
            var device = DeviceIdentity.Create("fixture-device", "1.0");
            using var http = new EmbyHttp();
            var client = new EmbyClient(http, Connection(MediaServerKind.FnNas, device));
            var count = 0;
            using var ready = new ManualResetEventSlim(false);
            var counting = new CountingBackendProvider(previous, () =>
            {
                Interlocked.Increment(ref count);
                Thread.Sleep(20);
            });
            MediaBackends.Reset(counting);
            try
            {
                const int workers = 8;
                var tasks = Enumerable.Range(0, workers).Select(_ => Task.Run(() =>
                {
                    ready.Wait();
                    return client.BackendSession;
                })).ToArray();
                ready.Set();
                var sessions = Task.WhenAll(tasks).GetAwaiter().GetResult();
                Assert.Equal(1, Volatile.Read(ref count));
                Assert.NotNull(sessions[0]);
                foreach (var session in sessions)
                    Assert.True(ReferenceEquals(sessions[0], session));
            }
            finally
            {
                MediaBackends.Reset(previous);
            }
        });
    }

    private sealed class CountingBackendProvider(IMediaBackendProvider inner, Action onSession) : IMediaBackendProvider
    {
        public IMediaBackendAuthentication? Authentication(MediaServerKind kind, EmbyHttp http, DeviceIdentity device) =>
            inner.Authentication(kind, http, device);

        public IMediaBackendSession? Session(MediaServerKind kind, EmbyHttp http, EmbyConnection connection)
        {
            onSession();
            return inner.Session(kind, http, connection);
        }
    }

    private static EmbyConnection Connection(MediaServerKind kind, DeviceIdentity device) =>
        new(new Uri("https://media.example.invalid/"), "token-fixture", "user-fixture", "fixture", "fixture", device)
        {
            ServerKind = kind
        };
}
