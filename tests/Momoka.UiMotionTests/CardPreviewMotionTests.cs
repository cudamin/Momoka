using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;
using Bitmap = Momoka.Shell.Views.CardPreview.BitmapImage;

namespace Momoka.Tests;

internal static class CardPreviewMotionTests
{
    internal static void Register()
    {
        Preview("完整展开与收回沿用原弹簧，反向和换档拒收旧时钟", UiAnimationLevel.Full, p =>
        {
            p.PlayEnter();
            var enter = p.DispatcherQueue.LastTimer!;
            var stale = enter.Stale();
            Assert.Equal(TimeSpan.FromMilliseconds(250), enter.Interval);
            Assert.Equal(.82f, p.State.Current!.DampingRatio);
            Assert.Equal(TimeSpan.FromMilliseconds(250 / 6d), p.State.Current!.Period);
            var baseline = p.State.Stops;
            var closed = 0;
            p.PlayExit(() => closed++);
            var exit = p.DispatcherQueue.LastTimer!;
            var late = exit.Stale();
            Assert.Equal(0, enter.Handlers);
            Assert.Equal(TimeSpan.FromMilliseconds(167), exit.Interval);
            Assert.Equal(1f, p.State.Current!.DampingRatio);
            Assert.Equal(TimeSpan.FromMilliseconds(167 / 7.5), p.State.Current!.Period);
            p.PlayEnter();
            Assert.Equal(baseline, p.State.Stops);
            Assert.Equal(0, exit.Handlers);
            var current = p.DispatcherQueue.LastTimer!;
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
            stale();
            late();
            Assert.True(current.IsRunning && p.State.Current?.FinalValue == 1);
            Assert.Equal(0, closed);
            var art = new Bitmap();
            p.SetArtwork(art);
            HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
            Assert.Equal(0, current.Handlers);
            Assert.Null(p.State.Current);
            Assert.Equal(1f, p.State.Progress);
            Assert.True(ReferenceEquals(art, p.PreviewImage.Source));
            Assert.Equal(0, Storyboard.Count);
        });

        foreach (var closing in new[] { false, true })
            foreach (var phase in new[] { "Create", "Configure", "Start", "Timer", "Dispose" })
                Preview($"完整预览弹簧故障后沿当前方向落定一次，旧时钟不影响复用，收起={closing}，阶段={phase}", UiAnimationLevel.Full, p =>
                {
                    HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
                    var closed = 0;
                    p.PlayEnter();
                    if (!closing) p.PlayExit(() => closed++);
                    var previous = p.DispatcherQueue.LastTimer!;
                    var stale = previous.Stale();
                    var starts = p.State.Starts;
                    if (phase == "Create") p.State.CreateFailure = new NotSupportedException("fixture-detail");
                    if (phase == "Configure") p.State.ConfigurationFailure = new ObjectDisposedException("fixture-detail");
                    if (phase == "Start") p.State.StartFailure = new COMException("fixture-detail");
                    if (phase == "Dispose") p.State.DisposeFailure = new COMException("fixture-detail");
                    p.DispatcherQueue.RejectTimer = phase == "Timer";
                    var sink = new RingBufferLogSink();
                    Log.UseSink(sink);
                    try
                    {
                        if (closing) p.PlayExit(() => { closed++; p.Reset(); });
                        else p.PlayEnter();
                        Assert.Equal(closing ? 1 : 0, closed);
                        Assert.Equal(closing ? Visibility.Collapsed : Visibility.Visible, p.Panel.Visibility);
                        Assert.Equal(closing ? 0f : 1f, p.State.Progress);
                        Assert.Equal(starts + (phase is "Start" or "Timer" or "Dispose" ? 1 : 0), p.State.Starts);
                        Assert.Null(p.State.Current);
                        Assert.Equal(0, previous.Handlers);
                        Assert.Equal(0, p.DispatcherQueue.LastTimer!.Handlers);
                        Assert.False(p.DispatcherQueue.LastTimer!.IsRunning);
                        Assert.Equal(0, Storyboard.Count);
                        Assert.Equal(UiAnimationLevel.Full, HomeMotion.PreferenceLevel);
                        Assert.True(HomeMotion.GpuPreferenceEnabled);
                        var warning = sink.Snapshot().Single();
                        Assert.Equal(LogLevel.Warn, warning.Level);
                        Assert.Contains(nameof(CardPreview), warning.Message);
                        Assert.Contains("Spring" + phase, warning.Message);
                        Assert.True(warning.Detail is null && !warning.Message.Contains("fixture-detail"));
                    }
                    finally { Log.UseSink(NullLogSink.Instance); }
                    p.State.CreateFailure = p.State.ConfigurationFailure = p.State.StartFailure = p.State.DisposeFailure = null;
                    p.DispatcherQueue.RejectTimer = false;
                    p.PlayEnter();
                    var next = p.DispatcherQueue.LastTimer!;
                    stale();
                    Assert.True(next.IsRunning && p.State.Current?.FinalValue == 1);
                    Assert.Equal(Visibility.Visible, p.Panel.Visibility);
                    HomeMotion.ApplyPreference(UiAnimationLevel.Off, true);
                    Assert.Equal(0, next.Handlers);
                    Assert.Null(p.State.Current);
                    Assert.Equal(1f, p.State.Progress);
                    Assert.Equal(closing ? 1 : 0, closed);
                });

        Preview("弹簧无法创建时，收尾回调的业务异常仍交还调用者且只执行一次", UiAnimationLevel.Full, p =>
        {
            p.PlayEnter();
            var stale = p.DispatcherQueue.LastTimer!.Stale();
            p.State.CreateFailure = new COMException();
            var closed = 0;
            Assert.Throws<InvalidOperationException>(() => p.PlayExit(() => { closed++; throw new InvalidOperationException("业务回调"); }));
            stale();
            Assert.Equal(1, closed);
            Assert.Null(p.State.Current);
            Assert.Equal(Visibility.Collapsed, p.Panel.Visibility);
        });

        Preview("精简只淡变，延迟首帧、折返、迟到回调和切完整都不闪回", UiAnimationLevel.Reduced, p =>
        {
            Storyboard.DeferFirstTick = true;
            p.PlayEnter();
            var enter = Fade(p.Panel, 100);
            var stale = enter.CapturePostedCompletion();
            Assert.Equal(0d, p.Panel.Opacity);
            Assert.Equal(1f, p.State.Progress);
            Assert.Equal(0, p.State.Starts);
            Assert.Null(p.DispatcherQueue.LastTimer);
            Storyboard.Advance(31);
            var middle = p.Panel.Opacity;
            Assert.True(middle is > 0 and < 1);
            var closed = 0;
            p.PlayExit(() => closed++);
            Assert.Equal(middle, p.Panel.Opacity);
            var exit = Fade(p.Panel, 100);
            var late = exit.CapturePostedCompletion();
            HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
            Assert.True(ReferenceEquals(exit, Storyboard.Active.Single()));
            Storyboard.Advance(23);
            var reverse = p.Panel.Opacity;
            Assert.True(reverse > 0 && reverse < middle);
            p.PlayEnter();
            Assert.Equal(reverse, p.Panel.Opacity);
            stale();
            late();
            Assert.Equal(0, closed);
            Assert.Equal(Visibility.Visible, p.Panel.Visibility);
            var reopening = Fade(p.Panel, 100);
            p.IsLoaded = false;
            p.RaiseUnload();
            p.RaiseLoaded();
            Assert.True(ReferenceEquals(reopening, Storyboard.Active.Single()));
            Assert.Equal(1, UISettings.Created.Sum(s => s.SubscriptionCount));
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
            Assert.Equal(1d, p.Panel.Opacity);
            Assert.Equal(0, Storyboard.Count);
            p.PlayExit(() => { closed++; p.Reset(); p.PlayEnter(); });
            var posted = p.DispatcherQueue.LastTimer!.Stale();
            HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
            posted();
            Assert.Equal(1, closed);
            Assert.Null(p.State.Current);
            Fade(p.Panel, 100);
            Storyboard.Advance(100);
            Assert.Equal(1d, p.Panel.Opacity);
            Assert.Equal(Visibility.Visible, p.Panel.Visibility);
        });

        foreach (var pending in new[] { true, false })
            Preview($"交叉淡化切精简只交出最后一张图，后续到图继续短淡入，另有待交接图={pending}", UiAnimationLevel.Full, p =>
            {
                p.DispatcherQueue.RejectTimer = true;
                p.PlayEnter();
                var first = new Bitmap();
                var second = new Bitmap();
                p.SetArtwork(first);
                var old = Fade(p.TransitionImage, 200);
                var stale = old.CapturePostedCompletion();
                Storyboard.Advance(100);
                Assert.Equal(.5d, p.TransitionImage.Opacity);
                Assert.Equal(1d, p.Panel.Opacity);
                if (pending) p.SetArtwork(second);
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false);
                var current = pending ? second : first;
                Assert.True(ReferenceEquals(current, p.PreviewImage.Source));
                Assert.Null(p.TransitionImage.Source);
                Assert.Equal(0d, p.TransitionImage.Opacity);
                var next = new Bitmap();
                p.SetArtwork(next);
                var fade = Fade(p.TransitionImage, 100);
                stale();
                Assert.True(ReferenceEquals(next, p.TransitionImage.Source));
                Assert.True(ReferenceEquals(current, p.PreviewImage.Source));
                fade.StopFailure = new COMException();
                Storyboard.Advance(100);
                Assert.True(ReferenceEquals(next, p.PreviewImage.Source));
                Assert.Null(p.TransitionImage.Source);
                Assert.Equal(0, Storyboard.Count);
            });

        Preview("图片淡到中途退出首帧保留两图，切档只收一次，迟到图片不能复活", UiAnimationLevel.Reduced, p =>
        {
            var original = p.PreviewImage.Source;
            var newest = new Bitmap();
            p.PlayEnter();
            p.SetArtwork(new Bitmap());
            p.SetArtwork(newest);
            Storyboard.Advance(100);
            Storyboard.Advance(44);
            var opacity = p.TransitionImage.Opacity;
            Assert.True(opacity is > 0 and < 1);
            var closed = 0;
            p.PlayExit(() => { closed++; p.Reset(); });
            Assert.Equal(opacity, p.TransitionImage.Opacity);
            Assert.True(ReferenceEquals(original, p.PreviewImage.Source));
            Assert.True(ReferenceEquals(newest, p.TransitionImage.Source));
            Assert.Equal(2, Storyboard.Count);
            var posted = Storyboard.Active.Select(b => b.CapturePostedCompletion()).ToArray();
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
            foreach (var complete in posted) complete();
            p.SetArtwork(new Bitmap());
            Assert.Equal(1, closed);
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(Visibility.Collapsed, p.Panel.Visibility);
            Assert.Null(p.PreviewImage.Source);
            Assert.Null(p.TransitionImage.Source);
        });

        Preview("精简自然收起后再开，旧完成事件不清掉新卡，迟到订阅海报不覆盖宽图", UiAnimationLevel.Reduced, p =>
        {
            p.PlayEnter();
            Storyboard.Advance(100);
            var closed = 0;
            p.PlayExit(() => { closed++; p.Reset(); });
            var exit = Fade(p.Panel, 100);
            var posted = exit.CapturePostedCompletion();
            Storyboard.Advance(99);
            Assert.Equal(0, closed);
            Storyboard.Advance(1);
            Assert.Equal(1, closed);
            Assert.Equal(0, exit.CompletionSubscriptionCount);
            Assert.Equal(Visibility.Collapsed, p.Panel.Visibility);
            p.BindSubscription();
            p.PlayEnter();
            var poster = new Bitmap();
            p.SetSubscriptionPoster(poster);
            Assert.True(ReferenceEquals(poster, p.PreviewImage.Source));
            posted();
            Assert.Equal(1, closed);
            Assert.Equal(Visibility.Visible, p.Panel.Visibility);
            var wide = new Bitmap();
            p.SetArtwork(wide);
            Storyboard.Advance(100);
            Storyboard.Advance(100);
            p.SetSubscriptionPoster(new Bitmap());
            Assert.True(ReferenceEquals(wide, p.PreviewImage.Source));
            Assert.Equal(0, Storyboard.Count);
        });

        Preview("禁动画、平台拒绝启动、跨线程旧通知和复用都有确定落点", UiAnimationLevel.Off, p =>
        {
            p.PlayEnter();
            var closed = 0;
            p.PlayExit(() => closed++);
            Assert.Equal(1, closed);
            Assert.Equal(0, p.State.Starts);
            Assert.Equal(0, Storyboard.Begun.Count);
            HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false);
            Storyboard.ThrowOnBegin = true;
            p.PlayEnter();
            Assert.Equal(1d, p.Panel.Opacity);
            p.PlayExit(() => closed++);
            Assert.Equal(2, closed);
            Assert.Equal(Visibility.Collapsed, p.Panel.Visibility);
            Storyboard.ThrowOnBegin = false;
            p.PlayEnter();
            var queue = p.DispatcherQueue;
            queue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            UISettings.SetAnimationsEnabled(true);
            queue.HasThreadAccess = true;
            Assert.True(queue.PendingCount > 0);
            p.Reset();
            p.PlayEnter();
            var next = Fade(p.Panel, 100);
            queue.Drain();
            Assert.True(ReferenceEquals(next, Storyboard.Active.Single()));
            UISettings.SetAnimationsEnabled(false);
            Assert.Equal(1d, p.Panel.Opacity);
            Assert.Equal(0, Storyboard.Count);
        });

        Preview("媒体和订阅按钮只响应当前可用目标，退场屏蔽迟到事件，切档不抢焦点", UiAnimationLevel.Reduced, p =>
        {
            var calls = new List<string>();
            p.PlayRequested += (_, _) => calls.Add("play");
            p.DetailsRequested += (_, _) => calls.Add("details");
            p.EditRequested += (_, _) => calls.Add("edit");
            p.PlayEnter();
            p.DetailsButton.Focus(FocusState.Keyboard);
            p.PlayButton.Invoke();
            p.EditSubscriptionButton.Invoke();
            p.DetailsButton.Invoke();
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
            Assert.Equal(FocusState.Keyboard, p.DetailsButton.FocusState);
            Assert.Equal(1, p.DetailsButton.FocusCalls);
            // 屏蔽物理指针的匿名宿主仍可通过键盘和 UIA 操作已展开面板。
            p.IsHitTestVisible = false;
            p.DetailsButton.Invoke();
            Assert.Equal("play,details,details", string.Join(",", calls));
            p.PlayExit(p.Reset);
            p.PlayButton.Invoke();
            p.IsHitTestVisible = true;
            p.DetailsButton.Invoke();
            p.PlayEnter();
            p.PlayButton.Visibility = Visibility.Collapsed;
            p.EditSubscriptionSlot.Visibility = Visibility.Visible;
            p.PlayButton.Invoke();
            p.EditSubscriptionButton.Invoke();
            p.Reset();
            p.EditSubscriptionButton.Invoke();
            Assert.Equal("play,details,details,edit", string.Join(",", calls));
        });

        Test("预览补读时按下再释放，离开前不可重开，操作区和其他浮层也会拦截", () =>
        {
            var host = new MemoryCoverHoverHost { Cursor = (25, 25) };
            var session = host.CreateSession();
            void Dwell()
            {
                session.OnPointerEntered(true);
                host.Clock += PosterHoverDwell.DelayMs;
                host.FireDwellTimer();
            }
            Dwell();
            Assert.Equal(1, host.RequestedOpenPreviews);
            var read = session.BeginPreviewRead();
            session.OnPointerPressed(true);
            session.OnPointerMoved(true, true);
            session.OnPointerReleased();
            Assert.False(session.TryCompletePreviewRead(read));
            Dwell();
            Assert.True(session.IsSuppressed);
            Assert.Equal(1, host.RequestedOpenPreviews);
            host.Cursor = (125, 25);
            session.OnPointerExited(false);
            host.Cursor = (25, 25);
            host.ActionButtonBounds = (20, 20, 10, 10);
            Dwell();
            host.ActionButtonBounds = null;
            host.AnotherPopupOpen = true;
            Dwell();
            Assert.Equal(1, host.RequestedOpenPreviews);
            host.AnotherPopupOpen = false;
            Dwell();
            Assert.Equal(2, host.RequestedOpenPreviews);
            Assert.True(session.TryCompletePreviewRead(session.BeginPreviewRead()));
        });
    }

    private static Storyboard Fade(FrameworkElement target, int milliseconds)
    {
        var board = Storyboard.Active.Single(b => ReferenceEquals(b.Children.Single().Target, target));
        Assert.Equal("Opacity", board.Children.Single().Property);
        Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), board.Children.Single().Duration.TimeSpan);
        return board;
    }

    private static void Preview(string name, UiAnimationLevel level, Action<CardPreview> verify) => Test(name, () =>
    {
        Storyboard.Reset();
        UISettings.Reset();
        HomeMotion.ApplyPreference(level, false);
        var preview = new CardPreview();
        preview.PreviewImage.Source = new Bitmap();
        try { verify(preview); }
        finally
        {
            preview.Reset();
            Storyboard.Reset();
            UISettings.Reset();
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
        }
    });
}
