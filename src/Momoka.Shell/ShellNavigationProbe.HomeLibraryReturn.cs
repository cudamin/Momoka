using Microsoft.UI.Composition;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task HomeLibraryCoverReturnAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync("library-cover-return.invalid");
        var libraries = Enumerable.Range(0, 3).Select(index => new EmbyItem
        {
            Id = "cover-return-library-" + index,
            Name = "匿名媒体库 " + (index + 1),
            Type = EmbyItemType.CollectionFolder,
            CollectionType = "movies",
            ImageTags = new() { ["Primary"] = "poster-" + index },
            PosterPaths = index == 1 ? ["tile-a", "tile-b", "tile-c"] : []
        }).ToArray();
        fixture.Settings.Ui.CarouselLayout = CarouselLayout.Full;
        fixture.Settings.Ui.HomeLibraryPlacement = HomeLibraryPlacement.OnCarousel;
        await PrepareHomeReturnAsync(fixture, libraries, "cover-return-film-");
        var frame = new Frame { CacheSize = 2, IsHitTestVisible = false };
        var samples = new List<object>();
        var highContrast = new AccessibilitySettings().HighContrast;
        _root.Children.Add(frame);
        try
        {
            ResizeProbeClient(1420, 980);
            foreach (var covered in new[] { false, true })
            {
                fixture.Settings.Ui.HomeLibraryCoverOverride = covered;
                fixture.Settings.Ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.Wall;
                var home = NavigateProbeHome(frame, fixture, libraries, "叠轮播封面夹具未进入主页");
                await UntilAsync(() => home.IsReady && home.ViewModel.LibraryOnBanner
                    && home.ViewModel.LibraryShelf?.Cards.Count == libraries.Length);
                await LayoutAsync(home);
                var retainedCards = home.ViewModel.LibraryShelf!.Cards.ToArray();
                await WaitForCoversAsync(home, covered);

                for (var round = 0; round < 3; round++)
                {
                    var imageGetsBefore = ImageGets();
                    Require(frame.Navigate(typeof(LibraryPage), LibraryRequest.For(fixture.Services, libraries[0])),
                        "叠轮播封面夹具未离开主页");
                    await UntilAsync(() => frame.Content is LibraryPage library && library.IsReady);
                    frame.GoBack();
                    Require(ReferenceEquals(frame.Content, home), "叠轮播返回没有复用缓存主页");
                    Require(retainedCards.SequenceEqual(home.ViewModel.LibraryShelf!.Cards),
                        "叠轮播返回替换了原有媒体库卡片");
                    await WaitForCoversAsync(home, covered);

                    if (round == 2)
                    {
                        // 只控制两只真实容器的交接顺序。未挂树的卡不会认领图片，必须验证每次换主。
                        var beforeHandoff = ImageGets();
                        foreach (var poster in OverlayPosters(home))
                        {
                            var card = poster.Card!;
                            var stale = new PosterCard { Card = card, IsHitTestVisible = false, Opacity = 0 };
                            _root.Children.Add(stale);
                            try
                            {
                                await LayoutAsync(stale);
                                Require(Owns(card, stale), "旧池容器未实际接手封面：" + card.Item.Id);
                                poster.ResumePoster();
                                Require(Owns(card, poster), "当前容器未接回封面：" + card.Item.Id);
                            }
                            finally
                            {
                                stale.Card = null;
                                _root.Children.Remove(stale);
                            }
                            Require(Owns(card, poster) && CoverReady(poster, covered),
                                "旧池容器迟到释放清掉了当前媒体库封面：" + card.Item.Id);
                        }
                        await WaitForCoversAsync(home, covered);
                        Require(ImageGets() == beforeHandoff, "同卡交接触发了重复封面请求");
                    }

                    var posters = OverlayPosters(home);
                    Require(posters.Length == libraries.Length, "叠轮播返回缺少真实封面控件");
                    await SaveProbeScreenAsync($"home-library-cover-return-{(covered ? "wall" : "default")}-{round + 1}-screen.png");
                    samples.Add(new
                    {
                        preset = covered ? HomeLibraryCoverPresets.Wall : "default",
                        round = round + 1,
                        libraryOnBanner = home.ViewModel.LibraryOnBanner,
                        retainedCards = true,
                        visibleCovers = posters.Length,
                        imageGetsBefore,
                        imageGetsAfter = ImageGets(),
                        controlledReloadAndStaleRelease = round == 2
                    });
                }
                ResetHomeReturnFrame(home, frame);
            }
            Require(fixture.Actions.Plays == 0
                && fixture.Transport.Requests.All(value => value.StartsWith("GET ", StringComparison.Ordinal)),
                "叠轮播返回匿名探针产生播放或写入");
            await WritePerformanceEvidenceAsync("home-library-cover-return.json", new
            {
                samples,
                highContrast,
                realNetwork = false,
                mediaLoaded = false,
                controlledSequence = "旧池控件接手 → 当前真实控件恢复 → 旧池控件换卡释放"
            });
        }
        finally
        {
            RemoveProbeFrame(frame);
            ResizeProbeClient(1420, 980);
        }

        static bool Owns(CardItem card, PosterCard poster) =>
            Get<WeakReference<object>?>(card, "_holder") is { } holder
                && holder.TryGetTarget(out var owner) && ReferenceEquals(owner, poster);

        int ImageGets() => fixture.Transport.Requests.Count(value => value.StartsWith("GET ", StringComparison.Ordinal)
            && value.Contains("/Images/", StringComparison.Ordinal));

        static PosterCard[] OverlayPosters(HomePage home) =>
            Descendants(Get<ContentPresenter>(home, "LibraryHost")).OfType<PosterCard>()
                .Where(poster => poster.Card is not null && poster.XamlRoot is not null).ToArray();

        async Task WaitForCoversAsync(HomePage home, bool covered)
        {
            await LayoutAsync(home);
            await UntilAsync(() =>
            {
                home.UpdateLayout();
                var posters = OverlayPosters(home);
                return home.ViewModel.LibraryOnBanner
                    && Get<FrameworkElement>(home, "LibraryOverlay").Visibility == Visibility.Visible
                    && posters.Length == libraries.Length && posters.All(poster => CoverReady(poster, covered));
            });
        }

        bool CoverReady(PosterCard poster, bool covered)
        {
            if (poster.Card is not { } card || poster.ActualWidth <= 0 || poster.ActualHeight <= 0) return false;
            if (covered)
            {
                var host = Get<ContentPresenter>(poster, "LibraryCoverHost");
                if (card.HomeLibraryCoverImages.Count == 0 || host.Content is null || host.Opacity != 1) return false;
                var cover = ElementCompositionPreview.GetElementVisual(Get<Grid>(poster, "ArtContent"));
                var corner = (CornerRadius)Application.Current.Resources["EgPosterCornerRadius"];
                if (cover.Clip is not CompositionGeometricClip clip
                    || clip.Geometry is not CompositionRoundedRectangleGeometry geometry
                    || Math.Abs(geometry.CornerRadius.X - corner.TopLeft) > 0.1) return false;
                var images = Descendants(host).OfType<Image>().ToArray();
                return highContrast ? images.Length == 0 : images.Length == 9
                    && images.All(image => image.Source is not null && image.Opacity == 1);
            }
            if (!card.LibraryWall)
            {
                var image = Get<Image>(poster, "Poster");
                return card.Poster is not null && ReferenceEquals(image.Source, card.Poster) && image.Opacity == 1;
            }
            return new[] { card.LibraryTile0, card.LibraryTile1, card.LibraryTile2 }
                .Select((source, index) => source is not null
                    && ReferenceEquals(Get<Image>(poster, "LibraryPoster" + index).Source, source)
                    && Get<Image>(poster, "LibraryPoster" + index).Opacity == 1).All(ready => ready);
        }
    }
}
