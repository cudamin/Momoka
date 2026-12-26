using System.ComponentModel;
using System.Runtime.InteropServices;
using Momoka.Diagnostics;
using Momoka.Shell.Interop;

namespace Momoka.Shell.Windowing;

internal sealed partial class HostWindow
{
    // Popup 与页面共用 XamlRoot，独立设置窗口不在本宿主表中。
    internal static double BrowseTitleBarHeight(XamlRoot? root)
    {
        if (root is null) return 0;
        foreach (var host in Windows.Values)
            if (host.UsesCustomTitleBar && !host.BrowseTitleBarHidden && !host.PlaybackTitleBar && !host.PlayerLayer
                && !host.Fullscreen && ReferenceEquals(host.Content?.XamlRoot, root))
                return TitleBarHeight;
        return 0;
    }

    private int _dialogFrontHolds;
    private (bool NativeTopMost, bool TopMost, bool Fullscreen, bool Band, bool Aside) _dialogFrontBefore;

    /// <summary>让主窗内的模态弹窗高于独占视频窗；只临时改原生层级，不改图钉或保存偏好。</summary>
    internal DialogFrontLease BringDialogToFront()
    {
        var lease = new DialogFrontLease(this);
        try
        {
            lease.Activate();
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    internal sealed class DialogFrontLease : IDisposable
    {
        private HostWindow? _owner;
        private readonly IntPtr _handle;

        internal DialogFrontLease(HostWindow owner)
        {
            _handle = owner.Handle;
            if (_handle == IntPtr.Zero) return;
            if (owner._dialogFrontHolds++ == 0)
                owner._dialogFrontBefore = (
                    (Native.GetWindowLongPtr(_handle, Native.GwlExStyle).ToInt64() & Native.WsExTopMost) != 0,
                    owner._topMost, owner.Fullscreen, owner._band, owner._aside);
            _owner = owner;
        }

        internal void Activate()
        {
            if (_owner is not { } owner || owner.Handle != _handle) return;
            // HWND_TOP 不能越过另一扇置顶窗；独占播放器的图钉与主窗图钉是不同的 HWND。
            if (!Native.SetWindowPos(_handle, Native.HwndTopMost, 0, 0, 0, 0,
                Native.SwpNoMove | Native.SwpNoSize | Native.SwpNoActivate))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法将弹幕设置显示到播放器前面。");
            owner.Activate();
        }

        public void Dispose()
        {
            if (_owner is not { } owner) return;
            _owner = null;
            if (--owner._dialogFrontHolds != 0 || owner.Handle != _handle) return;
            var before = owner._dialogFrontBefore;
            var policyUnchanged = before.TopMost == owner._topMost && before.Fullscreen == owner.Fullscreen
                && before.Band == owner._band && before.Aside == owner._aside;
            var topMost = policyUnchanged ? before.NativeTopMost
                : !owner._aside && (owner._topMost || owner.Fullscreen && owner._band);
            if (!Native.SetWindowPos(_handle, topMost ? Native.HwndTopMost : Native.HwndNoTopMost,
                0, 0, 0, 0, Native.SwpNoMove | Native.SwpNoSize | Native.SwpNoActivate))
                Log.Warn(Category, "弹幕设置关闭后未能恢复主窗口层级");
        }
    }
}
