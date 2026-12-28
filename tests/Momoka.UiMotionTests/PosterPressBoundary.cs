// 这里只给出 XAML、焦点、指针和装载边界。按下、松开、落定、回收由当前树的生产方法处理。
using Microsoft.UI.Xaml.Media;
using Momoka.Tests;

namespace Microsoft.UI.Xaml.Media
{
    public sealed class CompositeTransform : Transform
    {
        private static readonly DependencyProperty X = new("TranslateX", 0d);
        private static readonly DependencyProperty Y = new("TranslateY", 0d);
        private static readonly DependencyProperty Angle = new("Rotation", 0d);
        public double TranslateX { get => (double)GetValue(X)!; set => SetValue(X, value); }
        public double TranslateY { get => (double)GetValue(Y)!; set => SetValue(Y, value); }
        public double Rotation { get => (double)GetValue(Angle)!; set => SetValue(Angle, value); }
        public double ScaleX { get => (double)GetValue(ScaleTransform.ScaleXProperty)!; set => SetValue(ScaleTransform.ScaleXProperty, value); }
        public double ScaleY { get => (double)GetValue(ScaleTransform.ScaleYProperty)!; set => SetValue(ScaleTransform.ScaleYProperty, value); }
    }
}

namespace Momoka.Shell.Views
{
    internal sealed class PointerRoutedEventArgs
    {
        internal PointerRoutedEventArgs GetCurrentPoint(Grid root) => this;
        internal PointerRoutedEventArgs Properties => this;
        internal bool IsLeftButtonPressed => true;
    }

    internal abstract class PosterBoundary : UserControl
    {
        private readonly MemoryCoverHoverHost _host = new();
        protected readonly CoverHoverSession _hover;
        protected PosterBoundary() => _hover = _host.CreateSession();
        internal bool Attached => _hover.IsAttached;
        internal bool Suppressed => _hover.IsSuppressed;
        protected readonly Grid Root = new();
        protected bool _live = true, _hovered, _focused;
        internal readonly Border HoverShade = new() { Opacity = 0 };
        internal abstract CompositeTransform Scale { get; }
        internal bool Pressed => _hover.IsPressed;
        internal abstract void Press();
        internal abstract void Release();
        internal abstract void Show(bool hovered, bool snap);
        internal abstract void Rebind();
        internal void Unload()
        {
            IsLoaded = _live = _host.Live = false;
            XamlRoot = null;
            _hover.Detach();
            Rebind();
            RaiseUnload();
        }
        internal void Remount()
        {
            XamlRoot = new();
            _live = _host.Live = true;
            _hover.Attach();
            RaiseLoaded();
        }
    }

    internal sealed partial class PosterCard : PosterBoundary
    {
        private static class FocusManager { internal static object? GetFocusedElement(XamlRoot root) => null; }
        private static class NavigationTiming { internal static void Press(string name) { } }
        private bool _previewOpen => false;
        internal void WatchBackdrop(Action? cancel) => _cancelBackdrop = cancel;
        private Grid? Hover { get; set; }
        private readonly CompositeTransform CardMotion = new();
        private readonly ScaleTransform PlayMotion = new() { ScaleX = .92, ScaleY = .92 };
        private object FindName(string name) => Hover ??= new() { Opacity = 0 };
        private void Paint() { }
        private void SuppressHoverDwell() => _hover.SuppressAndClosePreview();
        internal override CompositeTransform Scale => CardMotion;
        internal override void Press() => OnPointerPressed(this, new());
        internal override void Release() => OnPointerReleased(this, new());
        internal override void Show(bool hovered, bool snap) { _hovered = hovered; ApplyCardMotion(snap); }
        internal override void Rebind() { _hover.ResetForCardChange(); ResetMotion(); }
    }

    internal sealed partial class MoviePilotSubscriptionPoster : PosterBoundary
    {
        private sealed class Style;
        private sealed class Application
        {
            internal static Application Current { get; } = new();
            internal Dictionary<string, object> Resources { get; } = new() { ["EgFrameStyle"] = new Style() };
        }
        private static class Art { internal static Style? Style { get; set; } }
        private readonly Button SubscriptionMore = new();
        private readonly CompositeTransform PressMotion = new();
        internal override CompositeTransform Scale => PressMotion;
        internal override void Press() => OnPressed(this, new());
        internal override void Release() => OnReleased(this, new());
        internal override void Show(bool hovered, bool snap) => OnHoverVisual(hovered, snap);
        internal override void Rebind() => ResetMotion();
    }
}
