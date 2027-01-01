using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Emby;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class Program
{
    private sealed class ReturnPage(object key) : Page, IConnectedPosterPage
    {
        public object PosterReturnKey { get; set; } = key;
        public bool BrokenLayout { get; set; }
        public bool BrokenConfig { get; set; }
        public void ConfigureForward(ConnectedAnimation animation)
        {
            if (BrokenConfig) throw new InvalidOperationException("platform");
        }
        public bool PosterLayoutReady { get; set; }
        public PosterCard? Target { get; set; }
        public Action? Querying { get; set; }
        public PosterCard? ReturningPoster(string identity, PosterCard? original)
        {
            Querying?.Invoke();
            return BrokenLayout ? throw new InvalidOperationException("detached") : Target;
        }
    }

    private static ReturnPage OpenPoster(Fixture fixture)
    {
        var page = new ReturnPage(new object()) { XamlRoot = fixture.Frame.XamlRoot, Target = fixture.Source };
        fixture.Frame.Content = page;
        fixture.Source.Parent = page;
        Assert.True(fixture.Prepare());
        fixture.Frame.Content = fixture.Target;
        CardDetailTransition.Attach(fixture.Target, fixture.Item);
        ConnectedAnimationService.Created.Last().Complete();
        return page;
    }

    private static PosterCard RebuildPoster(Fixture fixture, ReturnPage page)
    {
        var card = new PosterCard { XamlRoot = page.XamlRoot, Parent = page };
        card.Card!.Item = new EmbyItem { Source = fixture.Item.Source };
        card.ConnectedPoster.Parent = card;
        card.ConnectedPoster.XamlRoot = page.XamlRoot;
        card.ConnectedPoster.Source = new BitmapSource();
        page.Target = card;
        return card;
    }

    private static void RenderReturn(Fixture fixture)
    {
        fixture.Frame.DispatcherQueue.Drain();
        CompositionTarget.Render();
        fixture.Frame.DispatcherQueue.Drain();
    }

    private static void RegisterPosterReturn()
    {
        Test("返回查容器期间离页，查询结果不能重新遮住已经释放的表面", () =>
        {
            using var fixture = new Fixture();
            var page = OpenPoster(fixture);
            Assert.True(CardDetailTransition.BeginReturn(fixture.Target));
            fixture.Frame.Content = page;
            CardDetailTransition.CompleteReturn(fixture.Frame);
            var returning = ConnectedAnimationService.Created.Last();
            page.Querying = () => fixture.Frame.Navigate(new object());
            RenderReturn(fixture);
            Assert.False(CardDetailTransition.Returning(fixture.Frame));
            Assert.False(CompositionTarget.Listening);
            Assert.Equal(0, returning.StartCalls);
            Assert.Equal(1d, fixture.Source.ConnectedPosterSurface.Opacity);
        });
        foreach (var outcome in new[] { "同步完成", "启动拒绝", "离页", "切精简" })
            Test("已恢复页面原生起跑中" + outcome + "时只结算当前返回，不残留采帧或遮罩", () =>
            {
                using var fixture = new Fixture();
                var page = OpenPoster(fixture);
                Assert.True(CardDetailTransition.BeginReturn(fixture.Target));
                fixture.Frame.Content = page;
                page.PosterLayoutReady = true;
                CardDetailTransition.CompleteReturn(fixture.Frame);
                var returning = ConnectedAnimationService.Created.Last();
                returning.Starts = outcome != "启动拒绝";
                returning.Starting = () =>
                {
                    if (outcome == "离页") fixture.Frame.Navigate(new object());
                    else if (outcome == "切精简") HomeMotion.Change(true, reduced: true);
                    else returning.Complete();
                };
                RenderReturn(fixture);
                RenderReturn(fixture);
                Assert.Equal(1, returning.StartCalls);
                Assert.False(CardDetailTransition.Returning(fixture.Frame));
                Assert.False(CompositionTarget.Listening);
                Assert.False(DispatcherTimer.Created.Last().IsRunning);
                Assert.Equal(1d, fixture.Source.ConnectedPosterSurface.Opacity);
                Assert.Null(returning.Handlers);
            });
        Test("主页未恢复时不能用可见的中途位置，几何落稳后只启动一次", () =>
        {
            using var fixture = new Fixture();
            var page = OpenPoster(fixture);
            Assert.True(CardDetailTransition.BeginReturn(fixture.Target));
            fixture.Frame.Content = page;
            CardDetailTransition.CompleteReturn(fixture.Frame);
            var returning = ConnectedAnimationService.Created.Last();
            RenderReturn(fixture);
            RenderReturn(fixture);
            Assert.Equal(0, returning.StartCalls);
            Assert.Equal(0d, fixture.Source.ConnectedPosterSurface.Opacity);
            page.PosterLayoutReady = true;
            RenderReturn(fixture);
            fixture.Source.ConnectedPoster.Y = 316;
            RenderReturn(fixture);
            Assert.Equal(0, returning.StartCalls);
            RenderReturn(fixture);
            Assert.Equal(1, returning.StartCalls);
            Assert.False(CompositionTarget.Listening);
            Assert.Equal(1d, fixture.Source.ConnectedPosterSurface.Opacity);
            returning.Complete();
            Assert.False(CardDetailTransition.Returning(fixture.Frame));
        });
        Test("深滚后释放旧页，按原请求确认新容器且等同图实际到达", () =>
        {
            using var fixture = new Fixture();
            var previous = OpenPoster(fixture);
            fixture.Source.Card = null;
            Assert.True(CardDetailTransition.BeginReturn(fixture.Target));
            var page = new ReturnPage(previous.PosterReturnKey) { XamlRoot = fixture.Frame.XamlRoot };
            fixture.Frame.Content = page;
            CardDetailTransition.CompleteReturn(fixture.Frame);
            RenderReturn(fixture);
            var current = RebuildPoster(fixture, page);
            page.PosterLayoutReady = true;
            var artwork = current.Card!.LoadedPosterArtwork;
            current.Card.ImagePending = true;
            current.Card.LoadedPosterArtwork = null;
            RenderReturn(fixture);
            var returning = ConnectedAnimationService.Created.Last();
            Assert.Equal(0, returning.StartCalls);
            current.Card.LoadedPosterArtwork = artwork;
            current.Card.ImagePending = false;
            RenderReturn(fixture);
            RenderReturn(fixture);
            Assert.Equal(1, returning.StartCalls);
            Assert.True(ReferenceEquals(current.ConnectedPosterSurface, returning.LastTarget));
            Assert.False(CompositionTarget.Listening);
            returning.Complete();
            Assert.False(CardDetailTransition.Returning(fixture.Frame));
        });
        Test("返回已开始时，准备阶段迟到的超时不能打断刚启动的动画", () =>
        {
            using var fixture = new Fixture();
            var page = OpenPoster(fixture);
            Assert.True(CardDetailTransition.BeginReturn(fixture.Target));
            fixture.Frame.Content = page;
            CardDetailTransition.CompleteReturn(fixture.Frame);
            var timer = DispatcherTimer.Created.Last();
            var expired = timer.CapturePostedTick();
            page.PosterLayoutReady = true;
            RenderReturn(fixture);
            RenderReturn(fixture);
            expired();
            Assert.True(CardDetailTransition.Started(fixture.Frame));
            Assert.True(timer.IsRunning);
            timer.Fire();
            Assert.False(CardDetailTransition.Returning(fixture.Frame));
            Assert.False(timer.IsRunning);
            Assert.Equal(1d, fixture.Source.ConnectedPosterSurface.Opacity);
        });
        Test("返回等候时容器换项，旧表面立即还原，新表面重新核定两帧", () =>
        {
            using var fixture = new Fixture();
            var page = OpenPoster(fixture);
            Assert.True(CardDetailTransition.BeginReturn(fixture.Target));
            fixture.Frame.Content = page;
            CardDetailTransition.CompleteReturn(fixture.Frame);
            CardDetailTransition.CompleteReturn(fixture.Frame);
            page.PosterLayoutReady = true;
            RenderReturn(fixture);
            var card = RebuildPoster(fixture, page);
            RenderReturn(fixture);
            Assert.Equal(1d, fixture.Source.ConnectedPosterSurface.Opacity);
            Assert.Equal(0d, card.ConnectedPosterSurface.Opacity);
            RenderReturn(fixture);
            Assert.Equal(1d, card.ConnectedPosterSurface.Opacity);
            Assert.Equal(1, ConnectedAnimationService.Created.Last().StartCalls);
            Assert.False(CompositionTarget.Listening);
        });
        Test("前进配置拒绝后释放原生准备并退回普通导航", () =>
        {
            using var fixture = new Fixture();
            var page = new ReturnPage(new object()) { XamlRoot = fixture.Frame.XamlRoot, Target = fixture.Source, BrokenConfig = true };
            fixture.Frame.Content = page;
            fixture.Source.Parent = page;
            Assert.False(fixture.Prepare());
            Assert.False(CardDetailTransition.Started(fixture.Frame));
            Assert.False(CompositionTarget.Listening);
        });
        foreach (var stop in new[] { "不同请求", "不同账号", "另一条目", "新图", "出屏", "离页", "系统关闭", "超时", "拒绝开始", "树已断开" })
            Test("返回等待中途「" + stop + "」时不交给错误的落点，退订后陈旧帧无效", () =>
            {
                using var fixture = new Fixture();
                var page = OpenPoster(fixture);
                Assert.True(CardDetailTransition.BeginReturn(fixture.Target));
                fixture.Frame.Content = page;
                CardDetailTransition.CompleteReturn(fixture.Frame);
                var returning = ConnectedAnimationService.Created.Last();
                RenderReturn(fixture);
                var late = CompositionTarget.LateRender();
                Assert.Equal(0, returning.StartCalls);
                var card = RebuildPoster(fixture, page);
                page.PosterLayoutReady = true;
                switch (stop)
                {
                    case "树已断开": page.BrokenLayout = true; break;
                    case "不同请求": page.PosterReturnKey = new object(); break;
                    case "不同账号": card.Card!.Item.Source = new(); break;
                    case "另一条目": card.Card!.Item.IdentityKey += "-other"; break;
                    case "新图": card.Card!.LoadedPosterArtwork = new("item", "Primary", "new"); break;
                    case "出屏": card.ConnectedPoster.Y = 2000; break;
                    case "离页": fixture.Frame.Navigate(new object()); break;
                    case "系统关闭": UISettings.Change(false); break;
                    case "超时": DispatcherTimer.Created.Last().Fire(); break;
                    case "拒绝开始": returning.Starts = false; break;
                }
                RenderReturn(fixture);
                RenderReturn(fixture);
                Assert.False(CardDetailTransition.Returning(fixture.Frame));
                Assert.False(CompositionTarget.Listening);
                late();
                RenderReturn(fixture);
                Assert.Equal(stop == "拒绝开始" ? 1 : 0, returning.StartCalls);
                Assert.Equal(1d, fixture.Source.ConnectedPosterSurface.Opacity);
                Assert.Equal(1d, card.ConnectedPosterSurface.Opacity);
            });
    }
}
