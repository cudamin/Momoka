// Tree and event boundaries only. The production FocusWatch makes every ownership decision.
namespace Microsoft.UI.Xaml
{
    public class DependencyObject
    {
        internal DependencyObject? TreeParent { get; set; }
    }

    public enum FocusState { Unfocused, Pointer, Keyboard, Programmatic }
    public delegate void RoutedEventHandler(object sender, RoutedEventArgs args);
}

namespace Microsoft.UI.Xaml.Controls
{
    public class Control : FrameworkElement
    {
        public FocusState FocusState { get; set; }
        public event RoutedEventHandler? GotFocus;
        public event RoutedEventHandler? LostFocus;
        internal int GotHandlers => GotFocus?.GetInvocationList().Length ?? 0;
        internal int LostHandlers => LostFocus?.GetInvocationList().Length ?? 0;
        internal void RaiseGotFocus() => GotFocus?.Invoke(this, new());
        internal void RaiseLostFocus() => LostFocus?.Invoke(this, new());
    }

    public class UserControl : Control;
    public sealed class Button : Primitives.ButtonBase;
    public sealed class ItemContainer : Control;
    public sealed class ItemsView : Control
    {
        public ScrollView? ScrollView { get; set; }
        public Action? LayoutAction { get; set; }
        public int LayoutCalls { get; private set; }
        public int BringCalls { get; private set; }
        public bool TryGetItemIndex(double x, double y, out int index) { index = 0; return Children.Count > 0; }
        public void UpdateLayout()
        {
            LayoutCalls++;
            LayoutAction?.Invoke();
        }
        public void StartBringItemIntoView(int index, BringIntoViewOptions options) => BringCalls++;
    }
    public enum ScrollingInteractionState { Idle, Inertia }
    public sealed class ScrollView : Control
    {
        public double VerticalOffset { get; set; }
        public double HorizontalOffset { get; set; }
        public double ExtentHeight { get; set; } = 1600;
        public double ViewportHeight { get; set; } = 600;
        public ScrollingInteractionState State { get; set; }
        public int ScrollCalls { get; private set; }
        public void ScrollTo(double x, double y, ScrollingScrollOptions options)
        {
            ScrollCalls++;
            HorizontalOffset = x;
            VerticalOffset = y;
        }
    }
}

namespace Microsoft.UI.Xaml.Controls.Primitives
{
    public class ButtonBase : Controls.Control;
}

namespace Microsoft.UI.Xaml.Media
{
    public static class VisualTreeHelper
    {
        public static DependencyObject? GetParent(DependencyObject node) => node.TreeParent;
        public static IReadOnlyList<Microsoft.UI.Xaml.Controls.Primitives.Popup> GetOpenPopupsForXamlRoot(object root) =>
            ((List<object>)root).Select(child => new Microsoft.UI.Xaml.Controls.Primitives.Popup { Child = child }).ToArray();
    }
}

namespace Momoka.Shell.Views
{
    public sealed partial class PosterCard : Microsoft.UI.Xaml.Controls.UserControl
    {
        public CardItem? Card { get; set; }
    }
    public sealed class EpisodeRow : Microsoft.UI.Xaml.Controls.UserControl
    {
        public CardItem? Card { get; set; }
    }
}
