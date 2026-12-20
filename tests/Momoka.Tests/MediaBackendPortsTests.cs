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
    }

    private static EmbyConnection Connection(MediaServerKind kind, DeviceIdentity device) =>
        new(new Uri("https://media.example.invalid/"), "token-fixture", "user-fixture", "fixture", "fixture", device)
        {
            ServerKind = kind
        };
}
