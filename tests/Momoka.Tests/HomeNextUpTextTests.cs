using Momoka.Configuration;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class HomeNextUpTextTests
{
    internal static void Register()
    {
        Test("首页接下来看（Jellyfin）：剧名在上，第二行保留 S季:E集 与集名", () =>
        {
            var episode = Episode("Blade.Runner", "Blade Runner 2099", 1, 1);

            Assert.Equal("Blade Runner 2099", HomeNextUpText.Title(episode, MediaServerKind.Jellyfin));
            Assert.Equal("S01:E01 - Blade.Runner", HomeNextUpText.Subtitle(episode, MediaServerKind.Jellyfin));
            // 只改「接下来看」的排布；库墙等卡片仍保留原有的 CardSubtitle（2026-11-28 起集号带冒号）。
            Assert.Equal("S01:E01  ·  Blade Runner 2099", episode.CardSubtitle);
        });

        Test("首页接下来看（Jellyfin）：缺剧名时标题交回集名，第二行仍写编号和集名", () =>
        {
            var episode = Episode("Blade.Runner", "  ", 1, 1);

            Assert.Null(HomeNextUpText.Title(episode, MediaServerKind.Jellyfin));
            Assert.Equal("S01:E01 - Blade.Runner", HomeNextUpText.Subtitle(episode, MediaServerKind.Jellyfin));
        });

        Test("首页接下来看（Jellyfin）：缺季集编号时不编 S0:0，第二行回到集名", () =>
        {
            var episode = Episode("父亲", "死亡笔记", null, null);

            Assert.Equal("死亡笔记", HomeNextUpText.Title(episode, MediaServerKind.Jellyfin));
            Assert.Equal("父亲", HomeNextUpText.Subtitle(episode, MediaServerKind.Jellyfin));
        });

        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.FnMusic, MediaServerKind.Plex })
            Test($"首页接下来看：非 Jellyfin 不接管文案 [{kind}]", () =>
            {
                var episode = Episode("Blade.Runner", "Blade Runner 2099", 1, 1);

                Assert.Null(HomeNextUpText.Title(episode, kind));
                Assert.Null(HomeNextUpText.Subtitle(episode, kind));
            });

        foreach (var type in new[] { EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Season })
            Test($"首页接下来看：非单集不接管文案 [{type}]", () =>
            {
                var item = new EmbyItem { Id = "fixture", Name = "原标题", Type = type };

                Assert.Null(HomeNextUpText.Title(item, MediaServerKind.Jellyfin));
                Assert.Null(HomeNextUpText.Subtitle(item, MediaServerKind.Jellyfin));
            });
    }

    private static EmbyItem Episode(string name, string? series, int? season, int? episode) => new()
    {
        Id = "fixture",
        Name = name,
        SeriesName = series,
        Type = EmbyItemType.Episode,
        ParentIndexNumber = season,
        IndexNumber = episode
    };
}
