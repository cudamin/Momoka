using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Diagnostics;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

/// <summary>实际订阅状态与过程状态；未知先读取，结果不明禁止重复写入。</summary>
public enum MoviePilotSubscribeState
{
    Idle,
    Working,
    Done,
    Failed,
    Unknown,
    Uncertain
}

/// <summary>搜索结果和热门订阅共用的标题、评分及海报。每张卡独立持有图片和失败状态。</summary>
public abstract class MoviePilotPosterCard : ObservableObject
{
    private bool _posterFailed;

    private protected MoviePilotPosterCard(MoviePilotMedia media, int decodeWidth)
    {
        Media = media;
        // 外站图片不经过 Emby 会话。相对路径、空值或非 HTTP 地址显示占位字形。
        if (Uri.TryCreate(media.PosterUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            Poster = new BitmapImage { DecodePixelWidth = decodeWidth };
            Poster.ImageOpened += OnPosterOpened;
            Poster.ImageFailed += OnPosterFailed;
            ImagePending = true;
            Poster.UriSource = uri;
        }
    }

    public MoviePilotMedia Media { get; }
    public string Title => Media.Display;
    public string PosterTitle => Media.Title;
    public string RatingText => Media.Rating is > 0 and <= 10 and var rating
        ? rating.ToString("0.#", CultureInfo.InvariantCulture) : "";
    public Visibility RatingVisibility => RatingText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public BitmapImage? Poster { get; private set; }
    /// <summary>有效封面仍在加载；成功、失败或离页后停止占位流光。</summary>
    public bool ImagePending { get; private set; }
    public Visibility PosterVisibility => Poster is null || _posterFailed ? Visibility.Collapsed : Visibility.Visible;
    public Visibility GlyphVisibility => Poster is null || _posterFailed ? Visibility.Visible : Visibility.Collapsed;

    private void OnPosterOpened(object sender, RoutedEventArgs args)
    {
        if (!ReferenceEquals(sender, Poster)) return;
        FinishPosterLoading();
    }

    private void OnPosterFailed(object sender, ExceptionRoutedEventArgs args)
    {
        if (!ReferenceEquals(sender, Poster)) return;
        _posterFailed = true;
        FinishPosterLoading();
        AnnouncePosterVisibility();
    }

    private void FinishPosterLoading()
    {
        if (!ImagePending) return;
        ImagePending = false;
        OnPropertyChanged(nameof(ImagePending));
    }

    private void AnnouncePosterVisibility()
    {
        OnPropertyChanged(nameof(PosterVisibility));
        OnPropertyChanged(nameof(GlyphVisibility));
    }

    // 搜索卡在清空图片后、通知海报绑定前刷新操作按钮。
    private protected void DetachPoster()
    {
        if (Poster is { } poster)
        {
            poster.ImageOpened -= OnPosterOpened;
            poster.ImageFailed -= OnPosterFailed;
        }
        Poster = null;
        FinishPosterLoading();
    }

    private protected void AnnouncePosterReleased()
    {
        OnPropertyChanged(nameof(Poster));
        AnnouncePosterVisibility();
    }
}

/// <summary>
/// 搜索页 MoviePilot 那一片里的一张卡：包一条 <see cref="MoviePilotMedia"/>，加上海报和那颗订阅键要的东西。
/// <para>
/// 仿 <see cref="Presentation.CardItem"/>／<see cref="FilterChipRow"/>：Core 的模型是「这是什么」，这里补的只有
/// <c>x:Bind</c> 要的可见性和命令。订阅逻辑不在这儿（它要服务或季设置，都不归一张卡管），而是把动作回调给
/// 视图模型 —— 同 <see cref="FilterChipRow"/> 收一个 <c>drop</c> 委托的做法。
/// </para>
/// </summary>
public sealed partial class MoviePilotResult : MoviePilotPosterCard
{
    private Func<MoviePilotResult, Task>? _subscribe;
    private Func<MoviePilotResult, Task>? _searchResources;
    private Func<MoviePilotResult, Task>? _review;

    public MoviePilotResult(
        MoviePilotMedia media,
        Func<MoviePilotResult, Task> subscribe,
        Func<MoviePilotResult, Task> searchResources,
        Func<MoviePilotResult, Task>? review = null) : base(media, decodeWidth: 240)
    {
        _subscribe = subscribe;
        _searchResources = searchResources;
        _review = review;
    }

    public Visibility ActionsVisibility => Media.CanSubscribe ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SubscribeActionVisibility => CanSubscribe ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SubscribeStatusVisibility => Media.CanSubscribe && !CanSubscribe ? Visibility.Visible : Visibility.Collapsed;
    public string SubscribeGlyph => State switch
    {
        MoviePilotSubscribeState.Done => "\uEB52",
        MoviePilotSubscribeState.Working => "\uE895",
        MoviePilotSubscribeState.Uncertain => "\uE7BA",
        MoviePilotSubscribeState.Failed => "\uE72C",
        _ => "\uEB51"
    };

    public string TypeLabel => Media.Type ?? "";

    public string SourceLabel => Media.SourceLabel;

    public Visibility SourceVisibility => SourceLabel.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>类型和来源那一行的可见性：两样都没有就不留一行空的。</summary>
    public Visibility IdentityVisibility => SourceLabel.Length > 0 || Media.Type is { Length: > 0 }
        ? Visibility.Visible : Visibility.Collapsed;

    public Visibility TypeVisibility => Media.Type is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;

    public string Overview => Media.Overview ?? "";

    public Visibility OverviewVisibility =>
        string.IsNullOrWhiteSpace(Media.Overview) ? Visibility.Collapsed : Visibility.Visible;

    internal void Release()
    {
        _subscribe = null;
        _searchResources = null;
        _review = null;
        Subscription = null;
        DetachPoster();
        RefreshAvailability(false);
        AnnouncePosterReleased();
    }

    /// <summary>订阅到哪一步。改了之后那颗键的字、能不能按都跟着变。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SubscribeLabel), nameof(CanSubscribe), nameof(SubscribeActionVisibility),
        nameof(SubscribeStatusVisibility), nameof(SubscribeGlyph), nameof(SubscribeAutomationName),
        nameof(ReviewVisibility), nameof(CanReview))]
    [NotifyCanExecuteChangedFor(nameof(ReviewCommand))]
    [NotifyCanExecuteChangedFor(nameof(SubscribeCommand))]
    public partial MoviePilotSubscribeState State { get; set; }

    internal MoviePilotSubscription? Subscription { get; set; }
    internal bool ConnectionAvailable { get; private set; } = true;
    internal void RefreshAvailability(bool available)
    {
        ConnectionAvailable = available;
        OnPropertyChanged(nameof(CanSubscribe));
        OnPropertyChanged(nameof(CanSearchResources));
        SubscribeCommand.NotifyCanExecuteChanged();
        SearchResourcesCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanReview));
        ReviewCommand.NotifyCanExecuteChanged();
    }

    /// <summary>已订阅电影再次点击即取消；电视剧始终进入按季设置。未知状态先只读核对。</summary>
    public bool CanSubscribe => ConnectionAvailable && Media.CanSubscribe && State != MoviePilotSubscribeState.Working;

    public string SubscribeLabel => State switch
    {
        MoviePilotSubscribeState.Working => UiText.Translate("处理中…"),
        MoviePilotSubscribeState.Done => Media.Type == "电影" ? UiText.Translate("取消订阅") : UiText.Translate("已订阅 · 选择季"),
        MoviePilotSubscribeState.Failed => UiText.Translate("重试订阅"),
        MoviePilotSubscribeState.Unknown => UiText.Translate("重新读取状态"),
        MoviePilotSubscribeState.Uncertain => Media.Type == "电视剧" ? UiText.Translate("核对订阅季") : UiText.Translate("请先核对"),
        _ => UiText.Translate("订阅")
    };

    internal static MoviePilotSubscribeState StateOf(MoviePilotOperationState state) => state switch
    {
        MoviePilotOperationState.Working => MoviePilotSubscribeState.Working,
        MoviePilotOperationState.Submitted => MoviePilotSubscribeState.Done,
        MoviePilotOperationState.Uncertain => MoviePilotSubscribeState.Uncertain,
        _ => MoviePilotSubscribeState.Idle
    };

    /// <summary>读屏软件念出来的那一句：光一个「订阅」念不出订的是哪一部；来源对了才不至于订错库。</summary>
    public string SubscribeAutomationName => SourceLabel.Length > 0
        ? $"{SubscribeLabel}（{SourceLabel}）：{Media.Title}" : $"{SubscribeLabel}：{Media.Title}";

    /// <summary>同上，给「搜索资源」那颗键。</summary>
    public string SearchResourcesAutomationName => SourceLabel.Length > 0
        ? UiText.Format("搜索资源（{0}）：{1}", SourceLabel, Media.Title) : UiText.Format("搜索资源：{0}", Media.Title);

    public Visibility ReviewVisibility => Media.Type == "电影" && State == MoviePilotSubscribeState.Uncertain ? Visibility.Visible : Visibility.Collapsed;
    public bool CanReview => ConnectionAvailable && ReviewVisibility == Visibility.Visible && _review is not null;
    [RelayCommand(CanExecute = nameof(CanReview))]
    private Task Review() => _review?.Invoke(this) ?? Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanSubscribe))]
    private Task Subscribe() => _subscribe?.Invoke(this) ?? Task.CompletedTask;

    /// <summary>能不能搜资源：和订阅同一个条件（都要身份对齐）。</summary>
    public bool CanSearchResources => ConnectionAvailable && Media.CanSubscribe;

    [RelayCommand(CanExecute = nameof(CanSearchResources))]
    private Task SearchResources() => _searchResources?.Invoke(this) ?? Task.CompletedTask;
}

/// <summary>
/// 搜索页里 MoviePilot 那一段的视图模型：一个搜索词进来，去 MoviePilot 找片、把结果铺成卡片，并把每张卡的
/// 「订阅」接到电视剧按季设置或电影直接切换上。
/// <para>
/// 和 Emby 那半（<see cref="LibraryViewModel"/>）分开，不塞进去：两类结果性质不同 —— 那半是库里的
/// <c>EmbyItem</c> 网格（查询/翻页/排序/筛选），这半是「库里还没有、可去订阅」的片子。共用的只有
/// <see cref="PageViewModel"/> 的忙/通知条/载入代次。页面用分段切换在两半之间切显隐。
/// </para>
/// </summary>
public sealed partial class MoviePilotSearchViewModel : PageViewModel
{
    private const string Category = "moviepilot";

    /// <summary>
    /// 还没搜时页面中间那句话。这一来源**不随输入更新**（2026-10-15 用户令：随输入只属于「媒体库」），所以这句
    /// 得把回车说出来 —— 另外两半（资源、AniBT）的空态早就是这么写的。
    /// </summary>
    private const string IdlePrompt = "输入关键字，按回车或点击搜索图标，在 MoviePilot 上找库里还没有的片子";

    private MoviePilotService? _service;
    private EventHandler? _availabilityChanged;
    private bool _active;
    private bool _disposed;
    private int _visit;
    private CancellationToken _query;

    /// <summary>上一次搜的词，供 <see cref="ReloadAsync"/> 重跑。</summary>
    private string _lastTerm = "";

    /// <summary>「搜资源」交给视图去开那层覆盖面板（要 XamlRoot），视图模型只管把媒体递出去。</summary>
    private Func<MoviePilotMedia, Task>? _openResources;

    /// <summary>季选择交给视图去开弹窗；它关窗之后把提交结果交回来，这里负责把它放到页面的提示条上。</summary>
    private Func<MoviePilotMedia, CancellationToken, Task<MoviePilotSubscribeReport>>? _openSeasonPicker;

    /// <summary>点一张卡：把媒体交给页面去开订阅页；唯一对上的订阅一起带过去（见 <see cref="RefreshResult"/>）。</summary>
    private Action<MoviePilotMedia, MoviePilotSubscription?>? _openMedia;
    private readonly HashSet<(int Visit, MoviePilotSubscriptionIdentity Identity)> _subscriptionActions = [];

    internal void UseSeasonPicker(Func<MoviePilotMedia, CancellationToken, Task<MoviePilotSubscribeReport>> open) => _openSeasonPicker = open;

    /// <summary>
    /// 订阅失败时弹一条系统通知（2026-11-13 用户令「订阅失败时使用系统通知」）。交给视图注入，是因为
    /// 通知是平台能力，测试项目只编译这个视图模型，不该为此拖进 Windows App SDK 的通知投影。
    /// </summary>
    private Action<string, string>? _notifyFailure;

    internal void UseSystemNotification(Action<string, string> notify) => _notifyFailure = notify;

    /// <summary>通知失败不能连累订阅：调用方已经拿到结果了，这里只是再喊一声。</summary>
    private void AnnounceFailure(string? title, string message)
    {
        if (_notifyFailure is null || message.Length == 0) return;
        try { _notifyFailure(title ?? "订阅未完成", message); }
        catch (Exception error) { Log.Warn(Category, "系统通知发送失败", error); }
    }

    public MoviePilotSearchViewModel()
    {
        EmptyNotice = UiText.Translate(IdlePrompt);
        ShowEmptyNotice = true;
        Results.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ResultCount));
    }

    public string Heading => _lastTerm.Length == 0 ? UiText.Translate("电影、电视剧") : UiText.Format("电影、电视剧：{0}", _lastTerm);
    public string ResultCount => Results.Count == 0 ? "" : UiText.Format("{0} 个结果", Results.Count);

    public ObservableCollection<MoviePilotResult> Results { get; } = [];

    internal MoviePilotSearchSnapshot? Capture()
    {
        if (!_active || _service is not { Available: true } service || _lastTerm.Length == 0) return null;
        return new(service.ConnectionStamp, _lastTerm,
            Results.Select(row => row.Media).ToArray(),
            Busy ? UiText.Translate("上次搜索尚未完成，按回车继续搜索。") : EmptyNotice, Busy || ShowEmptyNotice,
            NoticeTitle, NoticeMessage, NoticeSeverity, NoticeOpen);
    }

    internal bool Restore(MoviePilotSearchSnapshot? snapshot)
    {
        if (!_active || _service is not { Available: true } service || snapshot is null
            || !service.IsCurrentConnection(snapshot.ConnectionStamp)
            || snapshot.Results.Any(media => !service.IsCurrentConnection(media.ConnectionStamp))) return false;
        var visit = Volatile.Read(ref _visit);
        var token = BeginLoad(value => { _query = value; _lastTerm = snapshot.Term; });
        if (!QueryCurrent(service, visit, token)) return false;
        ClearResults();
        foreach (var saved in snapshot.Results)
        {
            if (!QueryCurrent(service, visit, token)) return false;
            var row = new MoviePilotResult(saved, SubscribeAsync, SearchResourcesAsync, ReviewSubscriptionAsync)
            {
                // 详情期间订阅可能已改变。重读完成前只允许核对，不能拿旧快照再写一次。
                State = service.SubscribeState(saved) == MoviePilotOperationState.Uncertain
                    ? MoviePilotSubscribeState.Uncertain : MoviePilotSubscribeState.Unknown
            };
            Results.Add(row);
        }
        if (!QueryCurrent(service, visit, token)) return false;
        OnPropertyChanged(nameof(Heading));
        if (!QueryCurrent(service, visit, token)) return false;
        EmptyNotice = snapshot.EmptyNotice;
        if (!QueryCurrent(service, visit, token)) return false;
        ShowEmptyNotice = snapshot.ShowEmptyNotice;
        if (!QueryCurrent(service, visit, token)) return false;
        NoticeTitle = snapshot.NoticeTitle;
        if (!QueryCurrent(service, visit, token)) return false;
        NoticeMessage = snapshot.NoticeMessage;
        if (!QueryCurrent(service, visit, token)) return false;
        NoticeSeverity = snapshot.NoticeSeverity;
        if (!QueryCurrent(service, visit, token)) return false;
        NoticeOpen = snapshot.NoticeOpen;
        if (!QueryCurrent(service, visit, token)) return false;
        EndLoad(token);
        return QueryCurrent(service, visit, token);
    }

    internal string? RestoreCached(string term)
    {
        if (!_active || _service?.FindSubscriptionMediaSearch(term) is not { } cached) return null;
        var snapshot = new MoviePilotSearchSnapshot(cached.ConnectionStamp, cached.Term,
            cached.Results, SearchEmptyNotice(cached.Term, cached.Results.Count),
            cached.Results.Count == 0, null, null, default, false);
        return Restore(snapshot) ? cached.Term : null;
    }

    /// <summary>返回时只更新订阅状态，不再次提交媒体搜索，也不重建结果和滚动位置。</summary>
    internal async Task RefreshSubscriptionStatesAsync()
    {
        if (!_active || _service is not { Available: true } service || !IsCurrent(_query) || Results.Count == 0) return;
        var visit = Volatile.Read(ref _visit);
        var token = _query;
        try
        {
            var subscriptions = await service.SubscriptionsAsync(token).ConfigureAwait(true);
            if (!QueryCurrent(service, visit, token) || !service.Available) return;
            foreach (var row in Results.ToArray())
            {
                if (!QueryCurrent(service, visit, token)) return;
                RefreshResult(row, subscriptions);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (QueryCurrent(service, visit, token)) Report(UiText.Translate("订阅状态暂不可用"), error);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyVisibility))]
    public partial bool ShowEmptyNotice { get; set; }

    public Visibility EmptyVisibility => Show(ShowEmptyNotice);

    [ObservableProperty]
    public partial string EmptyNotice { get; set; }

    private Action<Action>? _dispatch;
    internal void Attach(MoviePilotService service, Action<Action>? dispatch = null)
    {
        if (_disposed) return;
        var beforeRelease = Volatile.Read(ref _visit);
        Release();
        // Release 的同步绑定通知可能已经重新接线；旧 Attach 不得覆盖那个新访问。
        if (_disposed || Volatile.Read(ref _visit) != unchecked(beforeRelease + 1)) return;
        _service = service;
        _dispatch = dispatch;
        _active = true;
        var visit = Interlocked.Increment(ref _visit);
        _availabilityChanged = (sender, _) => OnAvailabilityChanged(service, visit, sender);
        service.AvailabilityChanged += _availabilityChanged;
    }

    private bool VisitCurrent(MoviePilotService service, int visit) =>
        _active && visit == Volatile.Read(ref _visit) && ReferenceEquals(service, _service);

    private bool QueryCurrent(MoviePilotService service, int visit, CancellationToken token) =>
        VisitCurrent(service, visit) && IsCurrent(token);

    private void OnAvailabilityChanged(MoviePilotService service, int visit, object? sender)
    {
        if (!ReferenceEquals(sender, service) || !VisitCurrent(service, visit)) return;
        var available = service.Available;
        var query = _query;
        // 队列不能成为新的页面保留根；释放或重新 Attach 后，旧通知也不能借用新的访问。
        var owner = new WeakReference<MoviePilotSearchViewModel>(this);
        void Update()
        {
            if (!owner.TryGetTarget(out var vm) || !vm.VisitCurrent(service, visit) || query != vm._query) return;
            if (!available || !service.Available)
            {
                vm.Cancel();
                if (!vm.VisitCurrent(service, visit) || query != vm._query) return;
                vm.ClearResults();
                return;
            }
            foreach (var result in vm.Results.ToArray())
            {
                if (!vm.VisitCurrent(service, visit) || query != vm._query) return;
                result.RefreshAvailability(true);
            }
        }
        if (_dispatch is { } dispatch) dispatch(Update); else Update();
    }

    private void ClearResults()
    {
        var previous = Results.ToArray();
        Results.Clear();
        foreach (var result in previous) result.Release();
    }

    /// <summary>可重新附加的离页停用；与同页换来源只取消查询、永久 Dispose 分开。</summary>
    internal void Release()
    {
        _active = false;
        var visit = Interlocked.Increment(ref _visit);
        if (_service is { } service && _availabilityChanged is { } changed)
            service.AvailabilityChanged -= changed;
        _availabilityChanged = null;
        _service = null;
        _dispatch = null;
        _openResources = null;
        _openSeasonPicker = null;
        _notifyFailure = null;
        _openMedia = null;
        // 基类只接收非空确认委托；替换为静态拒绝，解除可能捕获页面的旧委托。
        UseConfirm(static (_, _, _) => Task.FromResult(false));
        _query = default;
        _lastTerm = "";
        base.Cancel();
        if (visit != Volatile.Read(ref _visit)) return;
        ClearResults();
        if (visit != Volatile.Read(ref _visit)) return;
        OnPropertyChanged(nameof(Heading));
        if (visit != Volatile.Read(ref _visit)) return;
        ClearNotice();
        if (visit != Volatile.Read(ref _visit)) return;
        IsReady = true;
        if (visit != Volatile.Read(ref _visit)) return;
        EmptyNotice = UiText.Translate(IdlePrompt);
        if (visit != Volatile.Read(ref _visit)) return;
        ShowEmptyNotice = true;
    }

    /// <summary>视图交给它的「开资源面板」入口，见 <see cref="SearchResourcesAsync"/>。</summary>
    internal void UseResourceOpener(Func<MoviePilotMedia, Task> open) => _openResources = open;

    /// <summary>视图交给它的「打开订阅页」入口；外壳负责真正的导航。</summary>
    internal void UseMediaOpener(Action<MoviePilotMedia, MoviePilotSubscription?> open) => _openMedia = open;

    /// <summary>
    /// 点一张结果卡（封面或标题）。只认当前结果集与当前连接 —— 旧查询、离页后的迟到点击不开新页面；
    /// 唯一对上的订阅随行，其余交给媒体页（见 <see cref="RefreshResult"/>）。
    /// </summary>
    internal void Open(MoviePilotResult result)
    {
        if (!_active || _service is not { } service || !IsCurrent(_query) || !service.Available || !Results.Contains(result)
            || !service.IsCurrentConnection(result.Media.ConnectionStamp)) return;
        _openMedia?.Invoke(result.Media, result.Subscription);
    }

    /// <summary>外壳刷新会调这一条；这一页的刷新就是把上一次的词重搜一遍。</summary>
    public override Task ReloadAsync() => SearchAsync(_lastTerm);

    /// <summary>搜一个词。空词回到「还没搜」的样子，不发请求。结果整片重填（集合实例保持稳定）。</summary>
    internal async Task SearchAsync(string term)
    {
        if (!_active || _service is not { } service) return;
        var visit = Volatile.Read(ref _visit);

        var keyword = term.Trim();
        if (keyword.Length == 0)
        {
            _query = default;
            _lastTerm = "";
            base.Cancel();
            if (!VisitCurrent(service, visit) || _query != default) return;
            OnPropertyChanged(nameof(Heading));
            if (!VisitCurrent(service, visit) || _query != default) return;
            ClearNotice();
            if (!VisitCurrent(service, visit) || _query != default) return;
            IsReady = true;
            if (!VisitCurrent(service, visit) || _query != default) return;
            ClearResults();
            if (!VisitCurrent(service, visit) || _query != default) return;
            EmptyNotice = UiText.Translate(IdlePrompt);
            if (!VisitCurrent(service, visit) || _query != default) return;
            ShowEmptyNotice = true;
            return;
        }

        var token = BeginLoad(value => { _query = value; _lastTerm = keyword; });
        if (!QueryCurrent(service, visit, token)) return;
        OnPropertyChanged(nameof(Heading));
        if (!QueryCurrent(service, visit, token)) return;
        ClearResults();
        if (!QueryCurrent(service, visit, token)) return;
        ShowEmptyNotice = false;

        try
        {
            // 不指定 media_source，沿用 MoviePilot 服务器的默认搜索范围。
            var found = await service.SearchSubscriptionMediaAsync(keyword, token).ConfigureAwait(true);
            if (!QueryCurrent(service, visit, token) || !service.Available) return;
            IReadOnlyList<MoviePilotSubscription>? subscriptions = null;
            try { subscriptions = await service.SubscriptionsAsync(token).ConfigureAwait(true); }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                if (QueryCurrent(service, visit, token)) Report(UiText.Translate("订阅状态暂不可用"), error);
            }
            if (!QueryCurrent(service, visit, token) || !service.Available) return;

            ClearResults();
            if (!QueryCurrent(service, visit, token)) return;
            foreach (var media in found)
            {
                var result = new MoviePilotResult(media, SubscribeAsync, SearchResourcesAsync, ReviewSubscriptionAsync);
                RefreshResult(result, subscriptions);
                if (!QueryCurrent(service, visit, token)) { result.Release(); return; }
                Results.Add(result);
                if (!QueryCurrent(service, visit, token)) return;
            }

            EmptyNotice = SearchEmptyNotice(keyword, found.Count);
            if (!QueryCurrent(service, visit, token)) return;
            ShowEmptyNotice = found.Count == 0;
            EndLoad(token);
        }
        catch (OperationCanceledException)
        {
            EndLoad(token);
        }
        catch (Exception error)
        {
            if (!QueryCurrent(service, visit, token)) return;

            Log.Warn(Category, $"MoviePilot 搜「{keyword}」失败", error);
            Report(UiText.Translate("搜索 MoviePilot 失败"), error);
            if (!QueryCurrent(service, visit, token)) return;
            ClearResults();
            if (!QueryCurrent(service, visit, token)) return;
            ShowEmptyNotice = false;
            EndLoad(token);
        }
    }

    private static string SearchEmptyNotice(string keyword, int count) =>
        count == 0 ? UiText.Format("MoviePilot 上没搜到「{0}」", keyword) : UiText.Translate(IdlePrompt);

    private void RefreshResult(MoviePilotResult result, IReadOnlyList<MoviePilotSubscription>? subscriptions)
    {
        if (!_active || _service is not { } service) return;
        result.RefreshAvailability(service.Available && service.IsCurrentConnection(result.Media.ConnectionStamp));
        if (subscriptions is null) { result.Subscription = null; result.State = MoviePilotSubscribeState.Unknown; return; }
        try
        {
            var match = MoviePilotMediaSubscriptions.MatchSearch(result.Media, subscriptions);
            result.Subscription = match.Unique;
            var operation = service.SubscribeState(result.Media);
            result.State = operation is MoviePilotOperationState.Uncertain or MoviePilotOperationState.Working
                ? MoviePilotResult.StateOf(operation) : match.Subscribed ? MoviePilotSubscribeState.Done : MoviePilotSubscribeState.Idle;
        }
        catch (MoviePilotException error)
        {
            result.Subscription = null;
            result.State = MoviePilotSubscribeState.Unknown;
            Report(UiText.Translate("订阅状态需核对"), error);
        }
    }

    /// <summary>电视剧开季设置；电影不用第二次确认，按当前明确状态执行一次新增或取消，然后重读。</summary>
    private async Task SubscribeAsync(MoviePilotResult result)
    {
        if (!_active || _service is not { } service || !result.CanSubscribe || !IsCurrent(_query) || !service.Available
            || !service.IsCurrentConnection(result.Media.ConnectionStamp) || !Results.Contains(result)) return;
        var visit = Volatile.Read(ref _visit);
        var identity = MoviePilotSubscriptionIdentity.Of(result.Media, "");
        var action = (visit, identity);
        if (!_subscriptionActions.Add(action)) return;
        var token = _query;
        var previous = result.State;
        var original = result.Subscription;
        var report = MoviePilotSubscribeReport.Cancelled;
        result.State = MoviePilotSubscribeState.Working;
        try
        {
            if (!QueryCurrent(service, visit, token) || !Results.Contains(result)) return;
            if (result.Media.Type == "电视剧")
            {
                if (_openSeasonPicker is null) throw new MoviePilotOperationBlockedException("订阅季设置尚未就绪");
                // 弹窗一点提交就收起，这个任务等写入走完才回来；结果先收着，等卡片状态重读完再上屏。
                report = await _openSeasonPicker(result.Media, token).ConfigureAwait(true);
            }
            else if (previous == MoviePilotSubscribeState.Unknown)
            {
                // 列表读取失败或重复身份时只核对，不把未知误认成未订阅而发送 POST。
            }
            else if (previous == MoviePilotSubscribeState.Uncertain)
                throw new MoviePilotOperationBlockedException("上次操作结果不明，请先在 MoviePilot 核对订阅与下载任务");
            else
            {
                await service.ApplyMovieSubscriptionAsync(result.Media, original, token).ConfigureAwait(true);
                if (!QueryCurrent(service, visit, token)) return;
                Notify(null, original is null ? $"已在 MoviePilot 订阅《{result.Media.Title}》" : $"已取消《{result.Media.Title}》的订阅", InfoBarSeverity.Success);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (QueryCurrent(service, visit, token) && Results.Contains(result))
            {
                Report($"《{result.Media.Title}》订阅操作未完成", error);
                AnnounceFailure("订阅操作未完成", $"《{result.Media.Title}》{Failure.Describe(error)}");
            }
        }
        finally
        {
            try
            {
                if (QueryCurrent(service, visit, token) && service.Available && service.IsCurrentConnection(result.Media.ConnectionStamp))
                {
                    IReadOnlyList<MoviePilotSubscription>? subscriptions = null;
                    try { subscriptions = await service.SubscriptionsAsync(token).ConfigureAwait(true); }
                    catch (OperationCanceledException) { }
                    catch (Exception error) { if (QueryCurrent(service, visit, token)) Report(UiText.Translate("订阅状态读取失败"), error); }
                    if (QueryCurrent(service, visit, token) && service.Available)
                        foreach (var current in Results.Where(item => MoviePilotSubscriptionPlan.SameMedia(item.Media, result.Media))) RefreshResult(current, subscriptions);
                }
            }
            finally
            {
                _subscriptionActions.Remove(action);
                // 卡片状态已经是读回来的真值，这时候再说「成了还是没成」，不会跟卡上的字打架。
                if (QueryCurrent(service, visit, token) && Results.Contains(result) && report.NoticeMessage.Length > 0)
                {
                    Notify(report.NoticeTitle, report.NoticeMessage, report.Severity);
                    // 成功只留在页面上；失败再弹一条系统通知，用户切走以后也看得见。
                    if (report.Kind == MoviePilotSubscribeReportKind.Failed) AnnounceFailure(report.NoticeTitle, report.NoticeMessage);
                }
            }
        }
    }

    /// <summary>用户在独立恢复键明确声明已核对；先读取当前服务器，再解当前电影身份的锁，绝不写入。</summary>
    private async Task ReviewSubscriptionAsync(MoviePilotResult result)
    {
        if (!_active || _service is not { } service || !result.CanReview || !IsCurrent(_query) || !service.Available || !Results.Contains(result)
            || !service.IsCurrentConnection(result.Media.ConnectionStamp)) return;
        var visit = Volatile.Read(ref _visit);
        var identity = MoviePilotSubscriptionIdentity.Of(result.Media, "");
        var action = (visit, identity);
        if (!_subscriptionActions.Add(action)) return;
        var token = _query;
        result.State = MoviePilotSubscribeState.Working;
        try
        {
            if (!QueryCurrent(service, visit, token) || !Results.Contains(result)) return;
            var subscriptions = await service.SubscriptionsAsync(token).ConfigureAwait(true);
            if (!QueryCurrent(service, visit, token) || !service.Available || !Results.Contains(result)) return;
            var current = MoviePilotSubscriptionPlan.Find(result.Media, "", subscriptions);
            service.ConfirmSeasonSubscriptionReviewed(result.Media);
            if (current is not null) service.ConfirmSubscriptionReviewed(current);
            foreach (var row in Results.Where(item => MoviePilotSubscriptionPlan.SameMedia(item.Media, result.Media))) RefreshResult(row, subscriptions);
            Notify(null, "已读取并解除当前电影的待核对状态；未发送订阅或取消请求", InfoBarSeverity.Informational);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (QueryCurrent(service, visit, token) && Results.Contains(result)) { result.State = MoviePilotSubscribeState.Uncertain; Report(UiText.Translate("订阅核对未完成"), error); }
        }
        finally { _subscriptionActions.Remove(action); }
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Release();
        base.Dispose();
    }

    /// <summary>只认当前访问、查询与结果；外部保留的旧行不能借用重开的页面动作。</summary>
    private Task SearchResourcesAsync(MoviePilotResult result)
    {
        if (!_active || _service is not { } service || !IsCurrent(_query) || !service.Available || !Results.Contains(result)
            || !service.IsCurrentConnection(result.Media.ConnectionStamp)) return Task.CompletedTask;
        return _openResources?.Invoke(result.Media) ?? Task.CompletedTask;
    }
}
