using System.Runtime.InteropServices;

namespace Momoka.Shell.Interop;

/// <summary>
/// The tiny hand-written piece shared by the two WinRT classes that have no C# activation projection:
/// create the class name, ask <c>RoGetActivationFactory</c> for an interface, and release the factory.
/// <para>
/// It is deliberately narrower than a general COM helper — only the activation path both
/// <see cref="InputCursors"/> and <see cref="SystemMediaTransportControlsInterop"/> need. Failures are
/// answered with <c>false</c>, so callers keep their "no feature, playback still runs" contract.
/// </para>
/// </summary>
internal static partial class WinRtActivationFactory
{
    internal static bool TryOpen(string className, Guid interfaceId, out IntPtr factory)
    {
        factory = IntPtr.Zero;
        var name = IntPtr.Zero;
        try
        {
            if (WindowsCreateString(className, className.Length, out name) < 0) return false;

            var iid = interfaceId;
            if (RoGetActivationFactory(name, ref iid, out factory) < 0 || factory == IntPtr.Zero)
            {
                factory = IntPtr.Zero;
                return false;
            }

            return true;
        }
        catch (Exception)
        {
            factory = IntPtr.Zero;
            return false;
        }
        finally
        {
            if (name != IntPtr.Zero) WindowsDeleteString(name);
        }
    }

    internal static void Release(IntPtr factory)
    {
        if (factory == IntPtr.Zero) return;

        var release = Marshal.GetDelegateForFunctionPointer<ComRelease>(
            Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory), 2 * IntPtr.Size));
        release(factory);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ComRelease(IntPtr self);

    [LibraryImport("api-ms-win-core-winrt-string-l1-1-0.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int WindowsCreateString(string source, int length, out IntPtr handle);

    [LibraryImport("api-ms-win-core-winrt-string-l1-1-0.dll")]
    private static partial int WindowsDeleteString(IntPtr handle);

    [LibraryImport("api-ms-win-core-winrt-l1-1-0.dll")]
    private static partial int RoGetActivationFactory(IntPtr className, ref Guid interfaceId, out IntPtr factory);
}
