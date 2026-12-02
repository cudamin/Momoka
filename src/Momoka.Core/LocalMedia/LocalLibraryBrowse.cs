using System.Globalization;
using System.Text;

namespace Momoka.LocalMedia;

public enum LocalLibraryCategory { All, Movies, Series, Favorites }

/// <summary>本地作品墙的只读分类规则；命中一集时保留整部作品，由调用方负责原来的作品聚合。</summary>
public static class LocalLibraryBrowse
{
    /// <summary>从当前库全部已入库条目取题材，不能用筛选后的结果缩窄可选题材。</summary>
    public static IReadOnlyList<string> Genres(IEnumerable<LocalMediaLibraryEntry> entries) => entries
        .Where(entry => entry.IsInLibrary)
        .SelectMany(entry => entry.Metadata.Genres ?? [])
        .Where(genre => !string.IsNullOrWhiteSpace(genre))
        .Select(genre => genre.Trim())
        .Where(genre => GenreKey(genre).Length > 0)
        .DistinctBy(GenreKey, StringComparer.OrdinalIgnoreCase)
        .Order(StringComparer.CurrentCulture)
        .ToArray();

    /// <summary>从当前库全部已入库条目取制片发行商，不能用筛选后的结果缩窄可选项。</summary>
    public static IReadOnlyList<string> Studios(IEnumerable<LocalMediaLibraryEntry> entries) => entries
        .Where(entry => entry.IsInLibrary)
        .SelectMany(entry => entry.Metadata.Studios ?? [])
        .Where(studio => !string.IsNullOrWhiteSpace(studio))
        .Select(studio => studio.Trim())
        .Where(studio => GenreKey(studio).Length > 0)
        .DistinctBy(GenreKey, StringComparer.OrdinalIgnoreCase)
        .Order(StringComparer.CurrentCulture)
        .ToArray();

    /// <summary>媒体类型／收藏与题材取交集；空题材表示全部，未知分类不能扩大结果。</summary>
    public static bool Matches(IReadOnlyList<LocalMediaLibraryEntry> entries, LocalLibraryCategory category, string? genre)
    {
        var first = entries.FirstOrDefault(entry => entry.IsInLibrary);
        if (first is null) return false;
        var matchesCategory = category switch
        {
            LocalLibraryCategory.All => true,
            LocalLibraryCategory.Movies => first.Metadata.MediaType == LocalMediaType.Movie,
            LocalLibraryCategory.Series => first.Metadata.MediaType == LocalMediaType.Episode,
            LocalLibraryCategory.Favorites => entries.Any(entry => entry.IsInLibrary && entry.Favorite),
            _ => false
        };
        if (!matchesCategory) return false;
        if (string.IsNullOrWhiteSpace(genre)) return true;
        var key = GenreKey(genre);
        if (key.Length == 0) return false;
        return entries.Where(entry => entry.IsInLibrary).SelectMany(entry => entry.Metadata.Genres ?? [])
            .Any(value => string.Equals(GenreKey(value), key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>比较两个非空题材身份；供候选名称变化时保留同一项和原选择。</summary>
    public static bool SameGenre(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        var key = GenreKey(left);
        return key.Length > 0 && string.Equals(key, GenreKey(right), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>比较两个非空制片发行商身份；供候选名称变化时保留同一项和原选择。</summary>
    public static bool SameStudio(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        var key = GenreKey(left);
        return key.Length > 0 && string.Equals(key, GenreKey(right), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>作品任一已入库条目关联指定制片发行商即命中；空制片商不扩大结果。</summary>
    public static bool MatchesStudio(IReadOnlyList<LocalMediaLibraryEntry> entries, LocalLibraryCategory category, string? studio)
    {
        if (category is not (LocalLibraryCategory.All or LocalLibraryCategory.Series)) return false;
        if (string.IsNullOrWhiteSpace(studio)) return false;
        var key = GenreKey(studio);
        if (key.Length == 0) return false;
        return entries.Where(entry => entry.IsInLibrary).SelectMany(entry => entry.Metadata.Studios ?? [])
            .Any(value => string.Equals(GenreKey(value), key, StringComparison.OrdinalIgnoreCase));
    }

    public static bool MatchesStudio(IReadOnlyList<LocalMediaLibraryEntry> entries, string? studio) =>
        MatchesStudio(entries, LocalLibraryCategory.All, studio);

    // Jellyfin server v10.10.7 aefb9b2cffca3ccb7a95d89af0d9fb2040de6ed3:
    // Jellyfin.Api/Controllers/FilterController.cs GetQueryFiltersLegacy +
    // MediaBrowser.Controller/Library/NameExtensions.cs DistinctNames:
    // 题材来自父库条目，按去变音后的名称忽略大小写去重。
    // 本地不新增其 Diacritics 包，只折叠 Unicode 规范分解的变音符号；
    // ø 等需要专用映射表的字母不折叠。额外 Trim 兼容本机索引的首尾空白。
    private static string GenreKey(string? value)
    {
        var key = new StringBuilder();
        // EnumerateRunes 把损坏的代理项变成 ReplacementChar；先丢弃再 Normalize，
        // 避免一条旧索引里的坏文本使整个库无法分类。
        foreach (var rune in (value ?? "").Trim().EnumerateRunes())
        {
            if (rune != Rune.ReplacementChar) key.Append(rune);
        }
        var normalized = key.ToString().Normalize(NormalizationForm.FormD);
        key.Clear();
        foreach (var rune in normalized.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) != UnicodeCategory.NonSpacingMark) key.Append(rune);
        }
        return key.ToString();
    }
}
