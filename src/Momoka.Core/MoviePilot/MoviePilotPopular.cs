using System.Globalization;

namespace Momoka.MoviePilot;

/// <summary>
/// 热门订阅的筛选参数，逐项对齐网页端 <c>SubscribePopularView.vue</c>（MoviePilot-Frontend 1da0317）的
/// <c>filterParams</c>：默认按热度（count）、全部风格、评分下限 0。风格是 TMDB 编号（电影与电视剧各一套），
/// 空串表示「全部」。
/// <para>
/// 网页端还会在评分为 10 时不发 <c>max_rating</c>、订阅数门槛只在不大于 1 时省略；客户端不暴露后两项，
/// 所以这里只拼实际会变的三项。
/// </para>
/// </summary>
public sealed record MoviePilotPopularFilter
{
    public const string SortTime = "time";
    public const string SortCount = "count";
    public const string SortRating = "rating";

    /// <summary>网页端默认 <c>count</c>（热度）。未知值回落到它，不把空排序发给服务器。</summary>
    public string SortType { get; init; } = SortCount;

    /// <summary>TMDB 风格编号；空串是「全部」。</summary>
    public string GenreId { get; init; } = "";

    /// <summary>评分下限，0–10；0 不发送。</summary>
    public int MinRating { get; init; }

    public static string NormalizeSort(string? sort) => sort switch
    {
        SortTime => SortTime,
        SortRating => SortRating,
        _ => SortCount
    };

    /// <summary>把筛选拼成 <c>subscribe/popular</c> 的查询串（不含方法名）。</summary>
    internal string Query(string type, int page, int count)
    {
        var query = "stype=" + Uri.EscapeDataString(type)
            + "&page=" + Math.Max(1, page).ToString(CultureInfo.InvariantCulture)
            + "&count=" + Math.Clamp(count, 1, 100).ToString(CultureInfo.InvariantCulture)
            + "&sort_type=" + NormalizeSort(SortType);
        if (GenreId.Trim() is { Length: > 0 } genre) query += "&genre_id=" + Uri.EscapeDataString(genre.Trim());
        if (Math.Clamp(MinRating, 0, 10) is > 0 and var rating)
            query += "&min_rating=" + rating.ToString(CultureInfo.InvariantCulture);
        return query;
    }
}

/// <summary>TMDB 风格的一颗筛选项。编号来自网页端 <c>tmdb.genreType</c>，标签是它的中文名。</summary>
public sealed record MoviePilotPopularGenre(string Id, string Label);

/// <summary>
/// 热门订阅的风格表。网页端 <c>SubscribePopularView.vue</c> 直接用 TMDB 编号查本地化名称；
/// 客户端没有那套语言包，按「电影／电视剧」各带一份中文表，顺序与网页端一致。
/// </summary>
public static class MoviePilotPopularGenres
{
    public static IReadOnlyList<MoviePilotPopularGenre> For(string type)
        => type == MoviePilotTransferRequest.TypeSeries ? Series : Movies;

    private static readonly MoviePilotPopularGenre[] Movies =
    [
        new("28", "动作"), new("12", "冒险"), new("16", "动画"), new("35", "喜剧"), new("80", "犯罪"),
        new("99", "纪录"), new("18", "剧情"), new("10751", "家庭"), new("14", "奇幻"), new("36", "历史"),
        new("27", "恐怖"), new("10402", "音乐"), new("9648", "悬疑"), new("10749", "爱情"), new("878", "科幻"),
        new("10770", "电视电影"), new("53", "惊悚"), new("10752", "战争"), new("37", "西部")
    ];

    private static readonly MoviePilotPopularGenre[] Series =
    [
        new("10759", "动作冒险"), new("16", "动画"), new("35", "喜剧"), new("80", "犯罪"), new("99", "纪录"),
        new("18", "剧情"), new("10751", "家庭"), new("10762", "儿童"), new("9648", "悬疑"), new("10763", "新闻"),
        new("10764", "真人秀"), new("10765", "科幻奇幻"), new("10766", "肥皂剧"), new("10767", "脱口秀"),
        new("10768", "战争政治"), new("37", "西部")
    ];
}
