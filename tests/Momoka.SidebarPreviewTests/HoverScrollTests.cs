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
        Test("整墙滚动共享同一个物理坐标和窗口换算，下一次滚动重取，移到新封面仍不自动预览", () =>
        {
            ResetHoverCursor(30, 24);
            var page = new ScrollView();
            var shelf = new ScrollViewer { TreeParent = page };
            var cards = Enumerable.Range(0, 32).Select(i => new PosterCard
            {
                XamlRoot = page.XamlRoot,
                Origin = new(i * 110, 0)
            }).ToArray();
            foreach (var card in cards)
            {
                card.Art.Origin = card.Origin;
                card.Art.XamlRoot = card.XamlRoot;
                card.AttachTo(shelf);
            }
            Native.CursorReads = Native.ClientReads = 0;
            page.RaiseViewChanged();
            Assert.True(cards[0].HoverOverlay);
            Assert.Equal(1, cards.Count(card => card.HoverOverlay));
            Assert.Equal(1, Native.CursorReads);
            Assert.Equal(1, Native.ClientReads);
            Assert.Equal(1, page.Listeners);
            Assert.Equal(1, shelf.Listeners);
            Native.PointerPosition.X = 256;
            shelf.RaiseViewChanged();
            Assert.True(cards[2].HoverOverlay);
            Assert.Equal(1, cards.Count(card => card.HoverOverlay));
            Assert.Equal(2, Native.CursorReads);
            Assert.Equal(2, Native.ClientReads);
            Native.PointerAvailable = false;
            try
            {
                page.RaiseViewChanged();
                Assert.Equal(0, cards.Count(card => card.HoverOverlay));
                Assert.Equal(3, Native.CursorReads);
                Assert.Equal(2, Native.ClientReads);
            }
            finally { Native.PointerAvailable = true; }
            page.RaiseViewChanged();
            Assert.True(cards[2].HoverOverlay);
            cards[2].Move(HoverPointerEvent());
            Assert.False(cards.Any(card => card.TimerRunning));
            Native.PointerPosition.X++;
            cards[2].Move(HoverPointerEvent());
            Assert.Equal(500d, cards[2].TimerIntervalMs);
        });

        Test("客户区外的指针不命中溢出边界的封面，窗口放宽后按新尺寸命中", () =>
        {
            ResetHoverCursor(160, 90);
            var page = new ScrollView();
            var root = new XamlRoot { Size = new(80, 90), RasterizationScale = 2 };
            var card = new PosterCard { XamlRoot = root };
            card.AttachTo(page);
            page.RaiseViewChanged();
            Assert.False(card.HoverOverlay);
            root.Size = new(81, 90);
            page.RaiseViewChanged();
            Assert.True(card.HoverOverlay);
            card.Origin = new(-32, 0);
            Native.PointerPosition.X = -1;
            page.RaiseViewChanged();
            Assert.False(card.HoverOverlay);
            Native.PointerPosition.X = 0;
            page.RaiseViewChanged();
            Assert.True(card.HoverOverlay);
            Native.PointerPosition.Y = 180;
            page.RaiseViewChanged();
            Assert.False(card.HoverOverlay);
        });

        Test("同一轮滚动的异根卡片按各自缩放判定，离树后不沿用旧坐标", () =>
        {
            ResetHoverCursor(120, 52);
            var page = new ScrollView();
            var one = new PosterCard { XamlRoot = page.XamlRoot };
            var two = new PosterCard { XamlRoot = new XamlRoot { RasterizationScale = 2 } };
            one.AttachTo(page);
            two.AttachTo(page);
            Native.CursorReads = Native.ClientReads = 0;
            page.RaiseViewChanged();
            Assert.False(one.HoverOverlay);
            Assert.True(two.HoverOverlay);
            Assert.Equal(1, Native.CursorReads);
            Assert.Equal(2, Native.ClientReads);
            two.XamlRoot = null;
            page.RaiseViewChanged();
            Assert.False(two.HoverOverlay);
        });

        Test("嵌套滚动各取一次光标，返回外层沿用同一次采样，离开回调恢复实时读数", () =>
        {
            ResetHoverCursor(42, 20);
            var outer = new ScrollView();
            var inner = new ScrollViewer();
            var a = new FrameworkElement { TreeParent = outer };
            var b = new FrameworkElement { TreeParent = inner };
            new PreviewScrollWatch(b, () => Assert.False(HoverScrollSensor.TryReadPointerOver(b, out _))).Watch();
            new PreviewScrollWatch(a, () =>
            {
                Assert.True(HoverScrollSensor.TryReadPointerOver(a, out _));
                Native.PointerPosition.X = 241;
                inner.RaiseViewChanged();
                Assert.True(HoverScrollSensor.TryReadPointerOver(a, out _));
            }).Watch();
            Native.CursorReads = 0;
            outer.RaiseViewChanged();
            Assert.Equal(2, Native.CursorReads);
            Assert.False(HoverScrollSensor.TryReadPointerOver(a, out _));
            Assert.Equal(3, Native.CursorReads);
        });

        Test("滚动回调内停看、换卡再看不会重复或漏发，最后一个离开即解订两个祖先", () =>
        {
            var outer = new ScrollViewer();
            var shelf = new ScrollView { TreeParent = outer };
            var anchor = new FrameworkElement { TreeParent = shelf };
            var calls = new List<int>();
            var second = new PreviewScrollWatch(anchor, () => calls.Add(2));
            PreviewScrollWatch? first = null;
            first = new PreviewScrollWatch(anchor, () =>
            {
                calls.Add(1);
                first!.Stop();
                second.Stop();
                second.Watch();
            });
            var last = new PreviewScrollWatch(anchor, () => calls.Add(3));
            first.Watch();
            second.Watch();
            last.Watch();
            shelf.RaiseViewChanged();
            Assert.Equal("13", string.Concat(calls));
            outer.RaiseViewChanged();
            Assert.Equal("1332", string.Concat(calls));
            Assert.Equal(1, outer.Listeners);
            last.Stop();
            second.Stop();
            second.Stop();
            Assert.Equal(0, outer.Listeners);
            Assert.Equal(0, shelf.Listeners);
            first.Watch();
            first.Stop();
            Assert.Equal(0, shelf.Listeners);
        });

        Test("封面滚动悬停：指针静止时滚轮滚动并停在封面上显示遮罩，重新移动并静止500ms才预览", () =>
        {
            var (card, scroll) = NewHoverCard(20, 30);

            // 滚轮滚动：内容从静止指针下方经过，滚动那一拍就按物理光标立即亮遮罩，不再等迟到的指针事件。
            scroll.RaiseViewChanged();
            Assert.True(card.HoverOverlay, "滚动经过封面应立即可见操作层遮罩");
            Assert.True(card.LastAnimateSnap, "滚动露出的遮罩必须跳过淡入直接落定");
            Assert.Equal(1, card.AnimateCalls);
            scroll.RaiseViewChanged();
            card.TestEnter(HoverPointerEvent());
            card.Move(HoverPointerEvent());
            Assert.True(card.HoverOverlay, "滚动停在封面上时仍应显示操作层遮罩");
            Assert.False(card.DwellPending, "静止指针不应启动静止预览计时");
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
            Assert.False(card.LastAnimateSnap, "真实静止满半秒的落定不是滚动瞬时态");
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
            Assert.Equal(1, card.AnimateCalls);
            Assert.False(card.DwellPending);
            Assert.False(card.TimerRunning);

            // 内容从指针下方滚走，没有收到任何 PointerExited：滚动回调按物理坐标立即收回遮罩。
            Native.PointerPosition = new NativePoint { X = 500, Y = 500 };
            scroll.RaiseViewChanged();
            Assert.False(card.HoverOverlay);
            Assert.True(card.LastAnimateSnap);
            Assert.Equal(2, card.AnimateCalls);

            // 内容再滚回指针下方：再次立即亮起，仍不启动静止计时（指针坐标没变）。
            Native.PointerPosition = new NativePoint { X = 20, Y = 30 };
            scroll.RaiseViewChanged();
            Assert.True(card.HoverOverlay);
            Assert.True(card.LastAnimateSnap);
            Assert.Equal(3, card.AnimateCalls);
            Assert.False(card.DwellPending);
            Assert.False(card.TimerRunning);
        });

        Test("封面悬停：普通指针进入立即显示遮罩，静止半秒后才开始预览", () =>
        {
            var (card, _) = NewHoverCard(20, 30);
            card.TestEnter(HoverPointerEvent());
            Assert.True(card.HoverOverlay, "普通悬停应立即显示遮罩");
            Assert.True(card.DwellPending && card.TimerRunning);
            Assert.False(card.DwellReady, "指针尚未静止半秒不应进入悬浮态");
            HoverTestClock.Now += 500;
            card.FireTimer();
            Assert.True(card.DwellReady);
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

        Test("封面播放键：指针停在播放键上保留遮罩与按钮，不触发静止悬浮", () =>
        {
            var (card, _) = NewHoverCard(20, 30);
            card.ShowPlayButton(50, 90);

            // 指针进入封面空白处：遮罩与播放键立即出现，并开始半秒静止计时。
            card.TestEnter(HoverPointerEvent());
            Assert.True(card.HoverOverlay, "进入封面应显示操作层遮罩");
            Assert.True(card.DwellPending && card.TimerRunning);
            Assert.Equal(1, card.AnimateCalls);

            // 指针移到封面中央的播放键上并停住：取消计时，但遮罩与播放键继续显示。
            Native.PointerPosition = new NativePoint { X = 74, Y = 114 };
            card.Move(HoverPointerEvent());
            Assert.True(card.HoverOverlay, "停在播放键上仍应显示遮罩与播放键");
            Assert.False(card.DwellPending, "播放键上不得启动静止计时");
            Assert.False(card.TimerRunning, "播放键上不得运行静止计时");
            Assert.Equal(1, card.AnimateCalls);

            // 停在播放键上超过 500ms：补发的进入/移动事件与迟到计时都不能触发悬浮预览。
            for (var elapsed = 0; elapsed <= 1000; elapsed += 100)
            {
                HoverTestClock.Now += 100;
                card.Move(HoverPointerEvent());
                card.TestEnter(HoverPointerEvent());
                if (card.TimerRunning) card.FireTimer();
            }
            Assert.False(card.DwellReady, "指针停在播放键上触发了悬浮");
            Assert.False(card.TimerRunning);
            Assert.Equal(0, card.PreviewOpens);
            Assert.True(card.HoverOverlay, "遮罩应继续跟随停在播放键上的指针");
            Assert.Equal(1, card.AnimateCalls);

            // 指针移回封面其它区域：重新开始半秒计时，到点才进入悬浮态。
            Native.PointerPosition = new NativePoint { X = 20, Y = 30 };
            card.Move(HoverPointerEvent());
            Assert.True(card.HoverOverlay);
            Assert.True(card.DwellPending, "离开播放键后应重新开始静止计时");
            Assert.True(card.TimerRunning);
            Assert.Equal(500d, card.TimerIntervalMs);
            HoverTestClock.Now += 499;
            card.FireTimer();
            Assert.False(card.DwellReady, "离开播放键不足 500ms 不得触发悬浮");
            Assert.Equal(0, card.PreviewOpens);
            HoverTestClock.Now += 1;
            card.FireTimer();
            Assert.True(card.DwellReady, "离开播放键并静止 500ms 应恢复悬浮");
            Assert.Equal(1, card.PreviewOpens);
        });

        Test("封面播放键：直接停在播放键上进入封面不启动计时，播放键未显示时照常悬浮", () =>
        {
            var (card, _) = NewHoverCard(74, 114);
            card.ShowPlayButton(50, 90);
            card.TestEnter(HoverPointerEvent());
            Assert.True(card.HoverOverlay, "直接进入播放键仍应显示遮罩与播放键");
            Assert.False(card.DwellPending);
            Assert.False(card.TimerRunning);
            HoverTestClock.Now += 1000;
            card.Move(HoverPointerEvent());
            Assert.Equal(0, card.PreviewOpens);

            // 不可播放的封面（播放键收起）与操作层尚未加载时不拦截普通静止悬浮。
            foreach (var mode in new[] { "collapsed", "unloaded" })
            {
                var (plain, _) = NewHoverCard(74, 114);
                if (mode == "collapsed")
                {
                    plain.ShowPlayButton(50, 90);
                    plain.PlayButton!.Visibility = Visibility.Collapsed;
                }
                plain.TestEnter(HoverPointerEvent());
                Assert.True(plain.DwellPending && plain.TimerRunning, mode);
                HoverTestClock.Now += 500;
                plain.FireTimer();
                Assert.True(plain.DwellReady, mode);
                Assert.Equal(1, plain.PreviewOpens, mode);
            }
        });

        Test("封面播放键：到点时指针已在播放键上或等待预览资料时移上播放键，都取消悬浮", () =>
        {
            // 计时到点那一拍按物理光标复核：指针已在播放键上则取消，不进入悬浮态。
            var (card, _) = NewHoverCard(20, 30);
            card.ShowPlayButton(50, 90);
            card.TestEnter(HoverPointerEvent());
            Assert.True(card.DwellPending && card.TimerRunning);
            Native.PointerPosition = new NativePoint { X = 74, Y = 114 };
            HoverTestClock.Now += 500;
            card.FireTimer();
            Assert.False(card.DwellReady, "到点时指针压在播放键上不得进入悬浮态");
            Assert.False(card.TimerRunning);
            Assert.Equal(0, card.PreviewOpens);
            Assert.True(card.HoverOverlay);

            // 半秒已到、正在补读预览资料时指针移到播放键：取消待弹出的悬浮。
            var (pending, _) = NewHoverCard(20, 30);
            pending.ShowPlayButton(50, 90);
            pending.TestEnter(HoverPointerEvent());
            HoverTestClock.Now += 500;
            pending.FireTimer();
            Assert.True(pending.DwellReady);
            Native.PointerPosition = new NativePoint { X = 74, Y = 114 };
            pending.Move(HoverPointerEvent());
            Assert.False(pending.DwellReady, "移上播放键应取消待弹出的悬浮");
            Assert.True(pending.HoverOverlay, "取消悬浮后遮罩与播放键仍保留");
            Assert.False(pending.DwellPending);
            Assert.False(pending.TimerRunning);
        });

        Test("封面操作按钮：指针停在已看／收藏／更多上保留遮罩与按钮，不触发静止悬浮", () =>
        {
            foreach (var slot in new[] { "watched", "favorite", "more" })
            {
                var (card, _) = NewHoverCard(20, 30);
                var button = card.ShowActionButton(slot, 90, 195);

                // 指针进入封面空白处：遮罩与底部操作按钮立即出现，并开始半秒静止计时。
                card.TestEnter(HoverPointerEvent());
                Assert.True(card.HoverOverlay, slot);
                Assert.Equal(Visibility.Visible, button.Visibility);
                Assert.True(card.DwellPending && card.TimerRunning, slot);

                // 指针移到操作按钮上并停住：取消计时，但遮罩与按钮继续显示。
                Native.PointerPosition = new NativePoint { X = 106, Y = 211 };
                card.Move(HoverPointerEvent());
                Assert.True(card.HoverOverlay, $"停在 {slot} 按钮上仍应显示遮罩与按钮");
                Assert.Equal(Visibility.Visible, button.Visibility);
                Assert.False(card.DwellPending, $"{slot} 按钮上不得启动静止计时");
                Assert.False(card.TimerRunning, $"{slot} 按钮上不得运行静止计时");

                // 停在按钮上超过 500ms：补发的进入/移动事件与迟到计时都不能触发悬浮预览。
                for (var elapsed = 0; elapsed <= 1000; elapsed += 100)
                {
                    HoverTestClock.Now += 100;
                    card.Move(HoverPointerEvent());
                    card.TestEnter(HoverPointerEvent());
                    if (card.TimerRunning) card.FireTimer();
                }
                Assert.False(card.DwellReady, $"指针停在 {slot} 按钮上触发了悬浮");
                Assert.False(card.TimerRunning, slot);
                Assert.Equal(0, card.PreviewOpens);
                Assert.True(card.HoverOverlay, $"遮罩应继续跟随停在 {slot} 按钮上的指针");

                // 指针移回封面其它区域：重新开始半秒计时，到点才进入悬浮态。
                Native.PointerPosition = new NativePoint { X = 20, Y = 30 };
                card.Move(HoverPointerEvent());
                Assert.True(card.DwellPending && card.TimerRunning, $"离开 {slot} 按钮后应重新开始静止计时");
                Assert.Equal(500d, card.TimerIntervalMs);
                HoverTestClock.Now += 499;
                card.FireTimer();
                Assert.False(card.DwellReady, $"离开 {slot} 按钮不足 500ms 不得触发悬浮");
                Assert.Equal(0, card.PreviewOpens);
                HoverTestClock.Now += 1;
                card.FireTimer();
                Assert.True(card.DwellReady, $"离开 {slot} 按钮并静止 500ms 应恢复悬浮");
                Assert.Equal(1, card.PreviewOpens);
            }
        });

        Test("封面操作按钮：直接停在按钮上进入封面不启动计时，按钮收起或操作层未加载时照常悬浮", () =>
        {
            foreach (var slot in new[] { "watched", "favorite", "more" })
            {
                var (direct, _) = NewHoverCard(106, 211);
                direct.ShowActionButton(slot, 90, 195);
                direct.TestEnter(HoverPointerEvent());
                Assert.True(direct.HoverOverlay, $"直接进入 {slot} 按钮仍应显示遮罩与按钮");
                Assert.False(direct.DwellPending, slot);
                Assert.False(direct.TimerRunning, slot);
                HoverTestClock.Now += 1000;
                direct.Move(HoverPointerEvent());
                Assert.Equal(0, direct.PreviewOpens);

                // 按钮收起：同一位置不拦截普通静止悬浮。
                var (collapsed, _) = NewHoverCard(20, 30);
                var hidden = collapsed.ShowActionButton(slot, 90, 195);
                collapsed.TestEnter(HoverPointerEvent());
                hidden.Visibility = Visibility.Collapsed;
                Native.PointerPosition = new NativePoint { X = 106, Y = 211 };
                collapsed.Move(HoverPointerEvent());
                Assert.True(collapsed.DwellPending && collapsed.TimerRunning, $"{slot} 收起时不应拦截悬浮计时");
                HoverTestClock.Now += 500;
                collapsed.FireTimer();
                Assert.Equal(1, collapsed.PreviewOpens);

                // 操作层尚未加载：同样不拦截普通静止悬浮。
                var (unloaded, _) = NewHoverCard(106, 211);
                unloaded.TestEnter(HoverPointerEvent());
                Assert.True(unloaded.DwellPending && unloaded.TimerRunning, $"{slot} 未加载时不应拦截悬浮计时");
                HoverTestClock.Now += 500;
                unloaded.FireTimer();
                Assert.Equal(1, unloaded.PreviewOpens);
            }
        });

        Test("封面操作按钮：到点时指针已在按钮上或等待预览资料时移上按钮，都取消悬浮", () =>
        {
            foreach (var slot in new[] { "watched", "favorite", "more" })
            {
                // 计时到点那一拍按物理光标复核：指针已在按钮上则取消，不进入悬浮态。
                var (card, _) = NewHoverCard(20, 30);
                card.ShowActionButton(slot, 90, 195);
                card.TestEnter(HoverPointerEvent());
                Assert.True(card.DwellPending && card.TimerRunning, slot);
                Native.PointerPosition = new NativePoint { X = 106, Y = 211 };
                HoverTestClock.Now += 500;
                card.FireTimer();
                Assert.False(card.DwellReady, $"到点时指针压在 {slot} 按钮上不得进入悬浮态");
                Assert.False(card.TimerRunning, slot);
                Assert.Equal(0, card.PreviewOpens);
                Assert.True(card.HoverOverlay, slot);

                // 半秒已到、正在补读预览资料时指针移到按钮：取消待弹出的悬浮。
                var (pending, _) = NewHoverCard(20, 30);
                pending.ShowActionButton(slot, 90, 195);
                pending.TestEnter(HoverPointerEvent());
                HoverTestClock.Now += 500;
                pending.FireTimer();
                Assert.True(pending.DwellReady, slot);
                Native.PointerPosition = new NativePoint { X = 106, Y = 211 };
                pending.Move(HoverPointerEvent());
                Assert.False(pending.DwellReady, $"移上 {slot} 按钮应取消待弹出的悬浮");
                Assert.True(pending.HoverOverlay, $"取消悬浮后遮罩与 {slot} 按钮仍保留");
                Assert.False(pending.DwellPending, slot);
                Assert.False(pending.TimerRunning, slot);
            }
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
