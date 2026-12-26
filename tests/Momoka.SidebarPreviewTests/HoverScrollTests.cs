using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Interop;
using Momoka.Shell.Views;

namespace Momoka.Tests;

internal static partial class Program
{
    private static void RegisterHoverScrollTests()
    {
        static void SetPointer(int x, int y)
        {
            Native.PointerAvailable = true;
            Native.PointerPosition = new NativePoint { X = x, Y = y };
        }

        Test("滚动分发期间换父级，旧通知快照不得改变新卡遮罩", () =>
        {
            var oldPage = new ScrollView();
            var page = new ScrollViewer();
            var anchor = new FrameworkElement { TreeParent = oldPage };
            var calls = 0;
            var watch = new PreviewScrollWatch(anchor, () => calls++);
            var move = new PreviewScrollWatch(anchor, () => { anchor.TreeParent = page; watch.Watch(); });
            move.Watch();
            watch.Watch();
            oldPage.RaiseViewChanged();
            Assert.Equal(0, calls);
            page.RaiseViewChanged();
            Assert.Equal(1, calls);
            move.Stop();
            watch.Stop();
            Assert.Equal(0, oldPage.Listeners);
            Assert.Equal(0, page.Listeners);
        });

        Test("滚动通知异常退出后不缓存窗口和坐标，后续指针事件重新读位置", () =>
        {
            SetPointer(18, 25);
            var element = new FrameworkElement();
            Native.CursorReads = Native.ClientReads = 0;
            Assert.Throws<InvalidOperationException>(() => PhysicalCursorHit.NotifyScroll(() =>
            {
                Assert.True(PhysicalCursorHit.TryReadOver(element, out _));
                Native.PointerPosition.X = 250;
                throw new InvalidOperationException("模拟视图在滚动中离树");
            }));
            Assert.False(PhysicalCursorHit.TryReadOver(element, out var cursor));
            Assert.Equal(250, cursor.X);
            Assert.Equal(2, Native.CursorReads);
            Assert.Equal(2, Native.ClientReads);
        });

        Test("嵌套货架的真实指针须同时命中横向货架、外层页面和封面", () =>
        {
            SetPointer(24, 36);
            var outer = new ScrollView { Origin = new(0, 37) };
            var inner = new ScrollViewer { TreeParent = outer, XamlRoot = outer.XamlRoot };
            var gate = new HoverScrollGate();
            var card = new Grid { TreeParent = inner, XamlRoot = outer.XamlRoot };
            var cover = new Grid { TreeParent = card, XamlRoot = outer.XamlRoot };
            var host = new WinUiCoverHoverHost(card, true, cover, scrollGate: gate);
            try
            {
                outer.RaiseViewChanged();
                Assert.False(host.Session.Hovered || host.TryReadOverCover(out _));
                outer.Origin = new(0, 36);
                inner.RaiseViewChanged();
                Assert.True(host.Session.Hovered && host.TryReadOverCover(out _));
                cover.Origin = new(0, -180);
                Assert.True(host.Session.Hovered && !host.TryReadOverCover(out _));
                cover.Origin = default;
                inner.Origin = new(25, 0);
                inner.RaiseViewChanged();
                Assert.False(host.Session.Hovered || host.TryReadOverCover(out _) || host.Session.IsDwellPending);
            }
            finally { host.Session.Detach(); }
        });

        Test("海报墙换行后补发旧卡进入或移动，不得留下第二层遮罩", () =>
        {
            SetPointer(24, 36);
            var scroll = new ScrollViewer();
            var first = new Grid { TreeParent = scroll, XamlRoot = scroll.XamlRoot };
            var second = new Grid { TreeParent = scroll, XamlRoot = scroll.XamlRoot };
            var gate = new HoverScrollGate();
            var previous = new WinUiCoverHoverHost(first, true, scrollGate: gate).Session;
            var next = new WinUiCoverHoverHost(second, true, scrollGate: gate).Session;
            try
            {
                previous.OnPointerEntered(true);
                Assert.True(previous.Hovered && previous.IsDwellPending);
                first.Origin = new(0, -240);
                scroll.RaiseViewChanged();
                Assert.False(previous.Hovered);
                Assert.True(next.Hovered);
                previous.OnPointerEntered(true);
                Assert.False(previous.Hovered, "迟到的进入重新点亮了旧卡");
                previous.OnPointerMoved(true, false);
                Assert.False(previous.Hovered, "迟到的移动重新点亮了旧卡");
                Assert.True(next.Hovered && !next.IsDwellPending && !previous.IsDwellPending);
            }
            finally
            {
                previous.Detach();
                next.Detach();
                DispatcherQueue.LastCreated = null;
            }
            Assert.Equal(0, scroll.Listeners);
        });

        Test("海报墙滚到新卡后补发离开，只有指针确实离开才收回遮罩", () =>
        {
            SetPointer(24, 36);
            var scroll = new ScrollViewer();
            var root = new Grid { TreeParent = scroll, XamlRoot = scroll.XamlRoot };
            var card = new WinUiCoverHoverHost(root, true, scrollGate: new HoverScrollGate()).Session;
            try
            {
                scroll.RaiseViewChanged();
                card.OnPointerExited(false);
                Assert.True(card.Hovered && !card.IsDwellPending, "静止鼠标下的遮罩误收回");
                SetPointer(24, -10);
                card.OnPointerExited(false);
                Assert.False(card.Hovered);
            }
            finally { card.Detach(); }
        });

        Test("容器从横向货架换到另一页，内外滚动监听随新祖先接回且不重复", () =>
        {
            var oldPage = new ScrollView();
            var shelf = new ScrollViewer { TreeParent = oldPage };
            var anchor = new FrameworkElement { TreeParent = shelf };
            var calls = 0;
            var watch = new PreviewScrollWatch(anchor, () => calls++);
            watch.Watch();
            var page = new ScrollView();
            shelf.TreeParent = page;
            watch.Watch();
            watch.Watch();
            Assert.Equal(0, oldPage.Listeners);
            Assert.Equal(1, shelf.Listeners);
            Assert.Equal(1, page.Listeners);
            oldPage.RaiseViewChanged();
            Assert.Equal(0, calls);
            shelf.RaiseViewChanged();
            page.RaiseViewChanged();
            Assert.Equal(2, calls);
            anchor.TreeParent = page;
            watch.Watch();
            Assert.Equal(0, shelf.Listeners);
            page.RaiseViewChanged();
            Assert.Equal(3, calls);
            anchor.TreeParent = null;
            watch.Watch();
            Assert.Equal(0, page.Listeners);
            anchor.TreeParent = oldPage;
            watch.Watch();
            oldPage.RaiseViewChanged();
            Assert.Equal(4, calls);
            watch.Stop();
            Assert.Equal(0, oldPage.Listeners);
        });

        Test("指针沿页头移出可见视口时，离窗轮询无需滚动事件也能撤掉遮罩和静止计时", () =>
        {
            SetPointer(36, 48);
            var page = new ScrollView();
            var strip = new ScrollViewer { TreeParent = page };
            var anchor = new Grid { TreeParent = strip, XamlRoot = page.XamlRoot };
            var card = new WinUiCoverHoverHost(anchor, true, scrollGate: new HoverScrollGate()).Session;
            try
            {
                card.OnPointerEntered(true);
                var poll = (DispatcherQueueTimer)typeof(HoverWatch).GetField("_timer",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
                Assert.True(poll.IsRunning && card.Hovered && card.IsDwellPending);
                page.Origin = new(0, 64);
                Native.PointerAvailable = false;
                poll.Fire();
                Assert.True(card.Hovered);
                Native.PointerAvailable = true;
                poll.Fire();
                Assert.False(card.Hovered || card.IsDwellPending, "裁切到页头下仍保留悬停");
                SetPointer(36, 72);
                card.OnPointerEntered(true);
                poll.Fire();
                Assert.True(card.Hovered && card.IsDwellPending);
                strip.ActualWidth = 24;
                poll.Fire();
                Assert.False(card.Hovered || card.IsDwellPending);
            }
            finally
            {
                Native.PointerAvailable = true;
                card.Detach();
            }
            Assert.Equal(0, strip.Listeners);
            Assert.Equal(0, page.Listeners);
        });

        Test("卡片与指针相交但外层滚动视口已裁剪或离树时结束悬停，重挂后恢复命中", () =>
        {
            SetPointer(36, 48);
            var page = new ScrollView();
            var strip = new ScrollViewer { TreeParent = page };
            var anchor = new Grid { TreeParent = strip, XamlRoot = page.XamlRoot };
            var card = new WinUiCoverHoverHost(anchor, true, scrollGate: new HoverScrollGate()).Session;
            try
            {
                page.RaiseViewChanged();
                Assert.True(card.Hovered);
                strip.ActualWidth = 24;
                page.RaiseViewChanged();
                Assert.False(card.Hovered);
                strip.ActualWidth = 100;
                page.Origin = new(0, 64);
                strip.RaiseViewChanged();
                Assert.False(card.Hovered);
                page.Origin = default;
                page.RaiseViewChanged();
                Assert.True(card.Hovered);
                page.DetachedDuringTransform = true;
                strip.RaiseViewChanged();
                Assert.False(card.Hovered);
                Assert.False(card.IsDwellPending);
                page.DetachedDuringTransform = false;
                strip.RaiseViewChanged();
                Assert.True(card.Hovered);
            }
            finally { card.Detach(); }
            Assert.Equal(0, strip.Listeners);
            Assert.Equal(0, page.Listeners);
        });

        Test("整墙滚动共享同一个物理坐标和窗口换算，下一次滚动重取，移到新封面仍不自动预览", () =>
        {
            SetPointer(30, 24);
            var page = new ScrollView { ActualWidth = 540 };
            var shelf = new ScrollViewer { TreeParent = page, ActualWidth = 340 };
            var anchors = Enumerable.Range(0, 32).Select(i => new Grid
            {
                XamlRoot = page.XamlRoot, TreeParent = shelf,
                Origin = new(i * 110, 0)
            }).ToArray();
            var gate = new HoverScrollGate();
            var cards = anchors.Select(root => new WinUiCoverHoverHost(root, supportsPreview: true, scrollGate: gate).Session).ToArray();
            Native.CursorReads = Native.ClientReads = 0;
            page.RaiseViewChanged();
            Assert.True(cards[0].Hovered);
            Assert.Equal(1, cards.Count(card => card.Hovered));
            Assert.Equal(1, Native.CursorReads);
            Assert.Equal(1, Native.ClientReads);
            Assert.Equal(1, page.Listeners);
            Assert.Equal(1, shelf.Listeners);
            Native.PointerPosition.X = 256;
            shelf.RaiseViewChanged();
            Assert.True(cards[2].Hovered);
            Assert.Equal(1, cards.Count(card => card.Hovered));
            Assert.Equal(2, Native.CursorReads);
            Assert.Equal(2, Native.ClientReads);
            Native.PointerAvailable = false;
            try
            {
                page.RaiseViewChanged();
                Assert.Equal(0, cards.Count(card => card.Hovered));
                Assert.Equal(3, Native.CursorReads);
                Assert.Equal(2, Native.ClientReads);
            }
            finally { Native.PointerAvailable = true; }
            page.RaiseViewChanged();
            Assert.True(cards[2].Hovered);
            cards[2].OnPointerMoved(true, false);
            Assert.False(cards.Any(card => card.IsDwellPending));
            Native.PointerPosition.X++;
            cards[2].OnPointerMoved(true, false);
            Assert.True(cards[2].IsDwellPending);
            foreach (var card in cards) card.Detach();
        });

        Test("客户区外的指针不命中溢出边界的封面，窗口放宽后按新尺寸命中", () =>
        {
            SetPointer(160, 90);
            var page = new ScrollView();
            var root = new XamlRoot { Size = new(80, 90), RasterizationScale = 2 };
            var anchor = new Grid { XamlRoot = root, TreeParent = page };
            var card = new WinUiCoverHoverHost(anchor, true, scrollGate: new HoverScrollGate()).Session;
            page.RaiseViewChanged();
            Assert.False(card.Hovered);
            root.Size = new(81, 90);
            page.RaiseViewChanged();
            Assert.True(card.Hovered);
            anchor.Origin = new(-32, 0);
            Native.PointerPosition.X = -1;
            page.RaiseViewChanged();
            Assert.False(card.Hovered);
            Native.PointerPosition.X = 0;
            page.RaiseViewChanged();
            Assert.True(card.Hovered);
            Native.PointerPosition.Y = 180;
            page.RaiseViewChanged();
            Assert.False(card.Hovered);
        });

        Test("同一轮滚动的异根卡片按各自缩放判定，离树后不沿用旧坐标", () =>
        {
            SetPointer(120, 52);
            var page = new ScrollView();
            var one = new Grid { XamlRoot = page.XamlRoot };
            var two = new Grid { XamlRoot = new XamlRoot { RasterizationScale = 2 } };
            one.TreeParent = two.TreeParent = page;
            var first = new WinUiCoverHoverHost(one, true, scrollGate: new HoverScrollGate()).Session;
            var second = new WinUiCoverHoverHost(two, true, scrollGate: new HoverScrollGate()).Session;
            Native.CursorReads = Native.ClientReads = 0;
            page.RaiseViewChanged();
            Assert.False(first.Hovered);
            Assert.True(second.Hovered);
            Assert.Equal(1, Native.CursorReads);
            Assert.Equal(2, Native.ClientReads);
            two.XamlRoot = null;
            page.RaiseViewChanged();
            Assert.False(second.Hovered);
        });

        Test("嵌套滚动各取一次光标，返回外层沿用同一次采样，离开回调恢复实时读数", () =>
        {
            SetPointer(42, 20);
            var outer = new ScrollView();
            var inner = new ScrollViewer();
            var a = new FrameworkElement { TreeParent = outer };
            var b = new FrameworkElement { TreeParent = inner };
            new PreviewScrollWatch(b, () => Assert.False(PhysicalCursorHit.TryReadOver(b, out _))).Watch();
            new PreviewScrollWatch(a, () =>
            {
                Assert.True(PhysicalCursorHit.TryReadOver(a, out _));
                Native.PointerPosition.X = 241;
                inner.RaiseViewChanged();
                Assert.True(PhysicalCursorHit.TryReadOver(a, out _));
            }).Watch();
            Native.CursorReads = 0;
            outer.RaiseViewChanged();
            Assert.Equal(2, Native.CursorReads);
            Assert.False(PhysicalCursorHit.TryReadOver(a, out _));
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

        Test("封面物理命中：滚出客户区的卡片不在窗外响应，回到可见部分按当前缩放重新测量", () =>
        {
            var root = new XamlRoot { Size = new(200, 100), RasterizationScale = 1.5 };
            var card = new Grid { XamlRoot = root, ActualWidth = 80, ActualHeight = 60, Origin = new(160, 70) };
            var previous = Native.PointerPosition;
            try
            {
                Move(301, 140);
                Assert.True(PhysicalCursorHit.TryRead(card, out var over, out var position));
                Assert.False(over);
                Assert.Equal((301, 140), position);
                Move(299, 150);
                Assert.False(PhysicalCursorHit.TryReadOver(card, out _));
                Move(300, 149);
                Assert.False(PhysicalCursorHit.TryReadOver(card, out _));
                Assert.Equal(0, card.TransformCount);
                Move(299, 149);
                Assert.True(PhysicalCursorHit.TryReadOver(card, out _));
                Assert.Equal(1, card.TransformCount);
                root.Size = new(320, 200);
                root.RasterizationScale = 1;
                Move(209, 123);
                Assert.True(PhysicalCursorHit.TryReadOver(card, out _));
                card.Origin = new(-20, -20);
                Move(-1, 10);
                Assert.False(PhysicalCursorHit.TryReadOver(card, out _));
                Move(10, -1);
                Assert.False(PhysicalCursorHit.TryReadOver(card, out _));
                Assert.Equal(2, card.TransformCount);
                Move(0, 0);
                Assert.True(PhysicalCursorHit.TryReadOver(card, out _));
                Assert.Equal(3, card.TransformCount);
            }
            finally { Native.PointerPosition = previous; }

            static void Move(int x, int y) => Native.PointerPosition = new NativePoint { X = x, Y = y };
        });

        Test("弱引用计时器：页面存活时重启仍能收到每次单次回调", () =>
        {
            var calls = new List<int>();
            var timer = WeakDispatcherTimer.Create(DispatcherQueue.GetForCurrentThread()!, calls, static log => log.Add(log.Count));
            try
            {
                Assert.False(timer.IsRepeating);
                timer.Start();
                timer.Fire();
                timer.Stop();
                timer.Start();
                timer.Fire();
                Assert.Equal(2, calls.Count);
            }
            finally
            {
                timer.Stop();
                DispatcherQueue.LastCreated = null;
            }
        });

        Test("封面悬停计时：静止和收起计时器不保活离树的卡片根与会话，迟到回调安全", () =>
        {
            var previous = Native.PointerPosition;
            try
            {
                Native.PointerPosition = new NativePoint { X = 20, Y = 30 };
                var (root, session, dwell, grace) = ArmTimers();
                Assert.False(dwell.IsRunning || grace.IsRunning);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Assert.False(root.TryGetTarget(out _));
                Assert.False(session.TryGetTarget(out _));
                dwell.Fire();
                grace.Fire();
            }
            finally
            {
                Native.PointerPosition = previous;
                DispatcherQueue.LastCreated = null;
            }

            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
            static (WeakReference<Grid>, WeakReference<CoverHoverSession>, DispatcherQueueTimer, DispatcherQueueTimer) ArmTimers()
            {
                var root = new Grid();
                var host = new WinUiCoverHoverHost(root, supportsPreview: true, scrollGate: new HoverScrollGate());
                var session = host.Session;
                try
                {
                    session.OnPointerEntered(true);
                    var dwell = DispatcherQueue.LastCreated!;
                    Assert.True(dwell.IsRunning && session.IsDwellPending);
                    session.OnPreviewOpened();
                    session.OnPointerExited(false);
                    var grace = DispatcherQueue.LastCreated!;
                    Assert.True(!dwell.IsRunning && grace.IsRunning);
                    return (new(root), new(session), dwell, grace);
                }
                finally { session.Detach(); }
            }
        });

        Test("封面滚动监听：保留内容根和内层货架，拒绝根外宿主，换窗重挂不重复", () =>
        {
            var host = new ScrollViewer();
            var page = new ScrollView { TreeParent = host };
            var shelf = new ScrollViewer { TreeParent = page };
            var card = new Grid { TreeParent = shelf, XamlRoot = new() { Content = page } };
            var calls = 0;
            var watch = new PreviewScrollWatch(card, () => calls++);
            watch.Watch();
            watch.Watch();
            shelf.RaiseViewChanged();
            page.RaiseViewChanged();
            Assert.Equal(2, calls);
            host.RaiseViewChanged();
            Assert.Equal(2, calls);
            watch.Stop();
            watch.Stop();
            var root = new Grid { TreeParent = host };
            var next = new ScrollView { TreeParent = root };
            card.TreeParent = next;
            card.XamlRoot = new() { Content = root };
            watch.Watch();
            page.RaiseViewChanged();
            shelf.RaiseViewChanged();
            host.RaiseViewChanged();
            next.RaiseViewChanged();
            Assert.Equal(3, calls);
            watch.Stop();
            next.RaiseViewChanged();
            Assert.Equal(3, calls);
        });

        Test("封面滚动监听：卡片本身是内容根时没有应用内滚动祖先", () =>
        {
            var outside = new ScrollView();
            var card = new Grid { TreeParent = outside };
            card.XamlRoot = new() { Content = card };
            var calls = 0;
            var watch = new PreviewScrollWatch(card, () => calls++);
            watch.Watch();
            outside.RaiseViewChanged();
            Assert.Equal(0, calls);
        });

        Test("媒体卡补读：离开事件尚未送达，返回时必须仍在封面图上", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            host.Clock = 500;
            host.FireDwellTimer();
            Assert.True(session.CanCommitPendingPreview());
            host.Cursor = (500, 500);
            Assert.False(session.CanCommitPendingPreview());
        });

        Test("媒体卡补读：移到标题区作废就绪，回到封面重新等半秒", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            host.Clock = 500;
            host.FireDwellTimer();
            Assert.True(session.CanCommitPendingPreview());
            host.Cursor = (20, 130);
            session.OnPointerMoved(true, false);
            Assert.True(session.Hovered);
            Assert.False(session.IsDwellReady);
            host.Cursor = (20, 30);
            session.OnPointerMoved(true, false);
            Assert.True(host.DwellRunning);
            Assert.Equal(500L, host.DwellDelayMs);
        });

        Test("封面滚动悬停：滚过静止指针即落定，重复帧与补发事件不重画，移动1px才重新计时", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnSurfaceScrolled();
            Assert.True(host.LastVisualHovered && host.LastVisualSnap);
            session.OnSurfaceScrolled();
            for (var i = 0; i < 11; i++)
            {
                host.Clock += 100;
                session.OnPointerEntered(true);
                session.OnPointerMoved(true, false);
                session.OnDwellTimerElapsed();
            }
            Assert.True(session.Hovered);
            Assert.False(session.IsDwellPending || host.DwellRunning);
            Assert.Equal(0, host.DwellStarts);
            Assert.Equal(1, host.Visuals.Count);
            Assert.Equal(0, host.RequestedOpenPreviews);
            host.Cursor = (21, 30);
            session.OnPointerMoved(true, false);
            CompleteFreshDwell(host, session);
        });

        Test("封面滚动悬停：悬停中滚轮打断，迟到计时无效，下一帧在移动后重新上锁", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(true);
            Assert.True(host.LastVisualHovered && !host.LastVisualSnap && host.DwellRunning);
            host.Clock = 200;
            session.OnSurfaceScrolled();
            Assert.True(host.LastVisualHovered && host.LastVisualSnap);
            Assert.Equal(2, host.Visuals.Count);
            Assert.False(host.DwellRunning || session.IsDwellPending);
            host.Clock = 600;
            session.OnDwellTimerElapsed();
            Assert.Equal(0, host.RequestedOpenPreviews);
            host.Cursor = (26, 30);
            session.OnPointerMoved(true, false);
            Assert.True(host.DwellRunning);
            session.OnSurfaceScrolled();
            Assert.False(host.DwellRunning);
            host.Clock += 1000;
            session.OnPointerMoved(true, false);
            session.OnDwellTimerElapsed();
            Assert.True(session.Hovered && !session.IsDwellPending);
            Assert.Equal(0, host.RequestedOpenPreviews);
            host.Cursor = (26, 31);
            session.OnPointerMoved(true, false);
            CompleteFreshDwell(host, session);
        });

        foreach (var surface in new[] { "ScrollViewer", "整页 ScrollView", "嵌套货架", "嵌套页面" })
        {
            Test($"封面滚动悬停：{surface} 的 ViewChanged 经生产监听器取消静止，离树停止，再挂树恢复", () =>
            {
                var page = new ScrollView();
                var shelf = new ScrollView { TreeParent = page };
                var viewer = new ScrollViewer();
                var root = new Grid
                {
                    TreeParent = surface switch
                    {
                        "ScrollViewer" => viewer,
                        "整页 ScrollView" => page,
                        _ => shelf
                    }
                };
                Action scroll = surface switch
                {
                    "ScrollViewer" => viewer.RaiseViewChanged,
                    "嵌套货架" => shelf.RaiseViewChanged,
                    _ => page.RaiseViewChanged
                };
                Native.PointerAvailable = true;
                Native.PointerPosition = new NativePoint { X = 20, Y = 30 };
                var visuals = new List<(bool Hovered, bool Snap)>();
                var gate = new HoverScrollGate();
                var host = new WinUiCoverHoverHost(root, supportsPreview: true, cover: new Grid { ActualHeight = 100 },
                    applyHoverVisual: (up, snap) => visuals.Add((up, snap)), canOpenPreview: () => true, scrollGate: gate);
                var session = host.Session;
                try
                {
                    session.OnPointerEntered(true);
                    Assert.True(session.IsDwellPending);
                    scroll();
                    Assert.Equal((true, true), visuals[^1]);
                    Assert.True(gate.IsBlocked);
                    Assert.False(session.IsDwellPending);
                    scroll();
                    session.OnPointerEntered(true);
                    session.OnPointerMoved(true, false);
                    Assert.Equal(2, visuals.Count);
                    Assert.False(session.IsDwellPending);
                    Native.PointerPosition = new NativePoint { X = 21, Y = 30 };
                    session.OnPointerMoved(true, false);
                    Assert.True(session.IsDwellPending);
                    session.OnPreviewOpened();
                    scroll();
                    Assert.False(session.IsPreviewOpen || session.IsDwellPending);
                    session.Detach();
                    gate.Reset();
                    scroll();
                    Assert.False(gate.IsBlocked);
                    session.Attach();
                    scroll();
                    Assert.True(gate.IsBlocked && session.Hovered);
                }
                finally { session.Detach(); }
            });
        }

        Test("封面滚动悬停：原地滚入、滚出、滚回均当帧切换遮罩，无需指针事件", () =>
        {
            var (host, session) = NewHoverSession();
            foreach (var y in new[] { 0, 200, 0 })
            {
                host.RootBounds = (0, y, 100, 150);
                host.CoverBounds = (0, y, 100, 100);
                session.OnSurfaceScrolled();
                Assert.Equal((y == 0, true), host.Visuals[^1]);
                Assert.False(host.DwellRunning);
            }
            Assert.Equal(3, host.Visuals.Count);
        });

        Test("封面滚动悬停：轻微抖动后补发离开与观察器兜底在180ms内瞬收，之后正常淡入淡出", () =>
        {
            foreach (var watch in new[] { false, true })
            {
                var (host, session) = NewHoverSession();
                session.OnSurfaceScrolled();
                host.Clock = watch ? 100 : 180;
                host.Cursor = (21, 31);
                if (watch) session.OnWatchLeave();
                else session.OnPointerExited(eventPositionInsideRoot: false);
                Assert.Equal((false, true), host.Visuals[^1]);
                Assert.Equal(2, host.Visuals.Count);
                host.Clock = 181;
                session.OnPointerEntered(true);
                Assert.Equal((true, false), host.Visuals[^1]);
                session.OnWatchLeave();
                Assert.Equal((false, false), host.Visuals[^1]);
            }
        });

        Test("封面悬停：触控与笔不计时，滚动后补发移动也不计时，普通鼠标进入立即显示操作层", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(false);
            session.OnPointerMoved(false, false);
            Assert.False(host.DwellRunning);
            session.OnSurfaceScrolled();
            host.Clock = 600;
            session.OnPointerMoved(true, false);
            Assert.False(host.DwellRunning);
            Assert.Equal(0, host.RequestedOpenPreviews);
            var (plain, mouse) = NewHoverSession();
            mouse.OnPointerEntered(true);
            Assert.True(plain.LastVisualHovered && !plain.LastVisualSnap);
            CompleteFreshDwell(plain, mouse);
        });

        Test("媒体卡触控：没有鼠标悬停时按压移出，松开前已恢复卡片尺寸", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(false);
            session.OnPointerPressed(true);
            Assert.True(session.IsPressed && !session.Hovered);
            session.OnPointerExited(false);
            Assert.False(session.IsPressed);
            Assert.Equal((false, false), host.Visuals.Single());
            session.OnPointerReleased();
            Assert.False(host.DwellRunning);
        });

        Test("媒体卡预览：指针进入面板后滚动直接关闭，取消宽限且不重复关闭", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(true);
            CompleteFreshDwell(host, session);
            session.OnPreviewOpened();
            host.Cursor = (500, 500);
            session.OnPointerExited(false);
            Assert.True(host.CloseGraceRunning);
            session.OnPreviewHoverChanged(true);
            session.OnSurfaceScrolled();
            Assert.False(session.IsPreviewOpen || host.CloseGraceRunning);
            session.OnCloseGraceTimerElapsed();
            Assert.True(host.RequestedClosePreviews.Single());
        });

        Test("媒体卡预览：计时到点丧失资格，恢复后移动可重新等半秒", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(true);
            host.PreviewAllowed = false;
            host.Clock += 500;
            host.FireDwellTimer();
            Assert.False(session.IsDwellReady);
            Assert.Equal(0, host.RequestedOpenPreviews);
            host.PreviewAllowed = true;
            session.OnPointerMoved(true, false);
            CompleteFreshDwell(host, session);
        });

        Test("封面离开再移回后旧的关闭信号不能借用下一次宽限", () =>
        {
            SetPointer(20, 30);
            var closed = new List<bool>();
            var host = new WinUiCoverHoverHost(new Grid(), supportsPreview: true, canOpenPreview: () => true,
                requestClosePreview: closed.Add, scrollGate: new HoverScrollGate());
            var session = host.Session;
            try
            {
                session.OnPointerEntered(true);
                session.OnPreviewOpened();
                session.OnPointerExited(false);
                var previous = DispatcherQueue.LastCreated!;
                var posted = previous.CaptureTick();
                session.OnPreviewHoverChanged(true);
                Assert.False(previous.IsRunning);
                session.OnPreviewHoverChanged(false);
                var next = DispatcherQueue.LastCreated!;
                Assert.True(next.IsRunning && session.IsPreviewOpen);
                posted();
                Assert.True(next.IsRunning && session.IsPreviewOpen && closed.Count == 0, "旧回调收走了刚刚开始的宽限");
                next.Fire();
                Assert.True(!session.IsPreviewOpen && !closed.Single());
            }
            finally
            {
                session.Detach();
                DispatcherQueue.LastCreated = null;
            }
        });

        Test("封面预览外部关闭重开后丢弃此前已经投递的关闭信号", () =>
        {
            SetPointer(20, 30);
            var closed = new List<bool>();
            var host = new WinUiCoverHoverHost(new Grid(), supportsPreview: true, canOpenPreview: () => true,
                requestClosePreview: closed.Add, scrollGate: new HoverScrollGate());
            var session = host.Session;
            try
            {
                session.OnPointerEntered(true);
                session.OnPreviewOpened();
                session.OnPointerExited(false);
                var posted = DispatcherQueue.LastCreated!.CaptureTick();
                session.OnPreviewClosedExternally();
                session.OnPointerEntered(true);
                session.OnPreviewOpened();
                session.OnPointerExited(false);
                var current = DispatcherQueue.LastCreated!;
                Assert.True(current.IsRunning);
                posted();
                Assert.True(current.IsRunning && session.IsPreviewOpen && closed.Count == 0, "前一次的离开提前收起重开的预览");
                current.Fire();
                Assert.True(!session.IsPreviewOpen && !closed.Single());
            }
            finally
            {
                session.Detach();
                DispatcherQueue.LastCreated = null;
            }
        });

        Test("封面滚动后沿用同一坐标的旧停留投递不能重置下一次等待", () =>
        {
            SetPointer(20, 30);
            var scroll = new ScrollViewer();
            var grid = new Grid { TreeParent = scroll, XamlRoot = scroll.XamlRoot };
            var opened = 0;
            var host = new WinUiCoverHoverHost(grid, true, requestOpenPreview: () => opened++,
                canOpenPreview: () => true, scrollGate: new HoverScrollGate());
            var session = host.Session;
            try
            {
                session.OnPointerEntered(true);
                var previous = DispatcherQueue.LastCreated!;
                var posted = previous.CaptureTick();
                scroll.RaiseViewChanged();
                Assert.False(previous.IsRunning || session.IsDwellPending);
                SetPointer(21, 30);
                session.OnPointerMoved(true, false);
                var next = DispatcherQueue.LastCreated!;
                var starts = next.Starts;
                Assert.True(session.IsDwellPending && next.IsRunning);
                posted();
                Assert.True(session.IsDwellPending && next.IsRunning && starts == next.Starts && opened == 0,
                    "之前排队的停留事件重新排了新卡的计时");
            }
            finally
            {
                session.Detach();
                DispatcherQueue.LastCreated = null;
            }
        });

        Test("封面生产宿主：静止与宽限各自复用单次计时器，回调只作用于当前会话", () =>
        {
            Native.PointerAvailable = true;
            Native.PointerPosition = new NativePoint { X = 20, Y = 30 };
            var closed = new List<bool>();
            var host = new WinUiCoverHoverHost(new Grid(), supportsPreview: true, canOpenPreview: () => true,
                requestClosePreview: closed.Add, scrollGate: new HoverScrollGate());
            var session = host.Session;
            try
            {
                session.OnPointerEntered(true);
                var dwell = DispatcherQueue.LastCreated!;
                Assert.True(dwell.IsRunning && !dwell.IsRepeating && session.IsDwellPending);
                for (var i = 0; i < 120; i++)
                {
                    SetPointer(20 + i % 10, 30);
                    session.OnPointerMoved(true, false);
                }
                Assert.Equal(1, dwell.Starts);
                Assert.Equal(1, dwell.Handlers);
                Native.PointerAvailable = false;
                dwell.Fire();
                Assert.False(dwell.IsRunning || session.IsDwellPending);
                Assert.Equal(0, dwell.Handlers);
                Native.PointerAvailable = true;
                session.OnPointerMoved(true, false);
                Assert.True(dwell.IsRunning && dwell.Starts == 2);
                session.OnPreviewOpened();
                session.OnPointerExited(false);
                var grace = DispatcherQueue.LastCreated!;
                Assert.False(dwell.IsRunning || grace.IsRepeating);
                Assert.Equal(TimeSpan.FromMilliseconds(180), grace.Interval);
                session.OnPreviewHoverChanged(true);
                Assert.False(grace.IsRunning);
                Assert.Equal(0, grace.Handlers);
                session.OnPreviewHoverChanged(false);
                Assert.True(grace.IsRunning && grace.Starts == 2);
                Assert.Equal(1, grace.Handlers);
                grace.Fire();
                Assert.False(grace.IsRunning || session.IsPreviewOpen || closed.Single());
                Assert.Equal(0, grace.Handlers);
            }
            finally
            {
                session.Detach();
                Native.PointerAvailable = true;
                DispatcherQueue.LastCreated = null;
            }
        });

        Test("媒体卡观察器：探针直接进入只显示操作层，离开不残留，静止计时仍归会话", () =>
        {
            var host = new WinUiCoverHoverHost(new Grid(), supportsPreview: true, scrollGate: new HoverScrollGate());
            var session = host.Session;
            host.Watch.Enter();
            Assert.True(session.Hovered && !session.IsDwellPending);
            host.Watch.Leave();
            Assert.False(session.Hovered);
            Assert.True(session.Dwell.Observe(0, 0, 0) && session.Dwell.TryComplete(500));
            Assert.True(session.IsDwellReady);
            session.Detach();
        });

        foreach (var (index, (name, x, y, _)) in MediaButtons.Index())
        {
            Test($"媒体卡{name}：移入保留遮罩与按钮，重复进入一秒不弹，移回空白处重新等500ms", () =>
            {
                var (host, session, _, buttons) = MediaActions();
                session.OnPointerEntered(true);
                Assert.True(host.DwellRunning);
                host.Cursor = (x, y);
                session.OnPointerMoved(true, false);
                for (var i = 0; i < 10; i++)
                {
                    host.Clock += 100;
                    session.OnPointerEntered(true);
                    session.OnPointerMoved(true, false);
                    session.OnDwellTimerElapsed();
                }
                Assert.True(session.Hovered && host.LastVisualHovered);
                Assert.True(buttons.All(button => button.Visibility == Visibility.Visible));
                Assert.Equal(1, host.Visuals.Count);
                Assert.False(session.IsDwellPending || session.IsDwellReady || host.DwellRunning);
                Assert.Equal(0, host.RequestedOpenPreviews);
                host.Cursor = (20, 30);
                session.OnPointerMoved(true, false);
                CompleteFreshDwell(host, session);
            });

            Test($"媒体卡{name}：直接进入不计时，按钮或操作层收起、未加载不误拦", () =>
            {
                foreach (var state in new[] { "显示", "按钮收起", "操作层收起", "未加载" })
                {
                    var (host, session, layer, buttons) = MediaActions(state == "未加载");
                    if (state == "按钮收起") buttons[index].Visibility = Visibility.Collapsed;
                    if (state == "操作层收起") layer.Visibility = Visibility.Collapsed;
                    host.Cursor = (x, y);
                    session.OnPointerEntered(true);
                    Assert.True(host.LastVisualHovered);
                    if (state == "显示")
                    {
                        Assert.False(host.DwellRunning || session.IsDwellPending);
                        host.Clock = 1000;
                        session.OnPointerMoved(true, false);
                        Assert.Equal(0, host.RequestedOpenPreviews);
                    }
                    else CompleteFreshDwell(host, session);
                }
            });

            Test($"媒体卡{name}：500ms到点前移入且移动事件未送达，按物理坐标取消", () =>
            {
                var (host, session, _, _) = MediaActions();
                session.OnPointerEntered(true);
                host.Cursor = (x, y);
                host.Clock = 500;
                host.FireDwellTimer();
                Assert.False(host.DwellRunning || session.IsDwellReady);
                Assert.True(host.LastVisualHovered);
                Assert.Equal(0, host.RequestedOpenPreviews);
            });

            TestAsync($"媒体卡补读：移到{name}按钮，有无移动事件都不能打开", async () =>
            {
                foreach (var moved in new[] { true, false })
                {
                    var (host, session, _, _) = MediaActions();
                    var (reply, commit) = PendingDetails(host, session);
                    host.Cursor = (x, y);
                    if (moved) session.OnPointerMoved(true, false);
                    reply.SetResult();
                    Assert.False(await commit);
                    Assert.True(host.LastVisualHovered && !host.DwellRunning);
                    Assert.False(session.IsDwellReady);
                    host.Cursor = (20, 30);
                    session.OnPointerMoved(true, false);
                    CompleteFreshDwell(host, session);
                }
            });
        }

        foreach (var reason in new[] { "正常", "离开", "按压后松开", "点击动作", "滚动", "其他浮层", "资格改变", "换卡", "真离树", "删除离场" })
        {
            TestAsync($"媒体卡补读：{reason}后返回时重新核对打开条件", async () =>
            {
                var (host, session) = NewHoverSession();
                var (reply, commit) = PendingDetails(host, session);
                switch (reason)
                {
                    case "离开": host.Cursor = (500, 500); session.OnPointerExited(false); break;
                    case "按压后松开": session.OnPointerPressed(true); session.OnPointerReleased(); break;
                    case "点击动作": session.SuppressAndClosePreview(); break;
                    case "滚动": session.OnSurfaceScrolled(); break;
                    case "其他浮层": host.AnotherPopupOpen = true; break;
                    case "资格改变": host.PreviewAllowed = false; break;
                    case "换卡": session.ResetForCardChange(); break;
                    case "真离树": host.Live = false; session.Detach(); break;
                    case "删除离场": session.Detach(); session.OnPointerEntered(true); break;
                }
                reply.SetResult();
                Assert.Equal(reason == "正常", await commit);
                if (reason is "其他浮层" or "资格改变")
                {
                    host.AnotherPopupOpen = false;
                    host.PreviewAllowed = true;
                    session.OnPointerMoved(true, false);
                    CompleteFreshDwell(host, session);
                }
                if (reason == "删除离场")
                {
                    Assert.False(session.Hovered || host.DwellRunning || host.CloseGraceRunning);
                    session.Attach();
                    session.OnPointerEntered(true);
                    Assert.True(host.DwellRunning);
                }
            });
        }

        TestAsync("媒体卡补读：离开再回到同一张卡，旧响应不能借用新一轮就绪", async () =>
        {
            var (host, session) = NewHoverSession();
            var (first, oldCommit) = PendingDetails(host, session);
            host.Cursor = (500, 500);
            session.OnPointerExited(false);
            host.Cursor = (20, 30);
            var (second, newCommit) = PendingDetails(host, session);
            first.SetResult();
            Assert.False(await oldCommit);
            second.SetResult();
            Assert.True(await newCommit);
        });
    }

    // 人工控制资料响应顺序，故意让已取消的请求也返回，验证最终提交时会话仍能拒绝它。
    private static (TaskCompletionSource Reply, Task<bool> Commit) PendingDetails(MemoryCoverHoverHost host, CoverHoverSession session)
    {
        var previous = host.RequestedOpenPreviews;
        session.OnPointerEntered(true);
        host.Clock += 500;
        host.FireDwellTimer();
        Assert.Equal(previous + 1, host.RequestedOpenPreviews);
        var read = session.BeginPreviewRead();
        var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return (reply, CommitAsync());

        async Task<bool> CommitAsync()
        {
            await reply.Task;
            return session.TryCompletePreviewRead(read);
        }
    }

    private static readonly (string Name, int X, int Y, int Size)[] MediaButtons =
        [("播放", 80, 120, 48), ("已看", 65, 211, 32), ("收藏", 100, 211, 32), ("更多", 135, 211, 32)];

    private static (MemoryCoverHoverHost Host, CoverHoverSession Session, Grid Layer, Button[] Buttons) MediaActions(bool unloaded = false)
    {
        var host = new MemoryCoverHoverHost
        {
            RootBounds = (0, 0, 160, 280),
            CoverBounds = (0, 0, 160, 240),
            Cursor = (20, 30)
        };
        var layer = new Grid();
        var buttons = MediaButtons.Select(slot => At(slot.X, slot.Y, slot.Size)).ToArray();
        host.ActionHit = () =>
        {
            Native.PointerAvailable = true;
            Native.PointerPosition = new NativePoint { X = host.Cursor.X, Y = host.Cursor.Y };
            return WinUiCoverHoverHost.IsOverVisibleAction(unloaded ? null : layer, buttons);
        };
        return (host, host.CreateSession(), layer, buttons);

        static Button At(int x, int y, int size) => new()
        {
            Origin = new Windows.Foundation.Point(x - size / 2, y - size / 2),
            ActualWidth = size,
            ActualHeight = size
        };
    }
}
