// 只提供 WinUI 的按钮输入顺序与系统高对比度边界。页签、偏好和时钟收尾直接编译生产实现。
namespace Windows.UI.ViewManagement
{
    public sealed class AccessibilitySettings
    {
        public static bool Enabled { get; set; }
        public bool HighContrast => Enabled;
    }
}

namespace Momoka.Shell.Views
{
    public sealed class WrapRow : Grid;
}

namespace Microsoft.UI.Xaml.Controls.Primitives
{
    public sealed class ToggleButton : ButtonBase
    {
        private bool? _checked = false;
        private bool _enabled = true;
        public event RoutedEventHandler? Click;
        public event RoutedEventHandler? Checked;
        public event RoutedEventHandler? Unchecked;
        public event Action<object, DependencyPropertyChangedEventArgs>? IsEnabledChanged;
        public int ClickListeners => Click?.GetInvocationList().Length ?? 0;
        public int StateListeners => (Checked?.GetInvocationList().Length ?? 0) + (Unchecked?.GetInvocationList().Length ?? 0);
        public int EnabledListeners => IsEnabledChanged?.GetInvocationList().Length ?? 0;
        public bool? IsChecked
        {
            get => _checked;
            set
            {
                if (value == _checked) return;
                _checked = value;
                (value == true ? Checked : Unchecked)?.Invoke(this, new());
            }
        }
        public bool IsEnabled
        {
            get => _enabled;
            set
            {
                if (value == _enabled) return;
                _enabled = value;
                IsEnabledChanged?.Invoke(this, new(!value, value));
            }
        }

        public void Activate()
        {
            if (!IsEnabled || !IsLoaded || Visibility != Visibility.Visible) return;
            IsChecked = IsChecked != true;
            Click?.Invoke(this, new());
        }
    }
}
