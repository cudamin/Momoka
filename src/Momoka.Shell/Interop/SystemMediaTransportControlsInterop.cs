using System.Runtime.InteropServices;
using Windows.Media;

namespace Momoka.Shell.Interop;

/// <summary>
/// The Win32 door to the system media transport controls.
/// <para>
/// <c>SystemMediaTransportControls.GetForCurrentView()</c> belongs to the UWP view lifetime and is not
/// available to this unpackaged desktop app; the supported desktop route is the COM interop declared in
/// <c>systemmediatransportcontrolsinterop.h</c> — <c>ISystemMediaTransportControlsInterop::GetForWindow</c>.
/// It returns the same <see cref="SystemMediaTransportControls"/> object the shell draws in the volume
/// flyout, Quick Settings and on the lock screen.
/// </para>
/// <para>
/// The interface has no C# projection, so this follows <see cref="InputCursors"/>' hand-written vtable
/// call: slots 0–2 are <c>IUnknown</c>, 3–5 are <c>IInspectable</c>, and <c>GetForWindow</c> is the
/// single method at slot 6. Every failure is answered with <c>null</c>: a machine without the control
/// should still play media, just without a system card.
/// </para>
/// </summary>
internal static class SystemMediaTransportControlsInterop
{    /// <summary>The WinRT runtime class the activation factory is asked for.</summary>
    private const string ControlsClass = "Windows.Media.SystemMediaTransportControls";

    /// <summary><c>ISystemMediaTransportControlsInterop</c> (systemmediatransportcontrolsinterop.h).</summary>
    private static readonly Guid InteropIid = new("ddb0472d-c911-4a1f-86d9-dc3d71a95f5a");

    /// <summary><c>ISystemMediaTransportControls</c> — the default interface of the runtime class.</summary>
    private static readonly Guid ControlsIid = new("99fa3ff4-1742-42a6-902e-087d41f965ec");

    /// <summary>
    /// Binds the controls to <paramref name="window"/>. The window must be a top-level HWND owned by
    /// this process; the returned object is process-lifetime state and is deliberately not released.
    /// </summary>
    internal static SystemMediaTransportControls? ForWindow(IntPtr window)
    {
        if (window == IntPtr.Zero) return null;

        if (!WinRtActivationFactory.TryOpen(ControlsClass, InteropIid, out var factory)) return null;

        try
        {
            var vtable = Marshal.ReadIntPtr(factory);
            var getForWindow = Marshal.GetDelegateForFunctionPointer<GetForWindow>(
                Marshal.ReadIntPtr(vtable, 6 * IntPtr.Size));

            var controls = ControlsIid;
            if (getForWindow(factory, window, ref controls, out var abi) < 0 || abi == IntPtr.Zero) return null;

            return WinRT.MarshalInspectable<SystemMediaTransportControls>.FromAbi(abi);
        }
        catch (Exception)
        {
            // A factory that is not this interface, a shell without the control, or a closed window
            // all mean the same thing here: no system card. Playback must not be held hostage.
            return null;
        }
        finally
        {
            WinRtActivationFactory.Release(factory);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetForWindow(IntPtr self, IntPtr appWindow, ref Guid interfaceId, out IntPtr result);
}
