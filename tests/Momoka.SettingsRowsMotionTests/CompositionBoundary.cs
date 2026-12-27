namespace Microsoft.UI.Xaml.Media
{
    public static class CompositionTarget
    {
        private static EventHandler<object>? _rendering;
        internal static bool RejectAdd { get; set; }
        internal static bool RejectRemove { get; set; }
        internal static bool ThrowAfterChange { get; set; }
        public static event EventHandler<object>? Rendering
        {
            add
            {
                if (RejectAdd && !ThrowAfterChange) throw new InvalidOperationException(DiagnosticMarker);
                _rendering += value;
                if (RejectAdd) throw new InvalidOperationException(DiagnosticMarker);
            }
            remove
            {
                if (RejectRemove && !ThrowAfterChange) throw new InvalidOperationException(DiagnosticMarker);
                _rendering -= value;
                if (RejectRemove) throw new InvalidOperationException(DiagnosticMarker);
            }
        }
        internal static void EndFault() => _rendering = null;
        internal static int Observers => _rendering?.GetInvocationList().Length ?? 0;
        internal static Action CapturePending()
        {
            var pending = _rendering;
            return () => pending?.Invoke(null, new());
        }
        internal static void RenderAt(long start, int milliseconds)
        {
            Momoka.Shell.Views.Stopwatch.RenderingAt = start + milliseconds * System.Diagnostics.Stopwatch.Frequency / 1000;
            try { _rendering?.Invoke(null, new()); }
            finally { Momoka.Shell.Views.Stopwatch.RenderingAt = null; }
        }
        internal static string DiagnosticMarker { get; } = $"anonymous-{Guid.NewGuid():N}";
        internal static void Reset()
        {
            if (Observers != 0) throw new InvalidOperationException("Rendering observers still held");
        }
    }
}

namespace Microsoft.UI.Xaml
{
    public readonly record struct CornerRadius(double TopLeft, double TopRight, double BottomRight, double BottomLeft)
    {
        public CornerRadius(double radius) : this(radius, radius, radius, radius) { }
    }
}

namespace Momoka.Shell.Views
{
    // 仅替换系统时钟读数。未注入绘制时间时所有 QPC 与生产时钟一致。
    internal static class Stopwatch
    {
        internal static long? RenderingAt { get; set; }
        internal static long GetTimestamp() => RenderingAt ?? System.Diagnostics.Stopwatch.GetTimestamp();
        internal static TimeSpan GetElapsedTime(long start, long end) => System.Diagnostics.Stopwatch.GetElapsedTime(start, end);
    }
}
