using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Momoka.Shell.Interop;
using Momoka.Shell.Views;

namespace Momoka.Tests;

internal static partial class Program
{
    private static void RegisterHoverScrollTests()
    {
        Test("封面滚动悬停：指针静止时滚轮滚动并停在封面上显示遮罩与轻微放大，重新移动并静止500ms才预览", () =>
        {
            var (card, scroll) = NewHoverCard(20, 30);

            // 滚轮滚动：内容从静止指针下方经过，滚动那一拍就按物理光标立即亮遮罩，不再等迟到的指针事件。
            scroll.RaiseViewChanged();
            Assert.True(card.HoverOverlay, "滚动经过封面应立即可见操作层遮罩");
            Assert.True(card.LastAnimateSnap, "滚动露出的遮罩必须跳过淡入直接落定");
            Assert.True(card.LastAnimateLifted, "滚动露出的遮罩应同时带出轻微放大动画");
            Assert.Equal(1, card.AnimateCalls);
            scroll.RaiseViewChanged();
            card.TestEnter(HoverPointerEvent());
            card.Move(HoverPointerEvent());
            Assert.True(card.HoverOverlay, "滚动停在封面上时仍应显示操作层遮罩");
            Assert.False(card.DwellPending, "静止指针不应启动静止放大计时");
            Assert.False(card.TimerRunning, "静止指针不应启动计时器");
            Assert.Equal(0, card.PreviewOpens);
            Assert.Equal(1, card.AnimateCalls);

            // 滚动停止后指针继续停在封面上：补发多少次移动/经过多久都只保留遮罩，不进入悬浮态。
            for (var elapsed = 0; elapsed <= 1000; elapsed += 100)
            {
                HoverTestClock.Now += 100;
                card.Move(HoverPointerEvent());
                card.TestEnter(HoverPointerEvent());
                if (card.TimerRunning) card.FireTimer();
            }
            Assert.False(card.DwellReady, "滚动停止后未移动的指针触发了悬浮");
            Assert.True(card.HoverOverlay, "遮罩应跟随静止指针继续显示");
            Assert.Equal(0, card.PreviewOpens);
            Assert.Equal(1, card.AnimateCalls);

            // 指针真实移动一格：重新开始半秒静止计时，到点才进入悬浮态。
            Native.PointerPosition = new NativePoint { X = 21, Y = 30 };
            card.Move(HoverPointerEvent());
            Assert.True(card.HoverOverlay, "指针重新移动后遮罩保持显示");
            Assert.True(card.DwellPending, "指针重新移动后应重新开始静止计时");
            Assert.True(card.TimerRunning);
            Assert.Equal(500d, card.TimerIntervalMs);

            HoverTestClock.Now += 499;
            card.FireTimer();
            Assert.False(card.DwellReady, "移动后不足500ms不得触发悬浮");
            Assert.Equal(1d, card.TimerIntervalMs);

            HoverTestClock.Now += 1;
            card.FireTimer();
            Assert.True(card.DwellReady, "重新移动后连续静止500ms应触发悬浮");
            Assert.Equal(1, card.PreviewOpens);
            Assert.Equal(2, card.AnimateCalls);
            Assert.False(card.LastAnimateSnap, "真实静止满半秒的放大不是滚动瞬时态");
        });

        Test("封面滚动悬停：指针原已悬停时开始滚轮，只取消悬浮与计时并保留遮罩，停止后不自行恢复", () =>
        {
            var (card, scroll) = NewHoverCard(20, 30);
            card.TestEnter(HoverPointerEvent());
            Assert.True(card.HoverOverlay && card.DwellPending && card.TimerRunning);
            Assert.Equal(1, card.AnimateCalls);
            HoverTestClock.Now += 200;

            scroll.RaiseViewChanged();
            Assert.True(card.HoverOverlay, "滚动开始应保留操作层遮罩");
            Assert.False(card.DwellPending, "滚动开始应取消静止计时");
            Assert.False(card.TimerRunning);
            Assert.Equal(2, card.AnimateCalls);
            Assert.True(card.LastAnimateSnap, "滚动时保留的遮罩应直接落定");
            Assert.True(card.LastAnimateLifted, "滚动开始后遮罩应保持轻微放大反馈");

            // 旧计时器迟到触发也不能在滚动停下来后把预览弹出来。
            HoverTestClock.Now += 400;
            card.FireTimer();
            Assert.False(card.DwellReady);
            Assert.Equal(0, card.PreviewOpens);
            scroll.RaiseViewChanged();
            HoverTestClock.Now += 1000;
            card.Move(HoverPointerEvent());
            Assert.True(card.HoverOverlay, "滚动停止后未移动的指针仍显示遮罩");
            Assert.False(card.DwellPending, "滚动停止后未移动的指针不能再次开始计时");
            Assert.Equal(0, card.PreviewOpens);

            Native.PointerPosition = new NativePoint { X = 20, Y = 31 };
            card.Move(HoverPointerEvent());
            Assert.True(card.DwellPending && card.TimerRunning);
            HoverTestClock.Now += 500;
            card.FireTimer();
            Assert.True(card.DwellReady);
            Assert.Equal(1, card.PreviewOpens);
        });

        Test("封面滚动悬停：滚动中移动了指针，停止后仍须再移动一次才能触发", () =>
        {
            var (card, scroll) = NewHoverCard(20, 30);
            scroll.RaiseViewChanged();

            // 滚动尚未停止时指针移动到新位置并产生事件。
            Native.PointerPosition = new NativePoint { X = 26, Y = 30 };
            card.Move(HoverPointerEvent());
            Assert.True(card.DwellPending, "滚动中真实移动应允许即时反馈和计时");
            Assert.True(card.TimerRunning);

            // 页面仍在滚动，下一帧以新位置重新上锁并取消计时；遮罩仍在。
            scroll.RaiseViewChanged();
            Assert.True(card.HoverOverlay, "滚动中遮罩仍随指针保留");
            Assert.False(card.DwellPending);
            Assert.False(card.TimerRunning);
            HoverTestClock.Now += 600;
            card.FireTimer();
            Assert.False(card.DwellReady);
            Assert.Equal(0, card.PreviewOpens);

            // 滚动停止后指针停在新位置，没有再次移动时补发事件只保留遮罩、不开始计时。
            card.Move(HoverPointerEvent());
            Assert.True(card.HoverOverlay);
            Assert.False(card.DwellPending);
            Assert.Equal(0, card.PreviewOpens);

            Native.PointerPosition = new NativePoint { X = 27, Y = 30 };
            card.Move(HoverPointerEvent());
            Assert.True(card.DwellPending && card.TimerRunning);
            HoverTestClock.Now += 500;
            card.FireTimer();
            Assert.True(card.DwellReady);
            Assert.Equal(1, card.PreviewOpens);
        });

        Test("封面滚动悬停：主页与详情页的 ScrollView 整页滚动取消悬浮与计时但保留遮罩", () =>
        {
            var (card, view) = NewHoverCardInScrollView(20, 30);

            // 指针已经在封面上悬停时，用滚轮上下滚动主页/详情页（两者都是 ScrollView，不是 ScrollViewer）。
            card.TestEnter(HoverPointerEvent());
            Assert.True(card.HoverOverlay && card.DwellPending && card.TimerRunning);
            HoverTestClock.Now += 200;

            view.RaiseViewChanged();
            Assert.True(card.HoverOverlay, "ScrollView 滚动开始应保留操作层遮罩");
            Assert.False(card.DwellPending, "ScrollView 滚动开始应取消静止计时");
            Assert.False(card.TimerRunning);
            Assert.Equal(2, card.AnimateCalls);
            Assert.True(card.LastAnimateSnap);
            Assert.True(card.LastAnimateLifted, "ScrollView 滚动时遮罩应带轻微放大动画");

            // 滚动停下时指针恰好停在新封面上：补发的进入/移动事件只显示遮罩，不能开始新的半秒计时。
            HoverTestClock.Now += 1000;
            view.RaiseViewChanged();
            card.TestEnter(HoverPointerEvent());
            card.Move(HoverPointerEvent());
            Assert.True(card.HoverOverlay, "ScrollView 滚动停止后应显示操作层遮罩");
            Assert.False(card.DwellPending);
            Assert.False(card.TimerRunning);
            Assert.Equal(0, card.PreviewOpens);

            // 只有物理指针真的移动后才进入悬浮态；
            Native.PointerPosition = new NativePoint { X = 21, Y = 30 };
            card.Move(HoverPointerEvent());
            Assert.True(card.HoverOverlay, "重新移动后遮罩保持显示");
            Assert.True(card.DwellPending && card.TimerRunning);
            Assert.Equal(500d, card.TimerIntervalMs);
            HoverTestClock.Now += 500;
            card.FireTimer();
            Assert.True(card.DwellReady);
            Assert.Equal(1, card.PreviewOpens);
        });

        Test("封面滚动悬停：货架 ScrollView 套在主页 ScrollView 里时两条滚动都能拦住静止指针", () =>
        {
            var (card, shelf, page) = NewNestedScrollViewCard(20, 30);
            foreach (var scroll in new FrameworkElement[] { shelf, page })
            {
                HoverScrollSensor.Reset();
                HoverTestClock.Now = 0;
                Native.PointerPosition = new NativePoint { X = 20, Y = 30 };
                card.TestEnter(HoverPointerEvent());
                Assert.True(card.DwellPending && card.TimerRunning);
                HoverTestClock.Now += 200;

                if (ReferenceEquals(scroll, shelf)) shelf.RaiseViewChanged();
                else page.RaiseViewChanged();

                Assert.True(card.HoverOverlay, "任一层 ScrollView 滚动都应保留操作层遮罩");
                Assert.False(card.DwellPending, "任一层 ScrollView 滚动都应取消静止计时");
                HoverTestClock.Now += 600;
                card.Move(HoverPointerEvent());
                Assert.True(card.HoverOverlay, "滚动停止后遮罩继续显示");
                Assert.False(card.DwellPending, "滚动后未移动的指针不得重新计时");
                Assert.Equal(0, card.PreviewOpens);
            }
        });

        Test("封面滚动悬停：遮罩按物理光标随滚动立即出现与收回，不等指针事件", () =>
        {
            var (card, scroll) = NewHoverCard(20, 30);
            Assert.False(card.HoverOverlay);

            // 静止指针下方滚来一张封面：第一次滚动回调就当拍亮起遮罩并跳过淡入。
            scroll.RaiseViewChanged();
            Assert.True(card.HoverOverlay);
            Assert.True(card.LastAnimateSnap);
            Assert.True(card.LastAnimateLifted, "静止指针下滚来的封面应立即带轻微放大动画");
            Assert.Equal(1, card.AnimateCalls);
            Assert.False(card.DwellPending);
            Assert.False(card.TimerRunning);

            // 内容从指针下方滚走，没有收到任何 PointerExited：滚动回调按物理坐标立即收回遮罩。
            Native.PointerPosition = new NativePoint { X = 500, Y = 500 };
            scroll.RaiseViewChanged();
            Assert.False(card.HoverOverlay);
            Assert.True(card.LastAnimateSnap);
            Assert.False(card.LastAnimateLifted, "滚走后应收回轻微放大");
            Assert.Equal(2, card.AnimateCalls);

            // 内容再滚回指针下方：再次立即亮起，仍不启动静止计时（指针坐标没变）。
            Native.PointerPosition = new NativePoint { X = 20, Y = 30 };
            scroll.RaiseViewChanged();
            Assert.True(card.HoverOverlay);
            Assert.True(card.LastAnimateSnap);
            Assert.True(card.LastAnimateLifted, "再次滚回封面应重新带出轻微放大动画");
            Assert.Equal(3, card.AnimateCalls);
            Assert.False(card.DwellPending);
            Assert.False(card.TimerRunning);
        });

        Test("封面悬停：普通指针进入仍先等静止半秒放大，不走滚动遮罩的即时放大", () =>
        {
            var (card, _) = NewHoverCard(20, 30);
            card.TestEnter(HoverPointerEvent());
            Assert.True(card.HoverOverlay, "普通悬停应立即显示遮罩");
            Assert.False(card.LastAnimateLifted, "普通悬停不得跳过静止半秒提前放大");
            Assert.True(card.DwellPending && card.TimerRunning);
            HoverTestClock.Now += 500;
            card.FireTimer();
            Assert.True(card.DwellReady);
            Assert.True(card.LastAnimateLifted, "静止半秒后才放大并预览");
            Assert.Equal(1, card.PreviewOpens);
        });

        Test("封面滚动悬停：滚动锁住静止指针后补发离开与定时收起直接落定，不算淡出延迟", () =>
        {
            var (card, scroll) = NewHoverCard(20, 30);

            // 普通指针进入仍走原有淡入过渡。
            card.TestEnter(HoverPointerEvent());
            Assert.True(card.HoverOverlay);
            Assert.False(card.LastAnimateSnap, "普通悬停不应跳过淡入");

            // 滚轮开始：内容从静止指针下方经过，遮罩当拍落定。
            scroll.RaiseViewChanged();
            Assert.True(card.HoverOverlay);
            Assert.True(card.LastAnimateSnap, "开始滚动后遮罩须立即落定");

            // 100ms 兜底计时或 WinUI 补发的 PointerExited 收起时（哪怕手在滚轮上轻微抖动了一两格像素）：
            // 遮罩必须当场收回，不再启动 180ms 淡出。
            Native.PointerPosition = new NativePoint { X = 21, Y = 31 };
            var before = card.AnimateCalls;
            card.WatchLeave();
            Assert.False(card.HoverOverlay, "指针滚离封面后遮罩应收起");
            Assert.Equal(before + 1, card.AnimateCalls);
            Assert.True(card.LastAnimateSnap, "滚动落定窗口内的补发离开也必须立即落定遮罩");

            // 滚动落定窗口过后指针真的挪动：恢复普通淡入淡出。
            HoverScrollGate.Shared.Reset();
            Native.PointerPosition = new NativePoint { X = 120, Y = 60 };
            card.TestEnter(HoverPointerEvent());
            Assert.True(card.HoverOverlay);
            Assert.False(card.LastAnimateSnap, "滚动落定后的普通悬停应恢复淡入");
            card.WatchLeave();
            Assert.False(card.HoverOverlay);
            Assert.False(card.LastAnimateSnap, "滚动落定后的普通离开应恢复淡出");
        });

        Test("封面滚动悬停：触控/笔不启动静止计时，滚轮后的静止指针不能被当成移动", () =>
        {
            var (card, scroll) = NewHoverCard(20, 30);
            card.TestEnter(HoverPointerEvent(Microsoft.UI.Input.PointerDeviceType.Touch));
            Assert.False(card.DwellPending);
            Assert.False(card.TimerRunning);
            scroll.RaiseViewChanged();
            HoverTestClock.Now += 600;
            card.Move(HoverPointerEvent());
            Assert.False(card.DwellPending);
            Assert.False(card.TimerRunning);
            Assert.Equal(0, card.PreviewOpens);
        });
    }

    private static (PosterCard Card, ScrollView Scroll) NewHoverCardInScrollView(int cursorX, int cursorY)
    {
        ResetHoverCursor(cursorX, cursorY);
        var scroll = new ScrollView();
        var card = new PosterCard();
        card.AttachTo(scroll);
        return (card, scroll);
    }

    private static (PosterCard Card, ScrollView Shelf, ScrollView Page) NewNestedScrollViewCard(int cursorX, int cursorY)
    {
        ResetHoverCursor(cursorX, cursorY);
        var page = new ScrollView();
        var shelf = new ScrollView { TreeParent = page };
        var card = new PosterCard();
        card.AttachTo(shelf);
        return (card, shelf, page);
    }

    private static void ResetHoverCursor(int cursorX, int cursorY)
    {
        HoverScrollSensor.Reset();
        HoverTestClock.Now = 0;
        Native.PointerAvailable = true;
        Native.PointerPosition = new NativePoint { X = cursorX, Y = cursorY };
    }

    private static (PosterCard Card, ScrollViewer Scroll) NewHoverCard(int cursorX, int cursorY)
    {
        ResetHoverCursor(cursorX, cursorY);
        var scroll = new ScrollViewer();
        var card = new PosterCard();
        card.AttachTo(scroll);
        return (card, scroll);
    }

    private static PointerRoutedEventArgs HoverPointerEvent(Microsoft.UI.Input.PointerDeviceType device = Microsoft.UI.Input.PointerDeviceType.Mouse)
        => new() { Pointer = { PointerDeviceType = device } };
}
