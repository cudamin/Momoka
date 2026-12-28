// Narrow platform substitutes; ThemeHost and SystemThemeWatcher execute their full production source.
namespace Windows.UI
{
    public readonly record struct Color(byte A, byte R, byte G, byte B)
    {
        public static Color FromArgb(byte a, byte r, byte g, byte b) => new(a, r, g, b);
    }
}

namespace Microsoft.UI.Xaml.Markup
{
    public abstract class MarkupExtension
    {
        protected abstract object ProvideValue();
        internal object Evaluate() => ProvideValue();
    }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class MarkupExtensionReturnTypeAttribute : Attribute
    {
        public Type? ReturnType { get; set; }
    }
}

namespace Microsoft.UI.Xaml
{
    public sealed class RoutedEventArgs;
    public sealed record Style(double Size, string Family, double LineHeight = 0, ushort Weight = 400);
    public enum ElementTheme { Default, Light, Dark }
    public sealed class DependencyProperty
    {
        internal PropertyMetadata Metadata { get; init; } = null!;
        public static DependencyProperty RegisterAttached(string name, Type type, Type owner, PropertyMetadata metadata) =>
            new() { Metadata = metadata };
    }
    public sealed class PropertyMetadata(object value, Action<DependencyObject, DependencyPropertyChangedEventArgs> changed)
    {
        internal object Value { get; } = value;
        internal Action<DependencyObject, DependencyPropertyChangedEventArgs> Changed { get; } = changed;
    }
    public sealed class DependencyPropertyChangedEventArgs(object value) { public object NewValue { get; } = value; }
    public class DependencyObject
    {
        private readonly Dictionary<DependencyProperty, object> _values = [];
        public object GetValue(DependencyProperty property) => _values.GetValueOrDefault(property, property.Metadata.Value);
        public void SetValue(DependencyProperty property, object value)
        {
            _values[property] = value;
            property.Metadata.Changed(this, new DependencyPropertyChangedEventArgs(value));
        }
    }
    public class FrameworkElement : DependencyObject
    {
        public ElementTheme RequestedTheme { get; set; }
        public ResourceDictionary Resources { get; } = new();
    }
    public sealed class ResourceDictionary : Dictionary<string, object>
    {
        public Uri? Source { get; set; }
        public Dictionary<string, object> ThemeDictionaries { get; } = [];
        public List<ResourceDictionary> MergedDictionaries { get; } = [];
    }
    public sealed class Application
    {
        public static Application Current { get; } = new();
        public ResourceDictionary Resources { get; } = new();
    }
}

namespace Windows.UI.Text
{
    public struct FontWeight { public ushort Weight { get; set; } }
}

namespace Microsoft.UI.Xaml.Controls
{
    // 原生树保留事件订阅，即便业务代码不持有模板创建的 TextBlock 投影。
    public sealed class TemplateEvents
    {
        internal event Action<object, RoutedEventArgs>? Unloaded;
        internal int Listeners => Unloaded?.GetInvocationList().Length ?? 0;
        internal Action<object, RoutedEventArgs>? Snapshot() => Unloaded;
        internal void Raise(TextBlock text) => Unloaded?.Invoke(text, new());
    }

    public sealed class TextBlock : FrameworkElement
    {
        public static readonly DependencyProperty FontSizeProperty = new();
        public static readonly DependencyProperty FontFamilyProperty = new();
        public static readonly DependencyProperty FontWeightProperty = new();
        public static readonly DependencyProperty LineHeightProperty = new();
        private double? _size;
        private Media.FontFamily? _family;
        private Windows.UI.Text.FontWeight? _weight;
        private double? _lineHeight;
        public Style Style { get; set; } = new(14, "Microsoft YaHei UI");
        public double FontSize { get => _size ?? Style.Size; set => _size = value; }
        public Media.FontFamily FontFamily { get => _family ?? new(Style.Family); set => _family = value; }
        public Windows.UI.Text.FontWeight FontWeight { get => _weight ?? new() { Weight = Style.Weight }; set => _weight = value; }
        public double LineHeight { get => _lineHeight ?? Style.LineHeight; set => _lineHeight = value; }
        public void ClearValue(DependencyProperty property)
        {
            if (property == FontSizeProperty) _size = null;
            else if (property == FontFamilyProperty) _family = null;
            else if (property == FontWeightProperty) _weight = null;
            else if (property == LineHeightProperty) _lineHeight = null;
            else throw new InvalidOperationException("未知文字属性");
        }
        public bool IsLoaded { get; private set; }
        public event Action<object, RoutedEventArgs>? Loaded;
        internal TemplateEvents Template { get; } = new();
        internal int LoadListeners => Loaded?.GetInvocationList().Length ?? 0;
        public event Action<object, RoutedEventArgs>? Unloaded
        {
            add => Template.Unloaded += value;
            remove => Template.Unloaded -= value;
        }
        public void Load() { IsLoaded = true; Loaded?.Invoke(this, new()); }
        public void Unload() { IsLoaded = false; Template.Raise(this); }
    }
}

namespace Microsoft.UI.Xaml.Media
{
    public sealed class FontFamily(string source) { public string Source { get; } = source; }
    public sealed class SolidColorBrush(Windows.UI.Color color) { public Windows.UI.Color Color { get; set; } = color; }
    public sealed class AcrylicBrush
    {
        public Windows.UI.Color TintColor { get; set; }
        public Windows.UI.Color FallbackColor { get; set; }
        public double TintOpacity { get; set; }
        public double? TintLuminosityOpacity { get; set; }
        public double Opacity { get; set; } = 1;
        public bool AlwaysUseFallback { get; set; }
    }
}

namespace Microsoft.UI.Dispatching
{
    public sealed class DispatcherQueue
    {
        public static DispatcherQueue Current { get; } = new();
        public static DispatcherQueue GetForCurrentThread() => Current;
        private readonly Queue<Action> _pending = [];
        public bool Reject { get; set; }
        public bool Throw { get; set; }
        public int Pending => _pending.Count;
        public bool TryEnqueue(Action action)
        {
            if (Throw) throw new InvalidOperationException("queue fixture failure");
            if (Reject) return false;
            _pending.Enqueue(action);
            return true;
        }
        public void Drain() { while (_pending.TryDequeue(out var action)) action(); }
    }
}

namespace Windows.UI.ViewManagement
{
    public enum UIColorType { Foreground, Accent }
    public sealed class UISettings
    {
        public static readonly List<UISettings> Instances = [];
        public static Windows.UI.Color Foreground { get; set; } = Windows.UI.Color.FromArgb(255, 255, 255, 255);
        public Windows.UI.Color Accent { get; set; } = Windows.UI.Color.FromArgb(255, 0x00, 0x78, 0xD4);
        public static bool FailRead { get; set; }
        public static bool FailSubscribe { get; set; }
        public static int Reads { get; set; }
        private event Action<UISettings, object>? _changed;
        public UISettings() => Instances.Add(this);
        public int Subscribers => _changed?.GetInvocationList().Length ?? 0;
        public event Action<UISettings, object> ColorValuesChanged
        {
            add
            {
                if (FailSubscribe) throw new InvalidOperationException("subscribe fixture failure");
                _changed += value;
            }
            remove => _changed -= value;
        }
        public Windows.UI.Color GetColorValue(UIColorType type)
        {
            Reads++;
            if (FailRead) throw new InvalidOperationException("read fixture failure");
            return type == UIColorType.Accent ? Accent : Foreground;
        }
        public static void Notify() { foreach (var instance in Instances.ToArray()) instance._changed?.Invoke(instance, new object()); }
    }
}
