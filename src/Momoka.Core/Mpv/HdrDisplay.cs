namespace Momoka.Mpv;

/// <summary>One live output. Id is an opaque in-memory routing key, never a diagnostic label.</summary>
public sealed record HdrDisplay(string Id = "", int Number = 0, bool? Supported = null, bool? Enabled = null,
    bool CanSwitch = false, double? PeakNits = null, double? WhiteNits = null, int? Bits = null,
    bool WideColorOnly = false, bool Suspended = false)
{
    // Enabled describes the active output. A saved Windows preference can outlive it.
    public bool UserEnabledButInactive { get; init; }

    public override string ToString() => $"Display {Number} (supported={Supported}, enabled={Enabled})";
}

public interface IHdrDisplayControl
{
    HdrDisplay Read(string id);
    bool SetEnabled(string id, bool enabled);
    bool SetEnabled(string id, bool enabled, Func<bool> stillAllowed) => stillAllowed() && SetEnabled(id, enabled);
}
