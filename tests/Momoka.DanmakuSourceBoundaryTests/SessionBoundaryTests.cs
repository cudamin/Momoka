using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Tests;
using static Momoka.Tests.TestHarness;

namespace DanmakuReview;

/// <summary>
/// 来源、隐私与输入草稿边界：直接驱动核心 <see cref="DanmakuSession"/>，只替代内存播放宿主与 HTTP。
/// </summary>
internal static class SessionBoundaryTests
{
    private const string SecretToken = "cipher-SECRET-legacy-token-9f3a";

    internal static void Register()
    {
        Test("来源边界专项不再切片播放器视图模型弹幕局部文件", () =>
        {
            var root = RepositoryRoot();
            var project = File.ReadAllText(Path.Combine(root,
                "tests/Momoka.DanmakuSourceBoundaryTests/Momoka.DanmakuSourceBoundaryTests.csproj"));
            var extract = File.ReadAllText(Path.Combine(root,
                "tests/Momoka.DanmakuSourceBoundaryTests/extract.py"));
            Assert.DoesNotContain("Host.g.cs", project);
            Assert.DoesNotContain("Host.g.cs", extract);
            Assert.DoesNotContain("PlayerViewModel.Danmaku", project);
            Assert.DoesNotContain("PlayerViewModel.Danmaku", extract);
        });

        Test("R14-003 service off/on keeps current draft while revoking send context", () =>
        {
            var settings = Settings(autoMatch: false);
            using var fixture = new SessionBoundaryFixture(settings);
            var session = fixture.Session;
            session.Reset(Movie());
            session.OnScriptReady(1);
            session.Draft = "draft";
            var original = session.InputContext;

            settings.Danmaku.Enabled = false;
            session.OnSettingsChanged();
            Assert.Equal("draft", session.Draft);
            Assert.True(original != session.InputContext, "关闭弹幕应作废旧输入上下文");
            var disabled = WaitInputState(fixture, session.InputContext);
            Assert.True(disabled.PreserveDraft, "关闭弹幕重载连接后应保留草稿");
            Assert.False(disabled.Visible);

            var beforeEnable = session.InputContext;
            settings.Danmaku.Enabled = true;
            session.OnSettingsChanged();
            Assert.Equal("draft", session.Draft);
            Assert.True(beforeEnable != session.InputContext, "重新启用弹幕应换新输入上下文");
            Assert.True(WaitInputState(fixture, session.InputContext).PreserveDraft);

            session.LoadAsync(new DandanPlayEpisode(20001, "manual official selection", "one")).GetAwaiter().GetResult();
            Assert.True(session.Fetched);
            Assert.Equal("draft", session.Draft, "换弹幕库保留输入草稿");

            var beforeReset = session.InputContext;
            session.Reset(Movie("movie-2"));
            Assert.Equal("", session.Draft, "换片清空输入草稿");
            Assert.True(beforeReset != session.InputContext);
            var resetState = WaitInputState(fixture, session.InputContext);
            Assert.False(resetState.PreserveDraft);
            Assert.False(resetState.CanSend);
        });

        foreach (var change in new[] { "related", "address", "token" })
            foreach (var dandan in new[] { false, true })
                Test($"danmaku reload identity {change} dandan={dandan}", () =>
                {
                    var settings = Settings(dandan ? DanmakuSourceMode.Both : DanmakuSourceMode.DanmuApi);
                    using var fixture = new SessionBoundaryFixture(settings);
                    var session = fixture.Session;
                    session.Reset(Movie());
                    session.OnScriptReady(1);
                    var custom = new DandanPlayEpisode(10002, "anonymous A result", "episode 1");
                    var official = new DandanPlayEpisode(20001, "dandan result", "episode 1");
                    var selections = dandan
                        ? new[]
                        {
                            new DanmakuSelection(DanmakuSource.DandanPlay, official),
                            new DanmakuSelection(DanmakuSource.DanmuApi, custom)
                        }
                        : [new DanmakuSelection(DanmakuSource.DanmuApi, custom)];
                    session.LoadSourcesAsync(selections).GetAwaiter().GetResult();
                    Assert.True(session.Fetched);
                    settings.Danmaku.AutoMatch = true;

                    var transfer = session.Transfer;
                    var version = session.ConnectionVersion;
                    var mark = fixture.Transport.Count;
                    if (change == "related") settings.Danmaku.WithRelated = !settings.Danmaku.WithRelated;
                    else if (change == "address") settings.Danmaku.DanmuApiBaseUrl = "https://source-b.invalid/";
                    else settings.Danmaku.ProtectedDanmuApiToken = SecretToken;

                    var reloads = dandan || change != "token";
                    var completed = reloads
                        ? fixture.Host.WaitForAsync<DanmakuCommand.Begin>(begin => begin.Transfer > transfer)
                        : null;
                    var ring = change == "token" ? new RingBufferLogSink(300) : null;
                    if (ring is not null) Log.UseSink(ring);
                    try { session.OnSettingsChanged(); }
                    finally { if (ring is not null) Log.UseSink(NullLogSink.Instance); }
                    Assert.True(session.ConnectionVersion > version, "连接变化应推进连接版本并触发重载");
                    if (completed is not null)
                        completed.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();

                    var after = fixture.Transport.Requests.Skip(mark).ToArray();
                    if (change == "related")
                    {
                        Assert.True(session.Fetched);
                        if (dandan)
                        {
                            Assert.Equal(20001L, session.DandanEpisode!.EpisodeId);
                            Assert.Equal(10002L, session.DanmuApiEpisode!.EpisodeId);
                            Assert.Equal(2, session.DandanCount);
                            Assert.Equal(3, session.DanmuApiCount);
                        }
                        else
                        {
                            Assert.Null(session.DandanEpisode);
                            Assert.Equal(10002L, session.DanmuApiEpisode!.EpisodeId);
                            Assert.Equal(3, session.DanmuApiCount);
                        }
                        Assert.False(after.Any(request => request.IsSearchOrMatch), "关联弹幕选项变化不应触发自动匹配");
                    }
                    else if (change == "address")
                    {
                        Assert.True(session.Fetched);
                        if (dandan)
                        {
                            Assert.Equal(20001L, session.DandanEpisode!.EpisodeId);
                            Assert.Null(session.DanmuApiEpisode, "旧地址的 danmu_api 选集不再沿用");
                            Assert.Equal(2, session.DandanCount);
                            Assert.Equal(0, session.DanmuApiCount);
                            Assert.False(after.Any(request => request.Uri.Host.Equals("source-a.invalid",
                                StringComparison.OrdinalIgnoreCase)), "地址变更不应再访问旧 danmu_api");
                            Assert.False(after.Any(request => request.IsSearchOrMatch), "合并模式地址变更只重载保留的弹弹play选择");
                        }
                        else
                        {
                            Assert.Null(session.DandanEpisode);
                            Assert.Equal(330001L, session.DanmuApiEpisode!.EpisodeId);
                            Assert.Equal(1, session.DanmuApiCount);
                            Assert.True(after.Any(request => request.Uri.Host.Equals("source-b.invalid",
                                StringComparison.OrdinalIgnoreCase)), "应使用新地址重新匹配");
                            Assert.True(after.Any(request => request.IsSearchOrMatch), "danmu_api 单源地址变更应重新自动匹配");
                            Assert.False(after.Any(request => request.Uri.AbsolutePath == "/api/v2/comment/10002"),
                                "旧地址旧选集不应重载");
                        }
                    }
                    else
                    {
                        Assert.True(ring is not null);
                        var logs = string.Join("\n", ring!.Snapshot().Select(entry => entry + "\n" + entry.Detail));
                        Assert.Contains("弹幕连接变更", logs);
                        Assert.Contains("旧令牌=待清除", logs);
                        Assert.DoesNotContain(SecretToken, logs);
                        Assert.DoesNotContain(SecretToken, session.Status);
                        Assert.DoesNotContain(SecretToken, session.Label);
                        Assert.DoesNotContain(SecretToken, session.Warning);
                        Assert.DoesNotContain(SecretToken, string.Join("\n",
                            fixture.Host.Commands.Select(command => command.ToString() ?? "")));
                        Assert.DoesNotContain(SecretToken, string.Join("\n",
                            fixture.Host.Notices.Select(notice => notice.ToString())));
                        if (dandan)
                        {
                            Assert.True(session.Available);
                            Assert.True(session.Fetched);
                            Assert.Equal(20001L, session.DandanEpisode!.EpisodeId);
                            Assert.Null(session.DanmuApiEpisode, "旧令牌使 danmu_api 不可用，旧自部署选择作废");
                            Assert.Equal(2, session.DandanCount);
                            Assert.Equal(0, session.DanmuApiCount);
                            Assert.False(after.Any(request => request.IsSearchOrMatch), "合并模式令牌变更只重载弹弹play");
                            Assert.False(after.Any(request => request.Uri.Host.Equals("source-a.invalid",
                                StringComparison.OrdinalIgnoreCase)), "旧令牌未清除不得请求 danmu_api");
                        }
                        else
                        {
                            Assert.False(session.Available);
                            Assert.False(session.Fetched);
                            Assert.Equal(0, session.Comments.Count);
                            Assert.Equal(0, session.DandanCount);
                            Assert.Equal(0, session.DanmuApiCount);
                            Assert.Equal("", session.Label);
                            Assert.Equal("", session.Warning);
                            Assert.Equal(session.DefaultStatus, session.Status);
                            Assert.Equal(0, after.Length, "旧令牌使来源不可用，不应发出任何请求");
                        }
                    }
                });

        Test("弹幕会话：旧令牌未清除阻断 danmu_api 请求且日志不泄露密文", () =>
        {
            var ring = new RingBufferLogSink(300);
            Log.UseSink(ring);
            try
            {
                var settings = Settings(DanmakuSourceMode.DanmuApi);
                using var fixture = new SessionBoundaryFixture(settings);
                var session = fixture.Session;
                session.Reset(Movie());
                session.OnScriptReady(1);
                Assert.True(session.Available);

                settings.Danmaku.ProtectedDanmuApiToken = SecretToken;
                var version = session.ConnectionVersion;
                var mark = fixture.Transport.Count;
                session.OnSettingsChanged();
                Assert.True(session.ConnectionVersion > version);
                Assert.False(session.Available);
                Assert.False(session.Fetched);
                Assert.Equal(0, session.Comments.Count);
                Assert.Equal(0, session.DandanCount);
                Assert.Equal(0, session.DanmuApiCount);
                Assert.Equal("", session.Label);
                Assert.Equal("", session.Warning);
                Assert.Equal(session.DefaultStatus, session.Status);

                session.LoadAsync(new DandanPlayEpisode(10002, "anonymous", "one"), DanmakuSource.DanmuApi)
                    .GetAwaiter().GetResult();
                Assert.Null(session.LoadSourcesAsync([
                    new DanmakuSelection(DanmakuSource.DanmuApi, new DandanPlayEpisode(10002, "anonymous", "one"))
                ]).GetAwaiter().GetResult());
                var search = session.SearchAsync("测试作品", "1", DanmakuSource.DanmuApi).GetAwaiter().GetResult();
                Assert.Equal(0, search.Episodes.Count);
                session.AutoMatchAsync(Movie()).GetAwaiter().GetResult();
                Assert.Equal(mark, fixture.Transport.Count);
                Assert.False(session.Fetched);

                var logs = string.Join("\n", ring.Snapshot().Select(entry => entry + "\n" + entry.Detail));
                Assert.Contains("弹幕连接变更", logs);
                Assert.Contains("旧令牌=待清除", logs);
                Assert.DoesNotContain(SecretToken, logs);
                Assert.DoesNotContain(SecretToken, session.Status);
                Assert.DoesNotContain(SecretToken, session.Label);
                Assert.DoesNotContain(SecretToken, session.Warning);
                Assert.DoesNotContain(SecretToken, string.Join("\n",
                    fixture.Host.Commands.Select(command => command.ToString() ?? "")));
                Assert.DoesNotContain(SecretToken, string.Join("\n",
                    fixture.Host.Notices.Select(notice => notice.ToString())));

                settings.Danmaku.ProtectedDanmuApiToken = "";
                session.OnSettingsChanged();
                Assert.True(session.Available);
                session.LoadAsync(new DandanPlayEpisode(10002, "anonymous", "one"), DanmakuSource.DanmuApi)
                    .GetAwaiter().GetResult();
                Assert.True(session.Fetched);
                Assert.Equal(3, session.DanmuApiCount);
                Assert.True(fixture.Transport.Count > mark);
                logs = string.Join("\n", ring.Snapshot().Select(entry => entry + "\n" + entry.Detail));
                Assert.DoesNotContain(SecretToken, logs);
            }
            finally { Log.UseSink(NullLogSink.Instance); }
        });

        foreach (var original in new[] { DanmakuSourceMode.DandanPlay, DanmakuSourceMode.DanmuApi })
            foreach (var autoMatch in new[] { false, true })
                Test($"DM-002 扩充来源保留原选择 original={original} auto={autoMatch}", () =>
                {
                    var settings = Settings(original);
                    using var fixture = new SessionBoundaryFixture(settings);
                    var session = fixture.Session;
                    session.Reset(Movie());
                    session.OnScriptReady(1);
                    var custom = new DandanPlayEpisode(10002, "manual custom selection", "one");
                    var official = new DandanPlayEpisode(20001, "manual official selection", "one");
                    var originalEpisode = original == DanmakuSourceMode.DandanPlay ? official : custom;
                    var originalSource = original == DanmakuSourceMode.DandanPlay
                        ? DanmakuSource.DandanPlay : DanmakuSource.DanmuApi;
                    session.LoadAsync(originalEpisode, originalSource).GetAwaiter().GetResult();
                    Assert.True(session.Fetched);

                    var transfer = session.Transfer;
                    var mark = fixture.Transport.Count;
                    settings.Danmaku.Source = DanmakuSourceMode.Both;
                    settings.Danmaku.AutoMatch = autoMatch;
                    var completed = fixture.Host.WaitForAsync<DanmakuCommand.Begin>(begin => begin.Transfer > transfer);
                    session.OnSettingsChanged();
                    completed.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                    var after = fixture.Transport.Requests.Skip(mark).ToArray();
                    Assert.True(session.Fetched);

                    if (!autoMatch)
                    {
                        if (original == DanmakuSourceMode.DandanPlay)
                        {
                            Assert.Equal(20001L, session.DandanEpisode!.EpisodeId);
                            Assert.Equal(2, session.DandanCount);
                            Assert.Null(session.DanmuApiEpisode);
                            Assert.Equal(0, session.DanmuApiCount);
                            Assert.False(after.Any(request => request.Uri.Host.Equals("source-a.invalid",
                                StringComparison.OrdinalIgnoreCase)), "关闭自动匹配时不查询新增 danmu_api");
                        }
                        else
                        {
                            Assert.Null(session.DandanEpisode);
                            Assert.Equal(10002L, session.DanmuApiEpisode!.EpisodeId);
                            Assert.Equal(3, session.DanmuApiCount);
                            Assert.Equal(0, session.DandanCount);
                            Assert.False(after.Any(request => request.Uri.Host.Equals("api.dandanplay.net",
                                StringComparison.OrdinalIgnoreCase)), "关闭自动匹配时不查询新增弹弹play");
                        }
                        Assert.False(after.Any(request => request.IsSearchOrMatch), "关闭自动匹配只重载保留选择，不补匹配");
                    }
                    else if (original == DanmakuSourceMode.DandanPlay)
                    {
                        Assert.Equal(20001L, session.DandanEpisode!.EpisodeId);
                        Assert.Equal(2, session.DandanCount);
                        Assert.Equal(330001L, session.DanmuApiEpisode!.EpisodeId);
                        Assert.Equal(1, session.DanmuApiCount);
                        Assert.True(after.Any(request => request.Uri.AbsolutePath == "/api/v2/match"
                            && request.Uri.Host.Equals("source-a.invalid", StringComparison.OrdinalIgnoreCase)),
                            "扩充到 danmu_api 时应只补匹配新增来源");
                        Assert.False(after.Any(request => request.IsSearchOrMatch
                            && request.Uri.Host.Equals("api.dandanplay.net", StringComparison.OrdinalIgnoreCase)),
                            "保留的弹弹play不应重新匹配");
                    }
                    else
                    {
                        Assert.Equal(230001L, session.DandanEpisode!.EpisodeId);
                        Assert.Equal(1, session.DandanCount);
                        Assert.Equal(10002L, session.DanmuApiEpisode!.EpisodeId);
                        Assert.Equal(3, session.DanmuApiCount);
                        Assert.True(after.Any(request => request.IsSearchOrMatch
                            && request.Uri.Host.Equals("api.dandanplay.net", StringComparison.OrdinalIgnoreCase)),
                            "扩充到弹弹play时应只补匹配新增来源");
                        Assert.False(after.Any(request => request.Uri.AbsolutePath == "/api/v2/match"
                            && request.Uri.Host.Equals("source-a.invalid", StringComparison.OrdinalIgnoreCase)),
                            "保留的 danmu_api 不应重新匹配");
                    }
                });

        Test("DM-002 缩减来源只重载保留选择，不再自动匹配", () =>
        {
            var settings = Settings(DanmakuSourceMode.Both);
            using var fixture = new SessionBoundaryFixture(settings);
            var session = fixture.Session;
            session.Reset(Movie());
            session.OnScriptReady(1);
            session.LoadSourcesAsync([
                new DanmakuSelection(DanmakuSource.DandanPlay, new DandanPlayEpisode(20001, "official", "one")),
                new DanmakuSelection(DanmakuSource.DanmuApi, new DandanPlayEpisode(10002, "custom", "one"))
            ]).GetAwaiter().GetResult();
            Assert.True(session.Fetched);

            var transfer = session.Transfer;
            var mark = fixture.Transport.Count;
            settings.Danmaku.AutoMatch = true;
            settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            var completed = fixture.Host.WaitForAsync<DanmakuCommand.Begin>(begin => begin.Transfer > transfer);
            session.OnSettingsChanged();
            completed.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            var after = fixture.Transport.Requests.Skip(mark).ToArray();

            Assert.False(after.Any(request => request.IsSearchOrMatch), "缩减来源不补自动匹配");
            Assert.False(after.Any(request => request.Uri.Host.Equals("source-a.invalid",
                StringComparison.OrdinalIgnoreCase)), "缩减掉 danmu_api 后不应再请求自部署来源");
            Assert.True(session.Fetched);
            Assert.Equal(20001L, session.DandanEpisode!.EpisodeId);
            Assert.Equal(2, session.DandanCount);
            Assert.Null(session.DanmuApiEpisode);
            Assert.Equal(0, session.DanmuApiCount);
            Assert.Equal(2, session.Comments.Count);
        });
    }

    private static AppSettings Settings(DanmakuSourceMode source = DanmakuSourceMode.Both, bool autoMatch = false)
    {
        var settings = new AppSettings();
        settings.Danmaku.Enabled = true;
        settings.Danmaku.AutoMatch = autoMatch;
        settings.Danmaku.Source = source;
        settings.Danmaku.DanmuApiBaseUrl = "https://source-a.invalid/";
        return settings;
    }

    private static EmbyItem Movie(string id = "movie-1") =>
        new() { Id = id, Type = EmbyItemType.Movie, Name = "测试作品" };

    private static DanmakuCommand.InputState WaitInputState(SessionBoundaryFixture fixture, string context) =>
        fixture.Host.WaitForAsync<DanmakuCommand.InputState>(state => state.Context == context)
            .WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return directory!.FullName;
    }
}

/// <summary>直接驱动核心 <see cref="DanmakuSession"/> 的轻量夹具；只替代播放宿主与 HTTP 边界。</summary>
internal sealed class SessionBoundaryFixture : IDisposable
{
    private const string OfficialSearchJson =
        """{"success":true,"errorCode":0,"hasMore":false,"animes":[{"animeId":23,"animeTitle":"测试作品","episodes":[{"episodeId":230001,"episodeTitle":"正片"}]}]}""";
    private const string CustomSearchJson =
        """{"success":true,"errorCode":0,"hasMore":false,"animes":[{"animeId":33,"animeTitle":"测试作品","episodes":[{"episodeId":330001,"episodeTitle":"正片"}]}]}""";
    private const string MatchJson =
        """{"success":true,"errorCode":0,"isMatched":true,"matches":[{"episodeId":330001,"animeTitle":"测试作品","episodeTitle":"正片"}]}""";
    private const string EmptyAnimeJson = """{"success":true,"errorCode":0,"animes":[]}""";

    private readonly string _root = Path.Combine(Path.GetTempPath(),
        "Momoka-danmaku-source-boundary-" + Guid.NewGuid().ToString("N"));

    internal AppSettings Settings { get; }
    internal BoundaryHost Host { get; } = new();
    internal BoundaryTransport Transport { get; } = new();
    internal DandanPlayClient Client { get; }
    internal DanmakuSession Session { get; }

    internal SessionBoundaryFixture(AppSettings settings)
    {
        Settings = settings;
        Directory.CreateDirectory(_root);
        Client = new DandanPlayClient(settings, Path.Combine(_root, "cache"), Transport,
            () => new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero), new ProbeCredentials());
        Transport.Handler = (request, _) => Task.FromResult(DefaultResponse(request));
        Session = new DanmakuSession(Client, settings, Host);
    }

    private static HttpResponseMessage DefaultResponse(BoundaryRequest request)
    {
        var uri = request.Uri;
        var official = uri.Host.Equals("api.dandanplay.net", StringComparison.OrdinalIgnoreCase);
        if (uri.AbsolutePath.StartsWith("/api/v2/comment/", StringComparison.Ordinal))
        {
            var id = long.Parse(uri.AbsolutePath["/api/v2/comment/".Length..], CultureInfo.InvariantCulture);
            var count = official ? id == 20001 ? 2 : 1 : id == 10002 ? 3 : 1;
            return Json(CommentsJson(count));
        }
        if (uri.AbsolutePath == "/api/v2/search/episodes")
            return Json(official ? OfficialSearchJson : CustomSearchJson);
        if (uri.AbsolutePath == "/api/v2/search/anime") return Json(EmptyAnimeJson);
        if (uri.AbsolutePath == "/api/v2/match") return Json(MatchJson);
        return Json("""{"success":false,"errorCode":404,"errorMessage":"未知路径"}""", HttpStatusCode.NotFound);
    }

    private static string CommentsJson(int count)
    {
        var comments = Enumerable.Range(0, count)
            .Select(index => new { p = $"{index + 2},1,16777215,user", m = $"匿名弹幕{index + 1}" });
        return JsonSerializer.Serialize(new { count, comments });
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public void Dispose()
    {
        Session.Dispose();
        Client.Dispose();
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class ProbeCredentials : IDandanPlayCredentialSource
    {
        public Task<DandanPlayCredential> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DandanPlayCredential("anonymous-app", "anonymous-secret", "fixture-kid"));

        public void Invalidate() { }
    }
}

internal sealed record BoundaryRequest(Uri Uri, HttpMethod Method, string Body)
{
    internal bool IsSearchOrMatch =>
        Method == HttpMethod.Post && Uri.AbsolutePath == "/api/v2/match"
        || Uri.AbsolutePath.StartsWith("/api/v2/search/", StringComparison.Ordinal);
}

internal sealed class BoundaryTransport : HttpMessageHandler
{
    private readonly List<BoundaryRequest> _requests = [];

    internal Func<BoundaryRequest, CancellationToken, Task<HttpResponseMessage>> Handler { get; set; } =
        (_, _) => throw new InvalidOperationException("测试未设置 HTTP 处理器。");

    internal int Count { get { lock (_requests) return _requests.Count; } }

    internal IReadOnlyList<BoundaryRequest> Requests
    {
        get { lock (_requests) return [.. _requests]; }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content is null ? ""
            : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var snapshot = new BoundaryRequest(request.RequestUri!, request.Method, body);
        lock (_requests) _requests.Add(snapshot);
        return await Handler(snapshot, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class BoundaryHost : IDanmakuPlaybackHost
{
    private readonly List<DanmakuCommand> _commands = [];
    private readonly List<DanmakuNotice> _notices = [];
    private readonly List<(Func<DanmakuCommand, bool> Match, TaskCompletionSource<DanmakuCommand> Signal)> _waiters = [];

    public DanmakuPlaybackSnapshot Playback { get; set; } = new()
    {
        IsPlaying = true,
        CanControl = true,
        CanRender = true,
        HeadlessPlayback = true,
        PictureInHostWindow = false,
        PlayingWithSvp = false,
        Position = 0,
        Duration = 120,
        Generation = 1,
        ActiveFileGeneration = 0,
        Revision = 1
    };

    public IReadOnlyList<DanmakuCommand> Commands
    {
        get { lock (_commands) return [.. _commands]; }
    }

    public IReadOnlyList<DanmakuNotice> Notices
    {
        get { lock (_notices) return [.. _notices]; }
    }

    public bool IsCurrentPlayback(DanmakuPlaybackSnapshot snapshot) =>
        snapshot.Generation == Playback.Generation
        && snapshot.Revision == Playback.Revision
        && snapshot.ActiveFileGeneration == Playback.ActiveFileGeneration;

    public Task<EmbyItem?> GetItemAsync(EmbyItem anchor, string itemId, string fields,
        CancellationToken cancellationToken) => Task.FromResult<EmbyItem?>(null);

    public Task<IReadOnlyList<EmbyItem>> GetSeasonItemsAsync(EmbyItem anchor, string seriesId,
        CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<EmbyItem>>([]);

    public Task<FontCatalogue> GetFontsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(FontCatalogue.Empty);

    public Task<bool> DispatchAsync(DanmakuCommand command, CancellationToken cancellationToken = default)
    {
        List<TaskCompletionSource<DanmakuCommand>> notify = [];
        lock (_commands)
        {
            _commands.Add(command);
            for (var index = _waiters.Count - 1; index >= 0; index--)
            {
                if (!_waiters[index].Match(command)) continue;
                notify.Add(_waiters[index].Signal);
                _waiters.RemoveAt(index);
            }
        }
        foreach (var signal in notify) signal.TrySetResult(command);
        return Task.FromResult(true);
    }

    internal Task<TCommand> WaitForAsync<TCommand>(Func<TCommand, bool> predicate) where TCommand : DanmakuCommand
    {
        TaskCompletionSource<DanmakuCommand> signal;
        lock (_commands)
        {
            var existing = _commands.OfType<TCommand>().FirstOrDefault(predicate);
            if (existing is not null) return Task.FromResult(existing);
            signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add((command => command is TCommand typed && predicate(typed), signal));
        }
        return WaitCoreAsync(signal);

        static async Task<TCommand> WaitCoreAsync(TaskCompletionSource<DanmakuCommand> signal) =>
            (TCommand)await signal.Task.ConfigureAwait(false);
    }

    public void Notify(DanmakuNotice notice)
    {
        lock (_notices) _notices.Add(notice);
    }

    public void BroadcastPreferences() { }
}
