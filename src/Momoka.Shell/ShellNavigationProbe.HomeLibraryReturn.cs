using System.Net;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;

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
        foreach (var library in libraries) fixture.Session.Capture().Bind(library);
        fixture.Settings.Ui.ShowHomeBanner = true;
        fixture.Settings.Ui.CarouselLayout = CarouselLayout.Full;
        fixture.Settings.Ui.HomeLibraryPlacement = HomeLibraryPlacement.OnCarousel;
        fixture.Settings.Ui.HomeRows = HomeLayout.Save(HomeLayout.Plan(null, libraries));
        foreach (var row in fixture.Settings.Ui.HomeRows)
            row.Visible = row.Key == HomeLayout.Libraries || libraries.Any(library => row.Key == HomeLayout.LibraryKey(library));
        var picture = await FixtureImageAsync(1280, 720);
        var items = Enumerable.Range(0, 6).Select(index => new EmbyItem
        {
            Id = "cover-return-film-" + index,
            Name = "匿名影片 " + (index + 1),
            Type = EmbyItemType.Movie,
            ImageTags = new() { ["Primary"] = "poster" },
            BackdropImageTags = ["backdrop"]
        }).ToArray();
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(picture) });
            if (path.EndsWith("/Items/Latest", StringComparison.Ordinal)) return Task.FromResult(Json(items));
            return Task.FromResult(FakeTransport.Standard(request));
        };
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
                Require(frame.Navigate(typeof(HomePage), new HomeRequest(fixture.Services, libraries, null)),
                    "叠轮播封面夹具未进入主页");
                var home = (HomePage)frame.Content!;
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
                        // 可控次序反例：只合成回收事件先后，不替换图片服务或生产方法。旧池容器先接手，
                        // 当前真实控件重新 Loaded，旧池随后换卡；其迟到释放不能清掉已重入的真实封面。
                        foreach (var poster in OverlayPosters(home))
                        {
                            var stale = new PosterCard { Card = poster.Card };
                            try { Call(poster, "OnLoaded", poster, new RoutedEventArgs()); }
                            finally { stale.Card = null; }
                            Require(CoverReady(poster, covered),
                                "旧池容器迟到释放清掉了当前媒体库封面：" + poster.Card!.Item.Id);
                        }
                        await WaitForCoversAsync(home, covered);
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
                home.Release();
                frame.Content = null;
                frame.BackStack.Clear();
                frame.ForwardStack.Clear();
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
                controlledSequence = "旧池控件接手 → 当前真实控件 Loaded → 旧池控件换卡释放"
            });
        }
        finally
        {
            (frame.Content as IShellContent)?.Release();
            _root.Children.Remove(frame);
            ResizeProbeClient(1420, 980);
        }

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
