using System.Net;
using System.Net.Http.Headers;
using Momoka.Infrastructure;

namespace Momoka.Scrobbling;

internal sealed record BangumiEpisodeLookup(string[] SearchTitles, string[] SubjectTitles, string EpisodeTitle,
    DateOnly AirDate)
{
    internal IReadOnlySet<long>? ExcludedSubjects { get; init; }
}

/// <summary>Bangumi v0 collection API; bearer credentials stay on the fixed API origin.</summary>
public sealed class BangumiClient : IDisposable
{
    private const int MaxResponseBytes = 2 * 1024 * 1024;
    private const int SearchLimit = 20;
    private static readonly Uri ApiRoot = new("https://api.bgm.tv/");
    private readonly HttpClient? _http;
    private readonly ProxiedHttpClient? _connections;

    public BangumiClient(HttpClient? http = null, Func<string?>? readProxyServer = null)
    {
        _http = http;
        if (http is null)
            _connections = new(nameof(BangumiClient), null, readProxyServer,
                handler => new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) });
    }

    public async Task<ScrobblingSubject> SubjectAsync(long id, string token, CancellationToken cancellationToken) =>
        await ReadSubjectAsync(id, token, allowNotFound: false, cancellationToken).ConfigureAwait(false) ?? throw InvalidResponse();

    internal Task<ScrobblingSubject?> FindSubjectAsync(long id, string token, CancellationToken cancellationToken) =>
        ReadSubjectAsync(id, token, allowNotFound: true, cancellationToken);

    private async Task<ScrobblingSubject?> ReadSubjectAsync(long id, string token, bool allowNotFound, CancellationToken cancellationToken)
    {
        ValidateId(id);
        using var document = await SendAsync(HttpMethod.Get, $"v0/subjects/{id}", token, null, null, allowNotFound, cancellationToken)
            .ConfigureAwait(false);
        if (document is null) return null;
        var root = document.RootElement;
        if (root.GetProperty("id").GetInt64() != id || root.GetProperty("type").GetInt32() != 2) throw InvalidResponse();
        var title = Text(root, "name_cn");
        if (string.IsNullOrWhiteSpace(title)) title = Text(root, "name");
        if (string.IsNullOrWhiteSpace(title)) throw InvalidResponse();
        int? count = root.TryGetProperty("eps", out var eps) && eps.TryGetInt32(out var value) && value > 0 ? value : null;
        return new(id, title, count);
    }

    internal async Task<bool> ConfirmRegularEpisodeAsync(long subjectId, long episodeId, string token, CancellationToken cancellationToken)
    {
        ValidateId(subjectId);
        ValidateId(episodeId);
        using var document = await SendAsync(HttpMethod.Get, $"v0/episodes/{episodeId}", token, null, null, true, cancellationToken)
            .ConfigureAwait(false);
        return document is not null
            && document.RootElement.GetProperty("id").GetInt64() == episodeId
            && document.RootElement.GetProperty("subject_id").GetInt64() == subjectId
            && document.RootElement.GetProperty("type").GetInt32() == 0;
    }

    /// <summary>Read-only credential check. A successful identity read does not prove collection write permission.</summary>
    public async Task CheckAccessAsync(string token, CancellationToken cancellationToken)
    {
        using var document = await SendAsync(HttpMethod.Get, "v0/me", token, null, null, false, cancellationToken).ConfigureAwait(false)
            ?? throw InvalidResponse();
        if (string.IsNullOrWhiteSpace(Text(document.RootElement, "username"))) throw InvalidResponse();
    }

    public async Task<IReadOnlyList<ScrobblingCandidate>> SearchSubjectsAsync(string keyword, string token, CancellationToken cancellationToken) =>
        (await ReadSearchSubjectsAsync(keyword, 0, token, cancellationToken).ConfigureAwait(false)).Candidates;

    private sealed record SubjectSearchPage(IReadOnlyList<ScrobblingCandidate> Candidates, IReadOnlyList<long> Ids,
        int Count, int? Total, int? Offset, int? Limit);

    private async Task<SubjectSearchPage> ReadSearchSubjectsAsync(string keyword, int offset, string token,
        CancellationToken cancellationToken, bool tvOnly = false)
    {
        if (string.IsNullOrWhiteSpace(keyword) || keyword.Trim().Length > 200) throw new ArgumentException("搜索标题长度无效", nameof(keyword));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var path = FormattableString.Invariant($"v0/search/subjects?limit={SearchLimit}");
        if (offset > 0) path += FormattableString.Invariant($"&offset={offset}");
        using var document = await SendAsync(HttpMethod.Post, path, token,
            new { keyword = keyword.Trim(), filter = new { type = new[] { 2 } } }, null, false, deadline.Token, expectJson: true).ConfigureAwait(false)
            ?? throw InvalidResponse();
        var root = document.RootElement;
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) throw InvalidResponse();
        var results = new List<ScrobblingCandidate>();
        var ids = new List<long>();
        foreach (var item in data.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out var idValue) || !idValue.TryGetInt64(out var id) || id <= 0) continue;
            ids.Add(id);
            if (tvOnly && Text(item, "platform") is "剧场版" or "電影" or "电影") continue;
            var title = Text(item, "name_cn");
            if (string.IsNullOrWhiteSpace(title)) title = Text(item, "name");
            if (string.IsNullOrWhiteSpace(title)) continue;
            var year = Year(item, "date");
            int? count = item.TryGetProperty("eps", out var eps) && eps.TryGetInt32(out var episodes) && episodes > 0 ? episodes : null;
            var detail = Text(item, "name");
            results.Add(new(id, title, year, count, detail.Length == 0 || detail == title ? null : detail));
        }
        return new(results, ids, data.GetArrayLength(), ReadNumber(root, "total"), ReadNumber(root, "offset"), ReadNumber(root, "limit"));
    }

    public async Task<IReadOnlyList<BangumiEpisode>> GetEpisodesAsync(long subjectId, string token, CancellationToken cancellationToken) =>
        [.. (await ReadEpisodesAsync(subjectId, token, cancellationToken).ConfigureAwait(false)).Select(item => item.Episode)];

    private sealed record EpisodeMetadata(BangumiEpisode Episode, string OriginalTitle, string Title, DateOnly? AirDate);

    private async Task<IReadOnlyList<EpisodeMetadata>> ReadEpisodesAsync(long subjectId, string token, CancellationToken cancellationToken)
    {
        ValidateId(subjectId);
        var episodes = new List<EpisodeMetadata>();
        var ids = new HashSet<long>();
        var numbers = new HashSet<int>();
        for (var page = 0; page < 100; page++)
        {
            var offset = page * 200;
            using var document = await SendAsync(HttpMethod.Get,
                $"v0/episodes?subject_id={subjectId}&type=0&limit=200&offset={offset}", token, null, null, false, cancellationToken).ConfigureAwait(false)
                ?? throw InvalidResponse();
            var root = document.RootElement;
            var data = root.GetProperty("data");
            foreach (var episode in data.EnumerateArray())
            {
                if (episode.GetProperty("type").GetInt32() != 0) continue;
                var id = episode.GetProperty("id").GetInt64();
                var sort = episode.GetProperty("sort").GetDecimal();
                if (id <= 0 || sort <= 0 || sort != decimal.Truncate(sort) || sort > int.MaxValue) continue;
                var number = (int)sort;
                if (!ids.Add(id) || !numbers.Add(number)) throw InvalidResponse();
                episodes.Add(new(new(id, number), Text(episode, "name"), Text(episode, "name_cn"),
                    ReadDate(Text(episode, "airdate"))));
            }
            if (data.GetArrayLength() < 200 || root.TryGetProperty("total", out var total)
                && total.TryGetInt32(out var count) && offset + data.GetArrayLength() >= count)
                return episodes.OrderBy(episode => episode.Episode.Number).ToArray();
        }
        throw InvalidResponse();
    }

    internal async Task<(long SubjectId, long EpisodeId)?> FindEpisodeByMetadataAsync(BangumiEpisodeLookup lookup,
        long? knownSubject, string token, CancellationToken cancellationToken)
    {
        // honue/MoviePilot-Plugins cb277b2, plugins/bangumisync: _match_tv_subject, _find_matching_episode.
        // Use titles to discover subjects and confirm the episode with both title and air date.
        IReadOnlyCollection<long>? subjectIds = knownSubject is { } id ? [id]
            : await FindSubjectsByTitleAsync(lookup, token, cancellationToken).ConfigureAwait(false);
        if (subjectIds is null) return null;

        (long SubjectId, long EpisodeId)? match = null;
        foreach (var subjectId in subjectIds)
        {
            if (await FindSubjectAsync(subjectId, token, cancellationToken).ConfigureAwait(false) is null) continue;
            var episodes = await ReadEpisodesAsync(subjectId, token, cancellationToken).ConfigureAwait(false);
            foreach (var episode in episodes)
            {
                if (episode.AirDate is not { } date || Math.Abs(date.DayNumber - lookup.AirDate.DayNumber) > 1
                    || !(TitlesAgree(episode.OriginalTitle, lookup.EpisodeTitle) || TitlesAgree(episode.Title, lookup.EpisodeTitle)))
                    continue;
                if (match is not null) return null;
                match = (subjectId, episode.Episode.Id);
            }
        }
        return match is { } target && await ConfirmRegularEpisodeAsync(target.SubjectId, target.EpisodeId, token, cancellationToken)
            .ConfigureAwait(false) ? target : null;
    }

    private async Task<IReadOnlyCollection<long>?> FindSubjectsByTitleAsync(BangumiEpisodeLookup lookup,
        string token, CancellationToken cancellationToken)
    {
        const int MaxPages = 3;
        const int MaxCandidates = 4;
        var subjectIds = new HashSet<long>();
        foreach (var title in lookup.SearchTitles)
        {
            var seen = new HashSet<long>();
            int? total = null;
            for (var offset = 0; offset < SearchLimit * MaxPages; offset += SearchLimit)
            {
                var page = await ReadSearchSubjectsAsync(title, offset, token, cancellationToken, tvOnly: true).ConfigureAwait(false);
                total ??= page.Total;
                if (page.Total != total || total is not (>= 0 and <= SearchLimit * MaxPages)
                    || page.Limit != SearchLimit || page.Offset != offset
                    || page.Count != Math.Min(SearchLimit, total.Value - offset)
                    || page.Ids.Count != page.Count || page.Ids.Any(id => !seen.Add(id))) return null;
                foreach (var subject in page.Candidates)
                    if (lookup.ExcludedSubjects?.Contains(subject.Id) != true
                        && lookup.SubjectTitles.Any(expected => TitlesAgree(subject.Title, expected) || TitlesAgree(subject.Detail, expected)))
                        subjectIds.Add(subject.Id);
                if (subjectIds.Count > MaxCandidates) return null;
                if (offset + page.Count == total) break;
            }
        }
        return subjectIds;
    }

    private static bool TitlesAgree(string? actual, string expected) =>
        !string.IsNullOrWhiteSpace(actual) && actual.Trim().Normalize(NormalizationForm.FormKC)
            .Equals(expected, StringComparison.OrdinalIgnoreCase);

    private static DateOnly? ReadDate(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static int? ReadNumber(JsonElement value, string key) => value.TryGetProperty(key, out var property)
        && property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var number) ? number : null;

    public async Task MarkEpisodeAsync(long subjectId, long episodeId, string token, Func<bool> stillAllowed, CancellationToken cancellationToken)
    {
        ValidateId(subjectId);
        ValidateId(episodeId);
        Allowed(stillAllowed, cancellationToken);
        using var me = await SendAsync(HttpMethod.Get, "v0/me", token, null, null, false, cancellationToken).ConfigureAwait(false)
            ?? throw InvalidResponse();
        var username = Text(me.RootElement, "username");
        if (string.IsNullOrWhiteSpace(username)) throw InvalidResponse();
        using var collection = await SendAsync(HttpMethod.Get, $"v0/users/{Uri.EscapeDataString(username)}/collections/{subjectId}",
            token, null, null, true, cancellationToken).ConfigureAwait(false);
        // Existing subject state, score, tags and comments must survive an episode update.
        if (collection is null)
        {
            using var created = await SendAsync(HttpMethod.Post, $"v0/users/-/collections/{subjectId}",
                token, new { type = 3 }, stillAllowed, false, cancellationToken).ConfigureAwait(false);
        }
        using var existing = await SendAsync(HttpMethod.Get, $"v0/users/-/collections/-/episodes/{episodeId}",
            token, null, null, false, cancellationToken).ConfigureAwait(false) ?? throw InvalidResponse();
        if (existing.RootElement.GetProperty("episode").GetProperty("id").GetInt64() != episodeId) throw InvalidResponse();
        if (existing.RootElement.GetProperty("type").GetInt32() == 2) return;
        using var updated = await SendAsync(HttpMethod.Patch, $"v0/users/-/collections/{subjectId}/episodes",
            token, new { episode_id = new[] { episodeId }, type = 2 }, stillAllowed, false, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonDocument?> SendAsync(HttpMethod method, string path, string token, object? payload,
        Func<bool>? stillAllowed, bool allowNotFound, CancellationToken cancellationToken, bool expectJson = false)
    {
        if (string.IsNullOrWhiteSpace(token) || token.IndexOfAny(['\r', '\n']) >= 0)
            throw new InvalidOperationException("请配置有效的 Bangumi Access Token");
        cancellationToken.ThrowIfCancellationRequested();
        if (stillAllowed is not null) Allowed(stillAllowed, cancellationToken);
        using var request = new HttpRequestMessage(method, new Uri(ApiRoot, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        request.Headers.UserAgent.ParseAdd("Momoka/1.0 (+https://github.com/cudamin/Momoka)");
        if (payload is not null)
        {
            // Bangumi compares the entire Content-Type header before accepting collection writes.
            request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(payload));
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        if (_connections is null)
            return await SendCoreAsync(_http!, request, method, allowNotFound, expectJson, cancellationToken).ConfigureAwait(false);
        var connection = _connections.Acquire();
        try
        {
            return await SendCoreAsync(connection.Http, request, method, allowNotFound, expectJson, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _connections.Release(connection);
        }
    }

    private static async Task<JsonDocument?> SendCoreAsync(HttpClient http, HttpRequestMessage request,
        HttpMethod method, bool allowNotFound, bool expectJson, CancellationToken cancellationToken)
    {
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (allowNotFound && response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            throw new HttpRequestException($"Bangumi 请求失败（HTTP {(int)response.StatusCode}）", null, response.StatusCode);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Bangumi 请求失败（HTTP {(int)response.StatusCode}）", null, response.StatusCode);
        if (method != HttpMethod.Get && !expectJson) return null;
        var bytes = await BoundedResponse.ReadAsync(response.Content, MaxResponseBytes, cancellationToken,
            InvalidResponse, bufferSize: 8192).ConfigureAwait(false);
        try { return JsonDocument.Parse(bytes); }
        catch (JsonException) { throw InvalidResponse(); }
    }

    private static string Text(JsonElement value, string key) => value.TryGetProperty(key, out var property)
        && property.ValueKind == JsonValueKind.String ? property.GetString() ?? "" : "";
    private static int? Year(JsonElement value, string key)
    {
        var date = Text(value, key);
        return date.Length >= 4 && int.TryParse(date.AsSpan(0, 4), out var year) && year is >= 1900 and <= 2200 ? year : null;
    }
    private static InvalidOperationException InvalidResponse() => new("Bangumi 条目或章节信息无法识别");
    private static void ValidateId(long id) { if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id)); }
    private static void Allowed(Func<bool> allowed, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!allowed()) throw new OperationCanceledException("同步配置已改变", token);
    }
    public void Dispose() => _connections?.Close(cancelPending: false);
}
