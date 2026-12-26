using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Momoka.Configuration;
using Momoka.Shell.Localization;
using Windows.System;

namespace Windows.System
{
    public enum VirtualKey
    {
        Tab = 0x09, Enter = 0x0D, Shift = 0x10, Control = 0x11, Menu = 0x12, Escape = 0x1B,
        Space = 0x20, F = 0x46, J = 0x4A,
        LeftShift = 0xA0, RightShift = 0xA1, LeftControl = 0xA2, RightControl = 0xA3, LeftMenu = 0xA4, RightMenu = 0xA5
    }
}

namespace Microsoft.UI.Xaml.Input
{
    public delegate void KeyEventHandler(object sender, KeyRoutedEventArgs args);

    public sealed class KeyRoutedEventArgs(VirtualKey key, object source, bool repeat = false)
    {
        public object OriginalSource { get; } = source;
        public VirtualKey Key { get; } = key;
        public (bool WasKeyDown, bool IsExtendedKey) KeyStatus { get; } = (repeat, false);
        public bool Handled { get; set; }
    }
}

namespace Microsoft.UI.Xaml.Automation
{
    public static class AutomationProperties
    {
        public static DependencyProperty NameProperty { get; } = new(new("", (_, _) => { }));
        public static string GetName(DependencyObject owner) => (string)owner.GetValue(NameProperty);
        public static void SetName(DependencyObject owner, string value) => owner.SetValue(NameProperty, value);
        public static void SetItemStatus(DependencyObject owner, string value) => ((UserControl)owner).ItemStatus = value;
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public class UserControl : Control
    {
        public string ItemStatus { get; internal set; } = "";
        protected event KeyEventHandler? KeyDown;
        protected event KeyEventHandler? KeyUp;
        protected event EventHandler? LostFocus;
        protected event EventHandler? Unloaded;

        public bool RaiseKeyDown(VirtualKey key, bool repeat = false, object? source = null)
        {
            var args = new KeyRoutedEventArgs(key, source ?? this, repeat);
            KeyDown?.Invoke(this, args);
            return args.Handled;
        }

        public void RaiseKeyUp(VirtualKey key, object? source = null) => KeyUp?.Invoke(this, new(key, source ?? this));
        public void RaiseLostFocus()
        {
            FocusState = FocusState.Unfocused;
            LostFocus?.Invoke(this, EventArgs.Empty);
        }
        public void RaiseUnload() { IsLoaded = false; Unloaded?.Invoke(this, EventArgs.Empty); }
    }
}

namespace Momoka.Shell.Interop
{
    public static class Native
    {
        public static bool CtrlHeld { get; set; }
        public static bool AltHeld => false;
        public static bool ShiftHeld => false;
    }
}

namespace Momoka.Shell.Views
{
    public sealed partial class ShortcutCaptureBox : UserControl
    {
        private readonly CapturePart _comboBorder = new();
        private readonly CapturePart _comboLabel = new();
        private readonly CapturePart _clearButton = new();
        private CapturePart ComboBorder => _comboBorder;
        private CapturePart ComboLabel => _comboLabel;
        private CapturePart ClearButton => _clearButton;

        public string DisplayedCombo => ComboLabel.Text;
        public IReadOnlyList<(int Duration, double Distance, string Text)> Reveals => ComboLabel.Reveals;
        public DependencyObject ClearSource => ClearButton;
        public void PressClearButton() => ClearButton.PressButton();
        public void PressCaptureBox() => ComboBorder.PressPointer();
        // WinUI 在加载 x:Uid="ShortcutCaptureBox_Clear" 时提供的本地化按钮名。
        private void InitializeComponent() => AutomationProperties.SetName(ClearButton,
            UiText.Language == UiLanguages.English ? "Clear shortcut" : "清除快捷键");
    }

    internal sealed class CapturePart : DependencyObject
    {
        public List<(int Duration, double Distance, string Text)> Reveals { get; } = [];
        public string Text { get; set; } = "";
        public event EventHandler? Click;
        public event EventHandler? PointerPressed;
        public void PressPointer() => PointerPressed?.Invoke(this, EventArgs.Empty);
        public void PressButton() => Click?.Invoke(this, EventArgs.Empty);
    }

    // 这里只记录文字层收到的动画请求，真实时钟和中断行为由 UiMotionTests 及桌面夹具验证。
    internal static class HomeMotion
    {
        public static void RevealSection(CapturePart label, int duration, double distance) =>
            label.Reveals.Add((duration, distance, label.Text));
    }
}
