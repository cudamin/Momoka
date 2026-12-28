using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Momoka.Shell.Interop;

namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public enum FocusState { Keyboard, Pointer, Programmatic, Unfocused }
    public class DependencyObject { public DependencyObject? Parent { get; set; } }
    public class UIElement : DependencyObject
    {
        public Visibility Visibility { get; set; }
        public XamlRoot? XamlRoot { get; set; }
    }
    public sealed class XamlRoot
    {
        public object? Focused { get; set; }
        public Microsoft.UI.Content.ContentIsland ContentIsland { get; set; } = new();
        public List<Popup> Popups { get; } = [];
    }
    public sealed class Popup
    {
        public bool IsOpen { get; set; } = true;
        public bool IsHitTestVisible { get; set; } = true;
        public UIElement? Child { get; set; }
    }
}

namespace Microsoft.UI.Content
{
    public sealed class ContentIsland
    {
        private static long _next;
        public ulong Id { get; init; } = (ulong)Interlocked.Increment(ref _next);
        public bool IsClosed, IsConnected = true, IsIslandVisible = true, IsSiteVisible = true;
        public bool IsIslandEnabled = true, IsSiteEnabled = true;
        internal Microsoft.UI.Input.InputFocusController? Controller = new();
    }
}

namespace Microsoft.UI.Input
{
    internal sealed class InputFocusController
    {
        internal static InputFocusController? GetForIsland(Content.ContentIsland island) => island.Controller;
        internal bool HasFocus { get; set; } = true;
        internal int Requests { get; private set; }
        internal nint Destination { get; set; }
        internal bool Throw { get; set; }

        internal bool TrySetFocus()
        {
            Requests++;
            if (Throw) throw new InvalidOperationException("synthetic controller failure");
            if (Native.SetFocus(Destination) == 0) return false;
            HasFocus = true;
            return true;
        }
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public class Control : UIElement
    {
        public bool IsEnabled { get; set; } = true;
        public bool IsLoaded { get; set; } = true;
        public FocusState FocusState { get; set; } = FocusState.Keyboard;
        internal Action? WhileFocusing;
        internal bool RejectFocus;
        internal int Calls;
        public bool Focus(FocusState focus)
        {
            Calls++;
            if (RejectFocus) return false;
            FocusState = focus;
            WhileFocusing?.Invoke();
            return true;
        }
    }
    public class ComboBox : Control { public bool IsEditable { get; set; } }
    public sealed class TextBox : Control;
    public sealed class PasswordBox : Control;
    public sealed class RichEditBox : Control;
    public sealed class AutoSuggestBox : Control;
    public sealed class NumberBox : Control;
    public sealed class ToolTip : Control;
}

namespace Microsoft.UI.Xaml.Media
{
    public static class VisualTreeHelper
    {
        public static DependencyObject? GetParent(DependencyObject node) => node.Parent;
        public static List<Popup> GetOpenPopupsForXamlRoot(XamlRoot root) => root.Popups;
    }
}

namespace Microsoft.UI.Xaml.Input
{
    public static class FocusManager
    {
        public static object? GetFocusedElement(XamlRoot root) => root.Focused;
    }
}

namespace Microsoft.UI.Xaml.Hosting
{
    internal enum XamlSourceFocusNavigationReason { Restore }
    internal sealed record XamlSourceFocusNavigationRequest(XamlSourceFocusNavigationReason Reason);
    internal sealed record XamlSourceFocusNavigationResult(bool WasFocusMoved);
    internal sealed class DesktopWindowXamlSource
    {
        public bool HasFocus { get; set; } = true;
        public bool Reject { get; set; }
        public bool NoMove { get; set; }
        public bool AcceptedWithoutDelivery { get; set; }
        public Action? OnRestore { get; set; }
        public List<XamlSourceFocusNavigationReason> Requests { get; } = [];
        public XamlSourceFocusNavigationResult NavigateFocus(XamlSourceFocusNavigationRequest request)
        {
            Requests.Add(request.Reason);
            if (Reject) throw new InvalidOperationException("synthetic failure");
            if (NoMove) return new(false);
            OnRestore?.Invoke();
            if (AcceptedWithoutDelivery) return new(true);
            Native.Input.FocusWindow = Native.IslandInput;
            HasFocus = true;
            return new(true);
        }
    }
}

namespace Momoka.Diagnostics
{
    internal static class Log
    {
        internal static readonly List<string> Messages = [];
        internal static void Warn(string category, string message) => Messages.Add(message);
    }
}

namespace Momoka.Shell.Interop
{
    internal struct GuiThreadInfo
    {
        internal int Size;
        internal uint Flags;
        internal nint ActiveWindow, FocusWindow, CaptureWindow, MenuOwnerWindow, MoveSizeWindow, CaretWindow;
    }
    internal static class Native
    {
        internal static GuiThreadInfo Input;
        internal static nint Foreground;
        internal static bool Hidden, Minimized, Unavailable;
        internal static int Defaults;
        internal static Action? OnDefault;
        internal static readonly List<nint> FocusRequests = [];
        internal static Action<nint>? OnSetFocus;
        internal static nint HiddenWindow, DisabledWindow, ForeignThread, ForeignProcess, Detached;
        internal static bool RefuseFocus;
        internal static nint IslandInput => 5;
        internal static nint OtherChild => 6;
        internal static bool IsChild(nint parent, nint child) =>
            child != Detached && (parent == 2 && child == IslandInput
                || parent == 1 && (child == 2 || child == IslandInput || child == OtherChild));
        internal static uint GetWindowThreadProcessId(nint window, out uint processId)
        {
            processId = (uint)Environment.ProcessId + (window == ForeignProcess ? 1u : 0u);
            return window == ForeignThread ? 2u : GetCurrentThreadId();
        }
        internal static bool IsWindowEnabled(nint window) => window != DisabledWindow;
        internal static nint SetFocus(nint window)
        {
            FocusRequests.Add(window);
            if (RefuseFocus) return 0;
            var previous = Input.FocusWindow;
            Input.FocusWindow = window;
            OnSetFocus?.Invoke(window);
            return previous;
        }
        internal static uint GetCurrentThreadId() => 1;
        internal static bool IsWindowVisible(nint handle) => !Hidden && handle != HiddenWindow;
        internal static bool IsIconic(nint handle) => Minimized;
        internal static nint GetForegroundWindow() => Foreground;
        internal static bool GetGUIThreadInfo(uint id, ref GuiThreadInfo info)
        {
            if (Unavailable || info.Size == 0) return false;
            info = Input;
            return true;
        }
        internal static nint DefWindowProc(nint window, uint message, nint wParam, nint lParam)
        {
            Defaults++;
            OnDefault?.Invoke();
            return 41;
        }
    }
}

namespace Momoka.Shell.Windowing
{
    internal sealed partial class HostWindow
    {
        private const string Category = "测试窗口";
        internal nint Handle = 1, IslandHandle = 2;
        internal bool IsClosing, PlayerLayer, PlaybackTitleBar, _disposed, _interactiveResize;
        internal int _dialogFrontHolds;
        internal DesktopWindowXamlSource _source = new();
        internal readonly UIElement _content = new() { XamlRoot = new() };
        internal XamlRoot Root => _content.XamlRoot!;
        internal ComboBox Target { get; }
        internal event Action<bool>? FocusChanged;
        internal List<bool> Changes { get; } = [];

        internal HostWindow()
        {
            Target = new() { Parent = _content, XamlRoot = Root };
            Root.Focused = Target;
            FocusChanged += Changes.Add;
            Native.Input = new GuiThreadInfo { ActiveWindow = Handle, FocusWindow = IslandHandle };
            Native.Foreground = Handle;
            Native.Defaults = 0;
            Native.OnDefault = null;
            Native.FocusRequests.Clear();
            Native.RefuseFocus = false;
            Native.HiddenWindow = Native.DisabledWindow = Native.ForeignThread = Native.ForeignProcess = Native.Detached = 0;
            Native.OnSetFocus = window => _source.HasFocus = window == IslandHandle || Native.IsChild(IslandHandle, window);
            Native.Hidden = Native.Minimized = Native.Unavailable = false;
            Momoka.Diagnostics.Log.Messages.Clear();
        }

        internal nint Activate(int kind) => RouteActivation(Handle, 6, kind, 0);
        internal void Leave()
        {
            if (Root.ContentIsland.Controller is { } controller) controller.Destination = Native.Input.FocusWindow;
            Activate(0);
            if (Root.ContentIsland.Controller is { } previous) previous.HasFocus = false;
            Native.Foreground = Native.Input.ActiveWindow = Native.Input.FocusWindow = 3;
            _source.HasFocus = false;
        }
        internal void ReturnToHost()
        {
            Native.Foreground = Native.Input.ActiveWindow = Native.Input.FocusWindow = Handle;
        }
    }
}
