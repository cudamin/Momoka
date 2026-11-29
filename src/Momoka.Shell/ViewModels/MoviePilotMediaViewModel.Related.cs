using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Shell.Media;

namespace Momoka.Shell.ViewModels;

public sealed partial class MoviePilotRelatedCard(string title, string subtitle, Action open) : ObservableObject
{
    private bool _imagePending;

    public string Title { get; } = title;
    public string Subtitle { get; } = subtitle;
    [ObservableProperty] public partial BitmapImage? Poster { get; set; }

    /// <summary>
    /// 这一格的图正走在路上 —— 卡片封面那道流光问的就是这一句（同海报卡 <c>CardItem.ImagePending</c>）。
    /// <para>
    /// 判据是「有一趟请求在路上」，不是「<see cref="Poster"/> 还是空的」：来源没给图的卡片会一直空着，
    /// 那种空着本就不该闪；空 URL 的卡片连请求都不发，也不会亮。起止两处都在
    /// <c>LoadRelatedImageAsync</c>：发出请求前置真，成功、失败、取消三条收尾都在 finally 里落回假。
    /// </para>
    /// </summary>
    public bool ImagePending
    {
        get => _imagePending;
        internal set
        {
            if (_imagePending == value) return;
            _imagePending = value;
            OnPropertyChanged(nameof(ImagePending));
        }
    }

    public IRelayCommand OpenCommand { get; } = new RelayCommand(open);
}

public sealed partial class MoviePilotMediaViewModel
{
    public ObservableCollection<MoviePilotRelatedCard> People { get; } = [];
    public ObservableCollection<MoviePilotRelatedCard> Recommendations { get; } = [];
    public ObservableCollection<MoviePilotRelatedCard> Similar { get; } = [];
    public Visibility PeopleVisibility => Show(People.Count > 0);
    public Visibility RecommendationsVisibility => Show(Recommendations.Count > 0);
    public Visibility SimilarVisibility => Show(Similar.Count > 0);
    internal Action<Momoka.MoviePilot.MoviePilotMedia>? OpenMedia { get; set; }
    internal Action<string>? OpenPerson { get; set; }

    private async Task LoadRelatedAsync(CancellationToken token)
    {
        if (Detail is null || _service is null || _picker) return;
        var detail = Detail;
        async Task PeopleAsync()
        {
            try
            {
                var people = await _service.MediaPeopleAsync(detail.Media, token);
                if (!Live || token.IsCancellationRequested || !ReferenceEquals(detail, Detail)) return;
                People.Clear();
                foreach (var person in people)
                {
                    var card = new MoviePilotRelatedCard(person.Name, person.Character, () => { if (Live) OpenPerson?.Invoke(person.Url); });
                    People.Add(card); _ = LoadRelatedImageAsync(card, person.ImageUrl, token);
                }
                OnPropertyChanged(nameof(PeopleVisibility));
            }
            catch (OperationCanceledException) { }
            catch (Exception) { }
        }
        async Task RelatedAsync(bool similar)
        {
            try
            {
                var items = await _service.RelatedMediaAsync(detail.Media, similar, token);
                if (!Live || token.IsCancellationRequested || !ReferenceEquals(detail, Detail)) return;
                var rows = similar ? Similar : Recommendations;
                rows.Clear();
                foreach (var item in items)
                {
                    var card = new MoviePilotRelatedCard(item.Display, item.Type ?? "", () => { if (Live) OpenMedia?.Invoke(item); });
                    rows.Add(card); _ = LoadRelatedImageAsync(card, item.PosterUrl ?? "", token);
                }
                OnPropertyChanged(similar ? nameof(SimilarVisibility) : nameof(RecommendationsVisibility));
            }
            catch (OperationCanceledException) { }
            catch (Exception) { }
        }
        await Task.WhenAll(PeopleAsync(), RelatedAsync(false), RelatedAsync(true));
    }

    private async Task LoadRelatedImageAsync(MoviePilotRelatedCard card, string url, CancellationToken token)
    {
        if (_service is null || url.Length == 0) return;
        card.ImagePending = true;
        try
        {
            if (_fetchImage is null) return;
            var bytes = await _fetchImage(url, token);
            var image = await PosterLoader.DecodeAsync(bytes, 150);
            if (Live && !token.IsCancellationRequested && (People.Contains(card) || Recommendations.Contains(card) || Similar.Contains(card))) card.Poster = image;
        }
        catch (Exception) { }
        finally { card.ImagePending = false; }
    }

    private void ClearRelated()
    {
        People.Clear(); Recommendations.Clear(); Similar.Clear();
        OnPropertyChanged(nameof(PeopleVisibility)); OnPropertyChanged(nameof(RecommendationsVisibility)); OnPropertyChanged(nameof(SimilarVisibility));
    }
}
