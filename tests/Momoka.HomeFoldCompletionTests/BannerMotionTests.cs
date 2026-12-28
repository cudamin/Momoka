using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Shell.Views;

namespace Momoka.Tests;

internal static class BannerMotionTests
{
    internal static void Register(Action<string, Action> test)
    {
        foreach (var direction in new[] { 0, -1, 1 })
        {
            test($"banner/full/{direction}/same-timing-and-visible-text-only", () =>
            {
                var banner = new BannerReturnFixture();
                banner.Turn(new BitmapImage(), direction, 0);
                banner.RestoreLogo();
                banner.Rise();
                banner.Arrows(false, keyboard: true);
                CheckTracks(banner, "image", 1, direction == 0 ? 520 : 360);
                CheckTracks(banner, "logo", 2, direction == 0 ? 440 : 360);
                CheckTracks(banner, "text", 6, direction == 0 ? 440 : 285);
                CheckTracks(banner, "arrows", 2, 135);
                var text = banner.Board("text")!;
                Check(text.Children[4].BeginTime == TimeSpan.FromMilliseconds(direction == 0 ? 96 : 64), "third row stagger");
                Check(text.Children[1].Property == (direction == 0 ? "Y" : "X"), "direction axis");
                Check(banner.ArrowsVisible, "keyboard reveals both arrows");
                banner.ChangeLevel();
                Check(banner.Running == 0 && banner.Readable && banner.LogoY == 0 && banner.Coverage == 1, "final values");
            });
            test($"banner/reduced/{direction}/two-single-track-fades", () =>
            {
                HomeMotion.IsReduced = true;
                var banner = new BannerReturnFixture();
                banner.Turn(new BitmapImage(), direction, 0);
                banner.RestoreLogo();
                CheckTracks(banner, "image", 1, 100);
                CheckTracks(banner, "logo", 1, 100);
                Check(banner.LogoY == 0, "short logo fade cannot lift the content");
                banner.Arrows(true);
                CheckTracks(banner, "arrows", 2, 100);
                banner.Arrows(false);
                Check(!banner.ArrowsVisible && banner.Running == 2, "hide clears exactly the arrow channel");
            });
        }
        test("banner/reduced/no-text-clock-on-reentry", () =>
        {
            var banner = new BannerReturnFixture();
            banner.Rise();
            var previous = banner.Board("text")!;
            HomeMotion.IsReduced = true;
            banner.ChangeLevel();
            banner.Rise();
            Check(previous.StopCount == 1 && banner.Readable && banner.Running == 0 && Storyboard.Created.Count == 1,
                "reduced must not construct another text timeline or leave a hidden row");
        });
        foreach (var reduced in new[] { false, true })
        {
            test($"banner/offscreen/late-art-is-static-and-not-lost/{reduced}", () =>
            {
                HomeMotion.IsReduced = reduced;
                var banner = new BannerReturnFixture();
                banner.SetVisible(false);
                var arrived = new BitmapImage();
                banner.Turn(arrived, 1, 0);
                banner.RestoreLogo();
                banner.Rise();
                banner.Arrows(true);
                Check(Storyboard.Created.Count == 0 && banner.Running == 0, "off-screen callback allocated a storyboard");
                Check(banner.Readable && banner.Contribution(arrived) == 1 && banner.LogoOpacity == 1,
                    "deferred picture and final text should remain available");
                banner.SetVisible(true);
                banner.Turn(new BitmapImage(), 1, 0);
                CheckTracks(banner, "image", 1, reduced ? 100 : 360);
            });
        }
        test("banner/off/content-arrives-without-a-clock", () =>
        {
            HomeMotion.AnimationsEnabled = false;
            var banner = new BannerReturnFixture();
            banner.Turn(new BitmapImage(), 1, 0);
            banner.RestoreLogo();
            banner.Rise();
            banner.Arrows(true);
            Check(banner.ArrowsVisible && banner.Readable && banner.Coverage == 1 && banner.LogoOpacity == 1 && banner.LogoY == 0,
                "all static content and actions remain present");
            Check(Storyboard.Created.Count == 0 && banner.Running == 0, "off should not allocate any decorative board");
        });
        test("banner/reduced/reverse-preserves-current-blend-and-new-owner", () =>
        {
            HomeMotion.IsReduced = true;
            var banner = new BannerReturnFixture();
            var first = new BitmapImage();
            banner.Turn(first, 0, 0);
            banner.Finish();
            banner.Turn(new BitmapImage(), 1, 1);
            var stale = banner.Board("image")!.CaptureCompletion();
            banner.Turn(first, -1, .65);
            stale();
            Check(banner.Contribution(first) == .65 && banner.Coverage == 1, "late completion snapped the current blend");
            CheckTracks(banner, "image", 1, 35);
            banner.Board("image")!.Complete();
            Check(banner.Running == 0 && banner.Contribution(first) == 1, "reversal must settle to the original picture");
        });
        test("banner/reduced/failed-begin-retains-selected-picture", () =>
        {
            HomeMotion.IsReduced = true;
            var banner = new BannerReturnFixture();
            Storyboard.FailNextBegin = true;
            var selected = new BitmapImage();
            banner.Turn(selected, 1, 0);
            Check(banner.Contribution(selected) == 1 && banner.Running == 0 && Storyboard.Created.Single().StopCount == 1,
                "one failed Begin must settle once and release ownership");
        });
    }

    private static void CheckTracks(BannerReturnFixture banner, string name, int count, int ms)
    {
        var board = banner.Board(name);
        Check(board is { IsRunning: true } && board.Children.Count == count &&
            board.Children.All(track => track.Duration.TimeSpan == TimeSpan.FromMilliseconds(ms)),
            $"{name} expected {count} tracks of {ms}ms");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
