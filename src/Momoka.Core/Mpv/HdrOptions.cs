using System.Globalization;
using Momoka.Configuration;

namespace Momoka.Mpv;

public static class HdrOptions
{
    public const double MinimumNits = 10;
    public const double MaximumNits = 10000;

    public static readonly MpvChoice[] ToneMappings =
    [
        new("", "继承画质预设"), new("auto", "自动"), new("spline", "Spline"),
        new("bt.2390", "BT.2390"), new("bt.2446a", "BT.2446A"), new("hable", "Hable"),
        new("mobius", "Mobius"), new("reinhard", "Reinhard"),
        new("st2094-40", "ST 2094-40"), new("st2094-10", "ST 2094-10")
    ];

    public static readonly MpvChoice[] PeakDetection =
    [
        new("", "继承画质预设"), new("auto", "自动"), new("yes", "开启"), new("no", "关闭")
    ];
    public static bool GpuNextOnlyCurve(string value) => value is "spline" or "bt.2446a" or "st2094-40" or "st2094-10";
    public static MpvChoice[] AvailableToneMappings(bool gpuNext) => gpuNext
        ? ToneMappings : ToneMappings.Where(choice => !GpuNextOnlyCurve(choice.Value)).ToArray();

    public static double? Clamp(double? value, double minimum, double maximum) =>
        value is { } number && double.IsFinite(number) ? Math.Clamp(number, minimum, maximum) : null;

    public static double? ClampNits(double? value) =>
        Clamp(value, MinimumNits, MaximumNits) is { } number
            ? Math.Round(number, MidpointRounding.AwayFromZero) : null;

    public static bool OwnsColorSpace(VideoSettings video, SourceProfile? source) =>
        source is { IsHdr: true } && video.HdrMode is "tonemap" or "passthrough";

    // Both the first frame and runtime changes need the complete set, including resets on HDR → SDR.
    public static IReadOnlyList<KeyValuePair<string, string>> TargetOptions(HdrOutput output)
    {
        var pq = output.Target == HdrTarget.Pq;
        return
        [
            new("icc-profile-auto", output.UseIcc ? "yes" : "no"),
            new("target-colorspace-hint-mode", "target"),
            new("target-peak", output.PeakNits?.ToString("0", CultureInfo.InvariantCulture) ?? "auto"),
            new("hdr-reference-white", output.WhiteNits?.ToString("0", CultureInfo.InvariantCulture) ?? "auto"),
            new("target-trc", pq ? "pq" : "bt.1886"),
            new("target-prim", pq ? "bt.2020" : "bt.709"),
            new("target-colorspace-hint", pq ? "yes" : "no")
        ];
    }

    public static IReadOnlyList<KeyValuePair<string, string>> Build(VideoSettings video, SourceProfile? source,
        bool? gpuNext = null, HdrOutput? output = null)
    {
        var options = new List<KeyValuePair<string, string>>();
        var hdr = source is { IsHdr: true };
        var sdr = hdr && video.HdrMode == "tonemap";

        if (output is not null) options.AddRange(TargetOptions(output));
        else if (OwnsColorSpace(video, source))
        {
            options.Add(new("target-colorspace-hint", sdr ? "no" : "auto"));
            if (sdr)
            {
                options.Add(new("target-trc", "bt.1886"));
                options.Add(new("target-prim", "bt.709"));
            }
            else
            {
                // Target mode retains tone mapping when the display cannot reproduce the source peak.
                options.Add(new("target-colorspace-hint-mode", "target"));
            }
        }

        var next = gpuNext ?? video.Renderer != "gpu";
        if (video.ToneMapping.Length > 0 && (next || !GpuNextOnlyCurve(video.ToneMapping))) options.Add(new("tone-mapping", video.ToneMapping));
        if (video.HdrComputePeak.Length > 0) options.Add(new("hdr-compute-peak", video.HdrComputePeak));
        if (output is null && hdr && !sdr) AddNits("target-peak", video.HdrPeakNits);
        if (output is null && next) AddNits("hdr-reference-white", video.HdrReferenceWhiteNits);
        AddNits("sub-hdr-peak", video.HdrSubtitleNits);
        AddNits("image-subs-hdr-peak", video.HdrImageSubtitleNits);
        if (next && Clamp(video.HdrContrastRecovery, 0, 2) is { } contrast)
            options.Add(new("hdr-contrast-recovery", contrast.ToString("0.###", CultureInfo.InvariantCulture)));

        var filters = new List<string>();
        if (!video.DolbyVisionMetadata) filters.Add("dolbyvision=no");
        if (!video.DolbyVisionEnhancementLayer) filters.Add("enhancement-layer=no");
        if (!video.Hdr10PlusMetadata) filters.Add("hdr10plus=no");
        if (filters.Count > 0) options.Add(new("vf", "@momoka-hdr:format=" + string.Join(':', filters)));
        return options;

        void AddNits(string name, double? value)
        {
            if (ClampNits(value) is { } number)
                options.Add(new(name, number.ToString("0", CultureInfo.InvariantCulture)));
        }
    }
}
