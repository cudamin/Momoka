using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

// 只替代 WinUI 属性/事件/可视父级边界；材质决策、合成和订阅均执行链接的生产源码。
namespace Microsoft.UI.Xaml
{
    public enum ElementTheme { Default, Light, Dark }
    public class UIElement : DependencyObject { public bool IsHitTestVisible { get; set; } = true; }
    public readonly record struct Thickness(double Left, double Top, double Right, double Bottom);
    public readonly record struct CornerRadius(double TopLeft, double TopRight, double BottomRight, double BottomLeft);
    public class FrameworkElement : UIElement
    {
        public Thickness Margin { get; set; }
        public string Name { get; set; } = "";
        public ResourceDictionary Resources { get; } = new();
        public ElementTheme ActualTheme { get; set; } = ElementTheme.Dark;
        public event Action<FrameworkElement, object>? ActualThemeChanged;
        public void ChangeTheme(ElementTheme theme) { ActualTheme = theme; ActualThemeChanged?.Invoke(this, new()); }
    }
    public sealed class ResourceDictionary : Dictionary<string, object>
    {
        public List<ResourceDictionary> MergedDictionaries { get; } = [];
        public Dictionary<string, object> ThemeDictionaries { get; } = [];
        public Uri? Source
        {
            set
            {
                foreach (var name in new[] { "Dark", "Light", "HighContrast" })
                    ThemeDictionaries[name] = new ResourceDictionary
                    {
                        ["ComboBoxDropDownBackground"] = new SolidColorBrush(Color.FromArgb(255, 0, 0, 0))
                    };
            }
        }
    }
}
namespace Microsoft.UI.Xaml.Controls
{
    public class Panel : FrameworkElement { public Brush? Background { get; set; } }
    public sealed class Grid : Panel { public List<UIElement> Children { get; } = []; }
    public sealed class Border : FrameworkElement
    {
        public static readonly DependencyProperty BackgroundProperty = DependencyProperty.RegisterAttached(
            "Background", typeof(Brush), typeof(Border), new PropertyMetadata(null));
        public Brush? Background { get => GetValue(BackgroundProperty) as Brush; set => SetValue(BackgroundProperty, value); }
        public UIElement? Child { get; set; }
        public Thickness Padding { get; set; }
        public Thickness BorderThickness { get; set; }
        public CornerRadius CornerRadius { get; set; }
    }
    public sealed class SystemBackdropElement : FrameworkElement
    {
        public CornerRadius CornerRadius { get; set; }
        private SystemBackdrop? _backdrop;
        public int Writes { get; private set; }
        public SystemBackdrop? SystemBackdrop
        {
            get => _backdrop;
            set
            {
                try { Momoka.Tests.MaterialFaults.Hit("popup.Assign"); }
                catch (Momoka.Tests.InjectedFailure error) { throw new InvalidOperationException("Backdrop element boundary", error); }
                Writes++; _backdrop = value;
            }
        }
    }
    public sealed class ComboBox : Control
    {
        public event EventHandler<object>? DropDownOpened;
        public void Open() => DropDownOpened?.Invoke(this, new());
    }
}
namespace Microsoft.UI.Xaml.Controls.Primitives
{
    public sealed class Popup
    {
        private SystemBackdrop? _backdrop;
        public int Writes { get; private set; }
        public SystemBackdrop? SystemBackdrop
        {
            get => _backdrop;
            set
            {
                try { Momoka.Tests.MaterialFaults.Hit("popup.Assign"); }
                catch (Momoka.Tests.InjectedFailure error) { throw new InvalidOperationException("Popup boundary", error); }
                Writes++; _backdrop = value;
            }
        }
    }
}
namespace Microsoft.UI.Xaml.Media
{
    public static class VisualTreeHelper
    {
        public static DependencyObject? GetParent(DependencyObject value) => value.Parent;
    }
    public sealed class MicaBackdrop : SystemBackdrop
    {
        public Microsoft.UI.Composition.SystemBackdrops.MicaKind Kind { get; set; }
    }
}
