using Momoka.Shell;
using Momoka.Shell.Interop;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests
{
    internal static class ShellProbePointerTests
    {
        internal static void Register()
        {
            var target = new NativePoint { X = 50, Y = 70 };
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
        internal static int Moves, Restores;
        internal static bool MoveOnSecondWindowRead;
        private static int _windowReads;
        internal static NativePoint Point;
        internal static nint Foreground, Under;
        internal static bool ButtonDown, Foreign, Readable, MoveAccepted;
        internal static void Reset()
        {
            Point = new() { X = -321, Y = 90 };
            Foreground = Under = 1;
            ButtonDown = Foreign = false;
            Readable = MoveAccepted = true;
            MoveOnSecondWindowRead = false;
            _windowReads = Moves = Restores = 0;
        }
        internal static nint WindowFromPoint(NativePoint point)
        {
            if (++_windowReads == 2 && MoveOnSecondWindowRead) Point.X += 12;
            return Under;
        }
        internal static nint GetForegroundWindow() => Foreground;
        internal static nint GetAncestor(nint handle, uint mode) => handle == 2 && mode == 3 ? 1 : handle;
        internal static void GetWindowThreadProcessId(nint handle, out uint pid) => pid = Foreign ? 0 : (uint)Environment.ProcessId;
        internal static bool MouseButtonDown() => ButtonDown;
        internal static bool GetCursorPos(out NativePoint point) { point = Point; return Readable; }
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
            Point = new() { X = x, Y = y };
            return true;
        }
    }
}
