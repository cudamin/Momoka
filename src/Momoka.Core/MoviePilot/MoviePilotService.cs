using System.Net;
using Momoka.Configuration;
using Momoka.Diagnostics;

namespace Momoka.MoviePilot;

/// <summary>
/// 搜索页那一半 MoviePilot 功能的入口：按需登录、缓存 JWT，对外只给「搜片」和「订阅」两件事。
/// <para>
/// 存在的理由是 <see cref="MoviePilotClient"/> 自己不记会话 —— 它每次都要一个 token，而登录换来的 JWT 是短命的。
/// 设置卡的「测试连接」每次现登录一次就完事，但搜索页会一次次地问，所以把「有没有登录、token 过没过期、过了怎么
/// 重登重放」收在这里一处，视图模型只管调 <see cref="SearchAsync"/> / <see cref="SubscribeAsync"/>。
/// </para>
/// <para>
/// 单例（见 <c>ShellServices</c>）：一次登录的 token 要跨多次搜索复用。它只依赖 Core 类型（客户端、凭据、设置），
/// 没有 UI，所以住在 Core、注册在 Shell，和 <c>PlaybackService</c> 一个路子。名字避开已有的
/// <see cref="MoviePilotSession"/>（那是「一次登录的结果」这个记录）。
/// </para>
/// </summary>
public sealed partial class MoviePilotService : IDisposable
{
    private readonly MoviePilotClient _client;
    private readonly MoviePilotCredentials _credentials;
    private readonly AppSettings _settings;
    private readonly Action? _saveSettings;
    private readonly MoviePilotCalendarCache? _calendarCache;

    public MoviePilotService(MoviePilotClient client, MoviePilotCredentials credentials, AppSettings settings, Action? saveSettings = null,
        MoviePilotCalendarCache? calendarCache = null)
    {
        _client = client;
        _credentials = credentials;
        _settings = settings;
        _saveSettings = saveSettings;
        _calendarCache = calendarCache;
        _writes = new WriteGuard(this);
        _configuration = ReadConfiguration();
        settings.MoviePilot.ConnectionChanged += OnConnectionChanged;
        settings.MoviePilot.AniBtChanged += OnAniBtChanged;
    }

    public void Dispose()
    {
        _settings.MoviePilot.ConnectionChanged -= OnConnectionChanged;
        _settings.MoviePilot.AniBtChanged -= OnAniBtChanged;
        lock (_sessionGate)
        {
            _session = null;
            _availableIdentity = null;
            _twoFactorIdentity = null;
            _connectionGeneration++;
            _availabilityRevision++;
            _transportIdentity = null;
            _imageFetcher = null;
            _lastSubscriptionMediaSearch = null;
            _subscriptionMediaSearchRevision++;
        }
    }
    private const string Category = "moviepilot";

    /// <summary>一次只让一趟登录在飞，省得同时来两次搜索各登一次。</summary>
    private readonly SemaphoreSlim _signIn = new(1, 1);
    // 图片与 API 共用每服务器八连接的池；留出四条给季集、统计和后台连接检查。
    private readonly SemaphoreSlim _imageReads = new(4, 4);

    private readonly object _sessionGate = new();
    private CachedSession? _session;
    private MoviePilotSubscriptionMediaSearch? _lastSubscriptionMediaSearch;
    private long _subscriptionMediaSearchRevision;

    // 只比较密文快照；明文仅在实际登录时解开，不作为缓存键或诊断文字。
    private sealed record SessionIdentity(Uri ApiBase, string Username, string ProtectedPassword, long Generation)
    {
        internal MoviePilotClient Client { get; init; } = null!;
    }
    private SessionIdentity? _transportIdentity;
    private Func<string, CancellationToken, Task<byte[]>>? _imageFetcher;

    private sealed record CachedSession(SessionIdentity Identity, MoviePilotSession Session)
    {
        internal MoviePilotClient Client { get; init; } = Identity.Client;
    }

    /// <summary>原始设置开关；界面入口使用 <see cref="Available"/>。</summary>
    public bool Enabled => _settings.MoviePilot.Enabled;

    /// <summary>
    /// 搜一个关键字。空词直接回空，不发请求。<c>media/search</c> 回的是裸数组，交给
    /// <see cref="MoviePilotMediaParser"/> 拆。取前 30 条（一屏够看），这一版不翻页。
    /// <para>
    /// <paramref name="sources"/> 不为空时按官方前端的办法把来源一个一个作为重复的 <c>media_source</c>
    /// 查询参数带上（v3.0.8 的 OpenAPI 是数组、逗号串只是旧客户端兼容）；一个都不选就是全来源，
    /// 什么都不加 —— 由服务器按它自己的来源顺序排序分页。
    /// </para>
    /// </summary>
    public Task<IReadOnlyList<MoviePilotMedia>> SearchAsync(
        string term, CancellationToken cancellationToken, IReadOnlyList<string>? sources = null) =>
        SearchMediaAsync(term, cancellationToken, sources, remember: false);

    internal Task<IReadOnlyList<MoviePilotMedia>> SearchSubscriptionMediaAsync(string term, CancellationToken cancellationToken) =>
        SearchMediaAsync(term, cancellationToken, sources: null, remember: true);

    internal MoviePilotSubscriptionMediaSearch? FindSubscriptionMediaSearch(string term)
    {
        var keyword = term.Trim();
        lock (_sessionGate)
        {
            if (!Available || _lastSubscriptionMediaSearch is not { } last) return null;
            return keyword.Length == 0 || string.Equals(keyword, last.Term, StringComparison.Ordinal) ? last : null;
        }
    }

    private async Task<IReadOnlyList<MoviePilotMedia>> SearchMediaAsync(
        string term, CancellationToken cancellationToken, IReadOnlyList<string>? sources, bool remember)
    {
        var keyword = term.Trim();
        if (keyword.Length == 0) return [];

        var selected = (sources ?? [])
            .Select(source => source.Trim())
            .Where(source => source.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var path = $"media/search?title={Uri.EscapeDataString(keyword)}&type=media&page=1&count=30";
        foreach (var source in selected)
            path += $"&media_source={Uri.EscapeDataString(source)}";

        var identity = CaptureIdentity();
        long revision = 0;
        if (remember)
        {
            lock (_sessionGate)
            {
                CheckIdentity(identity, cancellationToken);
                revision = ++_subscriptionMediaSearchRevision;
            }
        }
        var data = await GetAsync(identity, path, cancellationToken).ConfigureAwait(false);

        var stamp = TransferConnectionStamp(identity);
        var results = MoviePilotMediaParser.Parse(data).Select(media => media with { ConnectionStamp = stamp }).ToArray();
        if (remember)
        {
            lock (_sessionGate)
            {
                CheckIdentity(identity, cancellationToken);
                if (revision == _subscriptionMediaSearchRevision)
                    _lastSubscriptionMediaSearch = new(stamp, keyword, Array.AsReadOnly(results));
            }
        }
        Log.Info(Category, $"MoviePilot 搜「{keyword}」" +
            (selected.Count > 0 ? $"（{string.Join("、", selected)}）" : "") + $"：{results.Length} 条");
        return results;
    }

    /// <summary>
    /// 影视/音乐的来源目录（<c>media/source</c>）：内置来源加启用的插件来源，每条带显示名和 media_types。
    /// 搜索页的来源下拉从这里来；条目解析出问题或名字没给的，用标识兜底，不留一个空名字在屏上。
    /// </summary>
    public async Task<IReadOnlyList<MoviePilotMediaSource>> MediaSourcesAsync(CancellationToken cancellationToken)
    {
        var data = await GetAsync(CaptureIdentity(), "media/source", cancellationToken).ConfigureAwait(false);
        return ParseMediaSources(data);
    }

    /// <summary>
    /// 在 MoviePilot 上给这条结果建订阅。对外副作用（可能触发下载），调用方须先向用户二次确认。
    /// 订阅请求的失败提示由客户端根据 HTTP 状态或业务拒绝回执生成。
    /// </summary>
    public async Task SubscribeAsync(MoviePilotMedia media, CancellationToken cancellationToken)
    {
        if (!media.CanSubscribe)
            throw new MoviePilotException("这条结果缺少可订阅的身份信息，换一条试试");

        var identity = RequireResultConnection(media.ConnectionStamp);
        var body = MoviePilotMediaParser.SubscribeBody(media);
        await _writes.SubmitAsync(identity, [SubscribeKey(media)], (apiBase, token, client) =>
            client.PostAsync(apiBase, token, "subscribe/", body, cancellationToken), cancellationToken)
            .ConfigureAwait(false);

        Log.Info(Category, $"已在 MoviePilot 订阅《{media.Title}》");
    }

    /// <summary>
    /// 搜一部片的可下载资源（种子）。走 <c>search/media/{id}</c> 精确搜 —— MoviePilot 现去各站点捞，可能要等
    /// 几十秒（客户端为此把响应上限放到 120 秒）。身份对齐了才搜，缺了直接回空。
    /// </summary>
    public async Task<IReadOnlyList<MoviePilotResource>> SearchResourcesAsync(
        MoviePilotMedia media,
        CancellationToken cancellationToken,
        MoviePilotSiteSelection? sites = null,
        MoviePilotMediaSearchOptions? options = null,
        IProgress<MoviePilotSearchProgress>? progress = null)
    {
        if (!media.CanSubscribe) return [];
        var identity = ResourceIdentity(media);
        var request = SearchRequest.Exact(media, options, SearchSitesQuery(sites));
        return (await ReadResourcePageAsync(identity, request, progress, cancellationToken).ConfigureAwait(false)).Resources;
    }

    public async Task<MoviePilotResourcePage> SearchDetailResourcesAsync(MoviePilotDetailSearch search, CancellationToken cancellationToken,
        IProgress<MoviePilotSearchProgress> progress, MoviePilotSearchPage? page = null)
    {
        if (!search.Media.CanSubscribe) return new([], []);
        var identity = ResourceIdentity(search.Media);
        var request = SearchRequest.Detail(search, SearchSitesQuery(search.Sites), page);
        return await ReadResourcePageAsync(identity, request, progress, cancellationToken).ConfigureAwait(false);
    }

    private SessionIdentity ResourceIdentity(MoviePilotMedia media) =>
        media.ConnectionStamp.Length == 0 ? CaptureIdentity() : RequireResultConnection(media.ConnectionStamp);

    /// <summary>
    /// 按关键字搜可下载的资源（种子），走 <c>search/title</c> —— MoviePilot 的「模糊搜索资源」：它现去各站点捞、
    /// 直接回一片种子（和 <see cref="SearchResourcesAsync"/> 同一套 <c>Context</c> 形状），所以同样可能等几十秒。
    /// 空词直接回空、不发请求。关键字里带 <c>S01</c>／<c>E01</c> 由调用方（<see cref="MoviePilotVersionQuery"/>）拼好，
    /// 好让站点搜索把范围收到那一季／那一集。
    /// </summary>
    public async Task<IReadOnlyList<MoviePilotResource>> SearchByKeywordAsync(
        string keyword,
        CancellationToken cancellationToken,
        MoviePilotSiteSelection? sites = null,
        IProgress<MoviePilotSearchProgress>? progress = null) =>
        (await SearchKeywordPageAsync(keyword, cancellationToken, sites, progress).ConfigureAwait(false)).Resources;

    public async Task<MoviePilotResourcePage> SearchKeywordPageAsync(string keyword, CancellationToken cancellationToken,
        MoviePilotSiteSelection? sites, IProgress<MoviePilotSearchProgress>? progress, MoviePilotSearchPage? page = null)
    {
        var text = keyword.Trim();
        if (text.Length == 0) return new([], []);

        var identity = CaptureIdentity();
        var request = SearchRequest.Keyword(text, SearchSitesQuery(sites), page);
        var result = await ReadResourcePageAsync(identity, request, progress, cancellationToken).ConfigureAwait(false);
        Log.Info(Category, $"MoviePilot 关键词搜「{text}」：{result.Resources.Count} 个资源");
        return result;
    }

    private async Task<MoviePilotResourcePage> ReadResourcePageAsync(SessionIdentity identity, SearchRequest request,
        IProgress<MoviePilotSearchProgress>? progress, CancellationToken cancellationToken)
    {
        var search = await ReadSearchAsync(identity, request, progress, cancellationToken).ConfigureAwait(false);
        var media = request.Target;
        var stamp = TransferConnectionStamp(identity);
        var resources = MoviePilotMediaParser.ParseResources(search.Data, media?.MediaSource, media?.MediaId, media)
            .Select(resource => resource with
            {
                ConnectionStamp = stamp,
                SearchResultIndex = request.IsContinuation ? null : resource.SearchResultIndex
            }).ToList();
        if (media is not null) Log.Info(Category, $"MoviePilot 为《{media.Title}》搜到 {resources.Count} 个资源");
        return new(resources, search.NextPages, search.Diagnostics);
    }

    /// <summary>启动搜索结果 AI 推荐，或仅读取当前任务状态。索引始终指向服务端原始搜索上下文。</summary>
    public async Task<MoviePilotAiRecommendStatus> RecommendSearchResultsAsync(string connectionStamp,
        IReadOnlyList<int>? filteredIndices, bool checkOnly, bool force, CancellationToken cancellationToken)
    {
        var identity = RequireResultConnection(connectionStamp);
        if (filteredIndices is { Count: 0 }) throw new MoviePilotException("AI 推荐筛选后没有可推荐的资源");
        if (filteredIndices is { } indices && (indices.Count > 2000 || indices.Any(index => index < 0 || index > 100_000)
            || indices.Distinct().Count() != indices.Count))
            throw new MoviePilotException("AI 推荐资源范围无效，请重新搜索");

        var body = new Dictionary<string, object>(StringComparer.Ordinal);
        if (filteredIndices is not null) body["filtered_indices"] = filteredIndices;
        if (checkOnly) body["check_only"] = true;
        if (force) body["force"] = true;
        var reply = await CallAsync((address, token, client) =>
            client.PostReplyAsync(address, token, "search/recommend", body, cancellationToken), cancellationToken, identity).ConfigureAwait(false);
        var status = MoviePilotAiRecommendStatus.Parse(reply.Data);
        if (!reply.Success && (!checkOnly || status.State != "error"))
            throw new MoviePilotException(MoviePilotReply.Rejected);
        return status;
    }

    /// <summary>
    /// MoviePilot 网页端上一次完成的搜索留下的缓存。网页的「资源搜索结果」页在没有新关键词时打开，显示的
    /// 就是这一份（<c>search/last/context</c>）。旧服务端没有上下文接口、明确回 404／405／501 时，退回
    /// 只有结果的 <c>search/last</c>。上一次搜的是字幕时回空 —— 字幕不是种子，这个列表只喂资源卡片。
    /// 只读；不触发搜索、不写任何东西。
    /// </summary>
    public async Task<IReadOnlyList<MoviePilotResource>> LastSearchResultsAsync(CancellationToken cancellationToken) =>
        (await LastSearchPageAsync(cancellationToken).ConfigureAwait(false)).Resources;

    public async Task<MoviePilotResourcePage> LastSearchPageAsync(CancellationToken cancellationToken)
    {
        var identity = CaptureIdentity();
        JsonElement data;
        try
        {
            data = await GetAsync(identity, "search/last/context", cancellationToken).ConfigureAwait(false);
            if (data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("params", out var parameters)
                && MoviePilotTransfer.Text(parameters, "result_type") == "subtitle")
                return new([], []);
        }
        catch (MoviePilotException error) when (error.Status is HttpStatusCode.NotFound
            or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
        {
            data = await GetAsync(identity, "search/last", cancellationToken).ConfigureAwait(false);
        }

        var stamp = TransferConnectionStamp(identity);
        var resources = MoviePilotMediaParser.ParseResources(data, null, null)
            .Select(resource => resource with { ConnectionStamp = stamp }).ToList();
        Log.Info(Category, $"MoviePilot 上次搜索缓存：{resources.Count} 个资源");
        var diagnostics = data.ValueKind == System.Text.Json.JsonValueKind.Object
            && data.TryGetProperty("results", out var items) && items.ValueKind == System.Text.Json.JsonValueKind.Array
            && data.TryGetProperty("diagnostics", out var detail)
            ? MoviePilotSearchDiagnostics.Parse(detail, items.GetArrayLength()) : null;
        return new(resources, [], diagnostics);
    }

    private enum SearchKind { Keyword, Exact, Detail, Subtitle }

    private sealed class SearchRequest(SearchKind kind, string path, MoviePilotSearchPage? page = null)
    {
        public static SearchRequest Keyword(string text, string sites, MoviePilotSearchPage? page) =>
            new(SearchKind.Keyword, "search/title?keyword=" + Uri.EscapeDataString(text) + PageQuery(page) + sites, page);

        public static SearchRequest Exact(MoviePilotMedia media, MoviePilotMediaSearchOptions? options, string sites) =>
            new(SearchKind.Exact, ResourcePath(media, options) + sites) { Target = media };

        public static SearchRequest Detail(MoviePilotDetailSearch search, string sites, MoviePilotSearchPage? page) =>
            new(SearchKind.Detail, ResourcePath(search.Media, search.Options) + sites, page) { Target = search.Media };

        public static SearchRequest Subtitle(MoviePilotMedia media, int? episode, string sites) =>
            new(SearchKind.Subtitle, MediaPath("search/subtitle/media/", media) + DisplayQuery(media) + SeasonQuery(media)
                + (episode is > 0 ? "&episode=" + episode.Value.ToString(CultureInfo.InvariantCulture) : "") + sites);

        public MoviePilotMedia? Target { get; private init; }
        public bool IsContinuation => page is not null;
        public string FallbackMessage => kind == SearchKind.Subtitle ? "正在所选站点搜索字幕…" : "正在所选站点搜索资源…";

        // 关键词普通请求也带页号。详情只在流上分页，精确资源和字幕都不分页。
        public string RequirePlainPath() => IsContinuation ? throw new MoviePilotException("MoviePilot 未返回下一页，请重试") : path;

        public string StreamPath => kind switch
        {
            SearchKind.Keyword => path + "&manual_paging=true",
            SearchKind.Detail => path + "&manual_paging=true" + PageQuery(page),
            _ => path
        };

        // 流接口缺失时所有首轮都能回退。流请求失败时只允许详情和字幕首轮换接口。
        public bool CanFallbackAfter(MoviePilotException error) =>
            !IsContinuation && kind is (SearchKind.Detail or SearchKind.Subtitle)
            && error.Status != HttpStatusCode.Forbidden
            && error is not (MoviePilotSearchRejectedException or MoviePilotTokenExpiredException);

        private static string ResourcePath(MoviePilotMedia media, MoviePilotMediaSearchOptions? options)
        {
            var path = MediaPath("search/media/", media);
            if (options is not null)
                path += "&area=" + (options.Area == "imdbid" ? "imdbid" : "title") + DisplayQuery(media);
            return path + SeasonQuery(media);
        }

        private static string MediaPath(string prefix, MoviePilotMedia media) =>
            prefix + Uri.EscapeDataString(media.MediaId!) + "?media_source=" + Uri.EscapeDataString(media.MediaSource!)
            + (string.IsNullOrWhiteSpace(media.Type) ? "" : "&mtype=" + Uri.EscapeDataString(media.Type));

        private static string DisplayQuery(MoviePilotMedia media) =>
            "&title=" + Uri.EscapeDataString(media.Title) + (media.Year is { } year
                ? "&year=" + year.ToString(CultureInfo.InvariantCulture) : "");

        private static string SeasonQuery(MoviePilotMedia media) =>
            media.Season is >= 0 && media.Type == MoviePilotTransferRequest.TypeSeries
                ? "&season=" + media.Season.Value.ToString(CultureInfo.InvariantCulture) : "";

        private static string PageQuery(MoviePilotSearchPage? page) =>
            "&page=" + (page?.Number ?? 0).ToString(CultureInfo.InvariantCulture)
            + (page is null ? "" : "&source=" + Uri.EscapeDataString(page.Source));
    }

    private Task<MoviePilotSearchRead> ReadSearchAsync(SessionIdentity identity, SearchRequest request,
        IProgress<MoviePilotSearchProgress>? progress, CancellationToken cancellationToken) =>
        CallAsync(async (apiBase, token, client) =>
        {
            if (progress is not null)
            {
                var guarded = new ResourceSearchProgress(value =>
                {
                    CheckIdentity(identity, cancellationToken);
                    progress.Report(value);
                });
                try
                {
                    var streamed = await client.SearchStreamAsync(apiBase, token, request.StreamPath, guarded, cancellationToken).ConfigureAwait(false);
                    if (streamed is { } result) return result;
                }
                catch (MoviePilotException error) when (request.CanFallbackAfter(error))
                {
                    CheckIdentity(identity, cancellationToken);
                }
                guarded.Report(new(null, request.FallbackMessage));
            }
            var data = await client.GetAsync(apiBase, token, request.RequirePlainPath(), cancellationToken).ConfigureAwait(false);
            return new MoviePilotSearchRead(data, []);
        }, cancellationToken, identity);

    private sealed class ResourceSearchProgress(Action<MoviePilotSearchProgress> report) : IProgress<MoviePilotSearchProgress>
    {
        public void Report(MoviePilotSearchProgress value) => report(value);
    }

    /// <summary>
    /// 把一个种子加进 MoviePilot 的下载器（<c>download/add</c>）。对外副作用（真的开始下载），调用方须先二次确认。
    /// 整份 <c>torrent_info</c> 原样回传，可指定下载器与服务器保存路径。
    /// </summary>
    public async Task DownloadAsync(MoviePilotResource resource, CancellationToken cancellationToken, MoviePilotDownloadOptions? options = null)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var registration = resource.AniBtGeneration is not null ? ObserveAniBtOperation(operation) : null;
        cancellationToken = operation.Token;
        var identity = RequireResultConnection(resource.ConnectionStamp);
        if (resource.ConnectionGeneration is { } generation && generation != identity.Generation)
            throw new MoviePilotOperationBlockedException("MoviePilot 配置曾发生变化，请重新搜索 AniBT 资源");
        if (options?.Media is { } media && media.ConnectionGeneration != identity.Generation)
            throw new MoviePilotOperationBlockedException("MoviePilot 连接曾发生变化，请重新核对下载媒体");
        CheckAniBtResource(resource);
        var body = MoviePilotMediaParser.DownloadBody(resource, options);
        var path = body.ContainsKey("media_in") ? "download/" : "download/add";
        await _writes.SubmitAsync(identity, [DownloadKey(resource)], (apiBase, token, client) =>
            client.PostDownloadAsync(apiBase, token, path, body, cancellationToken), cancellationToken)
            .ConfigureAwait(false);

        Log.Info(Category, $"已把资源「{resource.Title}」加入 MoviePilot 下载");
    }

    /// <summary>
    /// 经 MoviePilot 取一张图（<c>system/cache/image</c>）。这个接口不认 Bearer 头，认的是网页端那枚资源 Cookie
    /// —— 而那枚 Cookie 由之前任何一趟带 Bearer 的 API 调用顺手种进客户端的 Cookie 罐子（见
    /// <see cref="MoviePilotClient"/> 构造器那段）；订阅列表或文件统计读取后再请求图片。服务器自己够得着图源
    /// （TMDB）还开着磁盘缓存，客户端直连不上图源时这条路是唯一能出图的。取不到抛异常，由调用方决定兜底。
    /// </summary>
    public Task<byte[]> FetchImageAsync(string url, CancellationToken cancellationToken)
    {
        var identity = CaptureIdentity();
        CheckIdentity(identity, cancellationToken);
        return FetchImageAsync(identity, url, cancellationToken);
    }

    /// <summary>Bind artwork reads to the current configuration generation before a page or row starts asynchronous work.</summary>
    public Func<string, CancellationToken, Task<byte[]>> CaptureImageFetcher()
    {
        lock (_sessionGate)
        {
            if (!Enabled) return UnavailableImageFetcher;
            try
            {
                var identity = CaptureIdentity();
                return _imageFetcher ??= (url, token) => FetchImageAsync(identity, url, token);
            }
            catch (MoviePilotException) { return UnavailableImageFetcher; }
        }
    }

    private static Task<byte[]> UnavailableImageFetcher(string url, CancellationToken cancellationToken) =>
        Task.FromCanceled<byte[]>(new CancellationToken(canceled: true));

    private async Task<byte[]> FetchImageAsync(SessionIdentity identity, string url, CancellationToken cancellationToken)
    {
        CheckIdentity(identity, cancellationToken);
        await _imageReads.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            MoviePilotClient client;
            lock (_sessionGate)
            {
                CheckIdentity(identity, cancellationToken);
                client = _session is { } session && session.Identity == identity ? session.Client : identity.Client;
            }
            // 排队不计入取图期限。上游单次抓图默认二十秒，十二秒会过早放弃未缓存的图。
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var proxy = MoviePilotAddress.Combine(
                identity.ApiBase, $"api/v1/system/cache/image?url={Uri.EscapeDataString(url)}");
            var bytes = await client.GetBytesAsync(proxy, timeout.Token).ConfigureAwait(false);
            CheckIdentity(identity, timeout.Token);
            return bytes;
        }
        finally { _imageReads.Release(); }
    }

    private Task<JsonElement> GetAsync(SessionIdentity identity, string path, CancellationToken cancellationToken) =>
        CallAsync((address, token, client) => client.GetAsync(address, token, path, cancellationToken), cancellationToken, identity);

    /// <summary>
    /// 一趟需要登录态的调用：先拿到（必要时现登录）会话，遇到令牌过期就作废、重登一次再重放。只重放一次 —— 重登
    /// 之后还 401 那是账号或权限的事，不是过期，再试也没用。泛型：整理那一半要整份回执（含失败的），不只 data。
    /// </summary>
    private async Task<T> CallAsync<T>(
        Func<Uri, string, MoviePilotClient, Task<T>> call,
        CancellationToken cancellationToken,
        SessionIdentity? expectedIdentity = null)
    {
        var identity = expectedIdentity ?? CaptureIdentity();
        var revision = Interlocked.Read(ref _availabilityRevision);
        try
        {
            var result = await CallWithSessionAsync(call, cancellationToken, identity).ConfigureAwait(false);
            SetAvailable(identity, revision, true);
            return result;
        }
        catch (Exception error) when (ConnectionFailed(error))
        {
            SetAvailable(identity, revision, false);
            throw;
        }
    }

    private async Task<T> CallWithSessionAsync<T>(
        Func<Uri, string, MoviePilotClient, Task<T>> call,
        CancellationToken cancellationToken,
        SessionIdentity identity)
    {
        for (var attempt = 0; ; attempt++)
        {
            var session = await EnsureSessionAsync(identity, cancellationToken).ConfigureAwait(false);
            CheckIdentity(identity, cancellationToken);
            try
            {
                var result = await call(identity.ApiBase, session.Session.AccessToken, session.Client).ConfigureAwait(false);
                CheckIdentity(identity, cancellationToken);
                return result;
            }
            catch (MoviePilotTokenExpiredException) when (attempt == 0)
            {
                lock (_sessionGate)
                {
                    CheckIdentity(identity, cancellationToken);
                    if (ReferenceEquals(_session, session)) _session = null;
                }
            }
        }
    }

    private SessionIdentity CaptureIdentity()
    {
        lock (_sessionGate)
        {
            var moviePilot = _settings.MoviePilot;
            if (!MoviePilotAddress.TryNormalize(moviePilot.Url, out var apiBase, out var error))
                throw new MoviePilotException(error);
            if (apiBase is null) throw new MoviePilotException("先在设置里填上 MoviePilot 的服务地址");
            if (_transportIdentity is { } existing && MatchesConfiguration(existing)) return existing;
            _imageFetcher = null;
            return _transportIdentity = new SessionIdentity(apiBase, moviePilot.Username?.Trim() ?? "", moviePilot.ProtectedPassword,
                Interlocked.Read(ref _connectionGeneration))
            { Client = _client.CreateConnection(apiBase) };
        }
    }

    private void CheckIdentity(SessionIdentity identity, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var current = _settings.MoviePilot;
        if (!current.Enabled)
            throw new OperationCanceledException("MoviePilot 已关闭，请重新启用后操作", cancellationToken);
        if (!MatchesConfiguration(identity))
            throw new OperationCanceledException("MoviePilot 登录配置已改变，请重新操作", cancellationToken);
    }

    private async Task<CachedSession> EnsureSessionAsync(SessionIdentity identity, CancellationToken cancellationToken)
    {
        lock (_sessionGate)
        {
            CheckIdentity(identity, cancellationToken);
            if (_session is { } cached && cached.Identity == identity) return cached;
            if (_twoFactorIdentity == identity) throw new MoviePilotTwoFactorRequiredException();
            _session = null;
        }

        await _signIn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_sessionGate)
            {
                CheckIdentity(identity, cancellationToken);
                if (_session is { } cached && cached.Identity == identity) return cached;
                if (_twoFactorIdentity == identity) throw new MoviePilotTwoFactorRequiredException();
            }

            var password = _credentials.GetPassword(identity.ProtectedPassword);
            if (identity.Username.Length == 0 || password.Length == 0)
                throw new MoviePilotException("MoviePilot 还没填用户名或密码，先去设置里连一下");

            // Reauthentication cannot inherit the previous session’s resource cookies.
            var client = _client.CreateConnection(identity.ApiBase);
            MoviePilotSession session;
            try
            {
                session = await client.SignInAsync(identity.ApiBase, identity.Username, password, cancellationToken).ConfigureAwait(false);
            }
            catch (MoviePilotTwoFactorRequiredException)
            {
                CheckIdentity(identity, cancellationToken);
                RequireTwoFactor(identity);
                throw;
            }
            catch
            {
                CheckIdentity(identity, cancellationToken);
                throw;
            }
            lock (_sessionGate)
            {
                CheckIdentity(identity, cancellationToken);
                _session = new CachedSession(identity, session) { Client = client };
                return _session;
            }
        }
        finally
        {
            _signIn.Release();
        }
    }
}

// 跨搜索页保留最近一批媒体元数据。订阅状态、界面和提示都由新页面重新获取或生成。
internal sealed record MoviePilotSubscriptionMediaSearch(string ConnectionStamp, string Term, IReadOnlyList<MoviePilotMedia> Results);
