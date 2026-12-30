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
        Test("订阅库详情分区封面沿原生前进端点移动并复用来源图，完成只结算一次", () =>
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
        Test("订阅库详情分区来源离页清图时保留平台快照，完成后解除绑定保护", () =>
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
        Test("订阅库详情分区准备快照前终止来源到图淡入，保留不透明海报", () =>
        {
            using var fixture = new Fixture();
            fixture.Source.Opacity = .25;
            fixture.Prepare();
            Assert.True(ArtworkArrival.Stopped.Any(element => ReferenceEquals(element, fixture.Source)));
            Assert.Equal(1d, fixture.Source.Opacity);
            Assert.True(ReferenceEquals(fixture.Picture, fixture.Brush.ImageSource));
        });
        Test("订阅库详情分区清图补回后终止重启的到图淡入", () =>
        {
            using var fixture = new Fixture();
            fixture.Prepare();
            var stops = ArtworkArrival.Stopped.Count;
            fixture.Source.Opacity = .2;
            fixture.Brush.ImageSource = null;
            Assert.True(ArtworkArrival.Stopped.Count > stops);
            Assert.True(ReferenceEquals(fixture.Source, ArtworkArrival.Stopped.Last()));
            Assert.Equal(1d, fixture.Source.Opacity);
            Assert.True(ReferenceEquals(fixture.Picture, fixture.Brush.ImageSource));
        });
        Test("订阅库详情分区完成清理清图后停止到图淡入并释放图片保护", () =>
        {
            using var fixture = new Fixture();
            fixture.Prepare();
            fixture.Brush.ImageSource = null;
            fixture.Navigate();
            var stops = ArtworkArrival.Stopped.Count;
            fixture.Source.Opacity = .3;
            fixture.Animation.Complete();
            Assert.True(ArtworkArrival.Stopped.Count > stops);
            Assert.True(ReferenceEquals(fixture.Source, ArtworkArrival.Stopped.Last()));
            Assert.Equal(1d, fixture.Source.Opacity);
            Assert.Null(fixture.Brush.ImageSource);
            Assert.Equal(0, fixture.Brush.Observers);
            Assert.True(fixture.Receipts.Last().Completed);
        });
        Test("订阅库详情分区前进不降级目标已有高清图", () =>
        {
            using var fixture = new Fixture();
            var highQuality = new BitmapImage();
            fixture.Target.Poster = highQuality;
            fixture.Prepare(); fixture.Navigate();
            Assert.True(ReferenceEquals(highQuality, fixture.Target.Poster));
            Assert.Equal(1, fixture.Animation.StartCalls);
        });
        Test("订阅库详情分区目标首轮未排版时等布局，排好后可在Loaded前起跑", () =>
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
        Test("订阅库详情分区封面身份或图片版本更换不会借用旧票", () =>
        {
            foreach (var media in new[] { new MoviePilotMedia { MediaId = "other" }, new MoviePilotMedia { PosterUrl = "changed" },
                new MoviePilotMedia { ConnectionStamp = "other" }, new MoviePilotMedia { Season = 2 },
                new MoviePilotMedia { MediaSource = "douban" }, new MoviePilotMedia { Type = "电视剧" } })
            {
                using var fixture = new Fixture(); fixture.Prepare();
                var request = fixture.Request with { Media = media };
                Assert.False(MoviePilotPosterTransition.IsPrepared(fixture.Frame, request));
                fixture.Frame.Navigate(request);
                Assert.Equal(1, fixture.Animation.CancelCalls);
                Assert.Equal(0, fixture.Brush.Observers);
            }
        });
        Test("订阅库详情分区请求按订阅媒体匹配，非默认季与媒体身份可到达", () =>
        {
            var media = new MoviePilotMedia
            {
                ConnectionStamp = "second-connection",
                MediaSource = "douban",
                MediaId = "series-314",
                Type = "电视剧",
                Season = 3,
                PosterUrl = "https://fixture.invalid/season-three"
            };
            using var fixture = new Fixture(media);
            var request = fixture.Request with
            {
                Subscription = new(media),
                Media = new MoviePilotMedia { MediaId = "unrelated-fallback", Season = 1 }
            };
            fixture.Target.Request = request;
            fixture.Prepare();
            Assert.True(MoviePilotPosterTransition.IsPrepared(fixture.Frame, request),
                "海报墙发送 Subscription，请求里的备用 Media 不得盖过订阅身份");
            fixture.Navigate(request);
            Assert.True(ReferenceEquals(fixture.Picture, fixture.Target.Poster));
            Assert.Equal(1, fixture.Animation.StartCalls);
            fixture.Animation.Complete();
            Assert.True(fixture.Receipts.Last().Completed);
            Assert.Equal(1, fixture.Receipts.Count(receipt => receipt.Terminal));
        });
        Test("订阅库详情分区请求不借用备用媒体为已换季或换身份的订阅续票", () =>
        {
            var media = new MoviePilotMedia { Type = "电视剧", Season = 3 };
            foreach (var changed in new[]
            {
                media with { Season = 1 },
                media with { MediaId = "other" },
                media with { MediaSource = "douban" },
                media with { Type = "电影" },
                media with { ConnectionStamp = "other" },
                media with { PosterUrl = "https://fixture.invalid/replaced" }
            })
            {
                using var fixture = new Fixture(media);
                fixture.Prepare();
                var request = fixture.Request with { Subscription = new(changed), Media = media };
                Assert.False(MoviePilotPosterTransition.IsPrepared(fixture.Frame, request));
                fixture.Frame.Navigate(request);
                Assert.Equal(1, fixture.Animation.CancelCalls);
                Assert.Equal(0, fixture.Brush.Observers);
                Assert.False(fixture.Receipts.Last().Completed);
            }
        });
        Test("订阅库详情分区请求的原连接失效后不再使用同季票据", () =>
        {
            var media = new MoviePilotMedia { ConnectionStamp = "second-connection", Type = "电视剧", Season = 3 };
            using var fixture = new Fixture(media);
            var request = fixture.Request with { Subscription = new(media), Media = null };
            fixture.Prepare();
            Assert.True(MoviePilotPosterTransition.IsPrepared(fixture.Frame, request));
            request.Service.CurrentStamp = "new-connection";
            Assert.False(MoviePilotPosterTransition.IsPrepared(fixture.Frame, request));
            fixture.Frame.Navigate(request);
            Assert.Equal(1, fixture.Animation.CancelCalls);
            Assert.Equal(0, fixture.Animation.StartCalls);
            Assert.Equal(0, fixture.Brush.Observers);
        });
        Test("订阅库详情分区缺图关动效和不可见源不创建原生动画", () =>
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
        Test("订阅库详情分区导航拒绝时归还来源，不遗留票据", () =>
        {
            using var fixture = new Fixture();
            MoviePilotPosterTransition.Navigate(fixture.SourcePage, fixture.Source, fixture.Brush, fixture.Media, () => { });
            Assert.Null(MoviePilotPosterTransition.Observe(fixture.Frame, _ => { }));
            Assert.Equal(0, fixture.Brush.Observers);
        });
        Test("订阅库详情分区前进账号切换或目标离页取消后迟到完成无效", () =>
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
        Test("订阅库详情分区原生TryStart同步完成仍只报告启动与唯一完成", () =>
        {
            using var fixture = new Fixture(); fixture.Prepare();
            fixture.Animation.Starting = fixture.Animation.Complete;
            fixture.Navigate();
            Assert.Equal(2, fixture.Receipts.Count);
            Assert.True(fixture.Receipts.Last().Completed);
            Assert.Equal(0, fixture.Brush.Observers);
        });
        Test("订阅库详情分区完成回执同步准备下一张时，旧票不会取消新票", () =>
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
        Test("订阅库详情分区启动拒绝和平台异常仍回退页面", () =>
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
        internal MoviePilotMedia Media { get; }
        internal MoviePilotSubscriptionPage Target { get; } = new();
        internal MoviePilotSubscriptionRequest Request { get; }
        internal List<CardDetailTransitionReceipt> Receipts { get; } = [];
        internal ConnectedAnimation Animation => ConnectedAnimationService.Created.Last();
        internal Fixture(MoviePilotMedia? media = null)
        {
            Media = media ?? new();
            HomeMotion.Preference = true;
            UISettings.Enabled = true;
            UISettings.AddFailure = UISettings.EventFailure.None;
            UISettings.RemoveFailure = UISettings.EventFailure.None;
            ConnectedAnimationService.ThrowOnPrepare = false;
            ConnectedAnimationService.Preparing = null;
            ArtworkArrival.Stopped.Clear();
            var root = new XamlRoot { Content = new FrameworkElement { ActualWidth = 1280, ActualHeight = 900 } };
            Frame.XamlRoot = SourcePage.XamlRoot = Source.XamlRoot = Target.XamlRoot = root;
            Frame.Content = SourcePage;
            SourcePage.Frame = Frame;
            Source.Parent = SourcePage;
            Brush.ImageSource = Picture;
            Target.Frame = Frame;
            Target.ConnectedPosterSurface.Parent = Target;
            Target.ConnectedPosterSurface.XamlRoot = root;
            Request = new(new() { CurrentStamp = Media.ConnectionStamp }, Media: Media);
            Target.Request = Request;
        }
        internal void Prepare()
        {
            Assert.True(MoviePilotPosterTransition.Prepare(Frame, Source, Brush, Media));
            Assert.NotNull(MoviePilotPosterTransition.Observe(Frame, Receipts.Add));
        }
        internal void Navigate(MoviePilotSubscriptionRequest? request = null)
        {
            request ??= Request;
            Frame.Navigate(request);
            Frame.Content = Target;
            MoviePilotPosterTransition.Attach(Target, request, request.Subscription?.Media ?? request.Media!);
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
