using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.Media;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

public sealed partial class MoviePilotSubscriptionEpisodeRow(
    MoviePilotSubscriptionEpisode episode, Func<bool> playbackAvailable, Func<bool> canPlay, Func<MoviePilotSubscriptionEpisodeRow, Task> play,
    Func<bool> canSearch, Action<MoviePilotSubscriptionEpisodeRow> search) : ObservableObject
{
    private CancellationTokenSource? _artworkLoad;
    private bool _retired;
    private Func<string, CancellationToken, Task<byte[]>>? _fetchImage;
    internal void BindImages(Func<string, CancellationToken, Task<byte[]>> fetch) => _fetchImage ??= fetch;
    public MoviePilotSubscriptionEpisode Episode { get; } = episode;
    public MoviePilotPlaybackTarget? Target { get; private set; }
    public string Label => Episode.Number == 0 ? UiText.Translate("电影") : UiText.Format("第 {0} 集", Episode.Number);
    public string Title => Episode.Title;
    public string Description => Episode.Description;
    public string RowTitle => string.IsNullOrWhiteSpace(Title) || string.Concat(Title.Where(character => !char.IsWhiteSpace(character)))
        == string.Concat(Episode.Label.Where(character => !char.IsWhiteSpace(character))) ? Label : $"{Label} · {Title.Trim()}";
    public Visibility DescriptionVisibility => string.IsNullOrWhiteSpace(Description) ? Visibility.Collapsed : Visibility.Visible;
    public double ArtworkWidth => 144;
    public double ArtworkHeight => ArtworkWidth * 9 / 16;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ArtworkVisibility))]
    public partial BitmapImage? Artwork { get; set; }
    public Visibility ArtworkVisibility => Artwork is null ? Visibility.Collapsed : Visibility.Visible;
    public bool Pending => Episode.FileState == MoviePilotFileState.Pending;
    public string Status => UiText.Translate(Episode.Status);
    public string StatusGlyph => InLibrary ? "\uE73E" : Pending ? "\uE823" : "\uE738";

    /// <summary>
    /// 播出日期那一行（来自 TMDB，见 <see cref="MoviePilotEpisodeAirDates"/>）。取不到日期时整行不出现 ——
    /// 不写「未知」占位，因为「服务器没给」和「确实没有日期」在屏上该长得不一样。
    /// </summary>
    public string AirDateLabel => Episode.AirDate is { } date
        ? UiText.Format(Episode.HasAired ? "播出 {0}" : "待播出 {0}", date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)) : "";
    public Visibility AirDateVisibility => AirDateLabel.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public bool InLibrary => Episode.InLibrary;
    public bool HasPlayableTarget => !_retired && InLibrary && Target is not null && playbackAvailable();
    public bool CanPlay => HasPlayableTarget && canPlay();
    public Visibility PlayVisibility => HasPlayableTarget ? Visibility.Visible : Visibility.Collapsed;
    public string PlayLabel => UiText.Translate(Target?.Item.HasResumePosition == true ? "继续播放" : "播放");
    public string PlayName => $"{PlayLabel} · {RowTitle}";
    public string PlayHelp => PlayName;

    /// <summary>只有已播出的集才给「搜索资源」：没播出的集搜也搜不到，摆一颗按不动的键只会让人以为坏了。</summary>
    public bool CanSearch => !_retired && Episode.HasAired && canSearch();
    public Visibility SearchVisibility => Episode.HasAired ? Visibility.Visible : Visibility.Collapsed;
    public string SearchName => UiText.Format("搜索资源 · {0}", RowTitle);
    public string SearchHelp => UiText.Translate("在 MoviePilot 各站点搜索这一集的可下载资源");

    internal void SetTarget(MoviePilotPlaybackTarget? target) { Target = target; Refresh(); }
    internal void Refresh()
    {
        OnPropertyChanged(nameof(HasPlayableTarget)); OnPropertyChanged(nameof(CanPlay)); OnPropertyChanged(nameof(PlayVisibility));
        OnPropertyChanged(nameof(PlayLabel)); OnPropertyChanged(nameof(PlayName)); OnPropertyChanged(nameof(PlayHelp));
        PlayCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSearch));
        SearchCommand.NotifyCanExecuteChanged();
    }
    [RelayCommand(CanExecute = nameof(CanPlay))]
    private Task PlayAsync() => play(this);
    [RelayCommand(CanExecute = nameof(CanSearch))]
    private void Search() { if (CanSearch) search(this); }

    internal async Task LoadArtworkAsync(MoviePilotService service, CancellationToken lifetime)
    {
        if (_retired || Artwork is not null || _artworkLoad is not null || lifetime.IsCancellationRequested
            || !Uri.TryCreate(Episode.ArtworkUrl, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")) return;
        if (_fetchImage is null) return;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _artworkLoad = pending;
        var connection = service.ConnectionStamp;
        try
        {
            var bytes = await _fetchImage(url.AbsoluteUri, pending.Token);
            var bitmap = await PosterLoader.DecodeAsync(bytes, (int)ArtworkWidth);
            if (!_retired && !pending.IsCancellationRequested && service.IsCurrentConnection(connection)) Artwork = bitmap;
        }
        catch (Exception) { /* 图片不可用时保留紧凑文字行，不影响入库信息和播放。 */ }
        finally { if (ReferenceEquals(_artworkLoad, pending)) _artworkLoad = null; }
    }

    internal void Retire()
    {
        _retired = true;
        _artworkLoad?.Cancel();
        _artworkLoad = null;
        Artwork = null;
        Refresh();
    }
}
