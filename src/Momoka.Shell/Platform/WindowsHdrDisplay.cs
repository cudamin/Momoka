using System.Security.Cryptography;
using System.Text;
using Momoka.Mpv;

namespace Momoka.Shell.Platform;

/// <summary>All queries run on workers. Only an unambiguous active desktop path can be controlled.</summary>
internal sealed partial class WindowsHdrDisplay : IHdrDisplayControl
{
    private readonly IDisplayApi _api;

    internal WindowsHdrDisplay() : this(new DisplayApi()) { }

    internal WindowsHdrDisplay(IDisplayApi api) => _api = api;

    // The system boundary also lets the tests exercise the complete query and guarded write without
    // touching the desktop. No display name, EDID or persistent identifier goes into HdrDisplay.
    internal interface IDisplayApi
    {
        (Rect Client, bool Minimized) Window(nint hwnd);
        Route[] ActivePaths();
        Output? ReadOutput(Route route);
        Color? ReadColor(Route route);
        uint? ReadWhite(Route route);
        bool SetHdr(Route route, bool enabled);
    }

    internal readonly record struct Rect(int Left, int Top, int Right, int Bottom)
    {
        internal Rect Intersect(Rect other) => new(Math.Max(Left, other.Left), Math.Max(Top, other.Top),
            Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));

        internal ulong Area => Right <= Left || Bottom <= Top ? 0 :
            (ulong)((long)Right - Left) * (ulong)((long)Bottom - Top);
    }

    internal sealed record Route(Luid Adapter, uint Source, uint Target, string Gdi, string Id, int Number, Rect Bounds)
    {
        private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);

        // Adapter/target alone can be reused across hotplug. Derive the opaque key afresh from the
        // monitor interface on every enumeration, independent of GDI renumbering or window position.
        internal static string Identity(Luid adapter, uint target, string devicePath)
        {
            if (string.IsNullOrWhiteSpace(devicePath)) return "";
            var key = $"{adapter.High:X8}{adapter.Low:X8}:{target:X8}:{devicePath.ToUpperInvariant()}";
            return Convert.ToHexString(HMACSHA256.HashData(Key, Encoding.Unicode.GetBytes(key)));
        }
    }

    internal readonly record struct Output(uint ColorSpace, uint Bits, float PeakNits);
    internal readonly record struct Color(uint Flags, uint Bits, uint? ActiveMode, bool LegacyHdrOnly = false);

    internal HdrDisplay FromWindow(nint hwnd, string previousId,
        (int Left, int Top, int Right, int Bottom)? videoRect = null)
    {
        if (hwnd == 0) return new();
        var (client, minimized) = _api.Window(hwnd);
        if (minimized) return new(Suspended: true);
        var video = videoRect is { } r ? client.Intersect(new(r.Left, r.Top, r.Right, r.Bottom)) : client;
        if (video.Area == 0) return new();

        var paths = _api.ActivePaths();
        Route? choice = null;
        ulong maximum = 0;
        foreach (var path in paths)
        {
            var area = path.Bounds.Intersect(video).Area;
            if (area == 0 || area < maximum) continue;
            if (area > maximum || path.Id == previousId) choice = path;
            else if (choice?.Id != previousId) choice = null;
            maximum = area;
        }

        if (choice is null || Resolve(paths, choice.Id) is null) return new();
        var display = Describe(choice);
        // A slow driver query can straddle a move, minimize, resize or closed window.
        var after = _api.Window(hwnd);
        if (after.Minimized) return new(Suspended: true);
        return after.Client == client ? display : new();
    }

    private static Route? Resolve(Route[] paths, string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var match = Array.Find(paths, candidate => candidate.Id == id);
        if (match is null || match.Number <= 0 || match.Bounds.Area == 0) return null;
        // Cloned sources can have multiple physical targets for one GDI screen. A partial query must
        // never turn such a configuration into a single match, even when resolving a restore by Id.
        return paths.Count(path => path.Id == id || path.Gdi.Equals(match.Gdi, StringComparison.OrdinalIgnoreCase)
            || path.Bounds == match.Bounds || path.Adapter == match.Adapter
                && (path.Source == match.Source || path.Target == match.Target)) == 1 ? match : null;
    }

    public HdrDisplay Read(string id) => string.IsNullOrEmpty(id) || Resolve(_api.ActivePaths(), id) is not { } path
        ? new() : Describe(path);

    public bool SetEnabled(string id, bool enabled) => SetEnabled(id, enabled, static () => true);

    public bool SetEnabled(string id, bool enabled, Func<bool> stillAllowed)
    {
        if (string.IsNullOrEmpty(id) || Resolve(_api.ActivePaths(), id) is not { } path) return false;
        var current = Describe(path);
        if (!current.CanSwitch || current.Enabled != !enabled) return false;

        // Describe has re-resolved the physical device. Re-read user and policy bits, then let the
        // owner recheck window, generation, permission and deadline right up to the request.
        if (_api.ReadColor(path) is not { ActiveMode: not null } color) return false;
        var confirmed = ModernState(color);
        return confirmed.CanSwitch && confirmed.Enabled == current.Enabled
            && (ValidBits(color.Bits) is not { } bits || current.Bits is null || current.Bits == bits)
            && stillAllowed() && _api.SetHdr(path, enabled);
    }

    private HdrDisplay Describe(Route path)
    {
        var output = _api.ReadOutput(path);
        if (_api.ReadColor(path) is not { } color) return new();
        var wireBits = ValidBits(output?.Bits);
        var reportedBits = ValidBits(color.Bits);
        if (output is not { ColorSpace: 0 or 12 } dxgi ||
            wireBits.HasValue && reportedBits.HasValue && wireBits != reportedBits) return new();

        // Microsoft DirectX Advanced Color guidance: IDXGIOutput6 reports G22/P709 for both SDR and
        // wide-gamut SDR. Only RGB_FULL_G2084_NONE_P2020 (12) corroborates an active HDR desktop.
        var state = color.ActiveMode.HasValue ? ModernState(color) : LegacyState(color, dxgi.ColorSpace == 12);
        if (state.Enabled != (dxgi.ColorSpace == 12)) return new();
        var hdr = state.Enabled == true;
        var display = state with
        {
            Id = path.Id,
            Number = path.Number,
            Bits = wireBits ?? reportedBits,
            PeakNits = hdr ? ValidNits(dxgi.PeakNits) : null,
            WhiteNits = hdr && _api.ReadWhite(path) is { } white ? ValidNits(white * 80d / 1000) : null
        };
        // An unplugged monitor's target id can be reused while a driver query is still running.
        return Resolve(_api.ActivePaths(), path.Id) == path ? display : new();
    }

    private static int? ValidBits(uint? bits) => bits is 6 or 8 or 10 or 12 or 16 ? (int)bits.Value : null;

    private static double? ValidNits(double value) => value is >= 10 and <= 10000 ? value : null;

    private static HdrDisplay ModernState(Color color)
    {
        // DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2 distinguishes a saved preference from active HDR.
        // Keep the verified screen when Windows suspends HDR, but never take over its preference.
        var advanced = (color.Flags & 1) != 0;
        var active = (color.Flags & 2) != 0;
        var limited = (color.Flags & 8) != 0;
        var hdr = (color.Flags & 16) != 0;
        var userHdr = (color.Flags & 32) != 0;
        var wide = (color.Flags & 64) != 0;
        var userWide = (color.Flags & 128) != 0;
        var enabled = color.ActiveMode == 2;
        if (color.ActiveMode is not (0 or 1 or 2) || advanced != (hdr || wide) || active != (color.ActiveMode != 0)
            || enabled && !userHdr || userHdr && !hdr || color.ActiveMode == 1 && !wide || userWide && !wide)
            return new();
        var inactive = userHdr && !enabled;
        return new(Supported: hdr, Enabled: enabled, CanSwitch: hdr && !limited && !inactive, WideColorOnly: wide && !hdr)
        { UserEnabledButInactive = inactive };
    }

    private static HdrDisplay LegacyState(Color color, bool pq)
    {
        var advanced = (color.Flags & 1) != 0;
        var active = (color.Flags & 2) != 0;
        var wide = (color.Flags & 4) != 0;
        var forcedOff = (color.Flags & 8) != 0;
        if (active && (!advanced || forcedOff) || wide && !advanced || pq && (!active || wide)) return new();
        if (pq) return new(Supported: true, Enabled: true);
        if (wide) return new(Supported: false, Enabled: false, WideColorOnly: true);
        if (active) return new();
        // Windows 11 22H2 added Advanced Color support for SDR panels. On these systems the older
        // capability bit alone cannot identify an HDR-capable display when the desktop is SDR.
        return new(Supported: advanced && !color.LegacyHdrOnly ? null : advanced, Enabled: false);
    }
}
