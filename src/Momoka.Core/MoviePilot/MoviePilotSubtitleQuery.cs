using Momoka.Emby;

namespace Momoka.MoviePilot;

/// <summary>字幕身份来自电影/整剧，季/集的提供者编号不能冒充整剧编号。</summary>
public static class MoviePilotSubtitleQuery
{
    public static MoviePilotMedia? Media(EmbyItem item, EmbyItem? series, string connectionStamp)
    {
        if (!MoviePilotVersionQuery.Supports(item)) return null;
        var owner = item.Type is EmbyItemType.Season or EmbyItemType.Episode ? series : item;
        if (owner is null || owner.Type != (item.Type == EmbyItemType.Movie ? EmbyItemType.Movie : EmbyItemType.Series)) return null;
        foreach (var (provider, source) in new[] { ("Tmdb", "themoviedb"), ("Douban", "douban"), ("Imdb", "imdb"), ("Tvdb", "tvdb") })
        {
            var id = owner.ProviderIds.FirstOrDefault(pair => pair.Key.Equals(provider, StringComparison.OrdinalIgnoreCase)).Value;
            if (string.IsNullOrWhiteSpace(id)) continue;
            var media = new MoviePilotMedia
            {
                Title = owner.Name,
                Year = owner.ProductionYear,
                MediaSource = source,
                MediaId = id,
                Type = Type(item),
                ConnectionStamp = connectionStamp,
                Season = Season(item)
            };
            if (MoviePilotLibraryPlayback.Provider(media) is not null) return media;
        }
        return null;
    }

    internal static string Type(EmbyItem item) => item.Type == EmbyItemType.Movie
        ? MoviePilotTransferRequest.TypeMovie : MoviePilotTransferRequest.TypeSeries;

    internal static int? Season(EmbyItem item) => item.Type switch
    {
        EmbyItemType.Season => item.IndexNumber,
        EmbyItemType.Episode => item.ParentIndexNumber,
        _ => null
    };

    public static string Title(EmbyItem item, EmbyItem? series) =>
        item.Type is EmbyItemType.Season or EmbyItemType.Episode
            ? (!string.IsNullOrWhiteSpace(series?.Name) ? series.Name : item.SeriesName ?? "").Trim() : item.Name.Trim();
}
