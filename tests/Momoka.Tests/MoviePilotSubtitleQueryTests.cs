using Momoka.Emby;
using Momoka.MoviePilot;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MoviePilotSubtitleQueryTests
{
    public static void Register()
    {
        Test("MP 字幕菜单：四种影视条目可用，断开和无关条目隐藏", () =>
        {
            foreach (var type in new[] { EmbyItemType.Movie, EmbyItemType.Series, EmbyItemType.Season, EmbyItemType.Episode })
            {
                var item = new EmbyItem { Id = "fixture", Name = "示例", Type = type };
                Assert.True(ItemMenu.For(item, true).Any(row => row.Command == ItemCommand.MoviePilotSubtitles));
                Assert.False(ItemMenu.For(item, false).Any(row => row.Command == ItemCommand.MoviePilotSubtitles));
            }
            Assert.False(ItemMenu.For(new EmbyItem { Type = EmbyItemType.Person }, true).Any(row => row.Command == ItemCommand.MoviePilotSubtitles));
        });
        Test("MP 字幕查询：单集只用父剧编号，保留特别篇与集号", () =>
        {
            var episode = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "父剧",
                ParentIndexNumber = 0,
                IndexNumber = 2,
                ProviderIds = new() { ["Tmdb"] = "999" }
            };
            var series = new EmbyItem { Type = EmbyItemType.Series, Name = "父剧", ProviderIds = new() { ["Tmdb"] = "123" } };
            var media = MoviePilotSubtitleQuery.Media(episode, series, "stamp");
            Assert.Equal("123", media!.MediaId);
            Assert.Equal<int?>(0, media.Season);
            Assert.Null(MoviePilotSubtitleQuery.Media(episode, null, "stamp"));
            Assert.Equal("父剧", MoviePilotSubtitleQuery.Title(episode, null));
        });
    }
}
