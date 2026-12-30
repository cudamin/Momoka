using System.Globalization;

namespace Momoka.Playback;

/// <summary>Current media input rate, in decimal bytes per second; unknown is distinct from zero.</summary>
public static class NetworkSpeedDisplay
{
    public static string? Readout(bool enabled, bool networkSource, double? bytesPerSecond) =>
        enabled && networkSource ? Format(bytesPerSecond) : null;

    public static string? Format(double? bytesPerSecond)
    {
        if (bytesPerSecond is not { } rate || !double.IsFinite(rate) || rate < 0) return null;
        string[] units = ["B/s", "KB/s", "MB/s", "GB/s"];
        var unit = 0;
        while (rate >= 1000 && unit < units.Length - 1)
        {
            rate /= 1000;
            unit++;
        }
        return "↓ " + rate.ToString(unit == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + units[unit];
    }
}
