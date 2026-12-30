using System.Net;
using System.Security.Cryptography;
using Momoka.Configuration;
using Momoka.Infrastructure;

namespace Momoka.Danmaku;

/// <summary>
/// 弹弹play 开放弹幕网络 v2。固定官方来源、签名鉴权、限长读取与两小时缓存；不访问媒体服务器或视频字节。
/// comment 接口的 302 只允许官方 HTTPS 子域，跨来源不传任何鉴权头。
/// <para>
/// 应用凭据只有一个来源：Momoka 内置端点。2026-10-27 起不再支持用户自己的 AppId／AppSecret，所以这里
/// 没有「自定义凭据」的分支，<see cref="IDandanPlayCredentialSource"/> 只是给离线夹具留的替换点。
/// </para>
/// </summary>
public sealed partial class DandanPlayClient : IDisposable, IAsyncDisposable
{
    public const string ApiOrigin = "https://api.dandanplay.net";
    public const string WebsiteUrl = "https://www.dandanplay.com";
    public const int MaximumResponseBytes = 32 * 1024 * 1024;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(2);
    private readonly AppSettings _settings;
    private readonly IDandanPlayCredentialSource? _credentials;
    private readonly string _cacheDirectory;
    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _clock;
    private readonly SemaphoreSlim _requests = new(1, 1);
    private readonly object _lifetimeGate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private TaskCompletionSource? _idle;
    private Task? _disposeTask;
    private int _activeRequests;
    private bool _closing;

    public DandanPlayClient(AppSettings settings, string cacheDirectory,
        HttpMessageHandler? handler = null, Func<DateTimeOffset>? clock = null,
        IDandanPlayCredentialSource? credentials = null)
    {
        _settings = settings;
        _credentials = credentials;
        _cacheDirectory = cacheDirectory;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false,
        })
        { Timeout = Timeout.InfiniteTimeSpan };
    }

    public Task<DandanPlaySearchResult> SearchAsync(string title, string? episode,
        CancellationToken cancellationToken = default) =>
        SearchAsync(title, episode, DanmakuSource.DandanPlay, cancellationToken);

    public Task<DandanPlaySearchResult> SearchAsync(string title, string? episode, DanmakuSource source,
        CancellationToken cancellationToken = default) =>
        SearchAsync(title, episode, season: null, airDate: null, source, cancellationToken);

    /// <summary>
    /// danmu_api 可按季筛选并返回作品首播日期：先取剧集列表，再用 /search/anime 的元数据按 animeId 合并。
    /// 官方来源没有季筛选参数，季与首播日期只用于自部署来源。
    /// </summary>
    public async Task<DandanPlaySearchResult> SearchAsync(string title, string? episode,
        int? season, DanmakuAirDate? airDate, DanmakuSource source, CancellationToken cancellationToken = default)
    {
        title = title.Trim();
        if (title.Length is < 2 or > 120) throw new DandanPlayException("请输入 2～120 个字符的作品名称。");
        using var operation = BeginOperation(cancellationToken);
        cancellationToken = operation.Token;
        if (source != DanmakuSource.DanmuApi)
            return await SearchCoreAsync(title, episode, source, tmdb: null, cancellationToken).ConfigureAwait(false);
        return await SearchDanmuApiAsync(title, episode, season, airDate, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 按 TMDB 编号搜索关联剧集。编号已经确认作品，不混入标题搜索；只在官方弹弹play 来源使用，
    /// 本地化译名与弹弹play 作品名对不上时这条通道仍能识别。
    /// </summary>
    public async Task<DandanPlaySearchResult> SearchByTmdbAsync(DandanPlayTmdbId tmdb, string? episode,
        CancellationToken cancellationToken = default)
    {
        if (tmdb.Id <= 0) throw new DandanPlayException("TMDB 编号无效。");
        using var operation = BeginOperation(cancellationToken);
        return await SearchCoreAsync("", episode, DanmakuSource.DandanPlay, tmdb, operation.Token).ConfigureAwait(false);
    }

    private async Task<DandanPlaySearchResult> SearchCoreAsync(string title, string? episode, DanmakuSource source,
        DandanPlayTmdbId? tmdb, CancellationToken cancellationToken)
    {
        if (episode is { Length: > 0 } && (episode.Length > 6 || !episode.All(char.IsAsciiDigit)
            || !int.TryParse(episode, out var episodeNumber) || episodeNumber <= 0))
            throw new DandanPlayException("集数必须是正整数，留空可搜索全部剧集。");
        var parameters = new List<string>(4);
        if (title.Length > 0) parameters.Add("anime=" + Uri.EscapeDataString(title));
        if (tmdb is { } identity)
        {
            parameters.Add("tmdbId=" + identity.Id.ToString(CultureInfo.InvariantCulture));
            parameters.Add("tmdbIdType=" + identity.Type.ToString(CultureInfo.InvariantCulture));
        }
        parameters.Add("v2=true");
        if (!string.IsNullOrEmpty(episode)) parameters.Add("episode=" + Uri.EscapeDataString(episode));
        var path = "/api/v2/search/episodes?" + string.Join('&', parameters);
        using var document = await GetAsync(path, comments: false, source, cancellationToken).ConfigureAwait(false);
        var result = new List<DandanPlayEpisode>();
        if (!document.RootElement.TryGetProperty("animes", out var animes) || animes.ValueKind != JsonValueKind.Array)
            throw new DandanPlayException($"{DanmakuSourceRules.SourceName(source)} 返回了无法识别的搜索结果。");
        var hasMore = document.RootElement.TryGetProperty("hasMore", out var more) && more.ValueKind == JsonValueKind.True;
        var ids = new HashSet<long>();
        foreach (var anime in animes.EnumerateArray())
        {
            var animeTitle = Text(anime, "animeTitle");
            if (animeTitle.Length == 0 || !anime.TryGetProperty("episodes", out var episodes) || episodes.ValueKind != JsonValueKind.Array) continue;
            var animeId = anime.TryGetProperty("animeId", out var animeIdElement)
                && animeIdElement.ValueKind == JsonValueKind.Number && animeIdElement.TryGetInt64(out var animeIdValue)
                && animeIdValue > 0 ? animeIdValue : 0;
            foreach (var entry in episodes.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("episodeId", out var id)
                    || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var number) || number <= 0 || !ids.Add(number)) continue;
                if (result.Count == 1000) return new(result, true);
                result.Add(new(number, animeTitle, Text(entry, "episodeTitle"), AnimeId: animeId));
            }
        }
        return new(result, hasMore);
    }

    private async Task<DandanPlaySearchResult> SearchDanmuApiAsync(string title, string? episode,
        int? season, DanmakuAirDate? airDate, CancellationToken cancellationToken)
    {
        if (season is < 0 or > 99)
            throw new DandanPlayException("季数必须是 0～99 的整数，留空可搜索全部季。");
        if (airDate is { IsValid: false })
            throw new DandanPlayException("首播日期必须是 1900～2100 年的有效日期。");

        var episodes = await SearchCoreAsync(title, episode, DanmakuSource.DanmuApi, tmdb: null, cancellationToken)
            .ConfigureAwait(false);
        if (int.TryParse(episode, NumberStyles.None, CultureInfo.InvariantCulture, out var requestedEpisode)
            && requestedEpisode > 0)
        {
            episodes = await ResolveDanmuApiEpisodeAsync(title, requestedEpisode, episodes, cancellationToken)
                .ConfigureAwait(false);
        }
        if (episodes.Episodes.Count == 0) return episodes;

        IReadOnlyList<DandanPlayAnimeMetadata> metadata;
        try
        {
            metadata = await SearchAnimeMetadataAsync(title, season, cancellationToken).ConfigureAwait(false);
        }
        catch (DandanPlayException) when (season is null && airDate is null)
        {
            // 日期只用于展示；没有筛选要求时，元数据读取失败不阻断剧集列表。
            return new(episodes.Episodes.Select(episodeRow => episodeRow with
            {
                Season = DanmakuMatchRules.SeasonNumber(episodeRow.AnimeTitle),
            }).ToArray(), episodes.HasMore);
        }

        var byAnime = metadata.GroupBy(anime => anime.AnimeId)
            .ToDictionary(group => group.Key, group => group.First());
        List<DandanPlayEpisode> Filter(DanmakuAirDate? requestedDate)
        {
            var rows = new List<DandanPlayEpisode>(episodes.Episodes.Count);
            foreach (var episodeRow in episodes.Episodes)
            {
                if (!byAnime.TryGetValue(episodeRow.AnimeId, out var anime))
                {
                    // 有筛选条件时无法核对这条结果；无筛选时保留原行，只是缺日期。
                    if (season is not null || requestedDate is not null) continue;
                    rows.Add(episodeRow with { Season = DanmakuMatchRules.SeasonNumber(episodeRow.AnimeTitle) });
                    continue;
                }
                if (requestedDate is { } requestedAirDate && !requestedAirDate.Matches(anime.StartDate)) continue;
                rows.Add(episodeRow with
                {
                    Season = season ?? DanmakuMatchRules.SeasonNumber(episodeRow.AnimeTitle),
                    AirDate = AirDateText(anime.StartDate),
                });
            }
            return rows;
        }

        var result = Filter(airDate);
        // 自动填入的首播日期是整部剧的首播（第 2 季、剧场版都不在这一天），按日硬筛会把结果清空。
        // 日期把结果筛空时退回不带日期的同一份查询，并记下日期没有参与，面板据此说明。
        if (result.Count == 0 && airDate is not null && episodes.Episodes.Count > 0)
            return new(Filter(null), episodes.HasMore, AirDateIgnored: true);
        return new(result, episodes.HasMore);
    }

    /// <summary>
    /// danmu_api 的 /search/episodes?episode=N 按平台原始列表序号截取，夹杂预告/花絮/PV 时会错位
    /// （如第 110 集返回「第58集预告」），按篇章拆分时也会因越界返回空列表。检测到错集、非正片
    /// 或空结果时回退读取完整目录，再按标题里明确写出的正片集号重新筛选。
    /// </summary>
    private async Task<DandanPlaySearchResult> ResolveDanmuApiEpisodeAsync(string title, int requestedEpisode,
        DandanPlaySearchResult numbered, CancellationToken cancellationToken)
    {
        bool IsExplicitMatch(DandanPlayEpisode row) =>
            !DanmakuMatchRules.IsExtraOrPreview(row.EpisodeTitle)
            && DanmakuMatchRules.ExplicitEpisodeNumber(row.EpisodeTitle) == requestedEpisode;

        bool IsExplicitMismatch(DandanPlayEpisode row) =>
            DanmakuMatchRules.IsExtraOrPreview(row.EpisodeTitle)
            || DanmakuMatchRules.ExplicitEpisodeNumber(row.EpisodeTitle) is { } number && number != requestedEpisode;

        static string AnimeKey(DandanPlayEpisode row) => row.AnimeId > 0
            ? "id:" + row.AnimeId.ToString(CultureInfo.InvariantCulture)
            : "title:" + row.AnimeTitle;

        var satisfiedKeys = new HashSet<string>(StringComparer.Ordinal);
        var mismatchedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in numbered.Episodes.GroupBy(AnimeKey))
        {
            if (group.Any(IsExplicitMatch) || !group.Any(IsExplicitMismatch)) satisfiedKeys.Add(group.Key);
            else mismatchedKeys.Add(group.Key);
        }

        var needCatalog = (numbered.Episodes.Count == 0 && !numbered.HasMore) || mismatchedKeys.Count > 0;
        if (!needCatalog) return numbered;

        var catalog = await SearchCoreAsync(title, null, DanmakuSource.DanmuApi, tmdb: null, cancellationToken)
            .ConfigureAwait(false);
        var rows = new List<DandanPlayEpisode>(numbered.Episodes.Count);
        var seen = new HashSet<long>();
        foreach (var row in numbered.Episodes)
        {
            if (!mismatchedKeys.Contains(AnimeKey(row)) && seen.Add(row.EpisodeId)) rows.Add(row);
        }
        foreach (var row in catalog.Episodes)
        {
            if (!IsExplicitMatch(row)) continue;
            if (satisfiedKeys.Contains(AnimeKey(row))) continue;
            if (seen.Add(row.EpisodeId)) rows.Add(row);
        }
        return new(rows, numbered.HasMore || catalog.HasMore);
    }

    private async Task<IReadOnlyList<DandanPlayAnimeMetadata>> SearchAnimeMetadataAsync(string title, int? season,
        CancellationToken cancellationToken)
    {
        var parameters = new List<string>(2) { "keyword=" + Uri.EscapeDataString(title) };
        if (season is { } value) parameters.Add("season=" + value.ToString(CultureInfo.InvariantCulture));
        var path = "/api/v2/search/anime?" + string.Join('&', parameters);
        using var document = await GetAsync(path, comments: false, DanmakuSource.DanmuApi, cancellationToken)
            .ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("animes", out var animes) || animes.ValueKind != JsonValueKind.Array)
            throw new DandanPlayException("danmu_api 返回了无法识别的搜索结果。");
        var result = new List<DandanPlayAnimeMetadata>();
        foreach (var anime in animes.EnumerateArray())
        {
            if (result.Count == 1000) break;
            if (anime.ValueKind != JsonValueKind.Object
                || !anime.TryGetProperty("animeId", out var id) || id.ValueKind != JsonValueKind.Number
                || !id.TryGetInt64(out var animeId) || animeId <= 0) continue;
            result.Add(new(animeId, Text(anime, "startDate")));
        }
        return result;
    }

    private static string AirDateText(string value) =>
        value.Length >= 10 && value[4] == '-' && value[7] == '-' ? value[..10] : value;

    private sealed record DandanPlayAnimeMetadata(long AnimeId, string StartDate);

    public Task<IReadOnlyList<DanmakuComment>> GetCommentsAsync(long episodeId, bool withRelated,
        CancellationToken cancellationToken = default) =>
        GetCommentsAsync(episodeId, withRelated, DanmakuSource.DandanPlay, cancellationToken);

    public async Task<IReadOnlyList<DanmakuComment>> GetCommentsAsync(long episodeId, bool withRelated,
        DanmakuSource source, CancellationToken cancellationToken = default)
    {
        if (episodeId <= 0) throw new DandanPlayException("弹幕库编号无效。");
        using var operation = BeginOperation(cancellationToken);
        cancellationToken = operation.Token;
        // 缓存、凭据与闸门都可能已预热，ConfigureAwait(false) 不会强制切线程。
        // 整条读取/JSON 解析/转换/稳定排序都在同一个后台边界内，不能只包异步读盘。
        return await Task.Run(() => ReadCommentsAsync(episodeId, withRelated, source, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<DanmakuComment>> ReadCommentsAsync(long episodeId, bool withRelated,
        DanmakuSource source, CancellationToken cancellationToken)
    {
        var path = CommentPath(episodeId, withRelated);
        using var document = await GetAsync(path, comments: true, source, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!document.RootElement.TryGetProperty("comments", out var comments) || comments.ValueKind != JsonValueKind.Array)
            throw new DandanPlayException($"{DanmakuSourceRules.SourceName(source)} 返回了无法识别的弹幕数据。");
        var result = new List<DanmakuComment>();
        foreach (var entry in comments.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DanmakuComments.Parse(Text(entry, "p"), Text(entry, "m")) is { } parsed) result.Add(parsed);
            if (result.Count == DanmakuComments.MaximumCount) break;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var sorted = result.OrderBy(comment => comment.Time).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        return sorted;
    }

    public static string Signature(string appId, string secret, long timestamp, string path) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(appId
            + timestamp.ToString(CultureInfo.InvariantCulture) + path + secret)));

    public static bool SafeRedirect(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.Port == 443
        && uri.UserInfo.Length == 0 && (uri.IdnHost.Equals("api.dandanplay.net", StringComparison.OrdinalIgnoreCase)
            || uri.IdnHost.EndsWith(".dandanplay.net", StringComparison.OrdinalIgnoreCase));

    private async Task<JsonDocument> GetAsync(string path, bool comments, DanmakuSource source,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var entered = false;
        try
        {
            await _requests.WaitAsync(deadline.Token).ConfigureAwait(false);
            entered = true;

            // 内置凭据可能已被轮换：401/403 时丢掉缓存、换一份新凭据再试一次。自定义来源没有可换的凭据。
            for (var attempt = 0; ; attempt++)
            {
                var connection = await ResolveAsync(source, deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                // 缓存按来源身份隔离：弹弹play 与 danmu_api 的 episodeId 可以重号，不能共用结果。
                var cache = CachePath(connection.Identity, path);
                if (TryReadCache(cache) is { } cached)
                {
                    try { return Parse(cached, comments, source, deadline.Token); }
                    catch (DandanPlayException) { /* 损坏缓存不作为联网失败，重取这一份。 */ }
                }

                var uri = new Uri(connection.BaseUri, path.TrimStart('/'));
                var retryAuthentication = false;
                for (var redirects = 0; redirects <= 3; redirects++)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    request.Headers.Accept.ParseAdd("application/json");
                    if (connection.Source == DanmakuSource.DandanPlay
                        && uri.IdnHost.Equals("api.dandanplay.net", StringComparison.OrdinalIgnoreCase))
                    {
                        Sign(request, connection.AppId!, connection.Secret!);
                    }
                    using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
                    if (IsRedirect(response.StatusCode))
                    {
                        if (connection.Source != DanmakuSource.DandanPlay)
                            throw new DandanPlayException("danmu_api 返回了跳转，已阻止。");
                        var location = response.Headers.Location;
                        if (!comments || location is null || redirects == 3) throw new DandanPlayException("弹弹play 返回了无效的跳转。");
                        uri = new Uri(uri, location);
                        if (!SafeRedirect(uri)) throw new DandanPlayException("已阻止弹幕请求跳转到非官方或不安全的地址。");
                        continue;
                    }
                    if (!response.IsSuccessStatusCode)
                    {
                        if (connection.Source == DanmakuSource.DandanPlay && attempt == 0
                            && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                        {
                            _credentials?.Invalidate();
                            retryAuthentication = true;
                            break;
                        }
                        throw Failure(connection, response);
                    }
                    var bytes = await ReadBoundedAsync(response.Content, deadline.Token).ConfigureAwait(false);
                    var parsed = Parse(bytes, comments, source, deadline.Token);
                    TryWriteCache(cache, bytes);
                    return parsed;
                }
                if (retryAuthentication) continue;
                throw new DandanPlayException("弹幕请求跳转过多。");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DandanPlayException(source == DanmakuSource.DanmuApi
                ? "danmu_api 连接超时，请检查地址与网络。"
                : "弹弹play 连接超时，请检查网络后重试。", DandanPlayErrorKind.Timeout);
        }
        catch (HttpRequestException)
        {
            throw new DandanPlayException(source == DanmakuSource.DanmuApi
                ? "无法连接 danmu_api，请检查地址与网络。"
                : "无法连接弹弹play，请检查网络后重试。", DandanPlayErrorKind.Network);
        }
        catch (IOException)
        {
            throw new DandanPlayException(source == DanmakuSource.DanmuApi
                ? "读取 danmu_api 响应失败，请检查网络后重试。"
                : "读取弹弹play 响应失败，请检查网络后重试。", DandanPlayErrorKind.Network);
        }
        catch (UriFormatException) { throw new DandanPlayException("弹幕服务返回了无效的跳转地址。"); }
        finally { if (entered) _requests.Release(); }
    }

    private sealed record Connection(DanmakuSource Source, Uri BaseUri, string Identity, string? AppId, string? Secret);

    private async Task<Connection> ResolveAsync(DanmakuSource source, CancellationToken cancellationToken)
    {
        if (!_settings.Danmaku.Enabled) throw new DandanPlayException("请先在设置 → 弹幕 中启用弹幕。");
        if (!DanmakuSourceRules.Includes(_settings.Danmaku.Source, source))
            throw new DandanPlayException($"当前弹幕来源未包含 {DanmakuSourceRules.SourceName(source)}。");

        if (source == DanmakuSource.DandanPlay)
        {
            if (_credentials is null) throw new DandanPlayException("内置弹幕凭据尚未配置，请稍后重试。");
            var credential = await _credentials.GetAsync(cancellationToken).ConfigureAwait(false);
            // 缓存按凭据身份隔离：端点换了一枚应用或密钥，旧的搜索结果与成功状态不能继续沿用。
            var identity = "builtin:" + credential.KeyId + ":" + credential.AppId + ":" + Convert.ToHexStringLower(
                SHA256.HashData(Encoding.UTF8.GetBytes(credential.Secret)));
            return new(DanmakuSource.DandanPlay, new Uri(ApiOrigin + "/"), identity, credential.AppId, credential.Secret);
        }

        if (_settings.Danmaku.HasLegacyDanmuApiToken())
            throw new DandanPlayException("danmu_api 已停用旧令牌，请在弹幕设置中清除旧令牌。", DandanPlayErrorKind.AuthFailed);
        if (!DanmuApiEndpoint.TryCreate(_settings.Danmaku.DanmuApiBaseUrl, out var baseUri, out var addressError))
            throw new DandanPlayException(addressError);
        // 保留旧版无令牌缓存的键。旧版需要令牌的缓存不会被当成无令牌结果读取。
        var customIdentity = "danmuapi:" + Convert.ToHexStringLower(SHA256.HashData(
            Encoding.UTF8.GetBytes(baseUri.AbsoluteUri + "\n")));
        return new(DanmakuSource.DanmuApi, baseUri, customIdentity, null, null);
    }

    private static bool IsRedirect(HttpStatusCode status) => status is HttpStatusCode.MovedPermanently
        or HttpStatusCode.Redirect or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static DandanPlayException Failure(Connection connection, HttpResponseMessage response)
    {
        if (connection.Source == DanmakuSource.DanmuApi)
            return response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    new("danmu_api 鉴权失败，仅支持允许无令牌访问的部署。", DandanPlayErrorKind.AuthFailed),
                HttpStatusCode.TooManyRequests =>
                    new("danmu_api 请求过于频繁，请稍后再试。", DandanPlayErrorKind.RateLimited),
                HttpStatusCode.NotFound => new("danmu_api 没有找到这条弹幕库，请重新搜索。"),
                _ => new($"danmu_api 请求失败（HTTP {(int)response.StatusCode}），请稍后重试。"),
            };
        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => AuthenticationError(response),
            HttpStatusCode.TooManyRequests => OfficialRateLimit(),
            _ => new($"弹弹play 请求失败（HTTP {(int)response.StatusCode}），请稍后重试。"),
        };
    }

    private static DandanPlayException OfficialRateLimit() =>
        new("弹弹play 请求额度或频率受限，请稍后重试。", DandanPlayErrorKind.RateLimited);

    private bool IsCurrent() => _settings.Danmaku.Enabled;

    private static DandanPlayException AuthenticationError(HttpResponseMessage response)
    {
        // 官方只定义这几个固定值；未知响应头和错误正文可能夹带凭据，绝不直接展示。
        var reason = response.Headers.TryGetValues("X-Error-Message", out var values) ? values.FirstOrDefault() : null;
        return new(reason switch
        {
            "Invalid Timestamp" => "弹弹play 鉴权失败：系统时间与服务器不一致，请同步 Windows 时间后重试。",
            "Invalid AppId" => "弹弹play 鉴权失败：内置应用凭据无效，请稍后重试。",
            "Invalid Signature" or "Invalid AppSecret" => "弹弹play 鉴权失败：内置密钥或签名无效，请稍后重试。",
            "Missing Authentication Headers" => "弹弹play 鉴权失败：请求缺少应用认证头，请检查代理是否移除了请求头。",
            _ => "弹弹play 鉴权失败，请检查系统时间后重试。",
        }, DandanPlayErrorKind.AuthFailed);
    }

    private static JsonDocument Parse(byte[] bytes, bool comments, DanmakuSource source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var name = DanmakuSourceRules.SourceName(source);
        JsonDocument document;
        try { document = JsonDocument.Parse(bytes); }
        catch (JsonException) { throw new DandanPlayException($"{name} 返回的数据不是有效的 JSON。"); }
        var root = document.RootElement;
        var errorCode = 0;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("errorCode", out var code)
            && (code.ValueKind != JsonValueKind.Number || !code.TryGetInt32(out errorCode))) errorCode = -1;
        if (root.ValueKind != JsonValueKind.Object
            || root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False
            || errorCode != 0
            || !root.TryGetProperty(comments ? "comments" : "animes", out var entries) || entries.ValueKind != JsonValueKind.Array)
        {
            document.Dispose();
            if (source == DanmakuSource.DandanPlay && errorCode == (int)HttpStatusCode.TooManyRequests)
                throw OfficialRateLimit();
            // 不回显服务器错误正文，避免代理把请求头或密钥夹回异常信息。
            throw new DandanPlayException($"{name} 拒绝了请求或返回了无效数据。");
        }
        if (cancellationToken.IsCancellationRequested)
        {
            document.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
        }
        return document;
    }

    private static string Text(JsonElement element, string key) => element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static Task<byte[]> ReadBoundedAsync(HttpContent content, CancellationToken cancellationToken) =>
        BoundedResponse.ReadAsync(content, MaximumResponseBytes, cancellationToken,
            static () => new DandanPlayException("弹幕响应过大，已停止下载。"));

    private byte[]? TryReadCache(string path)
    {
        try
        {
            var info = new FileInfo(path);
            var age = _clock().UtcDateTime - info.LastWriteTimeUtc;
            return info.Exists && info.Length <= MaximumResponseBytes && age >= TimeSpan.Zero && age < CacheLifetime
                ? File.ReadAllBytes(path) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private void TryWriteCache(string path, byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            // 有界磁盘缓存：最多保留 16 份最近使用的结果，过期文件也在下一次写入时回收。
            foreach (var file in new DirectoryInfo(_cacheDirectory).EnumerateFiles("*.json").OrderByDescending(file => file.LastWriteTimeUtc).Skip(15)) file.Delete();
            File.WriteAllBytes(path, bytes);
            File.SetLastWriteTimeUtc(path, _clock().UtcDateTime);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* 缓存失败不影响本次播放。 */ }
    }

    private RequestOperation BeginOperation(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lifetimeGate)
        {
            if (_closing) throw new OperationCanceledException("弹幕客户端正在关闭", new CancellationToken(canceled: true));
            var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
            if (_activeRequests++ == 0) _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return new RequestOperation(this, lifetime);
        }
    }

    private void EndOperation()
    {
        lock (_lifetimeGate)
        {
            if (--_activeRequests == 0) _idle?.TrySetResult();
        }
    }

    /// <summary>
    /// Close admission and cancel all reads/waits, including superseded callers. Wait for their full
    /// public operation (cache parsing/conversion included), then dispose HTTP and the request gate.
    /// Shutdown is independent of a particular page's latest task and may safely be called repeatedly.
    /// </summary>
    public Task ShutdownAsync()
    {
        lock (_lifetimeGate)
        {
            if (_disposeTask is not null) return _disposeTask;
            _closing = true;
            var idle = _activeRequests == 0 ? Task.CompletedTask : _idle!.Task;
            return _disposeTask = DisposeCoreAsync(idle);
        }
    }

    private async Task DisposeCoreAsync(Task idle)
    {
        try { await _shutdown.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { /* Cancellation callback failure cannot skip draining or cleanup. */ }
        await idle.ConfigureAwait(false);
        _http.Dispose();
        _requests.Dispose();
        _shutdown.Dispose();
    }

    // IDisposable never blocks a UI thread or frees a gate that a background finally still owns.
    // Application shutdown awaits ShutdownAsync before the synchronous container disposal boundary.
    public void Dispose() => _ = ShutdownAsync();
    public ValueTask DisposeAsync() => new(ShutdownAsync());

    private void Sign(HttpRequestMessage request, string appId, string secret)
    {
        var timestamp = _clock().ToUnixTimeSeconds();
        request.Headers.Add("X-AppId", appId);
        request.Headers.Add("X-Timestamp", timestamp.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("X-Signature", Signature(appId, secret, timestamp, request.RequestUri!.AbsolutePath));
    }

    private static string CommentPath(long episodeId, bool related) =>
        $"/api/v2/comment/{episodeId.ToString(CultureInfo.InvariantCulture)}?withRelated={related.ToString().ToLowerInvariant()}&chConvert=0";

    private string CachePath(string identity, string path) => Path.Combine(_cacheDirectory,
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity + "\n" + path))) + ".json");

    private sealed class RequestOperation(DandanPlayClient owner, CancellationTokenSource lifetime) : IDisposable
    {
        internal CancellationToken Token => lifetime.Token;
        public void Dispose()
        {
            lifetime.Dispose();
            owner.EndOperation();
        }
    }
}

/// <summary>弹幕请求失败的可重试性分类；只有 <see cref="Other"/> 值得换查询方式再试。</summary>
public enum DandanPlayErrorKind
{
    Other = 0,
    RateLimited = 1,
    AuthFailed = 2,
    Timeout = 3,
    Network = 4
}

public sealed class DandanPlayException(string message, DandanPlayErrorKind kind = DandanPlayErrorKind.Other)
    : Exception(message)
{
    public DandanPlayErrorKind Kind { get; } = kind;
}
