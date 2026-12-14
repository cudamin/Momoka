using System.Globalization;
using System.Runtime.InteropServices;

namespace Momoka.Shell.Platform;

internal sealed partial class WindowsHdrDisplay
{
    // Native layouts and vtable slots checked against microsoft/win32metadata 596d09275e17,
    // generation/WinSDK/RecompiledIdlHeaders/{um/wingdi.h,um/WinUser.h,shared/dxgi*.h}.
    // A LUID has two 32-bit members and 4-byte alignment, including inside PATH_INFO.
    internal readonly record struct Luid(uint Low, int High);

    internal sealed unsafe partial class DisplayApi : IDisplayApi
    {
        private const uint OnlyActivePaths = 2;
        private const int InsufficientBuffer = 122;

        public (Rect Client, bool Minimized) Window(nint hwnd)
        {
            if (IsIconic(hwnd) != 0) return (default, true);
            if (IsWindowVisible(hwnd) == 0 || GetClientRect(hwnd, out var bounds) == 0) return default;
            var origin = new Point();
            if (ClientToScreen(hwnd, ref origin) == 0) return default;
            return (new(origin.X, origin.Y, origin.X + bounds.Right, origin.Y + bounds.Bottom), false);
        }

        public Route[] ActivePaths()
        {
            // QDC_ONLY_ACTIVE_PATHS without VIRTUAL_MODE_AWARE uses full-width mode indices. A
            // hotplug between the sizing and query calls can require a larger allocation.
            for (var retry = 0; retry < 3; retry++)
            {
                if (GetDisplayConfigBufferSizes(OnlyActivePaths, out var count, out var modes) != 0
                    || count is 0 or > 256 || modes is 0 or > 1024) return [];
                var paths = new PathInfo[count];
                var info = new ModeInfo[modes];
                fixed (PathInfo* p = paths)
                fixed (ModeInfo* m = info)
                {
                    var result = QueryDisplayConfig(OnlyActivePaths, ref count, p, ref modes, m, 0);
                    if (result == InsufficientBuffer) continue;
                    if (result != 0 || count > paths.Length || modes > info.Length) return [];
                }

                var routes = new Route[count];
                for (var i = 0; i < count; i++)
                {
                    var path = paths[i];
                    if (path.SourceIndex >= modes || (path.Flags & 1) == 0) return [];
                    var mode = info[path.SourceIndex];
                    if (mode.Type != 1 || mode.Adapter != path.SourceAdapter || mode.Id != path.SourceId
                        || mode.Width <= 0 || mode.Height <= 0) return [];
                    var source = new SourceName { Header = new(1, sizeof(SourceName), path.SourceAdapter, path.SourceId) };
                    if (DisplayConfigGetDeviceInfo(&source.Header) != 0) return [];
                    var gdi = Name(source.Name, 32);
                    const string prefix = @"\\.\DISPLAY";
                    if (!gdi.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                        || !int.TryParse(gdi.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int number))
                        return [];

                    // CCD may give us the pre-rotation size. Use the source origin to look up the
                    // actual desktop rectangle and check the GDI name before comparing areas.
                    var monitor = MonitorFromPoint(new(mode.X, mode.Y), 0);
                    var screen = new MonitorInfo { Size = sizeof(MonitorInfo) };
                    if (monitor == 0 || GetMonitorInfoW(monitor, &screen) == 0 || screen.Bounds.Area == 0
                        || screen.Bounds.Left != mode.X || screen.Bounds.Top != mode.Y
                        || !gdi.Equals(Name(screen.Name, 32), StringComparison.OrdinalIgnoreCase)) return [];

                    // Keep an unresolvable route in the geometry calculation. Dropping it could
                    // move control to a screen that contains only a sliver of the actual video.
                    var target = new TargetName { Header = new(2, sizeof(TargetName), path.TargetAdapter, path.TargetId) };
                    string id = path.Available != 0 && path.SourceAdapter == path.TargetAdapter
                        && DisplayConfigGetDeviceInfo(&target.Header) == 0
                        ? Route.Identity(path.TargetAdapter, path.TargetId, Name(target.Path, 128)) : "";
                    routes[i] = new(path.TargetAdapter, path.SourceId, path.TargetId, gdi, id, number, screen.Bounds);
                }
                return routes;
            }
            return [];
        }

        private static string Name(char* buffer, int length)
        {
            var span = new ReadOnlySpan<char>(buffer, length);
            int end = span.IndexOf('\0');
            return end > 0 ? new string(span[..end]) : "";
        }

        public Color? ReadColor(Route route)
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
            {
                var info = new ColorInfo2 { Header = new(15, sizeof(ColorInfo2), route.Adapter, route.Target) };
                return DisplayConfigGetDeviceInfo(&info.Header) == 0
                    ? new(info.Flags, info.Bits, info.Mode) : null;
            }

            var legacy = new ColorInfo { Header = new(9, sizeof(ColorInfo), route.Adapter, route.Target) };
            return DisplayConfigGetDeviceInfo(&legacy.Header) == 0
                ? new(legacy.Flags, legacy.Bits, null, !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621)) : null;
        }

        public uint? ReadWhite(Route route)
        {
            var white = new ValueInfo { Header = new(11, sizeof(ValueInfo), route.Adapter, route.Target) };
            return DisplayConfigGetDeviceInfo(&white.Header) == 0 ? white.Value : null;
        }

        public bool SetHdr(Route route, bool enabled)
        {
            // SET_HDR_STATE only. The older SET_ADVANCED_COLOR_STATE could also affect WCG.
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)) return false;
            var hdr = new ValueInfo
            {
                Header = new(16, sizeof(ValueInfo), route.Adapter, route.Target),
                Value = enabled ? 1u : 0u
            };
            return DisplayConfigSetDeviceInfo(&hdr.Header) == 0;
        }

        public Output? ReadOutput(Route route)
        {
            // A fresh factory avoids stale color and calibration data after a system change.
            var factoryId = new Guid("1bc6ea02-ef36-464f-bf0c-21ca39e5168a");
            if (CreateDXGIFactory1(in factoryId, out var factory) < 0 || factory == 0) return null;
            nint adapter = 0;
            try
            {
                var adapterId = new Guid("2411e7e1-12ac-4ccf-bd14-9798e8534dc0");
                var byLuid = (delegate* unmanaged[Stdcall]<nint, Luid, Guid*, nint*, int>)Slot(factory, 26);
                if (byLuid(factory, route.Adapter, &adapterId, &adapter) < 0 || adapter == 0) return null;
                var enumerate = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(adapter, 7);
                var isCurrent = (delegate* unmanaged[Stdcall]<nint, int>)Slot(factory, 13);
                var monitor = MonitorFromPoint(new(route.Bounds.Left, route.Bounds.Top), 0);
                if (monitor == 0) return null;
                Output? found = null;
                for (uint index = 0; index < 256; index++)
                {
                    nint output = 0;
                    int hr = enumerate(adapter, index, &output);
                    if (hr == unchecked((int)0x887A0002)) return isCurrent(factory) != 0 ? found : null;
                    if (hr < 0 || output == 0) return null;
                    try
                    {
                        var outputId = new Guid("068346e8-aaec-4b84-add7-137f513f77a1");
                        if (Marshal.QueryInterface(output, in outputId, out var output6) < 0) return null;
                        try
                        {
                            var getDesc = (delegate* unmanaged[Stdcall]<nint, OutputDesc*, int>)Slot(output6, 27);
                            OutputDesc desc = default;
                            if (getDesc(output6, &desc) < 0) return null;
                            if (desc.Attached == 0) continue;
                            var gdiMatch = route.Gdi.Equals(Name(desc.Name, 32), StringComparison.OrdinalIgnoreCase);
                            if (!gdiMatch && desc.Monitor != monitor) continue;
                            if (!gdiMatch || desc.Monitor != monitor || desc.Bounds != route.Bounds || found != null) return null;
                            found = new(desc.ColorSpace, desc.Bits, desc.MaxLuminance);
                        }
                        finally { Marshal.Release(output6); }
                    }
                    finally { Marshal.Release(output); }
                }
                return null;
            }
            finally
            {
                if (adapter != 0) Marshal.Release(adapter);
                Marshal.Release(factory);
            }
        }

        private static nint Slot(nint instance, int slot) => (*(nint**)instance)[slot];

        private readonly record struct Point(int X, int Y);

        [StructLayout(LayoutKind.Sequential)]
        internal struct MonitorInfo
        {
            internal int Size;
            internal Rect Bounds, Work;
            internal uint Flags;
            internal fixed char Name[32];
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PathInfo
        {
            internal Luid SourceAdapter;
            internal uint SourceId, SourceIndex, SourceStatus;
            internal Luid TargetAdapter;
            internal uint TargetId, TargetIndex, Technology, Rotation, Scaling, RefreshNumerator, RefreshDenominator,
                ScanLine, Available, TargetStatus, Flags;
        }

        // DISPLAYCONFIG_MODE_INFO has a 48-byte union. Only its SOURCE_MODE arm is consumed.
        [StructLayout(LayoutKind.Sequential, Size = 64)]
        internal struct ModeInfo
        {
            internal uint Type, Id;
            internal Luid Adapter;
            internal int Width, Height, PixelFormat, X, Y;
        }

        internal readonly record struct Header(uint Type, int Size, Luid Adapter, uint Id);

        [StructLayout(LayoutKind.Sequential)]
        internal struct SourceName
        {
            internal Header Header;
            internal fixed char Name[32];
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct TargetName
        {
            internal Header Header;
            internal uint Flags, Technology;
            internal ushort Manufacturer, Product;
            internal uint Connector;
            internal fixed char FriendlyName[64];
            internal fixed char Path[128];
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct ColorInfo { internal Header Header; internal uint Flags, Encoding, Bits; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct ColorInfo2 { internal Header Header; internal uint Flags, Encoding, Bits, Mode; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct ValueInfo { internal Header Header; internal uint Value; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct OutputDesc
        {
            internal fixed char Name[32];
            internal Rect Bounds;
            internal uint Attached, Rotation;
            internal nint Monitor;
            internal uint Bits, ColorSpace;
            internal fixed float Chromaticities[8];
            internal float MinLuminance, MaxLuminance, MaxFullFrameLuminance;
        }

        [LibraryImport("user32.dll")]
        private static partial int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

        [LibraryImport("user32.dll")]
        private static partial int QueryDisplayConfig(uint flags, ref uint pathCount, PathInfo* paths,
            ref uint modeCount, ModeInfo* modes, nint topologyId);

        [LibraryImport("user32.dll")]
        private static partial int DisplayConfigGetDeviceInfo(Header* header);

        [LibraryImport("user32.dll")]
        private static partial int DisplayConfigSetDeviceInfo(Header* header);

        [LibraryImport("user32.dll")]
        private static partial int GetClientRect(nint hwnd, out Rect rect);

        [LibraryImport("user32.dll")]
        private static partial int ClientToScreen(nint hwnd, ref Point point);

        [LibraryImport("user32.dll")]
        private static partial int IsIconic(nint hwnd);

        [LibraryImport("user32.dll")]
        private static partial int IsWindowVisible(nint hwnd);

        [LibraryImport("user32.dll")]
        private static partial nint MonitorFromPoint(Point point, uint flags);

        [LibraryImport("user32.dll")]
        private static partial int GetMonitorInfoW(nint monitor, MonitorInfo* info);

        [LibraryImport("dxgi.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static partial int CreateDXGIFactory1(in Guid iid, out nint factory);
    }
}
