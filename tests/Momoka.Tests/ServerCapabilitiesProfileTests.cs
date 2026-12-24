using Momoka.Emby;
using Momoka.Services;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

// 能力视图是多后端 UI 收口的唯一出口：能力位与旧的产品判断必须逐项同值，能力重载与旧参数重载必须同结果。
internal static class ServerCapabilitiesProfileTests
{
    private static readonly MediaServerKind[] Kinds =
    [
        MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex, MediaServerKind.FnMusic
    ];

    internal static void Register()
    {
        Test("能力视图：四后端能力位与产品对照表一致", () =>
        {
            foreach (var kind in Kinds)
            {
                var profile = ServerCapabilitiesProfile.For(kind);
                Assert.Equal(kind, profile.Kind);
                Assert.Equal(kind == MediaServerKind.FnNas, profile.UsesNativeLayout);
                Assert.Equal(kind == MediaServerKind.Jellyfin, profile.UsesListLayout);
                Assert.Equal(kind == MediaServerKind.Plex, profile.UsesSectionCatalog);
                Assert.Equal(kind == MediaServerKind.FnMusic, profile.UsesMusicCatalog);
                Assert.Equal(kind == MediaServerKind.Emby, profile.UsesEmbyMetadataEditor);
                Assert.Equal(kind is MediaServerKind.Emby or MediaServerKind.Jellyfin, profile.SupportsServerPlaylists);
                Assert.Equal(kind is MediaServerKind.Emby or MediaServerKind.Jellyfin, profile.SupportsCollectionMembers);
                Assert.Equal(kind is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.Plex, profile.SupportsBatchSelection);
                Assert.Equal(kind is MediaServerKind.Emby or MediaServerKind.Jellyfin, profile.UsesCompactResumeHeader);
                Assert.Equal(kind is MediaServerKind.Emby or MediaServerKind.Jellyfin, profile.SupportsPersonNavigation);
                Assert.Equal(kind is MediaServerKind.Emby or MediaServerKind.Jellyfin, profile.SupportsSelectionPlayback);
                Assert.Equal(kind is MediaServerKind.Emby or MediaServerKind.Jellyfin, profile.SupportsGenreBrowse);
                Assert.Equal(kind is MediaServerKind.Emby or MediaServerKind.Jellyfin, profile.SupportsMetadataEditing);
                Assert.Equal(kind is MediaServerKind.Emby or MediaServerKind.Jellyfin, profile.SupportsHostSubtitleActions);
                Assert.Equal(kind is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.Plex, profile.SupportsTmdbRecommendations);
                Assert.Equal(kind != MediaServerKind.FnMusic, profile.SupportsQueueSharing);
                Assert.Equal(kind is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.Plex, profile.SupportsRealtimeEvents);
                Assert.Equal(kind is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.FnMusic, profile.SupportsBrowseConditions);
                Assert.Equal(kind == MediaServerKind.FnNas, profile.UsesFixedSortCatalog);
                Assert.Equal(kind == MediaServerKind.Jellyfin, profile.UsesServerSortCatalog);
                Assert.Equal(kind == MediaServerKind.Plex, profile.UsesSectionSortCatalog);
                Assert.Equal(kind == MediaServerKind.Emby, profile.UsesServerAlphaPrefixes);
                Assert.Equal(kind == MediaServerKind.Jellyfin, profile.FiltersAlphaByPrefix);
                Assert.Equal(profile.SupportsBrowseConditions, profile.SupportsAlphabetBar);
                Assert.Equal(kind is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.Plex, profile.SupportsAlphabetJump);
                Assert.Equal(kind == MediaServerKind.Emby, profile.UsesMovieRecommendationShelf);
                Assert.Equal(kind == MediaServerKind.Jellyfin, profile.UsesJellyfinMovieRows);
                Assert.Equal(kind == MediaServerKind.FnNas, profile.SupportsNativeTaskPanel);
                Assert.Equal(kind is MediaServerKind.FnNas or MediaServerKind.Plex, profile.UsesServerUserStateWrites);
                Assert.Equal(kind == MediaServerKind.FnNas, profile.TracksVersionFiles);
                Assert.Equal(kind == MediaServerKind.Plex, profile.UsesGenreRelations);
                Assert.Equal(kind != MediaServerKind.Plex, profile.SupportsMusicFavorites);
                Assert.Equal(kind is MediaServerKind.FnMusic or MediaServerKind.Plex, profile.CollapsesMusicSearchInContainer);
                Assert.Equal(kind == MediaServerKind.Jellyfin, profile.UsesJellyfinWebConsole);
                Assert.Equal(kind is MediaServerKind.Emby or MediaServerKind.Jellyfin or MediaServerKind.FnNas, profile.SupportsServerAdministrationDirectory);
                Assert.Equal(kind == MediaServerKind.Emby, profile.SupportsNotificationsCategory);
                Assert.Equal(kind == MediaServerKind.FnNas, profile.SupportsNativeAccountSettings);
                Assert.Equal(ServerAccess.KindName(kind), profile.ProductName);
            }
        });

        Test("能力视图：连接的能力视图随服务器产品变化", () =>
        {
            foreach (var kind in Kinds)
            {
                var connection = new EmbyConnection(new Uri("https://capability-fixture.invalid/"), "placeholder-only",
                    "user", "anonymous", "anonymous", DeviceIdentity.Create("capability-fixture", "0"))
                {
                    ServerKind = kind
                };
                Assert.Equal(kind, connection.Capabilities.Kind);
                Assert.Equal(ServerCapabilitiesProfile.For(kind), connection.Capabilities);
            }
        });

        Test("能力视图：ItemMenu 能力重载与旧产品参数等价", () =>
        {
            var items = new[]
            {
                EmbyItemType.CollectionFolder, EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Season,
                EmbyItemType.Episode, EmbyItemType.Folder, EmbyItemType.BoxSet, EmbyItemType.Playlist, EmbyItemType.Person
            }.Select(type => new EmbyItem { Id = "item", Type = type, CollectionType = "movies", IsFolder = true }).ToArray();
            var permissions = new[]
            {
                default(ItemMenuPermissions), new ItemMenuPermissions(IsAdministrator: true),
                new ItemMenuPermissions(IsAdministrator: false, CanManageSubtitles: true),
                new ItemMenuPermissions(CanDeleteContent: false)
            };
            foreach (var kind in Kinds)
            {
                var profile = ServerCapabilitiesProfile.For(kind);
                var legacy = (jellyfin: kind == MediaServerKind.Jellyfin, fnNas: kind == MediaServerKind.FnNas, plex: kind == MediaServerKind.Plex);
                foreach (var item in items)
                    foreach (var permission in permissions)
                    {
                        var expected = string.Join("|", ItemMenu.For(item, jellyfin: legacy.jellyfin, fnNas: legacy.fnNas, plex: legacy.plex,
                            permissions: permission).Select(row => $"{row.Command}:{row.Label}"));
                        var actual = string.Join("|", ItemMenu.For(item, profile, permissions: permission)
                            .Select(row => $"{row.Command}:{row.Label}"));
                        Assert.Equal(expected, actual, $"{kind} {item.Type}");
                        foreach (var command in Enum.GetValues<ItemCommand>())
                        {
                            Assert.Equal(ItemMenu.Allows(command, permission, kind, item),
                                ItemMenu.Allows(command, permission, profile, item), $"{kind} {command} {item.Type}");
                            Assert.Equal(ItemMenu.Supports(command, legacy.jellyfin, legacy.fnNas, legacy.plex),
                                ItemMenu.Supports(command, profile), $"{kind} {command}");
                        }
                    }
            }
        });

        Test("能力视图：搜索、推荐、收藏与字母条规则委托给原实现", () =>
        {
            var apiBase = new Uri("https://capability-fixture.invalid/media/");
            var items = new[]
            {
                EmbyItemType.CollectionFolder, EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Episode,
                EmbyItemType.Season, EmbyItemType.BoxSet, EmbyItemType.Playlist
            }.Select(type => new EmbyItem { Id = "item", Type = type, CollectionType = "movies" }).ToArray();
            foreach (var kind in Kinds)
            {
                var profile = ServerCapabilitiesProfile.For(kind);
                Assert.Equal(ItemTrailers.Supports(kind), profile.SupportsTrailers);
                Assert.Equal(EmbyRealtimeProtocol.Supports(kind), profile.SupportsRealtimeEvents);
                Assert.Equal(EmbyServerAddress.ToDisplayString(apiBase, kind), profile.DisplayAddress(apiBase));
                foreach (var category in Enum.GetValues<LibrarySearchCategory>())
                    Assert.Equal(LibrarySearch.SupportsCategory(kind, category), profile.SupportsSearchCategory(category));
                foreach (var collectionType in new[] { "movies", "tvshows", "music", "mixed", null })
                {
                    Assert.True(LibraryBrowse.Sections(collectionType, kind).SequenceEqual(profile.BrowseSections(collectionType)));
                    Assert.True(LibraryRecommended.Rows(collectionType, kind).SequenceEqual(profile.RecommendedRows(collectionType)));
                    Assert.True(LibraryFavorites.Rows(collectionType, kind).SequenceEqual(profile.FavoriteRows(collectionType)));
                    foreach (var section in Enum.GetValues<LibrarySection>())
                    {
                        // Jellyfin 按自己的目录规则；Emby 只关「集」签（4.10.3.0 tv.js enableAlphaPicker=!1），
                        // 其余后端沿用原来的放行（版式判据在页面上另算）。
                        var expected = kind switch
                        {
                            MediaServerKind.Jellyfin => JellyfinLibrary.HasAlphabetPicker(collectionType, section),
                            MediaServerKind.Emby => section != LibrarySection.Episodes,
                            _ => true
                        };
                        Assert.Equal(expected, profile.HasAlphabetPicker(collectionType, section));
                    }
                }
                foreach (var sort in new[] { "Name", "SortName", "SortName,ProductionYear", "DateCreated" })
                    Assert.Equal(kind == MediaServerKind.Jellyfin ? JellyfinLibrary.IsNameSort(sort) : sort == EmbySortBy.Name,
                        profile.IsNameSort(sort));
                foreach (var item in items)
                {
                    Assert.Equal(ItemExtras.CanRead(item, kind), profile.CanReadExtras(item));
                    Assert.Equal(ItemTrailers.HasAny(item, kind), profile.HasTrailers(item));
                }
            }
        });

        Test("能力视图：默认 ProfileFor 从当前产品推导", () =>
        {
            foreach (var kind in Kinds)
            {
                IServerCapabilities capabilities = new FakeCapabilities { ServerKind = kind };
                Assert.Equal(ServerCapabilitiesProfile.For(kind), capabilities.ProfileFor());
            }
        });
    }

    private sealed class FakeCapabilities : IServerCapabilities
    {
        public MediaServerKind ServerKind { get; init; } = MediaServerKind.Emby;
        public Version? ServerVersion => null;
        public bool? IsAdministrator => null;
        public Task ProbeAsync(CancellationToken token = default) => Task.CompletedTask;
    }
}
