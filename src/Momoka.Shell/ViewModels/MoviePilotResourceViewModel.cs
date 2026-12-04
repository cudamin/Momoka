using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.MoviePilot;
using Momoka.Shell.Platform;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

public sealed partial class MoviePilotSubtitleRow(Momoka.MoviePilot.MoviePilotSubtitle subtitle, Func<MoviePilotSubtitleRow, Task> download, MoviePilotOperationState state) : ObservableObject
{
    public Momoka.MoviePilot.MoviePilotSubtitle Subtitle { get; } = subtitle;
    public string Title => Subtitle.Title;
    public string Meta => Subtitle.Meta;
    public string Description => Subtitle.Description;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    [NotifyPropertyChangedFor(nameof(DownloadLabel))]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand))]
    public partial MoviePilotOperationState State { get; set; } = state;
    public bool CanDownload => State == MoviePilotOperationState.Idle;
    public string DownloadLabel => UiText.Translate(State switch
    {
        MoviePilotOperationState.Working => "下载中…",
        MoviePilotOperationState.Submitted => "已提交",
        MoviePilotOperationState.Uncertain => "请先核对",
        _ => "下载字幕"
    });
    [RelayCommand(CanExecute = nameof(CanDownload))]
    private Task DownloadAsync() => download(this);
}

/// <summary>一条资源的下载走到哪了。四档，那颗键要说四种话，能不能按也跟着它走。</summary>
public enum MoviePilotDownloadState
{
    Idle,
    Working,
    Done,
    Failed,
    Uncertain
}

/// <summary>
/// 资源列表里的一行（一个种子）：包一条 <see cref="MoviePilotResource"/>，加上卡片点击要的状态与命令。
/// 下载逻辑不在这儿（要服务和确认），回调给视图模型 —— 同 <see cref="MoviePilotResult"/> 的路子。
/// <para>
/// 卡片本身就是下载入口（2026-10-29 用户令，对齐网页端 TorrentCard）：点卡片打开下载选择栏，卡上不再有
/// 下载按钮。卡片给读屏和悬停的说明必须跟着状态走 —— 已加入、请先核对、身份待核对时点下去什么也不会发生，
/// 那句话得提前说清楚，不能让人以为坏了。
/// </para>
/// </summary>
public sealed partial class MoviePilotResourceRow : ObservableObject
{
    private readonly Func<MoviePilotResourceRow, Task> _download;
    private readonly Action<MoviePilotResourceRow>? _openDetails;
    private readonly Func<int, CancellationToken, Task<byte[]>>? _fetchSiteIcon;

    public MoviePilotResourceRow(MoviePilotResource resource, Func<MoviePilotResourceRow, Task> download,
        Action<MoviePilotResourceRow>? openDetails = null, Func<int, CancellationToken, Task<byte[]>>? fetchSiteIcon = null)
    {
        Resource = resource;
        _download = download;
        _openDetails = openDetails;
        _fetchSiteIcon = fetchSiteIcon;
    }

    public MoviePilotResource Resource { get; }

    public string Title => Resource.Title;

    public string DisplayTitle => Resource.DisplayTitle;
    public string SeasonEpisode => Resource.SeasonEpisode ?? "";
    public string Seeders => $"↑ {Resource.Seeders}";
    public string Peers => $"↓ {Resource.Peers}";
    public string SizeText => Resource.SizeText;
    public string PromotionBadge => Resource.PromotionBadge;
    public string Resolution => Resource.Resolution ?? "";
    public string VideoCodec => Resource.VideoCodec ?? "";
    public string Edition => Resource.Edition ?? "";
    public string ReleaseGroup => Resource.ReleaseGroup ?? "";
    public string ResourceType => Resource.ResourceType ?? "";
    public string WebSource => Resource.WebSource ?? "";
    public string ResourceEffect => Resource.ResourceEffect ?? "";
    public Visibility PromotionVisibility => Show(PromotionBadge);
    public Visibility SeasonEpisodeVisibility => Show(SeasonEpisode);
    public Visibility ResolutionVisibility => Show(Resolution);
    public Visibility VideoVisibility => Show(VideoCodec);
    public Visibility EditionVisibility => Show(Edition);
    public Visibility GroupVisibility => Show(ReleaseGroup);
    public Visibility ResourceTypeVisibility => Show(ResourceType);
    public Visibility WebSourceVisibility => Show(WebSource);
    public Visibility EffectVisibility => Show(ResourceEffect);
    public Visibility HitAndRunVisibility => Resource.HitAndRun ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DetailsVisibility => CanOpenDetails ? Visibility.Visible : Visibility.Collapsed;
    private static Visibility Show(string value) => value.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public string SiteName => Resource.SiteName ?? "";

    public Visibility SiteVisibility => string.IsNullOrWhiteSpace(Resource.SiteName) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>对话框里没有站点图标时的首字占位，和网页端的站点图标回退同一个意思。</summary>
    public string SiteInitial => SiteName.Trim() is { Length: > 0 } name ? name[..1] : "?";

    internal Task<byte[]> FetchSiteIconAsync(CancellationToken cancellationToken) => Resource.SiteId is { } id && _fetchSiteIcon is not null
        ? _fetchSiteIcon(id, cancellationToken) : Task.FromResult(Array.Empty<byte>());

    internal Task ValidateSiteIconAsync(CancellationToken cancellationToken) => _fetchSiteIcon?.Invoke(0, cancellationToken) ?? Task.CompletedTask;

    private IReadOnlyList<MoviePilotResourceRow> _more = [];

    /// <summary>同一发布在其它站点的条目；卡片自身不在里面。</summary>
    public IReadOnlyList<MoviePilotResourceRow> More => _more;

    public int MoreCount => _more.Count;
    public string MoreLabel => UiText.Format("更多来源 ({0})", MoreCount);
    public Visibility MoreVisibility => MoreCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string MoreAutomationName => UiText.Format("查看其他来源：{0} 个", MoreCount);
    public string MoreHint => UiText.Translate("打开同一发布的其它站点，不会开始下载");

    internal void SetMore(IReadOnlyList<MoviePilotResourceRow> more)
    {
        if (_more.Count == more.Count && _more.SequenceEqual(more)) return;
        _more = more;
        OnPropertyChanged(nameof(More));
        OnPropertyChanged(nameof(MoreCount));
        OnPropertyChanged(nameof(MoreLabel));
        OnPropertyChanged(nameof(MoreVisibility));
        OnPropertyChanged(nameof(MoreAutomationName));
    }

    /// <summary>“其他来源”清单里的那一行：能下载就点这一行，不能下载就把原因留给读屏和悬停。</summary>
    public string SourceHint => CanDownload ? UiText.Translate("点击这一行打开下载设置") : CardHint;

    // 对话框每行只有一条副文案：身份拒绝优先，其次才是过程状态。
    public string SourceStatusText => DownloadProblem.Length > 0 ? DownloadProblem : StatusText;
    public Visibility SourceStatusVisibility => DownloadProblem.Length > 0 || State != MoviePilotDownloadState.Idle
        ? Visibility.Visible : Visibility.Collapsed;

    public string MetaLine => Resource.MetaLine;

    public Visibility MetaVisibility => Resource.MetaLine.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(StatusVisibility))]
    [NotifyPropertyChangedFor(nameof(SourceStatusText))]
    [NotifyPropertyChangedFor(nameof(SourceStatusVisibility))]
    [NotifyPropertyChangedFor(nameof(SubmittedVisibility))]
    [NotifyPropertyChangedFor(nameof(CardAutomationName))]
    [NotifyPropertyChangedFor(nameof(CardHint))]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand))]
    public partial MoviePilotDownloadState State { get; set; }

    public bool CanDownload => Resource.DownloadProblem is null &&
        State is MoviePilotDownloadState.Idle or MoviePilotDownloadState.Failed;

    /// <summary>卡片这一次点下去会做什么。不能下载时名字照实说「资源」，不假装还有下载入口。</summary>
    public string CardAutomationName => CanDownload ? $"下载资源：{Title}" : $"资源：{Title}";

    /// <summary>悬停与读屏共用的那句说明：能下载时告诉人点卡片，其余状态说清为什么点不动。</summary>
    public string CardHint => Resource.DownloadProblem is not null ? Resource.DownloadProblem
        : State switch
        {
            MoviePilotDownloadState.Working => "正在添加下载，等 MoviePilot 回话",
            MoviePilotDownloadState.Done => "已加入下载；要换下载器或目录请先在 MoviePilot 核对",
            MoviePilotDownloadState.Uncertain => "结果不明，请先在 MoviePilot 核对，确认不会重复下载",
            MoviePilotDownloadState.Failed => "上次添加未完成，点击卡片重试",
            _ => "点击卡片打开下载设置"
        };

    public string StatusText => State switch
    {
        MoviePilotDownloadState.Working => "添加中…",
        MoviePilotDownloadState.Done => "已加入下载",
        MoviePilotDownloadState.Uncertain => "请先核对",
        MoviePilotDownloadState.Failed => "下载未完成 · 点击重试",
        _ => ""
    };

    public Visibility StatusVisibility => State == MoviePilotDownloadState.Idle ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>已加入下载的卡片围一圈强调色：和网页端「已下载」的绿框同一个意思，不另加文案。</summary>
    public Visibility SubmittedVisibility => State == MoviePilotDownloadState.Done ? Visibility.Visible : Visibility.Collapsed;

    internal static MoviePilotDownloadState StateOf(MoviePilotOperationState state) => state switch
    {
        MoviePilotOperationState.Working => MoviePilotDownloadState.Working,
        MoviePilotOperationState.Submitted => MoviePilotDownloadState.Done,
        MoviePilotOperationState.Uncertain => MoviePilotDownloadState.Uncertain,
        _ => MoviePilotDownloadState.Idle
    };

    // 身份不匹配与操作过程是两件事：过程状态照实显示，拒绝原因也一直看得见，点卡片仍被拒绝。
    public string DownloadProblem => Resource.DownloadProblem ?? "";
    public Visibility DownloadProblemVisibility => Resource.DownloadProblem is null ? Visibility.Collapsed : Visibility.Visible;
    public string DetailsAutomationName => $"打开种子页面：{Title}";
    public bool CanOpenDetails => Resource.DetailsUri is not null && _openDetails is not null;
    public string DetailsHint => CanOpenDetails ? "在浏览器打开站点详情，不会开始下载" : "站点未提供可打开的种子页面";
    public string Description => Resource.Description ?? "";
    public Visibility DescriptionVisibility => Description.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string LabelsText => Resource.LabelsText;
    public Visibility LabelsVisibility => LabelsText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string PromotionText => Resource.PromotionText;
    public string PromotionHint => string.IsNullOrWhiteSpace(Resource.FreeUntil)
        ? "优惠以站点当前规则为准" : $"优惠截止：{Resource.FreeUntil}；以站点为准";
    public string PublishedLine => Resource.PublishedLine;

    [RelayCommand(CanExecute = nameof(CanOpenDetails))]
    private void OpenDetails() => _openDetails?.Invoke(this);

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private Task Download() => _download(this);
}

/// <summary>
/// 资源列表（一部片的可下载种子）的视图模型：进来就搜、铺成一行行，每行的「下载」接到二次确认加下单上。
/// 复用 <see cref="PageViewModel"/> 的忙/通知条/载入代次。
/// </summary>
public sealed partial class MoviePilotResourceViewModel : PageViewModel
{
    private const string Category = "moviepilot";

    private MoviePilotService? _service;
    private Func<int, CancellationToken, Task<byte[]>>? _fetchSiteIcon;
    private ISystemLauncher? _launcher;
    private MoviePilotMedia? _media;
    private MoviePilotMediaSearchOptions? _options;
    private readonly List<MoviePilotSearchPage> _nextPages = [];
    private MoviePilotDetailSearch? _resourceSearch;
    private string _resourceConnection = "";
    private CancellationTokenSource? _recommendation;
    private int _recommendationGeneration;
    private int _resultsGeneration;
    private int _searchGeneration;
    private int[] _recommendationIndices = [];
    private bool _recommendationBusy;
    private bool _recommendationMayBeRunning;
    private bool _applyingRecommendationResults;
    private string _recommendationMessage = "";
    internal Func<TimeSpan, CancellationToken, Task> RecommendationDelayAsync { get; set; } =
        static (delay, cancellationToken) => Task.Delay(delay, cancellationToken);

    /// <summary>
    /// 这一层面板的这次“活跃期”，不是某一次搜索的生命周期。下载确认可以横跨一次站点改动（改站点不收起结果），
    /// 所以它不能跟着搜索代次作废；页面收起时取消，让对话框和请求一起停，下一次操作再开一段新的。
    /// </summary>
    private CancellationTokenSource _life = new();

    private CancellationToken BeginAction()
    {
        if (_life.IsCancellationRequested) { _life.Dispose(); _life = new(); }
        return _life.Token;
    }

    private Func<MoviePilotResource, CancellationToken, Task<MoviePilotDownloadOptions?>>? _chooseDownload;

    internal void UseDownloadPicker(Func<MoviePilotResource, CancellationToken, Task<MoviePilotDownloadOptions?>> choose) => _chooseDownload = choose;

    public MoviePilotResourceViewModel()
    {
        EmptyNotice = "";
        SearchSites.SelectionChanged += OnSearchSitesChanged;
        Browser.Rows.CollectionChanged += OnRecommendationRowsChanged;
        Browser.VisibleResourcesChanged += OnVisibleResourcesChanged;
        Browser.PropertyChanged += OnRecommendationBrowserChanged;
    }

    public MoviePilotSitePickerViewModel SearchSites { get; } = new();

    public MoviePilotResourceBrowserViewModel Browser { get; } = new();
    public MoviePilotSearchProgressViewModel SearchProgress { get; } = new();
    public MoviePilotSearchDiagnosticsViewModel SearchDiagnostics { get; } = new();
    public ObservableCollection<MoviePilotResourceRow> Resources => Browser.Rows;
    public Visibility MoreResourcesVisibility => Show(_nextPages.Count > 0);
    public bool CanLoadMoreResources => !Busy && !_recommendationBusy && _nextPages.Count > 0;

    public Visibility RecommendationVisibility => _options?.Subtitles != true && Browser.HasResults
        ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RecommendationBusyVisibility => _recommendationBusy ? Visibility.Visible : Visibility.Collapsed;
    public bool RecommendationIsBusy => _recommendationBusy;
    public Visibility RecommendationMessageVisibility => RecommendationBusyVisibility == Visibility.Visible
        || _recommendationMessage.Length > 0 || RecommendationEligibilityMessage.Length > 0
        ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RecommendationScopeWarningVisibility => RecommendationVisibility;
    public Visibility RecommendationToggleVisibility => Browser.HasRecommendations ? Visibility.Visible : Visibility.Collapsed;
    public bool CanRequestRecommendation => !_recommendationBusy && !Busy && _service is { Available: true } service
        && TryGetVisibleRecommendationIndices(out var indices, out var stamp)
        && indices.Length > 0 && service.IsCurrentConnection(stamp);
    public bool CanToggleRecommendation => !_recommendationBusy && Browser.HasRecommendations;
    public string RecommendationScopeWarning => UiText.Translate("MoviePilot 的 AI 推荐使用服务端最近搜索结果；其他客户端并发搜索可能造成推荐错配。");
    public string RecommendationActionText => UiText.Translate(Browser.HasRecommendations ? "重新 AI 推荐" : "AI 推荐");
    public string RecommendationToggleText => UiText.Translate(Browser.RecommendedOnly ? "显示全部资源" : "仅看 AI 推荐");
    public string RecommendationMessage => UiText.Translate(_recommendationBusy ? "正在生成 AI 推荐…"
        : _recommendationMessage.Length > 0 ? _recommendationMessage : RecommendationEligibilityMessage);

    private string RecommendationEligibilityMessage
    {
        get
        {
            if (_options?.Subtitles == true || !Browser.HasResults || Busy) return "";
            if (_service is not { Available: true }) return "MoviePilot 连接不可用，请重新连接后刷新。";
            if (!TryGetVisibleRecommendationIndices(out _, out var stamp)) return _recommendationEligibilityFailure;
            return _service.IsCurrentConnection(stamp) ? "" : "MoviePilot 连接已改变，请重新搜索后再试。";
        }
    }
    private string _recommendationEligibilityFailure = "";

    /// <summary>对话框标题那一行——搜的是哪部片。</summary>
    public string Heading => (_media?.Display ?? "资源") + (_options?.Subtitles == true ? " · 字幕" : "");
    public ObservableCollection<MoviePilotSubtitleRow> Subtitles { get; } = [];
    public Visibility SubtitlesVisibility => Show(_options?.Subtitles == true);
    public Visibility TorrentsVisibility => Show(_options?.Subtitles != true);
    internal Func<MoviePilotSubtitle, IReadOnlyList<string>, CancellationToken, Task<string?>>? ChooseSubtitlePath { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyVisibility))]
    public partial bool ShowEmptyNotice { get; set; }

    public Visibility EmptyVisibility => Show(ShowEmptyNotice);

    [ObservableProperty]
    public partial string EmptyNotice { get; set; }

    internal void Attach(MoviePilotService service, MoviePilotMedia media, ISystemLauncher launcher, MoviePilotMediaSearchOptions? options = null)
    {
        CancelRecommendation();
        _searchGeneration++;
        _resultsGeneration++;
        _ = BeginAction();
        if (_service is { } previous) previous.AvailabilityChanged -= OnRecommendationAvailabilityChanged;
        SearchDiagnostics.Clear();
        _service = service;
        service.AvailabilityChanged += OnRecommendationAvailabilityChanged;
        _launcher = launcher;
        _media = media;
        _options = options;
        Subtitles.Clear();
        OnPropertyChanged(nameof(SubtitlesVisibility)); OnPropertyChanged(nameof(TorrentsVisibility));
        SearchSites.Attach(service, media.Type);
        OnPropertyChanged(nameof(Heading));
        RaiseRecommendationProperties();
    }

    public override Task ReloadAsync() => SearchAsync();

    internal void PrepareSearch()
    {
        CancelRecommendation();
        _searchGeneration++;
        _resultsGeneration++;
        base.Cancel();
        IsReady = true;
        SearchDiagnostics.Clear();
        ClearResourcePages();
        Browser.SetResults([]);
        Subtitles.Clear();
        EmptyNotice = "选择搜索站点后，点击“搜索资源”开始";
        ShowEmptyNotice = true;
    }

    /// <summary>去搜这部片的资源。各站点现捞，可能要等几十秒——忙态那根线会一直转着。</summary>
    internal async Task SearchAsync()
    {
        if (_service is not { } service || _media is not { } media) return;

        CancelRecommendation();
        _resultsGeneration++;
        _searchGeneration++;
        var token = BeginLoad();
        if (!IsCurrent(token)) return;
        var stamp = service.ConnectionStamp;
        SearchDiagnostics.Clear();
        ClearResourcePages();
        Browser.SetResults([]);
        Subtitles.Clear();
        ShowEmptyNotice = false;
        var progress = SearchProgress.Start("标题：" + _media.Title, _media.Year, () => IsCurrent(token), _options?.Subtitles == true);

        try
        {
            await SearchSites.PrepareSelectionAsync().ConfigureAwait(true);
            if (!IsCurrent(token)) return;
            if (!SearchSites.HasSelection)
            {
                EmptyNotice = "请先选择搜索站点，或使用 MoviePilot 默认站点";
                ShowEmptyNotice = true;
                EndLoad(token);
                return;
            }
            if (_options?.Subtitles == true)
            {
                Subtitles.Clear();
                var subtitles = await _service.SearchSubtitlesAsync(_media, SearchSites.Selection, _options.Episode, token, progress);
                if (!IsCurrent(token)) return;
                foreach (var subtitle in subtitles) Subtitles.Add(new(subtitle, DownloadSubtitleAsync, _service.SubtitleState(subtitle)));
                EmptyNotice = "没有找到字幕"; ShowEmptyNotice = subtitles.Count == 0; EndLoad(token); return;
            }
            var search = new MoviePilotDetailSearch(media, _options ?? new(), SearchSites.Selection);
            var page = await service.SearchDetailResourcesAsync(search, token, progress).ConfigureAwait(true);
            if (!IsCurrent(token) || !service.IsCurrentConnection(stamp)) return;
            var found = page.Resources;
            SearchDiagnostics.Set(page.Diagnostics, service, stamp);
            _resourceConnection = stamp;
            _resourceSearch = search;
            _nextPages.AddRange(page.NextPages);
            UpdateResourcePages();

            _fetchSiteIcon = _service.CaptureSiteIconFetcher();
            Browser.SetResults(found.Select(resource => new MoviePilotResourceRow(resource, DownloadAsync, OpenDetails, _fetchSiteIcon)
            {
                State = MoviePilotResourceRow.StateOf(_service.DownloadState(resource))
            }), _options?.Episode is > 0 and var episode ? episode : null);
            _resultsGeneration++;
            RaiseRecommendationProperties();

            EmptyNotice = "没找到可下载的资源，换个别的片或稍后再试";
            ShowEmptyNotice = found.Count == 0;
            EndLoad(token);
        }
        catch (OperationCanceledException)
        {
            EndLoad(token);
        }
        catch (Exception error)
        {
            if (!IsCurrent(token)) return;

            Log.Warn(Category, $"搜《{_media.Title}》资源失败", error);
            Report("搜索资源失败", error);
            Browser.SetResults([]);
            ShowEmptyNotice = false;
            EndLoad(token);
        }
    }

    protected override void BusyChanged()
    {
        if (!Busy) SearchProgress.Stop();
        UpdateResourcePages();
        RaiseRecommendationProperties();
    }

    private void ClearResourcePages()
    {
        _nextPages.Clear();
        _resourceSearch = null;
        _resourceConnection = "";
        UpdateResourcePages();
    }

    private void UpdateResourcePages()
    {
        OnPropertyChanged(nameof(MoreResourcesVisibility));
        OnPropertyChanged(nameof(CanLoadMoreResources));
    }

    internal async Task LoadMoreResourcesAsync()
    {
        if (!CanLoadMoreResources || _service is not { } service || _resourceSearch is not { } search) return;
        var stamp = _resourceConnection;
        var pages = _nextPages.ToArray();
        var token = BeginLoad();
        if (!IsCurrent(token)) return;
        var progress = SearchProgress.Start(search.Media.Title, search.Media.Year, () => IsCurrent(token));
        try
        {
            foreach (var page in pages)
            {
                if (!IsCurrent(token) || !service.IsCurrentConnection(stamp)) return;
                try
                {
                    var result = await service.SearchDetailResourcesAsync(search, token, progress, page).ConfigureAwait(true);
                    if (!IsCurrent(token) || !service.IsCurrentConnection(stamp)) return;
                    SearchDiagnostics.Set(result.Diagnostics, service, stamp);
                    if (result.Resources.Count > 0)
                    {
                        Browser.ClearRecommendations();
                        Browser.AppendResults(result.Resources.Select(resource => new MoviePilotResourceRow(resource, DownloadAsync, OpenDetails, _fetchSiteIcon)
                        {
                            State = MoviePilotResourceRow.StateOf(service.DownloadState(resource))
                        }));
                        ShowEmptyNotice = false;
                        _resultsGeneration++;
                    }
                    _nextPages.Remove(page);
                    _nextPages.AddRange(result.NextPages);
                    UpdateResourcePages();
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    if (!IsCurrent(token)) return;
                    Report("加载更多资源失败，可重试未完成的来源", error);
                }
            }
        }
        catch (OperationCanceledException) { }
        finally { EndLoad(token); }
    }

    internal async Task RecommendAsync()
    {
        if (_service is not { Available: true } service || _media is null || Browser.Rows.Count == 0 || Busy || _recommendationBusy) return;
        // 重新推荐沿用当前筛选，但先从仅推荐视图恢复完整筛选结果，避免把上一轮推荐集合当作新输入范围。
        if (Browser.RecommendedOnly) Browser.ToggleRecommendedOnly();
        if (!TryGetVisibleRecommendationIndices(out var indices, out var connectionStamp))
        {
            RaiseRecommendationProperties();
            return;
        }
        if (!service.IsCurrentConnection(connectionStamp)) return;

        var force = Browser.HasRecommendations || _recommendationMayBeRunning;
        Browser.ClearRecommendations();
        CancelRecommendation();
        var generation = ++_recommendationGeneration;
        var resultsGeneration = _resultsGeneration;
        var searchGeneration = _searchGeneration;
        var requestedIndices = indices.ToArray();
        var life = _life;
        var linked = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        _recommendation = linked;
        _recommendationIndices = requestedIndices;
        _recommendationBusy = true;
        _recommendationMayBeRunning = true;
        _recommendationMessage = "";
        RaiseRecommendationProperties();

        try
        {
            // 推荐端点的 check_only 是 MoviePilot 实例级状态，没有搜索上下文 ID。先拒绝已运行的
            // 全局任务，避免普通启动或 force 把另一客户端正在跑的推荐替换掉。
            var currentTask = await service.RecommendSearchResultsAsync(connectionStamp, null, checkOnly: true,
                force: false, cancellationToken: linked.Token).ConfigureAwait(true);
            if (!CurrentRecommendation(service, connectionStamp, requestedIndices, searchGeneration, resultsGeneration, life, linked, linked.Token, generation)) return;
            if (currentTask.State == "running")
            {
                _recommendationMessage = "MoviePilot 正在处理另一项 AI 推荐，请稍后重试。";
                _recommendationMayBeRunning = false;
                return;
            }

            var status = await service.RecommendSearchResultsAsync(connectionStamp, indices, checkOnly: false,
                force: force || currentTask.State is "completed" or "error", cancellationToken: linked.Token).ConfigureAwait(true);
            while (status.State == "running")
            {
                if (!CurrentRecommendation(service, connectionStamp, requestedIndices, searchGeneration, resultsGeneration, life, linked, linked.Token, generation)) return;
                await RecommendationDelayAsync(TimeSpan.FromSeconds(5), linked.Token).ConfigureAwait(true);
                if (!CurrentRecommendation(service, connectionStamp, requestedIndices, searchGeneration, resultsGeneration, life, linked, linked.Token, generation)) return;
                status = await service.RecommendSearchResultsAsync(connectionStamp, null, checkOnly: true,
                    force: false, cancellationToken: linked.Token).ConfigureAwait(true);
            }

            if (!CurrentRecommendation(service, connectionStamp, requestedIndices, searchGeneration, resultsGeneration, life, linked, linked.Token, generation)) return;
            _applyingRecommendationResults = true;
            switch (status.State)
            {
                case "completed" when status.Results.Count > 0:
                    Browser.SetRecommendedResults(status.Results);
                    _recommendationMessage = Browser.HasRecommendations
                        ? Browser.UnmappedRecommendationCount > 0
                            ? UiText.Format("已显示 AI 推荐资源；有 {0} 项结果无法对应到当前资源。", Browser.UnmappedRecommendationCount)
                            : "已显示 AI 推荐资源。"
                        : "AI 推荐结果与当前资源不匹配，请重新搜索后再试。";
                    break;
                case "disabled":
                    _recommendationMessage = "MoviePilot 未启用 AI 推荐。";
                    break;
                case "error":
                    _recommendationMessage = "MoviePilot AI 推荐失败，请稍后重试。";
                    break;
                default:
                    _recommendationMessage = "没有可显示的 AI 推荐资源。";
                    break;
            }
            _recommendationMayBeRunning = false;
            _applyingRecommendationResults = false;
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (CurrentRecommendation(service, connectionStamp, requestedIndices, searchGeneration, resultsGeneration, life, linked, linked.Token, generation))
            {
                Log.Warn(Category, "读取 MoviePilot AI 推荐失败", error);
                _recommendationMessage = Failure.Describe(error);
            }
        }
        finally
        {
            _applyingRecommendationResults = false;
            if (ReferenceEquals(_recommendation, linked))
            {
                _recommendation = null;
                _recommendationBusy = false;
                RaiseRecommendationProperties();
            }
            linked.Dispose();
        }
    }

    internal void ToggleRecommendedOnly()
    {
        if (!CanToggleRecommendation) return;
        Browser.ToggleRecommendedOnly();
        _recommendationMessage = "";
        RaiseRecommendationProperties();
    }

    private bool TryGetVisibleRecommendationIndices(out int[] indices)
        => TryGetVisibleRecommendationIndices(out indices, out _);

    private bool TryGetVisibleRecommendationIndices(out int[] indices, out string connectionStamp)
    {
        indices = [];
        connectionStamp = "";
        _recommendationEligibilityFailure = "";
        var rows = Browser.VisibleRows;
        if (rows.Count == 0)
        {
            _recommendationEligibilityFailure = "当前没有可推荐的资源。";
            return false;
        }
        if (rows.Any(row => row.Resource.SearchResultIndex is null))
        {
            _recommendationEligibilityFailure = "当前资源缺少服务端索引，无法安全对应 AI 推荐结果。请重新搜索后再试。";
            return false;
        }
        indices = rows.Select(row => row.Resource.SearchResultIndex!.Value).ToArray();
        var stamps = rows.Select(row => row.Resource.ConnectionStamp).Distinct(StringComparer.Ordinal).ToArray();
        if (stamps.Length != 1 || string.IsNullOrWhiteSpace(stamps[0]))
        {
            indices = [];
            _recommendationEligibilityFailure = "当前资源不属于同一个 MoviePilot 连接，无法安全生成 AI 推荐。请重新搜索后再试。";
            return false;
        }
        connectionStamp = stamps[0];
        if (indices.Length > 2000 || indices.Any(index => index > 100_000)
            || indices.Distinct().Count() != indices.Length)
        {
            indices = [];
            connectionStamp = "";
            _recommendationEligibilityFailure = "当前资源范围无法安全提交 AI 推荐，请调整筛选或重新搜索。";
            return false;
        }
        return true;
    }

    private bool CurrentRecommendation(MoviePilotService service, string connectionStamp,
        IReadOnlyList<int> requestedIndices, int searchGeneration, int resultsGeneration, CancellationTokenSource life,
        CancellationTokenSource recommendation, CancellationToken token, int generation)
    {
        if (generation != _recommendationGeneration || token.IsCancellationRequested || !ReferenceEquals(_recommendation, recommendation)
            || !ReferenceEquals(_service, service) || !ReferenceEquals(_life, life) || _searchGeneration != searchGeneration
            || _resultsGeneration != resultsGeneration
            || !service.Available || !service.IsCurrentConnection(connectionStamp)
            || !TryGetVisibleRecommendationIndices(out var currentIndices, out var currentStamp)
            || currentStamp != connectionStamp || !requestedIndices.SequenceEqual(currentIndices)) return false;
        return true;
    }

    private void CancelRecommendation()
    {
        _recommendationGeneration++;
        var running = _recommendation;
        _recommendation = null;
        _recommendationIndices = [];
        running?.Cancel();
        _recommendationBusy = false;
        _recommendationMessage = "";
        RaiseRecommendationProperties();
    }

    private void OnRecommendationRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_recommendationBusy && !_applyingRecommendationResults && (!TryGetVisibleRecommendationIndices(out var current, out _)
            || !_recommendationIndices.SequenceEqual(current))) CancelRecommendation();
        RaiseRecommendationProperties();
    }

    /// <summary>
    /// 组内来源增删时卡片集合可能一点不变（代表没换），但提交给 AI 推荐的索引范围已经变了；
    /// 和卡片集合变化走同一套撤销判断。
    /// </summary>
    private void OnVisibleResourcesChanged(object? sender, EventArgs e) =>
        OnRecommendationRowsChanged(sender, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));

    private void OnRecommendationBrowserChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MoviePilotResourceBrowserViewModel.HasRecommendations)
            or nameof(MoviePilotResourceBrowserViewModel.RecommendedOnly)) RaiseRecommendationProperties();
    }

    private void OnRecommendationAvailabilityChanged(object? sender, EventArgs e)
    {
        if (_service is not { Available: true } service || !TryGetVisibleRecommendationIndices(out _, out var stamp)
            || !service.IsCurrentConnection(stamp)) CancelRecommendation();
        RaiseRecommendationProperties();
    }

    private void RaiseRecommendationProperties()
    {
        OnPropertyChanged(nameof(CanLoadMoreResources));
        OnPropertyChanged(nameof(RecommendationVisibility));
        OnPropertyChanged(nameof(RecommendationBusyVisibility));
        OnPropertyChanged(nameof(RecommendationIsBusy));
        OnPropertyChanged(nameof(RecommendationMessageVisibility));
        OnPropertyChanged(nameof(RecommendationScopeWarningVisibility));
        OnPropertyChanged(nameof(RecommendationToggleVisibility));
        OnPropertyChanged(nameof(CanRequestRecommendation));
        OnPropertyChanged(nameof(CanToggleRecommendation));
        OnPropertyChanged(nameof(RecommendationActionText));
        OnPropertyChanged(nameof(RecommendationToggleText));
        OnPropertyChanged(nameof(RecommendationMessage));
    }

    private async Task DownloadSubtitleAsync(MoviePilotSubtitleRow row)
    {
        if (_service is null || !Subtitles.Contains(row) || ChooseSubtitlePath is null || !row.CanDownload) return;
        var query = BeginAction();
        row.State = MoviePilotOperationState.Working;
        try
        {
            var paths = await _service.SubtitlePathsAsync(row.Subtitle, query);
            if (query.IsCancellationRequested) return;
            var path = await ChooseSubtitlePath(row.Subtitle, paths, query);
            if (path is null || query.IsCancellationRequested) { row.State = MoviePilotOperationState.Idle; return; }
            var count = await _service.DownloadSubtitleAsync(row.Subtitle, path, query);
            if (query.IsCancellationRequested) return;
            row.State = MoviePilotOperationState.Submitted;
            Notify("字幕下载", count > 0 ? $"MoviePilot 已保存 {count} 个字幕文件。" : "请求已提交，请在 MoviePilot 核对保存结果。", InfoBarSeverity.Success);
        }
        catch (Exception error)
        {
            row.State = _service.SubtitleState(row.Subtitle);
            if (!query.IsCancellationRequested) Report("字幕下载失败", error);
        }
    }

    /// <summary>
    /// 站点范围只影响下一次搜索（2026-10-29 用户令：取消勾选默认站点时不许把眼前的结果清空）。
    /// 在飞的旧搜索仍然作废 —— 它请求的是改选之前那个站点范围；已经铺出来的卡片和字幕留在原地，
    /// 下一次搜索（站点弹窗的「搜索」或面板上的「搜索资源」）才换掉它们，留在原地的卡片照样能打开下载确认。
    /// </summary>
    private void OnSearchSitesChanged()
    {
        CancelRecommendation();
        _searchGeneration++;
        base.Cancel();
        ClearResourcePages();
        IsReady = true;
        if (Browser.HasResults || Subtitles.Count > 0)
        {
            Notify("搜索站点已更改", "当前结果仍是刚才那次搜索的；点“搜索资源”后才会按新站点重搜。", InfoBarSeverity.Informational);
            return;
        }
        EmptyNotice = SearchSites.HasSelection
            ? "搜索站点已更改，点击“搜索资源”应用"
            : "请至少选择一个站点，或使用 MoviePilot 默认站点";
        ShowEmptyNotice = true;
    }

    public override void Cancel()
    {
        CancelRecommendation();
        if (_service is { } service) service.AvailabilityChanged -= OnRecommendationAvailabilityChanged;
        if (!_life.IsCancellationRequested) _life.Cancel();
        SearchSites.Cancel();
        Subtitles.Clear();
        SearchDiagnostics.Clear();
        ClearResourcePages();
        base.Cancel();
    }

    public override void Dispose()
    {
        CancelRecommendation();
        SearchProgress.Stop();
        SearchDiagnostics.Clear();
        _life.Dispose();
        base.Dispose();
    }

    private void OpenDetails(MoviePilotResourceRow row)
    {
        if (row.Resource.DetailsUri is not { } uri || _launcher is null) return;
        try { _launcher.OpenUrl(uri.AbsoluteUri); }
        catch (Exception error) { Report("打开种子页面失败", error); }
    }

    /// <summary>
    /// 点一张资源卡：先二次确认（对外副作用 —— 真的把种子加进 MoviePilot 的下载器、开始下载），确认了
    /// 才下单。成功置「已加入下载」，失败置「重试下载」，那句话已是给人看的。
    /// <para>
    /// 这里认的是「这张卡还在当前结果里、面板还开着」，不是某一次搜索的代次：改站点会作废在飞的搜索，
    /// 但留下的卡仍然是用户眼前这一批，点开下载确认不该因此失效。
    /// </para>
    /// </summary>
    private async Task DownloadAsync(MoviePilotResourceRow row)
    {
        if (_service is null || !row.CanDownload || !Browser.ContainsVisibleRow(row)) return;
        var token = BeginAction();
        if (_chooseDownload is null) return;
        var options = await _chooseDownload(row.Resource, token).ConfigureAwait(true);
        if (options is null || token.IsCancellationRequested) return;

        row.State = MoviePilotDownloadState.Working;
        try
        {
            await _service.DownloadAsync(row.Resource, token, options).ConfigureAwait(true);
            if (token.IsCancellationRequested) return;
            row.State = MoviePilotDownloadState.Done;
            Notify(null, $"已加入下载：{row.Title}", InfoBarSeverity.Success);
        }
        catch (Exception error)
        {
            if (token.IsCancellationRequested) return;
            row.State = error is MoviePilotOperationUncertainException or MoviePilotOperationBlockedException
                ? MoviePilotDownloadState.Uncertain : MoviePilotDownloadState.Failed;
            Log.Warn(Category, $"下载「{row.Title}」未完成", error);
            Report($"加入下载未完成：{row.Title}", error);
        }
    }
}
