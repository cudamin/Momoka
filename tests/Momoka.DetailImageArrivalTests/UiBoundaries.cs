// Value, event and animation-clock boundaries only; production ImageArrivalFade is compile-linked.
namespace Windows.Foundation
{
    public delegate void TypedEventHandler<TSender, TArgs>(TSender sender, TArgs args);
}

namespace Microsoft.UI.Dispatching
{
    public enum DispatcherQueuePriority { Low, Normal, High }
    public sealed class DispatcherQueue
    {
        public bool HasThreadAccess { get; set; } = true;
        public bool Reject { get; set; }
        private readonly Queue<Action> _pending = [];
        public bool TryEnqueue(DispatcherQueuePriority priority, Action action)
        {
            if (Reject) return false;
            _pending.Enqueue(action);
            return true;
        }
        public void Drain() { while (_pending.TryDequeue(out var action)) action(); }
    }
}

namespace Microsoft.UI.Xaml
{
    public delegate void RoutedEventHandler(object sender, RoutedEventArgs args);
    public delegate void ExceptionRoutedEventHandler(object sender, ExceptionRoutedEventArgs args);
    public delegate void DependencyPropertyChangedCallback(DependencyObject sender, DependencyProperty property);
    public class RoutedEventArgs : EventArgs;
    public sealed class ExceptionRoutedEventArgs : RoutedEventArgs;
    public sealed record DependencyPropertyChangedEventArgs(object NewValue);
    public sealed record PropertyMetadata(object DefaultValue, Action<DependencyObject, DependencyPropertyChangedEventArgs> Changed);
    public sealed record DependencyProperty(string Name, PropertyMetadata? Metadata = null)
    {
        public static DependencyProperty RegisterAttached(string name, Type type, Type owner, PropertyMetadata metadata) => new(name, metadata);
    }
    public sealed class XamlRoot
    {
        public UIElement Content { get; set; } = null!;
        public double RasterizationScale { get; set; } = 1;
        public bool IsHostVisible { get; private set; } = true;
        public int Subscriptions => Changed?.GetInvocationList().Length ?? 0;
        public event Action<XamlRoot, XamlRootChangedEventArgs>? Changed;

        public void SetHostVisible(bool visible)
        {
            IsHostVisible = visible;
            Changed?.Invoke(this, new());
        }
    }
    public sealed class XamlRootChangedEventArgs : EventArgs;
    public enum Visibility { Visible, Collapsed }
    public class UIElement : DependencyObject
    {
        public static DependencyProperty VisibilityProperty { get; } = new("Visibility");
        private Visibility _visibility;
        public Visibility Visibility { get => _visibility; set { _visibility = value; Changed(VisibilityProperty); } }
        public DependencyObject? Parent { get; set; }
    }
    public sealed record EffectiveViewportChangedEventArgs(Windows.Foundation.Rect EffectiveViewport);
    public sealed class SizeChangedEventArgs : EventArgs;
    public class DependencyObject
    {
        private readonly Dictionary<DependencyProperty, object> _values = [];
        public object? GetValue(DependencyProperty key) => _values.TryGetValue(key, out var value) ? value : key.Metadata?.DefaultValue;
        public void SetValue(DependencyProperty key, object value)
        {
            if (Equals(value, GetValue(key))) return;
            _values[key] = value;
            key.Metadata?.Changed(this, new(value));
        }
        private readonly Dictionary<long, (DependencyProperty Property, DependencyPropertyChangedCallback Callback)> _callbacks = [];
        private long _next;
        public Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; } = new();
        public int PropertySubscriptions => _callbacks.Count;
        public long RegisterPropertyChangedCallback(DependencyProperty property, DependencyPropertyChangedCallback callback)
        {
            var token = ++_next;
            _callbacks.Add(token, (property, callback));
            return token;
        }
        public void UnregisterPropertyChangedCallback(DependencyProperty property, long token) => _callbacks.Remove(token);
        protected void Changed(DependencyProperty property)
        {
            foreach (var (_, entry) in _callbacks.ToArray())
                if (entry.Property == property) entry.Callback(this, property);
        }
    }
    public class FrameworkElement : UIElement
    {
        public double ActualWidth { get; set; } = 100;
        public double ActualHeight { get; set; } = 100;
        public bool IsLoaded { get; private set; }
        public XamlRoot? XamlRoot { get; set; }
        public double Opacity { get; set; } = 1;
        public event RoutedEventHandler? Loaded;
        public event RoutedEventHandler? Unloaded;
        public event Action<FrameworkElement, EffectiveViewportChangedEventArgs>? EffectiveViewportChanged;
        public event Action<object, SizeChangedEventArgs>? SizeChanged;
        public int SizeSubscriptions => SizeChanged?.GetInvocationList().Length ?? 0;
        public void Resize(double width, double height)
        {
            ActualWidth = width;
            ActualHeight = height;
            SizeChanged?.Invoke(this, new());
        }
        public void SetViewport(Windows.Foundation.Rect viewport) => EffectiveViewportChanged?.Invoke(this, new(viewport));
        public void Load() { IsLoaded = true; XamlRoot ??= new() { Content = this }; Loaded?.Invoke(this, new()); }
        public void Unload(bool phantom = false) { IsLoaded = false; if (!phantom) XamlRoot = null; Unloaded?.Invoke(this, new()); }
    }
}

namespace Microsoft.UI.Xaml.Media
{
    public enum Stretch { None, Fill, Uniform, UniformToFill }
    public static class CompositionTarget
    {
        private static event EventHandler<object>? Handlers;
        internal static Action<string>? Registration { get; set; }
        public static event EventHandler<object>? Rendering
        {
            add
            {
                Registration?.Invoke("add-before");
                Handlers += value;
                Registration?.Invoke("add-after");
            }
            remove
            {
                Registration?.Invoke("remove-before");
                Handlers -= value;
                Registration?.Invoke("remove-after");
            }
        }
        internal static int Subscriptions => Handlers?.GetInvocationList().Length ?? 0;
        internal static void Tick() => Handlers?.Invoke(null, EventArgs.Empty);
        internal static Action CaptureTick()
        {
            var handlers = Handlers;
            return () => handlers?.Invoke(null, EventArgs.Empty);
        }
        // 故障用例抛出后只清理系统替身，防止泄漏的回调干扰后续普通播放用例。
        internal static void ResetAfterFailure() => Handlers = null;
    }
    public static class VisualTreeHelper
    {
        public static Microsoft.UI.Xaml.DependencyObject? GetParent(Microsoft.UI.Xaml.DependencyObject element) =>
            (element as Microsoft.UI.Xaml.UIElement)?.Parent;
    }
    public class ImageSource : Microsoft.UI.Xaml.DependencyObject;
    public sealed class AcrylicBrush { public bool AlwaysUseFallback { get; set; } }
    public sealed class ImageBrush : Microsoft.UI.Xaml.DependencyObject
    {
        public static Microsoft.UI.Xaml.DependencyProperty ImageSourceProperty { get; } = new("ImageSource");
        private ImageSource? _source;
        public ImageSource? ImageSource { get => _source; set { _source = value; Changed(ImageSourceProperty); } }
        public double Opacity { get; set; } = 1;
        public event Microsoft.UI.Xaml.ExceptionRoutedEventHandler? ImageFailed;
        public void Fail() => ImageFailed?.Invoke(this, new());
    }
}

namespace Microsoft.UI.Xaml.Media.Imaging
{
    public class BitmapSource : Microsoft.UI.Xaml.Media.ImageSource
    {
        public int PixelWidth { get; set; } = 600;
        public int PixelHeight { get; set; } = 400;
    }
    public sealed class BitmapImage : BitmapSource
    {
        public bool IsAnimatedBitmap { get; set; }
        public int DecodePixelWidth { get; set; } = 100;
    }
    public sealed class WriteableBitmap(int width, int height) : BitmapSource
    {
        public int NativeWidth => width;
        public int NativeHeight => height;
        public Microsoft.UI.Xaml.FixturePixelBuffer PixelBuffer { get; } = new(width * height * 4);
        public List<byte> PaintedPixels { get; } = [];
        public void Invalidate() => PaintedPixels.Add(PixelBuffer.Bytes[0]);
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public sealed class Frame : Microsoft.UI.Xaml.FrameworkElement;

    public sealed class ScrollViewerViewChangedEventArgs : EventArgs;
    public sealed class ScrollViewer : FrameworkElement
    {
        private readonly ScrollViewerViewChangedEventArgs _args = new();
        public double HorizontalOffset { get; private set; }
        public double VerticalOffset { get; private set; }
        public event EventHandler<ScrollViewerViewChangedEventArgs>? ViewChanged;
        public int Subscriptions => ViewChanged?.GetInvocationList().Length ?? 0;
        public void Change(double horizontal, double vertical)
        {
            HorizontalOffset = horizontal;
            VerticalOffset = vertical;
            ViewChanged?.Invoke(this, _args);
        }
    }

    public sealed class ScrollView : FrameworkElement
    {
        public double HorizontalOffset { get; private set; }
        public double VerticalOffset { get; private set; }
        public event Windows.Foundation.TypedEventHandler<ScrollView, object>? ViewChanged;
        public int Subscriptions => ViewChanged?.GetInvocationList().Length ?? 0;
        public void Change(double horizontal, double vertical)
        {
            HorizontalOffset = horizontal;
            VerticalOffset = vertical;
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // 封面转场表面（2026-11-19 起详情页用它包住转场图片）：这一套只编译关联封面抢排，
    // 圆角表面本身是纯占位，生产控件由页面那一侧覆盖。
    public sealed class Button : Microsoft.UI.Xaml.FrameworkElement { public object? Background { get; set; } }
    public sealed class Border : Microsoft.UI.Xaml.FrameworkElement
    {
        public object? Background { get; init; }
        public List<double> Values { get; } = [];
        public Exception? WriteFailure { get; set; }
        public new double Opacity
        {
            get => base.Opacity;
            set
            {
                if (WriteFailure is { } failure) throw failure;
                Values.Add(base.Opacity = value);
            }
        }
    }
    public sealed class Grid : Microsoft.UI.Xaml.FrameworkElement { public object? Background { get; init; } }

    public sealed class Image : Microsoft.UI.Xaml.FrameworkElement
    {
        public Microsoft.UI.Xaml.Media.Stretch Stretch { get; set; } = Microsoft.UI.Xaml.Media.Stretch.UniformToFill;
        public static Microsoft.UI.Xaml.DependencyProperty SourceProperty { get; } = new("Source");
        private Microsoft.UI.Xaml.Media.ImageSource? _source;
        public Microsoft.UI.Xaml.Media.ImageSource? Source { get => _source; set { _source = value; Changed(SourceProperty); } }
        public event Microsoft.UI.Xaml.ExceptionRoutedEventHandler? ImageFailed;
        public void Fail() => ImageFailed?.Invoke(this, new());
    }
}

namespace Microsoft.UI.Xaml.Media.Animation
{
    public sealed partial class Storyboard
    {
        public static List<Storyboard> Created { get; } = [];
        public static bool ThrowOnBegin { get; set; }
        public event EventHandler<object>? Completed;
        public bool Running { get; private set; }
        public int CompletionSubscriptions => Completed?.GetInvocationList().Length ?? 0;
        public Storyboard() => Created.Add(this);
        public void Begin() { if (ThrowOnBegin) throw new InvalidOperationException("inert start failure"); Running = true; }
        public void Stop() => Running = false;
        public void Finish() => Completed?.Invoke(this, EventArgs.Empty);
    }
}

namespace Windows.UI.ViewManagement
{
    public sealed class UISettingsAnimationsEnabledChangedEventArgs : EventArgs;
    public sealed class UISettings
    {
        public static List<UISettings> Created { get; } = [];
        public static bool Enabled { get; set; } = true;
        public bool AnimationsEnabled => Enabled;
        public static bool RejectSubscriptions { get; set; }
        private event Windows.Foundation.TypedEventHandler<UISettings, UISettingsAnimationsEnabledChangedEventArgs>? Changed;
        public event Windows.Foundation.TypedEventHandler<UISettings, UISettingsAnimationsEnabledChangedEventArgs>? AnimationsEnabledChanged
        {
            add
            {
                Changed += value;
                if (RejectSubscriptions) throw new InvalidOperationException("系统拒绝观察动画设置");
            }
            remove => Changed -= value;
        }
        public int Subscriptions => Changed?.GetInvocationList().Length ?? 0;
        public UISettings() => Created.Add(this);
        public void Change(bool enabled) { Enabled = enabled; Changed?.Invoke(this, new()); }
    }
}

namespace Momoka.Shell.Views
{
    internal static class Environment
    {
        internal static long TickCount64 { get; set; }
    }
    internal static class VisibilityReveal
    {
        internal static object? CurrentBoard(Microsoft.UI.Xaml.FrameworkElement element) => null;
    }
    internal static class HomeMotion
    {
        internal static Microsoft.UI.Xaml.FrameworkElement? Entering { get; set; }
        internal static object? CurrentBoard(Microsoft.UI.Xaml.FrameworkElement element) => ReferenceEquals(element, Entering) ? element : null;
        internal static bool AnimationsEnabled => PreferenceEnabled && Windows.UI.ViewManagement.UISettings.Enabled;
        internal static bool PreferenceEnabled { get; set; } = true;
        internal const int ShortFadeMilliseconds = 100;
        internal static bool IsReduced { get; private set; }
        internal static bool DecorativeAnimationsEnabled => AnimationsEnabled && !IsReduced;
        internal static bool GpuPreferenceEnabled { get; private set; }
        internal static bool HardwareAccelerationRequested { get; private set; }
        internal static event Action? AccelerationChanged;
        internal static int AccelerationSubscriptions => AccelerationChanged?.GetInvocationList().Length ?? 0;
        internal static void SetAcceleration(bool value)
        {
            if (HardwareAccelerationRequested == value) return;
            HardwareAccelerationRequested = value;
            AccelerationChanged?.Invoke();
        }
        internal static void SetMotion(bool reduced, bool gpu)
        {
            var changedLevel = IsReduced != reduced;
            IsReduced = reduced;
            GpuPreferenceEnabled = gpu;
            if (changedLevel) LevelChanged?.Invoke();
            PreferenceChanged?.Invoke();
        }
        internal static event Action? LevelChanged;
        internal static event Action? PreferenceChanged;
        internal static int Subscriptions => (LevelChanged?.GetInvocationList().Length ?? 0)
            + (PreferenceChanged?.GetInvocationList().Length ?? 0);
        internal static void Change(bool enabled)
        {
            PreferenceEnabled = enabled;
            LevelChanged?.Invoke();
            PreferenceChanged?.Invoke();
        }
    }
    internal static class BrowsePresentation
    {
        internal static Task Gate { get; set; } = Task.CompletedTask;
        internal static Task WaitForImagesAsync() => Gate;
    }
}
