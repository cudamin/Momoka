using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Shell;

namespace Momoka.Tests
{
    internal static partial class Program
    {
        private static void RegisterVerificationReads()
        {
            foreach (var foreign in new[] { false, true })
                Test("R17-006-screen-colors-foreign-" + foreign, () =>
                {
                    Native.Reset();
                    Native.ForeignSides = foreign;
                    var reading = VerificationReadsFixture.SampleScreen(new(), 120, 100);
                    Equal(!foreign, reading.Rendered, "foreign side colors must not establish our rendering");
                    return Task.CompletedTask;
                });
            Test("R17-006-invalid-pixels", () =>
            {
                Native.Reset();
                Native.InvalidPixels = true;
                Ensure(!VerificationReadsFixture.SampleScreen(new(), 120, 100).Rendered, "invalid pixel is no rendering evidence");
                return Task.CompletedTask;
            });
        }

        private static void RegisterPlacementRead()
        {
            Test("R17-008-directed-same-size-different-placement", () =>
            {
                Native.Reset();
                var settings = new AppSettings();
                settings.Ui.WindowWidth = 1200;
                settings.Ui.WindowHeight = 700;
                settings.Ui.WindowLeft = 300;
                settings.Ui.WindowTop = 300;
                var window = new ProbeHostWindow { Placement = (new WindowBounds(40, 40, 1240, 740), false) };
                var reading = VerificationReadsFixture.ReportRememberedWindow(window, settings, new(Paths("placement")) { Screen = 1 });
                Ensure(reading.Ok, "identical saved dimensions do not prove saved placement was used: " + reading.Detail);
                window.UsedSavedPlacement = true;
                Ensure(!VerificationReadsFixture.ReportRememberedWindow(window, settings, new(Paths("placement")) { Screen = 1 }).Ok,
                    "actual forbidden saved-placement adoption is rejected");
                return Task.CompletedTask;
            });

            var primary = new WindowBounds(0, 0, 2560, 1440);
            var portrait = new WindowBounds(2560, -240, 3640, 1680);
            Test("paired-popup-rejects-neighbour-and-taskbar", () =>
            {
                var work = primary with { Top = 40 };
                Ensure(VerificationReadsFixture.WithinWorkArea(work, work), "exactly fits");
                Ensure(!VerificationReadsFixture.WithinWorkArea(work, work with { Right = 2561 }), "crosses into secondary");
                Ensure(!VerificationReadsFixture.WithinWorkArea(work, primary), "taskbar strip is outside the work area");
                Ensure(!VerificationReadsFixture.WithinWorkArea(work, work with { Bottom = work.Top }), "empty popup");
                return Task.CompletedTask;
            });
            Test("paired-seat-centres-within-work-area", () =>
            {
                Equal(new WindowBounds(570, 250, 1990, 1230),
                    VerificationReadsFixture.PairedSeat(primary with { Top = 40 }, [portrait], 1420, 980, secondary: false),
                    "primary respects the taskbar inset");
                Equal(new WindowBounds(2720, 270, 3480, 1170),
                    VerificationReadsFixture.PairedSeat(portrait, [primary], 760, 900, secondary: true),
                    "narrow secondary is centred after a resize");
                return Task.CompletedTask;
            });
            Test("paired-seat-keeps-wide-render-clear-of-other-displays", () =>
            {
                Equal(new WindowBounds(2560, 270, 3880, 1170),
                    VerificationReadsFixture.PairedSeat(portrait, [primary], 1320, 900, secondary: true),
                    "right portrait keeps the requested width beyond the right edge");
                var left = new WindowBounds(-1080, -240, 0, 1680);
                Equal(new WindowBounds(-1320, 270, 0, 1170),
                    VerificationReadsFixture.PairedSeat(left, [primary], 1320, 900, secondary: true),
                    "left portrait expands away from the primary");
                foreach (var top in new[] { -1920, 1440 })
                {
                    var stacked = new WindowBounds(740, top, 1820, top + 1920);
                    Equal(new WindowBounds(740, top, 2060, top + 1920),
                        VerificationReadsFixture.PairedSeat(stacked, [primary], 1320, 1920, secondary: true),
                        "touching the top or bottom edge does not obscure the primary");
                }
                return Task.CompletedTask;
            });
            Test("paired-seat-rejects-clipping-and-neighbour-overlap", () =>
            {
                Reject(primary, [portrait], 2561, 900, secondary: false);
                Reject(primary, [portrait], 1320, 1441, secondary: false);
                Reject(portrait, [primary], 1320, 1921, secondary: true);
                Reject(portrait, [primary], 0, 900, secondary: true);
                Reject(default, [primary], 760, 900, secondary: true);
                // The third display covers just one pixel of the right candidate. The left candidate hits the primary.
                Reject(portrait, [primary, new WindowBounds(3879, 1169, 4800, 2000)], 1320, 900, secondary: true);
                return Task.CompletedTask;

                static void Reject(WindowBounds work, IReadOnlyList<WindowBounds> others, int width, int height, bool secondary)
                {
                    var rejected = false;
                    try { VerificationReadsFixture.PairedSeat(work, others, width, height, secondary); }
                    catch (InvalidOperationException) { rejected = true; }
                    Ensure(rejected, $"unsafe {width}x{height} placement in {work} must be rejected");
                }
            });
        }
    }
}

namespace Momoka.Shell
{
    internal struct NativePoint { internal int X; internal int Y; }
    internal struct NativeRect { internal int Left; internal int Top; internal int Right; internal int Bottom; }
    internal static class Native
    {
        internal const uint GaRoot = 2;
        internal static bool ForeignSides { get; set; }
        internal static bool InvalidPixels { get; set; }
        internal static void Reset() { ForeignSides = false; InvalidPixels = false; }
        internal static bool ClientToScreen(IntPtr window, ref NativePoint point) => true;
        internal static IntPtr GetDC(IntPtr window) => new(1);
        internal static int ReleaseDC(IntPtr window, IntPtr dc) => 1;
        internal static uint GetPixel(IntPtr dc, int x, int y) => InvalidPixels ? uint.MaxValue : x == 24 ? 0xFFFFFFu : 0u;
        internal static IntPtr WindowFromPoint(NativePoint point) => ForeignSides && point.X == 24 ? new(3) : new(1);
        internal static IntPtr GetAncestor(IntPtr window, uint flags) => window;
        internal static int GetClassName(IntPtr window, char[] buffer, int length) { buffer[0] = 'W'; return 1; }
        internal static bool GetWindowRect(IntPtr window, out NativeRect rect)
        { rect = new() { Left = 40, Top = 40, Right = 1240, Bottom = 740 }; return true; }
    }

    internal static partial class VerificationReadsFixture
    {
        private static string ColorOf(string key) => "#FF000000";
    }
}
