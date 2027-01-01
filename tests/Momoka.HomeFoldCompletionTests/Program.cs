using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Emby;
using Momoka.Shell.Views;

namespace Momoka.Tests;

internal static class Program
{
    private static readonly List<(string Name, Action Run)> Cases = [];

    private static int Main()
    {
        RegisterMotion();
        RegisterPage();
        RegisterCaptionGeometry();
        BrowseCacheTests.Register(Case);
        HomeFoldThresholdProbeTests.Register(Case);
        BannerCycleClockTests.Register(Case);
        BannerMotionTests.Register(Case);
        PosterResumeTests.Register(Case);
        ResumeRemovalFocusTests.Register(Case);
        Cases.Add(("poster/demand-waits-for-tree-and-captures-own-gate", () =>
        {
            var poster = new PosterDemandFixture();
            BrowsePresentation.Gate = new TaskCompletionSource().Task;
            poster.Request();
            Equal(0, poster.Card.Requests.Count, "off-tree binding cannot bypass the owner gate");
            poster.XamlRoot = new object();
            poster.Request();
            Check(ReferenceEquals(poster, BrowsePresentation.LastOwner), "resolve this control's frame");
            Check(ReferenceEquals(BrowsePresentation.Gate, poster.Card.Requests.Single()), "capture exact gate");
            poster.Request();
            Equal(2, poster.Card.Requests.Count, "still attached recycled control remains eligible");
        }
        ));
        Cases.Add(("banner/prefetch-waits-for-tree-and-captures-own-gate", () =>
        {
            var banner = new BannerDemandFixture();
            BrowsePresentation.Gate = new TaskCompletionSource().Task;
            banner.Request();
            Check(banner.Slides.All(slide => slide.Requests.Count == 0), "off-tree Show waits for Loaded");
            banner.XamlRoot = new object();
            banner.Request();
            Check(ReferenceEquals(banner, BrowsePresentation.LastOwner), "resolve this banner's frame");
            Check(banner.Slides.All(slide => ReferenceEquals(BrowsePresentation.Gate, slide.Requests.Single())),
                "visible slide and neighbors share their own navigation gate");
        }
        ));
        Cases.Add(("episode/demand-waits-for-tree-and-captures-own-gate", () =>
        {
            var row = new EpisodeDemandFixture();
            BrowsePresentation.Gate = new TaskCompletionSource().Task;
            row.Request();
            Equal(0, row.Card.Requests.Count, "off-tree list row cannot bypass gate");
            row.XamlRoot = new object();
            row.Request();
            Check(ReferenceEquals(row, BrowsePresentation.LastOwner), "list row resolves its own frame");
            Check(ReferenceEquals(BrowsePresentation.Gate, row.Card.Requests.Single()), "list row keeps exact gate");
        }
        ));
        Case("banner/stacked-store-recommendations-prefetch-all-visible-cards", () =>
        {
            var banner = new BannerDemandFixture(10) { XamlRoot = new object() };
            BrowsePresentation.Gate = new TaskCompletionSource().Task;
            Check(!HomeCarousel.ShowsRail(CarouselLayout.Store, 848, banner.Slides.Count),
                "fixture is below the side-rail threshold");
            banner.SetLayout(CarouselLayout.Store, 848);
            banner.Request();
            var decoded = banner.Slides.Select((slide, index) => (slide, index))
                .Where(entry => entry.slide.PictureRetained).Select(entry => entry.index);
            Check(decoded.SequenceEqual(new[] { 0, 1, 2, 3, 9 }),
                "stacked cards retain the current, previous and all three following pictures");
            Check(banner.Slides.Where(slide => slide.PictureRetained)
                .All(slide => ReferenceEquals(BrowsePresentation.Gate, slide.Requests.Single())),
                "all stacked-card requests capture their own owner's navigation gate");
        });
        Case("banner/hiding-store-recommendations-releases-extra-decoded-pictures", () =>
        {
            var banner = new BannerDemandFixture(10) { XamlRoot = new object() };
            banner.SetLayout(CarouselLayout.Store, 848);
            banner.Request();
            Check(banner.Slides[2].PictureRetained && banner.Slides[3].PictureRetained,
                "stacked recommendations were decoded before shrinking");
            var releases = banner.Slides[2].Releases;
            banner.SetLayout(CarouselLayout.Store, HomeCarousel.RecommendationsMinWidth - 1);
            banner.Request();
            var decoded = banner.Slides.Select((slide, index) => (slide, index))
                .Where(entry => entry.slide.PictureRetained).Select(entry => entry.index);
            Check(decoded.SequenceEqual(new[] { 0, 1, 9 }),
                "hiding recommendations leaves only the main-card neighbor cache");
            Equal(releases + 1, banner.Slides[2].Releases, "newly hidden next-next picture is released");
            Check(!banner.Slides[3].PictureRetained, "third recommendation releases its decoded picture");
            banner.SetLayout(CarouselLayout.Store, 848);
            banner.Request();
            Check(banner.Slides[2].PictureRetained && banner.Slides[3].PictureRetained,
                "restoring stacked recommendations demands released images again");
        });
        Case("banner/recommendation-prefetch-stays-bounded-through-wraparound", () =>
        {
            var banner = new BannerDemandFixture(15) { XamlRoot = new object() };
            banner.SetLayout(CarouselLayout.Store, 848);
            for (var index = 0; index < banner.Slides.Count; index++)
            {
                banner.SetCurrent(index);
                banner.Request();
                Equal(5, banner.Slides.Count(slide => slide.PictureRetained),
                    "paging keeps exactly the main card, previous card and three recommendations");
                Check(banner.Slides[index].PictureRetained, "the current main picture is never released");
            }
            var decoded = banner.Slides.Select((slide, index) => (slide, index))
                .Where(entry => entry.slide.PictureRetained).Select(entry => entry.index);
            Check(decoded.SequenceEqual(new[] { 0, 1, 2, 13, 14 }),
                "last slide wraps recommendations to the start and releases old middle slides");
        });
        Case("banner/interrupted-nearly-opaque-image-never-darkens-through-midpoint-or-reversal", () =>
        {
            foreach (var start in new[] { .32, .5, .9, .9999 })
            {
                var banner = new BannerReturnFixture();
                var first = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                var next = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                banner.Turn(first, 0, 0);
                banner.Turn(next, 1, start);
                Equal(start, banner.Contribution(first), "initial image must keep its current contribution");
                Equal(0d, banner.Contribution(next), "new image must not flash in");
                var previous = start;
                foreach (var progress in new[] { .125, .25, .5 })
                {
                    banner.Sample(progress);
                    Check(banner.Coverage >= previous, $"fade at {progress} darkened {previous} to {banner.Coverage}");
                    previous = banner.Coverage;
                }
                var firstPart = banner.Contribution(first);
                var nextPart = banner.Contribution(next);
                banner.Turn(first, -1, banner.Top);
                Check(Math.Abs(banner.Contribution(first) - firstPart) < 1e-6
                    && Math.Abs(banner.Contribution(next) - nextPart) < 1e-6, "reversal changed the visible mixture");
                foreach (var progress in new[] { .05, .25, .5, .75, 1 })
                {
                    banner.Sample(progress);
                    Check(banner.Coverage + 1e-6 >= previous, "return faded through the backdrop");
                    previous = banner.Coverage;
                }
                banner.Finish();
                Equal(1d, banner.Contribution(first), "wrong image settled after reversal");
            }
        });
        Case("banner/first-arrival-interrupted-preserves-coverage", () =>
        {
            var banner = new BannerReturnFixture();
            var first = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            var next = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            banner.Turn(first, 0, 0);
            banner.Turn(next, 1, .32);
            Equal(.32, banner.Contribution(first), "first image cannot jump opaque when interrupted");
            Equal(0d, banner.Contribution(next), "next image must start transparent while the first is only partial");
            banner.Finish();
            Equal(1d, banner.PictureOpacity, "new image is opaque after completion");
            Check(ReferenceEquals(next, banner.Front), "accepted the wrong image");
        });
        Case("banner/missing-artwork-arrival-or-reversal-uses-the-visible-layer", () =>
        {
            foreach (var reverse in new[] { true, false })
            {
                var banner = new BannerReturnFixture();
                var first = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                var next = reverse ? first : new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                banner.Turn(first, 0, 0);
                banner.Turn(null, 1, .48);
                Equal(.48, banner.Top, "late picture cannot force previous fade to finish first");
                Check(banner.ShimmerActive, "missing picture still needs loading feedback");
                banner.Turn(next, -1, .24);
                Equal(.24, banner.Contribution(first), "new arrival or reversal must continue from current opacity");
                Equal(.24, banner.Coverage, "new picture should not flash in");
                banner.Finish();
                Equal(1d, banner.PictureOpacity, "arrival settles");
                Check(!banner.ShimmerActive && ReferenceEquals(next, banner.Front), "old picture or shimmer survived arrival");
            }
        });
        Case("banner/opaque-transfer-reverses-at-current-blend-and-keeps-dominant-layer-on-third-slide", () =>
        {
            var banner = new BannerReturnFixture();
            var first = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            var next = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            var third = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            banner.Turn(first, 0, 0);
            var automatic = banner.Span;
            banner.Finish();
            banner.Turn(next, 1, 1);
            var full = banner.Span;
            Check(full < automatic, "manual advance should respond faster than timed advance");
            Equal(1d, banner.Bottom, "lower layer must not fade through the backdrop");
            Equal(1d, banner.Top, "upper image should initially cover the new lower layer");
            banner.Turn(first, -1, .65);
            Equal(.65, banner.Top, "reverse does not snap to endpoint");
            Check(banner.Span < full && banner.Span > TimeSpan.Zero, "reverse uses the remaining distance");
            banner.Turn(third, -1, .35);
            Equal(1d, banner.Bottom, "third slide preserves opacity");
            Equal(0d, banner.Top, "dominant old image starts on bottom");
            banner.Finish();
            Check(ReferenceEquals(third, banner.Front), "latest picture wins");
            Equal(1d, banner.PictureOpacity, "front settles opaque");
        });
        Case("banner/repeated-reverse-and-third-arrival-never-loses-visible-coverage", () =>
        {
            var first = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            var second = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            var third = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            foreach (var start in new[] { 0d, .12, .72, .999, 1 })
            {
                var banner = new BannerReturnFixture();
                banner.Turn(first, 0, 0);
                banner.Turn(second, 1, start);
                var current = second;
                foreach (var progress in new[] { .1, .25, .5, .01, .9, 0, .35, .04 })
                {
                    var before = banner.Coverage;
                    banner.Sample(progress);
                    Check(banner.Coverage + 1e-6 >= before, "反向中途暗帧");
                    var a = banner.Contribution(first);
                    var b = banner.Contribution(second);
                    current = ReferenceEquals(current, first) ? second : first;
                    banner.Turn(current, ReferenceEquals(current, first) ? -1 : 1, banner.Top);
                    Check(Math.Abs(banner.Contribution(first) - a) < 1e-6 && Math.Abs(banner.Contribution(second) - b) < 1e-6,
                        "反向第一帧没有延续此前的可见比例");
                }
                var coverage = banner.Coverage;
                banner.Turn(third, 1, banner.Top);
                Check(Math.Abs(banner.Coverage - coverage) < 1e-6 && banner.Contribution(third) == 0,
                    "连续反向插入第三张时出现暗帧或新图抢先出现");
                foreach (var progress in new[] { .02, .15, .35, .8, 1 })
                {
                    banner.Sample(progress);
                    Check(banner.Coverage + 1e-6 >= coverage, "第三张图进入过程透出底色");
                    coverage = banner.Coverage;
                }
                banner.Finish();
                Check(ReferenceEquals(third, banner.Front) && banner.Contribution(third) >= .999,
                    "第三张图没有成为最终可见层");
            }
        });
        Cases.Add(("banner/warm-loaded-keeps-cached-art-but-fades-late-art", () =>
        {
            var banner = new BannerReturnFixture();
            banner.Loaded();
            Equal(1, banner.Rises, "first visit retains entry");
            banner.DuringShow = () => { banner.RestoreImage(); banner.RestoreLogo(); };
            banner.Loaded();
            Equal(1, banner.Rises, "warm Loaded must not replay text entry");
            Equal(0, banner.ImageFades, "restored image must not fade in again");
            Equal(0, banner.LogoFades, "restored logo must not fade in again");
            Equal(1d, banner.PictureOpacity, "restored picture is fully visible");
            Equal(1d, banner.LogoOpacity, "restored logo is fully visible");
            banner.DuringShow = null;
            banner.RestoreImage();
            banner.RestoreLogo();
            Equal(1, banner.ImageFades, "late image after warm entry must fade");
            Equal(1, banner.LogoFades, "late logo after warm entry must fade");
            banner.Advance();
            banner.RestoreImage();
            Equal(2, banner.Rises, "later slide keeps entry decoration");
            Equal(2, banner.ImageFades, "later slide keeps crossfade");
        }
        ));
        Cases.Add(("R06-008 carousel-single-to-many-clock", () =>
        {
            var clock = new BannerClockFixture();
            var first = new BannerSlide("first");
            var second = new BannerSlide("second");
            clock.Apply([first]);
            Check(!clock.Running, "a single slide must stop the clock");
            clock.Apply([first, second]);
            Check(clock.Running, "adding a second slide must start automatic paging");
            var started = clock.Starts;
            clock.Apply([first, second, new BannerSlide("third")]);
            Equal(started, clock.Starts, "ordinary nonempty refresh preserves the cycle");
            clock.Apply([first]);
            Check(!clock.Running, "returning to one slide stops the clock");
            clock.SetActive(false);
            clock.Apply([first, second]);
            Check(!clock.Running, "off-tree refresh cannot start the clock");
            clock.SetActive(true);
            Check(clock.Running, "reattaching multiple slides resumes automatic paging");
        }
        ));
        Cases.Add(("banner/empty-list-clears-clock", () =>
        {
            var clock = new BannerClockFixture();
            clock.Apply([new BannerSlide("first"), new BannerSlide("second")]);
            Check(clock.Running, "nonempty carousel runs");
            clock.Apply([]);
            Check(!clock.Running, "empty carousel cannot retain paging timer");
        }
        ));
        Cases.Add(("banner/loading-placeholder-updates-before-same-null-shortcut", () =>
        {
            var banner = new BannerReturnFixture();
            banner.SetLoadingPicture();
            Check(banner.ShimmerActive, "first null picture still enables loading placeholder before same-null return");
            banner.RestoreImage();
            Check(!banner.ShimmerActive, "decoded picture disables loading sweep");
            Equal(1, banner.ShimmerStops, "arrival stops the previously active placeholder");
            banner.SetLoadingPicture();
            Check(banner.ShimmerActive, "next missing picture enables the placeholder again");
            banner.RestoreImage();
            Equal(2, banner.ShimmerStops, "second arrival stops only the current placeholder");
        }
        ));
        Cases.Add(("banner/empty-list-stops-loading-placeholder", () =>
        {
            var clock = new BannerClockFixture();
            clock.Apply([new BannerSlide("first"), new BannerSlide("second")]);
            clock.SetLoadingPlaceholder();
            Check(clock.ShimmerActive, "fixture has an active pending picture");
            clock.Apply([]);
            Check(!clock.ShimmerActive, "production empty Apply cannot retain the loading placeholder");
            Equal(1, clock.ShimmerStops, "empty Apply stops the current loading placeholder");
        }
        ));
        var passed = 0;
        var failed = 0;
        foreach (var test in Cases)
        {
            Storyboard.Created.Clear();
            Storyboard.FailNextBegin = false;
            HomeMotion.AnimationsEnabled = true;
            HomeMotion.IsReduced = false;
            Momoka.Diagnostics.Log.UseSink(Momoka.Diagnostics.NullLogSink.Instance);
            try
            {
                test.Run();
                passed++;
                Console.WriteLine("PASS " + test.Name);
            }
            catch (Exception error)
            {
                failed++;
                Console.WriteLine("FAIL " + test.Name + ": " + error.Message);
            }
        }
        Console.WriteLine($"TOTAL {Cases.Count}; PASS {passed}; FAIL {failed}; SKIP 0");
        return failed == 0 ? 0 : 1;
    }

    private static void Case(string name, Action run) => Cases.Add((name, run));
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    private static void Equal<T>(T expected, T actual, string message) =>
        Check(EqualityComparer<T>.Default.Equals(expected, actual), $"{message}: expected={expected}; actual={actual}");
    private static Storyboard Board(HomeFoldMotion motion) => HomePage.BoardOf(motion);
    private static void Throws(Action action)
    {
        try { action(); }
        catch (InvalidOperationException error) when (error.Message == "Controlled Storyboard.Begin failure") { return; }
        throw new InvalidOperationException("Expected controlled Begin failure");
    }

    private static void RegisterMotion()
    {
        Case("motion/slide-keeps-existing-260ms-ease-out", () =>
        {
            var motion = new HomeFoldMotion();
            var drift = new TranslateTransform();
            motion.Slide(drift, 240, 0);
            var animation = Board(motion).Children.Single();
            Equal(240d, drift.Y, "pre-Begin local value");
            Equal(240d, animation.From!.Value, "from");
            Equal(0d, animation.To!.Value, "to");
            Equal(260d, animation.Duration.TimeSpan.TotalMilliseconds, "duration");
            Equal(EasingMode.EaseOut, animation.EasingFunction!.EasingMode, "easing");
        });
        Case("motion/late-handoff-keeps-150-plus-110ms", () =>
        {
            var motion = new HomeFoldMotion();
            motion.FadeLate(new FrameworkElement());
            var animation = Board(motion).Children.Single();
            Equal(150d, animation.BeginTime!.Value.TotalMilliseconds, "handoff delay");
            Equal(110d, animation.Duration.TimeSpan.TotalMilliseconds, "handoff span");
        });
        Case("motion/landing-fade-keeps-150ms", () =>
        {
            var motion = new HomeFoldMotion();
            motion.FadeIn(new FrameworkElement());
            var animation = Board(motion).Children.Single();
            Equal(0d, animation.BeginTime!.Value.TotalMilliseconds, "fade-in delay");
            Equal(150d, animation.Duration.TimeSpan.TotalMilliseconds, "fade-in span");
        });
        Case("motion/completion-settles-after-framework-stop", () =>
        {
            var motion = new HomeFoldMotion();
            var drift = new TranslateTransform();
            var element = new FrameworkElement();
            motion.Slide(drift, 240, 90);
            motion.Fade(element, 0.25, 0);
            var landed = 0;
            motion.Play(() =>
            {
                Equal(0d, drift.Y, "landed drift must be local zero, not Stop's original 240");
                Equal(1d, element.Opacity, "landed opacity must be restored");
                landed++;
            });
            Board(motion).Complete();
            Equal(1, landed, "natural landed once");
        });
        Case("motion/duplicate-captured-completion-is-inert", () =>
        {
            var motion = new HomeFoldMotion();
            motion.Slide(new TranslateTransform(), 240, 0);
            var landed = 0;
            motion.Play(() => landed++);
            var completion = Board(motion).CaptureCompletion();
            completion();
            completion();
            Equal(1, landed, "captured Completed must land once");
            Equal(1, Board(motion).StopCount, "captured Completed must Stop once");
        });
        Case("motion/cancel-rejects-already-queued-completion", () =>
        {
            var motion = new HomeFoldMotion();
            var drift = new TranslateTransform();
            motion.Slide(drift, 240, 0);
            var landed = 0;
            motion.Play(() => landed++);
            var completion = Board(motion).CaptureCompletion();
            motion.Stop();
            drift.Y = 17;
            completion();
            Equal(0, landed, "cancelled trip must not hand back later");
            Equal(17d, drift.Y, "old completion must not reset a newer local value");
            Equal(1, Board(motion).StopCount, "old callback must not call Stop again");
        });
        Case("motion/repeated-cancel-does-not-stop-new-values", () =>
        {
            var motion = new HomeFoldMotion();
            var drift = new TranslateTransform();
            motion.Slide(drift, 240, 0);
            motion.Play();
            motion.Stop();
            drift.Y = 23;
            motion.Stop();
            Equal(23d, drift.Y, "repeat cancellation must be inert");
            Equal(1, Board(motion).StopCount, "one trip has one Stop");
        });
        Case("motion/cancel-before-play-cannot-restart-trip", () =>
        {
            var motion = new HomeFoldMotion();
            motion.Slide(new TranslateTransform(), 240, 0);
            motion.Stop();
            motion.Play();
            Equal(0, Board(motion).BeginCount, "cancelled plan must not Begin");
        });
        Case("motion/begin-failure-cleans-values-and-handler", () =>
        {
            var motion = new HomeFoldMotion();
            var drift = new TranslateTransform();
            var element = new FrameworkElement();
            motion.Slide(drift, 240, 0);
            motion.Fade(element, 0, 1);
            Board(motion).ThrowOnBegin = true;
            Throws(() => motion.Play());
            Equal(0d, drift.Y, "failed Begin must settle local drift");
            Equal(1d, element.Opacity, "failed Begin must restore local opacity");
            Equal(0, Board(motion).HandlerCount, "failed Begin must detach Completed");
            Equal(1, Board(motion).StopCount, "failed Begin must release framework values");
        });
        Case("motion/cancel-detaches-completed", () =>
        {
            var motion = new HomeFoldMotion();
            motion.Slide(new TranslateTransform(), 240, 0);
            motion.Play();
            motion.Stop();
            Equal(0, Board(motion).HandlerCount, "Stop must detach event owner");
        });
        Case("motion/natural-completion-detaches-completed", () =>
        {
            var motion = new HomeFoldMotion();
            motion.Slide(new TranslateTransform(), 240, 0);
            motion.Play();
            Board(motion).Complete();
            Equal(0, Board(motion).HandlerCount, "natural completion must detach event owner");
        });
        Case("motion/empty-trip-lands-without-framework-begin", () =>
        {
            var motion = new HomeFoldMotion();
            var landed = 0;
            motion.Play(() => landed++);
            Equal(1, landed, "empty plan lands synchronously");
            Equal(0, Board(motion).BeginCount, "empty plan has no animation clock");
        });
        Case("motion/cancelled-empty-trip-does-not-land", () =>
        {
            var motion = new HomeFoldMotion();
            motion.Stop();
            var landed = 0;
            motion.Play(() => landed++);
            Equal(0, landed, "cancelled empty plan must not run landed");
        });
        Case("motion/foreign-transform-not-replaced", () =>
        {
            var transform = new MatrixTransform();
            var element = new FrameworkElement { RenderTransform = transform };
            Check(HomeFoldMotion.DriftOf(element) is null, "foreign transform rejects motion");
            Check(ReferenceEquals(transform, element.RenderTransform), "foreign transform is preserved");
        });
        Case("motion/find-ignores-collapsed-carrier", () =>
        {
            var carrier = new FrameworkElement { Visibility = Visibility.Collapsed };
            carrier.TestChildren.Add(new ShelfStrip());
            Check(HomeFoldMotion.Find<ShelfStrip>(carrier) is null, "collapsed subtree is not a layout carrier");
        });
    }

    private static void RegisterCaptionGeometry()
    {
        Case("poster/fold-caption-prefers-episode-subtitle-and-falls-back-to-title", () =>
        {
            var card = new PosterCard();
            Equal(100d, card.FoldCaptionBottomIn(card)!.Value, "episode row protects its real subtitle bottom");
            card.SourceLine.TestTop = 500;
            Equal(100d, card.FoldCaptionBottomIn(card)!.Value, "account/source text does not redefine the episode line");
            card.SubLine.Visibility = Visibility.Collapsed;
            Equal(76d, card.FoldCaptionBottomIn(card)!.Value, "a hidden subtitle protects the title instead");
            card.SubLine.Visibility = Visibility.Visible;
            card.SubLine.Text = "  \t";
            Equal(76d, card.FoldCaptionBottomIn(card)!.Value, "an empty subtitle also uses the laid-out title");
            card.SubLine.Text = "S01E07 - Episode 7";
            card.SubLine.ActualHeight = 0;
            Check(card.FoldCaptionBottomIn(card) is null, "an existing episode line waits until its actual height is ready");
            card.SubLine.Visibility = Visibility.Collapsed;
            card.TitleLine.Text = "";
            Check(card.FoldCaptionBottomIn(card) is null, "no visible caption cannot become a guessed bound");
        });
        Case("poster/fold-caption-ignores-hover-press-and-ancestor-animation", () =>
        {
            var space = new FrameworkElement();
            var ancestor = new FrameworkElement
            {
                TestParent = space,
                RenderTransform = new TranslateTransform { Y = 92 }
            };
            var card = new PosterCard
            {
                TestTop = 140,
                TestParent = ancestor,
                RenderTransform = new TranslateTransform { Y = -35 }
            };
            var rootMotion = (CompositeTransform)card.Root.RenderTransform!;
            rootMotion.ScaleY = 1.4;
            rootMotion.TranslateY = 120;
            rootMotion.CenterY = 50;
            Equal(240d, card.FoldCaptionBottomIn(space)!.Value, "only the stable card top and Root-local text height count");
            Equal(-35d, ((TranslateTransform)card.RenderTransform!).Y, "measurement cannot stop the card animation");
            Equal(1.4, rootMotion.ScaleY, "measurement cannot reset hover scaling");
            Equal(120d, rootMotion.TranslateY, "measurement cannot reset press/removal translation");
            card.TestTop = double.NaN;
            Check(card.FoldCaptionBottomIn(space) is null, "non-finite layout remains unmeasurable");
        });
        Case("page/scrolling-unrelated-shelves-does-not-force-layout", () =>
        {
            var scene = new Scene();
            scene.Page.ViewModel.LibraryPlacement = HomeLibraryPlacement.Auto;
            scene.Page.UpdateFold();
            scene.Drain();
            var before = scene.Page.ForcedLayouts;
            var other = scene.Page.ShelfRepeater.Elements[2].TestChildren.OfType<ShelfStrip>().Single().RealizedCards.Single();
            other.TitleLine.RaiseLoaded();
            scene.Drain();
            other.SubLine.RaiseSizeChanged();
            scene.Drain();
            Equal(before, scene.Page.ForcedLayouts, "recycling a different library cannot remeasure the whole page");
        });
        Case("page/recycled-caption-data-rechecks-without-any-outer-resize", () =>
        {
            HomeMotion.AnimationsEnabled = false;
            var scene = new Scene();
            scene.Page.ViewModel.LibraryPlacement = HomeLibraryPlacement.Auto;
            scene.Page.UpdateFold();
            scene.AssertFlowOnly();
            scene.ResumeCard.SubLine.TestTop = 130;
            var visit = scene.ResumeCard.CardVisit;
            scene.ResumeCard.LoadActions();
            scene.ResumeCard.WatchedGlyphs.Opacity = scene.ResumeCard.FavoriteGlyphs.Opacity = 0.5;
            scene.ResumeCard.ChangeCard();
            Equal(visit + 1, scene.ResumeCard.CardVisit, "rebinding retires feedback from the previous item");
            Equal(1d, scene.ResumeCard.WatchedGlyphs.Opacity, "recycling stops watched feedback");
            Equal(1d, scene.ResumeCard.FavoriteGlyphs.Opacity, "recycling stops favorite feedback");
            Equal(1, scene.Page.DispatcherQueue!.PendingCount, "production CardChanged publishes a geometry wakeup");
            scene.Drain();
            scene.AssertOverlayOnly();
        });
        foreach (var lineName in new[] { "TitleLine", "SubLine" })
            foreach (var loaded in new[] { true, false })
                Case($"page/caption-only-{lineName}-{(loaded ? "loaded" : "size")}-wakeup-rechecks-unchanged-outer-layout", () =>
                {
                    HomeMotion.AnimationsEnabled = false;
                    var scene = new Scene();
                    scene.Page.ViewModel.LibraryPlacement = HomeLibraryPlacement.Auto;
                    var rowHeight = scene.FillerRow.ActualHeight;
                    var viewportHeight = scene.Page.Scroller.ActualHeight;
                    var watched = lineName == "SubLine" ? scene.ResumeCard.SubLine : scene.ResumeCard.TitleLine;
                    if (lineName == "TitleLine") scene.ResumeCard.SubLine.Visibility = Visibility.Collapsed;
                    watched.ActualHeight = 0;
                    scene.Page.UpdateFold();
                    scene.AssertFlowOnly();
                    watched.ActualHeight = 18;
                    watched.TestTop = 130;
                    if (loaded) watched.RaiseLoaded();
                    else watched.RaiseSizeChanged();
                    Equal(1, scene.Page.DispatcherQueue!.PendingCount, "real caption XAML events reach the real page scheduler");
                    scene.Drain();
                    Check(scene.Page.ViewModel.LibraryOnBanner, "a newly measured caption near the bottom must move up immediately");
                    scene.AssertOverlayOnly();
                    Equal(rowHeight, scene.FillerRow.ActualHeight, "the outer row did not resize");
                    Equal(viewportHeight, scene.Page.Scroller.ActualHeight, "the viewport did not resize");
                    scene.Page.Release();
                    watched.RaiseSizeChanged();
                    Equal(0, scene.Page.DispatcherQueue.PendingCount, "late caption notifications cannot resurrect a released page");
                });
    }

    private static void RegisterPage()
    {
        foreach (var preference in new[] { HomeLibraryPlacement.Auto, HomeLibraryPlacement.OnCarousel })
            foreach (var width in new[] { 848d, 1120d })
                Case($"page/store-keeps-library-below/{preference}/{width}", () =>
                {
                    var scene = new Scene();
                    scene.Page.ViewModel.LibraryPlacement = preference;
                    scene.Page.Banner.Layout = CarouselLayout.Store;
                    scene.Page.Banner.ActualWidth = width;
                    foreach (var height in new[] { 560d, 900d, 300d })
                    {
                        scene.Page.Scroller.ActualHeight = height;
                        scene.Page.UpdateFold();
                        Check(!scene.Page.ViewModel.LibraryOnBanner, "store ignores saved auto/on-carousel preference");
                        scene.AssertFlowOnly();
                    }
                    Equal(preference, scene.Page.ViewModel.LibraryPlacement, "store does not overwrite saved placement");
                    Equal(0, Storyboard.Created.Count, "store cannot start a fold trip");
                });
        Case("page/store-switch-cancels-current-fold-and-retains-full-preference", () =>
        {
            var scene = new Scene();
            var old = scene.Start(true);
            var captured = Board(old).CaptureCompletion();
            Check(scene.Page.ViewModel.LibraryOnBanner, "full layout is on the carousel before switch");
            scene.Page.Banner.Layout = CarouselLayout.Store;
            scene.Page.UpdateFold();
            Check(!scene.Page.ViewModel.LibraryOnBanner, "store switch settles before fold throttle expires");
            Check(scene.Page.MainMotion is null && scene.Page.LateMotion is null, "store cancels both fold owners");
            scene.AssertFlowOnly();
            scene.Drain();
            captured();
            scene.AssertFlowOnly();
            Equal(HomeLibraryPlacement.OnCarousel, scene.Page.ViewModel.LibraryPlacement, "saved preference survives store");
            scene.Page.Banner.Layout = CarouselLayout.Full;
            scene.Page.UpdateFold();
            Check(scene.Page.ViewModel.LibraryOnBanner, "full layout restores the saved on-carousel preference");
        });
        Case("page/store-and-disabled-banner-clear-overlay-without-live-layout-or-images", () =>
        {
            foreach (var store in new[] { false, true })
            {
                var scene = new Scene(initialOn: true);
                scene.Page.ViewModel.LibraryPlacement = HomeLibraryPlacement.OnCarousel;
                scene.Page.Banner.Layout = store ? CarouselLayout.Store : CarouselLayout.Full;
                scene.Page.Ui.ShowHomeBanner = store;
                scene.Page.Banner.Visibility = Visibility.Collapsed;
                scene.Page.ViewModel.Slides.Clear();
                scene.Page.XamlRoot = null;
                scene.Page.SetPlayerLayer(true);
                scene.Page.UpdateFold();
                Check(!scene.Page.ViewModel.LibraryOnBanner, "mode change does not wait for player or layout readiness");
                scene.AssertFlowOnly();
                Equal(HomeLibraryPlacement.OnCarousel, scene.Page.ViewModel.LibraryPlacement, "hidden carousel does not erase preference");
            }
        });
        foreach (var (name, offsets) in new (string, double[])[]
        {
            ("down-stop-up", [0, 150, 150, 134, 0]),
            ("jitter", [.. Enumerable.Range(1, 24).Select(i => (double)i), 23, 22, 24, 21, 23,
                .. Enumerable.Range(12, 12).Reverse().Select(i => (double)i), 13, 14, 12, 15, 13, 24]),
            ("horizontal", [.. Enumerable.Repeat(200d, 20), 190, 199, 203]),
            ("deep-return", [600, 600, 620, 620]),
            ("change-direction", [0, 300, 300, 600, 400, 400]),
            ("outside-and-invalid", [0, 300, double.NaN, double.PositiveInfinity, 0.25, -8, 1, 0])
        })
        {
            Case("page/header-real-scroll-" + name, () =>
            {
                var page = new HomePage();
                page.RaiseLoaded();
                var paints = page.TitlePaints;
                Check(paints > 0, "首帧必须通知外壳标题状态");
                foreach (var offset in offsets)
                {
                    page.ScrollHeader(offset);
                    Equal(TitleStrip.Plain, page.CurrentTitle, "主页标题保持普通墨色");
                    Equal(paints, page.TitlePaints, "滚动不重复发出标题通知");
                    Equal(0, page.Scroller.Requests.Count, "没有恢复请求时不改变滚动位置");
                }
                page.Release();
                paints = page.TitlePaints;
                page.ScrollHeader(240);
                Equal(paints, page.TitlePaints, "离页后不得修改外壳标题");
            });
        }
        Case("page/store-header-stays-top-when-scrolling-and-appearance-sync-does-not-layout", () =>
        {
            var page = new HomePage();
            page.ScrollHeader(240);
            page.ScrollHeader(228);
            Equal(TitleStrip.Plain, page.CurrentTitle, "2026-12-21 沉浸退役后商店主页顶部始终可见");
            var layoutCalls = 0;
            page.TestLayout = () => layoutCalls++;
            page.NotifyAppearance(page.Ui);
            Equal(0, layoutCalls, "外观同步不强制重排");
            page.TestLayout = null;
            page.ScrollHeader(118);
            page.ScrollHeader(240);
            page.ScrollHeader(228);
            Equal(TitleStrip.Plain, page.CurrentTitle, "商店滚动不隐藏页眉");
        });
        Case("page/appearance-notification-leaves-scroll-offset-and-store-header-usable", () =>
        {
            var page = new HomePage();
            page.Scroller.VerticalOffset = 118;
            page.NotifyAppearance(page.Ui);
            Equal(118d, page.Scroller.VerticalOffset, "store appearance sync leaves offset untouched");
            page.ScrollHeader(228);
            Equal(TitleStrip.Plain, page.CurrentTitle, "scroll after notification keeps store header");
            page.ScrollHeader(240);
            Equal(TitleStrip.Plain, page.CurrentTitle, "store scroll never hides header");
        });
        Case("page/appearance-notification-from-foreign-settings-or-released-page-is-ignored", () =>
        {
            var page = new HomePage();
            var layoutCalls = 0;
            page.TestLayout = () => layoutCalls++;
            page.NotifyAppearance(new());
            Equal(0, layoutCalls, "foreign settings cannot reflow this page");
            var releasedUi = page.Ui;
            page.Release();
            page.NotifyAppearance(releasedUi);
            Equal(TitleStrip.Plain, page.CurrentTitle, "released page stays at top");
            var refreshes = page.TitlePaints;
            page.ScrollHeader(300);
            Equal(refreshes, page.TitlePaints, "released page cannot publish header");
        });
        Case("page/release-settles-entrance-before-cached-return-without-unloaded", () =>
        {
            var page = new HomePage();
            var drift = new TranslateTransform();
            var row = new FrameworkElement { RenderTransform = drift };
            page.ShelfRepeater.Elements[0] = row;
            page.RaiseLoaded();
            Equal(1, page.EntranceCalls, "cold visit enters");
            row.Opacity = 0.4;
            drift.Y = 12;
            page.Release();
            Equal(1d, row.Opacity, "cached row must be opaque before Unloaded");
            Equal(0d, drift.Y, "cached row cannot retain entrance offset");
        });
        Case("page/first-scroll-reveals-pending-shelves", () =>
        {
            var page = new HomePage();
            var drift = new TranslateTransform();
            var row = new FrameworkElement { RenderTransform = drift };
            page.ShelfRepeater.Elements[8] = row;
            page.RaiseLoaded();
            row.Opacity = 0;
            drift.Y = 20;
            page.ScrollHeader(0);
            Equal(0d, row.Opacity, "initial layout preserves entrance");
            page.ScrollHeader(2400);
            Equal(1d, row.Opacity, "fast scrolling cannot leave a pending row transparent");
            Equal(0d, drift.Y, "the placeholder must be at its final position");
            page.ScrollHeader(100);
            Equal(1d, row.Opacity, "reversing direction keeps the shelf visible");
        });
        Case("page/scrolling-stable-header-does-not-refresh-shell", () =>
        {
            var page = new HomePage();
            page.RaiseLoaded();
            var before = page.TitlePaints;
            foreach (var offset in new[] { 120, 480, 2400, 600, 240, 0 }) page.ScrollHeader(offset);
            Equal(TitleStrip.Plain, page.CurrentTitle, "store header stays visible");
            Equal(before, page.TitlePaints, "constant header cannot remeasure title bar on every scroll");
        });
        Case("page/store-header-real-events-ignore-appearance-and-release", () =>
        {
            var page = new HomePage();
            page.ScrollHeader(200);
            Equal(TitleStrip.Plain, page.CurrentTitle, "store header stays top on down scroll");
            page.TestLayout = () => throw new InvalidOperationException("same-mode notification forced a layout");
            page.NotifyAppearance(page.Ui);
            Equal(TitleStrip.Plain, page.CurrentTitle, "same-mode appearance preserves store header");
            page.TestLayout = null;
            page.ScrollHeader(180);
            Equal(TitleStrip.Plain, page.CurrentTitle, "store header stays top on up scroll");
            var releasedUi = page.Ui;
            page.Release();
            Equal(TitleStrip.Plain, page.CurrentTitle, "release keeps top state");
            var refreshes = page.TitlePaints;
            page.ScrollHeader(400);
            page.NotifyAppearance(releasedUi);
            Equal(refreshes, page.TitlePaints, "late events cannot publish to shell");
        });
        Case("page/header-restore-correlations-ignore-old-completion-and-resume-user-scroll", () =>
        {
            var page = new HomePage();
            page.SetPendingHeaderRestore(500);
            page.ScrollHeader(100);
            Equal(TitleStrip.Plain, page.CurrentTitle, "pending restore keeps store header visible");
            page.SetPendingHeaderRestore(null);
            var paints = page.TitlePaints;
            page.BeginHeaderRestore(500);
            page.ScrollHeader(500);
            page.CompleteHeaderRestore(0);
            Check(page.RestoringHeader, "old completion does not end this restore");
            page.ScrollHeader(550);
            Equal(TitleStrip.Plain, page.CurrentTitle, "restore keeps store header visible");
            page.CompleteHeaderRestore(1);
            Check(page.RestoringHeader, "completion alone does not end the layout period");
            page.ExpireHeaderRestore();
            Check(!page.RestoringHeader, "finite layout period ends restore");
            Equal(paints, page.TitlePaints, "恢复开始、完成和超时都不重画标题");
            page.ScrollHeader(580);
            Equal(TitleStrip.Plain, page.CurrentTitle, "store header remains visible after user scroll");
            page.FocusHeaderScroll();
            Check(page.Scroller.FocusedSelf && !page.Scroller.IsTabStop, "viewport takes focus and restores tab order");
            Equal(580d, page.Scroller.VerticalOffset, "focus helper issues no scrolling");
            page.ScrollHeader(0);
            Equal(TitleStrip.Plain, page.CurrentTitle, "top is transparent");
        });
        Case("page/header-return-completion-at-wrong-offset-retries-with-original-target", () =>
        {
            var page = new HomePage();
            page.BeginHeaderRestore(300);
            Equal(300d, page.Scroller.Requests.Single().Offset, "initial requested position");
            page.CompleteHeaderRestore(1);
            Equal(2, page.Scroller.Requests.Count, "completed request at zero is repaired");
            Equal(300d, page.Scroller.Requests.Last().Offset, "original target survives completion");
            page.ScrollHeader(300);
            page.CompleteHeaderRestore(2);
            page.ScrollHeader(0);
            Equal(3, page.Scroller.Requests.Count, "late focus movement is repaired during layout");
            page.ScrollHeader(300);
            page.CompleteHeaderRestore(3);
            page.ExpireHeaderRestore();
            Equal(0, page.Scroller.HandlerCount, "layout completion releases user-input handlers");
            page.ScrollHeader(120);
            Equal(3, page.Scroller.Requests.Count, "user remains free after layout period");
        });
        Case("page/header-return-keeps-target-through-clamped-extent-and-ignores-sync-old-completion", () =>
        {
            var page = new HomePage();
            page.Scroller.ScrollableHeight = 100;
            page.BeginHeaderRestore(300);
            Equal(100d, page.Scroller.Requests.Single().Offset, "initial request clamps to current extent");
            page.ScrollHeader(100);
            page.CompleteHeaderRestore(1);
            page.Scroller.BeforeScrollRequest = () => page.CompleteHeaderRestore(1);
            page.Scroller.ScrollableHeight = 1000;
            page.TickHeaderRestore();
            Equal(2, page.Scroller.Requests.Count, "extent recovery submits one request despite old completion");
            Equal(300d, page.Scroller.Requests.Last().Offset, "extent recovery uses original position");
            page.Release();
            Equal(0, page.Scroller.HandlerCount, "leave detaches input handlers");
            page.TickHeaderRestore();
            page.CompleteHeaderRestore(2);
            Equal(2, page.Scroller.Requests.Count, "late callbacks after leave cannot scroll");
        });
        Case("page/header-return-releases-for-pointer-navigation-key-and-native-interaction", () =>
        {
            foreach (var kind in new[] { "wheel", "pointer", "key", "interaction" })
            {
                var page = new HomePage();
                page.BeginHeaderRestore(300);
                if (kind == "wheel" || kind == "pointer")
                    page.Scroller.Raise(kind == "wheel" ? UIElement.PointerWheelChangedEvent : UIElement.PointerPressedEvent,
                        new Microsoft.UI.Xaml.Input.PointerRoutedEventArgs());
                else if (kind == "key")
                    page.Scroller.Raise(UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyRoutedEventArgs
                    { Key = Windows.System.VirtualKey.Down });
                else
                {
                    page.Scroller.State = Microsoft.UI.Xaml.Controls.ScrollingInteractionState.Interaction;
                    page.ScrollHeader(120);
                }
                Check(!page.RestoringHeader, kind + " immediately takes over");
                Equal(0, page.Scroller.HandlerCount, kind + " detaches input handlers");
                page.TickHeaderRestore();
                page.CompleteHeaderRestore(1);
                Equal(1, page.Scroller.Requests.Count, kind + " receives no late restoration");
            }
        });
        Case("page/carousel-store-insets-cap-and-empty-state-without-replacing-slides", () =>
        {
            var page = new HomePage();
            var slides = page.ViewModel.Slides;
            page.ApplyCarousel();
            Equal(new Thickness(35, 20, 35, 0), page.BannerZone.Margin, "store insets");
            Equal(35d, page.Overlay.Padding.Left, "store shelf left inset");
            Equal(35d, page.Overlay.Padding.Right, "store shelf right inset");
            page.ActualWidth = 2560;
            page.ApplyCarousel();
            Equal(new Thickness(350, 20, 350, 0), page.BannerZone.Margin, "store caps the carousel at 1860");
            Equal(new Thickness(350, 0, 350, 0), page.Overlay.Padding, "store caps the shelves at 1860");
            page.ActualWidth = 1422;
            page.ApplyCarousel();
            Equal(new Thickness(35, 20, 35, 0), page.BannerZone.Margin, "store returns to ordinary window insets below the cap");
            Equal(new CornerRadius(16), page.BannerCard.CornerRadius, "store corners");
            Equal(0d, page.Scroller.Margin.Top, "store leaves caption room");
            Equal(24d, page.LibraryOverlay.Margin.Left, "store overlay inset");
            Equal(TitleStrip.Plain, page.CurrentTitle, "store caption ink");
            // 2026-12-21 沉浸模式退役：轮播不再有通栏分支，外观通知与空轮播都留在商店圆角留白这一档。
            page.Banner.Visibility = Visibility.Collapsed;
            page.ApplyCarousel();
            Equal(20d, page.BannerZone.Margin.Top, "empty carousel keeps store top inset");
            Equal(0d, page.Scroller.Margin.Top, "store never extends through caption");
            Equal(TitleStrip.Plain, page.CurrentTitle, "empty carousel uses plain ink");
            page.Banner.Visibility = Visibility.Visible;
            page.ApplyCarousel();
            Equal(new Thickness(35, 20, 35, 0), page.BannerZone.Margin, "carousel return restores store insets");
            Equal(new CornerRadius(16), page.BannerCard.CornerRadius, "store corners");
            page.NotifyAppearance(new Momoka.Configuration.UiSettings());
            Equal(new Thickness(35, 20, 35, 0), page.BannerZone.Margin, "foreign settings cannot reflow page");
            page.NotifyAppearance(page.Ui);
            Equal(new Thickness(35, 20, 35, 0), page.BannerZone.Margin, "same page stays store");
            Check(ReferenceEquals(slides, page.ViewModel.Slides), "appearance sync does not replace carousel data");
            page.Release();
            page.NotifyAppearance(new Momoka.Configuration.UiSettings());
            Equal(0d, page.Scroller.Margin.Top, "released page rejects late appearance");
            page.BannerZone.Margin = new Thickness(9);
            page.ApplyCarousel();
            Equal(new Thickness(9), page.BannerZone.Margin, "released page ignores late banner layout callbacks");
        });
        Case("page/window-root-change-resizes-store-carousel-until-unloaded", () =>
        {
            var page = new HomePage { ActualWidth = 850 };
            var root = page.XamlRoot!;
            page.ApplyCarousel();
            page.SuppressShelfEntrance();
            page.RaiseLoaded();
            Equal(1, root.ChangeSubscribers, "loaded page listens to its window");
            Equal(0, page.EntranceCalls, "restored shelves stay in place while the page subscribes");

            root.Resize(719, 900);
            Equal(new Thickness(25, 20, 25, 0), page.BannerZone.Margin, "compact window updates the carousel before page width changes");
            Equal(25d, page.Overlay.Padding.Left, "shelves follow the carousel inset");
            Equal(25d, page.Overlay.Padding.Right, "shelves keep symmetric window insets");
            root.Resize(720, 900);
            Equal(new Thickness(35, 20, 35, 0), page.BannerZone.Margin, "ordinary window restores the wider inset");

            page.Release();
            root.Resize(719, 900);
            Equal(new Thickness(35, 20, 35, 0), page.BannerZone.Margin, "released page rejects a resize before unload");
            page.XamlRoot = null;
            page.RaiseUnloaded();
            Equal(0, root.ChangeSubscribers, "unload detaches the captured window after the current root is cleared");
        });
        Case("page/store-carousel-leaves-corners-to-its-own-cards", () =>
        {
            // 2026-12-01 商店版式重做：翻页圆键骑在主卡左右沿上，外圈 BannerCard 不再剪，圆角剪在主卡自己那层。
            var page = new HomePage();
            page.Banner.Layout = CarouselLayout.Store;
            page.ApplyCarousel();
            Equal(new CornerRadius(0), page.BannerCard.CornerRadius, "store layout leaves the outer card unclipped");
            Equal(new CornerRadius(16), page.Banner.CardCornerRadius, "store layout still rounds the hero card");
            Check(HomePage.StoreCornersHold(CarouselLayout.Store, page.BannerCard.CornerRadius, page.Banner.CardCornerRadius),
                "store corner reading accepts the hero-card corners");
            Check(!HomePage.StoreCornersHold(CarouselLayout.Store, new CornerRadius(16), page.Banner.CardCornerRadius),
                "store corner reading rejects an outer clip that would cut the paging keys");
            Check(!HomePage.StoreCornersHold(CarouselLayout.Store, new CornerRadius(0), new CornerRadius(0)),
                "store corner reading rejects a square hero card");

            page.Banner.Layout = CarouselLayout.Full;
            page.ApplyCarousel();
            Equal(new CornerRadius(16), page.BannerCard.CornerRadius, "full layout clips the outer card again");
            Check(HomePage.StoreCornersHold(CarouselLayout.Full, page.BannerCard.CornerRadius, page.Banner.CardCornerRadius),
                "full corner reading accepts the outer clip");
            Check(!HomePage.StoreCornersHold(CarouselLayout.Full, new CornerRadius(0), new CornerRadius(16)),
                "full corner reading rejects a missing outer clip");

            page.Banner.Layout = CarouselLayout.Store;
            page.NotifyAppearance(page.Ui);
            Equal(new CornerRadius(0), page.BannerCard.CornerRadius, "store keeps outer card unclipped");
            Equal(new CornerRadius(16), page.Banner.CardCornerRadius, "store keeps the rounded hero card");
        });
        Case("page/auto-moves-before-resume-caption-is-clipped", () =>
        {
            HomeMotion.AnimationsEnabled = false;
            var scene = new Scene();
            scene.Page.ViewModel.LibraryPlacement = HomeLibraryPlacement.Auto;
            scene.Page.Scroller.ActualHeight = 864;
            scene.Page.UpdateFold();
            Check(scene.Page.ViewModel.LibraryOnBanner,
                "resume caption bottom 860 is within the 8 DIP guard even though the library bottom 760 fits");
            scene.AssertOverlayOnly();
        });
        Case("page/auto-measures-resume-caption-instead-of-library-row-bottom", () =>
        {
            var scene = new Scene();
            Equal(860d, scene.Page.ReadCoversLine()!.Value.Line, "threshold is the measured resume text line");
            scene.LibraryRow.ActualHeight = 480;
            Equal(860d, scene.Page.ReadCoversLine()!.Value.Line, "unrelated library row bottom does not replace the caption");
            scene.ResumeCard.SourceLine.TestTop = 400;
            scene.ResumeCard.SourceLine.ActualHeight = 80;
            Equal(860d, scene.Page.ReadCoversLine()!.Value.Line, "the extra account line is outside the episode caption threshold");
        });
        Case("page/auto-caption-guard-has-an-exact-eight-dip-boundary", () =>
        {
            foreach (var (viewport, expected) in new[] { (868.01, false), (868d, true), (860d, true), (840d, true) })
            {
                HomeMotion.AnimationsEnabled = false;
                var scene = new Scene();
                scene.Page.ViewModel.LibraryPlacement = HomeLibraryPlacement.Auto;
                scene.Page.Scroller.ActualHeight = viewport;
                scene.Page.UpdateFold();
                Equal(expected, scene.Page.ViewModel.LibraryOnBanner, "only the measured text line and eight DIP guard choose Auto");
            }
        });
        Case("page/auto-caption-threshold-does-not-use-width-or-natural-banner-height", () =>
        {
            foreach (var width in new[] { 640d, 1280d, 2400d })
                foreach (var naturalHeight in new[] { 200d, 900d, 1600d })
                {
                    HomeMotion.AnimationsEnabled = false;
                    var scene = new Scene();
                    scene.Page.ViewModel.LibraryPlacement = HomeLibraryPlacement.Auto;
                    scene.Page.Banner.ActualWidth = width;
                    scene.Page.Banner.NaturalBandHeight = naturalHeight;
                    scene.Page.Scroller.ActualHeight = 864;
                    scene.Page.UpdateFold();
                    Check(scene.Page.ViewModel.LibraryOnBanner, "matching caption clipping always moves the library up");
                }
        });
        Case("page/auto-folded-and-flow-layouts-reconstruct-the-same-caption-line", () =>
        {
            HomeMotion.AnimationsEnabled = false;
            var scene = new Scene();
            var stable = scene.Page.ReadCoversLine()!.Value.Line;
            scene.Page.ViewModel.LibraryPlacement = HomeLibraryPlacement.Auto;
            scene.Page.Scroller.ActualHeight = stable + 4;
            scene.Page.UpdateFold();
            scene.Drain();
            for (var pass = 0; pass < 4; pass++)
            {
                scene.Page.ExpireSettle();
                Equal(stable, scene.Page.ReadCoversLine()!.Value.Line, "fold restores the removed row and native row gap exactly once");
                scene.Page.UpdateFold();
                scene.AssertOverlayOnly();
            }
            scene.Page.ExpireSettle();
            scene.Page.Scroller.ActualHeight = stable + 20;
            scene.Page.UpdateFold();
            scene.Drain();
            scene.AssertFlowOnly();
            Equal(stable, scene.Page.ReadCoversLine()!.Value.Line, "returning to flow keeps the original caption line");
        });
        Case("page/auto-uses-lowest-realized-caption-in-the-resume-shelf", () =>
        {
            var scene = new Scene();
            var second = new PosterCard { TestTop = -72, TestParent = scene.FillerStrip };
            scene.FillerStrip.RealizedCards.Add(second);
            Equal(888d, scene.Page.ReadCoversLine()!.Value.Line, "all realized captions must fit rather than only the first card");
            scene.FillerStrip.RealizedCards.Reverse();
            Equal(888d, scene.Page.ReadCoversLine()!.Value.Line, "realization order cannot move the threshold");
        });
        Case("page/auto-cold-overlay-calibrates-in-flow-and-rechecks-once", () =>
        {
            HomeMotion.AnimationsEnabled = false;
            var scene = new Scene(initialOn: true);
            scene.Page.ViewModel.LibraryPlacement = HomeLibraryPlacement.Auto;
            scene.Page.Scroller.ActualHeight = 864;
            scene.Page.UpdateFold();
            scene.AssertFlowOnly();
            Check(scene.Page.DispatcherQueue!.PendingCount > 0, "cold cache explicitly queues a measurement after returning to flow");
            scene.Page.ExpireSettle();
            scene.Drain();
            scene.AssertOverlayOnly();
            Equal(860d, scene.Page.ReadCoversLine()!.Value.Line, "flow calibration restores the exact caption line");
        });
        Case("page/auto-flow-waits-for-the-library-height-before-removing-it", () =>
        {
            HomeMotion.AnimationsEnabled = false;
            var scene = new Scene();
            scene.Page.ViewModel.LibraryPlacement = HomeLibraryPlacement.Auto;
            scene.Page.Scroller.ActualHeight = 864;
            scene.LibraryRow.ActualHeight = 0;
            Check(scene.Page.ReadCoversLine() is null, "ready caption cannot replace an unmeasured library row");
            scene.Page.UpdateFold();
            scene.AssertFlowOnly();
            scene.LibraryRow.ActualHeight = 240;
            scene.LibraryRow.TestChildren.OfType<ShelfStrip>().Single().ActualHeight = 0;
            Check(scene.Page.ReadCoversLine() is null, "the strip must be ready for a stable removed height");
            scene.LibraryRow.TestChildren.OfType<ShelfStrip>().Single().ActualHeight = 180;
            scene.Page.UpdateFold();
            scene.AssertOverlayOnly();
        });
        Case("page/auto-overlay-cannot-borrow-the-previous-library-height", () =>
        {
            HomeMotion.AnimationsEnabled = false;
            var scene = new Scene();
            scene.Page.ReadCoversLine();
            scene.Change(true);
            scene.Page.ViewModel.LibraryShelf = new CardShelf();
            Equal((0d, false), scene.Page.ReadCoversLine()!.Value, "a different library must obtain its own flow measurement");
        });
        Case("page/mixed-fold-keeps-the-caption-line-only-for-the-same-shelves", () =>
        {
            HomeMotion.AnimationsEnabled = false;
            var subscription = new MoviePilotHomeRow { RowHeight = 120 };
            var scene = new Scene(subscription: subscription);
            scene.AssertFlowOnly();
            Check(scene.Page.HomeRows.SequenceEqual([scene.Library, subscription, scene.Filler, scene.Below]),
                "subscription must precede the measured resume shelf");
            var before = scene.Page.ReadCoversLine()!.Value;
            Equal((984d, true), before, "the caption includes the subscription row and its gap");
            scene.Change(true);
            scene.Drain();
            scene.AssertOverlayOnly();
            Check(scene.Page.HomeRows.SequenceEqual([subscription, scene.Filler, scene.Below]),
                "only the library moves to the overlay");
            Equal(before, scene.Page.ReadCoversLine()!.Value, "the two placements must yield the same caption line");

            // A settings reload can give the same key to a new target. The previous measurement no longer applies.
            scene.Page.HomeRows[1] = new CardShelf { HomeKey = HomeLayout.Resume };
            Equal((0d, false), scene.Page.ReadCoversLine()!.Value, "a replacement target must not reuse the old calibration");
            scene.Change(false);
            scene.Drain();
            scene.AssertFlowOnly();
            Equal(before, scene.Page.ReadCoversLine()!.Value, "returning to flow measures the mixed layout again");
        });
        Case("page/auto-overlay-strip-height-change-updates-the-default-caption-line", () =>
        {
            HomeMotion.AnimationsEnabled = false;
            var scene = new Scene();
            scene.Page.ReadCoversLine();
            scene.Change(true);
            scene.OverlayStrip.ActualHeight += 32;
            for (var pass = 0; pass < 3; pass++)
                Equal(892d, scene.Page.ReadCoversLine()!.Value.Line, "current strip size changes the removed row height without accumulating");
        });
        Case("page/auto-caption-header-change-calibrates-once-with-current-layout", () =>
        {
            HomeMotion.AnimationsEnabled = false;
            var scene = new Scene();
            scene.Page.ReadCoversLine();
            scene.Change(true);
            scene.FillerRow.TestChildren.OfType<ShelfHead>().Single().ActualHeight += 6;
            Equal((0d, false), scene.Page.ReadCoversLine()!.Value, "changed typography requires a fresh library header measurement");
            scene.Change(false);
            Equal(860d, scene.Page.ReadCoversLine()!.Value.Line, "flow measurement renews the header baseline");
            scene.Change(true);
            Equal(860d, scene.Page.ReadCoversLine()!.Value.Line, "renewed baseline does not cause a second calibration");
        });
        Case("page/auto-without-resume-falls-back-to-the-first-following-card-shelf", () =>
        {
            var scene = new Scene();
            scene.Filler.HomeKey = "recent-first";
            scene.Below.HomeKey = "recent-later";
            Equal(860d, scene.Page.ReadCoversLine()!.Value.Line, "missing resume uses the first actual following card shelf");
            scene.Page.HomeRows.Insert(1, new MoviePilotHomeRow { RowHeight = 20 });
            scene.Page.ShelfRepeater.Elements[3] = scene.Page.ShelfRepeater.Elements[2];
            scene.Page.ShelfRepeater.Elements[2] = scene.Page.ShelfRepeater.Elements[1];
            scene.Page.ShelfRepeater.Elements[1] = new FrameworkElement { TestTop = 760, ActualHeight = 20 };
            Equal(860d, scene.Page.ReadCoversLine()!.Value.Line, "a non-card row cannot be mistaken for a caption shelf");
        });
        Case("page/auto-missing-caption-geometry-does-not-guess-or-use-a-different-shelf", () =>
        {
            var scene = new Scene();
            scene.ResumeCard.SubLine.ActualHeight = 0;
            scene.ResumeCard.TitleLine.ActualHeight = 0;
            Check(scene.Page.ReadCoversLine() is null, "present resume with no laid-out text must wait");
            scene.Filler.HomeKey = "recent";
            Check(scene.Page.ReadCoversLine() is null, "an unmeasurable first fallback does not skip to a later shelf");
            scene.FillerStrip.RealizedCards.Clear();
            Check(scene.Page.ReadCoversLine() is null, "unrealized horizontal cards do not trigger synthetic geometry");
        });
        Case("page/auto-last-library-row-has-no-useful-fold", () =>
        {
            var scene = new Scene();
            scene.Page.HomeRows.RemoveAt(2);
            scene.Page.HomeRows.RemoveAt(1);
            Equal((0d, false), scene.Page.ReadCoversLine()!.Value, "the last library row cannot move a following row up");
            scene.Page.ViewModel.LibraryOnBanner = true;
            scene.Page.HomeRows.Clear();
            Equal((0d, false), scene.Page.ReadCoversLine()!.Value, "a removed last row returns to flow");
        });
        Case("page/auto-resume-before-library-does-not-add-removed-flow-height", () =>
        {
            var scene = new Scene();
            scene.Page.HomeRows.Clear();
            scene.Page.HomeRows.Add(scene.Filler);
            scene.Page.HomeRows.Add(scene.Library);
            scene.Page.HomeRows.Add(scene.Below);
            scene.Page.ShelfRepeater.Elements[0] = scene.FillerRow;
            scene.Page.ShelfRepeater.Elements[1] = scene.LibraryRow;
            scene.Page.SetFlowIndex(1);
            var stable = scene.Page.ReadCoversLine()!.Value.Line;
            scene.Page.ViewModel.LibraryOnBanner = true;
            scene.Page.HomeRows.RemoveAt(1);
            scene.Page.ShelfRepeater.Elements[1] = scene.Page.ShelfRepeater.Elements[2];
            Equal(stable, scene.Page.ReadCoversLine()!.Value.Line, "a caption before the removed library does not move with it");
        });
        Case("page/auto-return-entrance-does-not-move-library-onto-carousel", () =>
        {
            var scene = new Scene();
            scene.Page.ViewModel.LibraryPlacement = HomeLibraryPlacement.Auto;
            var stable = scene.Page.ReadCoversLine()!.Value.Line;
            scene.Page.Scroller.ActualHeight = stable + 10;
            var template = new FrameworkElement { RenderTransform = new TranslateTransform() };
            scene.FillerRow.TestChildren.Add(template);
            foreach (var child in scene.FillerRow.TestChildren.Where(child => !ReferenceEquals(child, template)))
                child.TestParent = template;
            template.TestParent = scene.FillerRow;

            foreach (var shift in new[] { 20d, 10d, 5d, 0d })
            {
                ((TranslateTransform)template.RenderTransform!).Y = shift;
                Equal(stable, scene.Page.ReadCoversLine()!.Value.Line, "entrance is rendering, not a different layout threshold");
                scene.Page.UpdateFold();
                Check(!scene.Page.ViewModel.LibraryOnBanner, "return must keep the library below the carousel");
                scene.AssertFlowOnly();
                Equal(0, Storyboard.Created.Count, "return cannot invent an up/down fold trip");
            }
        });
        Case("page/auto-threshold-ignores-row-and-ancestor-motion", () =>
        {
            var scene = new Scene();
            var stable = scene.Page.ReadCoversLine()!.Value.Line;
            var ancestor = new FrameworkElement { RenderTransform = new TranslateTransform { Y = -80 } };
            scene.FillerRow.TestParent = ancestor;
            ((TranslateTransform)scene.FillerRow.RenderTransform!).Y = 240;
            Equal(stable, scene.Page.ReadCoversLine()!.Value.Line, "row and parent motion leave the threshold unchanged");
        });
        Case("page/library-viewport-reserves-and-restores-carousel-status-room", () =>
        {
            var scene = new Scene(initialOn: true);
            scene.Page.LibraryOverlay.Margin = new Thickness(36, 0, 36, 4);
            scene.Page.Banner.LibraryOverlayBottomInset = 4;
            scene.Page.Banner.LibraryOverlayRightInset = 244;
            scene.Page.Apply();
            Equal(new Thickness(24, 0, 244, 4), scene.Page.LibraryOverlay.Margin,
                "status room only changes the overlay's right margin");
            scene.Page.Apply();
            scene.AssertOverlayOnly();
            Check(scene.Page.MainMotion is null, "same placement does not start another fold");
            scene.Page.Banner.LibraryOverlayRightInset = 36;
            scene.Page.Apply();
            Equal(new Thickness(24, 0, 36, 4), scene.Page.LibraryOverlay.Margin,
                "hidden status restores the original viewport width");
        });
        Case("page/store-overlay-stays-on-main-card-across-wide-and-stacked-layouts", () =>
        {
            var scene = new Scene(initialOn: true);
            scene.Page.LibraryOverlay.Margin = new Thickness(36, 7, 36, 0);
            scene.Page.Banner.RailShown = true;
            scene.Page.Banner.MainColumnWidth = 670;
            scene.Page.Banner.LibraryOverlayBottomInset = 28;
            scene.Page.ApplyCarousel();
            Equal(new Thickness(24, 7, 36, 28), scene.Page.LibraryOverlay.Margin,
                "wide store leaves pagination below the main-card overlay");
            Equal(634d, scene.Page.LibraryOverlay.MaxWidth, "wide overlay stays inside the main column");

            scene.Page.Banner.RailShown = false;
            scene.Page.Banner.MainColumnWidth = 848;
            scene.Page.Banner.LibraryOverlayBottomInset = 357;
            scene.Page.ApplyCarousel();
            Equal(new Thickness(24, 7, 36, 357), scene.Page.LibraryOverlay.Margin,
                "stacked recommendations and pagination remain below the overlay");
            Equal(660d, scene.Page.LibraryOverlay.MaxWidth, "stacked layout restores the normal library viewport");
            scene.AssertOverlayOnly();
            Check(scene.Page.MainMotion is null, "moving recommendations does not invent a fold trip");

            scene.Page.Banner.RailShown = true;
            scene.Page.Banner.MainColumnWidth = 670;
            scene.Page.Banner.LibraryOverlayBottomInset = 28;
            scene.Page.ApplyCarousel();
            Equal(28d, scene.Page.LibraryOverlay.Margin.Bottom, "widening removes the old recommendation-row offset");
            Equal(634d, scene.Page.LibraryOverlay.MaxWidth, "widening limits the overlay to the main card again");

            scene.Page.Banner.RailShown = false;
            scene.Page.Banner.LibraryOverlayBottomInset = 0;
            scene.Page.ApplyCarousel();
            Equal(new Thickness(24, 7, 36, 0), scene.Page.LibraryOverlay.Margin,
                "clearing the bottom inset keeps the store overlay offsets");
            Equal(660d, scene.Page.LibraryOverlay.MaxWidth, "stacked layout restores the normal viewport");
            scene.AssertOverlayOnly();
        });
        Case("page/store-overlay-tail-change-updates-layout-once-without-rewriting-banner", () =>
        {
            var scene = new Scene(initialOn: true);
            var layouts = scene.Page.ForcedLayouts;
            var overlayWrites = scene.Page.Banner.SetLibraryOverlayCalls;
            scene.Page.Banner.LibraryOverlayBottomInset = 340;
            scene.Page.Apply();
            Equal(340d, scene.Page.LibraryOverlay.Margin.Bottom, "new recommendation height changes the bottom anchor");
            Equal(layouts + 1, scene.Page.ForcedLayouts, "changed anchor requires one layout");
            Equal(overlayWrites, scene.Page.Banner.SetLibraryOverlayCalls, "anchor change does not rewrite the unchanged banner overlay");
            scene.Page.Apply();
            Equal(layouts + 1, scene.Page.ForcedLayouts, "same anchor does not force another layout");
            scene.Page.Banner.LibraryOverlayBottomInset = 0;
            scene.Page.Apply();
            Equal(0d, scene.Page.LibraryOverlay.Margin.Bottom, "collapsing recommendations clears the stale anchor");
            Equal(layouts + 2, scene.Page.ForcedLayouts, "clearing the old anchor requires one layout");
            scene.AssertOverlayOnly();
        });
        Case("page/auto-single-following-row-keeps-scroll-and-live-transform", () =>
        {
            var scene = new Scene();
            scene.Page.HomeRows.RemoveAt(2);
            var stable = scene.Page.ReadCoversLine()!.Value.Line;
            scene.FillerRow.TestTop -= 120;
            scene.Page.Scroller.VerticalOffset = 120;
            var drift = (TranslateTransform)scene.FillerRow.RenderTransform!;
            drift.Y = -90;
            Equal(stable, scene.Page.ReadCoversLine()!.Value.Line, "scroll restoration and animation preserve the single-row threshold");
            Equal(-90d, drift.Y, "measurement cannot stop or reset the running visual animation");
        });
        Case("page/default-static-layout-has-only-flow-shelf", () =>
        {
            var scene = new Scene();
            scene.AssertFlowOnly();
            Check(scene.Page.MainMotion is null, "static layout has no trip");
        });
        Case("page/first-visible-on-layout-does-not-invent-flight", () =>
        {
            var scene = new Scene(initialOn: true);
            Check(scene.Page.MainMotion is null, "first real placement is static");
            scene.AssertOverlayOnly();
        });
        Case("page/ascending-completion-clears-current-main", () =>
        {
            var scene = new Scene();
            var motion = scene.Start(true);
            scene.Drain();
            Board(motion).Complete();
            Check(scene.Page.MainMotion is null, "completed climb is not an active fold marker");
            scene.AssertOverlayOnly();
        });
        Case("page/completed-climb-carousel-off-clears-old-host-once", () =>
        {
            var scene = new Scene();
            scene.CompleteClimb();
            var clears = scene.Page.LibraryHost.ClearCount;
            scene.Page.Banner.Visibility = Visibility.Collapsed;
            scene.Page.ExpireSettle();
            scene.Page.UpdateFold();
            scene.AssertFlowOnly();
            scene.Page.UpdateFold();
            Equal(clears + 1, scene.Page.LibraryHost.ClearCount, "host is handed back only once");
        });
        Case("page/completed-climb-empty-slides-clears-old-host", () =>
        {
            var scene = new Scene();
            scene.CompleteClimb();
            scene.Page.ViewModel.Slides.Clear();
            scene.Page.ViewModel.LibraryPlacement = HomeLibraryPlacement.BelowCarousel;
            scene.Page.ExpireSettle();
            scene.Page.UpdateFold();
            scene.AssertFlowOnly();
        });
        Case("page/return-completion-clears-main-and-hands-back-once", () =>
        {
            var scene = new Scene();
            scene.CompleteClimb();
            var motion = scene.Start(false);
            scene.Drain();
            var completion = Board(motion).CaptureCompletion();
            var clears = scene.Page.LibraryHost.ClearCount;
            completion();
            completion();
            scene.AssertFlowOnly();
            Check(scene.Page.MainMotion is null, "return completion clears active marker");
            Equal(clears + 1, scene.Page.LibraryHost.ClearCount, "return hand-back once");
        });
        Case("page/active-return-keeps-original-carrier-on-same-chrome", () =>
        {
            var scene = new Scene();
            scene.CompleteClimb();
            var motion = scene.Start(false);
            var carrier = scene.Page.LibraryHost.Content;
            scene.Page.Apply();
            Check(ReferenceEquals(motion, scene.Page.MainMotion), "active return remains owner");
            Check(ReferenceEquals(carrier, scene.Page.LibraryHost.Content), "do not remove moving carrier");
            Equal(Visibility.Visible, scene.Page.LibraryOverlay.Visibility, "carrier stays painted during return");
            Check(Board(motion).IsRunning, "same-chrome call must not Stop return");
        });
        Case("page/active-return-keeps-carrier-when-carousel-closes", () =>
        {
            var scene = new Scene();
            scene.CompleteClimb();
            var motion = scene.Start(false);
            scene.Drain();
            scene.Page.Banner.Visibility = Visibility.Collapsed;
            scene.Page.UpdateFold();
            Check(ReferenceEquals(scene.Library, scene.Page.LibraryHost.Content), "running return must retain carrier");
            Equal(Visibility.Visible, scene.Page.LibraryOverlay.Visibility, "running return remains visible");
            Board(motion).Complete();
            scene.AssertFlowOnly();
        });
        Case("page/late-completion-clears-only-current-late", () =>
        {
            var scene = new Scene();
            scene.Start(true);
            var late = scene.Drain()!;
            Board(late).Complete();
            Check(scene.Page.LateMotion is null, "completed late phase is no longer active");
        });
        Case("page/main-completes-before-queued-layout-late-still-runs", () =>
        {
            var scene = new Scene();
            var motion = scene.Start(true);
            Board(motion).Complete();
            var late = scene.Drain();
            Check(late is not null && Board(late).IsRunning, "completed owner still admits its queued late phase");
            Check(Board(late!).Children.Count >= 1, "real delayed row calculations executed");
        });
        Case("page/release-invalidates-queued-late", () =>
        {
            var scene = new Scene();
            var motion = scene.Start(true);
            scene.Page.Release();
            scene.Page.XamlRoot = null;
            scene.Drain();
            Equal(1, Storyboard.Created.Count, "leaving page must not Begin deferred phase");
            Check(!Board(motion).IsRunning && scene.Page.MainMotion is null, "release cancels current main");
        });
        Case("page/playback-return-invalidates-queued-late", () =>
        {
            var scene = new Scene();
            scene.Start(true);
            scene.Page.PreparePlaybackReturn();
            scene.Drain();
            Equal(1, Storyboard.Created.Count, "playback return must not Begin deferred phase");
            Check(scene.Page.EntranceSuppressed, "playback return remains static");
        });
        Case("page/old-return-completion-cannot-clear-new-climb", () =>
        {
            var scene = new Scene();
            scene.CompleteClimb();
            var old = scene.Start(false);
            var oldCompletion = Board(old).CaptureCompletion();
            var newer = scene.Start(true);
            var drift = (TranslateTransform)scene.Page.LibraryOverlay.RenderTransform!;
            var from = drift.Y;
            oldCompletion();
            Check(ReferenceEquals(newer, scene.Page.MainMotion), "old return cannot clear new owner");
            scene.AssertOverlayOnly();
            Equal(from, drift.Y, "old completion cannot reset new animation values");
        });
        Case("page/old-completion-after-release-cannot-clear-reentered-page", () =>
        {
            var scene = new Scene();
            scene.CompleteClimb();
            var old = scene.Start(false);
            var oldCompletion = Board(old).CaptureCompletion();
            scene.Page.Release();
            scene.Page.XamlRoot = new();
            scene.Page.ResumeVisit();
            scene.Page.SetReal(true);
            var newer = scene.Start(true);
            oldCompletion();
            Check(ReferenceEquals(newer, scene.Page.MainMotion), "old visit cannot clear new trip");
            scene.AssertOverlayOnly();
        });
        Case("page/old-late-completion-is-inert-after-new-flight", () =>
        {
            var scene = new Scene();
            scene.Start(true);
            var oldLate = scene.Drain()!;
            var oldCompletion = Board(oldLate).CaptureCompletion();
            scene.Start(false);
            var newer = scene.Drain()!;
            var stops = Board(oldLate).StopCount;
            oldCompletion();
            Check(ReferenceEquals(newer, scene.Page.LateMotion), "old late cannot clear newer late owner");
            Equal(stops, Board(oldLate).StopCount, "old late cannot Stop again");
        });
        Case("page/failed-return-plan-foreign-transform-is-static", () =>
        {
            var scene = new Scene();
            scene.CompleteClimb();
            scene.Page.LibraryOverlay.RenderTransform = new MatrixTransform();
            scene.Change(false);
            scene.AssertFlowOnly();
            Check(scene.Page.MainMotion is null, "foreign transform abandons whole plan");
        });
        Case("page/failed-return-plan-missing-strip-is-static", () =>
        {
            var scene = new Scene();
            scene.CompleteClimb();
            scene.FillerRow.TestChildren.Clear();
            scene.Change(false);
            scene.AssertFlowOnly();
            Check(scene.Page.MainMotion is null, "missing strip abandons whole plan");
        });
        Case("page/failed-return-plan-implausible-distance-is-static", () =>
        {
            var scene = new Scene();
            scene.CompleteClimb();
            scene.FillerStrip.TestTop = 12000;
            scene.Change(false);
            scene.AssertFlowOnly();
            Check(scene.Page.MainMotion is null, "implausible distance abandons whole plan");
        });
        Case("page/failed-plan-missing-shelf-does-not-leave-marker", () =>
        {
            var scene = new Scene();
            scene.CompleteClimb();
            scene.Page.ViewModel.LibraryShelf = null;
            scene.Page.SetBefore(620);
            scene.Page.Apply();
            Check(scene.Page.MainMotion is null, "missing shelf cannot leave a planned marker");
            Equal(Visibility.Collapsed, scene.Page.LibraryOverlay.Visibility, "missing shelf has no visible carrier");
            Check(scene.Page.LibraryHost.Content is null, "missing shelf leaves no host content");
        });
        Case("page/stopped-object-is-not-running-return", () =>
        {
            var scene = new Scene();
            var stopped = new HomeFoldMotion();
            stopped.Stop();
            scene.Page.ReplaceMain(stopped);
            scene.Page.LibraryHost.Content = scene.Library;
            scene.Page.LibraryOverlay.Visibility = Visibility.Visible;
            scene.Page.Apply();
            scene.AssertFlowOnly();
            Check(scene.Page.MainMotion is null, "retained stopped object is not an active flight");
        });
        Case("page/unstarted-object-is-not-running-return", () =>
        {
            var scene = new Scene();
            scene.Page.ReplaceMain(new HomeFoldMotion());
            scene.Page.LibraryHost.Content = scene.Library;
            scene.Page.LibraryOverlay.Visibility = Visibility.Visible;
            scene.Page.Apply();
            scene.AssertFlowOnly();
            Check(scene.Page.MainMotion is null, "unstarted plan is not an active flight");
        });
        Case("page/begin-failure-return-clears-carrier-and-owner", () =>
        {
            var scene = new Scene();
            scene.CompleteClimb();
            Storyboard.FailNextBegin = true;
            Throws(() => scene.Change(false));
            scene.AssertFlowOnly();
            Check(scene.Page.MainMotion is null, "failed Begin return has no active owner");
        });
        Case("page/begin-failure-climb-settles-current-static-layout", () =>
        {
            var scene = new Scene();
            Storyboard.FailNextBegin = true;
            Throws(() => scene.Change(true));
            scene.AssertOverlayOnly();
            Check(scene.Page.MainMotion is null, "failed Begin climb has no active owner");
            Equal(0d, ((TranslateTransform)scene.Page.LibraryOverlay.RenderTransform!).Y, "failed climb settles position");
        });
        Case("page/animations-off-after-completion-clears-host", () =>
        {
            var scene = new Scene();
            scene.CompleteClimb();
            HomeMotion.AnimationsEnabled = false;
            scene.Change(false);
            scene.AssertFlowOnly();
            Check(scene.Page.MainMotion is null, "reduced-motion layout does not inherit a completed marker");
        });
        Case("page/rapid-sequential-folds-use-new-owner-and-reject-old-queue", () =>
        {
            var scene = new Scene();
            var first = scene.Start(true);
            var second = scene.Start(false);
            var third = scene.Start(true);
            var late = scene.Drain()!;
            Equal(4, Storyboard.Created.Count, "only newest queued late phase may create a board");
            Check(!Board(first).IsRunning && !Board(second).IsRunning && Board(third).IsRunning, "only current main runs");
            Board(third).Complete();
            Board(late).Complete();
            Check(scene.Page.MainMotion is null && scene.Page.LateMotion is null, "newest completion clears both current markers");
            scene.AssertOverlayOnly();
        });
        Case("page/same-chrome-does-not-restart-active-climb", () =>
        {
            var scene = new Scene();
            var motion = scene.Start(true);
            var boards = Storyboard.Created.Count;
            scene.Page.Apply();
            Equal(boards, Storyboard.Created.Count, "same-chrome does not plan twice");
            Check(ReferenceEquals(motion, scene.Page.MainMotion) && Board(motion).IsRunning, "active climb remains untouched");
        });
        Case("page/release-stops-both-phases-and-detaches-events", () =>
        {
            var scene = new Scene();
            var motion = scene.Start(true);
            var late = scene.Drain()!;
            scene.Page.UseHomeLibraryCoverPreferences();
            scene.Page.UseEmbyRealtimePreferences();
            Equal(1, ShellPrefs.HomeLibraryCoverSubscribers, "cover preference notice belongs to this visit");
            Equal(1, ShellPrefs.EmbyRealtimeSubscribers, "realtime preference notice belongs to this visit");
            scene.Page.Release();
            Check(scene.Page.MainMotion is null && scene.Page.LateMotion is null, "release clears current owners");
            Equal(0, Board(motion).HandlerCount, "release detaches main Completed");
            Equal(0, Board(late).HandlerCount, "release detaches late Completed");
            Equal(0, ShellPrefs.HomeLibraryCoverSubscribers, "release detaches the cover preference notice");
            Equal(0, ShellPrefs.EmbyRealtimeSubscribers, "release detaches the realtime preference notice");
            Equal(1, scene.Page.ViewModel.CancelCalls, "actual Release calls VM boundary Cancel once");
            Equal(1, scene.Page.Subscriptions.Releases, "full Release clears subscription presentation");
            Equal(0, scene.Page.Subscriptions.NavigationCancels, "full Release uses full cleanup");
        });
        Case("page/navigation-stops-home-work-and-retains-subscription-presentation", () =>
        {
            var scene = new Scene();
            scene.Start(true);
            var release = typeof(HomePage).GetMethod("Release",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, [typeof(bool)])
                ?? throw new InvalidOperationException("Missing production navigation release");
            release.Invoke(scene.Page, [true]);
            Equal(1, scene.Page.Subscriptions.NavigationCancels, "navigation cancels subscription work while retaining the source");
            Equal(0, scene.Page.Subscriptions.Releases, "navigation does not clear the source before capture");
            Equal(1, scene.Page.ViewModel.CancelCalls, "ordinary home work still cancels");
            Check(!scene.Page.HasSettings && scene.Page.MainMotion is null && scene.Page.LateMotion is null,
                "departed home stops responding to settings and fold work");
            scene.Page.Release();
            Equal(1, scene.Page.Subscriptions.Releases, "later explicit release clears retained source");
        });
        Case("page/playback-return-does-not-reanimate-async-layout", () =>
        {
            var scene = new Scene();
            var motion = scene.Start(true);
            var completion = Board(motion).CaptureCompletion();
            scene.Drain();
            scene.Page.PreparePlaybackReturn();
            var boards = Storyboard.Created.Count;
            scene.Change(false);
            completion();
            scene.AssertFlowOnly();
            scene.Change(true);
            Equal(boards, Storyboard.Created.Count, "async playback-return layout stays static");
            Check(scene.Page.MainMotion is null && scene.Page.LateMotion is null, "playback return has no active phase");
        });
        Case("page/player-layer-keeps-existing-layout-and-host", () =>
        {
            var scene = new Scene(initialOn: true);
            scene.Page.SetPlayerLayer(true);
            scene.Page.Banner.Visibility = Visibility.Collapsed;
            scene.Page.UpdateFold();
            Check(scene.Page.ViewModel.LibraryOnBanner, "player geometry does not choose new fold");
            scene.AssertOverlayOnly();
        });
        Case("page/schedule-fold-coalesces-one-dispatch", () =>
        {
            var scene = new Scene();
            scene.Page.QueueFold();
            scene.Page.QueueFold();
            scene.Page.EndPlayerLayer();
            Equal(1, scene.Page.DispatcherQueue!.PendingCount, "all fold wakeups coalesce");
            scene.Drain();
            scene.Page.QueueFold();
            Equal(1, scene.Page.DispatcherQueue.PendingCount, "later visit can schedule next fold");
        });
        Case("page/schedule-overlay-coalesces-size-and-slide-wakeups", () =>
        {
            var scene = new Scene();
            scene.Page.QueueOverlay();
            scene.Page.QueueOverlay();
            scene.Page.EndPlayerLayer();
            Equal(1, scene.Page.DispatcherQueue!.PendingCount, "size/slide/fold wakeups coalesce");
            scene.Drain();
            Equal(0, scene.Page.DispatcherQueue.PendingCount, "drained overlay does not leave a wakeup");
        });
        Case("page/auto-rechecks-when-only-shelf-height-settles", () =>
        {
            HomeMotion.AnimationsEnabled = false;
            var scene = new Scene();
            scene.Page.ViewModel.LibraryPlacement = HomeLibraryPlacement.Auto;
            scene.Page.UpdateFold();
            scene.AssertFlowOnly();

            scene.ResumeCard.SubLine.TestTop += 180;
            scene.Page.ShelfRepeater.RaiseSizeChanged();
            Equal(1, scene.Page.DispatcherQueue!.PendingCount, "shelf layout must schedule a fresh measurement");
            scene.Drain();
            Check(scene.Page.ViewModel.LibraryOnBanner, "settled resume caption outside viewport must move up");
            scene.AssertOverlayOnly();
            scene.Page.ShelfRepeater.RaiseSizeChanged();
            scene.Drain();
            Equal(0, scene.Page.DispatcherQueue.PendingCount, "the post-fold correction must settle");
            scene.AssertOverlayOnly();
        });
        Case("page/auto-follows-viewport-height-without-page-or-banner-resize", () =>
        {
            HomeMotion.AnimationsEnabled = false;
            var scene = new Scene();
            scene.Page.ViewModel.LibraryPlacement = HomeLibraryPlacement.Auto;
            scene.Page.UpdateFold();
            scene.AssertFlowOnly();
            scene.Page.Scroller.ActualHeight = 700;
            scene.Page.Scroller.RaiseSizeChanged();
            scene.Page.Scroller.RaiseSizeChanged();
            scene.Page.ShelfRepeater.RaiseSizeChanged();
            Equal(1, scene.Page.DispatcherQueue!.PendingCount, "viewport and shelf resize must coalesce");
            scene.Drain();
            Check(scene.Page.ViewModel.LibraryOnBanner, "shorter viewport must move the library up");
            scene.AssertOverlayOnly();

            scene.Page.ExpireSettle();
            scene.Page.Scroller.ActualHeight = 900;
            scene.Page.Scroller.RaiseSizeChanged();
            scene.Drain();
            Check(!scene.Page.ViewModel.LibraryOnBanner, "taller viewport must return the library below");
            scene.AssertFlowOnly();
            Equal(0, scene.Page.DispatcherQueue.PendingCount, "stable viewport leaves no retry loop");
        });
        Case("page/size-wakeup-during-layout-runs-one-correction-and-ignores-release", () =>
        {
            var scene = new Scene();
            var layouts = 0;
            scene.Page.TestLayout = () =>
            {
                if (layouts++ == 0) scene.Page.ShelfRepeater.RaiseSizeChanged();
            };
            scene.Page.Scroller.RaiseSizeChanged();
            scene.Drain();
            Equal(2, scene.Page.OverlayPasses, "layout reentry must request exactly one correction");
            Equal(0, scene.Page.DispatcherQueue!.PendingCount, "correction completes without an endless loop");
            scene.Page.Release();
            scene.Page.Scroller.RaiseSizeChanged();
            scene.Page.ShelfRepeater.RaiseSizeChanged();
            Equal(0, scene.Page.DispatcherQueue.PendingCount, "released page ignores child size changes");
            scene.Page.ResumeVisit();
            scene.Page.Scroller.RaiseSizeChanged();
            scene.Page.ShelfRepeater.RaiseSizeChanged();
            Equal(1, scene.Page.DispatcherQueue.PendingCount, "return keeps a single working subscription");
            scene.Drain();
        });
        Case("page/rejected-overlay-wakeup-can-be-scheduled-again", () =>
        {
            var scene = new Scene();
            var queue = scene.Page.DispatcherQueue!;
            queue.AcceptEnqueue = false;
            scene.Page.QueueOverlay();
            Equal(0, queue.PendingCount, "rejected dispatch has no pending callback");
            queue.AcceptEnqueue = true;
            scene.Page.QueueOverlay();
            Equal(1, queue.PendingCount, "rejected dispatch must release the coalescing flag");
            scene.Drain();
            Equal(1, scene.Page.OverlayPasses, "the later wakeup really executes the production measurement");
            Equal(0, queue.PendingCount, "recovered scheduler drains normally");
        });
        Case("page/unchanged-chrome-skips-writes-and-forced-layout", () =>
        {
            var scene = new Scene();
            var layouts = scene.Page.ForcedLayouts;
            var overlayWrites = scene.Page.Banner.SetLibraryOverlayCalls;
            scene.Page.Apply();
            Equal(layouts, scene.Page.ForcedLayouts, "unchanged chrome must not force layout");
            Equal(overlayWrites, scene.Page.Banner.SetLibraryOverlayCalls, "unchanged chrome must not rewrite banner overlay");
            Equal(1, scene.Page.SkippedChromeWrites, "unchanged chrome records a skip");
        });
        Case("page/fold-still-writes-host-and-banner-once", () =>
        {
            var scene = new Scene();
            var layouts = scene.Page.ForcedLayouts;
            var overlayWrites = scene.Page.Banner.SetLibraryOverlayCalls;
            scene.Page.ViewModel.LibraryOnBanner = true;
            scene.Page.Apply();
            Equal(Visibility.Visible, scene.Page.LibraryOverlay.Visibility, "overlay carrier is visible");
            Check(ReferenceEquals(scene.Library, scene.Page.LibraryHost.Content), "host carries the library");
            Equal(overlayWrites + 1, scene.Page.Banner.SetLibraryOverlayCalls, "banner overlay written once");
            Check(scene.Page.ForcedLayouts > layouts, "content change forces layout");
        });
        Case("page/overlay-reentry-schedules-one-follow-up", () =>
        {
            var scene = new Scene();
            var reentries = 0;
            scene.Page.TestLayout = () =>
            {
                if (reentries++ == 0) scene.Page.QueueOverlay();
            };
            try
            {
                scene.Page.UpdateFold();
                Equal(1, scene.Page.OverlayPasses, "direct pass counted once");
                Equal(1, scene.Page.DispatcherQueue!.PendingCount, "reentry queues exactly one follow-up");
                scene.Drain();
                Equal(2, scene.Page.OverlayPasses, "follow-up pass counted");
                Equal(0, scene.Page.DispatcherQueue.PendingCount, "stable follow-up does not feed itself");
            }
            finally
            {
                scene.Page.TestLayout = null;
            }
        });
        Case("page/settle-protection-retries-without-changing-animation-speed", () =>
        {
            var scene = new Scene();
            var motion = scene.Start(true);
            scene.Page.ViewModel.LibraryPlacement = HomeLibraryPlacement.BelowCarousel;
            scene.Page.UpdateFold();
            Check(scene.Page.ViewModel.LibraryOnBanner, "rapid decision cannot flip before settle");
            Check(ReferenceEquals(motion, scene.Page.MainMotion), "settle retains original trip");
            Check(scene.Page.Retry is { IsRunning: true }, "blocked decision has a retry");
            Check(scene.Page.Retry!.Interval <= TimeSpan.FromMilliseconds(520), "same two-phase settle span");
            Board(motion).Complete();
            scene.Page.ExpireSettle();
            var retry = scene.Page.Retry;
            retry.Fire();
            Equal(0, retry.Handlers, "a completed retry releases the page");
            Check(scene.Page.Retry is null, "a later fold needs a fresh clock");
            Check(!scene.Page.ViewModel.LibraryOnBanner, "retry publishes the retained decision");
        });
        Case("page/release-detaches-fold-retry-and-ignores-stale-tick", () =>
        {
            var scene = new Scene();
            scene.Start(true);
            scene.Page.ViewModel.LibraryPlacement = HomeLibraryPlacement.BelowCarousel;
            scene.Page.UpdateFold();
            var retry = scene.Page.DispatcherQueue!.Timers.Single(timer => timer.IsRunning);
            var late = retry.Capture();
            Equal(1, retry.Handlers, "one retry for the current visit");
            scene.Page.Release();
            Check(!retry.IsRunning, "no detached fold work");
            Equal(0, retry.Handlers, "stopping the clock must release the page delegate");
            scene.Page.ExpireSettle();
            late();
            Check(scene.Page.ViewModel.LibraryOnBanner, "late tick cannot move a detached row");
        });
        Case("page/rejected-late-dispatch-does-not-retain-completed-main", () =>
        {
            var scene = new Scene();
            scene.Page.DispatcherQueue!.AcceptEnqueue = false;
            var motion = scene.Start(true);
            Board(motion).Complete();
            Check(scene.Page.MainMotion is null, "queue rejection does not strand main active marker");
            Equal(1, Storyboard.Created.Count, "rejected late phase is not created");
        });
        Case("page/no-dispatcher-still-completes-current-main", () =>
        {
            var scene = new Scene();
            scene.Page.DispatcherQueue = null;
            var motion = scene.Start(true);
            Board(motion).Complete();
            Check(scene.Page.MainMotion is null, "no dispatcher does not strand completed main");
        });
        Case("page/cancel-clears-captured-main-before-framework-reentry", () =>
        {
            var scene = new Scene();
            var old = scene.Start(true);
            var newer = new HomeFoldMotion();
            newer.Slide(new TranslateTransform(), 50, 0);
            Board(old).OnStop = () =>
            {
                scene.Page.ReplaceMain(newer);
                newer.Play();
            };
            scene.Page.PreparePlaybackReturn();
            Check(ReferenceEquals(newer, scene.Page.MainMotion), "old cancellation cannot clear reentrant current main");
            Check(Board(newer).IsRunning, "new main remains active");
        });
        Case("page/cancel-clears-captured-late-before-framework-reentry", () =>
        {
            var scene = new Scene();
            scene.Start(true);
            var old = scene.Drain()!;
            var newer = new HomeFoldMotion();
            newer.Slide(new TranslateTransform(), 50, 0);
            Board(old).OnStop = () =>
            {
                scene.Page.ReplaceLate(newer);
                newer.Play();
            };
            scene.Page.Release();
            Check(ReferenceEquals(newer, scene.Page.LateMotion), "old cancellation cannot clear reentrant current late");
            Check(Board(newer).IsRunning, "new late remains active");
        });
        Case("page/empty-delayed-plan-does-not-leave-late-marker", () =>
        {
            var scene = new Scene();
            scene.Page.ViewModel.LibraryOnBanner = true;
            scene.Page.SetBefore(620);
            scene.Page.Apply();
            scene.Drain();
            Check(scene.Page.LateMotion is null, "empty late plan completes synchronously without a marker");
        });
    }

    private sealed class Scene
    {
        internal HomePage Page { get; } = new();
        internal CardShelf Library { get; } = new();
        internal CardShelf Filler { get; } = new() { HomeKey = HomeLayout.Resume };
        internal CardShelf Below { get; } = new();
        internal FrameworkElement LibraryRow { get; } = Row(520);
        internal FrameworkElement FillerRow { get; } = Row(760);
        private FrameworkElement BelowRow { get; } = Row(1020);
        internal ShelfStrip FillerStrip => FillerRow.TestChildren.OfType<ShelfStrip>().Single();
        internal PosterCard ResumeCard => FillerStrip.RealizedCards.Single();
        internal ShelfStrip OverlayStrip { get; } = new() { ActualHeight = 180 };
        private readonly MoviePilotHomeRow? _subscription;
        internal Scene(bool initialOn = false, MoviePilotHomeRow? subscription = null)
        {
            _subscription = subscription;
            Page.LibraryHost.TestChildren.Add(OverlayStrip);
            Page.ViewModel.LibraryShelf = Library;
            Page.ViewModel.Shelves.AddRange([Library, Filler, Below]);
            Page.ViewModel.LibraryOnBanner = initialOn;
            Page.ViewModel.PublishLayout = Publish;
            Publish(initialOn);
            foreach (var card in new[] { LibraryRow, FillerRow, BelowRow }
                .SelectMany(row => row.TestChildren.OfType<ShelfStrip>()).SelectMany(strip => strip.RealizedCards))
                Page.BindCaptionGeometry(card);
            Page.Apply();
            Page.ExpireSettle();
        }
        private static FrameworkElement Row(double top)
        {
            var row = new FrameworkElement
            {
                ActualHeight = 240,
                TestTop = top,
                RenderTransform = new TranslateTransform(),
                TestUseLocalCoordinates = true
            };
            var head = new ShelfHead { ActualHeight = 36, TestTop = 0, TestParent = row, TestUseLocalCoordinates = true };
            row.TestChildren.Add(head);
            var strip = new ShelfStrip
            {
                ActualHeight = 180,
                TestTop = 100,
                TestParent = row,
                TestUseLocalCoordinates = true
            };
            var card = new PosterCard { TestTop = -100, TestParent = strip };
            strip.RealizedCards.Add(card);
            strip.TestChildren.Add(card);
            row.TestChildren.Add(strip);
            return row;
        }
        // Precomputed framework layout snapshots, not a duplicate VM or fold planner.
        private void Publish(bool on)
        {
            Page.HomeRows.Clear();
            Page.ShelfRepeater.Elements.Clear();
            if (!on)
            {
                Page.HomeRows.Add(Library);
                Page.ShelfRepeater.Elements.Add(0, LibraryRow);
            }
            var index = on ? 0 : 1;
            var top = on ? 516d : 760d;
            if (_subscription is not null)
            {
                Page.HomeRows.Add(_subscription);
                Page.ShelfRepeater.Elements.Add(index++, new FrameworkElement { TestTop = top, ActualHeight = _subscription.RowHeight });
                top += _subscription.RowHeight + 4;
            }
            Page.HomeRows.Add(Filler);
            Page.HomeRows.Add(Below);
            FillerRow.TestTop = top;
            BelowRow.TestTop = top + 260;
            Page.ShelfRepeater.Elements.Add(index, FillerRow);
            Page.ShelfRepeater.Elements.Add(index + 1, BelowRow);
        }
        internal void Change(bool on)
        {
            Page.ExpireSettle();
            Page.ViewModel.LibraryPlacement = on ? HomeLibraryPlacement.OnCarousel : HomeLibraryPlacement.BelowCarousel;
            Page.UpdateFold();
        }
        internal HomeFoldMotion Start(bool on)
        {
            Change(on);
            return Page.MainMotion ?? throw new InvalidOperationException("Expected real page to plan a motion");
        }
        internal HomeFoldMotion? Drain()
        {
            Page.DispatcherQueue?.Drain();
            return Page.LateMotion;
        }
        internal void CompleteClimb()
        {
            var motion = Start(true);
            var late = Drain();
            Board(motion).Complete();
            if (late is not null) Board(late).Complete();
        }
        internal void AssertFlowOnly()
        {
            Equal(Visibility.Collapsed, Page.LibraryOverlay.Visibility, "old overlay is collapsed");
            Check(Page.LibraryHost.Content is null, "old overlay host Content is null");
            Equal(1, Page.HomeRows.Count(row => ReferenceEquals(row, Library)), "current library exists once in flow");
        }
        internal void AssertOverlayOnly()
        {
            Equal(Visibility.Visible, Page.LibraryOverlay.Visibility, "overlay carrier is visible");
            Check(ReferenceEquals(Library, Page.LibraryHost.Content), "host carries current library");
            Equal(0, Page.HomeRows.Count(row => ReferenceEquals(row, Library)), "library is not duplicated in flow");
        }
    }
}
