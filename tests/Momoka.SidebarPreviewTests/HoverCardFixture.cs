using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Momoka.Shell.Views
{
    internal static class HoverTestClock
    {
        internal static long Now;
    }

    /// <summary>Only the reveal bookkeeping of HoverWatch; the dwell and scroll gate are production code.</summary>
    internal sealed class HoverWatch
    {
        private readonly Action<bool> _reveal;

        internal HoverWatch(Action<bool> reveal) => _reveal = reveal;

        internal HoverWatch(FrameworkElement target, Action<bool> reveal) : this(reveal) { }

        internal bool Watching { get; private set; }

        internal void Enter()
        {
            if (Watching) return;
            Watching = true;
            _reveal(true);
        }

        internal void Leave()
        {
            Watching = false;
            _reveal(false);
        }
    }

    /// <summary>
    /// Fields and UI endpoints around the verbatim PosterCard pointer/hover methods extracted at build time.
    /// The extracted methods run production handler logic; Native cursor readings and dispatcher timer are inert.
    /// </summary>
    internal sealed partial class PosterCard : FrameworkElement
    {
        private readonly PosterHoverDwell _hoverDwell = new();
        private DispatcherQueueTimer? _hoverDwellTimer;
        private readonly HoverWatch _watch;
        private readonly PreviewScrollWatch _hoverScrollWatch;
        private bool _live = true;
        private bool _hovered;
        private bool _snapHoverOverlay;
        private bool _scrollMaskShown;
        private bool _pressed;
        private bool _previewOpen;

        internal int AnimateCalls { get; private set; }
        internal bool LastAnimateSnap { get; private set; }
        internal int PreviewOpens { get; private set; }
        internal bool HoverOverlay => _hovered;
        internal bool DwellPending => _hoverDwell.IsPending;
        internal bool DwellReady => _hoverDwell.IsReady;
        internal bool TimerRunning => _hoverDwellTimer?.IsRunning == true;
        internal DispatcherQueueTimer? Timer => _hoverDwellTimer;
        internal double TimerIntervalMs => _hoverDwellTimer?.Interval.TotalMilliseconds ?? 0;
        private FrameworkElement Root => this;
        internal FrameworkElement Art { get; } = new() { ActualWidth = 160, ActualHeight = 240 };

        /// <summary>操作层按需加载：未加载时为 null，加载后与生产 XAML 同名。</summary>
        internal Grid? Hover { get; set; }
        internal Button? PlayButton { get; set; }
        internal Button? WatchedButton { get; set; }
        internal Button? FavoriteButton { get; set; }
        internal Button? MoreButton { get; set; }

        /// <summary>模拟指针进入封面后操作层已加载：播放键在封面内的位置由用例指定。</summary>
        internal void ShowPlayButton(double left, double top, double size = 48)
        {
            Hover ??= new Grid { Visibility = Visibility.Visible };
            PlayButton = new Button
            {
                Visibility = Visibility.Visible,
                Origin = new Windows.Foundation.Point(left, top),
                ActualWidth = size,
                ActualHeight = size
            };
        }

        /// <summary>按生产 XAML 的名称放入操作层底部按钮（watched 已看／favorite 收藏／more 更多）。</summary>
        internal Button ShowActionButton(string slot, double left, double top, double size = 32)
        {
            Hover ??= new Grid { Visibility = Visibility.Visible };
            var button = new Button
            {
                Visibility = Visibility.Visible,
                Origin = new Windows.Foundation.Point(left, top),
                ActualWidth = size,
                ActualHeight = size
            };
            switch (slot)
            {
                case "watched": WatchedButton = button; break;
                case "favorite": FavoriteButton = button; break;
                case "more": MoreButton = button; break;
                default: throw new ArgumentOutOfRangeException(nameof(slot));
            }
            return button;
        }

        internal PosterCard()
        {
            _pressed = false;
            _previewOpen = false;
            _watch = new HoverWatch(up =>
            {
                var snap = _snapHoverOverlay || HoverScrollSensor.ScrollingRecently();
                _snapHoverOverlay = false;
                _hovered = up;
                if (!up)
                {
                    _scrollMaskShown = false;
                    CancelHoverDwell();
                }
                AnimateCard(snap);
            });
            _hoverScrollWatch = new PreviewScrollWatch(this, OnSurfaceScrolled);
        }

        internal void AttachTo(FrameworkElement ancestor)
        {
            TreeParent = ancestor;
            _hoverScrollWatch.Watch();
        }

        internal void TestEnter(PointerRoutedEventArgs args) => OnPointerEntered(this, args);
        internal void Move(PointerRoutedEventArgs args) => OnPointerMoved(this, args);
        internal void Scroll() => OnSurfaceScrolled();
        internal void FireTimer() => _hoverDwellTimer?.Fire();
        internal void WatchLeave() => _watch.Leave();

        private void AnimateCard(bool snapOverlay = false)
        {
            AnimateCalls++;
            LastAnimateSnap = snapOverlay;
        }
        private Task OpenPreviewAfterDetailsAsync()
        {
            PreviewOpens++;
            return Task.CompletedTask;
        }

        private void ClosePreview(bool immediately = false) { }
        private bool AnotherPopupOpen() => false;
    }
}
