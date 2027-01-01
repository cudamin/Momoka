using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Shell.Presentation;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class LibraryMotionTests
{
    internal static void Register()
    {
        Test("已选计数按增减方向归位，同数更新保留时钟，连续切换只收尾最后一次", () => At(UiAnimationLevel.Full, false, () =>
        {
            var target = new FrameworkElement { Height = 20 };
            LibraryMotion.Count(target, 0, 0);
            Assert.Null(LibraryMotion.CurrentBoard(target));
            LibraryMotion.Count(target, 0, 20);
            var up = LibraryMotion.CurrentBoard(target)!;
            Assert.Equal(7d, ((CompositeTransform)target.RenderTransform!).TranslateY);
            Storyboard.Advance(35);
            LibraryMotion.Count(target, 20, 20);
            Assert.True(ReferenceEquals(up, LibraryMotion.CurrentBoard(target)));
            LibraryMotion.Count(target, 20, 19);
            Assert.Equal(-7d, ((CompositeTransform)target.RenderTransform!).TranslateY);
            Assert.Equal(1, Storyboard.Count);
            Storyboard.Advance(190);
            Assert.Null(target.RenderTransform);
            Assert.Equal(0, target.FocusCalls);
        }));
        Test("计数未上屏、已隐藏、零高、高对比度不播，也不在恢复后补播", () => At(UiAnimationLevel.Full, true, () =>
        {
            var target = new FrameworkElement { IsLoaded = false, Height = 20 };
            LibraryMotion.Count(target, 0, 1);
            target.RaiseLoaded();
            Assert.Null(LibraryMotion.CurrentBoard(target));
            target.Visibility = Visibility.Collapsed;
            LibraryMotion.Count(target, 1, 2);
            Assert.Null(LibraryMotion.CurrentBoard(target));
            target.Visibility = Visibility.Visible;
            target.Height = 0;
            LibraryMotion.Count(target, 2, 3);
            Assert.Null(LibraryMotion.CurrentBoard(target));
            target.Height = 20;
            AccessibilitySettings.Enabled = true;
            try { LibraryMotion.Count(target, 3, 4); }
            finally { AccessibilitySettings.Enabled = false; }
            Assert.Null(LibraryMotion.CurrentBoard(target));
            Assert.Equal(0, Storyboard.Count);
        }));
        foreach (var level in new[] { UiAnimationLevel.Full, UiAnimationLevel.Reduced, UiAnimationLevel.Off })
            foreach (var gpu in new[] { false, true })
            {
                Test($"媒体库分类签保留起点宽度，精简只做补位，{level} GPU={gpu}", () =>
                    At(level, gpu, () => Library(level, gpu)));
                foreach (var poster in new[] { true, false })
                    Test($"续播离场和补位跟随档位，不改变焦点归属，海报={poster} {level} GPU={gpu}", () =>
                        At(level, gpu, () => Removal(level, gpu, poster)));
            }

        foreach (var poster in new[] { false, true })
            foreach (var reason in new[] { "完整", "关闭", "系统关闭", "启动失败", "回收" })
                Test($"精简离场遇到{reason}释放等待且不干扰下张卡，海报={poster}", () => At(UiAnimationLevel.Reduced, true, () =>
                {
                    UserControl first = poster ? new PosterCard() : new EpisodeRow();
                    var host = new ItemContainer();
                    host.AddVisualChild(first);
                    var focus = first is PosterCard p ? p.RemovalFocus : ((EpisodeRow)first).RemovalFocus;
                    focus.Attach();
                    FocusWatch.RemovalHold Start() => first is PosterCard tile ? tile.BeginRemoval() : ((EpisodeRow)first).BeginRemoval();
                    Storyboard.ThrowOnBegin = reason == "启动失败";
                    using (var hold = Start())
                    {
                        var stale = Storyboard.Active.SingleOrDefault()?.CapturePostedCompletion();
                        Storyboard.Advance(36);
                        switch (reason)
                        {
                            case "完整": HomeMotion.ApplyPreference(UiAnimationLevel.Full, true); break;
                            case "关闭": HomeMotion.ApplyPreference(UiAnimationLevel.Off, true); break;
                            case "系统关闭": UISettings.SetAnimationsEnabled(false); break;
                            case "回收": focus.CancelRemoval(); break;
                        }
                        Assert.True(hold.Completion.IsCompletedSuccessfully);
                        Assert.Equal(reason == "回收", host.IsHitTestVisible);
                        if (reason == "回收")
                        {
                            using var newer = Start();
                            stale!();
                            Assert.False(newer.Completion.IsCompleted);
                            Assert.False(host.IsHitTestVisible);
                        }
                        else stale?.Invoke();
                    }
                    Assert.True(host.IsHitTestVisible);
                    Assert.Equal(1d, first is PosterCard card ? card.RemovalOpacity : ((EpisodeRow)first).RemovalOpacity);
                    focus.Detach();
                }));

        foreach (var reason in new[] { "宿主已释放", "原生时钟断开" })
            Test($"分类滑块遇到{reason}仍然归还底色和变换，重复停止无效", () => At(UiAnimationLevel.Full, true, () =>
            {
                var pill = new FrameworkElement();
                var resets = 0;
                LibraryMotion.SlidePill(pill, 32, .7, () => resets++);
                var board = Storyboard.Active.Single();
                var late = board.CapturePostedCompletion();
                board.StopFailure = reason == "宿主已释放" ? new ObjectDisposedException("分类滑块")
                    : new System.Runtime.InteropServices.COMException("分类滑块");
                pill.RaiseUnload();
                LibraryMotion.Stop(pill);
                late();
                Assert.Equal(1, resets);
                Assert.Null(pill.RenderTransform);
                Assert.Null(LibraryMotion.CurrentBoard(pill));
                Assert.Equal(0, board.CompletionSubscriptionCount);
                Assert.Equal(0, pill.UnloadedSubscriptionCount);
            }));

        foreach (var reason in new[] { "切档", "系统关闭", "离树", "启动失败", "拒绝监听", "覆盖", "反向" })
            Test($"精简分类签{reason}只恢复一次，旧回调不影响新动作", () => At(UiAnimationLevel.Reduced, true, () =>
            {
                var target = new FrameworkElement();
                var resets = 0;
                Storyboard.ThrowOnBegin = reason == "启动失败";
                UISettings.ThrowOnAdd = reason == "拒绝监听";
                LibraryMotion.SlidePill(target, 82, .8, () => resets++);
                var previous = LibraryMotion.CurrentBoard(target);
                var stale = previous?.CapturePostedCompletion();
                var external = new TranslateTransform { X = 42 };
                Storyboard.Advance(36);
                switch (reason)
                {
                    case "切档": HomeMotion.ApplyPreference(UiAnimationLevel.Full, true); break;
                    case "系统关闭": UISettings.SetAnimationsEnabled(false); break;
                    case "离树": target.RaiseUnload(); break;
                    case "覆盖": target.RenderTransform = external; LibraryMotion.Stop(target); break;
                    case "反向": LibraryMotion.SlidePill(target, -48, 1.25, () => resets += 10); break;
                }
                stale?.Invoke();
                Assert.Equal(1, resets);
                if (reason == "反向")
                {
                    Assert.NotNull(LibraryMotion.CurrentBoard(target));
                    Storyboard.Advance(100);
                    Assert.Equal(11, resets);
                }
                Assert.True(ReferenceEquals(target.RenderTransform, reason == "覆盖" ? external : null));
                Assert.Equal(0, target.UnloadedSubscriptionCount);
            }));
    }

    private static void Library(UiAnimationLevel level, bool gpu)
    {
        var full = level == UiAnimationLevel.Full;
        var enabled = level != UiAnimationLevel.Off;
        var resets = 0;
        Check(t => LibraryMotion.SlidePill(t, 135, 1.2, () => resets++), 2, 290, move: true);
        Assert.Equal(1, resets);
        Check(t => LibraryMotion.Reflow(t, 18), 1, 240, move: true);
        Check(t => LibraryMotion.TurnArrow(t, true), 1, 240);
        Check(LibraryMotion.OpenPanel, 2, 240);
        Check(LibraryMotion.Badge, 2, 260);
        Check(t => LibraryMotion.Resize(t, true), 2, 220);
        Check(t => LibraryMotion.Field(t, true), 1, 225);
        Check(t => LibraryMotion.Count(t, 1, 2), 1, 190);
        var deferred = new FrameworkElement { IsLoaded = false };
        LibraryMotion.OpenPanel(deferred);
        Assert.Equal(full ? 1 : 0, deferred.LoadedSubscriptionCount);
        LibraryMotion.Stop(deferred);
        deferred.RaiseLoaded();
        Assert.Null(LibraryMotion.CurrentBoard(deferred));

        void Check(Action<FrameworkElement> play, int count, int duration, bool move = false)
        {
            var initial = new MatrixTransform();
            var target = new FrameworkElement { RenderTransform = initial };
            play(target);
            var board = LibraryMotion.CurrentBoard(target);
            if (full || enabled && move)
            {
                Assert.NotNull(board);
                Assert.Equal(count, board!.Children.Count);
                var expected = full ? duration : 100;
                foreach (var track in board.Children)
                {
                    Assert.Equal(TimeSpan.FromMilliseconds(expected), track.Duration.TimeSpan);
                    Assert.Equal(full ? 3 : 0, track.KeyFrames.Count);
                    if (move && track.Property == "ScaleX") Assert.Equal(1.2, track.From);
                    if (move && track.Property == "TranslateX") Assert.Equal(135d, track.From);
                }
                if (move && count == 2)
                {
                    var start = (CompositeTransform)target.RenderTransform!;
                    Assert.Equal(120d, 100 * start.ScaleX);
                    Assert.Equal(135d, start.TranslateX);
                }
                Storyboard.Advance(36);
                HomeMotion.ApplyPreference(level, !gpu);
                Assert.True(ReferenceEquals(board, LibraryMotion.CurrentBoard(target)));
                HomeMotion.ApplyPreference(level, gpu);
                Storyboard.Advance(expected - 36);
            }
            else Assert.Null(board);
            Assert.True(ReferenceEquals(initial, target.RenderTransform));
            Assert.Null(LibraryMotion.CurrentBoard(target));
        }
    }

    private static void Removal(UiAnimationLevel level, bool gpu, bool poster)
    {
        var enabled = level != UiAnimationLevel.Off;
        var cards = new List<CardItem> { new(), new() };
        var viewport = new Grid { ActualWidth = 600, Height = 400 };
        UserControl Create(CardItem card) => poster ? new PosterCard { Card = card } : new EpisodeRow { Card = card };
        var first = Create(cards[0]);
        var next = Create(cards[1]);
        next.ActualWidth = first.ActualWidth = 180;
        next.Height = first.Height = 100;
        if (poster) next.LayoutX = 190;
        else next.LayoutY = 110;
        Control Host(UserControl view)
        {
            Control host = poster ? new Button() : new ItemContainer();
            host.AddVisualChild(view);
            viewport.AddVisualChild(host);
            return host;
        }
        var oldHost = Host(first);
        var neighbor = Host(next);
        FocusManager.Focused = oldHost;
        var focus = first is PosterCard p ? p.RemovalFocus : ((EpisodeRow)first).RemovalFocus;
        focus.Attach();
        var removal = new ResumeRemoval(viewport, cards, () => [first, next]);
        // 先发起一次删除，续播核对共享同一次已落定但未释放的离场，不得提前恢复命中。
        using (var hold = first is PosterCard tile ? tile.BeginRemoval() : ((EpisodeRow)first).BeginRemoval())
        {
            Assert.False(oldHost.IsHitTestVisible);
            Assert.Equal(enabled ? 1 : 0, Storyboard.Count);
            if (enabled)
            {
                var fade = Storyboard.Active.Single();
                var reduced = level == UiAnimationLevel.Reduced;
                var duration = reduced ? 100 : 190;
                Assert.Equal(poster && !reduced ? 4 : 1, fade.Children.Count);
                Assert.True(fade.Children.All(track => track.Duration.TimeSpan == TimeSpan.FromMilliseconds(duration)));
                var alpha = fade.Children.Single(track => track.Property == "Opacity");
                Assert.Equal(poster && !reduced ? EasingMode.EaseIn : EasingMode.EaseOut, alpha.EasingFunction!.EasingMode);
                Storyboard.Advance(36);
                var opacity = first is PosterCard card ? card.RemovalOpacity : ((EpisodeRow)first).RemovalOpacity;
                Assert.True(opacity is > 0 and < 1);
                if (reduced) Assert.True(opacity < .5);
                if (first is PosterCard moving)
                {
                    Assert.Equal(reduced, moving.Scale.ScaleX == 1 && moving.Scale.ScaleY == 1);
                    Assert.Equal(reduced, moving.Scale.TranslateY == 0);
                }
                HomeMotion.ApplyPreference(level, !gpu);
                Assert.True(ReferenceEquals(fade, Storyboard.Active.Single()));
                HomeMotion.ApplyPreference(level, gpu);
                Storyboard.Advance(duration - 37);
                Assert.False(hold.Completion.IsCompleted);
                Storyboard.Advance(1);
                Assert.Equal(0d, first is PosterCard landed ? landed.RemovalOpacity : ((EpisodeRow)first).RemovalOpacity);
            }
            Assert.True(hold.Completion.IsCompletedSuccessfully);
            var pending = removal.LeaveAsync(cards[0], CancellationToken.None);
            Assert.True(pending.IsCompletedSuccessfully, pending.Exception?.Message ?? "重复离场仍在等待");
            Assert.False(oldHost.IsHitTestVisible);
        }
        Assert.True(oldHost.IsHitTestVisible);
        Assert.Equal(1d, first is PosterCard item ? item.RemovalOpacity : ((EpisodeRow)first).RemovalOpacity);
        focus.Detach();
        cards.RemoveAt(0);
        next.LayoutX = next.LayoutY = 0;
        removal.Complete(() => throw new AssertionException("相邻卡仍在，却丢失了键盘焦点"));
        Assert.True(removal.TargetRemoved);
        Assert.Equal(1, neighbor.FocusCalls);
        Assert.Equal(FocusState.Keyboard, neighbor.FocusState);
        if (enabled)
        {
            var board = Storyboard.Active.Single();
            var track = board.Children.Single();
            Assert.Equal(poster ? "X" : "Y", track.Property);
            Assert.Equal(poster ? 190d : 110d, track.From);
            Assert.Equal(TimeSpan.FromMilliseconds(level == UiAnimationLevel.Full ? 190 : 100), track.Duration.TimeSpan);
            var late = board.CapturePostedCompletion();
            Storyboard.Advance(36);
            var drift = (TranslateTransform)next.RenderTransform!;
            var position = poster ? drift.X : drift.Y;
            Assert.True(position > 0 && position < (poster ? 190 : 110), "续播邻卡在完整和精简档都应有补位中帧");
            Assert.Equal(level == UiAnimationLevel.Full, HomeMotion.DecorativeAnimationsEnabled);
            HomeMotion.ApplyPreference(level, !gpu);
            Assert.True(ReferenceEquals(board, Storyboard.Active.Single()));
            if (gpu) next.SetValue(poster ? PosterCard.CardProperty : EpisodeRow.CardProperty, new CardItem());
            else UISettings.SetAnimationsEnabled(false);
            late();
        }
        Assert.Null(next.RenderTransform);
        Assert.Equal(0, next.PropertySubscriptionCount);
        Assert.Equal(0, next.UnloadedSubscriptionCount);
    }

    private static void At(UiAnimationLevel level, bool gpu, Action run)
    {
        Storyboard.Reset();
        UISettings.Reset();
        HomeMotion.ApplyPreference(level, gpu);
        try
        {
            run();
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(0, UISettings.Created.Sum(s => s.SubscriptionCount));
        }
        finally
        {
            FocusManager.Focused = null;
            HomeMotion.ApplyPreference(UiAnimationLevel.Off, false);
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
            Storyboard.Reset();
            UISettings.Reset();
        }
    }
}
