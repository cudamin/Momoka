using System.Runtime.InteropServices;

namespace Momoka.Shell.Interop;

internal sealed partial class DesktopProbeSession
{
    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSettingRegisterNotification(in Guid setting, uint flags,
        ref Subscription recipient, out IntPtr registration);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSettingUnregisterNotification(IntPtr registration);
}
