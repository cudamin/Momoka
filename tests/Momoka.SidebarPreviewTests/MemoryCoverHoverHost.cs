using Momoka.Shell.Views;

namespace Momoka.Tests
{
    /// <summary>
    /// ICoverHoverHost 的内存 adapter：可控单调时钟、物理光标坐标与根/封面/操作按钮矩形、
    /// 浮层与资格开关、可单步触发的静止计时器与预览宽限计时器，并记录会话发出的视觉与预览输出。
    /// CoverHoverSession 直接编译生产源码，经此 adapter 驱动完整状态机。
    /// </summary>
    internal sealed class MemoryCoverHoverHost : ICoverHoverHost
    {
        internal (int X, int Y, int Width, int Height)? RootBounds { get; set; } = (0, 0, 100, 150);
        internal (int X, int Y, int Width, int Height)? CoverBounds { get; set; } = (0, 0, 100, 100);
        internal (int X, int Y, int Width, int Height)? ActionButtonBounds { get; set; }

        internal Func<bool>? ActionHit { get; set; }
        internal long Clock { get; set; }
        internal bool CursorAvailable { get; set; } = true;
        internal (int X, int Y) Cursor { get; set; }
        internal bool Live { get; set; } = true;
        internal bool PreviewAllowed { get; set; } = true;
        internal bool AnotherPopupOpen { get; set; }

        internal int DwellStarts { get; private set; }
        internal long DwellDelayMs { get; private set; }
        internal bool DwellRunning { get; private set; }
        internal int CloseGraceStarts { get; private set; }
        internal long CloseGraceDelayMs { get; private set; }
        internal bool CloseGraceRunning { get; private set; }
        internal int WatchEnters { get; private set; }
        internal int WatchLeaves { get; private set; }
        internal int ScrollWatches { get; private set; }
        internal int ScrollStops { get; private set; }
        internal List<(bool Hovered, bool Snap)> Visuals { get; } = [];
        internal int RequestedOpenPreviews { get; private set; }
        internal List<bool> RequestedClosePreviews { get; } = [];

        internal CoverHoverSession? Session { get; private set; }
        internal HoverScrollGate Gate { get; }

        internal MemoryCoverHoverHost(HoverScrollGate? gate = null) => Gate = gate ?? new HoverScrollGate();

        internal CoverHoverSession CreateSession(bool supportsPreview = true)
        {
            Session = new CoverHoverSession(this, supportsPreview, Gate);
            return Session;
        }

        internal bool LastVisualHovered => Visuals.Count > 0 && Visuals[^1].Hovered;
        internal bool LastVisualSnap => Visuals.Count > 0 && Visuals[^1].Snap;
        internal bool LastCloseImmediate => RequestedClosePreviews.Count > 0 && RequestedClosePreviews[^1];

        internal void FireDwellTimer()
        {
            if (!DwellRunning) return;
            DwellRunning = false;
            Session!.OnDwellTimerElapsed();
        }

        internal void FireCloseGraceTimer()
        {
            if (!CloseGraceRunning) return;
            CloseGraceRunning = false;
            Session!.OnCloseGraceTimerElapsed();
        }

        public long Now => Clock;

        public bool IsLive => Live;

        public bool CanOpenPreview => PreviewAllowed;

        public bool IsAnotherPopupOpen => AnotherPopupOpen;

        public bool TryReadCursor(out (int X, int Y) position)
        {
            position = Cursor;
            return CursorAvailable;
        }

        public bool TryReadOverRoot(out (int X, int Y) position)
        {
            position = Cursor;
            return CursorAvailable && Contains(RootBounds, Cursor);
        }

        public bool TryReadOverCover(out (int X, int Y) position)
        {
            position = Cursor;
            return CursorAvailable && Contains(CoverBounds, Cursor);
        }

        public bool IsPointerOverActionButton() =>
            CursorAvailable && (ActionHit?.Invoke() ?? Contains(ActionButtonBounds, Cursor));

        public void StartDwellTimer(long delayMs)
        {
            DwellStarts++;
            DwellDelayMs = delayMs;
            DwellRunning = true;
        }

        public void StopDwellTimer() => DwellRunning = false;

        public void StartCloseGraceTimer(long delayMs)
        {
            CloseGraceStarts++;
            CloseGraceDelayMs = delayMs;
            CloseGraceRunning = true;
        }

        public void StopCloseGraceTimer() => CloseGraceRunning = false;

        public void EnterWatch() => WatchEnters++;

        public void LeaveWatch() => WatchLeaves++;

        public void WatchScroll() => ScrollWatches++;

        public void StopScroll() => ScrollStops++;

        public void ApplyHoverVisual(bool hovered, bool snapOverlay) => Visuals.Add((hovered, snapOverlay));

        public void RequestOpenPreview() => RequestedOpenPreviews++;

        public void RequestClosePreview(bool immediately) => RequestedClosePreviews.Add(immediately);

        private static bool Contains((int X, int Y, int Width, int Height)? bounds, (int X, int Y) point) =>
            bounds is { } area
            && point.X >= area.X && point.Y >= area.Y
            && point.X < area.X + area.Width && point.Y < area.Y + area.Height;
    }
}
