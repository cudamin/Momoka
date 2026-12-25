using Momoka.Emby;

namespace Momoka.MoviePilot;

public sealed record MoviePilotPlaybackTarget(EmbyItem Item, EmbyItem? Parent, IReadOnlyList<EmbyItem> Episodes);

/// <summary>在当前 Emby/Jellyfin 身份下查找；核对主身份与类型，默认组按季集、非默认组按唯一路径定位，不直接信任外服 itemid。</summary>
public static class MoviePilotLibraryPlayback
{
    public static string? Provider(MoviePilotMedia media)
    {
        var provider = media.MediaSource?.ToLowerInvariant() switch
        { "themoviedb" => "Tmdb", "douban" => "Douban", "imdb" => "Imdb", "tvdb" => "Tvdb", _ => null };
        var id = media.MediaId ?? "";
        return provider is null || id.Length == 0 || (provider == "Imdb"
            ? !id.StartsWith("tt", StringComparison.Ordinal) || id.Length < 3 || !id[2..].All(char.IsAsciiDigit)
            : !id.All(char.IsAsciiDigit)) ? null : provider;
    }

    public static bool MatchesMedia(MoviePilotSubscription subscription, EmbyItem item) =>
        item.Type == (subscription.IsSeries ? EmbyItemType.Series : EmbyItemType.Movie)
        && Provider(subscription.Media) is { } provider
        && item.ProviderIds.Any(pair => pair.Key.Equals(provider, StringComparison.OrdinalIgnoreCase)
            && pair.Value == subscription.Media.MediaId);

    public static bool MatchesEpisode(MoviePilotSubscription subscription, MoviePilotSubscriptionEpisode episode, EmbyItem item) =>
        episode.InLibrary && (!string.IsNullOrWhiteSpace(item.Path) || item.MediaSources.Count > 0) && (subscription.IsSeries
            ? item.Type == EmbyItemType.Episode && subscription.Media.Season is { } season && item.ParentIndexNumber == season
                && item.IndexNumber is { } start && start <= episode.Number && (item.IndexNumberEnd ?? start) >= episode.Number
            : episode.Number == 0 && item.Type == EmbyItemType.Movie);

    public static bool MatchesPath(MoviePilotSubscriptionEpisode episode, EmbyItem item) =>
        episode.LibraryEntries.Any(file => SamePath(file.Path, item.Path)
            || item.MediaSources.Any(source => SamePath(file.Path, source.Path)));

    private static bool SamePath(string left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        // Unix 路径区分大小写；Windows 驱动器/UNC 路径不区分。这里只比较，不访问或启动路径。
        var windows = left.Contains('\\') || left.Length > 1 && left[1] == ':';
        return string.Equals(left.Replace('\\', '/'), right.Replace('\\', '/'), windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    public static async Task<IReadOnlyDictionary<int, MoviePilotPlaybackTarget>> FindAsync(EmbyClient client,
        MoviePilotSubscription subscription, MoviePilotSubscriptionFiles files, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new Dictionary<int, MoviePilotPlaybackTarget>();
        var serverType = client.Connection.ServerKind switch
        {
            MediaServerKind.Emby => "emby",
            MediaServerKind.Jellyfin => "jellyfin",
            _ => null
        };
        if (serverType is null || files.LibraryCount == 0) return result;
        var grouped = subscription.IsSeries && !string.IsNullOrWhiteSpace(subscription.EpisodeGroup);
        var candidates = new List<MoviePilotPlaybackTarget>();
        if (Provider(subscription.Media) is { } provider)
        {
            var matches = await client.FindByProviderAsync(provider, subscription.Media.MediaId!, subscription.IsSeries, cancellationToken).ConfigureAwait(false);
            foreach (var media in matches.Items.Where(item => MatchesMedia(subscription, item)))
            {
                if (!subscription.IsSeries) { candidates.Add(new(media, null, [])); continue; }
                var episodes = await client.GetEpisodesAsync(media.Id, null, cancellationToken, EmbyFields.Detail).ConfigureAwait(false);
                // 组内季号不是 Emby 原始季号；非默认组保留全剧候选及各自的原始季上下文。
                foreach (var group in episodes.Where(item => item.Type == EmbyItemType.Episode
                    && (grouped || item.ParentIndexNumber == subscription.Media.Season)).GroupBy(item => item.ParentIndexNumber))
                {
                    // 先按全部候选核对身份，不能因某个版本不可播就把另一版本误当成唯一候选。
                    // 同季连播队列只保留当前账号可播的条目。
                    var season = group.Where(ItemExtras.IsPlayable).ToArray();
                    candidates.AddRange(group.Select(item => new MoviePilotPlaybackTarget(item, media, season)));
                }
            }
        }

        foreach (var episode in files.Episodes.Where(episode => episode.InLibrary))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (grouped)
            {
                // 非默认组只信已核主身份下的唯一路径，不能猜组内数字或借外服 itemid 绕过主媒体核对。
                var groupedPaths = candidates.Where(candidate => MatchesPath(episode, candidate.Item)).ToArray();
                if (groupedPaths.Length == 1 && ItemExtras.IsPlayable(groupedPaths[0].Item)) result[episode.Number] = groupedPaths[0];
                continue;
            }
            var matches = candidates.Where(candidate => MatchesEpisode(subscription, episode, candidate.Item)).ToArray();
            var paths = matches.Where(candidate => MatchesPath(episode, candidate.Item)).ToArray();
            var matched = paths.Length == 1 ? paths[0] : matches.Length == 1 ? matches[0] : null;
            if (matched is not null)
            {
                if (ItemExtras.IsPlayable(matched.Item)) result[episode.Number] = matched;
                continue;
            }

            // 只在当前账号查询同类服务器的编号。MoviePilot 可把编号和实际路径分列在同一集的不同记录中。
            foreach (var file in episode.LibraryEntries.Where(file => file.ServerType.Equals(serverType, StringComparison.OrdinalIgnoreCase)
                && file.ItemId.Length > 0 && file.ItemId.All(character => char.IsAsciiLetterOrDigit(character) || character == '-')))
            {
                try
                {
                    var item = await client.GetItemAsync(file.ItemId, cancellationToken).ConfigureAwait(false);
                    if (ItemExtras.IsPlayable(item) && MatchesEpisode(subscription, episode, item) && MatchesPath(episode, item))
                    {
                        result[episode.Number] = new(item, null, []);
                        break;
                    }
                }
                catch (EmbyApiException error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound) { }
            }
        }
        return result;
    }
}
