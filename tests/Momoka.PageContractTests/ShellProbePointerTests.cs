using Momoka.Shell;
using Momoka.Shell.Interop;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests
{
    internal static class ShellProbePointerTests
    {
        internal static void Register()
        {
            Test("探针点击只在按下单独送达时补一次释放，补救后仍报告本次点击失败", () =>
            {
                foreach (var accepted in new[] { 0u, 1u, 2u, 3u, uint.MaxValue })
                {
                    var releases = 0;
                    var clicked = ShellProbePointer.CompleteClick(accepted, () => { releases++; return true; });
                    Assert.Equal(accepted == 2, clicked);
                    Assert.Equal(accepted == 1 ? 1 : 0, releases);
                }
            });
            Test("探针补释放被拒绝或抛错时保留失败，不重试", () =>
            {
                var releases = 0;
                Assert.Throws<InvalidOperationException>(() =>
                    ShellProbePointer.CompleteClick(1, () => { releases++; return false; }));
                Assert.Equal(1, releases);
                var failure = new IOException("模拟系统输入中断");
                var actual = Assert.Catch<IOException>(() =>
                    ShellProbePointer.CompleteClick(1, () => { releases++; throw failure; }));
                Assert.True(ReferenceEquals(failure, actual));
                Assert.Equal(2, releases);
            });
            var target = new NativePoint { X = 50, Y = 70 };
            Test("独立与普通探针归还指针都须精确回到起点，偏移、系统拒绝或用户接管后不再移动", () =>
            {
                foreach (var strict in new[] { false, true })
                    foreach (var phase in new[] { "exact", "x", "y", "refused", "takeover" })
                    {
                        Native.Reset();
                        var start = Native.Point;
                        var pointer = strict ? new ShellProbePointer(1, () => true) : new ShellProbePointer(1);
                        Assert.True(pointer.PinAfterFocus());
                        Assert.True(pointer.TryMove(target));
                        Native.Point.X++;
                        Assert.True(pointer.Pin(target, out _));
                        if (phase == "x") Native.RestoreOffset.X = 1;
                        if (phase == "y") Native.RestoreOffset.Y = -1;
                        if (phase == "refused") Native.RestoreAccepted = false;
                        if (phase == "takeover") Native.Point.X--;
                        if (phase is "x" or "y" or "refused")
                            Assert.Throws<InvalidOperationException>(pointer.Dispose);
                        else pointer.Dispose();
                        pointer.Dispose();
                        Assert.Equal(phase == "exact", pointer.Restored);
                        Assert.Equal(phase == "takeover" ? 0 : 1, Native.Restores);
                        Assert.Equal(1, Native.Moves);
                        if (phase == "exact")
                        {
                            Assert.Equal(start.X, Native.Point.X);
                            Assert.Equal(start.Y, Native.Point.Y);
                        }
                        else Assert.Equal(phase == "refused" ? "restore-refused" : "moved", pointer.Interruption);
                    }
            });
            Test("海报移到总数文字时拒绝弹窗和外窗，真实移出后旧海报不能再收滚轮或抢回指针", () =>
            {
                var away = new NativePoint { X = 51, Y = 20 };
                foreach (var phase in new[] { "closed", "popup", "foreign", "takeover" })
                {
                    Native.Reset();
                    var pointer = new ShellProbePointer(1, () => true);
                    Assert.True(pointer.PinAfterFocus());
                    Assert.True(pointer.TryMove(target));
                    Assert.True(pointer.Pin(target, out _, Native.Point));
                    Native.Neighbor = phase == "popup" ? 2 : phase == "foreign" ? 9 : 1;
                    var clear = phase is "closed" or "takeover";
                    Assert.Equal(clear, pointer.TryMove(away));
                    if (clear)
                    {
                        Assert.True(pointer.Pin(away, out _, Native.Point));
                        Assert.False(pointer.TryWheel(target, () => throw new InvalidOperationException("旧点不能收滚轮")));
                        if (phase == "takeover") Native.Point.X--;
                        Assert.Equal(phase == "closed", pointer.CheckPosition());
                    }
                    pointer.Dispose();
                    Assert.Equal(clear ? 2 : 1, Native.Moves);
                    Assert.Equal(phase == "takeover" ? 0 : 1, Native.Restores);
                    Assert.Equal(phase != "takeover", pointer.Restored);
                }
            });
            Test("海报墙只向已确认的实际点发送滚轮，错误目标和接管后不发送", () =>
            {
                Native.Reset();
                var pointer = new ShellProbePointer(1, () => true);
                var wheels = 0;
                bool Send() { wheels++; return true; }
                Assert.True(pointer.PinAfterFocus());
                Assert.False(pointer.TryWheel(target, Send));
                Assert.True(pointer.TryMove(target));
                Assert.False(pointer.TryWheel(target, Send));
                Native.Point.X++;
                Assert.True(pointer.Pin(target, out _, Native.Point));
                Assert.False(pointer.TryWheel(new(), Send));
                Assert.Equal(0, wheels);
                Assert.True(pointer.TryWheel(target, Send));
                Assert.Equal(1, wheels);
                Assert.False(pointer.TryWheel(target, () => { Native.Point.X--; return Send(); }));
                Native.Point.X++;
                Assert.False(pointer.TryWheel(target, Send));
                Assert.Equal(2, wheels);
                Assert.Equal("moved", pointer.Interruption);
                pointer.Dispose();
                Assert.Equal(0, Native.Restores);
            });
            Test("图标栏和海报墙首个落点已读到后的一像素位移不能按舍入放过", () =>
            {
                Native.Reset();
                var pointer = new ShellProbePointer(1, () => true);
                Assert.True(pointer.PinAfterFocus());
                Assert.True(pointer.TryMove(target));
                var observed = Native.Point;
                Native.Point.X++;
                Assert.False(pointer.Pin(target, out _, observed));
                Assert.Equal("moved", pointer.Interruption);
                Assert.False(pointer.TryWheel(target, () => throw new InvalidOperationException("禁止发轮")));
                pointer.Dispose();
                Assert.Equal(0, Native.Restores);
            });
            Test("独立指针行程从窗外原点到主窗，落点舍入一像素和换卡后只归还一次", () =>
            {
                Native.Reset();
                var pointer = new ShellProbePointer(1, () => true);
                Assert.False(pointer.TryMove(target));
                Native.Under = 9;
                Assert.True(pointer.PinAfterFocus());
                Assert.False(pointer.TryMove(target));
                Native.Under = 1;
                Assert.True(pointer.TryMove(target));
                Assert.False(pointer.TryMove(new()));
                Native.Point.X++;
                Assert.True(pointer.Pin(target, out var actual));
                Assert.Equal(51, actual.X);
                Assert.True(pointer.CheckPosition());
                var next = new NativePoint { X = 64, Y = 87 };
                Assert.True(pointer.TryMove(next));
                Assert.True(pointer.Pin(next, out _));
                pointer.Dispose();
                pointer.Dispose();
                Assert.True(pointer.Restored);
                Assert.Equal(2, Native.Moves);
                Assert.Equal(1, Native.Restores);
                Assert.Equal(-321, Native.Point.X);
                Assert.Equal(90, Native.Point.Y);
            });
            Test("独立指针拒绝不合规屏幕及舍入到外窗或自有弹窗的实际落点，停止后不抢回", () =>
            {
                Native.Reset();
                using var rejected = new ShellProbePointer(1, () => false);
                Assert.False(rejected.PinAfterFocus());
                Assert.False(rejected.TryMove(target));
                Assert.Equal(0, Native.Moves);
                foreach (var neighbor in new nint[] { 2, 9 })
                {
                    Native.Reset();
                    var pointer = new ShellProbePointer(1, () => true);
                    Assert.True(pointer.PinAfterFocus());
                    Assert.True(pointer.TryMove(target));
                    Native.Neighbor = neighbor;
                    Native.Point.X++;
                    Assert.False(pointer.Pin(target, out _));
                    Native.Neighbor = 1;
                    Assert.False(pointer.CheckPosition());
                    Assert.False(pointer.TryMove(target));
                    pointer.Dispose();
                    Assert.Equal("landing-window", pointer.Interruption);
                    Assert.False(pointer.Restored);
                    Assert.Equal(1, Native.Moves);
                    Assert.Equal(0, Native.Restores);
                }
            });
            Test("独立指针行程已确认目标后发现接管、失焦或换屏，即使恢复也拒绝继续和归还", () =>
            {
                var primary = true;
                foreach (var interrupt in new Action[] { () => primary = false, () => Native.Foreground = 9,
                    () => Native.Neighbor = 2, () => Native.Foreign = true, () => Native.Point.X--,
                    () => Native.ButtonDown = true, () => Native.Readable = false })
                {
                    Native.Reset();
                    var pointer = new ShellProbePointer(1, () => primary);
                    Assert.True(pointer.PinAfterFocus());
                    Assert.True(pointer.TryMove(target));
                    Native.Point.X++;
                    Assert.True(pointer.Pin(target, out var actual));
                    interrupt();
                    Assert.False(pointer.CheckPosition());
                    primary = true;
                    Native.Foreground = Native.Neighbor = 1;
                    Native.ButtonDown = Native.Foreign = false;
                    Native.Readable = true;
                    Native.Point = actual;
                    Assert.False(pointer.CheckPosition());
                    Assert.False(pointer.TryWheel(target, () => throw new InvalidOperationException("禁止发轮")));
                    Assert.False(pointer.TryMove(target));
                    pointer.Dispose();
                    Assert.False(pointer.Restored);
                    Assert.Equal(1, Native.Moves);
                    Assert.Equal(0, Native.Restores);
                }
            });
            Test("独立指针行程归还前换屏、失焦或实际点被遮挡时拒绝恢复；未确认投递也不得复位", () =>
            {
                foreach (var phase in new[] { "pending", "screen", "focus", "neighbor" })
                {
                    Native.Reset();
                    var primary = true;
                    var pointer = new ShellProbePointer(1, () => primary);
                    Assert.True(pointer.PinAfterFocus());
                    Assert.True(pointer.TryMove(target));
                    Native.Point.X++;
                    if (phase != "pending") Assert.True(pointer.Pin(target, out _));
                    if (phase == "screen") primary = false;
                    if (phase == "focus") Native.Foreground = 9;
                    if (phase == "neighbor") Native.Neighbor = 9;
                    pointer.Dispose();
                    Assert.False(pointer.Restored, phase);
                    Assert.Equal(0, Native.Restores, phase);
                }
            });
            Test("滚轮探针以实际落点为准，偏移一像素再返回也须停止输入且不归还指针", () =>
            {
                Native.Reset();
                var pointer = new ShellProbePointer(1);
                Assert.True(pointer.TryMove(target));
                Native.Point.X--;
                Assert.True(pointer.Pin(target, out var actual));
                Assert.Equal(49, actual.X);
                Assert.True(pointer.CheckPosition());
                Native.Point.X++;
                Assert.False(pointer.CheckPosition());
                Native.Point.X--;
                Assert.False(pointer.CheckPosition());
                Assert.False(pointer.TryMove(target));
                pointer.Dispose();
                Assert.Equal(0, Native.Restores);
            });
            Test("普通行程舍入后的实际点必须可用，邻窗、弹层或两次读数间接管均不再移动和归还", () =>
            {
                foreach (var stage in new[] { "main", "foreign", "popup", "allowed", "during", "after", "lost", "pressed", "covered" })
                {
                    Native.Reset();
                    var pointer = new ShellProbePointer(1);
                    var popup = stage == "allowed";
                    Assert.True(pointer.TryMove(target, ownedPopup: popup));
                    Native.Point.X++;
                    Native.Neighbor = stage is "popup" or "allowed" ? 2 : stage == "foreign" ? 9 : 1;
                    if (stage == "during") Native.DriftOnRead = 2;
                    var legal = stage is not ("foreign" or "popup" or "during");
                    Assert.Equal(legal, pointer.Holds(target, ownedPopup: popup), stage);
                    if (stage == "after") Native.Point.X--;
                    if (stage == "covered") Native.Neighbor = 9;
                    if (stage == "lost") Native.Foreground = 9;
                    if (stage == "pressed") Native.ButtonDown = true;
                    var success = stage is "main" or "allowed";
                    if (!success) Assert.False(pointer.TryMove(new()), stage);
                    pointer.Dispose();
                    pointer.Dispose();
                    Assert.Equal(success, pointer.Restored, stage);
                    Assert.Equal(success ? 1 : 0, Native.Restores, stage);
                    Assert.Equal(1, Native.Moves, stage);
                }
            });
            Test("普通行程同窗首次实测后偏移一个像素又回来也不可再认领，投递未确认不补发", () =>
            {
                foreach (var stage in new[] { "unread", "x", "y", "foreign", "popup" })
                {
                    Native.Reset();
                    var pointer = new ShellProbePointer(1);
                    Assert.True(pointer.TryMove(target));
                    if (stage != "unread")
                    {
                        Native.Point.X++;
                        Assert.True(pointer.Holds(target));
                        if (stage == "x") Native.Point.X--;
                        if (stage == "y") Native.Point.Y--;
                        if (stage == "foreign") Native.Neighbor = 9;
                        if (stage == "popup") Native.Neighbor = 2;
                        Assert.False(pointer.Pin(target, out _), stage);
                        Assert.Equal(stage is "foreign" or "popup" ? "landing-window" : "moved", pointer.Interruption, stage);
                        Native.Point = new() { X = 51, Y = 70 };
                        Native.Neighbor = 1;
                    }
                    Assert.False(pointer.TryMove(new()), stage);
                    pointer.Dispose();
                    Assert.Equal(1, Native.Moves);
                    Assert.Equal(0, Native.Restores);
                }
            });
            Test("停放只使用精确原点，未确认、用户移动及按住按钮都不得夺回指针", () =>
            {
                foreach (var stage in new[] { "start", "unconfirmed", "held", "moved", "exact" })
                {
                    Native.Reset();
                    var pointer = new ShellProbePointer(1);
                    Native.MoveOnSecondWindowRead = stage == "start";
                    Native.Drift = 1;
                    Assert.Equal(stage != "start", pointer.Park(Native.Point, target));
                    if (stage is not ("start" or "unconfirmed")) Assert.True(pointer.Holds(target));
                    if (stage == "held") Native.ButtonDown = true;
                    if (stage == "moved") Native.Point.X++;
                    pointer.Dispose();
                    Assert.Equal(stage == "start" ? 0 : 1, Native.Moves);
                    Assert.Equal(stage == "exact" ? 1 : 0, Native.Restores);
                }
            });
            Test("真实输入边界：仅在当前实际位置、同进程且同一根窗时移动，完成后只归还一次", () =>
            {
                Native.Reset();
                var pointer = new ShellProbePointer(1);
                Assert.True(pointer.Park(Native.Point, target));
                Assert.True(pointer.Holds(target));
                Assert.False(pointer.Park(target, new()));
                pointer.Dispose();
                pointer.Dispose();
                Assert.Equal(1, Native.Moves);
                Assert.Equal(1, Native.Restores);
                Assert.Equal(-321, Native.Point.X);
            });
            Test("真实输入边界：用户转动鼠标、按下、外窗切入、根窗换位和归属变更都不再移动或归还", () =>
            {
                foreach (var interrupt in new Action[] { () => Native.Point.X += 2, () => Native.ButtonDown = true,
                    () => Native.Foreground = 9, () => Native.Under = 9, () => Native.Foreign = true, () => Native.Readable = false })
                {
                    Native.Reset();
                    var pointer = new ShellProbePointer(1);
                    Assert.True(pointer.TryMove(target));
                    interrupt();
                    Assert.False(pointer.Holds(target));
                    Assert.False(pointer.TryMove(new()));
                    pointer.Dispose();
                    Assert.Equal(1, Native.Moves);
                    Assert.Equal(0, Native.Restores);
                }
            });
            Test("海报长按探针聚焦未移动指针时，最后一次窗口检查中用户接管一像素也停止", () =>
            {
                Native.Reset();
                using var pointer = new ShellProbePointer(1);
                Assert.True(pointer.PinAfterFocus());
                Native.MoveOnSecondWindowRead = true;
                Native.Drift = 1;
                Assert.True(pointer.Owns(target));
                Assert.True(pointer.CheckPosition());
                Assert.False(pointer.TryMove(target));
                Assert.False(pointer.PinAfterFocus());
                Assert.Equal(0, Native.Moves);
                Assert.Equal(0, Native.Restores);
            });
            Test("海报长按探针聚焦后仅在前台且无按键时锁定实际起点，移动仍须命中本窗", () =>
            {
                Native.Reset();
                using var pointer = new ShellProbePointer(1);
                Native.Foreground = 9;
                Assert.False(pointer.PinAfterFocus());
                Native.Foreground = 1;
                Native.ButtonDown = true;
                Assert.False(pointer.PinAfterFocus());
                Native.ButtonDown = false;
                Native.Readable = false;
                Assert.False(pointer.PinAfterFocus());
                Native.Readable = true;
                Assert.True(pointer.PinAfterFocus());
                Native.Under = 2;
                Assert.False(pointer.TryMove(target));
                Native.Under = 1;
                Assert.True(pointer.TryMove(target));
                Assert.True(pointer.Pin(target, out _));
                Assert.False(pointer.PinAfterFocus());
                Assert.Equal(1, Native.Moves);
            });
            Test("海报长按探针主动聚焦后核验落点，停止时不抢回用户已经移动的指针", () =>
            {
                Native.Reset();
                var pointer = new ShellProbePointer(1);
                Assert.True(pointer.TryApproachFocus(target));
                Native.Point.X++;
                Assert.True(pointer.PinAfterFocus());
                Native.Point.X--;
                Assert.False(pointer.TryMove(new()));
                pointer.Dispose();
                Assert.Equal(1, Native.Moves);
                Assert.Equal(0, Native.Restores);
            });
            Test("等待前台时区分窗口归属与焦点，实际落点被接管后即使归位也不再输入", () =>
            {
                foreach (var change in new Action[] { () => Native.Point.X++, () => Native.ButtonDown = true, () => Native.Readable = false })
                {
                    Native.Reset();
                    Native.Foreground = 9;
                    var pointer = new ShellProbePointer(1);
                    Assert.True(pointer.TryApproachFocus(target));
                    Assert.True(pointer.OwnsWindow(target));
                    Assert.False(pointer.Holds(target));
                    Assert.True(pointer.CanFocus(target));
                    var actual = Native.Point;
                    Assert.True(pointer.CheckPosition(actual));
                    change();
                    Assert.False(pointer.CheckPosition(actual));
                    Native.Foreground = 1;
                    Native.Readable = true;
                    Native.ButtonDown = false;
                    Native.Point = actual;
                    Assert.False(pointer.CheckPosition());
                    Assert.False(pointer.TryMove(new()));
                    pointer.Dispose();
                    Assert.Equal(1, Native.Moves);
                    Assert.Equal(0, Native.Restores);
                }
            });
            Test("允许聚焦落点舍入一像素时仍需命中主窗，外窗和自有弹层均禁止接管", () =>
            {
                foreach (var neighbor in new nint[] { 1, 2, 9 })
                {
                    Native.Reset();
                    Native.Foreground = 9;
                    var pointer = new ShellProbePointer(1);
                    Assert.True(pointer.TryApproachFocus(target));
                    Native.Point.X++;
                    Native.Neighbor = neighbor;
                    Assert.Equal(neighbor == 1, pointer.CanFocus(target));
                    Assert.Equal(neighbor == 1, pointer.CheckFocusPosition(target, Native.Point));
                    Native.Foreground = 1;
                    Native.Neighbor = 1;
                    Assert.Equal(neighbor == 1, pointer.CheckPosition());
                    pointer.Dispose();
                    Assert.Equal(1, Native.Moves);
                    Assert.Equal(neighbor == 1 ? 1 : 0, Native.Restores);
                }
            });
            Test("聚焦文字已确认实际落点后，短暂偏移一像素且在第二次读取前归位也必须停止", () =>
            {
                Native.Reset();
                var pointer = new ShellProbePointer(1);
                Assert.True(pointer.TryApproachFocus(target));
                var landed = Native.Point;
                Assert.True(pointer.CheckFocusPosition(target, landed));
                Native.DriftOnce = true;
                Assert.False(pointer.CheckFocusPosition(target, landed));
                Assert.False(pointer.CheckPosition());
                Assert.False(pointer.TryMove(new()));
                pointer.Dispose();
                Assert.Equal(1, Native.Moves);
                Assert.Equal(0, Native.Restores);
            });
            Test("首次聚焦到达后，确认、等待前台和交给海报移动时都不能重新采纳一像素偏移", () =>
            {
                foreach (var stage in new[] { "arrival", "activation", "handoff" })
                {
                    Native.Reset();
                    var pointer = new ShellProbePointer(1);
                    Assert.True(pointer.TryApproachFocus(target));
                    Assert.True(pointer.CanFocus(target));
                    Native.Point.X++;
                    Assert.False(stage switch
                    {
                        "arrival" => pointer.CheckFocusPosition(target, Native.Point),
                        "activation" => pointer.Holds(target),
                        _ => pointer.PinAfterFocus()
                    }, stage);
                    Native.Point.X--;
                    Assert.Equal("moved", pointer.Interruption);
                    Assert.False(pointer.CheckPosition());
                    Assert.False(pointer.TryMove(new()));
                    pointer.Dispose();
                    Assert.Equal(1, Native.Moves);
                    Assert.Equal(0, Native.Restores);
                }
            });
            Test("聚焦首次舍入后守住实际落点，正常交给海报再发送下一程不受旧坐标约束", () =>
            {
                Native.Reset();
                var pointer = new ShellProbePointer(1);
                Assert.True(pointer.TryApproachFocus(target));
                Native.Point.X++;
                Assert.True(pointer.CanFocus(target));
                Assert.True(pointer.CheckFocusPosition(target, Native.Point));
                Assert.True(pointer.Holds(target));
                Assert.True(pointer.PinAfterFocus());
                Assert.False(pointer.PinAfterFocus());
                var next = new NativePoint { X = 111, Y = 103 };
                Assert.True(pointer.TryMove(next));
                Assert.True(pointer.Holds(next));
                Assert.True(pointer.Pin(next, out _));
                pointer.Dispose();
                Assert.Equal(2, Native.Moves);
                Assert.Equal(1, Native.Restores);
            });
            Test("交给海报后真实落点固定，下一次发送前及归还前的短暂一像素偏移必须阻断", () =>
            {
                foreach (var step in new[] { "read", "send", "restore" })
                {
                    Native.Reset();
                    var pointer = new ShellProbePointer(1);
                    Assert.True(pointer.TryApproachFocus(target));
                    Assert.True(pointer.CanFocus(target));
                    Assert.True(pointer.PinAfterFocus());
                    Native.DriftOnRead = step == "send" ? 3 : 2;
                    if (step != "restore") Assert.False(pointer.TryMove(new()), step);
                    pointer.Dispose();
                    Assert.Equal(1, Native.Moves);
                    Assert.Equal(0, Native.Restores);
                    Assert.Equal("moved", pointer.Interruption);
                }
            });
            Test("已锁定的指针发送失败后不丢失落点，用户偏移一像素不得归还", () =>
            {
                Native.Reset();
                var pointer = new ShellProbePointer(1);
                Assert.True(pointer.TryMove(target));
                Assert.True(pointer.Pin(target, out _));
                Native.MoveAccepted = false;
                Assert.False(pointer.TryMove(new()));
                Native.Point.X++;
                pointer.Dispose();
                Assert.Equal(1, Native.Moves);
                Assert.Equal(0, Native.Restores);
                Assert.Equal("moved", pointer.Interruption);
            });
            Test("截图停放再次核验起点，归属检查中出现新坐标也不移动", () =>
            {
                Native.Reset();
                using var pointer = new ShellProbePointer(1);
                Native.MoveOnSecondWindowRead = true;
                Assert.False(pointer.Park(Native.Point, target));
                Assert.Equal(0, Native.Moves);
                Assert.Equal(0, Native.Restores);
            });
            Test("真实输入边界：停放不能跨窗，合法聚焦才可接手，移动失败不得伪造归还", () =>
            {
                Native.Reset();
                using var pointer = new ShellProbePointer(1);
                Native.Foreground = 9;
                Assert.False(pointer.Park(Native.Point, target));
                Native.Under = 9;
                Assert.False(pointer.TryApproachFocus(target));
                Native.Under = 1;
                Native.MoveAccepted = false;
                Assert.False(pointer.TryApproachFocus(target));
                Assert.False(pointer.CanFocus(target));
                Assert.Equal(0, Native.Restores);
                Native.MoveAccepted = true;
                Assert.True(pointer.TryApproachFocus(target));
                Assert.True(pointer.CanFocus(target));
                Assert.False(pointer.TryApproachFocus(target));
                Assert.False(pointer.Holds(target));
                Native.Foreground = 1;
                Assert.True(pointer.Holds(target));
                Native.Under = 2;
                Assert.False(pointer.Holds(target));
                Assert.True(pointer.Holds(target, ownedPopup: true));
                Native.Foreign = true;
                Assert.False(pointer.Holds(target, ownedPopup: true));
            });
        }
    }
}

namespace Momoka.Shell.Interop
{
    internal struct NativePoint
    {
        public int X;
        public int Y;
    }

    internal static class Native
    {
        internal const uint GaRoot = 2;
        internal static int Moves, Restores, Drift, DriftOnRead;
        internal static bool MoveOnSecondWindowRead, DriftOnce;
        private static int _windowReads;
        internal static NativePoint Point, RestoreOffset;
        internal static bool RestoreAccepted;
        internal static nint Foreground, Under, Neighbor;
        internal static bool ButtonDown, Foreign, Readable, MoveAccepted;
        internal static void Reset()
        {
            Point = new() { X = -321, Y = 90 };
            Foreground = Under = 1;
            Neighbor = 0;
            ButtonDown = Foreign = false;
            Readable = MoveAccepted = RestoreAccepted = true;
            RestoreOffset = default;
            MoveOnSecondWindowRead = DriftOnce = false;
            Drift = 12;
            _windowReads = Moves = Restores = DriftOnRead = 0;
        }
        internal static nint WindowFromPoint(NativePoint point)
        {
            if (++_windowReads == 2 && MoveOnSecondWindowRead) Point.X += Drift;
            return point.X == 51 && Neighbor != 0 ? Neighbor : Under;
        }
        internal static nint GetForegroundWindow() => Foreground;
        internal static nint GetAncestor(nint handle, uint mode) => handle == 2 && mode == 3 ? 1 : handle;
        internal static void GetWindowThreadProcessId(nint handle, out uint pid) => pid = Foreign ? 0 : (uint)Environment.ProcessId;
        internal static bool MouseButtonDown() => ButtonDown;
        internal static bool GetCursorPos(out NativePoint point)
        {
            point = Point;
            if (DriftOnce || DriftOnRead > 0 && --DriftOnRead == 0)
            {
                DriftOnce = false;
                point.X++;
            }
            return Readable;
        }
        internal static bool MovePointerTo(int x, int y)
        {
            if (!MoveAccepted) return false;
            Moves++;
            Point = new() { X = x, Y = y };
            return true;
        }
        internal static bool SetCursorPos(int x, int y)
        {
            Restores++;
            if (!RestoreAccepted) return false;
            Point = new() { X = x + RestoreOffset.X, Y = y + RestoreOffset.Y };
            return true;
        }
    }
}
