using Microsoft.UI.Xaml;
using Momoka.Emby;

namespace Momoka.Shell.Views;

// The complete production methods decide when to ask. Only owner resolution and the image client are inert.
internal sealed partial class PosterDemandFixture
{
    private readonly PosterHoverDwell _hoverDwell = new();
    private readonly CaptionWatchBoundary _watch = new();
    private bool _live = true;
    // 抽取的生产切片只读 _hovered、只写 _snapHoverOverlay，夹具替身保留字段供切片编译。
#pragma warning disable CS0649, CS0414
    private bool _hovered;
    private bool _scrollMaskShown;
    private bool _snapHoverOverlay;
#pragma warning restore CS0649, CS0414
    internal FrameworkElement Root { get; } = new();
    private void CancelHoverDwell() { }
    private void AnimateCard(bool snapOverlay = false) { _ = snapOverlay; }
    internal object? XamlRoot { get; set; }
    internal DemandCard Card { get; } = new();
    internal void Request() => ResumePoster();
}

internal sealed partial class EpisodeDemandFixture
{
    internal object? XamlRoot { get; set; }
    internal DemandCard Card { get; } = new();
    internal void Request() => Begin();
}

internal sealed partial class BannerDemandFixture
{
    private readonly List<BannerSlide> _slides;
    private int _index;
    private bool _recommendationsShown;

    internal BannerDemandFixture(int count = 2) =>
        _slides = [.. Enumerable.Range(0, count).Select(index => new BannerSlide(index.ToString()))];

    internal object? XamlRoot { get; set; }
    internal IReadOnlyList<BannerSlide> Slides => _slides;
    internal void SetCurrent(int index) => _index = index;
    internal void SetLayout(CarouselLayout layout, double width) =>
        _recommendationsShown = HomeCarousel.ShowsRecommendations(layout, width, _slides.Count);
    internal void Request() => Prefetch();
}

internal sealed partial class DemandCard
{
    private WeakReference<object>? _holder;
    private List<WeakReference<object>>? _otherHolders;
    private bool _resizeWanted;
    private bool _deferImageRefresh;
    private bool _wanted;
    internal object? Poster { get; set; }
    internal List<Task?> Requests { get; } = [];
    internal bool IsHeldBy(object container) => HeldBy(container);
    internal (bool Resize, bool Deferred, bool Wanted) DemandState => (_resizeWanted, _deferImageRefresh, _wanted);
    internal Task EnsurePosterAsync(Task? presentation = null)
    {
        Requests.Add(presentation);
        _wanted = true;
        _resizeWanted = true;
        Poster ??= new object();
        return Task.CompletedTask;
    }
    private void ClearCollageTiles() { }
    private void ClearHomeLibraryCoverImages() { }
}

internal static class BrowsePresentation
{
    internal static object? LastOwner { get; private set; }
    internal static Task Gate { get; set; } = Task.CompletedTask;
    internal static Task WaitForImagesAsync(object owner)
    {
        LastOwner = owner;
        return Gate;
    }
}
