using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.ViewModels;

public sealed partial class MoviePilotSubscriptionCard : ObservableObject
{
    /// <summary>
    /// 详情页头部那张背景图解码到多宽。它铺的是一整块面板（约 900～1400 逻辑像素），按海报那档
    /// 170 解出来再放大就是一团糊；960 在这个宽度上够用，又不至于为一张底图吃掉几 MB。
    /// </summary>
    private const int BackdropDecodeWidth = 960;

    private CancellationTokenSource? _imageLoad;
    private CancellationTokenSource? _backdropLoad;
    private CancellationTokenSource? _avatarLoad;
    private Func<string, CancellationToken, Task<byte[]>>? _fetchImage;
    internal bool UsesImages(Func<string, CancellationToken, Task<byte[]>> fetch) => ReferenceEquals(_fetchImage, fetch);
    public MoviePilotSubscriptionCard(MoviePilotSubscription subscription) => Subscription = subscription;
    internal void BindImages(Func<string, CancellationToken, Task<byte[]>> fetch) => _fetchImage ??= fetch;
    public MoviePilotSubscription Subscription { get; private set; }
    public string Title => MoviePilotSubscriptionText.Title(Subscription);
    public string Status => Subscription.StateLabel;
    public string Progress => Subscription.ProgressLabel;
    public string ProgressCount => Subscription.DownloadedEpisodes is { } count
        ? UiText.Format("{0} / {1} 集", count, Subscription.TotalEpisodes) : "";
    public Visibility ProgressVisibility => Progress.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string UpdatedText => MoviePilotSubscriptionPresentation.Updated(Subscription.LastUpdate, DateTimeOffset.Now, UiText.Translate);
    public Visibility UpdatedVisibility => UpdatedText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MetadataVisibility => Progress.Length > 0 || UpdatedText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string SubscriberName => Subscription.Username.Trim();
    public string SubscriberTooltip => UiText.Format("订阅人：{0}", SubscriberName);
    public Visibility SubscriberVisibility => Subscription.ShowSubscriber ? Visibility.Visible : Visibility.Collapsed;
    public string Overview => Subscription.Media.Overview ?? "";
    public string Identity => Subscription.Media.Confirmation;
    public string Glyph => Subscription.IsSeries ? "\uE7F4" : "\uE8B2";
    /// <summary>
    /// 这张卡画多宽。主页两排固定 170；订阅库「详情」的海报墙按页面可用宽度摊格子，会把墙里这一份
    /// 卡片的宽度改成格宽（与媒体库同一条算术），所以这里是可写、会通知的。封面解码宽度也跟着它走，
    /// 免得宽出来的那一截是放大的。
    /// </summary>
    private double _cardWidth = CardSize.PosterWidth;
    public double CardWidth
    {
        get => _cardWidth;
        internal set
        {
            if (!double.IsFinite(value) || value <= 0 || Math.Abs(_cardWidth - value) < 0.5) return;
            _cardWidth = value;
            OnPropertyChanged(nameof(CardWidth));
            OnPropertyChanged(nameof(PosterHeight));
            OnPropertyChanged(nameof(RowHeight));
        }
    }

    public double PosterHeight => CardSize.HeightFor((int)Math.Round(CardWidth), false);
    public double RowHeight => PosterHeight + CardSize.Chrome;

    /// <summary>
    /// 标题下面那一行：这条订阅认的是哪部作品。来源与编号成对出现（豆瓣的 42 和 TMDB 的 42 不是一部片），
    /// 认不出的来源原样带出，见 <see cref="MoviePilotSourceNames"/>。
    /// </summary>
    public string Meta => MoviePilotSubscriptionText.Metadata(Subscription);

    /// <summary>
    /// 详情页资料卡里「订阅信息」那一串事实，投影在 Core（见 <see cref="MoviePilotSubscriptionFacts"/>）。
    /// 规则那一串（<c>MoviePilotSubscriptionFacts.Rules</c>）不再进这个视图模型：页面上那块「订阅规则」
    /// 卡已按用户令（2026-10-12）删掉，规则在「编辑订阅」里看和改。
    /// </summary>
    public IReadOnlyList<MoviePilotSubscriptionFact> InfoFacts => MoviePilotSubscriptionFacts.Info(Subscription);

    /// <summary>评分是 0～10 的读数，五颗星按 10 分制的一半折算。</summary>
    public bool HasRating => Subscription.Vote is > 0;
    public double RatingValue => (Subscription.Vote ?? 0) / 2;
    public string RatingText => HasRating ? $"{Subscription.Vote:0.0} / 10" : UiText.Translate("暂无评分");

    /// <summary>
    /// 五颗星的字形：够到的实心（FavoriteStarFill），不够的空心（FavoriteStar）。取整走「四舍五入、.5 向上」——
    /// 9 分是四颗半，画成五颗实心才不至于把「很好」读成「还行」。
    /// </summary>
    public IReadOnlyList<string> Stars => Enumerable.Range(0, 5)
        .Select(index => index < Math.Round((Subscription.Vote ?? 0) / 2, MidpointRounding.AwayFromZero) ? "\uE735" : "\uE734")
        .ToArray();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyPosterVisibility))]
    public partial BitmapImage? Poster { get; set; }
    public Visibility EmptyPosterVisibility => Poster is null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>头部那张横版底图。缺图时那一层不画，标题与操作照旧站在面板底色上。</summary>
    [ObservableProperty]
    public partial BitmapImage? Backdrop { get; set; }

    [ObservableProperty]
    public partial BitmapImage? SubscriberAvatar { get; set; }

    public void Update(MoviePilotSubscription subscription)
    {
        if (Subscription.SubscriberAvatar != subscription.SubscriberAvatar || Subscription.Username != subscription.Username
            || !subscription.ShowSubscriber)
        { _avatarLoad?.Cancel(); _avatarLoad = null; SubscriberAvatar = null; }
        if (Subscription.Media.PosterUrl != subscription.Media.PosterUrl) Release();
        if (Subscription.Media.BackdropUrl != subscription.Media.BackdropUrl) { _backdropLoad?.Cancel(); _backdropLoad = null; Backdrop = null; }
        Subscription = subscription;
        OnPropertyChanged(string.Empty);
    }

    public async Task LoadPosterAsync(MoviePilotService service)
    {
        if (Poster is not null || _imageLoad is not null || !service.IsCurrentSubscription(Subscription)
            || MoviePilotSubscriptionPresentation.PosterUrl(Subscription) is not { } poster) return;
        if (_fetchImage is null) return;
        using var pending = new CancellationTokenSource();
        _imageLoad = pending;
        try
        {
            var bytes = await _fetchImage(poster, pending.Token);
            var image = await PosterLoader.DecodeAsync(bytes, Math.Max(1, (int)Math.Round(CardWidth)));
            if (!pending.IsCancellationRequested && ReferenceEquals(_imageLoad, pending) && service.IsCurrentSubscription(Subscription)) Poster = image;
        }
        catch (Exception) { /* 缺封面仍保留可访问的标题和操作。 */ }
        finally { if (ReferenceEquals(_imageLoad, pending)) _imageLoad = null; }
    }

    public async Task LoadSubscriberAvatarAsync(MoviePilotService service)
    {
        if (!Subscription.ShowSubscriber || SubscriberAvatar is not null || _avatarLoad is not null
            || !service.IsCurrentSubscription(Subscription) || Subscription.SubscriberAvatar.Length == 0) return;
        var source = Subscription.SubscriberAvatar;
        using var pending = new CancellationTokenSource();
        _avatarLoad = pending;
        try
        {
            var bytes = MoviePilotSubscriptionPresentation.AvatarBytes(source);
            if (bytes.Length == 0 && _fetchImage is not null && Uri.TryCreate(source, UriKind.Absolute, out var url)
                && url.Scheme is "https" or "http") bytes = await _fetchImage(url.AbsoluteUri, pending.Token);
            if (bytes.Length == 0 || pending.IsCancellationRequested) return;
            var image = await PosterLoader.DecodeAsync(bytes, 32);
            if (!pending.IsCancellationRequested && ReferenceEquals(_avatarLoad, pending)
                && service.IsCurrentSubscription(Subscription)) SubscriberAvatar = image;
        }
        catch (Exception) { /* 缺图或图片失效时保留用户名首字头像与提示。 */ }
        finally { if (ReferenceEquals(_avatarLoad, pending)) _avatarLoad = null; }
    }

    /// <summary>
    /// 头部底图单独一趟：它比海报大得多（见 <see cref="BackdropDecodeWidth"/>），失败与缺图都只是不画这一层，
    /// 不影响标题、规则和操作。
    /// </summary>
    public async Task LoadBackdropAsync(MoviePilotService service)
    {
        if (Backdrop is not null || _backdropLoad is not null || !service.IsCurrentSubscription(Subscription)
            || !Uri.TryCreate(Subscription.Media.BackdropUrl, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")) return;
        if (_fetchImage is null) return;
        using var pending = new CancellationTokenSource();
        _backdropLoad = pending;
        try
        {
            var bytes = await _fetchImage(url.AbsoluteUri, pending.Token);
            var image = await PosterLoader.DecodeAsync(bytes, BackdropDecodeWidth);
            if (!pending.IsCancellationRequested && ReferenceEquals(_backdropLoad, pending) && service.IsCurrentSubscription(Subscription)) Backdrop = image;
        }
        catch (Exception) { /* 底图不可用时不画那一层。 */ }
        finally { if (ReferenceEquals(_backdropLoad, pending)) _backdropLoad = null; }
    }

    internal void CancelImageLoads()
    {
        _imageLoad?.Cancel(); _imageLoad = null;
        _backdropLoad?.Cancel(); _backdropLoad = null;
        _avatarLoad?.Cancel(); _avatarLoad = null;
    }

    public void Release()
    {
        CancelImageLoads();
        Poster = null; Backdrop = null; SubscriberAvatar = null;
    }
}

public sealed partial class MoviePilotSubscriptionsViewModel : PageViewModel
{
    private MoviePilotService? _service;
    private CancellationTokenSource? _lifetime;
    private string _connection = "";
    private Func<string, CancellationToken, Task<byte[]>>? _fetchImage;
    private bool _detail;
    private Func<MoviePilotSubscriptionCard, bool>? _ownsSearchCard;
    private Func<int?, Task>? _refreshSearchSubscriptions;
    private bool Live => _lifetime is { IsCancellationRequested: false } && _service?.IsCurrentConnection(_connection) == true;
    private IReadOnlyList<MoviePilotSubscriptionEpisodeRow> _episodes = [];
    private EmbySessionScope? _playbackScope;
    private Func<MoviePilotPlaybackTarget, Task>? _play;
    private Action<string>? _search;
    private string? _pageCategory;

    public ObservableCollection<MoviePilotSubscriptionCard> Movies { get; } = [];
    public ObservableCollection<MoviePilotSubscriptionCard> Series { get; } = [];
    public ObservableCollection<MoviePilotSubscriptionEpisodeRow> Episodes { get; } = [];

    public string MoviesNote => Movies.Count == 0 ? UiText.Translate("暂无电影订阅") : UiText.Format("{0} 部电影", Movies.Count);
    public string SeriesNote => Series.Count == 0 ? UiText.Translate("暂无电视剧订阅") : UiText.Format("{0} 条订阅", Series.Count);

    /// <summary>连接可用且已有内容时显示；业务提示只在服务可连接时保留，断线不撑起空板块。</summary>
    public Visibility Visible => Show(_service?.Available == true && (Movies.Count > 0 || Series.Count > 0 || NoticeOpen));
    public Visibility MoviesVisibility => Show(Movies.Count > 0);
    public Visibility SeriesVisibility => Show(Series.Count > 0);

    /// <summary>
    /// 整排收起时屏上那两档（2026-10-20）：读取中的转圈，或者「暂无…」那句话，**两者互斥**。
    /// <para>
    /// 从前只有空态这一档：点开侧栏那两条订阅入口时列表还在路上，整排已经收着，于是页面先写一句
    /// 「暂无电影订阅。」，几秒后卡片冒出来把它顶掉 —— 对着用户先说了一句假话。现在读取途中换成转圈，
    /// 空态只留给「读完了，确实一条也没有」。
    /// </para>
    /// <para>
    /// 整页只判断宿主所选分类，主页则沿用 <see cref="Visible"/> 的任一分类语义；所选排立起来时既不是转圈也不是空态（那时读取进度由那两排
    /// 自己头顶那颗细进度条交代，见 MoviePilotSubscriptionsView）。<see cref="PageViewModel.Busy"/> 由
    /// <c>BeginLoad</c> 在每趟读取开头立起、<c>EndLoad</c> 收尾放下，所以转圈只会在真的等服务器时出现。
    /// </para>
    /// </summary>
    // A standalone category page owns only its selected row; the shared home Visible rule still
    // means either category has content. Keep existing notice/error presentation as a visible row.
    private bool HasPageContent => _pageCategory switch
    {
        HomeLayout.MoviePilotMovies => _service?.Available == true && (Movies.Count > 0 || NoticeOpen),
        HomeLayout.MoviePilotSeries => _service?.Available == true && (Series.Count > 0 || NoticeOpen),
        _ => Visible == Visibility.Visible
    };

    internal void UsePageCategory(string key)
    {
        _pageCategory = key is HomeLayout.MoviePilotMovies or HomeLayout.MoviePilotSeries ? key : null;
        // 三个列表目的地（电影／电视剧分类页与汇总库）都立轮询；汇总库键见 MoviePilotSubscriptionsRequest.LibraryKey。
        // 主页那两排从不进这个方法，_wallPage 保持 false。
        _wallPage = _pageCategory is not null || key == "mp-subscriptions";
        RaisePageState();
    }

    public bool Loading => Busy && !HasPageContent;
    public Visibility LoadingVisibility => Show(Loading);
    public Visibility EmptyStateVisibility => Show(!Busy && !HasPageContent && !(_wallPage && _wallListFailed));

    /// <summary>
    /// 上面那三样的通知名单。它们同时挂在 <see cref="Busy"/>（读取开始与结束）和 <see cref="Visible"/>
    /// （卡片增减、提示条开关）两条路上，两处各喊一次，漏一处就是「状态变了、屏上还是老样子」。
    /// </summary>
    private void RaisePageState()
    {
        AnnounceLayout(nameof(Loading), nameof(LoadingVisibility), nameof(EmptyStateVisibility));
        if (_wallPage) AnnounceLayout(nameof(WallListErrorVisibility), nameof(WallEmptyVisibility));
    }

    public double RowHeight => CardSize.HeightFor(CardSize.PosterWidth, false) + CardSize.Chrome;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanWriteSelected))]
    public partial MoviePilotSubscriptionCard? Selected { get; set; }
    public string DetailTitle => Selected?.Title ?? UiText.Translate("订阅媒体详情");
    public string DetailStatus => Deleted ? UiText.Translate("已取消订阅") : UiText.Translate(Selected?.Status ?? "");
    public string DetailSeason => !Deleted && Selected?.Subscription is { IsSeries: true, Media.Season: { } season }
        ? UiText.Format("第 {0} 季", season) : "";

    // 下载进度取订阅快照。入库的三项只从该次完整文件响应生成，切换逐集筛选或图片到达都不重算。
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailMetricsVisibility))]
    public partial IReadOnlyList<MoviePilotSubscriptionFact> DetailMetrics { get; private set; } = [];
    public Visibility DetailMetricsVisibility => Show(DetailMetrics.Count != 0);

    private void UpdateDetailMetrics()
    {
        if (Deleted || Selected?.Subscription is not { IsSeries: true } subscription)
        {
            DetailMetrics = [];
            return;
        }
        var metrics = new List<MoviePilotSubscriptionFact>(4);
        if (subscription.DownloadedEpisodes is { } downloaded)
            metrics.Add(new(UiText.Translate("订阅进度"), $"{downloaded} / {subscription.TotalEpisodes}"));
        if (FileCounts.Total > 0)
        {
            metrics.Add(new(UiText.Translate("已入库"), FileCounts.InLibrary.ToString()));
            metrics.Add(new(UiText.Translate("待入库"), FileCounts.Pending.ToString()));
            metrics.Add(new(UiText.Translate("缺集"), FileCounts.Missing.ToString()));
        }
        DetailMetrics = metrics;
    }

    public string DetailMeta => Selected?.Meta ?? "";
    public string DetailOverview => Selected?.Overview ?? "";
    public BitmapImage? DetailPoster => Selected?.Poster;
    public BitmapImage? DetailBackdrop => Selected?.Backdrop;
    public Visibility DetailPosterEmptyVisibility => Show(Selected?.Poster is null);
    public Visibility DetailBackdropVisibility => Show(Selected?.Backdrop is not null);
    public IReadOnlyList<MoviePilotSubscriptionFact> DetailInfoFacts => Selected?.InfoFacts ?? [];

    private string _lastLibraryBadge = "";

    /// <summary>
    /// 资料卡下半段的订阅摘要（2026-11-17 用户令「给订阅详情页的卡片添加更多信息」）：投影在 Core 的
    /// <see cref="MoviePilotSubscriptionFacts.Summary"/>，只取状态、季数、进度、入库与上次更新这几行。
    /// 纯媒体详情（没有订阅）时为空，卡片那一段整块收起。
    /// </summary>
    public IReadOnlyList<MoviePilotSubscriptionFact> DetailSummaryFacts =>
        MoviePilotSubscriptionFacts.Summary(Selected?.Subscription, SubscribedSeasons, Deleted ? _lastLibraryBadge : LibraryBadge, Deleted)
            .Select(fact => fact with
            {
                Label = UiText.Translate(fact.Label),
                // 入库徽标已经本地化，时间解析失败时保留服务器原文。
                Value = fact.Label switch
                {
                    "订阅状态" => DetailStatus,
                    "订阅季数" => SubscribedSeasons == 1 ? UiText.Translate("1 季") : UiText.Format("{0} 季", SubscribedSeasons),
                    "订阅进度" => Selected?.ProgressCount ?? "",
                    _ => fact.Value
                }
            }).ToArray();
    public Visibility DetailSummaryVisibility => Show(DetailSummaryFacts.Count > 0);

    /// <summary>这部作品在服务器上已订阅的季数（由页面从媒体视图模型同步过来），只用来写「订阅季数」一行。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailSummaryFacts), nameof(DetailSummaryVisibility))]
    public partial int SubscribedSeasons { get; set; }

    public string DetailRatingText => Selected?.RatingText ?? "";
    public IReadOnlyList<string> DetailStars => Selected?.Stars ?? [];
    public bool DetailPaused => Selected?.Subscription.Paused == true;
    public string DetailPauseLabel => DetailPaused ? UiText.Translate("恢复订阅") : UiText.Translate("暂停订阅");

    // 以完整统计驱动数字和徽标。徽标相同时，待入库和缺集的分布仍可能不同。
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LibraryBadge), nameof(LibraryBadgeVisibility), nameof(EmptyLibraryVisibility),
        nameof(DetailSummaryFacts), nameof(DetailSummaryVisibility), nameof(FileRemainder))]
    private partial MoviePilotSubscriptionFileCounts FileCounts { get; set; }
    partial void OnFileCountsChanged(MoviePilotSubscriptionFileCounts value) => UpdateDetailMetrics();
    public string LibraryBadge => UiText.Translate(FileCounts.Badge(Selected?.Subscription.IsSeries == true));
    public Visibility LibraryBadgeVisibility => Show(FileCounts.InLibrary > 0);
    public Visibility EmptyLibraryVisibility => Show(FileCounts is { Total: > 0, InLibrary: 0 });

    partial void OnSelectedChanged(MoviePilotSubscriptionCard? oldValue, MoviePilotSubscriptionCard? newValue)
    {
        if (oldValue is not null) oldValue.PropertyChanged -= SelectedChanged;
        if (newValue is not null) newValue.PropertyChanged += SelectedChanged;
        SelectedChanged(null, null);
    }
    private void SelectedChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs? args)
    {
        if (string.IsNullOrEmpty(args?.PropertyName)) UpdateDetailMetrics();
        AnnounceLayout(nameof(DetailTitle), nameof(DetailStatus), nameof(DetailSeason), nameof(DetailMeta), nameof(DetailOverview),
            nameof(DetailPoster), nameof(DetailBackdrop), nameof(DetailPosterEmptyVisibility), nameof(DetailBackdropVisibility),
            nameof(DetailInfoFacts), nameof(DetailSummaryFacts), nameof(DetailSummaryVisibility),
            nameof(DetailRatingText), nameof(DetailStars), nameof(DetailPaused), nameof(DetailPauseLabel));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanManage), nameof(CanWriteSelected))]
    public partial bool Working { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanManage), nameof(CanWriteSelected), nameof(DetailStatus),
        nameof(DetailSummaryFacts), nameof(DetailSummaryVisibility), nameof(DetailSeason), nameof(PlaybackHint))]
    public partial bool Deleted { get; set; }
    [ObservableProperty]
    public partial string FileSummary { get; set; } = UiText.Translate("正在读取文件统计…");
    internal bool HasFileRange => !Deleted && Selected?.Subscription.IsSeries == true && FileCounts.Total > 0;
    public string FileRemainder => HasFileRange
        ? UiText.Format("未入库 {0}", FileCounts.NotInLibrary) : "";
    // 绑定到本次登录身份。临时撤下回调可恢复，同名账号重新登录也要重新匹配。
    private object? _playbackOwner;
    private string _matchStatus = "";
    private bool HasPlaybackScope => _playbackScope?.IsCurrent == true && _play is not null;
    private bool SamePlaybackOwner => HasPlaybackScope && ReferenceEquals(_playbackOwner, _playbackScope!.UserStateOwner);
    public string PlaybackStatus => Deleted || FileCounts.InLibrary == 0 ? ""
        : !HasPlaybackScope ? UiText.Translate("请连接对应的 Emby 或 Jellyfin 媒体库。")
        : !SamePlaybackOwner ? UiText.Translate("请刷新以匹配当前账号的可播放内容。") : _matchStatus;
    public string PlaybackHint => FirstTarget is not null || Deleted ? "" : FileCounts.Total == 0 ? _matchStatus : PlaybackStatus;
    [ObservableProperty]
    public partial int FilterIndex { get; set; }
    public string FilterNotice => _episodes.Count > 0 && Episodes.Count == 0 ? UiText.Translate(FilterIndex switch
    {
        1 => "当前范围内暂无已入库的集。",
        3 => "当前范围内没有待入库的集。",
        4 => "当前范围内没有缺集。",
        _ => "当前范围内没有缺集或未入库的集。"
    }) : "";
    public MoviePilotSubscriptionIdentity? SelectedIdentity => Selected is { } selected
        ? MoviePilotSubscriptionIdentity.Of(selected.Subscription) : null;

    public bool CanManage => Live && _service?.Available == true && !Working && !Busy && !Deleted;
    public bool CanWriteSelected => CanManage && Selected is { } selected && !NeedsReview(selected);
    partial void OnFilterIndexChanged(int value) => ApplyFilter();
    private void RaisePermissions() => AnnounceLayout(nameof(CanManage), nameof(CanWriteSelected));

    protected override void BusyChanged()
    {
        RaisePermissions();
        RaisePageState();
        RefreshCommands();
    }
    partial void OnWorkingChanged(bool value) => RefreshCommands();
    partial void OnDeletedChanged(bool value)
    {
        // 取消只撤下逐集入口。资料区仍保留原订阅最后一次读到的入库情况和更新时间。
        _lastLibraryBadge = value ? LibraryBadge : "";
        if (value) ClearFileResults("这条订阅已取消，已入库文件保留。");
        UpdateDetailMetrics();
        RefreshCommands();
    }

    private void ClearFileResults(string summary)
    {
        foreach (var row in _episodes) row.Retire();
        _episodes = [];
        Episodes.Clear();
        _playbackOwner = null;
        _matchStatus = "";
        FileCounts = default;
        FileSummary = UiText.Translate(summary);
        OnPropertyChanged(nameof(FilterNotice));
    }

    /// <summary>忙碌、忙碌解除、订阅被取消之后，同步刷新集列表与页首的播放命令。</summary>
    private void RefreshCommands()
    {
        foreach (var row in _episodes) row.Refresh();
        OnPropertyChanged(nameof(PlayFirstVisibility));
        OnPropertyChanged(nameof(PlayFirstLabel));
        OnPropertyChanged(nameof(PlayFirstCompactLabel));
        OnPropertyChanged(nameof(PlayFirstName));
        OnPropertyChanged(nameof(PlaybackStatus));
        OnPropertyChanged(nameof(PlaybackHint));
        PlayFirstCommand.NotifyCanExecuteChanged();
    }

    private MoviePilotSubscriptionEpisodeRow? FirstTarget => _episodes.FirstOrDefault(row => row.HasPlayableTarget);
    public Visibility PlayFirstVisibility => Show(FirstTarget is not null);
    public string PlayFirstLabel => FirstTarget is { } row
        ? Selected?.Subscription.IsSeries == true && row.Episode.Number > 0
            ? UiText.Format(row.Target?.Item.HasResumePosition == true ? "继续第 {0} 集" : "播放第 {0} 集", row.Episode.Number)
            : row.PlayLabel
        : "";
    public string PlayFirstCompactLabel => FirstTarget is { Episode.Number: > 0 } row && Selected?.Subscription.IsSeries == true
        ? $"E{row.Episode.Number}" : "";
    public string PlayFirstName => FirstTarget is { } row && !string.IsNullOrWhiteSpace(row.Title)
        ? $"{PlayFirstLabel} · {row.Title}" : PlayFirstLabel;
    private bool CanPlayFirst => _episodes.Any(row => row.CanPlay);
    [RelayCommand(CanExecute = nameof(CanPlayFirst))]
    private Task PlayFirstAsync() => _episodes.FirstOrDefault(row => row.CanPlay) is { } row ? PlayEpisodeAsync(row) : Task.CompletedTask;

    public MoviePilotSubscriptionsViewModel() =>
        // Visible 也看 NoticeOpen（见它的说明），而那条属性住在基类上 —— 生成器的 On…Changed 只长在声明它的
        // 那个类里，这里够不着，就听 PropertyChanged 这一路。提示条一开一关，整块板块跟着立起来或塌下去，
        // 跟它同一判据的转圈／空态两档也一起重算（见 RaisePageState）。
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(NoticeOpen))
            {
                OnPropertyChanged(nameof(Visible));
                RaisePageState();
            }
            // EndLoad 在 Busy 之后才置 IsReady，空墙要等两项都落定。
            else if (_wallPage && args.PropertyName == nameof(IsReady)) OnPropertyChanged(nameof(WallEmptyVisibility));
        };

    internal void AttachPlayback(EmbySessionScope? scope, Func<MoviePilotPlaybackTarget, Task>? play)
    { _playbackScope = scope; _play = play; RefreshCommands(); }

    /// <summary>
    /// 「搜索这一集的资源」的出口。外壳递进来（跳到搜索页的 MoviePilot 资源来源是外壳的事，同「搜索其他版本」），
    /// 页面只负责按订阅快照算出关键词。
    /// </summary>
    internal void AttachSearch(Action<string>? search) => _search = search;

    internal void Attach(MoviePilotService service, MoviePilotSubscription? selected = null)
    {
        Cancel();
        _service = service;
        _fetchImage = service.CaptureImageFetcher();
        _detail = selected is not null;
        _lifetime = new CancellationTokenSource();
        Deleted = false;
        Selected = selected is null ? null : new(selected);
        Selected?.BindImages(_fetchImage);
        try { _connection = selected?.ConnectionStamp ?? service.ConnectionStamp; }
        catch (MoviePilotException error) { Report(UiText.Translate("MoviePilot 未连接"), error); }

        // 进这一页/返回主页时先把上一批卡片收干净，整块板块跟着塌下来；真的取到订阅时再由 NotifyRows 立起来。
        // 不能在这里凭 Enabled 就把整块摆上屏 —— 那正是「先看到两块空牌子」的那一帧（见 Visible）。
        ClearCards();
    }

    internal void AttachForSearch(MoviePilotService service, Func<MoviePilotSubscriptionCard, bool> ownsCard,
        Func<int?, Task> refreshSubscriptions)
    {
        Attach(service);
        _ownsSearchCard = ownsCard;
        _refreshSearchSubscriptions = refreshSubscriptions;
    }

    public override async Task ReloadAsync()
    {
        if (Working || _service is null || _lifetime is not { IsCancellationRequested: false }) return;
        if (!_service.Enabled) { ClearCards(); OnPropertyChanged(nameof(CanManage)); return; }
        var token = BeginLoad();
        var readingFiles = false;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        try
        {
            var fetchImage = _service.CaptureImageFetcher();
            if (!Live)
            {
                ClearCards();
                if (_detail) throw new MoviePilotException("MoviePilot 连接已改变，请返回主页重新打开订阅");
                _connection = _service.ConnectionStamp;
                _fetchImage = _service.CaptureImageFetcher();
            }
            if (_detail && Selected is { } selected)
            {
                // 首次读取订阅本身也可能失败；先撤销上一轮入库/播放结论，不能在失败后恢复旧目标。
                ClearFileResults("正在读取文件统计…");
                RefreshCommands();
                var current = await _service.SubscriptionAsync(selected.Subscription, pending.Token);
                if (!IsCurrent(token) || !Live) return;
                _fetchImage = fetchImage;
                if (!selected.UsesImages(fetchImage))
                {
                    selected.Release();
                    selected = new MoviePilotSubscriptionCard(current);
                    selected.BindImages(fetchImage);
                    Selected = selected;
                }
                var previousIdentity = MoviePilotSubscriptionIdentity.Of(selected.Subscription);
                selected.Update(current);
                if (previousIdentity != MoviePilotSubscriptionIdentity.Of(current))
                    OnPropertyChanged(nameof(SelectedIdentity));
                _ = selected.LoadPosterAsync(_service);
                _ = selected.LoadBackdropAsync(_service);
                readingFiles = true;
                var files = await _service.SubscriptionFilesAsync(current, pending.Token);
                readingFiles = false;
                if (!IsCurrent(token) || !Live) return;
                var airDates = await AirDatesAsync(current, pending.Token);
                if (!IsCurrent(token) || !Live) return;
                _episodes = files.Episodes.Select(episode => new MoviePilotSubscriptionEpisodeRow(
                    episode with { AirDate = airDates.TryGetValue(episode.Number, out var aired) ? aired : null },
                    () => Live && _service.Available && !Deleted && SamePlaybackOwner,
                    () => CanManage, PlayEpisodeAsync,
                    () => CanManage && _search is not null, SearchEpisode)).ToArray();
                foreach (var row in _episodes) row.BindImages(_fetchImage!);
                FileCounts = files.GetCounts();
                // 电影没有季标题承载空统计。只有成功读取且缺少零号记录时才给出未知提示。
                if (!current.IsSeries && FileCounts.Total == 0) _matchStatus = UiText.Translate("入库状态未知");
                FileSummary = FileCounts.Total == 0 ? (current.IsSeries ? UiText.Translate(FileCounts.Summary) : _matchStatus)
                    : current.IsSeries ? UiText.Format("已入库 {0} / {1}", FileCounts.InLibrary, FileCounts.Total)
                    : UiText.Translate(FileCounts.InLibrary > 0 ? "电影已入库" : "电影尚未入库");
                ApplyFilter();
                await LoadPlaybackAsync(current, files, token, pending.Token);
            }
            else
            {
                // 分类页每个连接读一次自定义顺序与排序偏好；汇总库不立墙，跳过这一步。
                if (_pageCategory is not null && _wallOrderConnection != _connection)
                {
                    await LoadWallOrderAsync(pending.Token);
                    if (!IsCurrent(token) || !Live) return;
                    _wallOrderConnection = _connection;
                }
                _wallListRequestedAt = DateTimeOffset.Now;
                var items = await _service.SubscriptionsAsync(pending.Token);
                if (!IsCurrent(token) || !Live) return;
                _fetchImage = fetchImage;
                _wallListFailed = false;
                Apply(Movies, items.Where(item => !item.IsSeries).ToArray());
                Apply(Series, items.Where(item => item.IsSeries).ToArray());
                NotifyRows();
                // 列表页首屏即取一次批次，让横幅尽快立起来；后续由视图的轮询节拍接管。
                if (_wallPage) _ = ReadWallBatchesAsync();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (IsCurrent(token))
            {
                if (_detail) ClearFileResults("文件统计未读取成功，不能据此判断是否入库");
                else _wallListFailed = true;
                if (readingFiles && Live && !Deleted)
                    Notify(UiText.Translate("文件统计读取失败"), Failure.Describe(error), InfoBarSeverity.Error, UiText.Translate("重试"));
                else Report(UiText.Translate("读取 MoviePilot 订阅失败"), error);
            }
        }
        finally { EndLoad(token); OnPropertyChanged(nameof(CanManage)); }
    }

    internal void RefreshAvailability()
    {
        if (_service?.Available != true)
        {
            base.Cancel();
            ClearNotice();
            ClearCards();
        }
        OnPropertyChanged(nameof(Visible));
        RaisePermissions();
        RefreshCommands();
    }

    internal async Task RefreshAfterMediaChangesAsync()
    {
        if (Working || !Live || _service is null || _lifetime is null || Selected is not { } selected) return;
        var load = BeginLoad();
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(load, _lifetime.Token);
        try
        {
            var subscriptions = await _service.SubscriptionsAsync(pending.Token);
            if (!Live || !IsCurrent(load) || !ReferenceEquals(Selected, selected)) return;
            var current = MoviePilotMediaSubscriptions.ResolveAfterRefresh(selected.Subscription, subscriptions);
            Deleted = current is null;
            if (current is not null) selected.Update(current);
        }
        catch (OperationCanceledException) { return; }
        finally { EndLoad(load); }
        if (Live && IsCurrent(load) && !Deleted) await ReloadAsync();
    }

    private void Apply(ObservableCollection<MoviePilotSubscriptionCard> cards, IReadOnlyList<MoviePilotSubscription> items)
    {
        foreach (var old in cards.Where(card => items.All(item => item.Id != card.Subscription.Id)).ToArray())
        { old.Release(); cards.Remove(old); }
        for (var index = 0; index < items.Count; index++)
        {
            var existing = cards.FirstOrDefault(card => card.Subscription.Id == items[index].Id);
            if (existing is not null && !existing.UsesImages(_fetchImage!))
            {
                existing.Release();
                cards.Remove(existing);
                existing = null;
            }
            if (existing is null)
            {
                var card = new MoviePilotSubscriptionCard(items[index]);
                card.BindImages(_fetchImage!);
                cards.Insert(index, card);
            }
            else { existing.Update(items[index]); if (cards.IndexOf(existing) != index) cards.Move(cards.IndexOf(existing), index); }
        }
    }

    public bool Owns(MoviePilotSubscriptionCard card) => Live && (_ownsSearchCard?.Invoke(card)
        ?? (_detail ? ReferenceEquals(Selected, card) : Movies.Contains(card) || Series.Contains(card)));
    public bool NeedsReview(MoviePilotSubscriptionCard card) => _service?.SubscriptionNeedsReview(card.Subscription) == true;
    public Task LoadPosterAsync(MoviePilotSubscriptionCard card) => Owns(card) && _service is { } service
        ? Task.WhenAll(card.LoadPosterAsync(service), card.LoadSubscriberAvatarAsync(service)) : Task.CompletedTask;

    /// <summary>
    /// 悬停预览要的横版背景。只给当前属主、当前连接仍在的卡片读；读不到就留着手上的海报，
    /// 面板本身不因为这张图失败而收起。
    /// </summary>
    public Task LoadPreviewBackdropAsync(MoviePilotSubscriptionCard card) => Owns(card) && _service is { } service
        ? card.LoadBackdropAsync(service) : Task.CompletedTask;
    public Task LoadEpisodeArtworkAsync(MoviePilotSubscriptionEpisodeRow row) => Live && _episodes.Contains(row)
        && _service is { } service && _lifetime is { } lifetime ? row.LoadArtworkAsync(service, lifetime.Token) : Task.CompletedTask;

    internal async Task ReviewAsync(MoviePilotSubscriptionCard card)
    {
        if (!CanManage || !Owns(card) || _service is null || _lifetime is null) return;
        var token = _lifetime.Token;
        Working = true;
        try
        {
            if (await ConfirmAsync(UiText.Translate("核对订阅操作"), card.Identity + "\n\n上次操作的结果不明确。请先核对 MoviePilot 中的订阅状态和下载任务，确认不会重复执行后再继续。", UiText.Translate("已核对，允许继续"))
                && !token.IsCancellationRequested && Owns(card))
            {
                _service.ConfirmSubscriptionReviewed(card.Subscription);
                ClearNotice();
            }
        }
        finally { if (!token.IsCancellationRequested) Working = false; }
    }

    public async Task<bool> ManageAsync(MoviePilotSubscriptionCard card, MoviePilotSubscriptionAction action)
    {
        if (!CanManage || !Owns(card) || _service is null || _lifetime is null) return false;
        var subscription = card.Subscription;
        var token = _lifetime.Token;
        var verb = action switch
        {
            MoviePilotSubscriptionAction.Pause => UiText.Translate("暂停订阅"),
            MoviePilotSubscriptionAction.Resume => UiText.Translate("恢复订阅"),
            MoviePilotSubscriptionAction.Search => UiText.Translate("搜索订阅"),
            MoviePilotSubscriptionAction.Reset => UiText.Translate("重置订阅"),
            _ => UiText.Translate("取消订阅")
        };
        var note = action switch
        {
            MoviePilotSubscriptionAction.Delete => UiText.Translate("将取消这条 MoviePilot 订阅，已入库文件保留。"),
            MoviePilotSubscriptionAction.Reset => UiText.Translate("将重置订阅进度并重新处理，可能触发下载。"),
            MoviePilotSubscriptionAction.Search => UiText.Translate("将立即搜索这条订阅，并可能自动加入下载。"),
            MoviePilotSubscriptionAction.Resume => UiText.Translate("恢复后 MoviePilot 将继续处理这条订阅。"),
            _ => UiText.Translate("暂停后 MoviePilot 将停止处理这条订阅。")
        };
        Working = true;
        var changed = false;
        try
        {
            if (!await ConfirmAsync(verb, subscription.Media.Confirmation + "\n\n" + note, verb)) return false;
            if (token.IsCancellationRequested || !Owns(card)) return false;
            await _service.ManageSubscriptionAsync(subscription, action, token);
            if (token.IsCancellationRequested || !Live || (_ownsSearchCard is null && !Owns(card))) return false;
            changed = true;
            if (action == MoviePilotSubscriptionAction.Delete) RemoveManagedCard(card);
            Notify(verb, action == MoviePilotSubscriptionAction.Search ? UiText.Translate("搜索请求已提交，可稍后刷新查看进度。") : UiText.Translate("MoviePilot 已确认操作成功。"), InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!token.IsCancellationRequested && Live) Report(verb, error); }
        finally { if (!token.IsCancellationRequested) Working = false; }
        if (changed && !token.IsCancellationRequested && action != MoviePilotSubscriptionAction.Search)
            await RefreshAfterManagementAsync(action == MoviePilotSubscriptionAction.Delete ? subscription.Id : null);
        NotifyRows();
        return changed;
    }

    internal async Task EditAsync(MoviePilotSubscriptionCard card, Func<MoviePilotSubscription, Task<MoviePilotSubscriptionEdit?>> edit)
    {
        if (!CanManage || !Owns(card) || _service is null || _lifetime is null) return;
        var token = _lifetime.Token;
        Working = true;
        var changed = false;
        try
        {
            var original = await _service.SubscriptionAsync(card.Subscription, token);
            if (token.IsCancellationRequested || !Owns(card)) return;
            var draft = await edit(original);
            if (draft is null || token.IsCancellationRequested || !Owns(card)) return;
            await _service.UpdateSubscriptionAsync(original, draft, token);
            changed = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!token.IsCancellationRequested && Live) Report(UiText.Translate("保存订阅失败"), error); }
        finally { if (!token.IsCancellationRequested) Working = false; }
        if (changed && !token.IsCancellationRequested) await RefreshAfterManagementAsync();
    }

    /// <summary>真实编辑窗口在提交完成后才关闭；错误交回窗口，输入草稿与重试入口保持可见。</summary>
    internal async Task EditAsync(MoviePilotSubscriptionCard card,
        Func<MoviePilotSubscription, Func<MoviePilotSubscriptionEdit, Task>, Func<Task>, Task> show)
    {
        if (!CanManage || !Owns(card) || _service is null || _lifetime is null) return;
        var token = _lifetime.Token;
        Working = true;
        var changed = false;
        int? removedId = null;
        try
        {
            var original = await _service.SubscriptionAsync(card.Subscription, token);
            if (token.IsCancellationRequested || !Owns(card)) return;
            await show(original, Save, Remove);

            async Task Save(MoviePilotSubscriptionEdit draft)
            {
                RequireCurrent();
                await _service.UpdateSubscriptionAsync(original, draft, token);
                changed = true;
                RequireCurrent();
            }
            async Task Remove()
            {
                RequireCurrent();
                // 编辑器内的具名确认区域已获得确认，不叠开第二个 ContentDialog。
                await _service.ManageSubscriptionAsync(original, MoviePilotSubscriptionAction.Delete, token);
                changed = true;
                removedId = original.Id;
                RequireCurrent();
                RemoveManagedCard(card);
                Notify(UiText.Translate("取消订阅"), UiText.Translate("MoviePilot 已确认操作成功，已入库文件保留。"), InfoBarSeverity.Success);
            }
            void RequireCurrent()
            {
                token.ThrowIfCancellationRequested();
                if (!Owns(card) || !_service.Available || !_service.IsCurrentConnection(original.ConnectionStamp))
                    throw new MoviePilotOperationBlockedException("订阅或连接已改变，请关闭后重新打开");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!token.IsCancellationRequested && Live) Report(UiText.Translate("读取订阅失败"), error); }
        finally { if (!token.IsCancellationRequested) Working = false; }
        if (changed && !token.IsCancellationRequested) await RefreshAfterManagementAsync(removedId);
        NotifyRows();
    }

    private void RemoveManagedCard(MoviePilotSubscriptionCard card)
    {
        if (_ownsSearchCard is not null) return;
        if (_detail) Deleted = true;
        else
        {
            card.Release();
            Movies.Remove(card);
            Series.Remove(card);
        }
    }

    private async Task RefreshAfterManagementAsync(int? removedId = null)
    {
        if (!Live || Deleted) return;
        if (_refreshSearchSubscriptions is not { } refresh)
        {
            await ReloadAsync();
            return;
        }
        var load = BeginLoad();
        try { await refresh(removedId); }
        finally { EndLoad(load); }
    }

    private void ApplyFilter()
    {
        Episodes.Clear();
        foreach (var row in _episodes.Where(row => FilterIndex switch
        {
            1 => row.InLibrary,
            2 => !row.InLibrary,
            3 => row.Pending,
            4 => row.Episode.FileState == MoviePilotFileState.Missing,
            _ => true
        })) Episodes.Add(row);
        OnPropertyChanged(nameof(FilterNotice));
    }

    private async Task LoadPlaybackAsync(MoviePilotSubscription subscription, MoviePilotSubscriptionFiles files,
        CancellationToken load, CancellationToken cancellationToken)
    {
        if (FileCounts.InLibrary == 0) return;
        if (_playbackScope is not { IsCurrent: true } scope || _play is null) return;
        _playbackOwner = scope.UserStateOwner;
        _matchStatus = UiText.Translate("正在匹配可播放内容…");
        AnnounceLayout(nameof(PlaybackStatus), nameof(PlaybackHint));
        try
        {
            var readRevision = scope.UserStateRevision;
            var permissionRevision = scope.PermissionRevision;
            var targets = await scope.ExecuteAsync((client, token) => MoviePilotLibraryPlayback.FindAsync(client, subscription, files, token), cancellationToken);
            if (!IsCurrent(load) || !Live || !scope.IsCurrent) return;
            // ExecuteAsync 不会展开按集号索引的结果。送播经过异步停歌，不能让播放器再猜默认账号。
            // 同一原始季的多个目标共用队列，按读取时的版本绑定一次。
            var bound = new HashSet<IReadOnlyList<EmbyItem>>(ReferenceEqualityComparer.Instance);
            foreach (var target in targets.Values)
            {
                scope.Bind(target.Item, readRevision, permissionRevision);
                if (target.Parent is { } parent) scope.Bind(parent, readRevision, permissionRevision);
                if (bound.Add(target.Episodes)) scope.Bind(target.Episodes, readRevision, permissionRevision);
            }
            _matchStatus = targets.Count == 0 ? UiText.Translate("当前账号未匹配到可播放的内容。")
                : subscription.IsSeries ? UiText.Format("本季已入库 {0} 集，当前账号可播 {1} 集", FileCounts.InLibrary, targets.Count) : "";
            foreach (var row in _episodes) row.SetTarget(targets.GetValueOrDefault(row.Episode.Number));
            RefreshCommands();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || !scope.IsCurrent) { }
        catch (Exception)
        {
            if (!IsCurrent(load) || !Live) return;
            _matchStatus = UiText.Translate("播放条目匹配失败，请刷新重试；文件统计仍保留。");
            AnnounceLayout(nameof(PlaybackStatus), nameof(PlaybackHint));
        }
    }

    /// <summary>
    /// 每集的播出日期是**附加读取**（见 <see cref="MoviePilotService.SubscriptionAirDatesAsync"/>）：只有 TMDB 来源的
    /// 电视剧才真发一趟。取不到就当没有日期 —— 不因为它把整页的入库统计和播放匹配一起拖红。
    /// </summary>
    private async Task<IReadOnlyDictionary<int, DateTimeOffset>> AirDatesAsync(
        MoviePilotSubscription subscription, CancellationToken cancellationToken)
    {
        if (_service is null) return new Dictionary<int, DateTimeOffset>();
        try { return await _service.SubscriptionAirDatesAsync(subscription, cancellationToken).ConfigureAwait(true); }
        // 连接改变时服务会以取消的形式拒绝旧请求，这一条要往外抛（同页其它读取），不能吞成「没有日期」。
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            Log.Info("moviepilot", $"读取订阅播出日期失败：{error.Message}");
            return new Dictionary<int, DateTimeOffset>();
        }
    }

    /// <summary>某一集的「搜索资源」：用订阅快照里的剧名与季集号拼词，交给外壳跳到搜索页的 MoviePilot 资源来源。</summary>
    private void SearchEpisode(MoviePilotSubscriptionEpisodeRow row)
    {
        if (_search is null || Selected is not { } card || !_episodes.Contains(row)) return;
        _search(MoviePilotVersionQuery.Keyword(card.Subscription.Media.Title, card.Subscription.Media.Season, row.Episode.Number));
    }

    private async Task PlayEpisodeAsync(MoviePilotSubscriptionEpisodeRow row)
    {
        if (!row.CanPlay || !_episodes.Contains(row) || row.Target is not { } target || _play is null || _lifetime is null) return;
        var token = _lifetime.Token;
        Working = true;
        try
        {
            if (!token.IsCancellationRequested && Live && _playbackScope?.IsCurrent == true) await _play(target);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!token.IsCancellationRequested && Live) Report(UiText.Translate("播放失败"), error); }
        finally { if (!token.IsCancellationRequested) Working = false; }
    }

    private void ClearCards()
    {
        foreach (var card in Movies.Concat(Series)) card.Release();
        Movies.Clear(); Series.Clear();
        Selected?.Release();
        NotifyRows();
    }

    private void NotifyRows()
    {
        // Visible 是 Movies/Series 的派生读数（见它的说明），卡片一增一减这里必须一起报 —— 漏掉它的症状是
        // 「数据回来了，板块却不出现」，比闪现更难查。
        OnPropertyChanged(nameof(Visible));
        OnPropertyChanged(nameof(MoviesNote)); OnPropertyChanged(nameof(SeriesNote));
        OnPropertyChanged(nameof(MoviesVisibility)); OnPropertyChanged(nameof(SeriesVisibility));
        RaisePageState();
        RebuildWall();
    }

    [RelayCommand]
    private Task RefreshAsync() => ReloadAsync();

    // 与普通媒体库离页一致：工作和权限立即失效，保留源集合与已解码封面，供平台捕获连接动画。
    // 下一次 Attach 仍走完整 Cancel，最终释放上一趟呈现。
    internal void CancelForNavigation()
    {
        CancelWork();
        foreach (var card in Movies.Concat(Series)) card.CancelImageLoads();
        Selected?.CancelImageLoads();
        foreach (var row in _episodes) row.Retire();
        _playbackOwner = null;
        Working = false;
        WallSearchBusy = false;
        WallRefreshBusy = false;
        WallMetadataBusy = false;
        base.Cancel();
        RefreshCommands();
        RaisePermissions();
    }

    private void CancelWork()
    {
        _lifetime?.Cancel(); _lifetime?.Dispose(); _lifetime = null;
        _ownsSearchCard = null;
        _refreshSearchSubscriptions = null;
        _playbackScope = null; _play = null;
        _search = null;
        _wallActive = false;
        _wallListPending = false;
        _wallListPendingSilent = true;
    }

    public override void Cancel()
    {
        CancelWork();
        ClearFileResults("正在读取文件统计…");
        Working = false;
        FilterIndex = 0;
        Selected?.Release();
        Selected = null;
        Deleted = false;
        RefreshCommands();

        // 离页/换连接时把上一次的报错一起收掉：那条提示条也在 Visible 的判据里（见它），留着就是「返回主页
        // 又弹出一块已经过时的空板块」。这一句放在 ClearCards 前面，收起卡片那一下按的是同一条新判据。
        ResetWall();
        ClearNotice();
        ClearCards();
        base.Cancel();
        RaisePermissions();
    }
}
