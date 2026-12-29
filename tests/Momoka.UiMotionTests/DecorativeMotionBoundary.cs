// WinUI、XAML 生成代码和合成器的外部边界。生产控件自己决定何时建动画、停止及释放订阅。
global using Microsoft.UI.Xaml;
global using Microsoft.UI.Xaml.Controls;
global using Microsoft.UI.Xaml.Hosting;
using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Composition;
using Windows.Foundation;
using Windows.UI;

namespace Microsoft.UI.Xaml
{
    public sealed class EffectiveViewportChangedEventArgs(Rect viewport) : EventArgs
    {
        public Rect EffectiveViewport { get; } = viewport;
    }
    public sealed class XamlRootChangedEventArgs : EventArgs;
    public sealed partial class XamlRoot
    {
        public bool IsHostVisible { get; private set; } = true;
        public Size Size { get; set; } = new(1280, 800);
        public event TypedEventHandler<XamlRoot, XamlRootChangedEventArgs>? Changed;
        public int Listeners => Changed?.GetInvocationList().Length ?? 0;
        public void Show(bool value)
        {
            IsHostVisible = value;
            Changed?.Invoke(this, new());
        }
    }
    public partial class FrameworkElement
    {
        public event TypedEventHandler<FrameworkElement, EffectiveViewportChangedEventArgs>? EffectiveViewportChanged;
        public void MoveViewport(Rect viewport) => EffectiveViewportChanged?.Invoke(this, new(viewport));
        private TypedEventHandler<FrameworkElement, object>? _themeChanged;
        public Exception? UnsubscribeFailure { get; set; }
        public event TypedEventHandler<FrameworkElement, object>? ActualThemeChanged
        {
            add => _themeChanged += value;
            remove
            {
                _themeChanged -= value;
                if (UnsubscribeFailure is { } error) throw error;
            }
        }
        public int ThemeListeners => _themeChanged?.GetInvocationList().Length ?? 0;
        public void SwitchTheme(ElementTheme theme)
        {
            RequestedTheme = theme;
            _themeChanged?.Invoke(this, new());
        }
    }
    public sealed class PropertyPath(string name) { public string Path { get; } = name; }
}

namespace Microsoft.UI.Xaml.Controls
{
    public class UserControl : FrameworkElement
    {
        public readonly record struct Radius(double TopLeft);
        public Radius CornerRadius { get; set; } = new(9);
    }
    public class IconElement : FrameworkElement
    {
        public Vector3 CenterPoint { get; set; }
        public Vector3 Scale { get; set; } = Vector3.One;
        public object? Foreground { get; set; }
        public Point RenderTransformOrigin { get; set; }
    }
}

namespace Microsoft.UI.Xaml.Media.Animation
{
    public sealed class SineEase : EasingFunctionBase;
    public sealed class RepeatBehavior { public static RepeatBehavior Forever { get; } = new(); }
    public sealed partial class DoubleAnimation { public RepeatBehavior? RepeatBehavior { get; set; } }
}

namespace Microsoft.UI.Xaml.Media
{
    public static class CompositionTarget
    {
        public static bool ThrowAfterAdd { get; set; }
        public static bool ThrowOnRemove { get; set; }
        private static event EventHandler<object>? Frames;
        public static event EventHandler<object> Rendering
        {
            add
            {
                Frames += value;
                if (ThrowAfterAdd) throw new InvalidOperationException("Injected partial subscription");
            }
            remove
            {
                if (ThrowOnRemove) throw new InvalidOperationException("Injected unsubscribe failure");
                Frames -= value;
            }
        }
        public static int Listeners => Frames?.GetInvocationList().Length ?? 0;
        public static void Render() => Frames?.Invoke(null, new());
        public static Action CapturePostedFrame()
        {
            var posted = Frames;
            return () => posted?.Invoke(null, new());
        }
    }
    public sealed class LineSegment { public Point Point { get; set; } }
    public sealed class PathFigure
    {
        public bool IsClosed { get; set; }
        public bool IsFilled { get; set; }
        public Point StartPoint { get; set; }
        public List<LineSegment> Segments { get; } = [];
    }
    public sealed class PathGeometry { public List<PathFigure> Figures { get; } = []; }
}

namespace Microsoft.UI.Xaml.Data
{
    public enum BindingMode { OneWay }
    public sealed class Binding
    {
        public object? Source { get; set; }
        public PropertyPath? Path { get; set; }
        public BindingMode Mode { get; set; }
    }
}

namespace Microsoft.UI.Xaml.Shapes
{
    public class Path : FrameworkElement
    {
        public static DependencyProperty FillProperty { get; } = new("Fill", null);
        public Media.PathGeometry? Data { get; set; }
        public void SetBinding(DependencyProperty property, Data.Binding binding) => SetValue(property, binding);
    }
}

namespace Windows.UI
{
    public readonly record struct Color(byte A, byte R, byte G, byte B)
    {
        public static Color FromArgb(byte a, byte r, byte g, byte b) => new(a, r, g, b);
    }
}
namespace Microsoft.UI
{
    public static class Colors { public static Color Transparent => default; }
}

namespace Microsoft.UI.Composition
{
    public class CompositionObject : IDisposable
    {
        public bool Disposed { get; private set; }
        public Exception? DisposeFailure { get; set; }
        public void Dispose()
        {
            Disposed = true;
            if (DisposeFailure is { } error) throw error;
        }
    }
    public enum AnimationIterationBehavior { Count, Forever }
    public sealed class ScalarKeyFrameAnimation : CompositionObject
    {
        public TimeSpan Duration { get; set; }
        public AnimationIterationBehavior IterationBehavior { get; set; }
        public Dictionary<float, float> Stops { get; } = [];
        public void InsertKeyFrame(float time, float value, CompositionObject easing) => Stops[time] = value;
    }
    public sealed class CompositionColorGradientStop(Color color)
    {
        public Exception? ChangeFailure { get; set; }
        public Color Color
        {
            get;
            set
            {
                if (ChangeFailure is { } error) throw error;
                field = value;
            }
        } = color;
    }
    public sealed class CompositionLinearGradientBrush : CompositionObject
    {
        public Vector2 StartPoint { get; set; }
        public Vector2 EndPoint { get; set; }
        public List<CompositionColorGradientStop> ColorStops { get; } = [];
    }
    public sealed class RectangleClip : CompositionObject
    {
        public float Left { get; set; }
        public float Top { get; set; }
        public float Right { get; set; }
        public float Bottom { get; set; }
        public Vector2 TopLeftRadius { get; set; }
        public Vector2 TopRightRadius { get; set; }
        public Vector2 BottomLeftRadius { get; set; }
        public Vector2 BottomRightRadius { get; set; }
    }
    public sealed class Compositor
    {
        public bool RejectStart { get; set; }
        public List<SpriteVisual> Sprites { get; } = [];
        public SpriteVisual CreateSpriteVisual()
        {
            var sprite = new SpriteVisual(this);
            Sprites.Add(sprite);
            return sprite;
        }
        public Exception? BrushFailure { get; set; }
        public CompositionLinearGradientBrush CreateLinearGradientBrush() =>
            BrushFailure is { } error ? throw error : new();
        public CompositionColorGradientStop CreateColorGradientStop(float offset, Color color) => new(color);
        public RectangleClip CreateRectangleClip() => new();
        public CompositionObject CreateLinearEasingFunction() => new();
        public ScalarKeyFrameAnimation CreateScalarKeyFrameAnimation() => new();
    }
    public class Visual(Compositor compositor) : CompositionObject
    {
        public Compositor Compositor { get; } = compositor;
        public Exception? ClipClearFailure { get; set; }
        public Exception? ChildClearFailure { get; set; }
        public RectangleClip? Clip
        {
            get;
            set
            {
                field = value;
                if (value is null && ClipClearFailure is { } error) throw error;
            }
        }
        public SpriteVisual? Child
        {
            get;
            set
            {
                field = value;
                if (value is null && ChildClearFailure is { } error) throw error;
            }
        }
    }
    public sealed class SpriteVisual(Compositor compositor) : Visual(compositor)
    {
        public Vector2 Size { get; set; }
        public Vector3 Offset { get; set; }
        public CompositionLinearGradientBrush? Brush { get; set; }
        public ScalarKeyFrameAnimation? Animation { get; private set; }
        public int Starts { get; private set; }
        public void StartAnimation(string property, ScalarKeyFrameAnimation animation)
        {
            if (property != "Offset.X" || Compositor.RejectStart) throw new InvalidOperationException("Animation rejected");
            Animation = animation;
            Starts++;
        }
        public Exception? StopFailure { get; set; }
        public void StopAnimation(string property)
        {
            if (property != "Offset.X") throw new InvalidOperationException("Unexpected target");
            Animation = null;
            if (StopFailure is { } error) throw error;
        }
    }
}

namespace Microsoft.UI.Xaml.Hosting
{
    public static class ElementCompositionPreview
    {
        private static readonly ConditionalWeakTable<UIElement, Visual> Hosts = new();
        public static Visual GetElementVisual(UIElement element) => Hosts.GetValue(element, _ => new Visual(new()));
        public static void SetElementChildVisual(UIElement element, SpriteVisual? child) => GetElementVisual(element).Child = child;
    }
}

namespace Momoka.Shell.Views
{
    public sealed partial class Shimmer
    {
        private void InitializeComponent() { }
    }
}
