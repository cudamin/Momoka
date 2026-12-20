using System.Globalization;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Infrastructure;

namespace Momoka.Tests;

/// <summary>内存播放宿主：记录强类型弹幕指令、通知与偏好广播，不启动真实播放器或窗口。</summary>
internal sealed class DanmakuMemoryHost : IDanmakuPlaybackHost
{
    private readonly List<DanmakuCommand> _commands = [];
    private readonly List<DanmakuNotice> _notices = [];
    private DanmakuPlaybackSnapshot _playback = new()
    {
        IsPlaying = true,
        CanControl = true,
        CanRender = true,
        PictureInHostWindow = true,
        Generation = 1,
        ActiveFileGeneration = 0,
        Revision = 1
    };

    internal Func<Task>? ClearHook { get; set; }
    internal Func<Task>? PresentHook { get; set; }
    internal int BroadcastCount { get; private set; }

    public DanmakuPlaybackSnapshot Playback => _playback;
    public IReadOnlyList<DanmakuCommand> Commands
    {
        get { lock (_commands) return [.. _commands]; }
    }
    public IReadOnlyList<DanmakuNotice> Notices
    {
        get { lock (_notices) return [.. _notices]; }
    }

    internal void UpdatePlayback(Func<DanmakuPlaybackSnapshot, DanmakuPlaybackSnapshot> update) => _playback = update(_playback);

    internal void SwitchFile(bool sameWindow) => _playback = _playback with
    {
        Generation = _playback.Generation + 1,
        Revision = _playback.Revision + 1,
        ActiveFileGeneration = sameWindow ? (_playback.ActiveFileGeneration ?? 0) + 1 : 0
    };

    internal void InvalidatePlayback() => _playback = _playback with { Revision = _playback.Revision + 1 };

    internal void ClearCommands()
    {
        lock (_commands) _commands.Clear();
    }
    internal void ClearNotices()
    {
        lock (_notices) _notices.Clear();
    }

    public bool IsCurrentPlayback(DanmakuPlaybackSnapshot snapshot) =>
        snapshot.Generation == _playback.Generation
        && snapshot.Revision == _playback.Revision
        && snapshot.ActiveFileGeneration == _playback.ActiveFileGeneration;

    public async Task<bool> DispatchAsync(DanmakuCommand command, CancellationToken cancellationToken = default)
    {
        lock (_commands) _commands.Add(command);
        var hook = command switch
        {
            DanmakuCommand.Begin => PresentHook,
            DanmakuCommand.Clear => ClearHook,
            _ => null
        };
        if (hook is not null) await hook().ConfigureAwait(true);
        return true;
    }

    public void Notify(DanmakuNotice notice)
    {
        lock (_notices) _notices.Add(notice);
    }

    public void BroadcastPreferences() => BroadcastCount++;

    public Task<EmbyItem?> GetItemAsync(EmbyItem anchor, string itemId, string fields, CancellationToken cancellationToken) =>
        anchor.Source is null ? Task.FromResult<EmbyItem?>(null) : ReadItemAsync(anchor.Source, itemId, fields, cancellationToken);

    private static async Task<EmbyItem?> ReadItemAsync(EmbySessionScope source, string itemId, string fields,
        CancellationToken cancellationToken) =>
        await source.ExecuteAsync((client, token) => client.GetItemAsync(itemId, token, fields), cancellationToken)
            .ConfigureAwait(true);

    public Task<IReadOnlyList<EmbyItem>> GetSeasonItemsAsync(EmbyItem anchor, string seriesId,
        CancellationToken cancellationToken) =>
        anchor.Source is null
            ? Task.FromResult<IReadOnlyList<EmbyItem>>([])
            : ReadSeasonsAsync(anchor.Source, seriesId, cancellationToken);

    private static async Task<IReadOnlyList<EmbyItem>> ReadSeasonsAsync(EmbySessionScope source, string seriesId,
        CancellationToken cancellationToken)
    {
        var result = await source.ExecuteAsync((client, token) => client.GetItemsAsync(new ItemQuery
        {
            ParentId = seriesId,
            IncludeItemTypes = [EmbyItemType.Season],
            Fields = "PremiereDate",
            Limit = 100
        }, token), cancellationToken).ConfigureAwait(true);
        return result.Items;
    }

    public Task<FontCatalogue> GetFontsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(FontCatalogue.Empty);
}

/// <summary>直接驱动真实 <see cref="DanmakuSession"/> 的轻量夹具；只替代播放宿主与 UI 边界。</summary>
internal sealed class DanmakuSessionTestFixture : IDisposable
{
    internal AppSettings Settings { get; }
    internal DanmakuMemoryHost Host { get; }
    internal DanmakuSession Session { get; }

    internal DanmakuSessionTestFixture(DandanPlayClient client, AppSettings settings, DanmakuMatchStore? matches = null)
    {
        Settings = settings;
        Host = new DanmakuMemoryHost();
        Session = new DanmakuSession(client, settings, Host, matches: matches);
        // 新起播放后端时脚本序号从 1 开始；换片/握手场景会自行重置序号。
        Session.OnScriptReady(1);
    }

    internal bool DanmakuAvailable
    {
        get => Host.Playback.CanRender;
        set => Host.UpdatePlayback(playback => playback with { CanRender = value });
    }
    internal bool PictureInHostWindow
    {
        get => Host.Playback.PictureInHostWindow;
        set => Host.UpdatePlayback(playback => playback with { PictureInHostWindow = value });
    }
    internal bool HeadlessPlayback
    {
        get => Host.Playback.HeadlessPlayback;
        set => Host.UpdatePlayback(playback => playback with { HeadlessPlayback = value });
    }
    internal Func<Task>? ClearHook
    {
        get => Host.ClearHook;
        set => Host.ClearHook = value;
    }
    internal Func<Task>? PresentHook
    {
        get => Host.PresentHook;
        set => Host.PresentHook = value;
    }
    internal string DanmakuStatus => Session.Status;
    internal IReadOnlyList<DanmakuComment> Applied => Session.Comments;
    internal bool Fetched => Session.Fetched;
    internal IReadOnlyList<DanmakuComment> Comments => Session.Comments;
    internal IReadOnlyList<DandanPlayEpisode> Candidates => Session.Candidates;
    internal DandanPlayEpisode? DandanEpisode => Session.DandanEpisode;
    internal DandanPlayEpisode? CustomEpisode => Session.DanmuApiEpisode;
    internal int Pushes => Host.Commands.OfType<DanmakuCommand.Begin>().Count();
    internal long SerialForFixture => Session.Serial;
    internal int TransferForFixture => (int)Session.Transfer;
    internal long PreviousSerialForFixture => Session.PreviousSerial;
    internal bool DanmakuSearchIsMovie => Session.SearchIsMovie;
    internal DandanPlayTmdbId? DanmakuSearchTmdb => Session.SearchTmdb;
    internal string DanmakuSearchTitle => Session.SearchTitle;
    internal IReadOnlyList<string> MatchNotices => [.. Host.Notices.Select(notice => notice.Message)];

    internal void InvalidatePlayback() => Host.InvalidatePlayback();

    internal void SwitchForFixture(EmbyItem item, EmbyItem? parent = null, bool sameWindow = false)
    {
        Host.SwitchFile(sameWindow);
        Session.Reset(item, parent);
        if (!sameWindow) Session.OnScriptReady(1);
    }

    internal void HandshakeSwitchForFixture(EmbyItem item, bool sameWindow)
    {
        Host.SwitchFile(sameWindow);
        Session.Reset(item);
    }

    internal void ReadyForFixture(long serial) => Session.OnScriptReady(serial);

    internal void LoadedForFixture(int serial, int transfer, int count) =>
        Session.OnScriptLoaded($"{serial}:{transfer}:{count.ToString(CultureInfo.InvariantCulture)}");

    internal void ConfirmLastCommitForFixture(int count)
    {
        var commit = Host.Commands.OfType<DanmakuCommand.Commit>().Last();
        Session.OnScriptLoaded($"{commit.Serial}:{commit.Transfer}:{count.ToString(CultureInfo.InvariantCulture)}");
    }

    internal void ClearCommandsForFixture() => Host.ClearCommands();

    internal void ChangeSourceForFixture(DanmakuSourceMode mode)
    {
        Settings.Danmaku.Source = mode;
        Session.OnSettingsChanged();
    }

    internal void ChangeAutoMatchForFixture(bool value)
    {
        Settings.Danmaku.AutoMatch = value;
        Session.OnSettingsChanged();
    }

    internal void ChangeDanmakuShownForFixture(bool value)
    {
        Settings.Danmaku.Show = value;
        Session.OnSettingsChanged();
    }

    internal void ChangeConnectionForFixture(string address)
    {
        Settings.Danmaku.DanmuApiBaseUrl = address;
        Session.OnSettingsChanged();
    }

    internal Task LoadDanmakuAsync(DandanPlayEpisode episode) => Session.LoadAsync(episode);
    internal Task LoadDanmakuAsync(DandanPlayEpisode episode, DanmakuSource source) => Session.LoadAsync(episode, source);
    internal Task MatchForFixture(EmbyItem item) => Session.AutoMatchAsync(item);
    internal Task PushForFixtureAsync(IReadOnlyList<DanmakuComment>? comments = null) =>
        comments is null ? Session.PushAsync() : Session.PushSnapshotAsync(comments);
    internal Task<string> DanmakuEntryAirDateAsync() => Session.EntryAirDateAsync();
    internal Task<DandanPlaySearchResult> SearchDanmakuAsync(string title, string? episode,
        CancellationToken cancellationToken = default) => Session.SearchAsync(title, episode, cancellationToken);
    internal Task<DandanPlaySearchResult> SearchDanmakuAsync(string title, string? episode, DanmakuSource source,
        CancellationToken cancellationToken = default) => Session.SearchAsync(title, episode, source, cancellationToken);
    internal Task<DandanPlaySearchResult> SearchDanmakuAsync(string title, string? episode, int? season,
        DanmakuAirDate? airDate, DanmakuSource source, CancellationToken cancellationToken = default,
        DandanPlayTmdbId? tmdb = null, bool preferCurrentTmdb = true) =>
        Session.SearchAsync(title, episode, season, airDate, source, cancellationToken, tmdb, preferCurrentTmdb);
    internal Task<IReadOnlyList<DanmakuSourceSearch>> SearchDanmakuSourcesAsync(string title, string? episode,
        int? season, DanmakuAirDate? airDate, DandanPlayTmdbId? tmdb,
        IReadOnlyList<DanmakuSource>? only = null, CancellationToken cancellationToken = default) =>
        Session.SearchSourcesAsync(title, episode, season, airDate, tmdb, only, cancellationToken);

    internal async Task WaitForDanmakuReadyAsync()
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            if (Session.Fetched || Session.Status.Contains("已保存的弹幕匹配无法加载", StringComparison.Ordinal)) return;
            await Task.Delay(10).ConfigureAwait(true);
        }
        throw new TimeoutException("已保存的弹幕匹配既没有加载成功，也没有报告无法加载：" + Session.Status);
    }

    public void Dispose() => Session.Dispose();
}
