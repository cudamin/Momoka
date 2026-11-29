using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Windows.System
{
    public enum VirtualKey
    {
        Enter = 0x0D, Shift = 0x10, Control = 0x11, Menu = 0x12, Space = 0x20, J = 0x4A,
        LeftShift = 0xA0, RightShift = 0xA1, LeftControl = 0xA2, RightControl = 0xA3, LeftMenu = 0xA4, RightMenu = 0xA5
    }
}

namespace Microsoft.UI.Xaml.Input
{
    public delegate void KeyEventHandler(object sender, KeyRoutedEventArgs args);

    public sealed class KeyRoutedEventArgs(VirtualKey key, bool repeat = false)
    {
        public VirtualKey Key { get; } = key;
        public (bool WasKeyDown, bool IsExtendedKey) KeyStatus { get; } = (repeat, false);
        public bool Handled { get; set; }
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public class UserControl : Control
    {
        protected event KeyEventHandler? KeyDown;
        protected event KeyEventHandler? KeyUp;
        protected event EventHandler? LostFocus;

        public bool RaiseKeyDown(VirtualKey key, bool repeat = false)
        {
            var args = new KeyRoutedEventArgs(key, repeat);
            KeyDown?.Invoke(this, args);
            return args.Handled;
        }

        public void RaiseKeyUp(VirtualKey key) => KeyUp?.Invoke(this, new(key));
        public void RaiseLostFocus() => LostFocus?.Invoke(this, EventArgs.Empty);
    }
}

namespace Momoka.Shell.Interop
{
    public static class Native
    {
        public static bool CtrlHeld => false;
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
        public void PressCaptureBox() => ComboBorder.PressPointer();
        private void InitializeComponent() { }
    }

    internal sealed class CapturePart
    {
        public string Text { get; set; } = "";
        public event EventHandler? Click;
        public event EventHandler? PointerPressed;
        public void PressPointer() => PointerPressed?.Invoke(this, EventArgs.Empty);
        public void PressButton() => Click?.Invoke(this, EventArgs.Empty);
    }
}
