using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Interop;
using Momoka.Shell.Views;

namespace Momoka.Tests;

internal static partial class Program
{
    private static void RegisterSubscriptionHoverTests()
    {
        Test("订阅封面滚动：停留在封面保留遮罩，重新移动静止500ms才弹预览", () =>
        {
            ResetHoverCursor(20, 30);
            HoverScrollGate.Shared.Reset();
            var scroll = new ScrollViewer();
            var poster = new MoviePilotSubscriptionPoster();
            poster.AttachTo(scroll);

            // 指针已停在这张封面上（完整悬停），开始滚轮：保留遮罩、取消计时、关闭预览。
            poster.TestEnter(HoverPointerEvent());
            Assert.True(poster.Hovered && poster.ShadeOpacity > 0.77);
            Assert.True(poster.MoreVisible && poster.DwellPending && poster.TimerRunning);
            var beforeScrollAnimate = poster.AnimateCalls;

            scroll.RaiseViewChanged();
            Assert.True(poster.Hovered, "滚动停在封面上时遮罩必须保留");
            Assert.True(poster.ShadeOpacity > 0.77, "滚动时遮罩应直接亮着");
            Assert.False(poster.DwellPending, "滚动开始应取消静止计时");
            Assert.False(poster.TimerRunning);
            Assert.Equal(beforeScrollAnimate, poster.AnimateCalls);

            // 窗口与静止指针补发的进入/移动只维持遮罩，不开始计时。
            poster.TestEnter(HoverPointerEvent());
            poster.Move(HoverPointerEvent());
            Assert.True(poster.Hovered && poster.ShadeOpacity > 0.77);
            Assert.False(poster.DwellPending && poster.TimerRunning);
            Assert.Equal(0, poster.PreviewOpens);

            // 物理指针真的挪了一格：重新开始 500ms 预览计时。
            Native.PointerPosition = new NativePoint { X = 21, Y = 30 };
            poster.Move(HoverPointerEvent());
            Assert.True(poster.Hovered, "真实移动后保持遮罩");
            Assert.True(poster.DwellPending && poster.TimerRunning);
            Assert.Equal(500d, poster.TimerIntervalMs);

            HoverTestClock.Now += 499;
            poster.FireTimer();
            Assert.True(poster.DwellPending);
            Assert.Equal(1d, poster.TimerIntervalMs);
            Assert.Equal(0, poster.PreviewOpens);
            HoverTestClock.Now += 1;
            poster.FireTimer();
            Assert.Equal(1, poster.PreviewOpens);
        });

        Test("订阅封面滚动：静止指针下方滚来/滚走封面时遮罩立即可见与收回，无需指针事件", () =>
        {
            ResetHoverCursor(20, 30);
            HoverScrollGate.Shared.Reset();
            var scroll = new ScrollViewer();
            var poster = new MoviePilotSubscriptionPoster();
            poster.AttachTo(scroll);
            Assert.False(poster.Hovered);
            Assert.Equal(0, poster.ShadeOpacity);

            scroll.RaiseViewChanged();
            Assert.True(poster.Hovered && poster.ShadeOpacity > 0.77, "滚到静止指针下方应立即显示遮罩");
            Assert.True(poster.LastAnimateSnap, "滚动带出的遮罩应跳过淡入立即落定");
            Assert.Equal(1, poster.AnimateCalls);
            Assert.False(poster.DwellPending || poster.TimerRunning);
            Assert.Equal(0, poster.PreviewOpens);

            Native.PointerPosition = new NativePoint { X = 500, Y = 500 };
            scroll.RaiseViewChanged();
            Assert.False(poster.Hovered);
            Assert.Equal(0, poster.ShadeOpacity);
            Assert.Equal(2, poster.AnimateCalls);

            Native.PointerPosition = new NativePoint { X = 20, Y = 30 };
            scroll.RaiseViewChanged();
            Assert.True(poster.Hovered && poster.ShadeOpacity > 0.77);
            Assert.Equal(3, poster.AnimateCalls);
            Assert.False(poster.DwellPending || poster.TimerRunning);
        });

        Test("订阅封面滚动：静止指针上补发离开或定时收起立即落定遮罩，真实移动后恢复淡出", () =>
        {
            ResetHoverCursor(20, 30);
            HoverScrollGate.Shared.Reset();
            var scroll = new ScrollViewer();
            var poster = new MoviePilotSubscriptionPoster();
            poster.AttachTo(scroll);
            poster.TestEnter(HoverPointerEvent());
            Assert.True(poster.Hovered && poster.ShadeOpacity > 0.77);
            Assert.False(poster.LastAnimateSnap, "普通悬停不应跳过淡入");

            // 滚动后遮罩已经亮着；滚动落定窗口内补发离开或 100ms 兜底收起（即使手在滚轮上轻微抖动）
            // 必须直接落到 0，不等 180ms 淡出。
            scroll.RaiseViewChanged();
            Native.PointerPosition = new NativePoint { X = 21, Y = 31 };
            poster.WatchLeave();
            Assert.False(poster.Hovered);
            Assert.Equal(0d, poster.ShadeOpacity);
            Assert.True(poster.LastAnimateSnap, "滚动落定窗口内的离开必须立即落定遮罩");

            // 滚动落定窗口过后恢复普通淡入淡出。
            HoverScrollGate.Shared.Reset();
            Native.PointerPosition = new NativePoint { X = 120, Y = 60 };
            poster.TestEnter(HoverPointerEvent());
            Assert.True(poster.Hovered && poster.ShadeOpacity > 0.77);
            Assert.False(poster.LastAnimateSnap, "滚动落定后的悬停应恢复淡入");
            poster.WatchLeave();
            Assert.False(poster.Hovered);
            Assert.False(poster.LastAnimateSnap, "滚动落定后的离开应恢复淡出");
        });

        Test("订阅封面滚动：已展开的预览随滚动立即收起，遮罩保留且不重新计时", () =>
        {
            ResetHoverCursor(20, 30);
            HoverScrollGate.Shared.Reset();
            var scroll = new ScrollViewer();
            var poster = new MoviePilotSubscriptionPoster();
            poster.AttachTo(scroll);
            poster.TestEnter(HoverPointerEvent());
            HoverTestClock.Now += 500;
            poster.FireTimer();
            Assert.Equal(1, poster.PreviewOpens);

            scroll.RaiseViewChanged();
            Assert.True(poster.CloseCalls > 0, "滚动开始应收起已打开的预览");
            Assert.True(poster.Hovered && poster.ShadeOpacity > 0.77, "收起预览仍保留遮罩");
            Assert.False(poster.DwellPending || poster.TimerRunning);
        });

        Test("订阅封面更多按钮：指针停在右下角更多按钮上保留遮罩与按钮，不触发静止悬浮", () =>
        {
            ResetHoverCursor(20, 30);
            HoverScrollGate.Shared.Reset();
            var scroll = new ScrollViewer();
            var poster = new MoviePilotSubscriptionPoster();
            poster.AttachTo(scroll);
            poster.PlaceMoreButton(60, 110);

            // 指针进入封面空白处：暗罩与更多按钮出现，并开始半秒静止计时。
            poster.TestEnter(HoverPointerEvent());
            Assert.True(poster.Hovered && poster.ShadeOpacity > 0.77);
            Assert.True(poster.MoreVisible, "进入封面应露出右下角更多按钮");
            Assert.True(poster.DwellPending && poster.TimerRunning);

            // 指针移到右下角更多按钮上并停住：取消计时，但暗罩与按钮继续显示。
            Native.PointerPosition = new NativePoint { X = 76, Y = 126 };
            poster.Move(HoverPointerEvent());
            Assert.True(poster.Hovered, "停在更多按钮上仍应显示暗罩与按钮");
            Assert.True(poster.MoreVisible);
            Assert.False(poster.DwellPending, "更多按钮上不得启动静止计时");
            Assert.False(poster.TimerRunning, "更多按钮上不得运行静止计时");

            // 停在更多按钮上超过 500ms：补发的进入/移动事件与迟到计时都不能触发悬浮预览。
            for (var elapsed = 0; elapsed <= 1000; elapsed += 100)
            {
                HoverTestClock.Now += 100;
                poster.Move(HoverPointerEvent());
                poster.TestEnter(HoverPointerEvent());
                if (poster.TimerRunning) poster.FireTimer();
            }
            Assert.False(poster.DwellPending || poster.TimerRunning);
            Assert.Equal(0, poster.PreviewOpens);
            Assert.True(poster.Hovered && poster.MoreVisible, "暗罩与更多按钮应继续跟随指针");

            // 指针移回封面其它区域：重新开始半秒计时，到点才进入悬浮态。
            Native.PointerPosition = new NativePoint { X = 20, Y = 30 };
            poster.Move(HoverPointerEvent());
            Assert.True(poster.Hovered);
            Assert.True(poster.DwellPending && poster.TimerRunning, "离开更多按钮后应重新开始静止计时");
            Assert.Equal(500d, poster.TimerIntervalMs);
            HoverTestClock.Now += 499;
            poster.FireTimer();
            Assert.True(poster.DwellPending);
            Assert.Equal(0, poster.PreviewOpens);
            HoverTestClock.Now += 1;
            poster.FireTimer();
            Assert.Equal(1, poster.PreviewOpens);
        });

        Test("订阅封面更多按钮：直接停在更多按钮上进入不启动计时，收起或到点时同样拦截", () =>
        {
            // 直接停在右下角更多按钮上进入封面的瞬间（悬停后按钮才显示）：不开始计时。
            ResetHoverCursor(76, 126);
            HoverScrollGate.Shared.Reset();
            var scroll = new ScrollViewer();
            var direct = new MoviePilotSubscriptionPoster();
            direct.AttachTo(scroll);
            direct.PlaceMoreButton(60, 110);
            direct.TestEnter(HoverPointerEvent());
            Assert.True(direct.Hovered && direct.MoreVisible, "直接进入更多按钮仍应显示暗罩与按钮");
            Assert.False(direct.DwellPending);
            Assert.False(direct.TimerRunning);
            HoverTestClock.Now += 1000;
            direct.Move(HoverPointerEvent());
            Assert.Equal(0, direct.PreviewOpens);

            // 计时到点那一拍按物理光标复核：事件还没送到但指针已在更多按钮上，取消不弹。
            ResetHoverCursor(20, 30);
            HoverScrollGate.Shared.Reset();
            var lateScroll = new ScrollViewer();
            var late = new MoviePilotSubscriptionPoster();
            late.AttachTo(lateScroll);
            late.PlaceMoreButton(60, 110);
            late.TestEnter(HoverPointerEvent());
            Assert.True(late.DwellPending && late.TimerRunning);
            Native.PointerPosition = new NativePoint { X = 76, Y = 126 };
            HoverTestClock.Now += 500;
            late.FireTimer();
            Assert.False(late.DwellPending || late.TimerRunning, "到点时指针压在更多按钮上不得进入悬浮态");
            Assert.Equal(0, late.PreviewOpens);
            Assert.True(late.Hovered && late.MoreVisible);

            // 更多按钮收起时同一位置不拦截普通静止悬浮。
            ResetHoverCursor(20, 30);
            HoverScrollGate.Shared.Reset();
            var collapsedScroll = new ScrollViewer();
            var collapsed = new MoviePilotSubscriptionPoster();
            collapsed.AttachTo(collapsedScroll);
            collapsed.PlaceMoreButton(60, 110);
            collapsed.TestEnter(HoverPointerEvent());
            collapsed.SetMoreVisible(false);
            Native.PointerPosition = new NativePoint { X = 76, Y = 126 };
            collapsed.Move(HoverPointerEvent());
            Assert.True(collapsed.DwellPending && collapsed.TimerRunning, "更多按钮收起时不应拦截悬浮计时");
            HoverTestClock.Now += 500;
            collapsed.FireTimer();
            Assert.Equal(1, collapsed.PreviewOpens);
        });
    }
}
