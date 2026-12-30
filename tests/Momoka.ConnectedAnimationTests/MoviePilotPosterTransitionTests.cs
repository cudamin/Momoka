using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.MoviePilot;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MoviePilotPosterTransitionTests
{
    internal static void Register()
    {
        Test("热门封面沿原生前进端点移动并复用来源图，完成只结算一次", () =>
        {
            using var fixture = new Fixture();
            fixture.Prepare();
            Assert.True(MoviePilotPosterTransition.IsPrepared(fixture.Frame, fixture.Request));
            Assert.True(ReferenceEquals(fixture.Source, ConnectedAnimationService.Current.LastSource));
            fixture.Navigate();
            Assert.True(ReferenceEquals(fixture.Picture, fixture.Target.Poster));
            Assert.True(fixture.Target.ArrivalSuppressed);
            Assert.True(ReferenceEquals(fixture.Target.ConnectedPosterSurface, fixture.Animation.LastTarget));
            Assert.Null(fixture.Animation.Configuration);
            fixture.Animation.Complete();
            fixture.Animation.Complete();
            Assert.Equal(1, fixture.Receipts.Count(receipt => receipt.Terminal));
            Assert.True(fixture.Receipts.Last().Completed);
            Assert.Equal(0, fixture.Brush.Observers);
        });
        Test("热门来源离页清图时保留平台快照，完成后解除绑定保护", () =>
        {
            using var fixture = new Fixture();
            fixture.Prepare();
            fixture.Brush.ImageSource = null;
            Assert.True(ReferenceEquals(fixture.Picture, fixture.Brush.ImageSource));
            fixture.Navigate();
            fixture.Animation.Complete();
            Assert.Null(fixture.Brush.ImageSource);
            Assert.True(ReferenceEquals(fixture.Picture, fixture.Target.Poster));
        });
        Test("热门前进不降级目标已有高清图", () =>
        {
            using var fixture = new Fixture();
            var highQuality = new BitmapImage();
            fixture.Target.Poster = highQuality;
            fixture.Prepare(); fixture.Navigate();
            Assert.True(ReferenceEquals(highQuality, fixture.Target.Poster));
            Assert.Equal(1, fixture.Animation.StartCalls);
        });
        Test("热门目标首轮未排版时等布局，排好后可在Loaded前起跑", () =>
        {
            using var fixture = new Fixture();
            fixture.Target.IsLoaded = false;
            fixture.Target.ConnectedPosterSurface.ActualWidth = 0;
            fixture.Prepare(); fixture.Navigate();
            Assert.Equal(0, fixture.Animation.StartCalls);
            fixture.Target.ConnectedPosterSurface.ActualWidth = 156;
            fixture.Target.Layout();
            Assert.Equal(1, fixture.Animation.StartCalls);
        });
        Test("热门封面身份或图片版本更换不会借用旧票", () =>
        {
            foreach (var media in new[] { new MoviePilotMedia { MediaId = "other" }, new MoviePilotMedia { PosterUrl = "changed" },
                new MoviePilotMedia { ConnectionStamp = "other" }, new MoviePilotMedia { Season = 2 } })
            {
                using var fixture = new Fixture(); fixture.Prepare();
                var request = fixture.Request with { Media = media };
                Assert.False(MoviePilotPosterTransition.IsPrepared(fixture.Frame, request));
                fixture.Frame.Navigate(request);
                Assert.Equal(1, fixture.Animation.CancelCalls);
                Assert.Equal(0, fixture.Brush.Observers);
            }
        });
        Test("热门缺图关动效和不可见源不创建原生动画", () =>
        {
            foreach (var state in new[] { "missing", "off", "reduced", "hidden", "outside", "detached" })
            {
                using var fixture = new Fixture();
                if (state == "missing") fixture.Brush.ImageSource = null;
                if (state == "off") HomeMotion.Preference = false;
                if (state == "reduced") HomeMotion.Change(true, reduced: true);
                if (state == "hidden") fixture.Source.Visibility = Visibility.Collapsed;
                if (state == "outside") fixture.Source.X = 2000;
                if (state == "detached") fixture.Source.Parent = null;
                var count = ConnectedAnimationService.Created.Count;
                Assert.False(MoviePilotPosterTransition.Prepare(fixture.Frame, fixture.Source, fixture.Brush, fixture.Media));
                Assert.Equal(count, ConnectedAnimationService.Created.Count);
                Assert.Equal(0, fixture.Brush.Observers);
            }
        });
        Test("热门导航拒绝时归还来源，不遗留票据", () =>
        {
            using var fixture = new Fixture();
            MoviePilotPosterTransition.Navigate(fixture.SourcePage, fixture.Source, fixture.Brush, fixture.Media, () => { });
            Assert.Null(MoviePilotPosterTransition.Observe(fixture.Frame, _ => { }));
            Assert.Equal(0, fixture.Brush.Observers);
        });
        Test("热门前进账号切换或目标离页取消后迟到完成无效", () =>
        {
            foreach (var state in new[] { "account", "release", "disabled", "stopped", "failed" })
            {
                using var fixture = new Fixture(); fixture.Prepare();
                if (state == "account")
                {
                    fixture.Request.Service.CurrentStamp = "other";
                    MoviePilotPosterTransition.Attach(fixture.Target, fixture.Request, fixture.Media);
                }
                else
                {
                    fixture.Navigate();
                    if (state == "release") MoviePilotPosterTransition.Release(fixture.Target);
                    if (state == "disabled") HomeMotion.Change(false);
                    if (state == "stopped") fixture.Frame.StopNavigation();
                    if (state == "failed") fixture.Frame.FailNavigation();
                }
                fixture.Animation.Complete();
                Assert.Equal(1, fixture.Receipts.Count(receipt => receipt.Terminal));
                Assert.False(fixture.Receipts.Last().Completed);
                Assert.Equal(0, fixture.Brush.Observers);
            }
        });
        Test("热门原生TryStart同步完成仍只报告启动与唯一完成", () =>
        {
            using var fixture = new Fixture(); fixture.Prepare();
            fixture.Animation.Starting = fixture.Animation.Complete;
            fixture.Navigate();
            Assert.Equal(2, fixture.Receipts.Count);
            Assert.True(fixture.Receipts.Last().Completed);
            Assert.Equal(0, fixture.Brush.Observers);
        });
        Test("热门完成回执同步准备下一张时，旧票不会取消新票", () =>
        {
            using var fixture = new Fixture(); fixture.Prepare(); fixture.Navigate();
            var first = fixture.Animation;
            var nextSource = new Border { Parent = fixture.Target, XamlRoot = fixture.Frame.XamlRoot };
            var nextBrush = new ImageBrush { ImageSource = new BitmapImage() };
            MoviePilotPosterTransition.Observe(fixture.Frame, receipt =>
            {
                if (receipt.Completed)
                    Assert.True(MoviePilotPosterTransition.Prepare(fixture.Frame, nextSource, nextBrush, fixture.Media));
            });
            first.Complete();
            Assert.True(MoviePilotPosterTransition.IsPrepared(fixture.Frame, fixture.Request));
            Assert.Equal(0, fixture.Animation.CancelCalls);
            MoviePilotPosterTransition.Cancel(fixture.Frame);
            Assert.Equal(0, nextBrush.Observers);
        });
        Test("热门启动拒绝和平台异常仍回退页面", () =>
        {
            foreach (var state in new[] { "rejected", "throws", "prepare" })
            {
                using var fixture = new Fixture();
                if (state == "prepare")
                {
                    ConnectedAnimationService.ThrowOnPrepare = true;
                    Assert.False(MoviePilotPosterTransition.Prepare(fixture.Frame, fixture.Source, fixture.Brush, fixture.Media));
                }
                else
                {
                    fixture.Prepare();
                    fixture.Animation.Starts = state != "rejected";
                    fixture.Animation.ThrowOnStart = state == "throws";
                    fixture.Navigate();
                    Assert.False(fixture.Receipts.Last().Started);
                    Assert.True(fixture.Receipts.Last().Terminal);
                }
                Assert.Equal(0, fixture.Brush.Observers);
            }
        });
    }

    private sealed class Fixture : IDisposable
    {
        internal Frame Frame { get; } = new();
        internal Page SourcePage { get; } = new();
        internal Border Source { get; } = new();
        internal ImageBrush Brush { get; } = new();
        internal BitmapImage Picture { get; } = new();
        internal MoviePilotMedia Media { get; } = new();
        internal MoviePilotSubscriptionPage Target { get; } = new();
        internal MoviePilotSubscriptionRequest Request { get; }
        internal List<CardDetailTransitionReceipt> Receipts { get; } = [];
        internal ConnectedAnimation Animation => ConnectedAnimationService.Created.Last();
        internal Fixture()
        {
            HomeMotion.Preference = true;
            UISettings.Enabled = true;
            UISettings.AddFailure = UISettings.EventFailure.None;
            UISettings.RemoveFailure = UISettings.EventFailure.None;
            ConnectedAnimationService.ThrowOnPrepare = false;
            ConnectedAnimationService.Preparing = null;
            var root = new XamlRoot { Content = new FrameworkElement { ActualWidth = 1280, ActualHeight = 900 } };
            Frame.XamlRoot = SourcePage.XamlRoot = Source.XamlRoot = Target.XamlRoot = root;
            Frame.Content = SourcePage;
            SourcePage.Frame = Frame;
            Source.Parent = SourcePage;
            Brush.ImageSource = Picture;
            Target.Frame = Frame;
            Target.ConnectedPosterSurface.Parent = Target;
            Target.ConnectedPosterSurface.XamlRoot = root;
            Request = new(new(), Media: Media);
            Target.Request = Request;
        }
        internal void Prepare()
        {
            Assert.True(MoviePilotPosterTransition.Prepare(Frame, Source, Brush, Media));
            Assert.NotNull(MoviePilotPosterTransition.Observe(Frame, Receipts.Add));
        }
        internal void Navigate()
        {
            Frame.Navigate(Request);
            Frame.Content = Target;
            MoviePilotPosterTransition.Attach(Target, Request, Media);
        }
        public void Dispose()
        {
            MoviePilotPosterTransition.Cancel(Frame);
            Frame.DispatcherQueue.Drain();
            Assert.Equal(0, Brush.Observers);
            Assert.False(Target.HasLoadedHandlers || Target.HasLayoutHandlers || Target.HasUnloadedHandlers);
            Assert.Null(HomeMotion.Handlers);
            Assert.True(UISettings.Created.All(settings => settings.Handlers is null));
            HomeMotion.Preference = true;
            UISettings.Enabled = true;
            ConnectedAnimationService.ThrowOnPrepare = false;
        }
    }
}
