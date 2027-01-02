using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

// These substitutes have no HWND, WinRT, application, timer thread, network or settings IO.
// Only the framework value/event boundary is fake; all fold rules and methods are production.
namespace Windows.UI
{
    public readonly record struct Color(byte A, byte R, byte G, byte B);
}

namespace Microsoft.UI
{
    public static class Colors
    {
        public static Windows.UI.Color Transparent => new(0, 255, 255, 255);
    }
}

namespace Windows.Foundation
{
    public readonly record struct Point(double X, double Y);
    public readonly record struct Size(double Width, double Height);
}

namespace Windows.System
{
    public enum VirtualKey { None, Tab, Up, Down, Left, Right, Home, End, PageUp, PageDown, Enter }
}

namespace Microsoft.UI.Xaml.Input
{
    public sealed class PointerRoutedEventArgs : EventArgs;
    public delegate void PointerEventHandler(object sender, PointerRoutedEventArgs args);
    public sealed class KeyRoutedEventArgs : EventArgs
    {
        public Windows.System.VirtualKey Key { get; set; }
    }
    public delegate void KeyEventHandler(object sender, KeyRoutedEventArgs args);
}

namespace Microsoft.UI.Dispatching
{
    public sealed class DispatcherQueue
    {
        private readonly Queue<Action> _pending = new();
        public bool AcceptEnqueue { get; set; } = true;
        public int PendingCount => _pending.Count;
        public List<DispatcherQueueTimer> Timers { get; } = [];
        public bool TryEnqueue(Action callback)
        {
            if (!AcceptEnqueue) return false;
            _pending.Enqueue(callback);
            return true;
        }
        public void Drain()
        {
            while (_pending.TryDequeue(out var callback)) callback();
        }
        public DispatcherQueueTimer CreateTimer()
        {
            var timer = new DispatcherQueueTimer();
            Timers.Add(timer);
            return timer;
        }
    }

    public sealed class DispatcherQueueTimer
    {
        public TimeSpan Interval { get; set; }
        public bool IsRepeating { get; set; }
        public bool IsRunning { get; private set; }
        public event Action<DispatcherQueueTimer, object>? Tick;
        internal int Handlers => Tick?.GetInvocationList().Length ?? 0;
        internal Action Capture()
        {
            var held = Tick;
            return () => held?.Invoke(this, EventArgs.Empty);
        }
        public void Start() => IsRunning = true;
        public void Stop() => IsRunning = false;
        public void Fire()
        {
            if (IsRunning) Tick?.Invoke(this, EventArgs.Empty);
        }
    }
}

namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public sealed class RoutedEventArgs : EventArgs;
    public sealed class SizeChangedEventArgs : EventArgs;
    public sealed class XamlRootChangedEventArgs : EventArgs;
    public sealed class XamlRoot
    {
        public Size Size { get; private set; } = new(1280, 900);
        public event Action<XamlRoot, XamlRootChangedEventArgs>? Changed;
        internal int ChangeSubscribers => Changed?.GetInvocationList().Length ?? 0;

        internal void Resize(double width, double height)
        {
            Size = new(width, height);
            Changed?.Invoke(this, new());
        }
    }
    public sealed class DependencyPropertyChangedEventArgs : EventArgs
    {
        public object? NewValue { get; set; }
        public object? OldValue { get; set; }
    }
    public enum FocusState { Programmatic }
    public readonly record struct Thickness(double Left, double Top, double Right, double Bottom)
    {
        public Thickness(double uniform) : this(uniform, uniform, uniform, uniform) { }
    }
    public readonly record struct CornerRadius(double Radius)
    {
        public double TopLeft => Radius;
        public double BottomRight => Radius;
    }
    public sealed class Application
    {
        public static Application Current { get; } = new();
        public Dictionary<string, object> Resources { get; } = new() { ["EgCardCornerRadius"] = new CornerRadius(16) };
    }
    public sealed class DataTemplate;
    public class DependencyObject
    {
        public List<DependencyObject> TestChildren { get; } = [];
        public DependencyObject? TestParent { get; set; }
    }
    public class UIElement : DependencyObject
    {
        public static object PointerWheelChangedEvent { get; } = new();
        public static object PointerPressedEvent { get; } = new();
        public static object KeyDownEvent { get; } = new();
        private readonly Dictionary<object, Delegate> _handlers = [];
        public int HandlerCount => _handlers.Count;
        public void AddHandler(object routedEvent, object handler, bool handledEventsToo) => _handlers[routedEvent] = (Delegate)handler;
        public void RemoveHandler(object routedEvent, object handler) => _handlers.Remove(routedEvent);
        public void Raise(object routedEvent, EventArgs args)
        {
            if (_handlers.TryGetValue(routedEvent, out var handler)) handler.DynamicInvoke(this, args);
        }
        public int Row { get; set; }
        public int Column { get; set; }
        public int RowSpan { get; set; } = 1;
        public int ColumnSpan { get; set; } = 1;
        public double Opacity { get; set; } = 1;
        private Visibility _visibility = Visibility.Visible;
        public int CollapseCount { get; private set; }
        public Visibility Visibility
        {
            get => _visibility;
            set
            {
                if (_visibility != value && value == Visibility.Collapsed) CollapseCount++;
                _visibility = value;
            }
        }
    }
    public class FrameworkElement : UIElement
    {
        public event EventHandler<RoutedEventArgs>? Loaded;
        public void RaiseLoaded() => Loaded?.Invoke(this, new RoutedEventArgs());
        public event EventHandler<SizeChangedEventArgs>? SizeChanged;
        public void RaiseSizeChanged() => SizeChanged?.Invoke(this, new SizeChangedEventArgs());
        public Thickness Margin { get; set; }
        public Thickness Padding { get; set; }
        public double MaxWidth { get; set; } = double.PositiveInfinity;
        public double ActualWidth { get; set; }
        public double ActualHeight { get; set; }
        public Transform? RenderTransform { get; set; } = new MatrixTransform();
        public double TestTop { get; set; }
        public bool TestUseLocalCoordinates { get; set; }
        public GeneralTransform TransformToVisual(UIElement? space) => new(TestTop, this, space);
        public Action? TestLayout { get; set; }
        public void UpdateLayout() => TestLayout?.Invoke();
    }
    public sealed class Border : FrameworkElement
    {
        public CornerRadius CornerRadius { get; set; }
    }
}

namespace Microsoft.UI.Xaml.Media
{
    public abstract class Transform : DependencyObject;
    public sealed class MatrixTransform : Transform;
    public sealed class TranslateTransform : Transform
    {
        public double X { get; set; }
        public double Y { get; set; }
    }
    public sealed class CompositeTransform : Transform
    {
        public double TranslateY { get; set; }
        public double ScaleY { get; set; } = 1;
        public double CenterY { get; set; }
    }
    public sealed class GeneralTransform(double top, DependencyObject element, UIElement? space)
    {
        public Point TransformPoint(Point point)
        {
            var y = point.Y + top;
            for (DependencyObject? node = element; node is not null && !ReferenceEquals(node, space); node = node.TestParent)
            {
                if (node is not FrameworkElement current) continue;
                if (!ReferenceEquals(node, element) && current.TestUseLocalCoordinates) y += current.TestTop;
                if (current.RenderTransform is TranslateTransform drift) y += drift.Y;
                else if (current.RenderTransform is CompositeTransform transform)
                    y = (y - transform.CenterY) * transform.ScaleY + transform.CenterY + transform.TranslateY;
            }
            return new Point(point.X, y);
        }
    }
    public static class VisualTreeHelper
    {
        public static int GetChildrenCount(DependencyObject node) => node.TestChildren.Count;
        public static DependencyObject GetChild(DependencyObject node, int index) => node.TestChildren[index];
        public static DependencyObject? GetParent(DependencyObject node) => node.TestParent;
    }
}

namespace Microsoft.UI.Xaml.Navigation
{
    public enum NavigationCacheMode { Disabled, Enabled }
}

namespace Microsoft.UI.Xaml.Controls
{
    public class DataTemplateSelector
    {
        protected virtual DataTemplate? SelectTemplateCore(object item) => null;
        protected virtual DataTemplate? SelectTemplateCore(object item, DependencyObject container) => null;
        public DataTemplate? SelectTemplate(object item) => SelectTemplateCore(item);
    }
    public sealed class Frame : FrameworkElement
    {
        public static object CacheSizeProperty { get; } = new();
        private readonly Dictionary<long, Action<DependencyObject, object>> _callbacks = [];
        private long _sequence;
        private int _size;
        public object? Content { get; set; }
        public int Watchers => _callbacks.Count;
        public void SetCacheSizeWithoutNotification(int size) => _size = size;
        public int CacheSize
        {
            get => _size;
            set
            {
                if (_size == value) return;
                _size = value;
                foreach (var callback in _callbacks.Values.ToArray()) callback(this, CacheSizeProperty);
            }
        }
        public long RegisterPropertyChangedCallback(object property, Action<DependencyObject, object> callback)
        {
            if (property != CacheSizeProperty) throw new ArgumentException(nameof(property));
            _callbacks.Add(++_sequence, callback);
            return _sequence;
        }
        public void UnregisterPropertyChangedCallback(object property, long token)
        {
            if (property != CacheSizeProperty || !_callbacks.Remove(token)) throw new ArgumentException(nameof(token));
        }
    }
    public sealed class Grid : FrameworkElement
    {
        public List<UIElement> Children { get; } = [];
        public static void SetRow(FrameworkElement child, int value) => child.Row = value;
        public static void SetColumn(FrameworkElement child, int value) => child.Column = value;
        public static void SetRowSpan(FrameworkElement child, int value) => child.RowSpan = value;
        public static void SetColumnSpan(FrameworkElement child, int value) => child.ColumnSpan = value;
    }
    public sealed class TextBlock : FrameworkElement
    {
        public string Text { get; set; } = "";
    }
    public class Page : FrameworkElement
    {
        public Frame? Frame { get; set; }
        public NavigationCacheMode NavigationCacheMode { get; set; } = NavigationCacheMode.Enabled;
        public XamlRoot? XamlRoot { get; set; } = new();
        public event EventHandler<RoutedEventArgs>? Unloaded;
        public void RaiseUnloaded() => Unloaded?.Invoke(this, new RoutedEventArgs());
        public Microsoft.UI.Dispatching.DispatcherQueue? DispatcherQueue { get; set; } = new();
    }
    public sealed class ContentControl : FrameworkElement
    {
        private object? _content;
        public int ClearCount { get; private set; }
        public object? Content
        {
            get => _content;
            set
            {
                if (_content is not null && value is null) ClearCount++;
                _content = value;
            }
        }
    }
    public sealed class StackLayout
    {
        public double Spacing { get; set; }
    }
    public sealed class ItemsRepeater : FrameworkElement
    {
        public object? ItemsSource { get; set; }
        public object? ItemTemplate { get; set; }
        public Dictionary<int, FrameworkElement> Elements { get; } = [];
        public object? Layout { get; set; } = new StackLayout();
        public object? TryGetElement(int index) => Elements.GetValueOrDefault(index);
        public object GetOrCreateElement(int index) => Elements.TryGetValue(index, out var element)
            ? element : throw new InvalidOperationException("Missing fake layout element " + index);
    }
    public sealed class ScrollView : FrameworkElement
    {
        public double VerticalOffset { get; set; }
        public double ScrollableHeight { get; set; } = 1000;
        public ScrollingInteractionState State { get; set; }
        public List<(int Correlation, double Offset)> Requests { get; } = [];
        public Action? BeforeScrollRequest { get; set; }
        public int ScrollTo(double horizontalOffset, double verticalOffset, ScrollingScrollOptions options)
        {
            BeforeScrollRequest?.Invoke();
            var correlation = Requests.Count + 1;
            Requests.Add((correlation, verticalOffset));
            return correlation;
        }
        public bool IsTabStop { get; set; }
        public bool FocusedSelf { get; private set; }
        public bool Focus(Microsoft.UI.Xaml.FocusState state) => FocusedSelf = IsTabStop;
    }
    public enum ScrollingInteractionState { Idle, Interaction }
    public enum ScrollingAnimationMode { Disabled }
    public sealed class ScrollingScrollOptions(ScrollingAnimationMode animationMode)
    {
        public ScrollingAnimationMode AnimationMode { get; } = animationMode;
    }
    public sealed class ScrollingScrollCompletedEventArgs
    {
        public int CorrelationId { get; set; }
    }
}

namespace Microsoft.UI.Xaml.Media.Animation
{
    public sealed partial class Storyboard
    {
        private EventHandler<object>? _completed;
        private readonly List<(DependencyObject Target, string Property, double Value)> _baseValues = [];
        public static List<Storyboard> Created { get; } = [];
        public static bool FailNextBegin { get; set; }
        public Storyboard() => Created.Add(this);
        public bool IsRunning { get; private set; }
        public bool ThrowOnBegin { get; set; }
        public int BeginCount { get; private set; }
        public int StopCount { get; private set; }
        public int HandlerCount => _completed?.GetInvocationList().Length ?? 0;
        public Action? OnStop { get; set; }
        public event EventHandler<object> Completed
        {
            add => _completed += value;
            remove => _completed -= value;
        }
        public void Begin()
        {
            BeginCount++;
            foreach (var animation in Children)
            {
                var target = animation.Target ?? throw new InvalidOperationException("Missing target");
                if (string.IsNullOrEmpty(animation.Property)) throw new InvalidOperationException("Missing property");
                var property = animation.Property;
                _baseValues.Add((target, property, Read(target, property)));
            }
            if (ThrowOnBegin || FailNextBegin)
            {
                FailNextBegin = false;
                throw new InvalidOperationException("Controlled Storyboard.Begin failure");
            }
            IsRunning = true;
        }
        public Action CaptureCompletion()
        {
            var callback = _completed;
            return () => callback?.Invoke(this, EventArgs.Empty);
        }
        public void Complete()
        {
            foreach (var animation in Children)
                Write(animation.Target!, animation.Property, animation.To!.Value);
            IsRunning = false;
            _completed?.Invoke(this, EventArgs.Empty);
        }
        public void Stop()
        {
            StopCount++;
            IsRunning = false;
            // Like WinUI Stop, release animation values to the local values captured by Begin.
            foreach (var value in _baseValues) Write(value.Target, value.Property, value.Value);
            _baseValues.Clear();
            var callback = OnStop;
            OnStop = null;
            callback?.Invoke();
        }
        private static double Read(DependencyObject target, string property) => (target, property) switch
        {
            (TranslateTransform drift, "X") => drift.X,
            (TranslateTransform drift, "Y") => drift.Y,
            (FrameworkElement element, "Opacity") => element.Opacity,
            _ => throw new InvalidOperationException("Unexpected animated boundary property")
        };
        private static void Write(DependencyObject target, string property, double value)
        {
            if (target is TranslateTransform shift && property == "X") shift.X = value;
            else if (target is TranslateTransform drift && property == "Y") drift.Y = value;
            else if (target is FrameworkElement element && property == "Opacity") element.Opacity = value;
            else throw new InvalidOperationException("Unexpected animated boundary property");
        }
    }
}
