// UI/clock boundaries only. HomeMotion, SurfaceMotion and GlyphPulse are compiled unchanged from production.
using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Windows.Foundation
{
    public delegate void TypedEventHandler<TSender, TArgs>(TSender sender, TArgs args);
    public readonly record struct Point(double X, double Y);
    public readonly record struct Size(double Width, double Height);
    public readonly record struct Rect(double X, double Y, double Width, double Height)
    {
        public double Left => X;
        public double Top => Y;
        public double Right => X + Width;
        public double Bottom => Y + Height;
    }
}

namespace Windows.System
{
    public enum VirtualKey { Home, End, PageUp, PageDown, Escape, Enter }
}

namespace Microsoft.UI.Xaml.Input
{
    public sealed class KeyRoutedEventArgs(Windows.System.VirtualKey key)
    {
        public Windows.System.VirtualKey Key { get; } = key;
        public bool Handled { get; set; }
    }
    public sealed class NoFocusCandidateFoundEventArgs(FocusNavigationDirection direction)
    {
        public FocusNavigationDirection Direction { get; } = direction;
        public bool Handled { get; set; }
    }
}

namespace Microsoft.UI.Dispatching
{
    public enum DispatcherQueuePriority { Low = -10, Normal = 0, High = 10 }

    public sealed class DispatcherQueueTimer
    {
        public bool IsRepeating { get; set; }
        public bool IsRunning { get; private set; }
        public bool Reject { get; set; }
        public TimeSpan Interval { get; set; }
        public event Action<DispatcherQueueTimer, object>? Tick;
        public void Start()
        {
            if (Reject) throw new InvalidOperationException("Timer rejected");
            IsRunning = true;
        }
        public void Stop() => IsRunning = false;
        public void Fire() => Tick?.Invoke(this, EventArgs.Empty);
        public int Handlers => Tick?.GetInvocationList().Length ?? 0;
        public Action Stale()
        {
            var saved = Tick;
            return () => saved?.Invoke(this, EventArgs.Empty);
        }
    }

    public sealed class DispatcherQueue
    {
        public bool RejectTimer { get; set; }
        public DispatcherQueueTimer? LastTimer { get; private set; }
        public DispatcherQueueTimer CreateTimer() => LastTimer = new DispatcherQueueTimer { Reject = RejectTimer };
        private readonly List<(DispatcherQueuePriority Priority, Action Callback)> _pending = [];
        public bool HasThreadAccess { get; set; } = true;
        public bool RejectEnqueue { get; set; }
        public int PendingCount => _pending.Count;
        public bool TryEnqueue(DispatcherQueuePriority priority, Action callback)
        {
            if (RejectEnqueue) return false;
            _pending.Add((priority, callback));
            return true;
        }
        public void DrainOne()
        {
            if (_pending.Count == 0) return;
            var next = _pending.OrderByDescending(item => item.Priority).First();
            _pending.Remove(next);
            var previous = HasThreadAccess;
            HasThreadAccess = true;
            try { next.Callback(); }
            finally { HasThreadAccess = previous; }
        }
        public void Drain()
        {
            for (var count = 0; _pending.Count > 0; count++)
            {
                if (count == 1000) throw new InvalidOperationException("Unbounded dispatcher work.");
                DrainOne();
            }
        }
    }
}

namespace Microsoft.UI.Xaml
{
    public delegate void DependencyPropertyChangedCallback(DependencyObject sender, DependencyProperty property);
    public delegate void RoutedEventHandler(object sender, RoutedEventArgs args);
    public delegate void SizeChangedEventHandler(object sender, SizeChangedEventArgs args);
    public sealed class RoutedEventArgs : EventArgs
    {
        public object? OriginalSource { get; set; }
    }
    public sealed class BringIntoViewOptions
    {
        public bool AnimationDesired { get; set; }
    }
    // 提示条倒计时边界：只记开停；Fire 模拟到点（停着的计时器不报到点）。
    public sealed class DispatcherTimer
    {
        public TimeSpan Interval { get; set; }
        public bool IsEnabled { get; private set; }
        public int Starts { get; private set; }
        public event EventHandler<object>? Tick;
        public void Start()
        {
            IsEnabled = true;
            Starts++;
        }
        public void Stop() => IsEnabled = false;
        public void Fire()
        {
            if (IsEnabled) Tick?.Invoke(this, new());
        }
    }
    public sealed class BringIntoViewRequestedEventArgs : EventArgs
    {
        public bool Handled { get; set; }
        public UIElement? TargetElement { get; set; }
    }
    public enum Visibility { Visible, Collapsed }
    public enum FocusState { Unfocused, Pointer, Keyboard, Programmatic }
    public enum FocusNavigationDirection { Next, Previous, Left, Right, Up, Down }
    public enum ElementTheme { Default, Light, Dark }
    public enum HorizontalAlignment { Left, Center, Right, Stretch }
    public enum VerticalAlignment { Top, Center, Bottom, Stretch }
    public enum FlowDirection { LeftToRight, RightToLeft }
    public sealed partial class XamlRoot;
    public readonly record struct Thickness(double Left, double Top, double Right, double Bottom)
    {
        public Thickness(double all) : this(all, all, all, all) { }
    }
    public sealed class SizeChangedEventArgs(Windows.Foundation.Size previous, Windows.Foundation.Size current) : EventArgs
    {
        public Windows.Foundation.Size PreviousSize { get; } = previous;
        public Windows.Foundation.Size NewSize { get; } = current;
    }
    public sealed record DependencyProperty(string Name, object? DefaultValue)
    {
        public static object UnsetValue { get; } = new();
        internal PropertyChangedCallback? Changed { get; init; }

        public static DependencyProperty RegisterAttached(string name, Type propertyType, Type ownerType, PropertyMetadata metadata) =>
            new(name, metadata.DefaultValue) { Changed = metadata.PropertyChangedCallback };

        public static DependencyProperty Register(string name, Type propertyType, Type ownerType, PropertyMetadata metadata) =>
            new(name, metadata.DefaultValue) { Changed = metadata.PropertyChangedCallback };
    }

    public delegate void PropertyChangedCallback(DependencyObject sender, DependencyPropertyChangedEventArgs args);

    public sealed class DependencyPropertyChangedEventArgs(object? oldValue, object? newValue) : EventArgs
    {
        public object? OldValue { get; } = oldValue;
        public object? NewValue { get; } = newValue;
    }

    public sealed class PropertyMetadata
    {
        public PropertyMetadata(object? defaultValue) => DefaultValue = defaultValue;

        public PropertyMetadata(object? defaultValue, PropertyChangedCallback? propertyChangedCallback)
        {
            DefaultValue = defaultValue;
            PropertyChangedCallback = propertyChangedCallback;
        }

        public object? DefaultValue { get; }
        public PropertyChangedCallback? PropertyChangedCallback { get; }
    }

    public class DependencyObject
    {
        private readonly Dictionary<DependencyProperty, object?> _locals = [];
        private readonly Dictionary<string, (object Owner, double Value)> _animated = [];
        private readonly Dictionary<long, (DependencyProperty Property, DependencyPropertyChangedCallback Callback)> _callbacks = [];
        private long _token;
        public int SetValueCalls { get; private set; }
        public Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; set; } = new();
        public DependencyObject? VisualParent { get; internal set; }
        public List<DependencyObject> VisualChildren { get; } = [];
        public int PropertySubscriptionCount => _callbacks.Count;
        public object ReadLocalValue(DependencyProperty property) => _locals.TryGetValue(property, out var value)
            ? value! : DependencyProperty.UnsetValue;
        public object? GetValue(DependencyProperty property)
        {
            if (_animated.TryGetValue(property.Name, out var animation)) return animation.Value;
            return _locals.TryGetValue(property, out var value) ? value : property.DefaultValue;
        }
        public void SetValue(DependencyProperty property, object? value)
        {
            SetValueCalls++;
            var before = GetValue(property);
            _locals[property] = value;
            Notify(property, before);
        }
        public void ClearValue(DependencyProperty property)
        {
            var before = GetValue(property);
            _locals.Remove(property);
            Notify(property, before);
        }
        private void Notify(DependencyProperty property, object? before)
        {
            if (Equals(before, GetValue(property))) return;
            property.Changed?.Invoke(this, new(before, GetValue(property)));
            foreach (var item in _callbacks.Values.ToArray())
                if (item.Property == property) item.Callback(this, property);
        }
        public long RegisterPropertyChangedCallback(DependencyProperty property, DependencyPropertyChangedCallback callback)
        {
            _callbacks.Add(++_token, (property, callback));
            return _token;
        }
        public void UnregisterPropertyChangedCallback(DependencyProperty property, long token)
        {
            if (!_callbacks.TryGetValue(token, out var item) || item.Property != property)
                throw new InvalidOperationException("Wrong property subscription ownership.");
            _callbacks.Remove(token);
        }
        internal void Animate(string property, object owner, double value) => _animated[property] = (owner, value);
        internal void ClearAnimation(string property, object owner)
        {
            if (_animated.TryGetValue(property, out var active) && ReferenceEquals(active.Owner, owner)) _animated.Remove(property);
        }
        public void AddVisualChild(DependencyObject child)
        {
            if (child.VisualParent is not null) throw new InvalidOperationException("Live controls must not be reparented.");
            VisualChildren.Add(child);
            child.VisualParent = this;
        }
        public void RemoveVisualChild(DependencyObject child)
        {
            if (!VisualChildren.Remove(child)) throw new InvalidOperationException("Not an owned visual child.");
            child.VisualParent = null;
        }
    }

    public class UIElement : DependencyObject
    {
        public static DependencyProperty OpacityProperty { get; } = new("Opacity", 1d);
        public static DependencyProperty RenderTransformProperty { get; } = new("RenderTransform", null);
        public static DependencyProperty VisibilityProperty { get; } = new("Visibility", Visibility.Visible);
        public double Opacity { get => (double)GetValue(OpacityProperty)!; set => SetValue(OpacityProperty, value); }
        public Transform? DefaultRenderTransform { get; set; }
        public Transform? RenderTransform { get => (Transform?)GetValue(RenderTransformProperty) ?? DefaultRenderTransform; set => SetValue(RenderTransformProperty, value); }
        public Visibility Visibility { get => (Visibility)GetValue(VisibilityProperty)!; set => SetValue(VisibilityProperty, value); }
        public XamlRoot? XamlRoot { get; set; } = new();
        public RectangleGeometry? Clip { get; set; }
        public bool IsHitTestVisible { get; set; } = true;
        public bool IsTabStop { get; set; } = true;
        public bool FocusAccepted { get; set; } = true;
        public Action? OnFocus { get; set; }
        public Action? OnStartBring { get; set; }
        public int BringRequests { get; private set; }
        public int FocusCalls { get; private set; }
        public FocusState FocusState { get; private set; }
        public bool Focus(FocusState state)
        {
            FocusCalls++;
            if (!FocusAccepted) return false;
            FocusState = state;
            OnFocus?.Invoke();
            return true;
        }
        public void StartBringIntoView(BringIntoViewOptions options)
        {
            BringRequests++;
            OnStartBring?.Invoke();
        }
    }

    public partial class FrameworkElement : UIElement
    {
        public static DependencyProperty HeightProperty { get; } = new("Height", double.NaN);
        private EventHandler<object>? _layoutUpdated;
        private RoutedEventHandler? _unloaded;
        private RoutedEventHandler? _loaded;
        private SizeChangedEventHandler? _sizeChanged;
        public event EventHandler<object>? LayoutUpdated { add => _layoutUpdated += value; remove => _layoutUpdated -= value; }
        public event RoutedEventHandler? Unloaded { add => _unloaded += value; remove => _unloaded -= value; }
        public event RoutedEventHandler? Loaded { add => _loaded += value; remove => _loaded -= value; }
        public event SizeChangedEventHandler? SizeChanged { add => _sizeChanged += value; remove => _sizeChanged -= value; }
        public int LayoutSubscriptionCount => _layoutUpdated?.GetInvocationList().Length ?? 0;
        public int UnloadedSubscriptionCount => _unloaded?.GetInvocationList().Length ?? 0;
        public int LoadedSubscriptionCount => _loaded?.GetInvocationList().Length ?? 0;
        public int SizeSubscriptionCount => _sizeChanged?.GetInvocationList().Length ?? 0;
        public bool IsLoaded { get; set; } = true;
        public double Width { get; set; } = double.NaN;
        public Thickness Margin { get; set; }
        public double Height { get => (double)GetValue(HeightProperty)!; set => SetValue(HeightProperty, value); }
        public double NaturalHeight { get; set; } = 50;
        public double ActualHeight => double.IsNaN(Height) ? NaturalHeight : Height;
        public double ActualWidth { get; set; } = 600;
        public double LayoutX { get; set; }
        public double LayoutY { get; set; }
        public object? DataContext { get; set; }
        public ElementTheme RequestedTheme { get; set; } = ElementTheme.Dark;
        public ElementTheme ActualTheme => RequestedTheme;
        public FlowDirection FlowDirection { get; set; }
        public Action? OnUpdateLayout { get; set; }
        public virtual void UpdateLayout()
        {
            OnUpdateLayout?.Invoke();
            RaiseLayout();
        }
        public void RaiseLayout() => _layoutUpdated?.Invoke(this, new());
        public void RaiseUnload() => _unloaded?.Invoke(this, new());
        public void RaiseLoaded() { IsLoaded = true; _loaded?.Invoke(this, new()); }
        public void Resize(double width, double naturalHeight)
        {
            var previous = new Windows.Foundation.Size(ActualWidth, ActualHeight);
            ActualWidth = width;
            NaturalHeight = naturalHeight;
            _sizeChanged?.Invoke(this, new(previous, new(ActualWidth, ActualHeight)));
        }
        private Windows.Foundation.Point Origin()
        {
            var x = LayoutX;
            var y = LayoutY + DriftY(RenderTransform);
            for (var parent = VisualParent; parent is not null; parent = parent.VisualParent)
                if (parent is FrameworkElement element)
                {
                    x += element.LayoutX;
                    y += element.LayoutY + DriftY(element.RenderTransform);
                }
            return new(x, y);
        }
        internal static double DriftY(Transform? transform) => transform switch
        {
            TranslateTransform drift => drift.Y,
            TransformGroup group => group.Children.Sum(DriftY),
            _ => 0
        };
        public GeneralTransform TransformToVisual(UIElement? relative)
        {
            var own = Origin();
            var other = relative is FrameworkElement element ? element.Origin() : new Windows.Foundation.Point();
            return new(own.X - other.X, own.Y - other.Y);
        }
    }

    public sealed class DataTemplate;
}

namespace Microsoft.UI.Xaml.Controls
{
    public sealed class ScrollingScrollCompletedEventArgs(int correlationId) : EventArgs
    {
        public int CorrelationId { get; } = correlationId;
    }
    public sealed class ScrollingBringingIntoViewEventArgs(int correlationId) : EventArgs
    {
        public int CorrelationId { get; } = correlationId;
        public BringIntoViewRequestedEventArgs RequestEventArgs { get; set; } = new();
    }
    public sealed class ItemsSourceView(int count)
    {
        public int Count { get; } = count;
    }
    public sealed class ItemsRepeaterElementPreparedEventArgs(UIElement element, int index) : EventArgs
    {
        public UIElement Element { get; } = element;
        public int Index { get; } = index;
    }
    public sealed class ItemsRepeaterElementClearingEventArgs(UIElement element) : EventArgs
    {
        public UIElement Element { get; } = element;
    }
    public sealed class ItemsRepeater : FrameworkElement
    {
        private readonly Dictionary<int, UIElement> _realized = [];
        public ItemsSourceView? ItemsSourceView { get; set; }
        public event Windows.Foundation.TypedEventHandler<ItemsRepeater, ItemsRepeaterElementPreparedEventArgs>? ElementPrepared;
        public event Windows.Foundation.TypedEventHandler<ItemsRepeater, ItemsRepeaterElementClearingEventArgs>? ElementClearing;
        public int TryGetCount { get; private set; }
        public int CreateCount { get; private set; }
        public bool ThrowOnCreate { get; set; }
        public Func<int, UIElement>? CreateElement { get; set; }
        public UIElement? TryGetElement(int index) { TryGetCount++; return _realized.GetValueOrDefault(index); }
        public UIElement GetOrCreateElement(int index)
        {
            CreateCount++;
            if (ThrowOnCreate) throw new InvalidOperationException("Injected realization failure.");
            var element = CreateElement?.Invoke(index) ?? new FrameworkElement();
            _realized.Add(index, element);
            AddVisualChild(element);
            return element;
        }
        public int GetElementIndex(UIElement element) => _realized.FirstOrDefault(pair => ReferenceEquals(pair.Value, element), new(-1, element)).Key;
        public void Prepare(int index, FrameworkElement element)
        {
            _realized.Add(index, element);
            AddVisualChild(element);
            ElementPrepared?.Invoke(this, new(element, index));
        }
        public void Clear(int index)
        {
            var element = _realized[index];
            ElementClearing?.Invoke(this, new(element));
            _realized.Remove(index);
            RemoveVisualChild(element);
        }
    }
    public class ItemsControl : FrameworkElement
    {
        private readonly Dictionary<object, FrameworkElement> _containers = new(ReferenceEqualityComparer.Instance);
        public object? ItemsSource { get; set; }
        public DataTemplate? ItemTemplate { get; set; }
        public DataTemplateSelector? ItemTemplateSelector { get; set; }
        public TransitionCollection? ItemContainerTransitions { get; set; }
        public FrameworkElement? ContainerFromItem(object row) => _containers.GetValueOrDefault(row);
        public FrameworkElement? ContainerFromIndex(int index) => ItemsSource is IEnumerable<Momoka.Shell.ViewModels.SettingRow> rows
            ? ContainerFromItem(rows.ElementAt(index)) : null;
        public void SetContainer(object row, FrameworkElement container)
        {
            _containers.Add(row, container);
            AddVisualChild(container);
        }
        public void RemoveContainer(object row)
        {
            if (_containers.Remove(row, out var container)) RemoveVisualChild(container);
        }
    }
    public class DataTemplateSelector;
    public sealed class StackPanel : FrameworkElement
    {
        public string Name { get; set; } = "";
        public object? FindName(string name) => VisualChildren.OfType<Canvas>()
            .SelectMany(layer => layer.VisualChildren.OfType<Border>()).FirstOrDefault(mark => mark.Name == name);
    }
    public sealed class Border : FrameworkElement
    {
        public string Name { get; set; } = "";
        public UIElement? Child { get; set; }
        public Thickness Padding { get; set; } = new(6);
    }
    public class Grid : FrameworkElement
    {
        public Grid() => Children = new(this);
        public ElementCollection Children { get; }
    }
    public sealed class ScrollView : FrameworkElement;
    public class ContentControl : Control
    {
        public object? Content { get; set; }
    }
    public sealed class Button : Primitives.ButtonBase
    {
        public Primitives.FlyoutBase? Flyout { get; set; }
    }
    public sealed class FontIcon : IconElement
    {
        public string Glyph { get; set; } = string.Empty;
    }
    // 歌词跟唱边界：只记 ChangeView 的落点与是否关动画；AcceptChangeView 模拟平台不接。
    public sealed class ScrollViewer : FrameworkElement
    {
        public double VerticalOffset { get; set; }
        public double ScrollableHeight { get; set; }
        public bool AcceptChangeView { get; set; } = true;
        public List<(double? Horizontal, double? Vertical, float? Zoom, bool DisableAnimation)> ChangeViewCalls { get; } = [];
        public bool ChangeView(double? horizontalOffset, double? verticalOffset, float? zoomFactor, bool disableAnimation)
        {
            ChangeViewCalls.Add((horizontalOffset, verticalOffset, zoomFactor, disableAnimation));
            return AcceptChangeView;
        }
    }

    public sealed class ContentPresenter : FrameworkElement
    {
        public object? Content { get; set; }
        public DataTemplate? ContentTemplate { get; set; }
        public DataTemplateSelector? ContentTemplateSelector { get; set; }
        public HorizontalAlignment HorizontalContentAlignment { get; set; }
        public VerticalAlignment VerticalContentAlignment { get; set; }
    }

    public sealed class Canvas : FrameworkElement
    {
        public Canvas() => Children = new(this);
        public ElementCollection Children { get; }
        public static void SetLeft(FrameworkElement element, double value) => element.LayoutX = value;
        public static void SetTop(FrameworkElement element, double value) => element.LayoutY = value;
        public override void UpdateLayout()
        {
            foreach (var child in Children.OfType<ContentPresenter>())
                if (child.VisualChildren.Count == 0)
                {
                    // One inert nested interactive endpoint checks recursive hit/tab/accessibility cleanup.
                    var root = new Grid();
                    root.AddVisualChild(new Grid());
                    child.AddVisualChild(root);
                }
            base.UpdateLayout();
        }
    }
    public sealed class ElementCollection(FrameworkElement owner) : Collection<UIElement>
    {
        protected override void InsertItem(int index, UIElement item)
        {
            owner.AddVisualChild(item);
            base.InsertItem(index, item);
        }
        protected override void RemoveItem(int index)
        {
            owner.RemoveVisualChild(this[index]);
            base.RemoveItem(index);
        }
        protected override void ClearItems()
        {
            foreach (var item in this) owner.RemoveVisualChild(item);
            base.ClearItems();
        }
    }
}

namespace Microsoft.UI.Xaml.Controls.Primitives
{
    public sealed class Popup : FrameworkElement
    {
        private UIElement? _child;
        public static List<Popup> Created { get; } = [];
        public Popup() => Created.Add(this);
        public UIElement? Child
        {
            get => _child;
            set
            {
                if (_child is not null) RemoveVisualChild(_child);
                _child = value;
                if (value is not null) AddVisualChild(value);
            }
        }
        public Exception? OpenFailure { get; set; }
        public bool IsOpen
        {
            get;
            set
            {
                field = value;
                if (value && OpenFailure is { } failure) throw failure;
            }
        }
        public double HorizontalOffset { get; set; }
        public double VerticalOffset { get; set; }
    }
}

namespace Microsoft.UI.Xaml.Media
{
    public sealed class RadialGradientBrush
    {
        public Windows.Foundation.Point Center { get; set; }
        public Windows.Foundation.Point GradientOrigin { get; set; }
    }

    public abstract class Transform : DependencyObject;
    public sealed class RotateTransform : Transform
    {
        private static readonly DependencyProperty AngleProperty = new("Angle", 0d);
        public double Angle { get => (double)GetValue(AngleProperty)!; set => SetValue(AngleProperty, value); }
    }
    public readonly record struct Matrix(bool IsIdentity);
    public sealed class MatrixTransform : Transform
    {
        public Matrix Matrix { get; set; } = new(true);
    }
    public sealed class TranslateTransform : Transform
    {
        public static DependencyProperty XProperty { get; } = new("X", 0d);
        public static DependencyProperty YProperty { get; } = new("Y", 0d);
        public double X { get => (double)GetValue(XProperty)!; set => SetValue(XProperty, value); }
        public double Y { get => (double)GetValue(YProperty)!; set => SetValue(YProperty, value); }
    }
    public sealed class ScaleTransform : Transform
    {
        public static DependencyProperty ScaleXProperty { get; } = new("ScaleX", 1d);
        public static DependencyProperty ScaleYProperty { get; } = new("ScaleY", 1d);
        public double ScaleX { get => (double)GetValue(ScaleXProperty)!; set => SetValue(ScaleXProperty, value); }
        public double ScaleY { get => (double)GetValue(ScaleYProperty)!; set => SetValue(ScaleYProperty, value); }
        public double CenterX { get; set; }
        public double CenterY { get; set; }
    }
    public sealed class TransformGroup : Transform
    {
        public List<Transform> Children { get; } = [];
    }
    public sealed class GeneralTransform(double x, double y)
    {
        public Windows.Foundation.Rect TransformBounds(Windows.Foundation.Rect bounds) => bounds with { X = bounds.X + x, Y = bounds.Y + y };
        public Windows.Foundation.Point TransformPoint(Windows.Foundation.Point point) => new(point.X + x, point.Y + y);
    }
    public sealed class RectangleGeometry
    {
        public Windows.Foundation.Rect Rect { get; set; }
    }
    public static class VisualTreeHelper
    {
        public static int GetChildrenCount(DependencyObject root) => root.VisualChildren.Count;
        public static DependencyObject GetChild(DependencyObject root, int index) => root.VisualChildren[index];
        public static DependencyObject? GetParent(DependencyObject root) => root.VisualParent;
    }
}

namespace Microsoft.UI.Xaml.Media.Animation
{
    public enum ClockState { Active, Filling, Stopped }

    public sealed partial class Storyboard
    {
        private static readonly List<Storyboard> Running = [];
        private static double _now;
        private double _started;
        public TimeSpan GetCurrentTime() => TimeSpan.FromMilliseconds(_now - _started);
        public ClockState State { get; set; } = ClockState.Active;
        public ClockState GetCurrentState() => State;
        public static bool ThrowOnSeek { get; set; }
        public void SeekAlignedToLastTick(TimeSpan position)
        {
            if (ThrowOnSeek) throw new InvalidOperationException("Injected Storyboard.Seek failure.");
            _started = _now - position.TotalMilliseconds;
            Step();
        }
        private EventHandler<object>? _completed;
        public static bool ThrowOnBegin { get; set; }
        public static bool DeferFirstTick { get; set; }
        public bool ThrowAfterBegin { get; set; }
        public Exception? StopFailure { get; set; }
        public static int Count => Running.Count;
        public static IReadOnlyList<Storyboard> Active => Running;
        public static List<Storyboard> Begun { get; } = [];
        public event EventHandler<object>? Completed { add => _completed += value; remove => _completed -= value; }
        public int CompletionSubscriptionCount => _completed?.GetInvocationList().Length ?? 0;
        public void Begin()
        {
            if (ThrowOnBegin) throw new InvalidOperationException("Injected Storyboard.Begin failure.");
            _started = _now;
            Running.Add(this);
            Begun.Add(this);
            if (!DeferFirstTick) Step();
            if (ThrowAfterBegin) throw new InvalidOperationException("Injected partial Storyboard.Begin failure.");
        }
        public void Stop()
        {
            foreach (var animation in Children) animation.Target?.ClearAnimation(animation.Property, this);
            Running.Remove(this);
            if (StopFailure is { } error) throw error;
        }
        public Action CapturePostedCompletion()
        {
            var posted = _completed;
            return () => posted?.Invoke(this, new());
        }
        private void Step()
        {
            var finished = true;
            foreach (var animation in Children)
            {
                var span = animation.Duration.TimeSpan.TotalMilliseconds * (animation.AutoReverse ? 2 : 1);
                var elapsed = _now - _started - animation.BeginTime!.Value.TotalMilliseconds;
                var progress = span <= 0 ? 1 : Math.Clamp(elapsed / span, 0, 1);
                if (progress < 1) finished = false;

                // AutoReverse 是「去一半、回一半」：0→1→0；反向那段按同一支缓动倒着算。
                var phase = !animation.AutoReverse ? progress
                    : progress <= 0.5 ? progress * 2 : (1 - progress) * 2;
                var eased = animation.EasingFunction switch
                {
                    null => phase,
                    { EasingMode: EasingMode.EaseIn } => phase * phase * phase,
                    _ => 1 - Math.Pow(1 - phase, 3),
                };
                var from = animation.From ?? 0;
                var to = animation.To ?? from;
                animation.Target?.Animate(animation.Property, this, from + (to - from) * eased);
            }
            if (finished) _completed?.Invoke(this, new());
        }
        public static void Advance(int milliseconds)
        {
            _now += milliseconds;
            foreach (var board in Running.ToArray()) board.Step();
        }
        public static void Reset()
        {
            foreach (var board in Running.ToArray()) board.Stop();
            Begun.Clear();
            _now = 0;
            ThrowOnBegin = ThrowOnSeek = DeferFirstTick = false;
            Microsoft.UI.Xaml.Controls.Primitives.Popup.Created.Clear();
        }
    }
    public sealed class AddDeleteThemeTransition;
    public sealed class RepositionThemeTransition;
    public sealed class TransitionCollection : List<object>;
}

namespace Microsoft.UI.Xaml.Automation.Peers
{
    public enum AccessibilityView { Raw, Control, Content }
}

namespace Microsoft.UI.Xaml.Automation
{
    public static class AutomationProperties
    {
        private static readonly Dictionary<DependencyObject, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView> Values = new(ReferenceEqualityComparer.Instance);
        public static void SetAccessibilityView(DependencyObject element, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView value) => Values[element] = value;
        public static Microsoft.UI.Xaml.Automation.Peers.AccessibilityView GetAccessibilityView(DependencyObject element) => Values.GetValueOrDefault(element, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Control);
    }
}

namespace Windows.UI.ViewManagement
{
    public sealed class UISettingsAnimationsEnabledChangedEventArgs : EventArgs;
    public sealed class UISettings
    {
        private static bool _animationsEnabled = true;
        private Windows.Foundation.TypedEventHandler<UISettings, UISettingsAnimationsEnabledChangedEventArgs>? _changed;
        public static List<UISettings> Created { get; } = [];
        public static bool ThrowOnAdd { get; set; }
        public static bool ThrowAfterAdd { get; set; }
        public static bool ThrowOnRemove { get; set; }
        public static bool ThrowAfterRemove { get; set; }
        public UISettings() => Created.Add(this);
        public bool AnimationsEnabled => _animationsEnabled;
        public int SubscriptionCount => _changed?.GetInvocationList().Length ?? 0;
        public event Windows.Foundation.TypedEventHandler<UISettings, UISettingsAnimationsEnabledChangedEventArgs>? AnimationsEnabledChanged
        {
            add
            {
                if (ThrowOnAdd) throw new InvalidOperationException("Injected event registration failure.");
                _changed += value;
                if (ThrowAfterAdd) throw new InvalidOperationException("Injected post-registration failure.");
            }
            remove
            {
                if (ThrowOnRemove) throw new InvalidOperationException("Injected event removal failure.");
                _changed -= value;
                if (ThrowAfterRemove) throw new InvalidOperationException("Injected post-removal failure.");
            }
        }
        public static void SetAnimationsEnabled(bool enabled)
        {
            if (_animationsEnabled == enabled) return;
            _animationsEnabled = enabled;
            foreach (var settings in Created.ToArray()) settings._changed?.Invoke(settings, new());
        }
        public Action CapturePostedEvent()
        {
            var posted = _changed;
            return () => posted?.Invoke(this, new());
        }
        public static void Reset()
        {
            if (Created.Any(settings => settings.SubscriptionCount != 0)) throw new InvalidOperationException("Leaked system animation preference subscription.");
            _animationsEnabled = true;
            ThrowOnAdd = ThrowAfterAdd = ThrowOnRemove = ThrowAfterRemove = false;
        }
        public static void EndFaultFixture()
        {
            // Only injected native-remove-before failure leaves the simulated registration unknown.
            // This releases fake event handles after asserting the exact leftover; no product state is repaired.
            foreach (var settings in Created) settings._changed = null;
            ThrowOnAdd = ThrowAfterAdd = ThrowOnRemove = ThrowAfterRemove = false;
        }
    }
}

namespace Momoka.Shell.ViewModels
{
    // Availability/data boundary: real observable delivery, no duplicated animation or generation logic.
    public abstract class SettingRow(string label)
    {
        public string Label { get; } = label;
    }
    public sealed class TestRow(string label) : SettingRow(label);
    public sealed class OtherTestRow(string label) : SettingRow(label);
    public sealed class SettingSection : INotifyPropertyChanged
    {
        private bool _isVisible = true;
        public ObservableCollection<SettingRow> Rows { get; } = [];
        public bool IsVisible
        {
            get => _isVisible;
            set
            {
                if (_isVisible == value) return;
                _isVisible = value;
                PropertyChanged?.Invoke(this, new(nameof(IsVisible)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        public int PropertySubscriptionCount => PropertyChanged?.GetInvocationList().Length ?? 0;
    }
}

namespace Momoka.Shell.Views
{
    public sealed class SettingsPage : FrameworkElement
    {
        internal const int PageTransitionDurationMs = 180;
        internal const double PageTransitionDistance = 12;
    }
}
