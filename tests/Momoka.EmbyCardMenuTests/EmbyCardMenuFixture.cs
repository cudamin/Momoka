#if EMBY_CARD_MENU_FIXTURE
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Shell.Presentation;
using Momoka.Shell.Views;

namespace Momoka.Tests;

/// <summary>
/// 离线夹具：真实 ItemCommands（含 Emby 播放/遗漏项/媒体信息动作与守卫）、CardItem 与 Core，
/// 只替代框架值、点击事件与无关对话框命令；所有网络都进内存 handler，不发真实登录/探测。
/// </summary>
internal sealed class EmbyCardMenuFixture : IAsyncDisposable, IDisposable
{
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, "fixtures", "emby-menu", Guid.NewGuid().ToString("N"));
    private readonly List<CancellationTokenSource> _sourceLifetimes = [];
    private readonly EmbyImageStore _images;
    private readonly Dictionary<MenuFlyout, CardItem> _menuCards = [];
    public EmbySession Session { get; }
    public EmbySessionScope Scope { get; }
    public EmbyCardMenuHandler Handler { get; } = new();
    public EmbyCardMenuShell Shell { get; } = new();
    public FrameworkElement Owner { get; } = new() { XamlRoot = new XamlRoot() };
    public MenuFlyout? ShownMenu { get; private set; }

    public EmbyCardMenuFixture(string serverVersion = "4.10.3.0", MediaServerKind kind = MediaServerKind.Emby)
    {
        Directory.CreateDirectory(_root); // Test output only; retain it, never delete a computed tree.
        EmbyCardMenuProbe.Reset();
        MenuFlyout.ShownForFixture = menu => ShownMenu = menu;
        var device = new DeviceIdentity("emby-menu-fixture", "emby-menu-fixture", "emby-menu-fixture", "1");
        var protector = new NoSecrets();
        Session = (EmbySession)Activator.CreateInstance(typeof(EmbySession), BindingFlags.Instance | BindingFlags.NonPublic,
            null, [new AppSettings(), new SettingsStore(new AppPaths(_root), protector), new CredentialVault(protector), device, Handler], null)!;
        Scope = AddSource("original", device, kind, serverVersion);
        SetDefault(Scope);
        _images = new EmbyImageStore(Session, Path.Combine(_root, "images"));
    }

    private EmbySessionScope AddSource(string name, DeviceIdentity device, MediaServerKind kind, string serverVersion)
    {
        var http = (EmbyHttp)typeof(EmbySession).GetField("_http", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Session)!;
        var connection = new EmbyConnection(new Uri("http://emby-card-" + name + ".invalid/" + (kind == MediaServerKind.FnNas ? "v/" : "emby/")), "",
            name + "-user", name + "-user", "offline-" + name, device)
        {
            ServerKind = kind,
            ServerVersion = serverVersion,
            IsAdministrator = true,
            CanDownload = true,
            CanDeleteContent = true,
            CanManageSubtitles = true,
            CanManageCollections = true
        };
        var identityType = typeof(EmbySessionScope).GetNestedType("Identity", BindingFlags.NonPublic)!;
        var identity = Activator.CreateInstance(identityType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [new EmbyClient(http, connection), new ServerProfile { Id = name + "-server" }, new AccountProfile { Id = name + "-account" }], null)!;
        var source = (EmbySessionScope)Activator.CreateInstance(typeof(EmbySessionScope),
            BindingFlags.Instance | BindingFlags.NonPublic, null, [Session, identity], null)!;
        _sourceLifetimes.Add((CancellationTokenSource)identityType.GetProperty("Lifetime")!.GetValue(identity)!);
        var sources = (Dictionary<string, EmbySessionScope>)typeof(EmbySession)
            .GetField("_sources", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Session)!;
        sources.Add(source.Key, source);
        return source;
    }

    private void SetDefault(EmbySessionScope source) =>
        typeof(EmbySession).GetField("_current", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Session, source);

    /// <summary>正常换默认：不撤销原来源（R-016 既有契约），只是默认指针指向新账号。</summary>
    public void SwitchDefault()
    {
        var other = AddSource("default", new DeviceIdentity("emby-menu-default", "emby-menu-default", "emby-menu-default", "1"),
            MediaServerKind.Emby, "4.10.3.0");
        SetDefault(other);
        Assert.False(Scope.IsCurrent);
        Assert.True(Scope.IsAvailable);
    }

    /// <summary>来源退出登录 / 换账号：旧来源生命周期取消，条目与卡片立刻不再当前。</summary>
    public void RevokeSource() => _sourceLifetimes[0].Cancel();

    public void NotifyPermissionsChanged(EmbySessionScope scope) =>
        typeof(EmbySession).GetMethod("NotifyPermissionsChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Session, [scope]);

    public EmbyItem Item(string id, string type = EmbyItemType.Movie, string? name = null, Action<EmbyItem>? configure = null)
    {
        var item = Scope.Bind(new EmbyItem
        {
            Id = id,
            Name = name ?? id,
            Type = type,
            MediaType = type is EmbyItemType.Movie or EmbyItemType.Episode ? "Video" : null,
            RunTimeTicks = 100_000
        });
        configure?.Invoke(item);
        return item;
    }

    public CardItem Card(EmbyItem item) => Card(item, resume: false);

    public CardItem Card(EmbyItem item, bool resume) => new(item, _images, 170) { AllowResumeRemoval = resume };

    public PosterCard Poster(CardItem card, FrameworkElement? owner = null)
    {
        var poster = new PosterCard { Card = card, XamlRoot = (owner ?? Owner).XamlRoot };
        return poster;
    }

    public EpisodeRow Row(CardItem card)
    {
        var row = new EpisodeRow { Card = card, XamlRoot = Owner.XamlRoot };
        return row;
    }

    public MenuFlyout RightClick(PosterCard poster, Func<CardItem, IReadOnlyList<EmbyItem>?>? playFromHere = null,
        IReadOnlyList<EmbyItem>? siblings = null, Action? changed = null, Action<CardItem>? removed = null, Action<CardItem>? watched = null,
        Func<CardItem, Action?>? select = null)
    {
        ItemCommands.Handle(Session, Shell, poster, new ContextRequestedEventArgs { Position = new Windows.Foundation.Point(12, 18) },
            siblings: siblings, changed: changed, removed: removed, watched: watched, select: select, playFromHere: playFromHere);
        return Remember(ShownMenu ?? throw new AssertionException("right-click did not show a menu"), poster.Card!);
    }

    public MenuFlyout KeyboardMenu(PosterCard poster, Func<CardItem, IReadOnlyList<EmbyItem>?>? playFromHere = null,
        IReadOnlyList<EmbyItem>? siblings = null)
    {
        ItemCommands.Handle(Session, Shell, poster, new ContextRequestedEventArgs { Position = null },
            siblings: siblings, playFromHere: playFromHere);
        return Remember(ShownMenu ?? throw new AssertionException("keyboard menu request did not show a menu"), poster.Card!);
    }

    public MenuFlyout HoverMore(PosterCard poster, Func<CardItem, IReadOnlyList<EmbyItem>?>? playFromHere = null,
        FrameworkElement? anchor = null, IReadOnlyList<EmbyItem>? siblings = null)
    {
        ItemCommands.Handle(Session, Shell, poster, new CardActionEventArgs(CardAction.More, anchor ?? poster),
            siblings: siblings, playFromHere: playFromHere);
        return Remember(ShownMenu ?? throw new AssertionException("hover more did not show a menu"), poster.Card!);
    }

    public MenuFlyout HoverMore(EpisodeRow row, Func<CardItem, IReadOnlyList<EmbyItem>?>? playFromHere = null,
        IReadOnlyList<EmbyItem>? siblings = null)
    {
        ItemCommands.Handle(Session, Shell, row, new CardActionEventArgs(CardAction.More, row),
            siblings: siblings, playFromHere: playFromHere);
        return Remember(ShownMenu ?? throw new AssertionException("hover more did not show a menu"), row.Card!);
    }

    private MenuFlyout Remember(MenuFlyout menu, CardItem card)
    {
        _menuCards[menu] = card;
        return menu;
    }

    // Emby 媒体信息不显示在卡片菜单；保留底层命令的 HTTP、来源和迟到响应回归。
    public void RunRetired(MenuFlyout menu, ItemCommand command)
    {
        Assert.Equal(ItemCommand.MediaInfo, command);
        Assert.False(menu.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is ItemCommand value && value == command),
            "隐藏命令仍出现在菜单：" + command);
        ItemCommands.Run(command, Session, Shell, menu.ShownOwner!, _menuCards[menu]);
    }

    public static MenuFlyoutItem RowFor(MenuFlyout menu, ItemCommand command) =>
        menu.Items.OfType<MenuFlyoutItem>().SingleOrDefault(row => row.Tag is ItemCommand value && value == command)
        ?? throw new AssertionException($"menu has no row for {command}");

    public static void Click(MenuFlyout menu, ItemCommand command) => RowFor(menu, command).ClickForFixture();

    public async ValueTask DisposeAsync()
    {
        Handler.ReleaseAll();
        await Task.Delay(20);
        Dispose();
    }

    public void Dispose()
    {
        Assert.Equal(0, Handler.Unexpected, "only the synthetic item/missing/children GETs may execute");
        MenuFlyout.ShownForFixture = null;
        Session.Dispose();
        foreach (var lifetime in _sourceLifetimes) lifetime.Dispose();
    }

    private sealed class NoSecrets : ISecretProtector
    {
        public string Protect(string value) => throw new InvalidOperationException("Emby card menu fixture must not save credentials");
        public string Unprotect(string value) => throw new InvalidOperationException("Emby card menu fixture must not read credentials");
    }
}

internal sealed class EmbyCardMenuHandler : HttpMessageHandler
{
    private readonly List<EmbyCardMenuRequest> _requests = [];
    public int Count => _requests.Count;
    public int Unexpected { get; private set; }
    public EmbyCardMenuRequest At(int index) => _requests.Count > index ? _requests[index]
        : throw new AssertionException($"Expected synthetic request #{index + 1}, got {_requests.Count}");

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var query = ParseQuery(uri.Query);
        string? kind = null;
        if (request.Method == HttpMethod.Get && uri.Host == "emby-card-original.invalid" && segments.Length >= 4 && segments[0] == "emby")
        {
            if (segments[1] == "Collections" && segments.Length == 4 && segments[3] == "Missing") kind = "missing";
            else if (segments[1] == "Users" && segments[2] == "original-user" && segments[3] == "Items" && segments.Length == 4) kind = "children";
            else if (segments[1] == "Users" && segments[2] == "original-user" && segments[3] == "Items" && segments.Length == 5) kind = "item";
        }
        if (kind is null)
        {
            Unexpected++;
            throw new InvalidOperationException($"Unexpected request in Emby card menu fixture: {request.Method} {uri}");
        }
        var pending = new EmbyCardMenuRequest(kind, uri, query, request.Method, cancellationToken);
        _requests.Add(pending);
        // Deliberately ignore cancellation: real scope/apply guards must reject late responses.
        return pending.Response;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(split[0]);
            var value = split.Length > 1 ? Uri.UnescapeDataString(split[1]) : "";
            result[key] = value;
        }
        return result;
    }

    public void ReleaseAll()
    {
        foreach (var request in _requests) request.Fail(HttpStatusCode.ServiceUnavailable);
    }
}

internal sealed class EmbyCardMenuRequest(string kind, Uri address, IReadOnlyDictionary<string, string> query, HttpMethod method, CancellationToken token)
{
    private readonly TaskCompletionSource<HttpResponseMessage> _response = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string Kind { get; } = kind;
    public Uri Address { get; } = address;
    public IReadOnlyDictionary<string, string> Query { get; } = query;
    public HttpMethod Method { get; } = method;
    public CancellationToken Token { get; } = token;
    public Task<HttpResponseMessage> Response => _response.Task;
    public string Path => Address.AbsolutePath;

    public void Json(string json)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (!_response.TrySetResult(response)) response.Dispose();
    }

    public void Fail(HttpStatusCode status = HttpStatusCode.InternalServerError)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent("synthetic emby failure", Encoding.UTF8, "text/plain")
        };
        if (!_response.TrySetResult(response)) response.Dispose();
    }
}

internal sealed class EmbyCardMenuShell : IShellActions
{
    public ItemMenuPermissions Permissions { get; set; }
    public bool QueueAvailable { get; set; }
    public bool HasPendingVideoQueue { get; set; }
    public bool CanResumeVideoQueue { get; set; }
    public Exception? PlayFailure { get; set; }
    public List<(EmbyItem Item, bool Next)> Queued { get; } = [];
    public List<(EmbyItem Item, EmbyItem? Parent, PlaybackChoice? Choice, IReadOnlyList<EmbyItem>? Episodes)> Played { get; } = [];
    public List<EmbyItem> Opened { get; } = [];
    public List<(EmbyItem Item, IReadOnlyList<EmbyItem> Missing)> MissingShows { get; } = [];
    public List<(string Message, InfoBarSeverity Severity)> Notices { get; } = [];
    public List<EmbyItem> WatchedReports { get; } = [];
    public List<EmbyItem?> FavoriteRefreshes { get; } = [];

    public bool CanQueueVideo(EmbyItem item) => QueueAvailable && SessionPlaybackQueue.Supports(item);
    public bool QueueVideo(EmbyItem item, bool next)
    {
        if (!CanQueueVideo(item)) return false;
        Queued.Add((item, next));
        return true;
    }
    public bool MoviePilotEnabled => false;
    public bool MoviePilotMediaManagementEnabled => false;
    public bool MoviePilotSmartReorganizeEnabled => false;
    public event EventHandler? MoviePilotAvailabilityChanged { add { } remove { } }
    public event EventHandler? VideoQueueChanged { add { } remove { } }
    public ItemMenuPermissions MenuPermissionsFor(EmbySessionScope scope) => Permissions;
    public void OpenItem(EmbyItem item) => Opened.Add(item);
    public Task PlayAsync(EmbyItem item, EmbyItem? parent = null, PlaybackChoice? choice = null, IReadOnlyList<EmbyItem>? episodes = null)
    {
        if (PlayFailure is { } failure) throw failure;
        Played.Add((item, parent, choice, episodes));
        return Task.CompletedTask;
    }
    public void Notify(string message, InfoBarSeverity severity = InfoBarSeverity.Informational) => Notices.Add((message, severity));
    public void ReportMarkedWatched(EmbyItem item) => WatchedReports.Add(item);
    public void RefreshFavorites(EmbyItem? changed = null) => FavoriteRefreshes.Add(changed);
    public void ShowMissingEpisodes(EmbyItem item, IReadOnlyList<EmbyItem> missing) => MissingShows.Add((item, missing));

    private static Exception Unrelated() => new InvalidOperationException("Emby card menu fixture must not navigate elsewhere or open integrations");
    public bool TryOpenLibrary(string id, EmbySessionScope? source = null) => throw Unrelated();
    public void OpenGenre(string genre, EmbySessionScope? source = null) => throw Unrelated();
    public void OpenRow(HomeLayout.HomeRowTarget target, EmbySessionScope? source = null) => throw Unrelated();
    public void OpenSignIn(ServerProfile? server = null, bool newAccount = false) => throw Unrelated();
    public Task SwitchProfileAsync(ServerProfile server, AccountProfile? account) => throw Unrelated();
    public void SetTitleStrip(TitleStrip strip) => throw Unrelated();
    public void OpenMoviePilotMedia(Momoka.MoviePilot.MoviePilotMedia media, Momoka.MoviePilot.MoviePilotSubscription? subscription = null) => throw Unrelated();
    public void SearchMoviePilotVersions(EmbyItem item) => throw Unrelated();
    public void SearchAniBtVersions(EmbyItem item) => throw Unrelated();
    public void ShowMoviePilotReorganize(Momoka.MoviePilot.MoviePilotTransferContext context) => throw Unrelated();
    public void ShowMoviePilotHistoryAction(EmbySessionScope scope, EmbyItem item, Momoka.MoviePilot.MoviePilotHistoryAction action) => throw Unrelated();
    public void ShowAniBtScrape(EmbySessionScope scope, EmbyItem item) => throw Unrelated();
}

/// <summary>
/// 受控单线程泵：驱动真实 ConfigureAwait(true) 回调，并把回调完成次数记下来，供「迟到响应不得落地」的用例
/// 确定性地等到 continuation 真正执行完，而不是靠固定睡眠猜。
/// </summary>
internal sealed class EmbyCardMenuContext : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Call, object? State)> _queue = new();
    private int _posted;
    private int _invoked;

    public int Posted => Volatile.Read(ref _posted);
    public int Invoked => Volatile.Read(ref _invoked);

    public override void Post(SendOrPostCallback d, object? state)
    {
        Interlocked.Increment(ref _posted);
        try { _queue.Add((d, state)); }
        catch (InvalidOperationException) { }
    }

    public static void Run(Func<Task> run)
    {
        var previous = Current;
        using var context = new EmbyCardMenuContext();
        SetSynchronizationContext(context);
        try
        {
            var task = run().WaitAsync(TimeSpan.FromSeconds(12));
            while (!task.IsCompleted)
            {
                if (!context._queue.TryTake(out var work, 20)) continue;
                context.Invoke(work);
            }
            while (context._queue.TryTake(out var work)) context.Invoke(work);
            if (task.IsCanceled) throw new TaskCanceledException(task);
            if (task.Exception is { } failure)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure.InnerException ?? failure).Throw();
        }
        finally { SetSynchronizationContext(previous); }
    }

    private void Invoke((SendOrPostCallback Call, object? State) work)
    {
        work.Call(work.State);
        Interlocked.Increment(ref _invoked);
    }

    public static async Task UntilAsync(Func<bool> condition, string message)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(3)) throw new AssertionException(message);
            await Task.Delay(5);
        }
    }

    /// <summary>等到至少有一次已排队的 continuation 被泵执行完（用于负向断言：迟到响应处理完仍不落地）。</summary>
    public static async Task SettleAsync(int invokedBefore, string message) =>
        await UntilAsync(() => ((EmbyCardMenuContext)Current!).Invoked > invokedBefore, message);

    public void Dispose() => _queue.CompleteAdding();
}
#endif
