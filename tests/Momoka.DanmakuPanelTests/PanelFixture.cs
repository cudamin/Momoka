using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;

namespace Momoka.Tests;

/// <summary>
/// 用真实的 DanmakuSession 与核心 mpv 线协议适配器驱动独占原生面板。
/// 只在 HTTP 传输、命令接收器和宿主元数据/设置边界设替身。
/// </summary>
internal sealed class PanelFixture : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(),
        "momoka-danmaku-panel-tests-" + Guid.NewGuid().ToString("N"));

    public DateTimeOffset Now { get; set; } = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
    public AppSettings Settings { get; } = new();
    public EmbyItem Item { get; }
    public EmbyItem? Parent { get; }
    public PanelHost Host { get; } = new();
    public PanelTransport Transport { get; } = new();
    public FixedCredentialSource Credentials { get; } = new("fixture-app", "fixture-secret");
    public DandanPlayClient Client { get; }
    public DanmakuSession Session { get; }
    public IReadOnlyList<DandanPlayEpisode> NextResults { get; set; } =
        [new(123, "匿名作品", "第 2 集", 99, 1, "2020-01-02")];

    public PanelFixture(bool ready = true, bool movie = false, int season = 1)
    {
        if (movie)
        {
            Item = new EmbyItem { Id = "movie-1", Type = EmbyItemType.Movie, Name = "匿名电影" };
            Parent = null;
        }
        else
        {
            Item = new EmbyItem
            {
                Id = "ep-2",
                Type = EmbyItemType.Episode,
                Name = "第 2 集",
                SeriesId = "series-1",
                SeriesName = "匿名作品",
                ParentIndexNumber = season,
                IndexNumber = 2
            };
            Parent = new EmbyItem
            {
                Id = "series-1",
                Type = EmbyItemType.Series,
                Name = "匿名作品",
                ProviderIds = { ["Tmdb"] = "765" },
                PremiereDate = new DateTimeOffset(2020, 1, 2, 0, 0, 0, TimeSpan.Zero)
            };
        }
        Settings.Danmaku.Enabled = true;
        Settings.Danmaku.Source = DanmakuSourceMode.Both;
        Settings.Danmaku.DanmuApiBaseUrl = "https://fixture-danmaku.invalid";
        Settings.Danmaku.AutoMatch = false;
        Host.Playback = new DanmakuPlaybackSnapshot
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
            ActiveFileGeneration = 1,
            Revision = 1
        };
        Client = new DandanPlayClient(Settings, Path.Combine(_root, "cache"), Transport, () => Now, Credentials);
        Transport.Handler = (request, _) => Task.FromResult(DefaultResponse(request));
        Session = new DanmakuSession(Client, Settings, Host);
        Host.Attach(Session);
        Session.Reset(Item, Parent);
        if (ready) Session.OnScriptReady(1);
        // 会话 Reset 会按真实生产逻辑探活当前文件；清空夹具记录，让每个用例从打开面板前的干净日志开始。
        Host.ClearCommands();
        Transport.Clear();
    }

    public int Saves => Host.Saves;
    public IReadOnlyList<string[]> Commands => Host.Commands;
    public int Pings => Host.Commands.Count(command => command.Length >= 3
        && command[0] == "script-message-to" && command[1] == MpvDanmaku.ScriptName && command[2] == MpvDanmaku.Ping);
    public IReadOnlyList<JsonElement> PanelStates => [.. Host.Commands
        .Where(command => command.Length >= 3 && command[1] == MpvDanmaku.PanelState)
        .Select(command => JsonSerializer.Deserialize<JsonElement>(command[2]))];
    public string LastJson => Host.Commands.Last(command => command.Length >= 3 && command[1] == MpvDanmaku.PanelState)[2];
    public JsonElement LastState => JsonSerializer.Deserialize<JsonElement>(LastJson);
    public string Context => LastState.GetProperty("context").GetString()!;
    public PanelRequestRecord[] SearchRequests => [.. Transport.Requests
        .Where(request => request.Uri.AbsolutePath.EndsWith("/api/v2/search/episodes", StringComparison.Ordinal))];
    public PanelRequestRecord[] CommentRequests => [.. Transport.Requests
        .Where(request => request.Uri.AbsolutePath.StartsWith("/api/v2/comment/", StringComparison.Ordinal))];

    public Task OpenAsync() => Session.OpenPanelAsync();

    /// <summary>把原始 JSON 动作交给真实 Core mpv 线协议解析器，再驱动真实 DanmakuSession。</summary>
    public Task ActAsync(object action)
    {
        var payload = JsonSerializer.Serialize(action);
        var request = MpvDanmakuWire.ParsePanelRequest(payload);
        return request is null ? Task.CompletedTask : Session.HandlePanelRequestAsync(request);
    }

    public Task ActPayloadAsync(string payload)
    {
        var request = MpvDanmakuWire.ParsePanelRequest(payload);
        return request is null ? Task.CompletedTask : Session.HandlePanelRequestAsync(request);
    }

    public void SwitchPlayback() => Host.Playback = Host.Playback with { Revision = Host.Playback.Revision + 1 };

    public void SwitchFile() =>
        Host.Playback = Host.Playback with { ActiveFileGeneration = Host.Playback.ActiveFileGeneration + 1 };

    /// <summary>走真实设置边界触发连接版本推进，模拟壳广播设置后回收设置变更。</summary>
    public void ChangeConnection()
    {
        Settings.Danmaku.Source = Settings.Danmaku.Source == DanmakuSourceMode.Both
            ? DanmakuSourceMode.DanmuApi
            : DanmakuSourceMode.Both;
        Session.OnSettingsChanged();
    }

    public HttpResponseMessage DefaultResponse(PanelRequestRecord request)
    {
        var path = request.Uri.AbsolutePath;
        if (path.StartsWith("/api/v2/comment/", StringComparison.Ordinal)) return Reply(CommentBody);
        if (path == "/api/v2/search/episodes") return Reply(BuildSearchBody());
        if (path == "/api/v2/search/anime") return Reply(AnimeMetaJson);
        return Reply("""{"success":false,"errorCode":404,"errorMessage":"未知路径"}""", HttpStatusCode.NotFound);
    }

    public HttpResponseMessage SearchResponse() => Reply(BuildSearchBody());
    public HttpResponseMessage CommentResponse() => Reply(CommentBody);

    public string BuildSearchBody()
    {
        var first = NextResults[0];
        return JsonSerializer.Serialize(new
        {
            success = true,
            errorCode = 0,
            animes = new[]
            {
                new
                {
                    animeId = first.AnimeId > 0 ? first.AnimeId : 99,
                    animeTitle = first.AnimeTitle,
                    episodes = NextResults.Select(result => new
                    {
                        episodeId = result.EpisodeId,
                        episodeTitle = result.EpisodeTitle
                    })
                }
            }
        });
    }

    private const string AnimeMetaJson =
        """{"success":true,"errorCode":0,"animes":[{"animeId":99,"startDate":"2020-01-02"}]}""";

    private const string CommentBody =
        """{"count":1,"comments":[{"p":"5,1,16777215,user","m":"匿名弹幕"}]}""";

    public static HttpResponseMessage Reply(string body, HttpStatusCode code = HttpStatusCode.OK) =>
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
}

internal sealed record PanelRequestRecord(Uri Uri, IReadOnlyDictionary<string, string> Headers, HttpMethod Method, string Body);

internal sealed class PanelHost : IDanmakuPlaybackHost
{
    public DanmakuPlaybackSnapshot Playback { get; set; }
    public bool CurrentPlayback { get; set; } = true;
    public int Saves { get; private set; }
    public List<DanmakuNotice> Notices { get; } = [];
    public RecordingReceiver Receiver { get; } = new();
    public MpvDanmakuWire Wire { get; }
    public IReadOnlyList<string[]> Commands => Receiver.Snapshot;
    private DanmakuSession? _session;

    public PanelHost()
    {
        Wire = new MpvDanmakuWire(Receiver);
        Receiver.FileGuard = () => (Playback.Generation, Playback.ActiveFileGeneration);
    }

    public void Attach(DanmakuSession session) => _session = session;

    public void ClearCommands() => Receiver.Clear();

    public bool IsCurrentPlayback(DanmakuPlaybackSnapshot snapshot) => CurrentPlayback
        && snapshot.Generation == Playback.Generation
        && snapshot.Revision == Playback.Revision
        && snapshot.ActiveFileGeneration == Playback.ActiveFileGeneration;

    public Task<EmbyItem?> GetItemAsync(EmbyItem anchor, string itemId, string fields,
        CancellationToken cancellationToken) => Task.FromResult<EmbyItem?>(null);

    public Func<EmbyItem, string, CancellationToken, Task<IReadOnlyList<EmbyItem>>>? SeasonItemsHandler { get; set; }

    public Task<IReadOnlyList<EmbyItem>> GetSeasonItemsAsync(EmbyItem anchor, string seriesId,
        CancellationToken cancellationToken) => SeasonItemsHandler is { } handler
            ? handler(anchor, seriesId, cancellationToken)
            : Task.FromResult<IReadOnlyList<EmbyItem>>([]);

    public Task<FontCatalogue> GetFontsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(FontCatalogue.Empty.Including("匿名字体"));

    public Task<bool> DispatchAsync(DanmakuCommand command, CancellationToken cancellationToken = default) =>
        Wire.DispatchAsync(command, cancellationToken);

    public void Notify(DanmakuNotice notice) => Notices.Add(notice);

    /// <summary>保存偏好后同步触发设置变更回收，模拟桌面壳 ShellPrefs 广播路径。</summary>
    public void BroadcastPreferences()
    {
        Saves++;
        _session?.OnSettingsChanged();
    }
}

internal sealed class RecordingReceiver : IMpvDanmakuCommandReceiver
{
    private readonly List<string[]> _commands = [];

    public Func<(long Generation, long? FileGeneration)>? FileGuard { get; set; }

    public IReadOnlyList<string[]> Snapshot
    {
        get { lock (_commands) return [.. _commands]; }
    }

    public void Clear()
    {
        lock (_commands) _commands.Clear();
    }

    public Task<bool> CommandAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
    {
        lock (_commands) _commands.Add([.. arguments]);
        return Task.FromResult(true);
    }

    public Task<bool> CommandForActiveFileAsync(long generation, long? fileGeneration,
        IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
    {
        if (FileGuard is { } guard)
        {
            var (currentGeneration, currentFile) = guard();
            if (generation != currentGeneration || fileGeneration != currentFile) return Task.FromResult(false);
        }
        lock (_commands) _commands.Add([.. arguments]);
        return Task.FromResult(true);
    }
}

internal sealed class PanelTransport : HttpMessageHandler
{
    private readonly List<PanelRequestRecord> _requests = [];

    public IReadOnlyList<PanelRequestRecord> Requests
    {
        get { lock (_requests) return [.. _requests]; }
    }

    public Func<PanelRequestRecord, CancellationToken, Task<HttpResponseMessage>> Handler { get; set; } =
        (_, _) => throw new InvalidOperationException("测试未设置 HTTP 处理器。");

    public void Clear()
    {
        lock (_requests) _requests.Clear();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)
            .ConfigureAwait(false);
        var snapshot = new PanelRequestRecord(request.RequestUri!,
            request.Headers.ToDictionary(pair => pair.Key, pair => string.Join(',', pair.Value),
                StringComparer.OrdinalIgnoreCase), request.Method, body);
        lock (_requests) _requests.Add(snapshot);
        return await Handler(snapshot, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class FixedCredentialSource(string appId, string secret) : IDandanPlayCredentialSource
{
    public Task<DandanPlayCredential> GetAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new DandanPlayCredential(appId, secret, "fixture-kid"));

    public void Invalidate() { }
}
