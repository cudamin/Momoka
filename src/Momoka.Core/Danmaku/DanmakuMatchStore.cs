using System.Globalization;
using System.Text;
using System.Text.Json;
using Momoka.Emby;
using Momoka.Infrastructure;

namespace Momoka.Danmaku;

/// <summary>手动选择并成功加载过的弹幕库；下次播放同一媒体时优先复用它。</summary>
public sealed record DanmakuManualMatch(
    string MediaKey,
    DanmakuSource Source,
    string SourceIdentity,
    DandanPlayEpisode Episode,
    DateTimeOffset SavedAt);

/// <summary>
/// 媒体条目的稳定键。单集用剧 id + 季 + 集，换文件或换版本后仍能对上；
/// 电影优先 TMDB 编号，同一部片的不同条目共用一条已保存匹配。
/// </summary>
public static class DanmakuMatchKey
{
    public static string For(EmbyItem item)
    {
        var server = item.Source?.Key ?? "";
        if (item.Type == EmbyItemType.Movie)
        {
            var tmdb = DandanPlayMatching.MovieTmdb(item, allowTitleTag: false);
            return $"{server}|movie|{(tmdb is { } id ? "tmdb:" + id.Id : "id:" + item.Id)}";
        }
        if (item.Type == EmbyItemType.Episode)
        {
            var series = string.IsNullOrWhiteSpace(item.SeriesId) ? "item:" + item.Id : "series:" + item.SeriesId;
            var season = item.ParentIndexNumber?.ToString(CultureInfo.InvariantCulture) ?? "";
            var episode = item.IndexNumber?.ToString(CultureInfo.InvariantCulture) ?? "";
            return $"{server}|episode|{series}|s{season}e{episode}";
        }
        return $"{server}|item|{item.Type}|{item.Id}";
    }
}

/// <summary>
/// 手动弹幕匹配的本机缓存。文件在 <c>cache/danmaku/manual-matches.json</c>，
/// 删掉只会触发重新匹配，不影响设置、账号或弹幕库本身。
/// </summary>
public sealed class DanmakuMatchStore
{
    public const int MaximumEntries = 512;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _path;
    private readonly object _gate = new();

    public DanmakuMatchStore(string path) => _path = Path.GetFullPath(path);

    public string FilePath => _path;

    /// <summary>来源身份：官方固定，自部署地址含反向代理前缀；旧令牌或非法地址没有身份。</summary>
    public static string? SourceIdentity(DanmakuSource source, string? danmuApiBaseUrl) => source switch
    {
        DanmakuSource.DandanPlay => "dandanplay",
        DanmakuSource.DanmuApi => DanmuApiEndpoint.TryCreate(danmuApiBaseUrl, out var baseUri, out _)
            ? baseUri.AbsoluteUri : null,
        _ => null,
    };

    public DanmakuManualMatch? Find(string mediaKey) => Find(mediaKey, source: null, sourceIdentity: null);

    public DanmakuManualMatch? Find(string mediaKey, DanmakuSource source, string sourceIdentity) =>
        Find(mediaKey, (DanmakuSource?)source, (string?)sourceIdentity);

    private DanmakuManualMatch? Find(string mediaKey, DanmakuSource? source, string? sourceIdentity)
    {
        if (string.IsNullOrWhiteSpace(mediaKey)) return null;
        lock (_gate)
        {
            return ReadLocked()
                .Where(match => string.Equals(match.MediaKey, mediaKey, StringComparison.Ordinal)
                    && (source is null || match.Source == source)
                    && (sourceIdentity is null || string.Equals(match.SourceIdentity, sourceIdentity, StringComparison.Ordinal)))
                .OrderByDescending(match => match.SavedAt)
                .FirstOrDefault();
        }
    }

    public void Save(DanmakuManualMatch match)
    {
        if (string.IsNullOrWhiteSpace(match.MediaKey) || string.IsNullOrWhiteSpace(match.SourceIdentity)) return;
        lock (_gate)
        {
            try
            {
                var matches = ReadLocked();
                matches.RemoveAll(existing => string.Equals(existing.MediaKey, match.MediaKey, StringComparison.Ordinal));
                matches.Add(match);
                if (matches.Count > MaximumEntries)
                    matches = [.. matches.OrderByDescending(item => item.SavedAt).Take(MaximumEntries)];
                WriteLocked(matches);
            }
            catch (Exception)
            {
                // 缓存写失败不能影响正在播放的弹幕；下次手动选择会再写一次。
            }
        }
    }

    public bool Remove(string mediaKey)
    {
        if (string.IsNullOrWhiteSpace(mediaKey)) return false;
        lock (_gate)
        {
            try
            {
                var matches = ReadLocked();
                if (matches.RemoveAll(match => string.Equals(match.MediaKey, mediaKey, StringComparison.Ordinal)) == 0)
                    return false;
                WriteLocked(matches);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    private List<DanmakuManualMatch> ReadLocked()
    {
        try
        {
            if (!File.Exists(_path)) return [];
            var json = File.ReadAllText(_path, Encoding.UTF8);
            var document = JsonSerializer.Deserialize<StoreDocument>(json, JsonOptions);
            if (document is not { Version: 1, Matches: { } entries }) return [];
            var result = new List<DanmakuManualMatch>(entries.Count);
            foreach (var entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry.MediaKey) || string.IsNullOrWhiteSpace(entry.SourceIdentity)
                    || entry.EpisodeId <= 0 || !Enum.TryParse<DanmakuSource>(entry.Source, out var source)
                    || !Enum.IsDefined(source)
                    || !TrySavedAt(entry.SavedAtUnixMilliseconds, out var savedAt))
                    continue;
                result.Add(new(entry.MediaKey, source, entry.SourceIdentity,
                    new(entry.EpisodeId, entry.AnimeTitle ?? "", entry.EpisodeTitle ?? "",
                        entry.AnimeId, entry.Season, entry.AirDate), savedAt));
            }
            return result;
        }
        catch (Exception)
        {
            // 损坏或被外部改写的缓存按空处理；下一次保存会重写成完整文件。
            return [];
        }
    }

    private void WriteLocked(IReadOnlyList<DanmakuManualMatch> matches)
    {
        // 首次手动匹配可能早于弹幕客户端写缓存；目录不存在时先建，不能把记录静默丢掉。
        if (Path.GetDirectoryName(_path) is { Length: > 0 } directory) Directory.CreateDirectory(directory);
        var document = new StoreDocument
        {
            Version = 1,
            Matches = [.. matches.Select(match => new StoreEntry
            {
                MediaKey = match.MediaKey,
                Source = match.Source.ToString(),
                SourceIdentity = match.SourceIdentity,
                EpisodeId = match.Episode.EpisodeId,
                AnimeTitle = match.Episode.AnimeTitle,
                EpisodeTitle = match.Episode.EpisodeTitle,
                AnimeId = match.Episode.AnimeId,
                Season = match.Episode.Season,
                AirDate = match.Episode.AirDate,
                SavedAtUnixMilliseconds = match.SavedAt.ToUnixTimeMilliseconds(),
            })],
        };
        AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(document, JsonOptions), new UTF8Encoding(false));
    }

    private static bool TrySavedAt(long milliseconds, out DateTimeOffset value)
    {
        try
        {
            value = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            value = default;
            return false;
        }
    }

    private sealed class StoreDocument
    {
        public int Version { get; set; } = 1;
        public List<StoreEntry> Matches { get; set; } = [];
    }

    private sealed class StoreEntry
    {
        public string MediaKey { get; set; } = "";
        public string Source { get; set; } = "";
        public string SourceIdentity { get; set; } = "";
        public long EpisodeId { get; set; }
        public string AnimeTitle { get; set; } = "";
        public string EpisodeTitle { get; set; } = "";
        public long AnimeId { get; set; }
        public int? Season { get; set; }
        public string? AirDate { get; set; }
        public long SavedAtUnixMilliseconds { get; set; }
    }
}
