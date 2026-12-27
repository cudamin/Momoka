namespace Momoka.Configuration;

/// <summary>
/// 弹弹play 连接与弹幕偏好。服务默认关闭，应用凭据固定由 Momoka 内置端点下发（2026-10-27 起不再支持
/// 用户自己的 AppId／AppSecret）。
/// </summary>
public sealed class DanmakuSettings
{
    private const double DefaultOpacity = 80;
    private const string DefaultFontFamily = "Microsoft YaHei Semibold";
    private const int DefaultBorderStyle = 1; // 重墨

    private readonly Lock _danmuApiTokenGate = new();

    public bool Enabled { get; set; }

    /// <summary>
    /// 弹幕来源。出厂「两个都用」（2026-11-08 用户令「把当前的系统设置设为默认」，此前只有弹弹play）：
    /// 合并模式下 danmu_api 没填地址时仍可用弹弹play（见 <c>DanmakuSourceRules.IsAvailable</c>），所以这个默认
    /// 不会把没配过 danmu_api 的人挡在门外。认不出来的值由 <see cref="Normalize"/> 拨回它。
    /// </summary>
    public DanmakuSourceMode Source { get; set; } = DanmakuSourceMode.Both;
    public string DanmuApiBaseUrl { get; set; } = "";
    /// <summary>保留旧设置里的密文，供用户在设置中清除。现行客户端不读取它的明文。</summary>
    public string ProtectedDanmuApiToken { get; set; } = "";

    public bool HasLegacyDanmuApiToken()
    {
        lock (_danmuApiTokenGate) return !string.IsNullOrEmpty(ProtectedDanmuApiToken);
    }

    public bool TryClearLegacyDanmuApiToken(Func<bool> save)
    {
        lock (_danmuApiTokenGate)
        {
            var previous = ProtectedDanmuApiToken;
            if (string.IsNullOrEmpty(previous)) return true;
            ProtectedDanmuApiToken = "";
            var saved = false;
            try
            {
                saved = save();
                return saved;
            }
            finally
            {
                if (!saved) ProtectedDanmuApiToken = previous;
            }
        }
    }

    public bool AutoMatch { get; set; } = true;
    public bool ShowMatchFailureNotice { get; set; } = true;
    public bool WithRelated { get; set; } = true;
    public bool Show { get; set; } = true;

    /// <summary>在集成播放页的进度条上显示已加载弹幕的密度热力；默认开，不增加弹幕请求。</summary>
    public bool ShowHeatmap { get; set; } = true;

    /// <summary>播放页的弹幕输入框；出厂关（2026-11-08 按当前设置抄成默认，此前是开）。</summary>
    public bool ShowInput { get; set; }
    public double Opacity { get; set; } = DefaultOpacity;
    public double FontSize { get; set; } = 36;
    public double Speed { get; set; } = 1;
    public double Area { get; set; } = 50;
    public int Density { get; set; } = 40;
    public bool ScaleWithWindow { get; set; } = true;
    public bool AvoidSubtitles { get; set; }
    public bool PreventOverlap { get; set; } = true;
    public bool SpeedSyncPlayback { get; set; } = true;
    public string FontFamily { get; set; } = DefaultFontFamily;
    public bool Bold { get; set; }
    public int BorderStyle { get; set; } = DefaultBorderStyle;
    public int DensityMode { get; set; }
    public bool Scroll { get; set; } = true;
    public bool Top { get; set; } = true;
    public bool Bottom { get; set; } = true;
    public bool Color { get; set; } = true;
    public bool Deduplicate { get; set; } = true;
    public string BlockedWords { get; set; } = "";

    public void Normalize()
    {
        if (!Enum.IsDefined(Source)) Source = DanmakuSourceMode.Both;
        var address = DanmuApiBaseUrl ?? "";
        DanmuApiBaseUrl = address[..Math.Min(address.Length, 2048)].Trim();
        var token = ProtectedDanmuApiToken ?? "";
        ProtectedDanmuApiToken = token[..Math.Min(token.Length, 8192)].Trim();
        var words = BlockedWords ?? "";
        BlockedWords = words[..Math.Min(words.Length, 4000)];
        Opacity = Clamp(Opacity, 10, 100, DefaultOpacity);
        FontSize = Clamp(FontSize, 20, 64, 36);
        Speed = Clamp(Speed, 0.5, 2, 1);
        Area = Clamp(Area, 25, 100, 50);
        Density = Math.Clamp(Density, 10, 100);
        var font = (FontFamily ?? "").Trim();
        FontFamily = font.Length is > 0 and <= 128 && !font.Any(character => char.IsControl(character) || character is '{' or '}' or '\\')
            ? font : DefaultFontFamily;
        if (BorderStyle is < 0 or > 2) BorderStyle = DefaultBorderStyle;
        if (DensityMode is < 0 or > 2) DensityMode = 0;
    }

    /// <summary>只重置画面外观；服务、来源、匹配、显示开关和屏蔽列表都保留。</summary>
    public void RestoreAppearance()
    {
        var defaults = new DanmakuSettings();
        Opacity = defaults.Opacity;
        FontSize = defaults.FontSize;
        Speed = defaults.Speed;
        Area = defaults.Area;
        Density = defaults.Density;
        ScaleWithWindow = defaults.ScaleWithWindow;
        AvoidSubtitles = defaults.AvoidSubtitles;
        PreventOverlap = defaults.PreventOverlap;
        SpeedSyncPlayback = defaults.SpeedSyncPlayback;
        FontFamily = defaults.FontFamily;
        Bold = defaults.Bold;
        BorderStyle = defaults.BorderStyle;
        DensityMode = defaults.DensityMode;
    }

    private static double Clamp(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}
