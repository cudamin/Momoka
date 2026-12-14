using Momoka.Configuration;

namespace Momoka.Mpv;

public enum VideoRange { Pending, Unknown, NoVideo, Sdr, Hdr, Pq, Hlg }
public enum HdrTarget { Unknown, Sdr, Pq }
public enum HdrReason
{
    Pending, UnknownSource, NoVideo, SdrSource, ToneMap, UnknownDisplay, Unsupported, WideColor,
    PathUnavailable, WindowsOff, SwitchUnavailable, SwitchPending, WindowsOn, OutputFailed,
    UserChanged, SwitchFailed, CheckWindows, WindowsInactive
}

/// <summary>Frozen per file. Only revocation can withdraw previously granted control mid-play.</summary>
public sealed record HdrPreferences(string Mode, bool Temporary, bool Icc, double? PeakNits, double? WhiteNits)
{
    public static HdrPreferences Capture(VideoSettings video) => new(video.HdrMode,
        video.HdrMode == "passthrough" && video.TemporaryWindowsHdr, video.IccProfileAuto,
        HdrOptions.ClampNits(video.HdrPeakNits), HdrOptions.ClampNits(video.HdrReferenceWhiteNits));
}

/// <summary>Intent, never evidence of a rendered frame. Only decoded PQ/HLG authorize a switch.</summary>
public sealed record HdrOutput(HdrTarget Target, HdrReason Reason, double? PeakNits, double? WhiteNits,
    bool UseIcc = false)
{
    public static VideoRange Decode(string? gamma) => gamma switch
    {
        "pq" => VideoRange.Pq,
        "hlg" => VideoRange.Hlg,
        "bt.1886" or "bt.709" or "srgb" or "gamma1.8" or "gamma2.0" or "gamma2.2" or "gamma2.4"
            or "gamma2.6" or "gamma2.8" or "prophoto" or "st428" => VideoRange.Sdr,
        _ => VideoRange.Unknown
    };

    public static HdrTarget ReadTarget(string? gamma, string? primaries) => (gamma, primaries) switch
    {
        ("pq", "bt.2020") => HdrTarget.Pq,
        (_, "bt.709") when Decode(gamma) == VideoRange.Sdr => HdrTarget.Sdr,
        _ => HdrTarget.Unknown
    };

    public static HdrOutput Decide(HdrPreferences preferences, VideoRange source, HdrDisplay screen,
        bool supportedPath = true)
    {
        HdrOutput Sdr(HdrReason reason, bool icc = false) =>
            new(HdrTarget.Sdr, reason, null, preferences.WhiteNits, icc);
        if (source == VideoRange.NoVideo) return new(HdrTarget.Unknown, HdrReason.NoVideo, null, null);
        if (source == VideoRange.Pending) return Sdr(HdrReason.Pending);
        if (source == VideoRange.Unknown) return Sdr(HdrReason.UnknownSource);
        if (source == VideoRange.Sdr) return Sdr(HdrReason.SdrSource, preferences.Icc);
        if (preferences.Mode is not ("" or "passthrough")) return Sdr(HdrReason.ToneMap);
        if (screen.Id.Length == 0 || screen.Suspended || screen.Supported is null
            || screen.Enabled == true && (screen.Supported == false || screen.WideColorOnly))
            return Sdr(HdrReason.UnknownDisplay);
        if (screen.WideColorOnly) return Sdr(HdrReason.WideColor);
        if (screen.Supported == false) return Sdr(HdrReason.Unsupported);
        if (screen.Enabled is null) return Sdr(HdrReason.UnknownDisplay);
        if (screen.UserEnabledButInactive) return Sdr(HdrReason.WindowsInactive);
        if (!supportedPath) return Sdr(HdrReason.PathUnavailable);
        if (screen.Enabled == true)
            return new(HdrTarget.Pq, HdrReason.WindowsOn, preferences.PeakNits ?? ValidNits(screen.PeakNits),
                preferences.WhiteNits ?? ValidNits(screen.WhiteNits));
        if (preferences.Mode != "passthrough" || !preferences.Temporary || source is not (VideoRange.Pq or VideoRange.Hlg))
            return Sdr(HdrReason.WindowsOff);
        return Sdr(screen.CanSwitch ? HdrReason.SwitchPending : HdrReason.SwitchUnavailable);
    }

    private static double? ValidNits(double? value) => value is >= HdrOptions.MinimumNits and <= HdrOptions.MaximumNits
        ? HdrOptions.ClampNits(value) : null;
}
