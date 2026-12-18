using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Interop;
using Momoka.Shell.Views;

namespace Momoka.Tests;

internal static partial class Program
{
    private static void RegisterSubscriptionHoverTests()
    {
        Test("订阅封面滚动：停留在封面只亮遮罩不放大不预览，重新移动静止500ms才放大预览", () =>
        {
            ResetHoverCursor(20, 30);
            HoverScrollGate.Shared.Reset();
            var scroll = new ScrollViewer();
            var poster = new MoviePilotSubscriptionPoster();
            poster.AttachTo(scroll);

            // 指针已停在这张封面上（完整悬停），开始滚轮：立即收到遮罩、取消放大与计时、关闭预览。
            poster.TestEnter(HoverPointerEvent());
            Assert.True(poster.Hovered && poster.Lifted && poster.ShadeOpacity > 0.77);
            Assert.True(poster.MoreVisible && poster.DwellPending && poster.TimerRunning);
            var beforeScrollAnimate = poster.AnimateCalls;

            scroll.RaiseViewChanged();
            Assert.True(poster.Hovered, "滚动停在封面上时遮罩必须保留");
            Assert.False(poster.Lifted, "滚动时不得保留放大档");
            Assert.True(poster.ShadeOpacity > 0.77, "滚动时遮罩应直接亮着");
            Assert.False(poster.DwellPending, "滚动开始应取消静止计时");
            Assert.True(poster.LastAnimateSnap, "滚动同步的遮罩应跳过淡入立即落定");
            Assert.Equal(beforeScrollAnimate + 1, poster.AnimateCalls);

            // 窗口与静止指针补发的进入/移动只维持遮罩，不放大、不开始计时。
            poster.TestEnter(HoverPointerEvent());
            poster.Move(HoverPointerEvent());
            Assert.True(poster.Hovered && !poster.Lifted);
            Assert.False(poster.DwellPending && poster.TimerRunning);
            Assert.Equal(0, poster.PreviewOpens);

            // 物理指针真的挪了一格：恢复完整悬停并等 500ms。
            Native.PointerPosition = new NativePoint { X = 21, Y = 30 };
            poster.Move(HoverPointerEvent());
            Assert.True(poster.Hovered && poster.Lifted, "真实移动后应恢复放大");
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
            Assert.False(poster.Lifted, "滚动显示的遮罩不得带出放大");
            Assert.False(poster.DwellPending && poster.TimerRunning);
            Assert.Equal(0, poster.PreviewOpens);

            Native.PointerPosition = new NativePoint { X = 500, Y = 500 };
            scroll.RaiseViewChanged();
            Assert.False(poster.Hovered);
            Assert.Equal(0, poster.ShadeOpacity);

            Native.PointerPosition = new NativePoint { X = 20, Y = 30 };
            scroll.RaiseViewChanged();
            Assert.True(poster.Hovered && poster.ShadeOpacity > 0.77);
            Assert.False(poster.Lifted || poster.DwellPending || poster.TimerRunning);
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
            Assert.True(poster.Lifted);

            scroll.RaiseViewChanged();
            Assert.True(poster.CloseCalls > 0, "滚动开始应收起已打开的预览");
            Assert.True(poster.Hovered && poster.ShadeOpacity > 0.77, "收起预览仍保留遮罩");
            Assert.False(poster.Lifted);
            Assert.False(poster.DwellPending || poster.TimerRunning);
        });
    }
}
