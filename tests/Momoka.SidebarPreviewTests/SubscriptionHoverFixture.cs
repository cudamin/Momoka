using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Momoka.Shell.Views
{
    /// <summary>
    /// Fields and inert UI endpoints around the verbatim MoviePilotSubscriptionPoster hover/scroll methods
    /// extracted at build time. The dwell, scroll gate and animation decision run production code.
    /// </summary>
    internal sealed partial class MoviePilotSubscriptionPoster : FrameworkElement
    {
        private const double HoverShadeOpacity = 0.78;
        private readonly PosterHoverDwell _previewDwell = new();
        private DispatcherQueueTimer? _previewDwellTimer;
        private readonly HoverWatch _watch;
        private readonly PreviewScrollWatch _hoverScrollWatch;
        private readonly Border _subscriptionMore = new()
        {
            // 对应生产 XAML：封面右下角 32×32 的更多按钮；旧用例的封面内坐标不应落在按钮上。
            Origin = new Windows.Foundation.Point(61, 113),
            ActualWidth = 32,
            ActualHeight = 32
        };
        private readonly Border _hoverShade = new() { Opacity = 0 };
        private bool _live = true;
        private bool _hovered;
        private bool _snapHoverShade;
        private bool _pressed;
        private bool _previewOpen;

        internal int AnimateCalls { get; private set; }
        internal bool LastAnimateSnap { get; private set; }
        internal int PreviewOpens { get; private set; }
        internal int CloseCalls { get; private set; }
        internal int PointerEntries { get; private set; }
        internal bool Hovered => _hovered;
        internal bool DwellPending => _previewDwell.IsPending;
        internal bool TimerRunning => _previewDwellTimer?.IsRunning == true;
        internal DispatcherQueueTimer? Timer => _previewDwellTimer;
        internal double TimerIntervalMs => _previewDwellTimer?.Interval.TotalMilliseconds ?? 0;
        internal double ShadeOpacity => _hoverShade.Opacity;
        internal bool MoreVisible => _subscriptionMore.Visibility == Visibility.Visible;
        internal object? Card { get; set; } = new();
        private FrameworkElement Root => this;
        private Border SubscriptionMore => _subscriptionMore;
        private Border HoverShade => _hoverShade;

        internal MoviePilotSubscriptionPoster()
        {
            _watch = new HoverWatch(OnHoverRevealed);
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
        internal void FireTimer() => _previewDwellTimer?.Fire();
        internal void WatchLeave() => _watch.Leave();

        /// <summary>右下角更多按钮在封面内的位置与尺寸由用例指定。</summary>
        internal void PlaceMoreButton(double left, double top, double size = 32)
        {
            _subscriptionMore.Origin = new Windows.Foundation.Point(left, top);
            _subscriptionMore.ActualWidth = size;
            _subscriptionMore.ActualHeight = size;
        }

        internal void SetMoreVisible(bool visible) =>
            _subscriptionMore.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        private void Animate(bool snapOverlay = false)
        {
            AnimateCalls++;
            LastAnimateSnap = snapOverlay;
            HoverShade.Opacity = _hovered ? HoverShadeOpacity : 0;
        }

        private void ClosePreview(bool immediately = false)
        {
            CloseCalls++;
            _previewOpen = false;
        }

        private void SchedulePreviewClose() { }
        private void SuppressPreview() { }
        private bool AnotherPopupOpen() => false;
        private void OpenPreview()
        {
            PreviewOpens++;
            _previewOpen = true;
        }
    }
}
