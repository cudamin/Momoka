using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class Program
{
    private static int Main()
    {
        foreach (var (name, duration, start) in new[] { ("日历新增安排", 160, -4d), ("遗漏集筛选摘要", 135, 4d) })
            Test(name + "只动局部，连点从中帧接续，换档、离树和启动失败还原", () =>
            {
                Reset();
                var section = new FrameworkElement();
                void Reveal() => HomeMotion.RevealSection(section, duration, start);
                void Settled()
                {
                    Assert.Null(HomeMotion.CurrentBoard(section));
                    Assert.Equal(1d, section.Opacity);
                    Assert.Equal(0d, Drift(section).Y);
                    Assert.Equal(0, Storyboard.Count);
                }
                try
                {
                    Reveal();
                    var first = HomeMotion.CurrentBoard(section)!;
                    var stale = first.CapturePostedCompletion();
                    Assert.Equal(2, first.Children.Count);
                    Assert.Equal(.68, section.Opacity);
                    Assert.Equal(start, Drift(section).Y);
                    Storyboard.Advance(33);
                    var opacity = section.Opacity;
                    var y = Drift(section).Y;
                    Assert.True(opacity is > .68 and < 1 && y / start is > 0 and < 1);
                    Reveal();
                    stale();
                    Assert.Equal(1, Storyboard.Count);
                    Assert.Equal(opacity, section.Opacity);
                    Assert.Equal(y, Drift(section).Y);
                    HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false);
                    Settled();
                    Reveal();
                    Assert.Equal(TimeSpan.FromMilliseconds(100), HomeMotion.CurrentBoard(section)!.Children.Single().Duration.TimeSpan);
                    Storyboard.Advance(40);
                    Assert.Equal(0d, Drift(section).Y);
                    Assert.True(section.Opacity is > .68 and < 1);
                    section.RaiseUnload();
                    Settled();
                    section.RaiseLoaded();
                    HomeMotion.ApplyPreference(false);
                    Reveal();
                    Settled();
                    HomeMotion.ApplyPreference(true);
                    Storyboard.ThrowOnBegin = true;
                    Reveal();
                    Settled();
                }
                finally
                {
                    HomeMotion.Stop(section);
                    Reset();
                }
            });
        foreach (var horizontal in new[] { true, false })
            Test($"精简浮层只淡入，反向连续，换档收尾一次，横向={horizontal}", () =>
            {
                Reset();
                var panel = new FrameworkElement();
                var motion = new SurfaceMotion(panel, horizontal);
                var landed = 0;
                try
                {
                    HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false);
                    motion.Enter(landed: () => landed += 10);
                    var board = motion.CurrentBoard!;
                    var stale = board.CapturePostedCompletion();
                    Assert.Equal(TimeSpan.FromMilliseconds(100), board.Children.Single().Duration.TimeSpan);
                    Assert.Null(panel.RenderTransform);
                    Storyboard.Advance(36);
                    var opacity = panel.Opacity;
                    Assert.True(opacity is > 0 and < 1);
                    motion.Exit(landed: () => landed++);
                    Assert.Equal(opacity, panel.Opacity);
                    var exit = motion.CurrentBoard!;
                    var late = exit.CapturePostedCompletion();
                    HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
                    Assert.True(ReferenceEquals(exit, motion.CurrentBoard));
                    Storyboard.Advance(31);
                    Assert.True(panel.Opacity > 0 && panel.Opacity < opacity);
                    HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
                    stale();
                    late();
                    Assert.Equal(1, landed);
                    Assert.Equal(0d, panel.Opacity);
                    Assert.Equal(0, Storyboard.Count);
                    motion.Enter(landed: () => landed++);
                    Storyboard.Advance(23);
                    HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
                    Assert.Equal(2, landed);
                    Assert.Equal(1d, panel.Opacity);
                    Assert.Equal(0, Storyboard.Count);
                }
                finally
                {
                    motion.Settle();
                    HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
                }
            });
        Test("精简暗罩从中帧折返，保留更短反馈，仅换 GPU 不终止常规时钟", () =>
        {
            Reset();
            var shade = new FrameworkElement { Opacity = 0 };
            var motion = new FeedbackMotion(shade);
            try
            {
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false);
                motion.FadeTo(.78, 150);
                var board = motion.Current!;
                Assert.Equal(TimeSpan.FromMilliseconds(100), board.Children.Single().Duration.TimeSpan);
                Storyboard.Advance(34);
                var opacity = shade.Opacity;
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
                Assert.True(ReferenceEquals(board, motion.Current));
                motion.FadeTo(0, 60);
                Assert.Equal(opacity, shade.Opacity);
                Assert.Equal(TimeSpan.FromMilliseconds(60), motion.Current!.Children.Single().Duration.TimeSpan);
                HomeMotion.ApplyPreference(UiAnimationLevel.Off, true);
                Assert.Equal(0d, shade.Opacity);
                Assert.Null(motion.Current);
            }
            finally
            {
                motion.Stop();
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
            }
        });
        Test("上次完整离场留下的位移在精简重开前归零，另一轴保持原值", () =>
        {
            Reset();
            var drift = new TranslateTransform { X = 27 };
            var panel = new FrameworkElement { RenderTransform = drift };
            var motion = new SurfaceMotion(panel);
            try
            {
                motion.Settle();
                motion.Exit();
                Storyboard.Advance(200);
                Assert.Equal(8d, drift.Y);
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false);
                motion.Enter();
                Assert.Equal(0d, drift.Y);
                Assert.Equal(27d, drift.X);
                Storyboard.Advance(100);
                Assert.Equal(1d, panel.Opacity);
            }
            finally
            {
                motion.Settle();
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
            }
        });
        Test("图标确认回弹只在完整档运行，切到精简恢复图标原尺寸", () =>
        {
            Reset();
            var icon = new FrameworkElement { ActualWidth = 20, Height = 20 };
            try
            {
                Assert.True(GlyphPulse.Play(icon));
                Storyboard.Advance(36);
                var scale = (ScaleTransform)icon.RenderTransform!;
                Assert.True(scale.ScaleX > 1);
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false);
                Assert.Equal(1d, scale.ScaleX);
                Assert.False(GlyphPulse.Play(icon));
                Assert.Equal(0, Storyboard.Count);
            }
            finally
            {
                GlyphPulse.Stop(icon);
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
            }
        });
        Test("暗罩折返沿用可见透明度，滚动、关闭动画和离树立即落定", () =>
        {
            foreach (var exit in new[] { "scroll", "unload", "app", "system", "complete" })
            {
                Reset();
                var shade = new FrameworkElement { Opacity = 0 };
                var motion = new FeedbackMotion(shade);
                motion.FadeTo(.78, 150);
                var stale = motion.Current!.CapturePostedCompletion();
                Storyboard.Advance(41);
                var turning = shade.Opacity;
                Assert.True(turning is > 0 and < .78);
                motion.FadeTo(0, 110);
                stale();
                Assert.Equal(turning, shade.Opacity);
                Storyboard.Advance(36);
                Assert.True(shade.Opacity > 0 && shade.Opacity < turning);
                if (exit == "scroll") motion.Stop();
                if (exit == "unload") shade.RaiseUnload();
                if (exit == "app") HomeMotion.ApplyPreference(false);
                if (exit == "system") UISettings.SetAnimationsEnabled(false);
                if (exit == "complete") Storyboard.Advance(120);
                Assert.Equal(0d, shade.Opacity);
                Assert.Equal(0, shade.UnloadedSubscriptionCount);
                Assert.True(motion.Current is null);
                motion.FadeTo(.78, 0);
                motion.FadeTo(.78, 150);
                Assert.Equal(.78, shade.Opacity);
                Assert.Equal(0, Storyboard.Count);
            }
            Reset();
        });

        Test("控件反馈从当前值反向，旧回调、离树、双开关与启动失败不覆盖业务终值", () =>
        {
            Reset();
            var target = new FrameworkElement();
            var motion = new FeedbackMotion(target);
            Storyboard Animate(double value)
            {
                var board = new Storyboard();
                board.AddDouble(target, "Opacity", target.Opacity, value, 200);
                target.Opacity = value;
                motion.Play(board);
                return board;
            }

            var first = Animate(0);
            var stale = first.CapturePostedCompletion();
            Storyboard.Advance(60);
            var turning = target.Opacity;
            Assert.True(turning is > 0 and < 1);
            var second = Animate(1);
            stale();
            Assert.True(motion.Current == second);
            Assert.Equal(turning, target.Opacity);
            Assert.Equal(0, first.CompletionSubscriptionCount);
            Storyboard.Advance(200);
            Assert.True(motion.Current is null);
            Assert.Equal(1d, target.Opacity);
            foreach (var exit in new[] { "unload", "app", "system", "failure" })
            {
                Storyboard.ThrowOnBegin = exit == "failure";
                Animate(.5);
                if (exit == "unload") target.RaiseUnload();
                if (exit == "app") HomeMotion.ApplyPreference(false);
                if (exit == "system") UISettings.SetAnimationsEnabled(false);
                Assert.Equal(.5, target.Opacity);
                Assert.Equal(0, target.UnloadedSubscriptionCount);
                Assert.Equal(0, Storyboard.Count);
                Reset();
            }
        });

        foreach (var end in new[] { "complete", "app", "system", "unload", "failure", "skip", "cancel", "replace" })
            Test("海报过渡仅在有效落定时交还命中或完成等待，回收不接收旧回调 " + end, () =>
            {
                Reset();
                var target = new FrameworkElement();
                var motion = new FeedbackMotion(target);
                var board = new Storyboard();
                board.AddDouble(target, "Opacity", 1, 0, 150);
                var completed = 0;
                if (end == "skip") HomeMotion.ApplyPreference(false);
                Storyboard.ThrowOnBegin = end == "failure";
                motion.Play(board, () =>
                {
                    Assert.True(motion.Current is null);
                    Assert.Equal(0, target.UnloadedSubscriptionCount);
                    target.Opacity = 0;
                    completed++;
                });
                if (end is not ("skip" or "failure"))
                {
                    var late = board.CapturePostedCompletion();
                    Storyboard.Advance(49);
                    Assert.True(target.Opacity is > 0 and < 1);
                    if (end == "complete") Storyboard.Advance(150);
                    if (end == "app") HomeMotion.ApplyPreference(false);
                    if (end == "system") UISettings.SetAnimationsEnabled(false);
                    if (end == "unload") target.RaiseUnload();
                    if (end == "cancel") motion.Stop();
                    if (end == "replace")
                    {
                        var next = new Storyboard();
                        next.AddDouble(target, "Opacity", 0.8, 1, 90);
                        motion.Play(next);
                        late();
                        Assert.True(ReferenceEquals(motion.Current, next));
                        Storyboard.Advance(100);
                    }
                    late();
                }
                Assert.Equal(end is "cancel" or "replace" ? 0 : 1, completed);
                Assert.Equal(end is "cancel" or "replace" ? 1d : 0d, target.Opacity);
                Assert.True(motion.Current is null);
                Assert.Equal(0, board.CompletionSubscriptionCount);
                Assert.Equal(0, Storyboard.Count);
                Reset();
            });

        Test("常驻元素第一次显示从下方淡入，落定后停在原位", () =>
        {
            Reset();
            var element = new FrameworkElement();
            var motion = new SurfaceMotion(element);

            motion.Enter();
            Assert.True(motion.IsAnimating);
            Assert.Equal(0d, element.Opacity);
            Assert.Equal(SurfaceMotion.EnterOffset, Drift(element).Y);

            Storyboard.Advance(SurfaceMotion.EnterMilliseconds / 2);
            Assert.True(element.Opacity > 0 && element.Opacity < 1, $"中途不透明度 {element.Opacity}");
            Assert.True(Drift(element).Y > 0 && Drift(element).Y < SurfaceMotion.EnterOffset);

            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            Assert.False(motion.IsAnimating);
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0d, Drift(element).Y);
        });

        Test("收起先淡出再落定，回调只报一次", () =>
        {
            Reset();
            var element = new FrameworkElement();
            var motion = new SurfaceMotion(element);
            motion.Enter();
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);

            var landed = 0;
            motion.Exit(landed: () => landed++);
            Storyboard.Advance(SurfaceMotion.ExitMilliseconds / 2);
            Assert.True(element.Opacity > 0 && element.Opacity < 1, $"淡出中途 {element.Opacity}");
            Assert.Equal(0, landed);

            Storyboard.Advance(SurfaceMotion.ExitMilliseconds);
            Assert.Equal(0d, element.Opacity);
            Assert.Equal(SurfaceMotion.ExitOffset, Drift(element).Y);
            Assert.Equal(1, landed);
        });

        Test("显示落定后才报一次；淡入途中收起或复位则作废", () =>
        {
            Reset();
            var element = new FrameworkElement();
            var motion = new SurfaceMotion(element);
            var landed = 0;
            motion.Enter(landed: () => landed++);
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds / 2);
            Assert.Equal(0, landed);
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(1, landed);
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            Assert.Equal(1, landed);

            motion.Exit();
            Storyboard.Advance(SurfaceMotion.ExitMilliseconds);
            var dropped = 0;
            motion.Enter(landed: () => dropped++);
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds / 2);
            motion.Exit();
            Storyboard.Advance(SurfaceMotion.ExitMilliseconds + SurfaceMotion.EnterMilliseconds);
            Assert.Equal(0, dropped);

            motion.Enter(landed: () => dropped++);
            motion.Collapse();
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            Assert.Equal(0, dropped);
        });

        Test("淡入途中再叫一次跟着这一次落定，已经显示着当场兑现，都不重播", () =>
        {
            Reset();
            var element = new FrameworkElement();
            var motion = new SurfaceMotion(element);
            var first = 0;
            var second = 0;
            motion.Enter(landed: () => first++);
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds / 2);
            var boards = Storyboard.Begun.Count;
            motion.Enter(landed: () => second++);
            Assert.Equal(boards, Storyboard.Begun.Count);
            Assert.Equal(0, first + second);

            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            Assert.Equal(1, first);
            Assert.Equal(1, second);

            var third = 0;
            motion.Enter(landed: () => third++);
            Assert.Equal(1, third);
            Assert.Equal(boards, Storyboard.Begun.Count);
        });

        Test("关动画、不在树上或平台拒绝时显示回调当场兑现；淡入途中关动画随落定兑现", () =>
        {
            Reset();
            var landed = 0;
            HomeMotion.ApplyPreference(false);
            new SurfaceMotion(new FrameworkElement()).Enter(landed: () => landed++);
            Assert.Equal(1, landed);
            HomeMotion.ApplyPreference(true);

            new SurfaceMotion(new FrameworkElement { XamlRoot = null }).Enter(landed: () => landed++);
            Assert.Equal(2, landed);

            Storyboard.ThrowOnBegin = true;
            new SurfaceMotion(new FrameworkElement()).Enter(landed: () => landed++);
            Assert.Equal(3, landed);
            Storyboard.ThrowOnBegin = false;

            var element = new FrameworkElement();
            var motion = new SurfaceMotion(element);
            motion.Enter(landed: () => landed++);
            Storyboard.Advance(30);
            Assert.Equal(3, landed);
            UISettings.SetAnimationsEnabled(false);
            Assert.Equal(4, landed);
            Assert.Equal(1d, element.Opacity);
            Assert.False(motion.IsAnimating);
        });

        Test("浮层重复退出共用落点，立即反向保留第一帧并释放闲置订阅", () =>
        {
            Reset();
            var panel = new FrameworkElement();
            var motion = new SurfaceMotion(panel);
            motion.Enter(startOpacity: 0.6);
            Assert.Equal(0.6, panel.Opacity);
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            var landed = 0;
            motion.Exit(landed: () => landed++);
            motion.Enter();
            Assert.Equal(1d, panel.Opacity);
            Assert.Equal(0d, Drift(panel).Y);
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            motion.Exit(landed: () => landed++);
            var board = motion.CurrentBoard;
            Storyboard.Advance(SurfaceMotion.ExitMilliseconds / 2);
            motion.Exit(landed: () => landed++);
            Assert.True(ReferenceEquals(board, motion.CurrentBoard));
            Storyboard.Advance(SurfaceMotion.ExitMilliseconds / 2);
            Assert.Equal(2, landed);
            Assert.Equal(0, panel.UnloadedSubscriptionCount);
            Assert.False(motion.IsAnimating);
        });

        Test("收起途中重新显示从当前一帧接上，不闪回", () =>
        {
            Reset();
            var element = new FrameworkElement();
            var motion = new SurfaceMotion(element);
            motion.Enter();
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);

            motion.Exit();
            var exit = Storyboard.Active.Single().Children;
            Assert.True(exit.All(track => track.EasingFunction is CubicEase { EasingMode: EasingMode.EaseIn }
                && track.Duration.TimeSpan == TimeSpan.FromMilliseconds(SurfaceMotion.ExitMilliseconds)));
            Storyboard.Advance(SurfaceMotion.ExitMilliseconds / 2);
            var interrupted = element.Opacity;
            var interruptedY = Drift(element).Y;
            Assert.True(interrupted < 1);

            motion.Enter();
            var enter = Storyboard.Active.Single().Children;
            Assert.True(enter.All(track => track.EasingFunction is CubicEase { EasingMode: EasingMode.EaseOut }));
            Assert.Equal(interrupted, enter.Single(track => track.Property == "Opacity").From!.Value);
            Assert.Equal(interruptedY, enter.Single(track => track.Property == "Y").From!.Value);
            Assert.True(element.Opacity >= interrupted - 0.001, "重新显示不能跳回全透明");
            Assert.True(Drift(element).Y <= interruptedY + 0.001, "重新显示不能跳回起点位移");

            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0d, Drift(element).Y);
        });

        foreach (var system in new[] { false, true })
            foreach (var exiting in new[] { false, true })
                Test($"浮层进行中关闭{(system ? "系统" : "应用")}动画立即{(exiting ? "收起" : "显示")}", () =>
                {
                    Reset();
                    var element = new FrameworkElement();
                    var motion = new SurfaceMotion(element);
                    var landed = 0;
                    motion.Enter();
                    if (exiting)
                    {
                        Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
                        motion.Exit(landed: () => landed++);
                    }
                    var stale = Storyboard.Active.Single().CapturePostedCompletion();
                    Storyboard.Advance(30);
                    if (system) UISettings.SetAnimationsEnabled(false);
                    else HomeMotion.ApplyPreference(false);
                    Assert.False(motion.IsAnimating);
                    Assert.Equal(exiting ? 0d : 1d, element.Opacity);
                    Assert.Equal(exiting ? SurfaceMotion.ExitOffset : 0d, Drift(element).Y);
                    Assert.Equal(exiting ? 1 : 0, landed);
                    stale();
                    Assert.Equal(exiting ? 1 : 0, landed);
                    Assert.Equal(0, Storyboard.Count);
                });

        Test("浮层旧系统通知与旧完成不能取消反向后的新动画", () =>
        {
            Reset();
            var element = new FrameworkElement();
            var motion = new SurfaceMotion(element);
            motion.Enter();
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            var landed = 0;
            motion.Exit(landed: () => landed++);
            var stale = Storyboard.Active.Single().CapturePostedCompletion();
            element.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            Assert.Equal(1, element.DispatcherQueue.PendingCount);
            UISettings.SetAnimationsEnabled(true);
            element.DispatcherQueue.HasThreadAccess = true;
            motion.Enter();
            element.DispatcherQueue.Drain();
            stale();
            Assert.True(motion.IsAnimating);
            Assert.Equal(0, landed);
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0, landed);
        });

        Test("零时长与启动失败立即落定且不保留浮层订阅", () =>
        {
            Reset();
            var element = new FrameworkElement();
            var motion = new SurfaceMotion(element);
            motion.Enter(0);
            Assert.False(motion.IsAnimating);
            var landed = 0;
            motion.Exit(0, landed: () => landed++);
            Assert.Equal(1, landed);
            Storyboard.ThrowOnBegin = true;
            motion.Enter();
            Assert.Equal(1d, element.Opacity);
            motion.Exit(landed: () => landed++);
            Assert.Equal(0d, element.Opacity);
            Assert.Equal(2, landed);
            Assert.False(motion.IsAnimating);
            Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
        });

        Test("已经显示着再叫一次不重播也不清零", () =>
        {
            Reset();
            var element = new FrameworkElement();
            var motion = new SurfaceMotion(element);
            motion.Enter();
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            var boards = Storyboard.Begun.Count;

            motion.Enter();
            Assert.Equal(boards, Storyboard.Begun.Count);
            Assert.Equal(1d, element.Opacity);
        });

        Test("界面动画关掉时直接落定，收起回调当场兑现", () =>
        {
            Reset();
            var element = new FrameworkElement();
            var motion = new SurfaceMotion(element);
            HomeMotion.ApplyPreference(false);
            try
            {
                motion.Enter();
                Assert.False(motion.IsAnimating);
                Assert.Equal(1d, element.Opacity);
                // 不播动画就不装位移用的 Transform —— 关掉界面动画不该在视觉树上留痕迹。
                Assert.True(element.RenderTransform is null);

                var landed = 0;
                motion.Exit(landed: () => landed++);
                Assert.Equal(1, landed);
                Assert.Equal(1d, element.Opacity);
            }
            finally
            {
                HomeMotion.ApplyPreference(true);
            }
        });

        Test("横向构造只动 X：位移取负从左侧滑入，往左淡出", () =>
        {
            Reset();
            var element = new FrameworkElement();
            var motion = new SurfaceMotion(element, horizontal: true);

            motion.Enter(offset: -SurfaceMotion.EnterOffset);
            Assert.Equal(0d, element.Opacity);
            Assert.Equal(-SurfaceMotion.EnterOffset, Drift(element).X);
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds / 2);
            Assert.True(Drift(element).X < 0 && Drift(element).X > -SurfaceMotion.EnterOffset, $"滑入中途 {Drift(element).X}");
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0d, Drift(element).X);

            var landed = 0;
            motion.Exit(offset: -SurfaceMotion.ExitOffset, landed: () => landed++);
            Storyboard.Advance(SurfaceMotion.ExitMilliseconds / 2);
            Assert.Equal(0, landed);
            Storyboard.Advance(SurfaceMotion.ExitMilliseconds);
            Assert.Equal(0d, element.Opacity);
            Assert.Equal(-SurfaceMotion.ExitOffset, Drift(element).X);
            Assert.Equal(0d, Drift(element).Y);
            Assert.Equal(1, landed);
            Assert.True(Storyboard.Begun.SelectMany(board => board.Children).All(animation => animation.Property is "Opacity" or "X"),
                "横向进出动了 Opacity 与 X 以外的属性");
        });

        Test("横向打断从当前位移接上，复位把 X 归零", () =>
        {
            Reset();
            var element = new FrameworkElement();
            var motion = new SurfaceMotion(element, horizontal: true);
            motion.Enter(offset: -SurfaceMotion.EnterOffset);
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);

            motion.Exit(offset: -SurfaceMotion.ExitOffset);
            Storyboard.Advance(SurfaceMotion.ExitMilliseconds / 2);
            var interrupted = element.Opacity;
            var interruptedX = Drift(element).X;
            Assert.True(interrupted < 1 && interruptedX < 0, $"淡出中途 {interrupted} / {interruptedX}");

            motion.Enter(offset: -SurfaceMotion.EnterOffset);
            Assert.True(element.Opacity >= interrupted - 0.001, "重新显示不能跳回全透明");
            Assert.True(Drift(element).X >= interruptedX - 0.001, "重新显示不能跳回滑入起点");
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds / 2);

            motion.Collapse();
            Assert.False(motion.IsAnimating);
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0d, Drift(element).X);
        });

        Test("元素自己摆过别的变换时不抢，只淡入不平移", () =>
        {
            Reset();
            var element = new FrameworkElement { RenderTransform = new TransformGroup() };
            var motion = new SurfaceMotion(element);

            motion.Enter();
            Assert.True(motion.IsAnimating);
            Assert.True(element.RenderTransform is TransformGroup);

            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            Assert.Equal(1d, element.Opacity);
        });

        Test("真正离树后把值复位，回来不会停在透明上", () =>
        {
            Reset();
            var element = new FrameworkElement();
            var motion = new SurfaceMotion(element);
            motion.Enter();
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds / 3);

            element.XamlRoot = null;
            element.RaiseUnload();
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0d, Drift(element).Y);
            Assert.False(motion.IsAnimating);
        });

        Test("收藏图标确认时弹一下再回到原尺寸", () =>
        {
            Reset();
            var icon = new FrameworkElement { ActualWidth = 20, Height = 20 };
            Assert.True(GlyphPulse.Play(icon));

            var scale = (ScaleTransform)icon.RenderTransform!;
            Assert.Equal(10d, scale.CenterX);
            Assert.Equal(10d, scale.CenterY);

            Storyboard.Advance(GlyphPulse.HalfMilliseconds);
            Assert.True(scale.ScaleX > 1.1, $"峰值 {scale.ScaleX}");
            Assert.True(scale.ScaleY > 1.1);

            Storyboard.Advance(GlyphPulse.HalfMilliseconds);
            Assert.Equal(1d, scale.ScaleX);
            Assert.Equal(1d, scale.ScaleY);
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(0, icon.UnloadedSubscriptionCount);
        });

        foreach (var elapsed in new[] { 0, 18, 45, 89, 90, 105, 135, 162, 179 })
            Test($"图标在第 {elapsed}ms 连点时保留当前大小、只用一对轨道并在 180ms 内落定", () =>
            {
                Reset();
                var icon = new FrameworkElement { ActualWidth = 20, Height = 20 };
                Assert.True(GlyphPulse.Play(icon));
                Storyboard.Advance(elapsed);
                var scale = (ScaleTransform)icon.RenderTransform!;
                var before = scale.ScaleX;
                for (var i = 0; i < 8; i++) Assert.True(GlyphPulse.Play(icon));
                Assert.True(Math.Abs(before - scale.ScaleX) < 0.000001 && scale.ScaleX == scale.ScaleY);
                Assert.Equal(1, Storyboard.Count);
                Assert.Equal(1, Storyboard.Begun.Count);
                Assert.Equal(1, icon.UnloadedSubscriptionCount);
                var toPeak = Math.Abs(elapsed - GlyphPulse.HalfMilliseconds);
                Storyboard.Advance(toPeak);
                Assert.Equal(GlyphPulse.Peak, scale.ScaleX);
                Storyboard.Advance(GlyphPulse.HalfMilliseconds);
                Assert.Equal(1d, scale.ScaleX);
                Assert.Equal(1d, scale.ScaleY);
                Assert.Equal(0, Storyboard.Count);
                Assert.Equal(0, icon.UnloadedSubscriptionCount);
            });

        foreach (var state in new[] { ClockState.Filling, ClockState.Stopped })
            Test($"图标时钟已到 {state} 但完成消息还在队列时，新点击必须有反馈", () =>
            {
                Reset();
                var icon = new FrameworkElement { ActualWidth = 20, Height = 20 };
                Assert.True(GlyphPulse.Play(icon));
                var old = Storyboard.Active.Single();
                var stale = old.CapturePostedCompletion();
                old.State = state;
                try
                {
                    Assert.True(GlyphPulse.Play(icon));
                    Assert.False(ReferenceEquals(old, Storyboard.Active.Single()));
                    stale();
                    Storyboard.Advance(GlyphPulse.HalfMilliseconds);
                    Assert.Equal(GlyphPulse.Peak, ((ScaleTransform)icon.RenderTransform!).ScaleX);
                    Storyboard.Advance(GlyphPulse.HalfMilliseconds);
                    Assert.Equal(0, Storyboard.Count);
                    Assert.Equal(0, icon.UnloadedSubscriptionCount);
                }
                finally { GlyphPulse.Stop(icon); }
            });

        Test("回弹折返失败时立即落定，旧时钟的完成回调不影响下一次按键", () =>
        {
            Reset();
            var icon = new FrameworkElement { ActualWidth = 20, Height = 20 };
            GlyphPulse.Play(icon);
            Storyboard.Advance(152);
            var old = Storyboard.Active.Single();
            var stale = old.CapturePostedCompletion();

            Storyboard.ThrowOnSeek = true;
            Assert.False(GlyphPulse.Play(icon));
            var scale = (ScaleTransform)icon.RenderTransform!;
            Assert.Equal(1d, scale.ScaleX);
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(0, old.CompletionSubscriptionCount);
            Storyboard.ThrowOnSeek = false;
            Assert.True(GlyphPulse.Play(icon));
            stale();
            Assert.Equal(1, Storyboard.Count);

            Storyboard.Advance(GlyphPulse.HalfMilliseconds);
            Assert.True(scale.ScaleX > 1.1);
            Storyboard.Advance(GlyphPulse.HalfMilliseconds);
            Assert.Equal(1d, scale.ScaleX);
        });

        Test("回弹中图标丢失尺寸或被换上外部变换时不再复用旧缩放", () =>
        {
            Reset();
            var icon = new FrameworkElement { ActualWidth = 20, Height = 20 };
            Assert.True(GlyphPulse.Play(icon));
            Storyboard.Advance(35);
            icon.ActualWidth = 0;
            Assert.False(GlyphPulse.Play(icon));
            Assert.Equal(0, Storyboard.Count);
            icon.ActualWidth = 20;
            Assert.True(GlyphPulse.Play(icon));
            Storyboard.Advance(45);
            var replacement = new TranslateTransform { Y = 4 };
            icon.RenderTransform = replacement;
            Assert.False(GlyphPulse.Play(icon));
            Assert.True(ReferenceEquals(replacement, icon.RenderTransform) && replacement.Y == 4);
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(0, icon.UnloadedSubscriptionCount);
        });

        foreach (var reason in new[] { "应用关闭", "系统关闭", "离树", "启动失败" })
            Test("脉冲" + reason + "复位缩放并清掉时钟与订阅", () =>
            {
                Reset();
                var icon = new FrameworkElement { ActualWidth = 20, Height = 20 };
                Storyboard.ThrowOnBegin = reason == "启动失败";
                Assert.Equal(reason != "启动失败", GlyphPulse.Play(icon));
                if (reason != "启动失败")
                {
                    Storyboard.Advance(GlyphPulse.HalfMilliseconds);
                    Assert.True(((ScaleTransform)icon.RenderTransform!).ScaleX > 1);
                }
                if (reason == "应用关闭") HomeMotion.ApplyPreference(false);
                if (reason == "系统关闭") UISettings.SetAnimationsEnabled(false);
                if (reason == "离树") icon.RaiseUnload();
                var scale = (ScaleTransform)icon.RenderTransform!;
                Assert.Equal(1d, scale.ScaleX);
                Assert.Equal(1d, scale.ScaleY);
                Assert.Equal(0, Storyboard.Count);
                Assert.Equal(0, icon.UnloadedSubscriptionCount);
                Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
            });

        foreach (var systemFirst in new[] { true, false })
            Test($"确认与空态同帧中断：{(systemFirst ? "系统" : "应用")}先关闭，交错恢复不重放旧状态", () =>
            {
                Reset();
                var icon = new FrameworkElement { ActualWidth = 20, Height = 20 };
                var empty = new FrameworkElement { Visibility = Visibility.Collapsed };
                VisibilityReveal.SetIsEnabled(empty, true);
                empty.Visibility = Visibility.Visible;
                Assert.True(GlyphPulse.Play(icon));
                Storyboard.Advance(45);
                Assert.Equal(2, Storyboard.Count);
                var queued = Storyboard.Active.Select(board => board.CapturePostedCompletion()).ToArray();
                if (systemFirst) UISettings.SetAnimationsEnabled(false);
                else HomeMotion.ApplyPreference(false);
                Assert.Equal(0, Storyboard.Count);
                Assert.Equal(1d, empty.Opacity);
                Assert.Equal(1d, ((ScaleTransform)icon.RenderTransform!).ScaleX);
                UISettings.SetAnimationsEnabled(false);
                HomeMotion.ApplyPreference(false);
                if (systemFirst) UISettings.SetAnimationsEnabled(true);
                else HomeMotion.ApplyPreference(true);
                Assert.False(GlyphPulse.Play(icon));
                UISettings.SetAnimationsEnabled(true);
                HomeMotion.ApplyPreference(true);
                Assert.Equal(0, Storyboard.Count);
                Assert.True(GlyphPulse.Play(icon));
                foreach (var finish in queued) finish();
                Assert.Equal(1, Storyboard.Count);
                Storyboard.Advance(180);
                Assert.Equal(0, Storyboard.Count);
                Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
            });

        Test("无尺寸图标不创建脉冲；系统回调在UI线程落定", () =>
        {
            Reset();
            var icon = new FrameworkElement { ActualWidth = 0, Height = 20 };
            Assert.False(GlyphPulse.Play(icon));
            Assert.Null(icon.RenderTransform);
            icon.ActualWidth = 20;
            GlyphPulse.Play(icon);
            icon.DispatcherQueue.HasThreadAccess = false;
            UISettings.SetAnimationsEnabled(false);
            Assert.Equal(1, icon.DispatcherQueue.PendingCount);
            Assert.Equal(1, Storyboard.Count);
            icon.DispatcherQueue.Drain();
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(1d, ((ScaleTransform)icon.RenderTransform!).ScaleX);
        });

        Test("界面动画关掉或元素有别的变换时，图标保持原样", () =>
        {
            Reset();
            var icon = new FrameworkElement { ActualWidth = 20, Height = 20, RenderTransform = new TranslateTransform() };
            Assert.False(GlyphPulse.Play(icon));
            Assert.True(icon.RenderTransform is TranslateTransform);

            var plain = new FrameworkElement { ActualWidth = 20, Height = 20 };
            HomeMotion.ApplyPreference(false);
            try
            {
                Assert.False(GlyphPulse.Play(plain));
                Assert.True(plain.RenderTransform is null);
            }
            finally
            {
                HomeMotion.ApplyPreference(true);
            }

            plain.XamlRoot = null;
            Assert.False(GlyphPulse.Play(plain));
        });

        Test("外部的非单位缩放与显式矩阵都不被确认回弹覆盖", () =>
        {
            Reset();
            var scale = new ScaleTransform { ScaleX = .91, ScaleY = .96 };
            var icon = new FrameworkElement { ActualWidth = 20, Height = 20, RenderTransform = scale };
            Assert.False(GlyphPulse.Play(icon));
            Assert.True(scale.ScaleX == .91 && scale.ScaleY == .96);
            var matrix = new MatrixTransform();
            icon.RenderTransform = matrix;
            Assert.False(GlyphPulse.Play(icon));
            Assert.True(ReferenceEquals(icon.RenderTransform, matrix));
            Assert.Equal(0, Storyboard.Count);
        });

        Test("锁按钮只在点击时弹内部图标，热区、无图标按钮与禁动画均保持原状", () =>
        {
            Reset();
            var button = new Microsoft.UI.Xaml.Controls.Button { Content = "锁" };
            GlyphPulse.OnIconClick(button, new());
            var icon = new Microsoft.UI.Xaml.Controls.FontIcon { ActualWidth = 16, Height = 16 };
            button.Content = icon;
            Assert.Equal(0, Storyboard.Count);
            GlyphPulse.OnIconClick(button, new());
            Storyboard.Advance(90);
            Assert.Equal(GlyphPulse.Peak, ((ScaleTransform)icon.RenderTransform!).ScaleX);
            Assert.Null(button.RenderTransform);
            HomeMotion.ApplyPreference(false);
            GlyphPulse.OnIconClick(button, new());
            Assert.Equal(1d, ((ScaleTransform)icon.RenderTransform!).ScaleX);
            Assert.Equal(0, Storyboard.Count);
        });

        HomeEntranceTests.Register();
        MotionSettingsIntegrationTests.Register();
        VisibilityRevealTests.Register();
        SubscriptionFailureTests.Register();
        SurfaceCleanupTests.Register();
        ShelfFocusTests.Register();
        ViewDebounceTests.Register();
        PlayerChromeStripTests.Register();
        CardPreviewMotionTests.Register();
        BannerPointerGlowTests.Register();
        SidebarMotionTests.Register();
        MusicBarMotionTests.Register();
        MotionPreferenceWatchTests.Register();
        ProgressMotionTests.Register();
        PlayerPoseTests.Register();
        ToastPresenceTests.Register();
        LyricMotionTests.Register();
        StoreTrailerPresenceTests.Register();
        TransportMotionGlyphTests.Register();
        DecorativeMotionTests.Register();
        PosterPressTests.Register();
        LibraryMotionTests.Register();
        ChevronMotionTests.Register();
        SettingsSearchMarkerTests.Register();
        PageTabMotionTests.Register();

        var result = Run();
        Reset();
        return result;
    }

    private static TranslateTransform Drift(FrameworkElement element) => (TranslateTransform)element.RenderTransform!;

    private static void Reset()
    {
        Storyboard.Reset();
        UISettings.Reset();
        HomeMotion.ApplyPreference(true);
    }
}
