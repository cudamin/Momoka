// Visual-tree and event boundaries. FocusWatch and LibraryViewFocus own focus decisions.
namespace Microsoft.UI.Xaml
{
    public class DependencyObject
    {
        internal DependencyObject? TreeParent { get; set; }
    }

    public enum FocusState { Unfocused, Pointer, Keyboard, Programmatic }
    public delegate void RoutedEventHandler(object sender, RoutedEventArgs args);
}

namespace Microsoft.UI.Xaml.Input
{
    public sealed class GettingFocusEventArgs(DependencyObject target, FocusState state)
    {
        public DependencyObject NewFocusedElement => target;
        public FocusState FocusState => state;
        public bool Canceled { get; private set; }
        public bool TryCancel() => Canceled = true;
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public class Control : FrameworkElement
    {
        public FocusState FocusState { get; set; }
        public bool IsHitTestVisible { get; set; } = true;
        public event RoutedEventHandler? GotFocus;
        public event RoutedEventHandler? LostFocus;
        internal int GotHandlers => GotFocus?.GetInvocationList().Length ?? 0;
        internal int LostHandlers => LostFocus?.GetInvocationList().Length ?? 0;
        internal void RaiseGotFocus() => GotFocus?.Invoke(this, new());
        internal void RaiseLostFocus() => LostFocus?.Invoke(this, new());
        internal Action LateLostFocus()
        {
            var posted = LostFocus;
            return () => posted?.Invoke(this, new());
        }
    }

    public class UserControl : Control;
    public sealed class Button : Primitives.ButtonBase;
    public sealed class ItemContainer : Control
    {
        public object XamlRoot { get; } = new();
        public bool IsLoaded { get; set; } = true;
        public bool Focus(FocusState state)
        {
            FocusState = state;
            Input.FocusManager.Current = this;
            return true;
        }
    }
    public sealed class ItemsView : Control
    {
        public event Action<ItemsView, Input.GettingFocusEventArgs>? GettingFocus;
        internal int FocusHandlers => GettingFocus?.GetInvocationList().Length ?? 0;
        internal bool FocusCanceled(Control target, FocusState state)
        {
            var args = new Input.GettingFocusEventArgs(target, state);
            GettingFocus?.Invoke(this, args);
            return args.Canceled;
        }
        public object XamlRoot { get; } = new();
        public static object ScrollViewProperty { get; } = new();
        private readonly Dictionary<long, Action<DependencyObject, object>> _callbacks = [];
        private long _nextToken;
        public long RegisterPropertyChangedCallback(object property, Action<DependencyObject, object> callback)
        {
            if (property != ScrollViewProperty) throw new ArgumentException(nameof(property));
            _callbacks.Add(++_nextToken, callback);
            return _nextToken;
        }
        public void UnregisterPropertyChangedCallback(object property, long token)
        {
            if (property != ScrollViewProperty || !_callbacks.Remove(token)) throw new ArgumentException(nameof(token));
        }
        public int Listeners => _callbacks.Count;
        public ScrollView? ScrollView
        {
            get;
            set
            {
                field = value;
                foreach (var callback in _callbacks.Values.ToArray()) callback(this, ScrollViewProperty);
            }
        }
        public Action? LayoutAction { get; set; }
        public int LayoutCalls { get; private set; }
        public int BringCalls { get; private set; }
        public bool TryGetItemIndex(double x, double y, out int index) { index = 0; return Children.Count > 0; }
        public void UpdateLayout()
        {
            LayoutCalls++;
            LayoutAction?.Invoke();
        }
        public int LastBringIndex { get; private set; } = -1;
        public void StartBringItemIntoView(int index, BringIntoViewOptions options)
        {
            LastBringIndex = index;
            BringCalls++;
        }
    }
    public enum ScrollingInteractionState { Idle, Inertia, Interaction }
    public sealed class ScrollView : Control
    {
        public event Action<ScrollView, object>? ViewChanged;
        public void RaiseViewChanged() => ViewChanged?.Invoke(this, EventArgs.Empty);
        public double HorizontalAnchorRatio { get; set; } = double.NaN;
        public double VerticalOffset { get; set; }
        public double HorizontalOffset { get; set; }
        public double ScrollableHeight => Math.Max(ExtentHeight - ViewportHeight, 0);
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
