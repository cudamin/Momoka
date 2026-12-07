namespace Momoka.Shell.Interop;

internal struct NativeRect
{
    internal int Width;
    internal int Height;
}

internal struct NativePoint
{
    internal int X;
    internal int Y;
}

internal static class Native
{
    internal static bool IsWindowVisible(IntPtr window) => window == new IntPtr(123);
    internal static uint GetWindowThreadProcessId(IntPtr window, out uint process)
    {
        process = (uint)Environment.ProcessId;
        return 1;
    }
    internal static bool GetClientRect(IntPtr window, out NativeRect client)
    {
        client = new NativeRect { Width = 1280, Height = 720 };
        return true;
    }
    internal static bool ClientToScreen(IntPtr window, ref NativePoint point)
    {
        point.X = 100;
        point.Y = 200;
        return true;
    }
}
