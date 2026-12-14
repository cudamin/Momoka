using Momoka.Mpv;
using Momoka.Playback;

namespace Momoka.Shell.Localization;

internal static class HdrText
{
    internal static string WindowsState(HdrDisplay screen, string unknown) => screen.UserEnabledButInactive
        ? UiText.Translate("已选择开启，当前未生效")
        : screen.Enabled is bool on ? UiText.Translate(on ? "开启" : "关闭") : unknown;

    internal static string Reason(HdrReason reason) => UiText.Translate(reason switch
    {
        HdrReason.Pending => "正在识别视频轨道",
        HdrReason.UnknownSource => "无法识别当前轨道的动态范围",
        HdrReason.SdrSource => "SDR 片源保持原有亮度",
        HdrReason.ToneMap => "已选择映射到 SDR",
        HdrReason.UnknownDisplay => "无法确定目标屏的 HDR 状态，请重新检测",
        HdrReason.Unsupported => "当前屏幕不支持 HDR",
        HdrReason.WideColor => "当前屏幕仅支持广色域",
        HdrReason.PathUnavailable => "当前渲染管线无法确认 HDR 支持",
        HdrReason.WindowsOff => "Windows HDR 已关闭，播放器跟随系统",
        HdrReason.WindowsInactive => "Windows 当前未启用 HDR 输出，请检查此屏幕的显示设置",
        HdrReason.SwitchUnavailable => "Windows HDR 已关闭，当前屏幕无法自动切换",
        HdrReason.WindowsOn => "Windows HDR 已开启",
        HdrReason.OutputFailed => "HDR 目标未生效，已请求 SDR。可在输出模式中重新检测",
        HdrReason.UserChanged => "已保留手动更改的 Windows HDR 状态",
        HdrReason.SwitchFailed => "未能开启 Windows HDR，请检查显示设置",
        HdrReason.CheckWindows => "无法确认 HDR 切换或恢复结果，请在 Windows 显示设置中检查该屏幕",
        _ => "未知"
    });

    internal static string Describe(HdrPlaybackInfo info)
    {
        var screen = info.Screen;
        var unknown = UiText.Translate("未知");
        var source = info.Source switch
        {
            VideoRange.Hlg => "HLG",
            VideoRange.Pq => "HDR (PQ)",
            VideoRange.Sdr => "SDR",
            VideoRange.Pending => Reason(HdrReason.Pending),
            _ => unknown
        };
        var target = info.Actual switch
        {
            HdrTarget.Pq => "HDR (PQ / BT.2020)",
            HdrTarget.Sdr => "SDR (BT.709)",
            _ => unknown
        };
        var selected = UiText.Translate(MpvOutputOptions.Describe(MpvOutputOptions.HdrModes, info.Preferences.Mode));
        var bits = screen.Bits is > 0 ? $"{screen.Bits} bit" : unknown;
        var state = WindowsState(screen, unknown);
        var label = screen.Number > 0 ? UiText.Format("显示器 {0}", screen.Number) : unknown;
        var lines = new List<string>
        {
            UiText.Format("片源动态范围 {0} · 输出模式 {1}", source, selected),
            UiText.Format("{0} · Windows HDR {1} · 显示输出位深 {2}", label, state, bits),
            UiText.Format("实际渲染目标 {0} · {1}", target, Reason(info.Reason))
        };
        if (info.Actual == HdrTarget.Pq)
            lines.Add(UiText.Format("峰值 {0} · 参考白 {1}", Light(info.Requested.PeakNits, info.Preferences.PeakNits, "显示器报告"),
                Light(info.Requested.WhiteNits, info.Preferences.WhiteNits, "系统参考白")));
        return string.Join("\n", lines);

        static string Light(double? nits, double? manual, string source) => nits is null
            ? UiText.Translate("内核自动") : $"{nits:0} nits ({UiText.Translate(manual is null ? source : "手动")})";
    }
}
