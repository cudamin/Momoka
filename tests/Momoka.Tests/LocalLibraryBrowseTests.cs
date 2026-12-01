using Momoka.LocalMedia;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class LocalLibraryBrowseTests
{
    public static void Register()
    {
        Test("本地库分类：全部、电影与剧集按作品类型区分", () =>
        {
            var movie = Entry("movie", LocalMediaType.Movie);
            var episode = Entry("episode", LocalMediaType.Episode);
            Assert.True(LocalLibraryBrowse.Matches([movie], LocalLibraryCategory.All, null));
            Assert.True(LocalLibraryBrowse.Matches([episode], LocalLibraryCategory.All, ""));
            Assert.True(LocalLibraryBrowse.Matches([movie], LocalLibraryCategory.Movies, null));
            Assert.False(LocalLibraryBrowse.Matches([episode], LocalLibraryCategory.Movies, null));
            Assert.True(LocalLibraryBrowse.Matches([episode], LocalLibraryCategory.Series, null));
            Assert.False(LocalLibraryBrowse.Matches([movie], LocalLibraryCategory.Series, null));
        });
        Test("本地库分类：收藏与题材任意一集命中便保留整部作品", () =>
        {
            var episodes = new[]
            {
                Entry("one", LocalMediaType.Episode, ["剧情"]),
                Entry("two", LocalMediaType.Episode, ["动画"]) with { Favorite = true }
            };
            Assert.True(LocalLibraryBrowse.Matches(episodes, LocalLibraryCategory.Series, "动画"));
            Assert.True(LocalLibraryBrowse.Matches(episodes, LocalLibraryCategory.Favorites, "剧情"));
            Assert.Equal(2, episodes.Length, "命中条件不能裁掉同作品的其他单集");
            Assert.False(episodes[0].Favorite, "分类不能把单集收藏改成整组收藏");
        });
        Test("本地库分类：类型或收藏与题材取交集", () =>
        {
            var movie = Entry("movie", LocalMediaType.Movie, ["动作"]) with { Favorite = true };
            Assert.True(LocalLibraryBrowse.Matches([movie], LocalLibraryCategory.Favorites, "动作"));
            Assert.False(LocalLibraryBrowse.Matches([movie], LocalLibraryCategory.Favorites, "动画"));
            Assert.False(LocalLibraryBrowse.Matches([movie], LocalLibraryCategory.Series, "动作"));
            Assert.False(LocalLibraryBrowse.Matches([movie with { Favorite = false }], LocalLibraryCategory.Favorites, "动作"));
        });
        Test("本地库题材：整个库去空白、首尾空格、大小写与规范变音重复并排序", () =>
        {
            var entries = new[]
            {
                Entry("one", LocalMediaType.Movie, [" 动作 ", "", "  ", "Café", "Drama"]),
                Entry("two", LocalMediaType.Episode, ["动作", "cafe\u0301", "DRAMA", "动画"])
            };
            var genres = LocalLibraryBrowse.Genres(entries);
            var expected = new[] { "动作", "Café", "Drama", "动画" }.Order(StringComparer.CurrentCulture);
            Assert.True(expected.SequenceEqual(genres));
            Assert.True(LocalLibraryBrowse.Matches(entries, LocalLibraryCategory.All, " CAFE "));
            Assert.True(LocalLibraryBrowse.Matches(entries, LocalLibraryCategory.All, "drama"));
            Assert.True(LocalLibraryBrowse.Matches(entries, LocalLibraryCategory.All, "  "));
        });
        Test("本地库题材：本地折叠不把专用字母映射成其他字母", () =>
        {
            var entries = new[] { Entry("one", LocalMediaType.Movie, ["Søng", "Song"]) };
            Assert.Equal(2, LocalLibraryBrowse.Genres(entries).Count);
            Assert.False(LocalLibraryBrowse.Matches([entries[0] with { Metadata = entries[0].Metadata with { Genres = ["Søng"] } }],
                LocalLibraryCategory.All, "Song"));
        });
        Test("本地库题材：坏Unicode与缺失名称不会中断整库分类", () =>
        {
            var entries = new[] { Entry("one", LocalMediaType.Movie, ["动作\uD800", "Café", null!]) };
            Assert.Equal(2, LocalLibraryBrowse.Genres(entries).Count);
            Assert.True(LocalLibraryBrowse.Matches(entries, LocalLibraryCategory.All, "动作"));
            Assert.True(LocalLibraryBrowse.Matches(entries, LocalLibraryCategory.All, "CAFE"));
        });
        Test("本地库题材：旧索引显式空数组按无题材处理", () =>
        {
            var missing = Entry("missing", LocalMediaType.Movie) with
            {
                Metadata = Entry("missing", LocalMediaType.Movie).Metadata with { Genres = null! }
            };
            var entries = new[] { missing, Entry("one", LocalMediaType.Movie, ["动作"]) };
            Assert.True(LocalLibraryBrowse.Genres(entries).SequenceEqual(["动作"]));
            Assert.True(LocalLibraryBrowse.Matches([missing], LocalLibraryCategory.All, null));
            Assert.False(LocalLibraryBrowse.Matches([missing], LocalLibraryCategory.All, "动作"));
        });
        Test("本地库题材：同一身份跨大小写、首尾空格和变音名称变化仍相同", () =>
        {
            Assert.True(LocalLibraryBrowse.SameGenre("Drama", " DRAMA "));
            Assert.True(LocalLibraryBrowse.SameGenre("Café", "CAFE\u0301"));
            Assert.False(LocalLibraryBrowse.SameGenre("Søng", "Song"));
            Assert.False(LocalLibraryBrowse.SameGenre("动作", "动画"));
            Assert.False(LocalLibraryBrowse.SameGenre(null, null));
            Assert.False(LocalLibraryBrowse.SameGenre("", "  "));
            Assert.False(LocalLibraryBrowse.SameGenre("\uD800", "\uFFFD"));
        });
        Test("本地库题材：规范化为空的坏名称不列为选项也不命中无题材作品", () =>
        {
            var entry = Entry("one", LocalMediaType.Movie, ["\uD800", "\uFFFD", "\u0301", null!, "", "动作"]);
            Assert.True(LocalLibraryBrowse.Genres([entry]).SequenceEqual(["动作"]));
            foreach (var invalid in new[] { "\uD800", "\uFFFD", "\u0301" })
                Assert.False(LocalLibraryBrowse.Matches([entry], LocalLibraryCategory.All, invalid));
        });
        Test("本地库分类：未入库条目不贡献题材、收藏或类型", () =>
        {
            var pending = Entry("pending", LocalMediaType.Movie, ["待识别题材"]) with { IsInLibrary = false, Favorite = true };
            var admitted = Entry("admitted", LocalMediaType.Episode, ["剧情"]);
            Assert.True(LocalLibraryBrowse.Genres([pending, admitted]).SequenceEqual(["剧情"]));
            Assert.False(LocalLibraryBrowse.Matches([pending], LocalLibraryCategory.All, null));
            Assert.False(LocalLibraryBrowse.Matches([pending, admitted], LocalLibraryCategory.Favorites, null));
            Assert.False(LocalLibraryBrowse.Matches([pending, admitted], LocalLibraryCategory.All, "待识别题材"));
            Assert.True(LocalLibraryBrowse.Matches([pending, admitted], LocalLibraryCategory.Series, null));
        });
        Test("本地库分类：空输入与未知分类不产生结果", () =>
        {
            Assert.Equal(0, LocalLibraryBrowse.Genres([]).Count);
            foreach (var category in Enum.GetValues<LocalLibraryCategory>())
                Assert.False(LocalLibraryBrowse.Matches([], category, null));
            Assert.False(LocalLibraryBrowse.Matches([Entry("one", LocalMediaType.Movie)], (LocalLibraryCategory)99, null));
        });
        Test("本地库分类：浏览不重写元数据数组、条目或观看状态", () =>
        {
            var genres = new[] { " 动作 ", "动作" };
            var entry = Entry("one", LocalMediaType.Movie, genres) with { Watched = true };
            var entries = new[] { entry };
            LocalLibraryBrowse.Genres(entries);
            LocalLibraryBrowse.Matches(entries, LocalLibraryCategory.Movies, "动作");
            Assert.True(ReferenceEquals(entry, entries[0]) && ReferenceEquals(genres, entry.Metadata.Genres));
            Assert.True(entry.Watched && !entry.Favorite && entry.IsInLibrary);
            Assert.True(genres.SequenceEqual([" 动作 ", "动作"]));
        });
        Test("本地库制片发行商：从整个库去空白、大小写与规范变音重复并排序", () =>
        {
            var first = Entry("one", LocalMediaType.Movie) with
            { Metadata = Entry("one", LocalMediaType.Movie).Metadata with { Studios = [" Studio A ", "", "Café Films", "Studio B"] } };
            var second = Entry("two", LocalMediaType.Episode) with
            { Metadata = Entry("two", LocalMediaType.Episode).Metadata with { Studios = ["studio a", "cafe\u0301 films", "Studio C"] } };
            var entries = new[] { first, second };
            var studios = LocalLibraryBrowse.Studios(entries);
            var expected = new[] { "Café Films", "Studio A", "Studio B", "Studio C" }.Order(StringComparer.CurrentCulture);
            Assert.True(expected.SequenceEqual(studios));
            Assert.True(LocalLibraryBrowse.MatchesStudio([first], "studio a"));
            Assert.True(LocalLibraryBrowse.MatchesStudio([second], "CAFÉ FILMS"));
            Assert.False(LocalLibraryBrowse.MatchesStudio([second], "Studio B"));
        });
        Test("本地库制片发行商：坏名称、空条件与未入库条目不产生候选或命中", () =>
        {
            var pending = Entry("pending", LocalMediaType.Movie) with
            { IsInLibrary = false, Metadata = Entry("pending", LocalMediaType.Movie).Metadata with { Studios = ["待入库"] } };
            var malformed = Entry("bad", LocalMediaType.Movie) with
            { Metadata = Entry("bad", LocalMediaType.Movie).Metadata with { Studios = ["\uD800", "\uFFFD", "\u0301", null!, "  "] } };
            Assert.Equal(0, LocalLibraryBrowse.Studios([pending, malformed]).Count);
            Assert.False(LocalLibraryBrowse.MatchesStudio([pending], "待入库"));
            Assert.False(LocalLibraryBrowse.MatchesStudio([malformed], "\uD800"));
            Assert.False(LocalLibraryBrowse.MatchesStudio([malformed], "  "));
            Assert.True(LocalLibraryBrowse.SameStudio("Studio A", " studio a "));
            Assert.True(LocalLibraryBrowse.SameStudio("Café Films", "CAFE\u0301 FILMS"));
            Assert.False(LocalLibraryBrowse.SameStudio("Søng", "Song"));
            Assert.False(LocalLibraryBrowse.SameStudio(null, null));
        });
        Test("本地库制片发行商：剧中任一已入库集命中且不修改元数据", () =>
        {
            var studios = new[] { "Studio A" };
            var first = Entry("episode-1", LocalMediaType.Episode);
            var second = Entry("episode-2", LocalMediaType.Episode) with
            { Metadata = Entry("episode-2", LocalMediaType.Episode).Metadata with { Studios = studios } };
            Assert.True(LocalLibraryBrowse.MatchesStudio([first, second], "studio a"));
            Assert.False(LocalLibraryBrowse.MatchesStudio([first, second with { IsInLibrary = false }], "studio a"));
            Assert.True(ReferenceEquals(studios, second.Metadata.Studios));
            Assert.True(first.IsInLibrary && second.IsInLibrary);
        });
    }

    private static LocalMediaLibraryEntry Entry(string id, LocalMediaType type, string[]? genres = null) => new(
        id, "library", new(id + ".mkv", 1, DateTime.UnixEpoch), id + ".mkv",
        new("作品", 2026, type, "themoviedb", "100") { Genres = genres ?? [] },
        [], DateTimeOffset.UnixEpoch, true, true);
}
