using System.ComponentModel;
using System.Runtime.InteropServices;
using Momoka.Diagnostics;

namespace Momoka.Shell.Interop;

/// <summary>只在桌面诊断运行期间保持屏幕可用并订阅其状态，退出时还原线程请求并取消订阅。</summary>
internal sealed partial class DesktopProbeSession : IDisposable
{
    private const uint Continuous = 0x80000000;
    private const uint DisplayRequired = 2;
    private static readonly Guid SessionDisplayStatus = new("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");
    private static readonly PowerCallback Callback = OnPowerChanged;
    private readonly uint _previous;
    private IntPtr _registration;
    private bool _holding;

    internal DesktopProbeSession()
    {
        ProbeDisplay.Observe(uint.MaxValue);
        _previous = SetThreadExecutionState(Continuous | DisplayRequired);
        if (_previous == 0)
        {
            ProbeDisplay.Forget();
            throw new InvalidOperationException("无法为桌面探针申请屏幕保活");
        }
        _holding = true;
        try
        {
            var subscription = new Subscription { Callback = Marshal.GetFunctionPointerForDelegate(Callback) };
            var result = PowerSettingRegisterNotification(in SessionDisplayStatus, 2, ref subscription, out _registration);
            if (result != 0)
            {
                _registration = IntPtr.Zero;
                Log.Warn("探针", "当前系统不支持显示器状态订阅，实屏取样将按状态未知拒绝",
                    new Win32Exception((int)result, "无法订阅本会话显示器状态"));
            }
        }
        catch
        {
            try { Dispose(); }
            catch (Exception error) { Log.Warn("探针", "清理桌面探针屏幕状态失败", error); }
            throw;
        }
    }

    // Windows SDK powersetting.h：DEVICE_NOTIFY_CALLBACK=2；注册后先回调当前值，不猜测初始状态。
    private static uint OnPowerChanged(IntPtr context, uint type, IntPtr setting)
    {
        if (type != 0x8013 || setting == IntPtr.Zero) return 0; // PBT_POWERSETTINGCHANGE
        var value = Marshal.PtrToStructure<PowerSetting>(setting);
        if (value.Id == SessionDisplayStatus)
            ProbeDisplay.Observe(value.Length == sizeof(uint) ? value.Value : uint.MaxValue);
        return 0;
    }

    public void Dispose()
    {
        var registration = _registration;
        _registration = IntPtr.Zero;
        var result = registration == IntPtr.Zero ? 0 : PowerSettingUnregisterNotification(registration);
        var restored = !_holding || SetThreadExecutionState(_previous | Continuous) != 0;
        _holding = false;
        ProbeDisplay.Forget();
        if (result != 0) throw new Win32Exception((int)result, "取消显示器状态订阅失败");
        if (!restored) throw new InvalidOperationException("还原桌面探针屏幕请求失败");
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint PowerCallback(IntPtr context, uint type, IntPtr setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct Subscription
    {
        internal IntPtr Callback;
        internal IntPtr Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerSetting
    {
        internal Guid Id;
        internal uint Length;
        internal uint Value;
    }
}
