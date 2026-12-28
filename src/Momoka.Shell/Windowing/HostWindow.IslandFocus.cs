using System.Runtime.InteropServices;
using Microsoft.UI.Content;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Momoka.Diagnostics;
using Momoka.Shell.Interop;

namespace Momoka.Shell.Windowing;

internal sealed partial class HostWindow
{
    private sealed record IslandKeyboardBookmark(WeakReference<Control> Target, WeakReference<XamlRoot> Root,
        WeakReference<DesktopWindowXamlSource> Source, ulong ContentId,
        nint Host, nint Island, nint Input, bool InputVisible);

    private IslandKeyboardBookmark? _islandKeyboardOwner;
    private int _activationVersion;
    internal string IslandFocusDecision { get; private set; } = "None";
    internal string IslandNativeFocusDecision { get; private set; } = "None";

    // WM_ACTIVATE 先保留失活前的接键者。默认处理在激活时可能只把键盘给顶层 HWND。
    // 只在这一条 WA_ACTIVE 返回前处理，普通 WM_SETFOCUS、点击和后续输入仍由系统处理。
    private nint RouteActivation(nint window, uint message, nint wParam, nint lParam)
    {
        var version = ++_activationVersion;
        var activation = wParam.ToInt64() & 0xffff;
        var minimized = (wParam.ToInt64() & 0xffff0000L) != 0;
        var previous = _islandKeyboardOwner;
        _islandKeyboardOwner = null;
        IslandNativeFocusDecision = "None";
        IslandFocusDecision = minimized ? "Minimized" : activation switch
        {
            0 => "Leaving",
            1 => previous is null ? "NoOwner" : "Returning",
            _ => "Pointer"
        };
        if (activation == 0 && !minimized)
        {
            try
            {
                var owner = IslandKeyboardOwner(returning: false, out var input, out var reason);
                if (version == _activationVersion)
                {
                    IslandFocusDecision = reason;
                    if (owner?.XamlRoot is { ContentIsland: { } island } root)
                    {
                        var blocked = IslandInputBlocker(input, island);
                        IslandNativeFocusDecision = blocked ?? "Recorded";
                        if (blocked is null)
                        {
                            _islandKeyboardOwner = new(new(owner), new(root), new(_source!), island.Id, Handle, IslandHandle,
                                input, Native.IsWindowVisible(input));
                            IslandFocusDecision = "Saved";
                        }
                    }
                }
            }
            catch (Exception error) { Log.Warn(Category, $"记录岛内键盘焦点失败 (0x{error.HResult:X8})"); }
        }

        FocusChanged?.Invoke(activation != 0);
        var result = Native.DefWindowProc(window, message, wParam, lParam);
        if (activation != 1 || minimized || version != _activationVersion || previous is null
            || !previous.Target.TryGetTarget(out var target)) return result;
        try
        {
            var candidate = IslandKeyboardOwner(returning: true, out _, out var reason);
            if (version != _activationVersion) return result;
            if (candidate is null) { IslandFocusDecision = reason; return result; }
            if (!ReferenceEquals(candidate, target)) { IslandFocusDecision = "OtherTarget"; return result; }
            if (!SameIsland(previous, target)) { IslandFocusDecision = "OtherIsland"; return result; }
            if (IslandInputBlocker(previous, target.XamlRoot!.ContentIsland) is { } blocked)
            {
                IslandNativeFocusDecision = blocked;
                return result;
            }
            IslandFocusDecision = "RestoreRequested";
            var request = new XamlSourceFocusNavigationRequest(XamlSourceFocusNavigationReason.Restore);
            var moved = _source!.NavigateFocus(request).WasFocusMoved;
            if (version != _activationVersion) return result;
            IslandFocusDecision = moved ? "Moved" : "Declined";
            if (moved) RestoreIslandInput(previous, target, version);
        }
        catch (Exception error) { Log.Warn(Category, $"恢复岛内键盘焦点失败 (0x{error.HResult:X8})"); }
        return result;
    }

    private bool SameIsland(IslandKeyboardBookmark saved, Control target) =>
        saved.Host == Handle && saved.Island == IslandHandle && saved.Source.TryGetTarget(out var source)
        && ReferenceEquals(source, _source) && saved.Root.TryGetTarget(out var root) && target.XamlRoot == root
        && root.ContentIsland is { } island && island.Id == saved.ContentId;

    private string? IslandInputBlocker(IslandKeyboardBookmark saved, ContentIsland island) =>
        IslandInputBlocker(saved.Input, island) ?? (saved.InputVisible != Native.IsWindowVisible(saved.Input) ? "VisibilityChanged" : null);

    private string? IslandInputBlocker(nint input, ContentIsland island)
    {
        if (input == 0 || input == Handle || !Native.IsChild(Handle, IslandHandle)
            || input != IslandHandle && !Native.IsChild(IslandHandle, input)) return "NotIslandInput";
        if (Native.GetWindowThreadProcessId(input, out var process) != Native.GetCurrentThreadId()
            || process != Environment.ProcessId) return "OtherThreadOrProcess";
        if (island.IsClosed || !island.IsConnected) return "Detached";
        if (!Native.IsWindowVisible(IslandHandle) || !island.IsIslandVisible || !island.IsSiteVisible) return "Hidden";
        if (!island.IsIslandEnabled || !island.IsSiteEnabled) return "Disabled";
        return Native.IsWindowEnabled(Handle) && Native.IsWindowEnabled(IslandHandle) && Native.IsWindowEnabled(input)
            ? null : "Disabled";
    }

    private void RestoreIslandInput(IslandKeyboardBookmark saved, Control target, int version)
    {
        // Restore 可能同步触发焦点切换，也可能报告成功但宿主仍然接键。沿用全部原守卫，
        // 岛内部的接键中介可能一直不可见。只向原可见岛的框架控制器请求焦点，
        // 不直接操作内部子窗，不另选控件，不重试。接键中介的归属或可见性改变也放弃。
        var current = IslandKeyboardOwner(returning: true, out _, out var reason);
        if (version != _activationVersion) return;
        if (current is null) { IslandNativeFocusDecision = reason; return; }
        if (!ReferenceEquals(current, target) || !SameIsland(saved, target))
        {
            IslandNativeFocusDecision = "Changed";
            return;
        }
        var island = target.XamlRoot!.ContentIsland;
        if (IslandInputBlocker(saved, island) is { } blocked) { IslandNativeFocusDecision = blocked; return; }
        var controller = InputFocusController.GetForIsland(island);
        if (controller is null || controller.HasFocus) { IslandNativeFocusDecision = "UnavailableOrFocused"; return; }
        if (version != _activationVersion || Native.GetForegroundWindow() != Handle) return;
        IslandNativeFocusDecision = "Requested";
        var accepted = controller.TrySetFocus();
        if (version != _activationVersion) return;
        // 同时检查原控件、框架和系统的实际接键者，不能只看接收请求的返回值。
        var delivered = accepted && StillOwnsKeyboard(allowProgrammatic: true);
        // WinUI 把键盘交还原控件时可能将焦点样式改为程序化。只在同一同步调用内，
        // 且原接键窗口和逻辑控件仍一致时还原一次键盘提示。用户移焦后绝不再追。
        if (delivered && target.FocusState == FocusState.Programmatic)
            delivered = target.Focus(FocusState.Keyboard) && StillOwnsKeyboard(allowProgrammatic: false);
        if (version == _activationVersion) IslandNativeFocusDecision = delivered ? "Delivered" : "Undelivered";

        bool StillOwnsKeyboard(bool allowProgrammatic)
        {
            if (version != _activationVersion || !controller.HasFocus || Native.GetForegroundWindow() != Handle) return false;
            var owner = IslandKeyboardOwner(returning: false, out var actual, out _, allowProgrammatic);
            return ReferenceEquals(owner, target) && actual == saved.Input && SameIsland(saved, target)
                && IslandInputBlocker(saved, island) is null
                && version == _activationVersion && Native.GetForegroundWindow() == Handle;
        }
    }

    private Control? IslandKeyboardOwner(bool returning, out nint focus, out string reason, bool allowProgrammatic = false)
    {
        focus = 0;
        reason = "HostUnavailable";
        if (_disposed || IsClosing || PlayerLayer || PlaybackTitleBar || _dialogFrontHolds != 0 || _interactiveResize
            || IslandHandle == 0 || _source is null || _content?.XamlRoot is not { } root || _content.Visibility != Visibility.Visible
            || Native.IsIconic(Handle) || !Native.IsWindowVisible(Handle)) return null;
        reason = "LogicalFocus";
        if (FocusManager.GetFocusedElement(root) is not Control { IsLoaded: true, IsEnabled: true } target
            || target.XamlRoot != root || target.FocusState != FocusState.Keyboard
            && !(allowProgrammatic && target.FocusState == FocusState.Programmatic)) return null;

        // 原生子窗、编辑器和弹层各有自己的输入和 IME 生命周期。只接受仍在当前页面树里的原控件。
        reason = "DetachedOrEditor";
        for (DependencyObject? node = target; !ReferenceEquals(node, _content); node = VisualTreeHelper.GetParent(node!))
        {
            if (node is null or TextBox or PasswordBox or RichEditBox or AutoSuggestBox or NumberBox
                or ComboBox { IsEditable: true } or UIElement { Visibility: Visibility.Collapsed }) return null;
        }
        reason = "Popup";
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
            if (popup.IsOpen && popup.IsHitTestVisible && popup.Child is not ToolTip) return null;

        reason = "NativeBusy";
        var hasFocus = _source.HasFocus;
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        if (!Native.GetGUIThreadInfo(Native.GetCurrentThreadId(), ref info) || info.Flags != 0
            || info.CaptureWindow != 0 || info.CaretWindow != 0 || info.MenuOwnerWindow != 0 || info.MoveSizeWindow != 0)
            return null;
        focus = info.FocusWindow;
        reason = returning ? "NotHost" : "NotIsland";
        if (info.ActiveWindow != Handle) return null;
        // 与 KeyFellThroughTheIsland 使用同一边界。输入子窗也属于这个岛，父 HWND 的其他子窗不属于。
        if (!returning)
            return focus != 0 && (focus == IslandHandle || Native.IsChild(IslandHandle, focus)) && hasFocus ? target : null;
        return focus == Handle && Native.GetForegroundWindow() == Handle
            && !hasFocus ? target : null;
    }
}
