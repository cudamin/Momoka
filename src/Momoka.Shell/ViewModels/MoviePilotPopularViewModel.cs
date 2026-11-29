using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

/// <summary>
/// 热门订阅里的一张海报卡：包一条 <see cref="MoviePilotMedia"/>，只补 x:Bind 要的标题、评分和火热度。
/// <para>
/// 与搜索页的 <see cref="MoviePilotResult"/> 不同，这里没有订阅／资源键 —— 网页端热门卡也只负责打开媒体详情
/// （<c>SubscribePopularView.vue</c> 的 <c>goMediaDetail</c>），订阅在详情页里做。
/// </para>
/// </summary>
public sealed class MoviePilotPopularCard : ObservableObject
{
    private const int PosterDecodeWidth = 200;

    private bool _posterFailed;

    public MoviePilotPopularCard(MoviePilotMedia media)
    {
        Media = media;
        // 与搜索卡同一条边界：只认绝对 http(s)，相对路径或空值留空，卡片显示占位字形。
        if (Uri.TryCreate(media.PosterUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            Poster = new BitmapImage(uri) { DecodePixelWidth = PosterDecodeWidth };
            Poster.ImageFailed += OnPosterFailed;
        }
    }

    public MoviePilotMedia Media { get; }

    /// <summary>
    /// 这张卡画多宽。网页端热门卡最小 152；墙按页面可用宽度摊格子后会把这里改成格宽，
    /// 高度按 2:3 跟着长（模板绑 <see cref="CardHeight"/>）。封面解码始终 200 宽，宽出来的那点不会糊。
    /// </summary>
    private double _cardWidth = 152;
    public double CardWidth
    {
        get => _cardWidth;
        internal set
        {
            if (!double.IsFinite(value) || value <= 0 || Math.Abs(_cardWidth - value) < 0.5) return;
            _cardWidth = value;
            OnPropertyChanged(nameof(CardWidth));
            OnPropertyChanged(nameof(CardHeight));
        }
    }

    public double CardHeight => Math.Round(CardWidth * 1.5);

    public string Title => Media.Display;

    public string PosterTitle => Media.Title;

    public string RatingText => Media.Rating is > 0 and <= 10 and var rating
        ? rating.ToString("0.#", CultureInfo.InvariantCulture) : "";

    public Visibility RatingVisibility => RatingText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>网页端 <c>NumberFormatter(popularity)</c>；未知或 0 就不留一行空的。</summary>
    public string PopularityText => Media.Popularity is > 0 and var popularity
        ? popularity.ToString("N0", CultureInfo.CurrentCulture) : "";

    public Visibility PopularityVisibility => PopularityText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public BitmapImage? Poster { get; private set; }

    public Visibility PosterVisibility => Poster is null || _posterFailed ? Visibility.Collapsed : Visibility.Visible;

    public Visibility GlyphVisibility => Poster is null || _posterFailed ? Visibility.Visible : Visibility.Collapsed;

    private void OnPosterFailed(object sender, ExceptionRoutedEventArgs args)
    {
        if (!ReferenceEquals(sender, Poster)) return;
        _posterFailed = true;
        OnPropertyChanged(nameof(PosterVisibility));
        OnPropertyChanged(nameof(GlyphVisibility));
    }

    internal void Release()
    {
        if (Poster is { } poster) poster.ImageFailed -= OnPosterFailed;
        Poster = null;
        OnPropertyChanged(nameof(Poster));
        OnPropertyChanged(nameof(PosterVisibility));
        OnPropertyChanged(nameof(GlyphVisibility));
    }
}

/// <summary>
/// 订阅库第三个标签「热门订阅」。协议和分页照网页端 <c>SubscribePopularView.vue</c>（MoviePilot-Frontend
/// 1da0317）：默认按热度、全部风格、评分不限，每页 30 条，滚到底自动续页；服务器跨页回同一批媒体时按页签名
/// 收口，避免无限翻页。
/// <para>
/// 页面只在用户真正切到这个标签时才发第一页（<see cref="ActivateAsync"/>），离开标签就取消在途请求；
/// 每次重开标签都从第一页重来，不做跨标签的缓存 —— 热门是行情，网页端也是每次进入重拉。
/// </para>
/// </summary>
public sealed partial class MoviePilotPopularViewModel : ObservableObject
{
    private const int PageSize = 30;

    private readonly HashSet<string> _seenKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seenPages = new(StringComparer.Ordinal);
    private readonly HashSet<int> _loadingGenerations = [];

    private MoviePilotService? _service;
    private Action<MoviePilotMedia>? _open;
    private string _type = MoviePilotTransferRequest.TypeMovie;
    private CancellationTokenSource? _lifetime;
    private CancellationTokenSource? _query;
    private int _generation;
    private int _page = 1;
    private bool _active;
    private bool _released;

    public ObservableCollection<MoviePilotPopularCard> Items { get; } = [];

    /// <summary>当前媒体类型的风格表；切换电影／电视剧时整表换。</summary>
    public IReadOnlyList<MoviePilotPopularGenre> Genres { get; private set; } = MoviePilotPopularGenres.For(MoviePilotTransferRequest.TypeMovie);

    public string SortType { get; private set; } = MoviePilotPopularFilter.SortCount;
    public string GenreId { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MinRatingLabel))]
    public partial double MinRating { get; set; }

    public string MinRatingLabel => MinRating <= 0
        ? UiText.Translate("不限") : UiText.Format("≥ {0}", MinRating.ToString("0", CultureInfo.InvariantCulture));

    [ObservableProperty]
    public partial bool Loading { get; set; }

    [ObservableProperty]
    public partial bool LoadingMore { get; set; }

    [ObservableProperty]
    public partial bool HasMore { get; set; } = true;

    [ObservableProperty]
    public partial bool Loaded { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ErrorVisibility))]
    [NotifyPropertyChangedFor(nameof(EmptyVisibility))]
    [NotifyPropertyChangedFor(nameof(LoadMoreVisibility))]
    public partial string Error { get; set; } = "";

    public Visibility ErrorVisibility => Error.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility EmptyVisibility => Loaded && Error.Length == 0 && Items.Count == 0
        ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ListVisibility => Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility LoadingVisibility => Loading ? Visibility.Visible : Visibility.Collapsed;

    public Visibility LoadingMoreVisibility => LoadingMore ? Visibility.Visible : Visibility.Collapsed;

    public Visibility LoadMoreVisibility => Loaded && Error.Length == 0 && HasMore && !Loading && !LoadingMore
        ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>网页端无数据时的说明。</summary>
    public string EmptyText => UiText.Translate("未获取到热门订阅数据，未开启数据分享或服务器无法连接。");

    /// <summary>宿主把连接、媒体类型与「打开媒体详情」的回调交进来；每次进入订阅库页重建一次。</summary>
    internal void Prepare(MoviePilotService service, string type, Action<MoviePilotMedia>? open)
    {
        Release();
        _released = false;
        _service = service;
        _type = type == MoviePilotTransferRequest.TypeSeries ? MoviePilotTransferRequest.TypeSeries : MoviePilotTransferRequest.TypeMovie;
        _open = open;
        _lifetime = new CancellationTokenSource();
        Genres = MoviePilotPopularGenres.For(_type);
        OnPropertyChanged(nameof(Genres));
        SortType = MoviePilotPopularFilter.SortCount;
        OnPropertyChanged(nameof(SortType));
        GenreId = "";
        OnPropertyChanged(nameof(GenreId));
        MinRating = 0;
    }

    /// <summary>用户切到热门标签：第一次进入才拉第一页；已经加载过就保持现场。</summary>
    internal Task ActivateAsync()
    {
        _active = true;
        return Loaded || Loading || _service is not { Available: true } ? Task.CompletedTask : RestartAsync();
    }

    /// <summary>离开热门标签：取消在途请求，回来时重拉第一页（<see cref="Loaded"/> 清掉）。</summary>
    internal void Deactivate()
    {
        _active = false;
        CancelQuery();
        ClearItems();
        Loaded = false;
        HasMore = true;
        Error = "";
        Loading = false;
        LoadingMore = false;
        RefreshCounts();
    }

    internal void Release()
    {
        _released = true;
        _active = false;
        CancelQuery();
        _lifetime?.Dispose();
        _lifetime = null;
        _service = null;
        _open = null;
        ClearItems();
        Loaded = false;
        Loading = false;
        LoadingMore = false;
        Error = "";
        RefreshCounts();
    }

    internal void SelectSort(string? sort)
    {
        var normalized = MoviePilotPopularFilter.NormalizeSort(sort);
        if (SortType == normalized) return;
        SortType = normalized;
        OnPropertyChanged(nameof(SortType));
        _ = RestartIfActiveAsync();
    }

    internal void SelectGenre(string? genreId)
    {
        var normalized = genreId?.Trim() ?? "";
        if (GenreId == normalized) return;
        GenreId = normalized;
        OnPropertyChanged(nameof(GenreId));
        _ = RestartIfActiveAsync();
    }

    /// <summary>评分下限来自滑块的收尾值（视图里做过防抖），拖动中的每个整步不单独发请求。</summary>
    internal void SetMinRating(double value)
    {
        var normalized = Math.Clamp(Math.Round(value), 0, 10);
        if (Math.Abs(MinRating - normalized) < 0.01) return;
        MinRating = normalized;
        _ = RestartIfActiveAsync();
    }

    internal void Retry() => _ = RestartIfActiveAsync();

    internal Task OpenAsync(MoviePilotPopularCard card)
    {
        if (_active && Items.Contains(card) && _open is { } open) open(card.Media);
        return Task.CompletedTask;
    }

    /// <summary>滚动续页：只剩不到一屏时再要下一批，避免页尾空等。</summary>
    internal Task LoadMoreIfNeededAsync(double verticalOffset, double viewport, double scrollableHeight)
    {
        if (!_active || !Loaded || !HasMore || Loading || LoadingMore || Error.Length > 0) return Task.CompletedTask;
        if (scrollableHeight - (verticalOffset + viewport) > 720) return Task.CompletedTask;
        return LoadMoreAsync();
    }

    internal Task LoadMoreAsync()
    {
        if (!_active || !HasMore || Loading || LoadingMore || _service is not { Available: true } service)
            return Task.CompletedTask;
        LoadingMore = true;
        return LoadPageAsync(service, _generation, _query?.Token ?? CancellationToken.None);
    }

    private Task RestartIfActiveAsync()
    {
        if (!_active || _service is null) return Task.CompletedTask;
        return RestartAsync();
    }

    private async Task RestartAsync()
    {
        if (_service is not { Available: true } service || _lifetime is null) return;
        CancelQuery();
        _generation++;
        _query = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _page = 1;
        _seenKeys.Clear();
        _seenPages.Clear();
        ClearItems();
        Error = "";
        Loaded = false;
        Loading = true;
        LoadingMore = false;
        HasMore = true;
        RefreshCounts();
        await LoadPageAsync(service, _generation, _query.Token);
    }

    private async Task LoadPageAsync(MoviePilotService service, int generation, CancellationToken token)
    {
        if (!_loadingGenerations.Add(generation)) return;
        var filter = new MoviePilotPopularFilter { SortType = SortType, GenreId = GenreId, MinRating = (int)MinRating };
        try
        {
            var data = await service.PopularAsync(_type, _page, PageSize, filter, token);
            if (!Current(generation, token) || !service.Available) return;

            // 网页端用「这一页的媒体签名」判断服务器在跨页回同一批内容：签名重复、或回空，就停止续页。
            var signature = string.Join('\n', data.Select(Identity).Distinct().OrderBy(key => key, StringComparer.Ordinal));
            var duplicatePage = signature.Length > 0 && !_seenPages.Add(signature);

            if (data.Count == 0 || duplicatePage)
            {
                HasMore = false;
                Loaded = true;
                return;
            }

            var added = 0;
            foreach (var media in data)
            {
                if (!_seenKeys.Add(Identity(media))) continue;
                Items.Add(new MoviePilotPopularCard(media));
                added++;
            }

            _page++;
            Loaded = true;
            if (added == 0) HasMore = false;
        }
        catch (OperationCanceledException) { }
        catch (MoviePilotException) when (Current(generation, token))
        {
            Error = service.Available
                ? UiText.Translate("热门订阅加载失败，请稍后重试。")
                : UiText.Translate("MoviePilot 连接不可用，请检查设置后重试。");
            Loaded = true;
        }
        catch (Exception) when (Current(generation, token))
        {
            Error = UiText.Translate("热门订阅加载失败，请稍后重试。");
            Loaded = true;
        }
        finally
        {
            _loadingGenerations.Remove(generation);
            if (Current(generation, token))
            {
                Loading = false;
                LoadingMore = false;
                RefreshCounts();
            }
        }
    }

    private bool Current(int generation, CancellationToken token)
        => !_released && _active && generation == _generation && !token.IsCancellationRequested;

    private void CancelQuery()
    {
        if (_query is null) return;
        _query.Cancel();
        _query.Dispose();
        _query = null;
        _loadingGenerations.Clear();
    }

    private void ClearItems()
    {
        foreach (var card in Items) card.Release();
        Items.Clear();
        _seenKeys.Clear();
        RefreshCounts();
    }

    private void RefreshCounts()
    {
        OnPropertyChanged(nameof(ListVisibility));
        OnPropertyChanged(nameof(LoadingVisibility));
        OnPropertyChanged(nameof(LoadingMoreVisibility));
        OnPropertyChanged(nameof(LoadMoreVisibility));
        OnPropertyChanged(nameof(EmptyVisibility));
    }

    partial void OnHasMoreChanged(bool value) => RefreshCounts();
    partial void OnLoadedChanged(bool value) => RefreshCounts();
    partial void OnLoadingChanged(bool value) => RefreshCounts();
    partial void OnLoadingMoreChanged(bool value) => RefreshCounts();

    private static string Identity(MoviePilotMedia media)
        => string.Join('|', media.MediaSource, media.MediaId, media.Type ?? "", media.Season?.ToString(CultureInfo.InvariantCulture) ?? "");
}
