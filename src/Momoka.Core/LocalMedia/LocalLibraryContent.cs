using Momoka.Configuration;
using Momoka.Metadata;

namespace Momoka.LocalMedia;

/// <summary>库类型约束识别和入库，不修改文件名，也不替缺失的季集号猜默认值。</summary>
// Jellyfin v10.10.7 (aefb9b2): Library/Resolvers/Movies/MovieResolver.cs 按库类型区分 Movie/Episode。
// 本地保留缺季集时停下校正的规则，不采用 TV/EpisodeResolver.cs 推定第一季的行为。
public static class LocalLibraryContent
{
    public static void Validate(LocalMediaLibraryType type)
    {
        if (!Enum.IsDefined(type)) throw new InvalidOperationException("请选择电影、电视剧或混合内容。");
    }

    public static void EnsureMatches(LocalMediaLibraryType type, LocalMediaType mediaType)
    {
        Validate(type);
        if (type == LocalMediaLibraryType.Movies && mediaType != LocalMediaType.Movie)
            throw new InvalidOperationException("电影媒体库只能入库电影，请检查媒体库类型或校正识别。");
        if (type == LocalMediaLibraryType.Series && mediaType != LocalMediaType.Episode)
            throw new InvalidOperationException("电视剧媒体库只能入库剧集，请检查媒体库类型或校正识别。");
    }

    public static ParsedLocalMediaName Parse(string context, LocalMediaLibraryType type)
    {
        Validate(type);
        var parsed = LocalMediaName.Parse(context);
        if (type == LocalMediaLibraryType.Movies && parsed.IsSeries)
            return parsed with { Problem = "电影媒体库中发现季集标记，请检查媒体库类型或手动校正。" };
        if (type != LocalMediaLibraryType.Series) return parsed;
        return parsed with
        {
            IsSeries = true,
            Problem = parsed.Problem.Length > 0 ? parsed.Problem
                : !parsed.Season.HasValue || !parsed.Episode.HasValue ? "电视剧缺少季号或集号，请手动校正。" : ""
        };
    }
}
